using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using Provenance.Core.Logic.Nav;
using Xunit;

namespace Provenance.Tests;

/// <summary>The collision file reader on files built by hand, byte by byte: the game isn't needed.</summary>
public class NavPcbReaderTests
{
    private readonly record struct Tri(byte A, byte B, byte C, ulong Material);

    /// <summary>One node as the file holds it. Child offsets count from the node's own start.</summary>
    private static byte[] Node(int first, int second, Vector3 min, Vector3 max, Vector3[] plain, (ushort X, ushort Y, ushort Z)[] packed, Tri[] triangles)
    {
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        w.Write(0UL);
        w.Write(first);
        w.Write(second);
        foreach (var v in new[] { min, max })
        {
            w.Write(v.X);
            w.Write(v.Y);
            w.Write(v.Z);
        }
        w.Write((ushort)packed.Length);
        w.Write((ushort)triangles.Length);
        w.Write((ushort)plain.Length);
        w.Write((ushort)0);
        foreach (var v in plain)
        {
            w.Write(v.X);
            w.Write(v.Y);
            w.Write(v.Z);
        }
        foreach (var (x, y, z) in packed)
        {
            w.Write(x);
            w.Write(y);
            w.Write(z);
        }
        foreach (var t in triangles)
        {
            w.Write(t.A);
            w.Write(t.B);
            w.Write(t.C);
            w.Write((byte)0);
            w.Write(t.Material);
        }
        return stream.ToArray();
    }

    private static byte[] File(int version, int statedTriangles, params byte[][] nodes)
    {
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        w.Write(0);
        w.Write(version);
        w.Write(nodes.Length - 1);
        w.Write(statedTriangles);
        foreach (var node in nodes) w.Write(node);
        return stream.ToArray();
    }

    private static readonly Vector3[] Corners = { new(0, 0, 0), new(1, 0, 0), new(0, 0, 1) };

    private static byte[] OneTriangle(ulong material = 0x7004)
        => File(1, 1, Node(0, 0, Vector3.Zero, Vector3.One, Corners, Array.Empty<(ushort, ushort, ushort)>(), new[] { new Tri(0, 1, 2, material) }));

    [Fact]
    public void PlainPointsComeOutAsTheyAreWithTheWholeMaterial()
    {
        var mesh = PcbReader.Read(OneTriangle(0x123456789ABCDEF0));
        Assert.Equal(Corners, mesh.Vertices);
        Assert.Equal(new[] { 0, 1, 2 }, mesh.Indices);
        Assert.Equal(new[] { 0x123456789ABCDEF0UL }, mesh.Materials);
        Assert.Equal(1, mesh.TriangleCount);
        Assert.Equal(new Box3(Vector3.Zero, new Vector3(1, 0, 1)), mesh.Bounds);
        Assert.Equal(ZoneScene.ContentHash(mesh.Vertices, mesh.Indices, mesh.Materials), mesh.Hash);
    }

    [Fact]
    public void PackedPointsAreSpreadOverTheNodesBox()
    {
        var min = new Vector3(-10, 0, 100);
        var max = new Vector3(10, 20, 140);
        var packed = new (ushort, ushort, ushort)[] { (0, 0, 0), (65535, 65535, 65535), (13107, 0, 52428) };
        var mesh = PcbReader.Read(File(4, 1, Node(0, 0, min, max, Array.Empty<Vector3>(), packed, new[] { new Tri(0, 1, 2, 0x2005) })));
        Assert.Equal(min, mesh.Vertices[0]);
        Assert.Equal(max, mesh.Vertices[1]);
        Assert.Equal(-6f, mesh.Vertices[2].X, 3); // a fifth of the way
        Assert.Equal(0f, mesh.Vertices[2].Y, 3);
        Assert.Equal(132f, mesh.Vertices[2].Z, 3); // four fifths of the way
    }

    [Fact]
    public void PlainPointsAreNumberedBeforePackedOnes()
    {
        var plain = new[] { new Vector3(5, 5, 5) };
        var packed = new (ushort, ushort, ushort)[] { (0, 0, 0), (65535, 0, 0) };
        var mesh = PcbReader.Read(File(1, 1, Node(0, 0, Vector3.Zero, new Vector3(2, 2, 2), plain, packed, new[] { new Tri(0, 1, 2, 1) })));
        Assert.Equal(new[] { new Vector3(5, 5, 5), Vector3.Zero, new Vector3(2, 0, 0) }, mesh.Vertices);
    }

    [Fact]
    public void NodesInsideNodesBecomeOneMesh()
    {
        // The first node holds nothing and names two children; the second child names one of its own.
        Vector3[] At(float y) => new[] { new Vector3(0, y, 0), new Vector3(1, y, 0), new Vector3(0, y, 1) };
        var none = Array.Empty<(ushort, ushort, ushort)>();
        // Laid out as: root, first, second, grandchild. A node with three plain points and one triangle is 0x60 long.
        var grandchild = Node(0, 0, Vector3.Zero, Vector3.One, At(3), none, new[] { new Tri(2, 1, 0, 0x33) });
        var second = Node(0x60, 0, Vector3.Zero, Vector3.One, At(2), none, new[] { new Tri(0, 1, 2, 0x22) });
        var first = Node(0, 0, Vector3.Zero, Vector3.One, At(1), none, new[] { new Tri(0, 1, 2, 0x11), new Tri(0, 2, 1, 0x12) });
        var root = Node(0x30, 0x30 + first.Length, Vector3.Zero, Vector3.One, Array.Empty<Vector3>(), none, Array.Empty<Tri>());
        Assert.Equal(0x60, second.Length);
        var mesh = PcbReader.Read(File(1, 4, root, first, second, grandchild));

        Assert.Equal(9, mesh.Vertices.Length);
        Assert.Equal(new ulong[] { 0x11, 0x12, 0x22, 0x33 }, mesh.Materials);
        // Each node's triangles name its own points, moved along by the points that came before.
        Assert.Equal(new[] { 0, 1, 2, 0, 2, 1, 3, 4, 5, 8, 7, 6 }, mesh.Indices);
        Assert.Equal(3f, mesh.Vertices[8].Y);
    }

    [Fact]
    public void AFileOfTheHeaderAloneIsAnEmptyMesh()
    {
        var mesh = PcbReader.Read(File(1, 0));
        Assert.Empty(mesh.Vertices);
        Assert.Equal(0, mesh.TriangleCount);
        Assert.True(mesh.Bounds.IsEmpty);
    }

    [Fact]
    public void AFileCutShortAnywhereIsRefusedCleanly()
    {
        var whole = OneTriangle();
        for (var length = 0; length < whole.Length; length++)
        {
            if (length == 0x10) continue; // the header alone is a complete, empty file
            var cut = whole.AsSpan(0, length).ToArray();
            Assert.Throws<PcbFormatException>(() => PcbReader.Read(cut));
        }
    }

    [Fact]
    public void ATriangleNamingAPointThatIsNotThereIsRefused()
    {
        var file = File(1, 1, Node(0, 0, Vector3.Zero, Vector3.One, Corners, Array.Empty<(ushort, ushort, ushort)>(), new[] { new Tri(0, 1, 3, 0) }));
        var error = Assert.Throws<PcbFormatException>(() => PcbReader.Read(file));
        Assert.Contains("point 3", error.Message);
    }

    [Theory]
    [InlineData(0x1000)]      // past the end
    [InlineData(-0x1000)]     // before the start
    [InlineData(-0x20)]       // into the file's header
    [InlineData(int.MaxValue)]
    [InlineData(int.MinValue)]
    public void AChildOutsideTheFileIsRefused(int offset)
    {
        var none = Array.Empty<(ushort, ushort, ushort)>();
        var file = File(1, 0, Node(offset, 0, Vector3.Zero, Vector3.One, Array.Empty<Vector3>(), none, Array.Empty<Tri>()));
        Assert.Throws<PcbFormatException>(() => PcbReader.Read(file));
        file = File(1, 0, Node(0, offset, Vector3.Zero, Vector3.One, Array.Empty<Vector3>(), none, Array.Empty<Tri>()));
        Assert.Throws<PcbFormatException>(() => PcbReader.Read(file));
    }

    [Fact]
    public void NodesThatNameEachOtherInACircleEndInAnErrorNotAHang()
    {
        var none = Array.Empty<(ushort, ushort, ushort)>();
        var root = Node(0x30, 0, Vector3.Zero, Vector3.One, Array.Empty<Vector3>(), none, Array.Empty<Tri>());
        var child = Node(-0x30, 0, Vector3.Zero, Vector3.One, Array.Empty<Vector3>(), none, Array.Empty<Tri>()); // back to the root
        var error = Assert.Throws<PcbFormatException>(() => PcbReader.Read(File(1, 0, root, child)));
        Assert.Contains("loop", error.Message);
    }

    [Fact]
    public void ABranchSharedOverAndOverCannotBlowUp()
    {
        // Thirty nodes in a row, each naming the next one twice: followed blindly that is a thousand million visits.
        var none = Array.Empty<(ushort, ushort, ushort)>();
        var nodes = new List<byte[]>();
        for (var i = 0; i < 30; i++)
            nodes.Add(Node(i < 29 ? 0x30 : 0, i < 29 ? 0x30 : 0, Vector3.Zero, Vector3.One, Array.Empty<Vector3>(), none, Array.Empty<Tri>()));
        Assert.Throws<PcbFormatException>(() => PcbReader.Read(File(1, 0, nodes.ToArray())));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(-1)]
    public void OnlyTheKnownVersionsAreRead(int version)
    {
        var file = OneTriangle();
        BitConverter.TryWriteBytes(file.AsSpan(4), version);
        Assert.Throws<PcbFormatException>(() => PcbReader.Read(file));
    }

    [Fact]
    public void AWrongTriangleCountInTheHeaderDoesNotMatter()
    {
        // Some of the game's own files state a few triangles more than they hold.
        var file = OneTriangle();
        BitConverter.TryWriteBytes(file.AsSpan(0x0C), 9);
        Assert.Equal(1, PcbReader.Read(file).TriangleCount);
    }

    [Fact]
    public void TheSameBytesGiveTheSameHashAndOtherBytesAnother()
    {
        Assert.Equal(PcbReader.Read(OneTriangle()).Hash, PcbReader.Read(OneTriangle()).Hash);
        Assert.NotEqual(PcbReader.Read(OneTriangle(0x7004)).Hash, PcbReader.Read(OneTriangle(0x7005)).Hash);
    }

    private static byte[] List(int stated, params (int Id, Vector3 Min, Vector3 Max)[] pieces)
    {
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        void Entry(int number, Vector3 min, Vector3 max)
        {
            w.Write(number);
            foreach (var v in new[] { min, max })
            {
                w.Write(v.X);
                w.Write(v.Y);
                w.Write(v.Z);
            }
            w.Write(0);
        }
        Entry(stated, new Vector3(-100), new Vector3(100));
        foreach (var (id, min, max) in pieces) Entry(id, min, max);
        return stream.ToArray();
    }

    [Fact]
    public void TheTerrainListNamesItsPiecesAndTheirRoom()
    {
        var list = PcbReader.ReadList(List(2, (7, new Vector3(0, -5, 0), new Vector3(64, 30, 64)), (1234, new Vector3(64, 0, 0), new Vector3(128, 9, 64))));
        Assert.Equal(new Box3(new Vector3(-100), new Vector3(100)), list.Bounds);
        Assert.Equal(2, list.Pieces.Count);
        Assert.Equal(7, list.Pieces[0].Id);
        Assert.Equal("tr0007.pcb", list.Pieces[0].FileName);
        Assert.Equal(new Box3(new Vector3(0, -5, 0), new Vector3(64, 30, 64)), list.Pieces[0].Bounds);
        Assert.Equal("tr1234.pcb", list.Pieces[1].FileName);
    }

    [Fact]
    public void ATerrainListThatStatesMoreThanItHoldsIsRefused()
    {
        var piece = (1, Vector3.Zero, Vector3.One);
        Assert.Throws<PcbFormatException>(() => PcbReader.ReadList(List(2, piece)));
        Assert.Throws<PcbFormatException>(() => PcbReader.ReadList(List(-1, piece)));
        Assert.Throws<PcbFormatException>(() => PcbReader.ReadList(List(int.MaxValue, piece)));
        Assert.Throws<PcbFormatException>(() => PcbReader.ReadList(new byte[0x1F]));
        Assert.Empty(PcbReader.ReadList(List(0)).Pieces);
    }
}
