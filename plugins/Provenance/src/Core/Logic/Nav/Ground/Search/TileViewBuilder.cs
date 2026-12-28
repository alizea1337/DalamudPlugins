using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using DotRecast.Detour;

namespace Provenance.Core.Logic.Nav.Ground.Search;

/// <summary>Reads Detour's tiles into <see cref="TileView"/>s. Keeps its lists from one tile to the next, so one thread at a time may use it.</summary>
/// <param name="has">Whether the map holds a tile there (an empty one too): an edge towards one it doesn't have is <see cref="Kind.Open"/>.</param>
internal sealed class TileViewBuilder(DtNavMesh mesh, Func<TileCoord, bool> has)
{
    private const int GroundUse = (int)(GroundFlags.Walk | GroundFlags.Swim);
    /// <summary>Two points of the same corner, seen from two tiles, are at most this far apart, in yalms.</summary>
    internal const double Same = 2e-3;
    /// <summary>A stretch shorter than this is none.</summary>
    private const double Least = 1e-6;

    // Detour's sides of a tile: 0 = +X, 2 = +Z, 4 = -X, 6 = -Z.
    private static readonly int[] SideX = { 1, 1, 0, -1, -1, -1, 0, 1 };
    private static readonly int[] SideZ = { 0, 1, 1, 1, 0, -1, -1, -1 };

    private readonly List<Flat> points = new();
    private readonly List<Turning> turnings = new();
    private readonly List<int> arriving = new();
    private readonly List<Piece> pieces = new();
    private readonly List<Exit> exits = new();
    private readonly List<(double From, double To, long Ref)> parts = new();
    private readonly List<double> cuts = new();
    /// <summary>The corners of the polygons Recast left the wrong way round (<see cref="AddRing"/>).</summary>
    private readonly List<Flat> folded = new();
    private bool border;

    public TileView Build(int index)
    {
        var tile = mesh.GetTile(index);
        var data = tile.data;
        var count = data.header.polyCount;
        points.Clear(); turnings.Clear(); arriving.Clear(); pieces.Clear(); exits.Clear(); folded.Clear();
        border = false;
        for (var v = 0; v < data.header.vertCount; v++) AddPoint(At(data, v));
        var own = mesh.GetPolyRefBase(tile);
        var rings = new int[count + 1];
        var kinds = new Kind[count];
        var exitStarts = new int[count + 1];
        for (var p = 0; p < count; p++)
        {
            var poly = data.polys[p];
            if (Usable(poly))
            {
                kinds[p] = AddRing(tile, poly, own | (long)p, own);
                AddExits(tile, poly, own | (long)p, rings[p]);
                if (poly.GetArea() == GroundTileBuilder.DetourWater) kinds[p] |= Kind.Water;
                if (exits.Count == exitStarts[p] && (kinds[p] & Kind.Open) == 0 && WaysIn(rings[p]) <= 1) kinds[p] |= Kind.DeadEnd;
            }
            rings[p + 1] = pieces.Count;
            exitStarts[p + 1] = exits.Count;
        }
        for (var p = 0; p < count; p++)
            for (var k = rings[p]; k < rings[p + 1]; k++) Turn(rings, own, p, k);
        foreach (var at in folded)
        {
            for (var k = 0; k < points.Count; k++) if (Flat.Distance(points[k], at) < Same) turnings[k] = Turning.Corner;
            for (var p = 0; p < count; p++)
                for (var k = rings[p]; k < rings[p + 1]; k++) if (Flat.Distance(points[pieces[k].A], at) < Same) kinds[p] |= Kind.Folded;
        }
        return new TileView
        {
            Points = points.ToArray(), Turnings = turnings.ToArray(), Arriving = arriving.ToArray(), Pieces = pieces.ToArray(), Rings = rings, Kinds = kinds,
            Exits = exits.ToArray(), ExitStarts = exits.Count > 0 ? exitStarts : [], Links = data.offMeshCons?.Length ?? 0,
            Settled = border ? new long[points.Count] : [],
        };
    }

    internal static bool Usable(DtPoly poly) => poly.GetPolyType() == DtPolyTypes.DT_POLYTYPE_GROUND && (poly.flags & GroundUse) != 0;

    private int WaysIn(int start)
    {
        var ways = 0;
        for (var k = start; k < pieces.Count; k++) if (pieces[k].To != 0) ways++;
        return ways;
    }

    private int AddPoint(Flat at)
    {
        points.Add(at);
        turnings.Add(Turning.Never);
        arriving.Add(-1);
        return points.Count - 1;
    }

    /// <summary>
    /// A corner of Detour's tile. Recast puts them on its grid and Detour stores them in single precision, so the same corner comes out a hair
    /// apart in two tiles: one within a thousandth of a twentieth of a yalm is put on it, any other is taken as it is.
    /// </summary>
    private static Flat At(DtMeshData data, int vertex) => new(OnGrid(data.verts[vertex * 3]), OnGrid(data.verts[vertex * 3 + 2]));

    private static double OnGrid(double v)
    {
        var near = Math.Round(v * 20) / 20;
        return Math.Abs(near - v) < 1e-3 ? near : v;
    }

    /// <summary>
    /// A polygon's ring with the polygon on its left. Recast lays them all the other way round but for a small triangle now and then that folds over
    /// the polygon beside it: put right, its walls no longer follow on from the neighbours', and what lies round its corners can't be told by going
    /// round them. So a way may turn at each: one too many costs time, one too few a way.
    /// </summary>
    private Kind AddRing(DtMeshTile tile, DtPoly poly, long self, long own)
    {
        var n = poly.vertCount;
        double area = 0;
        for (var j = 0; j < n; j++) area += Flat.Cross(points[poly.verts[j]], points[poly.verts[(j + 1) % n]]);
        if (area > 0) for (var j = 0; j < n; j++) folded.Add(points[poly.verts[j]]);
        var kind = Kind.None;
        for (var s = 0; s < n; s++)
        {
            var j = area > 0 ? s : n - 1 - s;
            int a = poly.verts[j], b = poly.verts[(j + 1) % n];
            if (area <= 0) (a, b) = (b, a);
            var next = poly.neis[j];
            if ((next & DtDetour.DT_EXT_LINK) != 0) kind |= AddBorder(tile, poly, j, a, b);
            else pieces.Add(new Piece(a, b, next != 0 && Usable(tile.data.polys[next - 1]) ? own | (long)(next - 1) : 0));
        }
        return kind;
    }

    /// <summary>
    /// An edge on the tile's border: the stretch it shares with each polygon Detour joined it to, from the two edges themselves (Detour keeps
    /// the stretch in 255ths of the edge only), and a wall wherever none is.
    /// </summary>
    private Kind AddBorder(DtMeshTile tile, DtPoly poly, int edge, int a, int b)
    {
        var side = poly.neis[edge] & 0xff;
        var joined = false;
        parts.Clear();
        var alongX = side is 2 or 6;
        double from = Along(points[a]), whole = Along(points[b]) - from;
        double Along(Flat p) => alongX ? p.X : p.Z;
        for (var k = poly.firstLink; k != DtDetour.DT_NULL_LINK; k = tile.links[k].next)
        {
            var link = tile.links[k];
            if (link.edge != edge || link.refs == 0) continue;
            mesh.GetTileAndPolyByRefUnsafe(link.refs, out var other, out var across);
            if (!Usable(across)) continue;
            joined = true;
            for (var m = 0; m < across.vertCount; m++)
            {
                if ((across.neis[m] & DtDetour.DT_EXT_LINK) == 0 || (across.neis[m] & 0xff) != ((side + 4) & 7)) continue;
                var c = (Along(At(other.data, across.verts[m])) - from) / whole;
                var d = (Along(At(other.data, across.verts[(m + 1) % across.vertCount])) - from) / whole;
                var lo = Snapped(Math.Min(c, d));
                var hi = Snapped(Math.Max(c, d));
                if ((hi - lo) * Math.Abs(whole) > Least) parts.Add((lo, hi, link.refs));
            }
        }
        double Snapped(double t) => t * Math.Abs(whole) < Same ? 0 : (1 - t) * Math.Abs(whole) < Same ? 1 : t;
        if (parts.Count == 0) pieces.Add(new Piece(a, b, 0));
        else if (parts.Count == 1 && parts[0] is (0, 1, var only)) pieces.Add(new Piece(a, b, only));
        else AddParts(a, b, Math.Abs(whole));
        return !joined && side <= 7 && !has(new TileCoord(tile.data.header.x + SideX[side], tile.data.header.y + SideZ[side])) ? Kind.Open : Kind.None;
    }

    /// <summary>The edge cut at every end of a shared stretch; where the neighbour has two floors within a step, both are ways on over the same cut.</summary>
    private void AddParts(int a, int b, double whole)
    {
        cuts.Clear();
        cuts.Add(0); cuts.Add(1);
        foreach (var (lo, hi, _) in parts) { cuts.Add(lo); cuts.Add(hi); }
        cuts.Sort();
        int from = a;
        var at = 0.0;
        foreach (var cut in cuts)
        {
            if ((cut - at) * whole < Same) continue;
            var to = cut >= 1 ? b : AddPoint(Flat.Lerp(points[a], points[b], cut));
            var middle = (at + cut) / 2;
            var ways = 0;
            foreach (var (lo, hi, way) in parts)
                if (lo < middle && middle < hi) { pieces.Add(new Piece(from, to, way)); ways++; }
            if (ways == 0) pieces.Add(new Piece(from, to, 0));
            (from, at) = (to, cut);
        }
    }

    /// <summary>The links that can be taken from a polygon: Detour joins it to a link only where the link may be entered from there.</summary>
    private void AddExits(DtMeshTile tile, DtPoly poly, long self, int start)
    {
        var ring = CollectionsMarshal.AsSpan(pieces)[start..];
        for (var k = poly.firstLink; k != DtDetour.DT_NULL_LINK; k = tile.links[k].next)
        {
            var link = tile.links[k].refs;
            if (link == 0) continue;
            mesh.GetTileAndPolyByRefUnsafe(link, out var carrier, out var over);
            if (over.GetPolyType() != DtPolyTypes.DT_POLYTYPE_OFFMESH_CONNECTION) continue;
            var entered = -1;
            long landing = 0;
            for (var e = over.firstLink; e != DtDetour.DT_NULL_LINK; e = carrier.links[e].next)
                if (carrier.links[e].refs == self) entered = carrier.links[e].edge;
                else landing = carrier.links[e].refs;
            // Both ends on this polygon (nothing gained), or the far end over ground that isn't there.
            if (entered is not (0 or 1) || landing == 0) continue;
            mesh.GetTileAndPolyByRefUnsafe(landing, out _, out var ground);
            if (!Usable(ground)) continue;
            exits.Add(new Exit(link, entered, landing, TileView.Onto(ring, CollectionsMarshal.AsSpan(points), Vertex(over.verts[entered])), Vertex(over.verts[1 - entered])));

            Flat Vertex(int v) => new(carrier.data.verts[v * 3], carrier.data.verts[v * 3 + 2]);
        }
    }

    /// <summary>
    /// Says whether a way may turn at the point where a wall or a neighbour's piece comes in, by going round it from polygon to polygon to the
    /// wall that leaves it: a corner when the ground there is more than a half turn wide. A second piece of ground at the same place gets a
    /// point of its own.
    /// </summary>
    private void Turn(int[] rings, long own, int polygon, int at)
    {
        var first = pieces[at];
        var point = first.B;
        if (Within(first.To, own) || pieces[After(rings, polygon, at)].A != point) return;
        var fresh = turnings[point] == Turning.Never && arriving[point] < 0 ? point : AddPoint(points[point]);
        var (p, k) = (polygon, at);
        Piece leaving;
        var wide = 0.0;
        for (var guard = 0; ; guard++)
        {
            var next = After(rings, p, k);
            leaving = pieces[next];
            wide += Wide(points[pieces[k].A], points[point], points[leaving.B]);
            // All of the ring's that meet here: two sheets beyond a border share one stretch of it.
            for (var j = rings[p]; j < rings[p + 1]; j++)
                pieces[j] = pieces[j] with { A = pieces[j].A == point ? fresh : pieces[j].A, B = pieces[j].B == point ? fresh : pieces[j].B };
            if (!Within(leaving.To, own) || guard > 64) break;
            var came = own | (long)p;
            p = (int)(leaving.To - own);
            for (k = rings[p]; k < rings[p + 1]; k++) if (pieces[k].To == came && pieces[k].B == point) break;
            if (k == rings[p + 1]) break;
        }
        arriving[fresh] = polygon * 256 + (at - rings[polygon]);
        if (first.To == 0 && leaving.To == 0)
            turnings[fresh] = Reflex(points[first.A], points[fresh], points[leaving.B], wide) ? Turning.Corner : Turning.Never;
        else
        {
            turnings[fresh] = Turning.Border;
            border = true;
        }
    }

    private int After(int[] rings, int polygon, int piece) => piece + 1 < rings[polygon + 1] ? piece + 1 : rings[polygon];

    private static bool Within(long to, long own) => to != 0 && to - own is >= 0 and < 1L << DtDetour.DT_POLY_BITS;

    /// <summary>How wide a polygon is at a corner of it, as an angle, by the corners before and after.</summary>
    internal static double Wide(Flat before, Flat at, Flat after)
    {
        Flat into = at - before, on = after - at;
        return Math.PI - Math.Atan2(Flat.Cross(into, on), Flat.Dot(into, on));
    }

    /// <summary>
    /// Whether the ground between a wall that comes from <paramref name="a"/> to <paramref name="at"/> and one that goes on to <paramref name="b"/> is more than a half turn wide.
    /// The walls alone can't tell a little from a whole turn and a little (on steep slopes the last polygon round a corner may lie partly over the first): that
    /// <paramref name="wide"/>, all its polygons' angles together, says.
    /// </summary>
    internal static bool Reflex(Flat a, Flat at, Flat b, double wide)
    {
        if (wide > 1.5 * Math.PI) return true;
        Flat into = at - a, on = b - at;
        var turn = Flat.Cross(into, on) / (into.Length * on.Length);
        return turn < -1e-7 || turn < 1e-7 && Flat.Dot(into, on) < 0;
    }
}
