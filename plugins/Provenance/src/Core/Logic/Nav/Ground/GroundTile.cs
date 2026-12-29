using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using DotRecast.Core;
using DotRecast.Detour;
using DotRecast.Detour.Io;

namespace Provenance.Core.Logic.Nav.Ground;

/// <summary>What a polygon of the ground map is for (the search filters and prices by these).</summary>
[Flags]
public enum GroundFlags : ushort
{
    None = 0,
    /// <summary>Walked on.</summary>
    Walk = 1 << 0,
    /// <summary>The top of water: swum across.</summary>
    Swim = 1 << 1,
    /// <summary>A flying mount can't set down here (a flight comes down beside it where other floor is near; walking ignores it).</summary>
    NoLanding = 1 << 2,
    /// <summary>A <see cref="GroundLink"/>: Detour's off-mesh connection between two points.</summary>
    Link = 1 << 3,
}

/// <summary>Takes one polygon of a tile: its corners in order round it (seen from above) and what it is for.</summary>
public delegate void PolygonSink(ReadOnlySpan<Vector3> corners, GroundFlags flags);

/// <summary>
/// One finished tile of the ground map: the walkable polygons of a square of the zone with their detail meshes (the
/// true height at any point), ready to be added to a <see cref="GroundMap"/> or saved. A tile with no walkable
/// ground at all is still a tile: the map then knows that the square was built and holds nothing.
/// </summary>
public sealed class GroundTile
{
    /// <summary>"PGT" and a format number, at the start of a saved tile.</summary>
    private const uint Magic = 0x31_54_47_50; // "PGT1"
    /// <summary>
    /// 2: Detour's data is preceded by its length and a checksum. 3: the search tree over the polygons may be left out
    /// (<see cref="GroundSearchTree"/>).
    /// </summary>
    private const ushort Format = 3;
    /// <summary>The byte after the fingerprint: no ground, ground with Detour's whole data, ground without its search tree.</summary>
    private const byte Empty = 0, Whole = 1, NoTree = 2;
    /// <summary>The header of a saved tile: magic, format, place, fingerprint, what it holds.</summary>
    private const int Head = 4 + 2 + 4 + 4 + 8 + 1;

    internal GroundTile(TileCoord coord, ulong fingerprint, DtMeshData? data, int sourceTriangles, GroundPartition? partition = null,
        string? problem = null, bool detailDropped = false)
    {
        Coord = coord;
        Fingerprint = fingerprint;
        Data = data;
        SourceTriangles = sourceTriangles;
        Partition = partition;
        Problem = problem;
        DetailDropped = detailDropped;
    }

    /// <summary>
    /// Why the tile holds nothing though there was ground to build (DotRecast failed on it every way it was tried),
    /// for the log; null when it was built. Such a tile keeps the map going but is not worth saving: build it again
    /// later or with other settings.
    /// </summary>
    public string? Problem { get; }

    /// <summary>
    /// Whether DotRecast failed on the detail mesh, so that heights inside each polygon come from its corners only.
    /// Not saved (a loaded tile says false).
    /// </summary>
    public bool DetailDropped { get; }

    /// <summary>
    /// How the tile was cut into regions: the settings' way unless that failed on it and another had to be used.
    /// Null for a loaded tile (not saved) or one with no triangles at all.
    /// </summary>
    internal GroundPartition? Partition { get; }

    public TileCoord Coord { get; }

    /// <summary>Of everything it was built from (<see cref="TileFingerprint"/>).</summary>
    public ulong Fingerprint { get; }

    // Live ward tiles only. An unchanged gate that failed at fine resolution keeps its usable ordinary tile.
    internal ulong? FailedGateFingerprint { get; set; }

    /// <summary>Detour's tile, or null when the square holds no walkable ground.</summary>
    internal DtMeshData? Data { get; }

    /// <summary>The map this tile is part of now: a tile's links live in its data, so it can be in one map at a time.</summary>
    internal object? Owner;

    /// <summary>How many triangles of the zone went into it (0 for a loaded tile: the count is not saved).</summary>
    internal int SourceTriangles { get; }

    public bool IsEmpty => Data == null;
    public int PolygonCount => Data?.header.polyCount ?? 0;
    internal int VertexCount => Data?.header.vertCount ?? 0;
    internal int DetailTriangleCount => Data?.header.detailTriCount ?? 0;

    /// <summary>
    /// Makes sure Detour's tile has room for every link it can need, raising its count where Detour's own falls short.
    /// Detour's count (one per polygon edge, two more per edge on the tile's border, two per end of a connection inside
    /// the tile) is short twice over for our connections: one that ends in the next tile uses three links of its own
    /// tile (its start, both ways, and its end) where two were counted, and a both-ways one landing here from a
    /// neighbour uses one of this tile's, counted only if that connection was handed to this tile's build too. DotRecast,
    /// unlike Detour, doesn't check for running out: a tile with many such links threw while it was being added (Outer La
    /// Noscea's ledge with fifteen drops into the next tile).
    /// </summary>
    /// <param name="landing">How many both-ways connections carried by neighbours land in the tile.</param>
    /// <remarks>
    /// The builder calls it with the landings it knows of, and the map again before each tile goes into Detour (a tile saved
    /// before this was here gets room for its own connections then). Never lowers the count, so calling it again changes nothing.
    /// </remarks>
    internal static void MakeRoomForLinks(DtMeshData data, int landing = 0)
    {
        int edges = 0, border = 0;
        for (var p = 0; p < data.header.polyCount; p++)
        {
            var poly = data.polys[p];
            if (poly.GetPolyType() != DtPolyTypes.DT_POLYTYPE_GROUND) continue;
            for (var i = 0; i < poly.vertCount; i++)
            {
                edges++;
                if ((poly.neis[i] & DtDetour.DT_EXT_LINK) != 0) border++;
            }
        }
        // A border edge joins as many polygons across as overlap it (DotRecast has no limit; Detour stops at four), so
        // four for each: many polygons along one edge mustn't use up the room meant for the connections. A connection's
        // start (two), its end (one) and, when it lands in its own tile both ways, the way back (one).
        var needed = edges + 4 * border + 4 * data.header.offMeshConCount + landing;
        if (data.header.maxLinkCount < needed) data.header.maxLinkCount = needed;
    }

    // Detour's sides of a tile, as a connection's far end names them: 0 = +X, 2 = +Z, 4 = -X, 6 = -Z, odd ones between.
    private static readonly int[] SideX = { 1, 1, 0, -1, -1, -1, 0, 1 };
    private static readonly int[] SideZ = { 0, 1, 1, 1, 0, -1, -1, -1 };

    /// <summary>
    /// How many of this tile's both-ways connections land in <paramref name="tile"/> (one of its neighbours): each takes
    /// a link of that tile for its way back.
    /// </summary>
    internal int BothWaysLandingIn(TileCoord tile)
    {
        if (Data?.offMeshCons == null) return 0;
        var count = 0;
        foreach (var connection in Data.offMeshCons)
        {
            var side = connection.side;
            if ((connection.flags & DtDetour.DT_OFFMESH_CON_BIDIR) == 0 || side is < 0 or > 7) continue;
            if (Coord.X + SideX[side] == tile.X && Coord.Z + SideZ[side] == tile.Z) count++;
        }
        return count;
    }

    /// <summary>The original ends carried in this tile (also after saving it and loading it again).</summary>
    public IEnumerable<GroundLink> Links()
    {
        if (Data?.offMeshCons == null) yield break;
        foreach (var link in Data.offMeshCons)
        {
            if (GroundTileBuilder.KindOfArea(Data.polys[link.poly].GetArea()) is not { } kind) continue;
            var a = link.pos[0];
            var b = link.pos[1];
            yield return new(new(a.X, a.Y, a.Z), new(b.X, b.Y, b.Z), kind,
                (link.flags & DtDetour.DT_OFFMESH_CON_BIDIR) != 0, (uint)link.userId);
        }
    }

    /// <summary>Every polygon of the tile, corners as Detour stores them (heights to the nearest cell).</summary>
    public void Polygons(PolygonSink sink)
    {
        if (Data == null) return;
        Span<Vector3> corners = stackalloc Vector3[DtDetour.DT_VERTS_PER_POLYGON];
        var v = Data.verts;
        for (var p = 0; p < Data.header.polyCount; p++)
        {
            var poly = Data.polys[p];
            if (poly.GetPolyType() != DtPolyTypes.DT_POLYTYPE_GROUND) continue;
            for (var i = 0; i < poly.vertCount; i++)
            {
                var at = poly.verts[i] * 3;
                corners[i] = new Vector3(v[at], v[at + 1], v[at + 2]);
            }
            sink(corners[..poly.vertCount], (GroundFlags)poly.flags);
        }
    }

    /// <summary>Every triangle of the detail meshes: the surface as it truly lies, for pictures and checks.</summary>
    internal void DetailTriangles(PolygonSink sink)
    {
        if (Data == null) return;
        Span<Vector3> tri = stackalloc Vector3[3];
        for (var p = 0; p < Data.header.polyCount; p++)
        {
            var poly = Data.polys[p];
            if (poly.GetPolyType() != DtPolyTypes.DT_POLYTYPE_GROUND) continue;
            var detail = Data.detailMeshes[p];
            for (var t = 0; t < detail.triCount; t++)
            {
                var at = (detail.triBase + t) * 4;
                for (var k = 0; k < 3; k++)
                {
                    var index = Data.detailTris[at + k];
                    if (index < poly.vertCount)
                    {
                        var vi = poly.verts[index] * 3;
                        tri[k] = new Vector3(Data.verts[vi], Data.verts[vi + 1], Data.verts[vi + 2]);
                    }
                    else
                    {
                        var di = (detail.vertBase + index - poly.vertCount) * 3;
                        tri[k] = new Vector3(Data.detailVerts[di], Data.detailVerts[di + 1], Data.detailVerts[di + 2]);
                    }
                }
                sink(tri, (GroundFlags)poly.flags);
            }
        }
    }

    /// <summary>
    /// The tile as bytes: a short header of our own (format, place, fingerprint), then the length of Detour's tile
    /// data, a checksum of it and the data. The same tile gives the same bytes on any PC. How a whole zone's tiles are
    /// kept together is the saved map's business.
    /// </summary>
    /// <param name="settings">
    /// The settings the tile was built with. Given, the search tree over the polygons is left out whenever building it
    /// again from the polygons gives the very same tree (checked here, tile by tile); without them it is kept.
    /// </param>
    /// <exception cref="InvalidOperationException">The tile has a <see cref="Problem"/>: it is built again next time, never saved.</exception>
    public byte[] ToBytes(GroundSettings? settings = null)
    {
        if (Problem != null) throw new InvalidOperationException($"Tile {Coord} has a problem ({Problem}) and is not to be saved.");
        byte[] data = Array.Empty<byte>();
        var kind = Empty;
        if (Data != null)
        {
            var written = Data;
            kind = Whole;
            if (settings != null && Data.header.bvNodeCount > 0 && GroundSearchTree.Build(Data, settings.CellHeight) is { } again
                && GroundSearchTree.Same(Data.bvTree, Data.header.bvNodeCount, again))
            {
                written = WithoutTree(Data);
                kind = NoTree;
            }
            using var detour = new MemoryStream();
            using (var writer = new BinaryWriter(detour, System.Text.Encoding.UTF8, leaveOpen: true))
                new DtMeshDataWriter().Write(writer, written, RcByteOrder.LITTLE_ENDIAN, false);
            data = detour.ToArray();
        }
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(Magic);
            writer.Write(Format);
            writer.Write(Coord.X);
            writer.Write(Coord.Z);
            writer.Write(Fingerprint);
            writer.Write(kind);
            if (Data != null)
            {
                writer.Write(data.Length);
                writer.Write(Checksum(data));
                writer.Write(data);
            }
        }
        return stream.ToArray();
    }

    /// <summary>The same data with no search tree, in a copy of its own (the tile itself may be in use).</summary>
    private static DtMeshData WithoutTree(DtMeshData data)
    {
        var h = data.header;
        var header = new DtMeshHeader
        {
            magic = h.magic, version = h.version, x = h.x, y = h.y, layer = h.layer, userId = h.userId,
            polyCount = h.polyCount, vertCount = h.vertCount, maxLinkCount = h.maxLinkCount,
            detailMeshCount = h.detailMeshCount, detailVertCount = h.detailVertCount, detailTriCount = h.detailTriCount,
            bvNodeCount = 0, offMeshConCount = h.offMeshConCount, offMeshBase = h.offMeshBase,
            walkableHeight = h.walkableHeight, walkableRadius = h.walkableRadius, walkableClimb = h.walkableClimb,
            bmin = h.bmin, bmax = h.bmax, bvQuantFactor = h.bvQuantFactor,
        };
        return new DtMeshData
        {
            header = header, polys = data.polys, verts = data.verts, detailMeshes = data.detailMeshes, detailVerts = data.detailVerts,
            detailTris = data.detailTris, bvTree = Array.Empty<DtBVNode>(), offMeshCons = data.offMeshCons,
        };
    }

    private static ulong Checksum(ReadOnlySpan<byte> data)
    {
        var hash = Fnv.Start();
        hash.Add(data);
        return hash.Value;
    }

    /// <summary>
    /// A tile saved by <see cref="ToBytes"/>; throws <see cref="InvalidDataException"/> on anything else. The length
    /// and the checksum are checked before Detour reads the data, so a cut-off or damaged file is turned away without
    /// Detour allocating from counts it can't trust.
    /// </summary>
    public static GroundTile FromBytes(byte[] bytes, GroundSettings settings)
    {
        if (bytes.Length < Head || BinaryPrimitives.ReadUInt32LittleEndian(bytes) != Magic)
            throw new InvalidDataException("Not a saved ground tile.");
        if (BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(4)) != Format)
            throw new InvalidDataException("A ground tile saved in another format.");
        var coord = new TileCoord(BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(6)), BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(10)));
        var fingerprint = BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(14));
        DtMeshData? data = null;
        var kind = bytes[22];
        if (kind > NoTree) throw new InvalidDataException("A damaged ground tile (its header).");
        if (kind == Empty && bytes.Length != Head) throw new InvalidDataException("A damaged ground tile (bytes after an empty tile).");
        if (kind != Empty)
        {
            const int body = Head + 4 + 8;
            if (bytes.Length < body) throw new InvalidDataException("A cut-off ground tile.");
            var length = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(Head));
            if (length < 0 || length != bytes.Length - body) throw new InvalidDataException($"A cut-off or damaged ground tile ({bytes.Length - body} bytes of data, {length} expected).");
            if (BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(Head + 4)) != Checksum(bytes.AsSpan(body)))
                throw new InvalidDataException("A damaged ground tile (its checksum doesn't match).");
            try
            {
                var buffer = new RcByteBuffer(bytes[body..]);
                buffer.Order(RcByteOrder.LITTLE_ENDIAN);
                data = new DtMeshDataReader().Read(buffer, settings.VertsPerPoly);
                if (kind == NoTree)
                {
                    var tree = GroundSearchTree.Build(data, settings.CellHeight) ?? Array.Empty<DtBVNode>();
                    data.bvTree = tree;
                    data.header.bvNodeCount = tree.Length;
                }
            }
            catch (Exception e) when (e is not InvalidDataException)
            {
                throw new InvalidDataException("A damaged ground tile: " + e.Message, e);
            }
            if (data.header.x != coord.X || data.header.y != coord.Z) throw new InvalidDataException("A ground tile whose data names another place.");
        }
        return new GroundTile(coord, fingerprint, data, 0);
    }
}
