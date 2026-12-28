using System;
using System.Collections.Generic;
using System.Threading;
using DotRecast.Detour;

namespace Provenance.Core.Logic.Nav.Ground.Search;

/// <summary>
/// The views of a map's tiles, each made when a search first comes to its tile and dropped when the tile or one next to it changes (a view
/// holds the ways into its neighbours). Searches ask under the map's shared lock, on as many threads as they like; the map drops views under
/// its exclusive one, so a tile never changes under a search.
/// </summary>
internal sealed class TileViews(DtNavMesh mesh)
{
    /// <summary>The most views kept between searches (about 20 MB, at the 19 KB each measured in zone 614). One search may use more while it runs.</summary>
    internal const int Most = 1024;

    private readonly TileView?[] views = new TileView?[mesh.GetMaxTiles()];
    private readonly object trimming = new();
    private int kept;
    private long clock;

    public int Kept => Volatile.Read(ref kept);

    /// <summary>What the kept views take in memory, near enough.</summary>
    public long Bytes
    {
        get
        {
            var bytes = 0L;
            for (var i = 0; i < views.Length; i++) bytes += Volatile.Read(ref views[i])?.Bytes ?? 0;
            return bytes;
        }
    }

    /// <summary>A number for a search that starts, later ones higher.</summary>
    public long Tick() => Interlocked.Increment(ref clock);

    /// <summary>The view of the tile at a place in Detour's list. Two threads may both make it; the first one's is kept.</summary>
    public TileView Of(int index, TileViewBuilder builder)
    {
        if (Volatile.Read(ref views[index]) is { } known) return known;
        var made = builder.Build(index);
        if (Interlocked.CompareExchange(ref views[index], made, null) is { } first) return first;
        Interlocked.Increment(ref kept);
        return made;
    }

    /// <summary>
    /// A tile was added, replaced or taken out here: its view and its neighbours' go, and what the tiles beyond those know of their corners, for they
    /// name them by the neighbours' points, which a new view may number otherwise. Only under the map's exclusive lock.
    /// </summary>
    public void Drop(TileCoord changed)
    {
        for (var x = -2; x <= 2; x++)
            for (var z = -2; z <= 2; z++)
            {
                if (mesh.GetTileRefAt(changed.X + x, changed.Z + z, 0) is not (not 0 and var held)) continue;
                var index = mesh.GetTileByRef(held).index;
                if (x is >= -1 and <= 1 && z is >= -1 and <= 1) Drop(index);
                else if (views[index] is { } view) Array.Clear(view.Settled);
            }
    }

    private void Drop(int index)
    {
        if (Interlocked.Exchange(ref views[index], null) != null) Interlocked.Decrement(ref kept);
    }

    /// <summary>Lets the views go that were used longest ago, down to three quarters of <see cref="Most"/>, once there are more than that.</summary>
    public void Trim()
    {
        if (Kept <= Most || !Monitor.TryEnter(trimming)) return;
        try
        {
            var held = new List<(long Used, int Index)>();
            for (var i = 0; i < views.Length; i++)
                if (Volatile.Read(ref views[i]) is { } view) held.Add((view.LastUsed, i));
            held.Sort();
            for (var i = 0; i < held.Count - Most * 3 / 4; i++) Drop(held[i].Index);
        }
        finally { Monitor.Exit(trimming); }
    }

    /// <summary>
    /// The one name of the corner at a point on a tile's border (<see cref="TileView.Settled"/>), or -1 (or <see cref="Shore"/>) where the ground round it leaves nothing
    /// to turn round: goes back round the point from polygon to polygon, over the borders, to the wall that comes in at it, and from there on
    /// to the wall that leaves it. The name is the point's in the polygon that first wall belongs to, so every tile gives the corner the same
    /// one. Where the polygons don't fit together, or two sheets of ground go on from one over the same stretch of a border (one may have a wall at
    /// the point and the other none), it is taken as a corner of its own: that costs time, never a way.
    /// </summary>
    public long Settle(int index, TileView view, int point, TileViewBuilder builder)
    {
        var known = Volatile.Read(ref view.Settled[point]);
        if (known != 0) return known;
        known = Named(index, view, point, builder);
        Volatile.Write(ref view.Settled[point], known);
        return known;
    }

    /// <summary>A piece of a ring somewhere on the map.</summary>
    private readonly record struct Place(int Index, TileView View, int Polygon, int Piece)
    {
        public Piece At => View.Pieces[Piece];
        public int Next => Piece + 1 < View.Rings[Polygon + 1] ? Piece + 1 : View.Rings[Polygon];
        public int Before => Piece > View.Rings[Polygon] ? Piece - 1 : View.Rings[Polygon + 1] - 1;
    }

    private const int MostRound = 64;
    /// <summary>For <see cref="Settle"/>: no corner, but water touches the point, and a way that keeps out of that may turn there.</summary>
    internal const long Shore = -2;

    private long Named(int index, TileView view, int point, TileViewBuilder builder)
    {
        var inDoubt = ((long)index << 32) + point + 1;
        var polygon = view.Arriving[point] >> 8;
        var start = new Place(index, view, polygon, view.Rings[polygon] + (view.Arriving[point] & 255));
        var arriving = start;
        var water = false;
        for (var guard = 0; arriving.At.To != 0; guard++)
        {
            water |= (arriving.View.Kinds[arriving.Polygon] & Kind.Water) != 0;
            if (guard > MostRound || Across(arriving, comesIn: false, builder) is not { } twin) return inDoubt;
            var before = twin with { Piece = twin.Before };
            if (before.At.B != twin.At.A) return inDoubt;
            arriving = before;
            if (arriving.View == start.View && arriving.Piece == start.Piece) return water ? Shore : -1;
        }
        var (coming, leaving) = (arriving, arriving with { Piece = arriving.Next });
        var wide = 0.0;
        for (var guard = 0; ; guard++)
        {
            if (guard > MostRound) return inDoubt;
            wide += TileViewBuilder.Wide(coming.View.Points[coming.At.A], leaving.View.Points[leaving.At.A], leaving.View.Points[leaving.At.B]);
            water |= (leaving.View.Kinds[leaving.Polygon] & Kind.Water) != 0;
            if (leaving.At.To == 0) break;
            if (Across(leaving, comesIn: true, builder) is not { } twin) return inDoubt;
            (coming, leaving) = (twin, twin with { Piece = twin.Next });
            if (leaving.At.A != twin.At.B) return inDoubt;
        }
        var corner = arriving.At.B;
        return TileViewBuilder.Reflex(arriving.View.Points[arriving.At.A], arriving.View.Points[corner], leaving.View.Points[leaving.At.B], wide)
            ? ((long)arriving.Index << 32) + corner + 1 : water ? Shore : -1;
    }

    /// <summary>
    /// The same stretch seen from the polygon on its other side, where <paramref name="comesIn"/> asks for the one that comes in at the point
    /// the piece leaves from, else for the one that leaves from the point the piece comes in at. Null when that side has none that fits, or either
    /// polygon shares the stretch with another one as well.
    /// </summary>
    private Place? Across(Place from, bool comesIn, TileViewBuilder builder)
    {
        if (Forks(from)) return null;
        var piece = from.At;
        var point = from.View.Points[comesIn ? piece.A : piece.B];
        var self = mesh.GetPolyRefBase(mesh.GetTile(from.Index)) | (long)from.Polygon;
        DtDetour.DecodePolyId(piece.To, out _, out var index, out var polygon);
        var view = index == from.Index ? from.View : Of(index, builder);
        for (var k = view.Rings[polygon]; k < view.Rings[polygon + 1]; k++)
        {
            var twin = view.Pieces[k];
            if (twin.To == self && Flat.Distance(view.Points[comesIn ? twin.B : twin.A], point) < TileViewBuilder.Same)
                return new Place(index, view, polygon, k) is var place && Forks(place) ? null : place;
        }
        return null;
    }

    /// <summary>Whether the very same stretch leads into another polygon too: both are in the ring, one after the other.</summary>
    private static bool Forks(Place place)
    {
        Piece at = place.At, next = place.View.Pieces[place.Next], before = place.View.Pieces[place.Before];
        return next.A == at.A && next.B == at.B || before.A == at.A && before.B == at.B;
    }
}
