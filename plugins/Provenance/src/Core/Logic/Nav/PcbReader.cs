using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;

namespace Provenance.Core.Logic.Nav;

/// <summary>A collision file that can't be read: cut short, or its numbers point outside the file.</summary>
public sealed class PcbFormatException : Exception
{
    public PcbFormatException(string message) : base(message) { }
}

/// <summary>One square of a zone's ground: the number its file is named by and the room it takes.</summary>
public readonly record struct TerrainPiece(int Id, Box3 Bounds)
{
    /// <summary>The file beside the list that holds this piece's triangles (<c>tr0042.pcb</c>).</summary>
    public string FileName => "tr" + Id.ToString("D4", CultureInfo.InvariantCulture) + ".pcb";
}

/// <summary>A zone's ground as its <c>list.pcb</c> names it: every piece, and the box round all of them.</summary>
public sealed record TerrainList(Box3 Bounds, IReadOnlyList<TerrainPiece> Pieces);

/// <summary>
/// Reads the game's collision files from their bytes. A <c>.pcb</c> file is a small tree of nodes; each node holds up
/// to 256 corner points (some as plain numbers, some packed into 16 bits inside the node's box) and triangles that
/// name three of them and carry a 64-bit material. The tree only helps the game find triangles quickly, so the
/// reader flattens it into one mesh. Layout (as FFXIVClientStructs maps it), checked against the collision files
/// of every zone the test bench lists:
/// <code>
/// file   0x04 version (1 or 4), 0x08 number of nodes below the first, 0x0C number of triangles, 0x10 first node
/// node   0x08 offset of first child, 0x0C offset of second child (from the node's start, 0 = none),
///        0x10 box (min, max), 0x28 packed points, 0x2A triangles, 0x2C plain points,
///        0x30 plain points (3 floats), then packed points (3 × 16 bits), then triangles (12 bytes)
/// triangle  three bytes naming points of its node (plain ones first), a gap of one byte, the material (8 bytes)
/// </code>
/// Nothing is trusted: every offset and count is checked against the file's length before it is used.
/// </summary>
public static class PcbReader
{
    private const int FileHeader = 0x10;
    private const int NodeHeader = 0x30;
    private const int PlainPoint = 12;
    private const int PackedPoint = 6;
    private const int Triangle = 12;
    private const int ListHeader = 0x20;
    private const int ListEntry = 0x20;

    /// <summary>The whole file as one mesh, in the file's own space.</summary>
    /// <exception cref="PcbFormatException">The bytes are not a complete collision file.</exception>
    public static ColliderMesh Read(ReadOnlySpan<byte> data)
    {
        if (data.Length < FileHeader) throw new PcbFormatException($"A collision file needs a {FileHeader}-byte header, this one has {data.Length} bytes.");
        var version = Int(data, 0x04);
        if (version is not (1 or 4)) throw new PcbFormatException($"Collision file version {version}: only 1 and 4 are known.");
        // The header's counts are not used: in a few of the game's own files they are off by some triangles, and
        // the nodes say everything that is needed.

        var vertices = new List<Vector3>();
        var indices = new List<int>();
        var materials = new List<ulong>();
        if (data.Length > FileHeader)
        {
            // A node takes at least its header, so the file can't hold more nodes than this: a tree that loops back
            // on itself, or shares a branch over and over, runs into the limit instead of running for ever.
            var mostNodes = (data.Length - FileHeader) / NodeHeader;
            var seen = 0;
            var open = new Stack<int>();
            open.Push(FileHeader);
            while (open.Count > 0)
            {
                var at = open.Pop();
                if (++seen > mostNodes) throw new PcbFormatException("The nodes of the file loop back on themselves.");
                Node(data, at, vertices, indices, materials, open);
            }
        }
        var v = vertices.ToArray();
        var i = indices.ToArray();
        var m = materials.ToArray();
        return new ColliderMesh(v, i, m, ZoneScene.ContentHash(v, i, m));
    }

    private static void Node(ReadOnlySpan<byte> data, int at, List<Vector3> vertices, List<int> indices, List<ulong> materials, Stack<int> open)
    {
        if (at < FileHeader || at > data.Length - NodeHeader) throw new PcbFormatException($"A node at 0x{at:X} lies outside the file ({data.Length} bytes).");
        var first = Int(data, at + 0x08);
        var second = Int(data, at + 0x0C);
        var min = Point(data, at + 0x10);
        var max = Point(data, at + 0x1C);
        int packed = Short(data, at + 0x28), triangles = Short(data, at + 0x2A), plain = Short(data, at + 0x2C);

        var body = (long)plain * PlainPoint + (long)packed * PackedPoint + (long)triangles * Triangle;
        if (at + NodeHeader + body > data.Length)
            throw new PcbFormatException($"The node at 0x{at:X} states {plain + packed} points and {triangles} triangles, more than the file holds.");

        var start = vertices.Count;
        var p = at + NodeHeader;
        for (var n = 0; n < plain; n++, p += PlainPoint) vertices.Add(Point(data, p));
        var step = (max - min) / 65535f;
        for (var n = 0; n < packed; n++, p += PackedPoint)
            vertices.Add(min + step * new Vector3(Short(data, p), Short(data, p + 2), Short(data, p + 4)));
        var points = plain + packed;
        for (var n = 0; n < triangles; n++, p += Triangle)
        {
            int a = data[p], b = data[p + 1], c = data[p + 2];
            if (a >= points || b >= points || c >= points)
                throw new PcbFormatException($"A triangle of the node at 0x{at:X} names point {Math.Max(a, Math.Max(b, c))}, the node has {points}.");
            indices.Add(start + a);
            indices.Add(start + b);
            indices.Add(start + c);
            materials.Add(BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(p + 4, 8)));
        }

        // Second child first, so the first child is read first (the order the file lists them in).
        if (second != 0) open.Push(Child(at, second, data.Length));
        if (first != 0) open.Push(Child(at, first, data.Length));
    }

    private static int Child(int node, int offset, int length)
    {
        var at = (long)node + offset;
        if (at < FileHeader || at > length - NodeHeader) throw new PcbFormatException($"The node at 0x{node:X} names a child outside the file (offset {offset}).");
        return (int)at;
    }

    /// <summary>The pieces of a zone's ground, from its <c>list.pcb</c>.</summary>
    /// <exception cref="PcbFormatException">The bytes are not a complete list.</exception>
    public static TerrainList ReadList(ReadOnlySpan<byte> data)
    {
        if (data.Length < ListHeader) throw new PcbFormatException($"A terrain list needs a {ListHeader}-byte header, this one has {data.Length} bytes.");
        var count = Int(data, 0);
        if (count < 0 || (long)count * ListEntry > data.Length - ListHeader)
            throw new PcbFormatException($"The terrain list states {count} pieces, the file has room for {(data.Length - ListHeader) / ListEntry}.");
        var pieces = new TerrainPiece[count];
        for (var n = 0; n < count; n++)
        {
            var at = ListHeader + n * ListEntry;
            pieces[n] = new TerrainPiece(Int(data, at), new Box3(Point(data, at + 0x04), Point(data, at + 0x10)));
        }
        return new TerrainList(new Box3(Point(data, 0x04), Point(data, 0x10)), pieces);
    }

    private static int Int(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadInt32LittleEndian(data.Slice(at, 4));
    private static ushort Short(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(at, 2));
    private static float Single(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadSingleLittleEndian(data.Slice(at, 4));
    private static Vector3 Point(ReadOnlySpan<byte> data, int at) => new(Single(data, at), Single(data, at + 4), Single(data, at + 8));
}
