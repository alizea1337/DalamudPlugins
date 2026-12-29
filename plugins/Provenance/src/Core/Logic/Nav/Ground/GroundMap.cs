using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Numerics;
using System.Threading;
using DotRecast.Core.Numerics;
using DotRecast.Detour;
using Provenance.Core.Logic.Nav.Ground.Search;
using Provenance.Core.Logic.Nav.Move;

namespace Provenance.Core.Logic.Nav.Ground;

/// <summary>
/// A polygon a flood out from a point reached (<see cref="GroundMap.CostsFrom(Vector3, float, float, IReadOnlyList{FloodLink})"/>): what
/// getting into it cost (the search's yalms: length, swimming and links at their costs), where it was entered, its bounds across and its
/// corners across, in order (a Detour polygon is convex; null: only its bounds are known).
/// </summary>
public readonly record struct FloodPolygon(float Cost, Vector3 Entry, Vector2 Low, Vector2 High, IReadOnlyList<Vector2>? Corners = null)
{
    /// <summary>
    /// The way here took a link of the zone (<see cref="FloodLink"/>): the cost of the walk up to the first one, in the search's yalms (the
    /// rest of <see cref="Cost"/> is the links and the walks after them). Null: no link taken, all of it walked.
    /// </summary>
    public float? BeforeLinks { get; init; }
}

/// <summary>
/// One of the zone's links (a lift, a ferry, a shard: not part of the ground map) as a flood takes it: from the ground at
/// <see cref="From"/> (put on the map within <see cref="GroundMap.FloodLinkAcross"/>: the holder often stands off the ground) to the
/// ground at <see cref="To"/>, for <see cref="Cost"/> in the search's yalms. A link into a building is taken only as the last one, as the
/// link search takes it (<c>LinkPlanner</c>): no link is taken after it.
/// </summary>
public readonly record struct FloodLink(Vector3 From, Vector3 To, float Cost, bool IntoBuilding = false);

/// <summary>How well the tiles of a map join at their borders (<see cref="GroundMap.CheckBorders"/>).</summary>
/// <param name="PortalEdges">Polygon edges on a tile border with a built tile that holds ground on the other side.</param>
/// <param name="Joined">Of those, the edges joined to the neighbour along their whole length.</param>
/// <param name="PartlyJoined">Joined along part of their length only.</param>
/// <param name="Unjoined">Not joined at all.</param>
/// <param name="Broken">
/// Of the edges not wholly joined, those with walkable ground just across the border in the neighbour at the same
/// height: true gaps a path can't cross. The rest end where the ground ends anyway (a floor that stops a cell or two
/// past the border, which one tile keeps as a sliver and the other drops).
/// </param>
/// <param name="BrokenLength">The length of the broken edges, in yalms.</param>
/// <param name="Gaps">The broken edges, for pictures.</param>
internal sealed record BorderCheck(int PortalEdges, int Joined, int PartlyJoined, int Unjoined, int Broken, float BrokenLength, IReadOnlyList<(Vector3 A, Vector3 B)> Gaps);

/// <summary>
/// The ground map of a zone: the tiles built so far, joined into one mesh, and the questions asked of it (nearest
/// walkable point, paths, straight walks, heights). Tiles are added and removed while the map is in use; every
/// question takes a shared lock and every change an exclusive one (a <see cref="ReaderWriterLockSlim"/>), so many
/// questions run at once and a change waits for them. The lock lets no new question past a waiting change, so while one
/// waits the small questions of the game's frame wait too, for as long as the longest search running: a map in use is
/// changed with <see cref="TryAdd"/> and <see cref="TryRemove"/>. Each question that runs gets its own Detour query
/// object from a small pool (Detour's are not thread-safe).
/// </summary>
/// <remarks>
/// The search is Detour's A*: a polygon costs its length (times <see cref="GroundSettings.SwimCost"/> on water) and
/// the estimate to the goal is the straight distance (times 0.999), so the estimate never exceeds the true cost and
/// the search heads straight for the goal instead of spreading out.
/// </remarks>
public sealed partial class GroundMap : IDisposable
{
    private const int MaxPathPolygons = 16384;
    private const int MaxCorners = 4096;
    private const int MaxRayPolygons = 1024;

    // Detour's sides of a tile, as a polygon's border edge names them: 0 = +X, 2 = +Z, 4 = -X, 6 = -Z.
    private static readonly int[] SideX = { 1, 1, 0, -1, -1, -1, 0, 1 };
    private static readonly int[] SideZ = { 0, 1, 1, 1, 0, -1, -1, -1 };

    private readonly DtNavMesh mesh = new();
    private readonly ReaderWriterLockSlim gate = new(LockRecursionPolicy.NoRecursion);
    private readonly Dictionary<TileCoord, (GroundTile Tile, long Ref)> tiles = new();
    private readonly Dictionary<TileCoord, long> changes = new();
    private long revision;
    internal long Revision => Volatile.Read(ref revision);

    internal IReadOnlyList<TileCoord> ChangesSince(ref long since)
    {
        if (Revision == since) return Array.Empty<TileCoord>();
        gate.EnterReadLock();
        try
        {
            var changed = new List<TileCoord>();
            foreach (var (coord, at) in changes)
                if (at > since) changed.Add(coord);
            since = Revision;
            return changed;
        }
        finally { gate.ExitReadLock(); }
    }
    private readonly ConcurrentBag<Searcher> searchers = new();
    private ImmutableHashSet<uint> rejectedLinks = ImmutableHashSet<uint>.Empty;
    /// <summary>Every question's filter when no <see cref="NavRules"/> are given.</summary>
    private readonly NavFilter filter;
    /// <summary>Walked ground only: no water tops (for landing, and the step from water onto a floor).</summary>
    private readonly NavFilter walkFilter;
    /// <summary>Floods of a single floor include swimming and walk-overs. A reachable ledge is still another floor.</summary>
    private readonly NavFilter floorFilter;

    /// <param name="maxTiles">How many tiles the map can hold at once (Detour sets room aside for each).</param>
    public GroundMap(GroundSettings settings, int maxTiles = 1 << 14)
    {
        Settings = settings;
        if (settings.SwimCost < 1) throw new ArgumentException("Swimming can't cost less than walking: the search would lose its way.", nameof(settings));
        var init = new DtNavMeshParams { orig = RcVec3f.Zero, tileWidth = settings.TileSize, tileHeight = settings.TileSize, maxTiles = maxTiles, maxPolys = 1 << DtDetour.DT_POLY_BITS };
        mesh.Init(init, settings.VertsPerPoly);
        filter = new NavFilter(settings);
        walkFilter = new NavFilter(settings, walkOnly: true);
        floorFilter = new NavFilter(settings, rules: new NavRules { Links = GroundLinkUse.WalkOver });
    }

    public GroundSettings Settings { get; }

    private volatile WaySearch waySearch = WaySearches.Default;

    /// <summary>Which search answers <see cref="FindPath"/> from the next question on. Any thread may change it while others ask.</summary>
    public WaySearch WaySearch
    {
        get => waySearch;
        set => waySearch = value;
    }

    /// <summary>
    /// Where the map says for the log that its any-angle search failed; Detour answers then. Without it (tests, tools) the error is thrown on:
    /// nobody would learn of it.
    /// </summary>
    internal Action<string>? Report { get; set; }

    /// <summary>For tests: makes the any-angle search fail.</summary>
    internal bool FailAnyAngle { get; set; }

    /// <summary>The character missed this crossing. Every following search in this visit avoids it, through tile rebuilds.</summary>
    internal void RejectLink(uint link) => ImmutableInterlocked.Update(ref rejectedLinks, static (set, id) => set.Add(id), link);

    /// <summary>How many tiles the map holds (empty ones too).</summary>
    public int Count
    {
        get
        {
            gate.EnterReadLock();
            try { return tiles.Count; }
            finally { gate.ExitReadLock(); }
        }
    }

    /// <summary>Whether the tile has been added (an empty one counts: it is known to hold no ground).</summary>
    public bool Has(TileCoord tile)
    {
        gate.EnterReadLock();
        try { return tiles.ContainsKey(tile); }
        finally { gate.ExitReadLock(); }
    }

    /// <summary>The tiles the map holds, as they are now.</summary>
    public List<TileCoord> Tiles()
    {
        gate.EnterReadLock();
        try { return new List<TileCoord>(tiles.Keys); }
        finally { gate.ExitReadLock(); }
    }

    /// <summary>The tile at a place, or null.</summary>
    public GroundTile? Tile(TileCoord tile)
    {
        gate.EnterReadLock();
        try { return tiles.TryGetValue(tile, out var at) ? at.Tile : null; }
        finally { gate.ExitReadLock(); }
    }

    /// <summary>
    /// The tiles held inside a box of tiles, by rows of x then z, read in one look at the map (one shared lock, so a builder
    /// changing tiles meanwhile can't make the answer half old and half new, and thousands of tiles don't queue thousands of times).
    /// </summary>
    public List<(TileCoord Coord, GroundTile Tile)> TilesIn(TileCoord low, TileCoord high)
    {
        var found = new List<(TileCoord, GroundTile)>();
        gate.EnterReadLock();
        try
        {
            for (var x = low.X; x <= high.X; x++)
                for (var z = low.Z; z <= high.Z; z++)
                    if (tiles.TryGetValue(new TileCoord(x, z), out var at)) found.Add((new TileCoord(x, z), at.Tile));
        }
        finally { gate.ExitReadLock(); }
        return found;
    }

    /// <summary>Whether Detour joined both ends of this authored link to walking polygons in the loaded tiles.</summary>
    internal bool LinkJoined(GroundLink link) => JoinedLinkEnds(link).HasValue;

    /// <summary>The two vertices after Detour fitted the link to the walking surfaces, in authored order.</summary>
    internal (Vector3 From, Vector3 To)? JoinedLinkEnds(GroundLink link)
    {
        gate.EnterReadLock();
        try
        {
            if (!tiles.TryGetValue(Settings.TileOf(link.From), out var entry) || entry.Ref == 0) return null;
            var tile = mesh.GetTileByRef(entry.Ref);
            if (tile?.data?.offMeshCons == null) return null;
            foreach (var connection in tile.data.offMeshCons)
            {
                if ((uint)connection.userId != link.Id) continue;
                var ends = 0;
                var poly = tile.data.polys[connection.poly];
                for (var k = poly.firstLink; k != DtDetour.DT_NULL_LINK; k = tile.links[k].next)
                {
                    var end = tile.links[k];
                    if (end.refs == 0 || end.edge > 1) continue;
                    mesh.GetTileAndPolyByRefUnsafe(end.refs, out var groundTile, out var ground);
                    if (walkFilter.PassFilter(end.refs, groundTile, ground)) ends |= 1 << end.edge;
                }
                return ends == 3 ? (Corner(tile.data, poly.verts[0]), Corner(tile.data, poly.verts[1])) : null;
            }
            return null;
        }
        finally { gate.ExitReadLock(); }
    }

    /// <summary>
    /// Adds a tile, in place of any tile already at its place. A tile can be in one map at a time (Detour keeps the
    /// links between polygons in the tile itself).
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Detour wouldn't take the tile or failed while joining it. The map is left without a tile at that place (any old
    /// one is gone too) and the neighbours as they were, so the place can be filled again later.
    /// </exception>
    public void Add(GroundTile tile) => TryAdd(tile, Timeout.Infinite);

    /// <summary>
    /// <see cref="Add"/> once the map is free, waiting at most <paramref name="wait"/> milliseconds for it: false, and nothing changed, when
    /// questions still had it. With no wait it never stands in line, which would hold back every new question.
    /// </summary>
    internal bool TryAdd(GroundTile tile, int wait = 0)
    {
        if (!gate.TryEnterWriteLock(wait)) return false;
        try
        {
            if (tile.Owner != null && !ReferenceEquals(tile.Owner, this)) throw new InvalidOperationException($"Tile {tile.Coord} is already part of another map.");
            if (tiles.TryGetValue(tile.Coord, out var old))
            {
                if (ReferenceEquals(old.Tile, tile)) return true;
                RemoveLocked(tile.Coord, old);
                if (old.Tile.Fingerprint != tile.Fingerprint)
                    changes[tile.Coord] = Interlocked.Increment(ref revision);
            }
            long reference = 0;
            if (tile.Data != null)
            {
                // A tile saved before tiles kept room for all their links gets it here.
                GroundTile.MakeRoomForLinks(tile.Data);
                DtStatus status;
                try { status = mesh.AddTile(tile.Data, 0, 0, out reference); }
                catch (Exception e)
                {
                    // DotRecast throws halfway through joining: the tile is in its mesh and the neighbours hold links to it.
                    TakeOutHalfAdded(tile.Data);
                    if (old.Tile != null) changes[tile.Coord] = Interlocked.Increment(ref revision);
                    Forget(tile.Coord);
                    throw new InvalidOperationException($"Detour failed while adding tile {tile.Coord} ({e.GetType().Name}: {e.Message}); it is left out.", e);
                }
                if (status.Failed()) throw new InvalidOperationException($"Detour would not take tile {tile.Coord} (status {status.Value:X}).");
            }
            tiles[tile.Coord] = (tile, reference);
            tile.Owner = this;
            Forget(tile.Coord);
            return true;
        }
        finally { gate.ExitWriteLock(); }
    }

    /// <summary>Takes a tile out; false when there was none.</summary>
    public bool Remove(TileCoord tile)
    {
        gate.EnterWriteLock();
        try { return TakeOut(tile); }
        finally { gate.ExitWriteLock(); }
    }

    /// <summary><see cref="Remove"/> as <see cref="TryAdd"/> adds: false when questions still had the map (true also when there was no tile to take out).</summary>
    internal bool TryRemove(TileCoord tile, int wait = 0)
    {
        if (!gate.TryEnterWriteLock(wait)) return false;
        try
        {
            TakeOut(tile);
            return true;
        }
        finally { gate.ExitWriteLock(); }
    }

    private bool TakeOut(TileCoord tile)
    {
        if (!tiles.TryGetValue(tile, out var old)) return false;
        RemoveLocked(tile, old);
        changes[tile] = Interlocked.Increment(ref revision);
        return true;
    }

    /// <summary>Removes what Detour kept of a tile it failed on; Detour's removal also frees the neighbours' links into it.</summary>
    private void TakeOutHalfAdded(DtMeshData data)
    {
        var half = mesh.GetTileRefAt(data.header.x, data.header.y, data.header.layer);
        if (half != 0 && ReferenceEquals(mesh.GetTileByRef(half)?.data, data)) mesh.RemoveTile(half);
    }

    private void RemoveLocked(TileCoord coord, (GroundTile Tile, long Ref) old)
    {
        Forget(coord); // While Detour still has the tile: its place in the list may go to another one.
        if (old.Ref != 0) mesh.RemoveTile(old.Ref);
        old.Tile.Owner = null;
        tiles.Remove(coord);
    }

    /// <summary>
    /// The point of the ground map nearest <paramref name="point"/> within a box of the given half sizes, or null when
    /// there is none (or the tiles there are not built). With <paramref name="walkOnly"/> the top of water doesn't
    /// count: only ground a character stands on (where a mount lands, the step out of water onto a floor).
    /// </summary>
    public Vector3? Nearest(Vector3 point, float halfXz, float halfY, bool walkOnly = false)
        => Read((point, halfXz, halfY, walkOnly), static (map, s, q) => map.Locate(s, q.point, q.halfXz, q.halfY, out _, out var at, q.walkOnly) ? at : (Vector3?)null);

    /// <summary>
    /// The height of the ground map straight under or over (x, z): of the polygons the upright line through the point
    /// meets, the one whose height there is nearest <paramref name="nearY"/>, within <paramref name="within"/> above or
    /// below it; null where there is none. With <paramref name="walkOnly"/> the top of water doesn't count.
    /// </summary>
    public float? HeightAt(float x, float z, float nearY, float within = 4f, bool walkOnly = false)
        => Read((x, z, nearY, within, walkOnly), static (map, s, q) => map.Height(s, q.x, q.z, q.nearY, q.within, q.walkOnly, out _));

    private float? Height(Searcher s, float x, float z, float nearY, float within, bool walkOnly, out long polygon)
    {
        var centre = new RcVec3f(x, nearY, z);
        var found = Collect(s, centre, new RcVec3f(0.01f, within, 0.01f), walkOnly ? walkFilter : filter);
        float? best = null;
        polygon = 0;
        for (var i = 0; i < found; i++)
        {
            // Only a polygon the line goes through has a height there.
            if (s.Query.GetPolyHeight(s.Box[i], centre, out var height).Failed() || MathF.Abs(height - nearY) > within) continue;
            if (best == null || MathF.Abs(height - nearY) < MathF.Abs(best.Value - nearY))
            {
                best = height;
                polygon = s.Box[i];
            }
        }
        return best;
    }

    /// <summary>
    /// Whether one can walk in a straight line from <paramref name="a"/> to <paramref name="b"/> without leaving the
    /// ground map (both are first put on the ground within a yalm across and a character's height up or down).
    /// </summary>
    public bool Walkable(Vector3 a, Vector3 b)
        => Read((a, b), static (map, s, q) => map.Straight(s, q.a, q.b));

    /// <summary>
    /// Whether one can walk in a straight line from <paramref name="a"/> to <paramref name="b"/> itself: the ground map goes on to b, not
    /// only to somewhere within a yalm of it (<see cref="Walkable"/>). For a step that ends there without another look at the ground. One
    /// cell of slack lets a character pressed against a wall, a little off the map, step along it; even on the diagonal that is less than
    /// the room the map keeps from a real edge (<see cref="GroundSettings.AgentRadius"/>).
    /// </summary>
    public bool WalkableTo(Vector3 a, Vector3 b)
        => Read((a, b), static (map, s, q) => map.Straight(s, q.a, q.b, endReach: map.Settings.CellSize));

    /// <summary>A turn the character can walk at the supplied X/Z coordinates and floor heights, without snapping either end.</summary>
    public bool GroundTurnClear(Vector3 from, Vector3 to)
        => Read((from, to), static (map, s, q) => map.TurnClear(s, q.from, q.to));

    /// <summary>
    /// Whether a whole line of corners can be walked: each piece as <see cref="GroundTurnClear"/> answers it, all under one
    /// look at the map. False for fewer than two corners.
    /// </summary>
    public bool GroundPathClear(IReadOnlyList<Vector3> points)
        => points.Count >= 2 && Read(points, static (map, s, q) =>
        {
            for (var i = 1; i < q.Count; i++)
                if (!map.TurnClear(s, q[i - 1], q[i])) return false;
            return true;
        });

    private bool TurnClear(Searcher s, Vector3 start, Vector3 goal)
        => WalkHeight(s, start, goal) is { } y && MathF.Abs(y - goal.Y) <= Settings.AgentClimb;

    /// <summary>Height reached by following the walkable surface from start to the exact X/Z of goal.</summary>
    internal float? WalkHeight(Vector3 start, Vector3 goal)
        => Read((start, goal), static (map, s, q) => map.WalkHeight(s, q.start, q.goal));

    private float? WalkHeight(Searcher s, Vector3 start, Vector3 goal)
    {
        if (!tiles.ContainsKey(Settings.TileOf(start)) || !tiles.ContainsKey(Settings.TileOf(goal))) return null;
        if (Height(s, start.X, start.Z, start.Y, Settings.AgentClimb, true, out var first) is not { } floor) return null;
        var end = Rc(goal);
        var status = s.Query.Raycast(first, Rc(start with { Y = floor }), end, walkFilter,
            out var t, out _, s.Ray, out var count, MaxRayPolygons);
        // Detour casts in X/Z. Check the floor it reached, including its exact border at a tile seam.
        return status.Succeeded() && !status.Has(DtStatus.DT_BUFFER_TOO_SMALL) && t == float.MaxValue && count > 0
            && s.Query.ClosestPointOnPoly(s.Ray[count - 1], end, out var reached, out _).Succeeded()
            && reached.X == end.X && reached.Z == end.Z ? reached.Y : null;
    }

    /// <summary>
    /// A point's ground for the room questions is looked for this far above or below it, and this far across (a corner of a
    /// path lies on the map's edge, where the polygon under it can be missed by a rounding error).
    /// </summary>
    private const float RoomRise = 1.5f, RoomAcross = 0.1f;

    /// <summary>The ground under, over or (within <see cref="RoomAcross"/>) beside a point, walkable only, and its polygon.</summary>
    private bool RoomGround(Searcher s, Vector3 point, out long polygon, out Vector3 at)
    {
        polygon = 0;
        at = default;
        return tiles.ContainsKey(Settings.TileOf(point)) && Locate(s, point, RoomAcross, RoomRise, out polygon, out at, walkOnly: true);
    }

    /// <summary>
    /// The ground under, over or right beside <paramref name="point"/> (<see cref="RoomGround"/>) and how far, across, the nearest
    /// edge of walkable ground is from it, up to <paramref name="reach"/> (Detour's distance to the wall, over the polygons
    /// joined to the point's within that reach). The edge sits <see cref="GroundSettings.AgentRadius"/> or a little more
    /// inside the real wall. Water's edge counts as a wall. Null off the map or where its tile isn't built.
    /// </summary>
    public WallRoom? WallDistance(Vector3 point, float reach)
        => Read((point, reach), static (map, s, q) =>
        {
            if (!(q.reach > 0) || !map.RoomGround(s, q.point, out var polygon, out var at)) return (WallRoom?)null;
            var status = s.Query.FindDistanceToWall(polygon, Rc(at), q.reach, map.walkFilter, out var distance, out _, out _);
            if (status.Failed() || !float.IsFinite(distance)) return null;
            return new WallRoom(at, Math.Clamp(distance, 0f, q.reach));
        });

    /// <summary>
    /// How much room a stretch has to either side: a level ray each way across it (<see cref="SideRoom.LeftOf"/>) from the
    /// middle of every piece of at most <see cref="SideRoom.ProbeStep"/> yalms, to the edge of walkable ground, each at most
    /// <paramref name="reach"/>; the least of each side. Detour casts in X/Z, so a ray may run on up a ramp. Null when a
    /// probe finds no ground under it (or its tile isn't built), or for a stretch with no length across.
    /// </summary>
    public SideRoom? FreeWidth(Vector3 from, Vector3 to, float reach)
        => Read((from, to, reach), static (map, s, q) =>
        {
            var flat = new Vector3(q.to.X - q.from.X, 0, q.to.Z - q.from.Z);
            var left = SideRoom.LeftOf(flat);
            if (!(q.reach > 0) || left == Vector3.Zero) return (SideRoom?)null;
            var probes = SideRoom.Probes(flat.Length());
            float leastLeft = q.reach, leastRight = q.reach;
            // Each probe's ground is followed along the surface from the one before, from the stretch's start: a stretch over a hump
            // or a hollow has its ground far from the straight line between its ends.
            if (!map.RoomGround(s, q.from, out var polygon, out var at)) return null;
            for (var k = 0; k < probes; k++)
            {
                if (!map.Follow(s, ref polygon, ref at, Vector3.Lerp(q.from, q.to, (k + 0.5f) / probes))) return null;
                if (map.Room(s, polygon, at, left, q.reach) is not { } l || map.Room(s, polygon, at, -left, q.reach) is not { } r) return null;
                leastLeft = MathF.Min(leastLeft, l);
                leastRight = MathF.Min(leastRight, r);
            }
            return new SideRoom(leastLeft, leastRight);
        });

    /// <summary>
    /// A line of points put on the ground and checked as a whole, under one look at the map: every point between the ends
    /// takes the height of the ground under it, followed along the surface from the point before (from the first point's
    /// ground), so a line over a hump, through a hollow or under an upper floor stays on its own ground; every such point and
    /// the middle of every piece between two of them lies at least <paramref name="clearance"/> off the edge of walkable ground; and the line so
    /// placed can be walked (<see cref="GroundPathClear"/>). The ends are kept as they are. Null where any of it fails.
    /// </summary>
    public IReadOnlyList<Vector3>? GroundCurve(IReadOnlyList<Vector3> points, float clearance)
        => points.Count < 2 ? null : Read((points, clearance), static (map, s, q) =>
        {
            var (line, keep) = q;
            if (!map.RoomGround(s, line[0], out var polygon, out var at)) return (IReadOnlyList<Vector3>?)null;
            var placed = new Vector3[line.Count];
            placed[0] = line[0];
            placed[^1] = line[^1];
            for (var i = 1; i < line.Count; i++)
            {
                // The middle of the piece, then its end. The first and the last piece touch the line's ends, which may lie on
                // the map's edge (a path's corner): their middles are followed over but not held to the clearance.
                var inner = i > 1 && i < line.Count - 1;
                if (!map.Follow(s, ref polygon, ref at, (line[i - 1] + line[i]) / 2) || inner && !map.Keeps(s, polygon, at, keep)) return null;
                if (i == line.Count - 1) break;
                if (!map.Follow(s, ref polygon, ref at, line[i]) || !map.Keeps(s, polygon, at, keep)) return null;
                placed[i] = at;
            }
            for (var i = 1; i < placed.Length; i++)
                if (!map.TurnClear(s, placed[i - 1], placed[i])) return null;
            return placed;
        });

    /// <summary>
    /// The walking cost from <paramref name="goal"/> to each of <paramref name="points"/>, in yalms, from one flood out over the
    /// walkable ground joined on foot to the goal's within <paramref name="reach"/> (Detour's <c>FindPolysAroundCircle</c>, under one
    /// read lock): the walk along the flood's own corridor to the polygon a point lies on, pulled straight (Detour's straight path
    /// over that corridor, no further search), so the length of a real walk that way; at least the shortest walk, and the same in
    /// all but odd cases where the flood's portal-to-portal costs took a longer corridor. Null for a point outside the flood or off
    /// the map; null for all where the goal is off the map or its tile isn't built.
    /// </summary>
    public IReadOnlyList<float?>? WalkCosts(Vector3 goal, IReadOnlyList<Vector3> points, float reach)
        => Read((goal, points, reach), static (map, s, q) =>
        {
            if (!(q.reach > 0) || !map.RoomGround(s, q.goal, out var start, out var from)) return (IReadOnlyList<float?>?)null;
            var (refs, parents) = (s.Flood, s.FloodParents);
            if (s.Query.FindPolysAroundCircle(start, Rc(from), q.reach, map.walkFilter, refs, parents, s.FloodCosts, out var count, refs.Length).Failed())
                return null;
            var parentOf = new Dictionary<long, long>(count);
            for (var i = 0; i < count; i++) parentOf[refs[i]] = parents[i];
            var answer = new float?[q.points.Count];
            for (var i = 0; i < answer.Length; i++)
            {
                if (!map.RoomGround(s, q.points[i], out var polygon, out var at) || !parentOf.ContainsKey(polygon)) continue;
                // The corridor back to the goal's polygon, then from the goal outwards.
                var length = 0;
                for (var p = polygon; p != 0 && length < s.Path.Length && parentOf.TryGetValue(p, out var parent); p = parent) s.Path[length++] = p;
                if (length == 0 || s.Path[length - 1] != start) continue;
                Array.Reverse(s.Path, 0, length);
                var corridor = s.Path.AsSpan(0, length);
                if (s.Query.FindStraightPath(Rc(from), Rc(at), corridor, length, s.Straight, out var n, MaxCorners, 0).Failed() || n == 0) continue;
                var walked = 0f;
                for (var k = 1; k < n; k++) walked += Vector3.Distance(V(s.Straight[k - 1].pos), V(s.Straight[k].pos));
                answer[i] = walked;
            }
            return answer;
        });

    /// <summary>
    /// A random point of walkable ground strictly inside the circle of <paramref name="radius"/> round <paramref name="centre"/>
    /// (across), on the centre's own ground: Detour's <c>FindRandomPointWithinCircle</c>, which takes only polygons joined on foot
    /// to the centre's within the circle and cuts each to the circle (its "around" sibling can land outside), from a generator
    /// seeded with <paramref name="seed"/> (the same seed and map, the same point). The point must also lie at most
    /// <paramref name="rise"/> above or below the centre's ground. Null off the map, where its tile isn't built, or where the
    /// point drawn misses either rule (a caller draws again with another seed).
    /// </summary>
    public Vector3? RandomPointWithin(Vector3 centre, float radius, float rise, ulong seed)
        => Read((centre, radius, rise, seed), static (map, s, q) =>
        {
            if (!(q.radius > 0) || !map.RoomGround(s, q.centre, out var polygon, out var at)) return (Vector3?)null;
            var status = s.Query.FindRandomPointWithinCircle(polygon, Rc(at), q.radius, map.walkFilter, new SeededDraws(q.seed), out var drawn, out var point);
            if (status.Failed() || drawn == 0 || s.Query.ClosestPointOnPoly(drawn, point, out var onGround, out _).Failed()) return null;
            var p = V(onGround);
            var across = Vector2.Distance(new Vector2(p.X, p.Z), new Vector2(at.X, at.Z));
            return across < q.radius && MathF.Abs(p.Y - at.Y) <= q.rise ? p : null;
        });

    /// <summary>Detour's random numbers from a seed (SplitMix64): the same on every PC and .NET version.</summary>
    private sealed class SeededDraws(ulong seed) : DotRecast.Core.IRcRand
    {
        private ulong state = seed;

        private ulong Bits()
        {
            var z = state += 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }

        public double NextDouble() => (Bits() >> 11) * (1.0 / (1UL << 53));
        public float Next() => (Bits() >> 40) * (1f / (1 << 24));
        public int NextInt32() => (int)(Bits() >> 33);
    }

    /// <summary>Whether a point of the ground lies at least <paramref name="clearance"/> off the edge of walkable ground.</summary>
    private bool Keeps(Searcher s, long polygon, Vector3 at, float clearance)
    {
        if (!(clearance > 0)) return true;
        var status = s.Query.FindDistanceToWall(polygon, Rc(at), clearance, walkFilter, out var distance, out _, out _);
        return status.Succeeded() && float.IsFinite(distance) && distance >= clearance - 0.01f;
    }

    /// <summary>
    /// Moves a point of the ground (its polygon and place) along the surface to above or below <paramref name="target"/> across:
    /// a level ray over the walkable polygons to it, the ground there the polygon it ends on. Where the ray is stopped (a corner
    /// of a path lies on the map's edge, and a line from it may graze that edge), the target's own ground near the height
    /// reached is taken. False where neither finds ground.
    /// </summary>
    private bool Follow(Searcher s, ref long polygon, ref Vector3 at, Vector3 target)
    {
        var end = new Vector3(target.X, at.Y, target.Z);
        var status = s.Query.Raycast(polygon, Rc(at), Rc(end), walkFilter, out var t, out _, s.Ray, out var count, MaxRayPolygons);
        if (status.Succeeded() && !status.Has(DtStatus.DT_BUFFER_TOO_SMALL) && t == float.MaxValue && count > 0
            && s.Query.ClosestPointOnPoly(s.Ray[count - 1], Rc(end), out var reached, out _).Succeeded())
        {
            polygon = s.Ray[count - 1];
            at = V(reached);
            return true;
        }
        if (!RoomGround(s, end, out var near, out var there)) return false;
        polygon = near;
        at = there;
        return true;
    }

    /// <summary>How far a level ray from a point of the ground runs before it leaves walkable ground, up to <paramref name="reach"/>.</summary>
    private float? Room(Searcher s, long polygon, Vector3 at, Vector3 direction, float reach)
    {
        var status = s.Query.Raycast(polygon, Rc(at), Rc(at + direction * reach), walkFilter, out var t, out _, s.Ray, out _, MaxRayPolygons);
        if (status.Failed()) return null;
        return t == float.MaxValue ? reach : Math.Clamp(t, 0f, 1f) * reach;
    }

    /// <param name="endReach">The end is put on ground at most this far from it across; the start may lie a yalm off the map.</param>
    private bool Straight(Searcher s, Vector3 a, Vector3 b, bool walkOnly = false, float endReach = 1f)
    {
        var reach = walkOnly ? 0.05f : 1f;
        if (!Locate(s, a, reach, Settings.AgentHeight, out var from, out var start, walkOnly)) return false;
        if (!Locate(s, b, MathF.Min(reach, endReach), Settings.AgentHeight, out var to, out var end, walkOnly)) return false;
        if (walkOnly && (MathF.Abs(start.Y - a.Y) > Settings.AgentClimb || MathF.Abs(end.Y - b.Y) > Settings.AgentClimb)) return false;
        // One polygon has no gaps. A ray of a few centimetres along the map's own border can miss it, and says no at random.
        if (from == to) return true;
        var status = s.Query.Raycast(from, Rc(start), Rc(end), walkOnly ? walkFilter : filter, out var t, out _, s.Ray, out var count, MaxRayPolygons);
        if (status.Failed() || t != float.MaxValue || count == 0) return false;
        var last = s.Ray[count - 1];
        if (last == to) return true;
        // The ray ignores height: make sure it ended on the same floor as b.
        return s.Query.GetPolyHeight(last, Rc(end), out var height).Succeeded() && MathF.Abs(height - end.Y) <= Settings.AgentClimb;
    }

    /// <summary>
    /// How many polygons can be walked to from the ground nearest <paramref name="point"/> (within a yalm across and a
    /// character's height up or down), counting up to <paramref name="limit"/>; 0 off the map. Tells a little island
    /// (the top of a crate, the closed space round a crystal) from the stretch of ground a place belongs to.
    /// </summary>
    internal int Reachable(Vector3 point, int limit = 100_000) => Island(point, limit, null);

    /// <summary>
    /// Whether the ground nearest <paramref name="point"/> is a small island of its own: fewer polygons joined on foot
    /// than a closed pocket has (<see cref="PocketLimit"/>). False off the map.
    /// </summary>
    public bool SmallIsland(Vector3 point, float maxSpan = float.PositiveInfinity) => Island(point, PocketLimit, null, maxSpan) is > 0 and < PocketLimit;

    /// <summary>
    /// The corners of every polygon on the island <see cref="Reachable"/> counts (up to <paramref name="limit"/>
    /// polygons), for the bench's look at where two islands come closest.
    /// </summary>
    internal List<Vector3> IslandCorners(Vector3 point, int limit = 100_000)
    {
        var corners = new List<Vector3>();
        Island(point, limit, corners);
        return corners;
    }

    /// <summary>
    /// Every polygon joined on the ground (walked or swum) to the ground nearest <paramref name="point"/> (within a yalm
    /// across and <paramref name="upDown"/> up or down, so from a flight too) whose centre lies within
    /// <paramref name="reach"/> of it across, at most <paramref name="limit"/>, handed to <paramref name="sink"/> under the
    /// map's shared lock: for drawing the ground round the character, without the islands nobody gets to from there (a
    /// stream sunk between walls, the top of a crate).
    /// </summary>
    public void JoinedAround(Vector3 point, float reach, int limit, PolygonSink sink, float upDown = 2f)
        => Read((point, reach, limit, sink, upDown), static (map, s, q) => map.Joined(s, q.point, q.reach, q.limit, q.sink, q.upDown));

    /// <summary>The flood's own buffers, kept from one call to the next (one flood at a time: the overlay's).</summary>
    private readonly object joinedGate = new();
    private readonly HashSet<long> joinedSeen = new();
    private readonly Queue<long> joinedQueue = new();

    private int Joined(Searcher s, Vector3 point, float reach, int limit, PolygonSink sink, float upDown)
    {
        if (!Locate(s, point, 1f, MathF.Max(upDown, Settings.AgentHeight), out var start, out _)) return 0;
        lock (joinedGate) return Joined(start, point, reach, limit, sink);
    }

    private int Joined(long start, Vector3 point, float reach, int limit, PolygonSink sink)
    {
        var seen = joinedSeen;
        var queue = joinedQueue;
        seen.Clear();
        queue.Clear();
        seen.Add(start);
        queue.Enqueue(start);
        Span<Vector3> corners = stackalloc Vector3[DtDetour.DT_VERTS_PER_POLYGON];
        var sent = 0;
        while (queue.Count > 0 && sent < limit)
        {
            mesh.GetTileAndPolyByRefUnsafe(queue.Dequeue(), out var tile, out var poly);
            for (var v = 0; v < poly.vertCount; v++) corners[v] = Corner(tile.data, poly.verts[v]);
            sink(corners[..poly.vertCount], (GroundFlags)poly.flags);
            sent++;
            for (var k = poly.firstLink; k != DtDetour.DT_NULL_LINK; k = tile.links[k].next)
            {
                var next = tile.links[k].refs;
                if (next == 0 || seen.Contains(next)) continue;
                mesh.GetTileAndPolyByRefUnsafe(next, out var nextTile, out var nextPoly);
                if (!floorFilter.PassFilter(next, nextTile, nextPoly)) continue;
                var centre = Vector2.Zero;
                for (var v = 0; v < nextPoly.vertCount; v++)
                {
                    var c = Corner(nextTile.data, nextPoly.verts[v]);
                    centre += new Vector2(c.X, c.Z);
                }
                centre /= Math.Max(1, (int)nextPoly.vertCount);
                if (Vector2.DistanceSquared(centre, new Vector2(point.X, point.Z)) > reach * reach) continue;
                seen.Add(next);
                queue.Enqueue(next);
            }
        }
        return sent;
    }

    private int Island(Vector3 point, int limit, List<Vector3>? corners, float maxSpan = float.PositiveInfinity)
        => Read((point, limit, corners, maxSpan), static (map, s, q) => map.Flood(s, q.point, q.limit, q.corners, q.maxSpan));

    private int Flood(Searcher s, Vector3 point, int limit, List<Vector3>? corners, float maxSpan)
    {
        {
            if (!Locate(s, point, 1f, Settings.AgentHeight, out var start, out _)) return 0;
            var seen = new HashSet<long> { start };
            var queue = new Queue<long>();
            queue.Enqueue(start);
            var low = new Vector3(float.PositiveInfinity);
            var high = new Vector3(float.NegativeInfinity);
            while (queue.Count > 0 && seen.Count < limit)
            {
                mesh.GetTileAndPolyByRefUnsafe(queue.Dequeue(), out var tile, out var poly);
                if (corners != null || float.IsFinite(maxSpan))
                {
                    for (var v = 0; v < poly.vertCount; v++)
                    {
                        var vertex = Corner(tile.data, poly.verts[v]);
                        corners?.Add(vertex);
                        low = Vector3.Min(low, vertex);
                        high = Vector3.Max(high, vertex);
                    }
                    // A broad island is already too big for a step aside, even with very few polygons.
                    if (high.X - low.X > maxSpan || high.Z - low.Z > maxSpan) return limit;
                }
                for (var k = poly.firstLink; k != DtDetour.DT_NULL_LINK; k = tile.links[k].next)
                {
                    var next = tile.links[k].refs;
                    if (next == 0 || seen.Contains(next)) continue;
                    mesh.GetTileAndPolyByRefUnsafe(next, out var nextTile, out var nextPoly);
                    if (!floorFilter.PassFilter(next, nextTile, nextPoly)) continue;
                    seen.Add(next);
                    queue.Enqueue(next);
                }
            }
            return Math.Min(seen.Count, limit);
        }
    }

    /// <summary>One step a search can take: from a polygon (or link) to the next, with a point in each.</summary>
    internal readonly record struct Step(long Ref, DtMeshTile Tile, DtPoly Poly, long NextRef, DtMeshTile NextTile, DtPoly NextPoly, RcVec3f From, RcVec3f To);

    /// <summary>Every step from a polygon to a neighbour (links included) the map holds now: for the filter's tests.</summary>
    internal List<Step> Steps() => Read(0, static (map, _, _) => map.AllSteps());

    private List<Step> AllSteps()
    {
        var steps = new List<Step>();
        foreach (var (tile, reference) in tiles.Values)
        {
            if (tile.Data == null || reference == 0) continue;
            var meshTile = mesh.GetTileByRef(reference);
            if (meshTile?.data == null) continue;
            var baseRef = mesh.GetPolyRefBase(meshTile);
            for (var i = 0; i < meshTile.data.header.polyCount; i++)
            {
                var poly = meshTile.data.polys[i];
                for (var k = poly.firstLink; k != DtDetour.DT_NULL_LINK; k = meshTile.links[k].next)
                {
                    var next = meshTile.links[k].refs;
                    if (next == 0) continue;
                    mesh.GetTileAndPolyByRefUnsafe(next, out var nextTile, out var nextPoly);
                    steps.Add(new Step(baseRef | (long)i, meshTile, poly, next, nextTile, nextPoly, Rc(Centre(meshTile, poly)), Rc(Centre(nextTile, nextPoly))));
                }
            }
        }
        return steps;
    }

    private static Vector3 Centre(DtMeshTile tile, DtPoly poly)
    {
        var sum = Vector3.Zero;
        for (var v = 0; v < poly.vertCount; v++) sum += Corner(tile.data, poly.verts[v]);
        return sum / Math.Max(1, poly.vertCount);
    }

    /// <summary>
    /// A path on the ground from <paramref name="from"/> to <paramref name="to"/>. Both are first put on the ground:
    /// the nearest walkable point within <paramref name="reachXz"/> across and <paramref name="reachY"/> up or down.
    /// The path ends at the goal's point on the ground when it is reached, and otherwise at the reachable point
    /// nearest the goal, with <see cref="GroundPath.End"/> saying why.
    /// </summary>
    /// <param name="rules">The caller's link selection and additional costs.</param>
    public GroundPath FindPath(Vector3 from, Vector3 to, float reachXz = 3f, float reachY = 5f, NavRules? rules = null)
    {
        var rejected = Volatile.Read(ref rejectedLinks);
        if (!rejected.IsEmpty)
        {
            var provided = rules ?? NavRules.None;
            rules = provided with { BadLinks = provided.BadLinks is { } extra ? rejected.Union(extra) : rejected };
        }
        var result = Read((from, to, reachXz, reachY, rules), static (map, s, q) =>
        {
            var path = map.Search(s, q.from, q.to, q.reachXz, q.reachY, q.rules, out var failedAt);
            return (path, failedAt);
        });
        if (rules != null && (rules.StepCosts != null || rules.Learned != null))
            result.path.ApplyCosts(rules);
        if (result.path.SearchGaveUp)
            rules?.Report?.Invoke($"The any-angle search gave up on the ground from {NavText.Where(from)} to {NavText.Where(to)}; Detour's search answered.");
        if (result.failedAt is { } spot)
        {
            result.path.CrossesRepeatedSpot = true;
            rules?.Report?.Invoke($"No way found round {NavText.Where(spot.Position)} ({spot.Cause}) on the ground from {NavText.Where(from)} to {NavText.Where(to)}.");
        }
        return result.path;
    }

    private GroundPath Search(Searcher s, Vector3 from, Vector3 to, float reachXz, float reachY, NavRules? rules, out StuckSpot? failedAt)
    {
        failedAt = null;
        // Start and goal are put on the ground by the plain filter (links aren't polygons one stands on); the search
        // itself keeps to the rules.
        var filter = rules == null || rules == NavRules.None ? this.filter
            : new NavFilter(Settings, false, rules, null, rules.Avoid is { } avoid ? Under(s, avoid) : null);
        if (!Locate(s, from, reachXz, reachY, out var startRef, out var start))
        {
            var missing = MissingAround(from, reachXz);
            return missing.Count > 0 ? new GroundPath(PathEnd.NeedsTiles, needed: missing) : new GroundPath(PathEnd.StartOffMesh);
        }
        if (!Locate(s, to, reachXz, reachY, out var goalRef, out var goal))
        {
            var missing = MissingAround(to, reachXz);
            return missing.Count > 0 ? new GroundPath(PathEnd.NeedsTiles, needed: missing) : new GroundPath(PathEnd.GoalOffMesh);
        }

        var anyAngle = waySearch == WaySearch.Polyanya;
        s.GaveUp = false;
        var way = AnyAngleIfItCan(ref anyAngle, s, startRef, start, goalRef, goal, filter, rules)
            ?? RoundStuck(s, ByDetour(s, to, reachXz, reachY, startRef, start, goalRef, goal, filter, rules, anyAngle), startRef, start, rules);
        way.Path.SearchGaveUp = s.GaveUp;
        if (rules?.Learned?.Crossings(way.Path) is { Count: > 0 } crossings) failedAt = crossings[0];
        return way.Path;
    }

    /// <summary>
    /// A way that crosses spots one got stuck at over and over goes round them: along another corridor, else with a bend. The way itself where
    /// it crosses none, or where neither is found.
    /// </summary>
    private Way RoundStuck(Searcher s, in Way way, long startRef, Vector3 start, NavRules? rules)
    {
        if (rules?.Learned is not { } learned || learned.Crossings(way.Path) is not { Count: > 0 } crossings) return way;
        var soft = way.Path;
        var retry = RetryFilter(s, rules, way.Count, crossings);
        var corridor = s.Path.AsSpan(0, way.Count).ToArray();
        var attempt = s.Query.FindPath(startRef, way.EndRef, Rc(start), Rc(way.End), retry, s.Path, out var retryCount, MaxPathPolygons);
        if (attempt.Succeeded() && retryCount > 0 && s.Path[retryCount - 1] == way.EndRef)
        {
            var alternate = new GroundPath(soft.End, Corners(s, start, way.End, retryCount, out var retryLinks), soft.Needed, retryCount, soft.Searched, retryLinks);
            if (alternate.Corners.Count >= 2 && Vector3.DistanceSquared(alternate.Corners[^1], soft.Corners[^1]) < 0.01f
                && learned.Crossings(alternate).Count == 0) return way with { Path = alternate, Count = retryCount };
        }
        corridor.CopyTo(s.Path, 0);
        return BendAround(s, soft, crossings, rules) is { } bent ? way with { Path = bent } : way;
    }

    /// <summary>A way found: its corridor lies in the searcher's path, <paramref name="Count"/> polygons long, and ends on <paramref name="EndRef"/> at <paramref name="End"/>.</summary>
    private readonly record struct Way(GroundPath Path, int Count, long EndRef, Vector3 End);

    /// <summary>
    /// The way by Detour's search and its repair, or as near as it comes to the goal. With <paramref name="anyAngle"/> the goal's stand-in (see
    /// inside) is given to the any-angle search first.
    /// </summary>
    private Way ByDetour(Searcher s, Vector3 to, float reachXz, float reachY, long startRef, Vector3 start, long goalRef, Vector3 goal, NavFilter filter,
        NavRules? rules, bool anyAngle)
    {
        var status = s.Query.FindPath(startRef, goalRef, Rc(start), Rc(goal), filter, s.Path, out var count, MaxPathPolygons);
        if (status.Failed() || count == 0) return new Way(new GroundPath(PathEnd.Unreachable), 0, 0, goal);
        var reached = s.Path[count - 1] == goalRef;
        // The goal's nearest floor may be a closed pocket (the hollow inside a rock): then the goal is the nearest floor
        // joined to the start instead, when there is one within reach of it and at most <see cref="JoinedRise"/> above or below it.
        if (!reached && LocateJoined(s, to, reachXz, reachY, startRef, out var joinedRef, out var joined) && joinedRef != goalRef
            && MathF.Abs(joined.Y - to.Y) <= JoinedRise
            // Only a small starting island beside and above the requested floor is suspect.
            // Keep pockets directly below the start's floor, with the same slack as Locate.
            && (joined.Y - to.Y <= GroundPath.BesideAbove || joined.Y - goal.Y <= Settings.AgentClimb
                || MathF.Abs(joined.X - to.X) <= 1e-3f && MathF.Abs(joined.Z - to.Z) <= 1e-3f
                || Closed(joinedRef, PocketLimit) == null))
        {
            if (AnyAngleIfItCan(ref anyAngle, s, startRef, start, joinedRef, joined, filter, rules) is { } better) return better;
            var again = s.Query.FindPath(startRef, joinedRef, Rc(start), Rc(joined), filter, s.Path, out var joinedCount, MaxPathPolygons);
            if (again.Succeeded() && joinedCount > 0 && s.Path[joinedCount - 1] == joinedRef)
            {
                goalRef = joinedRef;
                goal = joined;
                count = joinedCount;
                reached = true;
            }
            else s.Query.FindPath(startRef, goalRef, Rc(start), Rc(goal), filter, s.Path, out count, MaxPathPolygons);
        }
        var endRef = s.Path[count - 1];
        var end = goal;
        if (!reached && s.Query.ClosestPointOnPoly(endRef, Rc(goal), out var closest, out _).Succeeded()) end = V(closest);
        // Missing tiles and island size come from the search towards the original goal. The retry
        // targets the end already reached, so even a partial path keeps its endpoint and status.
        var needed = reached ? null : MissingFromSearch(s, goal);
        var reason = reached ? PathEnd.Complete : needed!.Count > 0 ? PathEnd.NeedsTiles : PathEnd.Unreachable;
        return Pulled(s, reason, needed, count, start, endRef, end, filter, rules);
    }

    /// <summary>The way along the corridor Detour's search has just found, pulled tight, and repaired where it reaches the goal on foot.</summary>
    private Way Pulled(Searcher s, PathEnd reason, List<TileCoord>? needed, int count, Vector3 start, long endRef, Vector3 end, NavFilter filter, NavRules? rules)
    {
        var searched = s.Query.GetNodePool().GetNodeCount();
        var corners = Corners(s, start, end, count, out var links);
        var soft = new GroundPath(reason, corners, needed, count, searched, links);
        if (reason == PathEnd.Complete && links == null && rules?.Avoid == null && Repaired(s, start, end, filter, rules, soft, count) is { } repaired)
            (soft, count) = repaired;
        return new Way(soft, count, endRef, end);
    }

    /// <summary>
    /// Detour's search measures each step between the middles of polygon edges, so where big polygons meet round a post it can
    /// pick the corridor round the post's far side (29.4 yalms walked where 25.1 were clear, the personnel officer in Ul'dah;
    /// Detour's any-angle option gave the same corridor there). Where the pulled walk between two corners at most
    /// <see cref="RepairAhead"/> apart runs at least <see cref="RepairGap"/> longer than the straight line between them, a
    /// second search between just those two corners is spliced into the corridor, and the whole corridor is pulled again; the
    /// result is kept when it walks at least <see cref="RepairSaving"/> shorter, over walked ground with no links, to the same end.
    /// The corners stay Detour's own (offset and curved later like any other), unlike a straight join between two corners.
    /// </summary>
    private (GroundPath Path, int Count)? Repaired(Searcher s, Vector3 start, Vector3 end, IDtQueryFilter filter, NavRules? rules,
        GroundPath first, int count)
    {
        // A corridor that swims somewhere is left as it is: a repair is kept only over walked ground.
        if (!PlainWalk(s.Path, count)) return null;
        var best = first;
        var bestPrice = Price(first, rules);
        var bestCount = count;
        var searches = 0;
        var where = new List<int>();
        var placed = false;
        for (var i = 0; i + 2 < best.Corners.Count && searches < RepairSearches; i++)
        {
            for (var j = Math.Min(best.Corners.Count - 1, i + RepairAhead); j >= i + 2 && searches < RepairSearches; j--)
            {
                var c = best.Corners;
                var along = 0f;
                for (var k = i; k < j; k++) along += Vector3.Distance(c[k], c[k + 1]);
                if (along - Vector3.Distance(c[i], c[j]) < RepairGap) continue;
                if (!placed && !(placed = Places(s, c, bestCount, where))) return Taken();
                var from = where[i];
                var to = where[j];
                if (to <= from) continue;
                var room = MaxPathPolygons - from - (bestCount - to - 1);
                if (room <= 1) continue;
                searches++;
                // The corridor up to corner i, the new search between the two corners, then the corridor after corner j.
                Array.Copy(s.Path, s.Kept, from);
                var found = s.Query.FindPath(s.Path[from], s.Path[to], Rc(c[i]), Rc(c[j]), filter, s.Kept.AsSpan(from, room), out var middle, room);
                if (found.Failed() || found.Has(DtStatus.DT_PARTIAL_RESULT) || middle == 0 || s.Kept[from + middle - 1] != s.Path[to]) continue;
                // Most second searches find the same way: only a shorter walk between the two corners is worth pulling the whole corridor again.
                // (Walked measures on the polygons, the corners on the detail heights: half the saving is the margin between the two.)
                if (Walked(s, c[i], c[j], s.Kept.AsSpan(from, middle)) > along - RepairSaving / 2) continue;
                // A new way that comes back through a polygon of the corridor before or after it would make the corridor turn back on itself.
                if (!PlainWalk(s.Kept.AsSpan(from, middle)) || Revisits(s, from, middle, to, bestCount)) continue;
                var length = from + middle + (bestCount - to - 1);
                Array.Copy(s.Path, to + 1, s.Kept, from + middle, bestCount - to - 1);
                (s.Path, s.Kept) = (s.Kept, s.Path);
                var corners = Corners(s, start, end, length, out var links);
                if (links == null && corners.Count >= 2 && Vector3.DistanceSquared(corners[^1], first.Corners[^1]) < 0.01f
                    && new GroundPath(first.End, corners, first.Needed, length, first.Searched, null) is var candidate
                    && candidate.Length <= best.Length - RepairSaving
                    // The filter's extra costs (learned stuck spots, the zone's step costs) count as in the search, and a learned
                    // stuck spot the first way went round is never crossed.
                    && Price(candidate, rules) is var price && price <= bestPrice - RepairSaving
                    && rules?.Learned?.Crossings(candidate) is not { Count: > 0 })
                {
                    best = candidate;
                    bestPrice = price;
                    bestCount = length;
                    placed = false;
                    i = Math.Max(-1, i - RepairAhead - 1); // Look again from a little before the new corners, not from the start.
                    break;
                }
                (s.Path, s.Kept) = (s.Kept, s.Path);
            }
        }
        return Taken();

        (GroundPath, int)? Taken() => ReferenceEquals(best, first) ? null : (best, bestCount);
    }

    /// <summary>A walk's length and the rules' extra costs on its steps (as <see cref="GroundPath.ApplyCosts"/> adds them).</summary>
    private static float Price(GroundPath path, NavRules? rules)
    {
        var price = path.Length;
        if (rules == null) return price;
        for (var i = 1; i < path.Corners.Count; i++) price += rules.Extra(path.Corners[i - 1], path.Corners[i]);
        return price;
    }

    /// <summary>
    /// Whether a new middle (<see cref="Searcher.Kept"/> from <paramref name="from"/>, <paramref name="middle"/> long, its last polygon
    /// the corridor's at <paramref name="to"/>) passes through a polygon the corridor holds before <paramref name="from"/> or after <paramref name="to"/>.
    /// </summary>
    private static bool Revisits(Searcher s, int from, int middle, int to, int count)
    {
        var inside = new HashSet<long>();
        for (var k = 0; k < middle; k++) inside.Add(s.Kept[from + k]);
        for (var k = 0; k < from; k++) if (inside.Contains(s.Path[k])) return true;
        for (var k = to + 1; k < count; k++) if (inside.Contains(s.Path[k])) return true;
        return false;
    }

    /// <summary>How far the pulled walk from <paramref name="a"/> to <paramref name="b"/> along a corridor is; infinite when it can't be pulled.</summary>
    private static float Walked(Searcher s, Vector3 a, Vector3 b, Span<long> corridor)
    {
        var status = s.Query.FindStraightPath(Rc(a), Rc(b), corridor, corridor.Length, s.Straight, out var n, MaxCorners, 0);
        if (status.Failed() || status.Has(DtStatus.DT_BUFFER_TOO_SMALL) || n == 0) return float.PositiveInfinity;
        var length = 0f;
        for (var k = 1; k < n; k++) length += Vector3.Distance(V(s.Straight[k - 1].pos), V(s.Straight[k].pos));
        return length;
    }

    /// <summary>
    /// Where in the corridor each pulled corner lies (the polygon the funnel entered there; the last corner the corridor's end),
    /// into <paramref name="where"/>. False when the corners aren't the corridor's pulled corners.
    /// </summary>
    private bool Places(Searcher s, IReadOnlyList<Vector3> corners, int count, List<int> where)
    {
        where.Clear();
        var status = s.Query.FindStraightPath(Rc(corners[0]), Rc(corners[^1]), s.Path.AsSpan(0, count), count, s.Straight, out var n, MaxCorners,
            DtStraightPathOptions.DT_STRAIGHTPATH_AREA_CROSSINGS);
        if (status.Failed() || status.Has(DtStatus.DT_BUFFER_TOO_SMALL) || n != corners.Count) return false;
        var at = 0;
        for (var k = 0; k < n; k++)
        {
            var reference = s.Straight[k].refs;
            if (reference == 0 || k == n - 1) { where.Add(count - 1); continue; }
            while (at < count && s.Path[at] != reference) at++;
            if (at == count) return false;
            where.Add(at);
        }
        return true;
    }

    /// <summary>A repair (<see cref="Repaired"/>) looks at two corners at most this many corners apart.</summary>
    private const int RepairAhead = 4;
    /// <summary>A repair looks only where the walk between the two corners runs at least this many yalms longer than the straight line.</summary>
    private const float RepairGap = 1f;
    /// <summary>A repaired corridor is kept when its walk is at least this many yalms shorter.</summary>
    private const float RepairSaving = 0.5f;
    /// <summary>At most this many second searches for one path.</summary>
    private const int RepairSearches = 12;

    /// <summary>Whether a corridor runs over walked ground only: no water and no link.</summary>
    private bool PlainWalk(long[] path, int count) => PlainWalk(path.AsSpan(0, count));

    private bool PlainWalk(ReadOnlySpan<long> path)
    {
        foreach (var reference in path)
        {
            mesh.GetTileAndPolyByRefUnsafe(reference, out _, out var poly);
            if (poly.GetPolyType() == DtPolyTypes.DT_POLYTYPE_OFFMESH_CONNECTION || poly.GetArea() == GroundTileBuilder.DetourWater) return false;
        }
        return true;
    }

    /// <summary>The polygons a line to keep away from runs through (<see cref="AvoidLine.Samples"/>), each found under a point of it.</summary>
    private HashSet<long> Under(Searcher s, AvoidLine line)
    {
        var polygons = new HashSet<long>();
        foreach (var p in line.Samples())
            if (Locate(s, p, 0.5f, Settings.AgentClimb + 0.5f, out var reference, out _)) polygons.Add(reference);
        return polygons;
    }

    // A wide corridor can be the only one across multiple tiles. Keep unaffected corners and links,
    // and try at most two sides for each group of failures on a contiguous stretch of walking.
    private GroundPath? BendAround(Searcher s, GroundPath path, List<StuckSpot> crossings, NavRules rules)
    {
        var points = new List<Vector3> { path.Corners[0] };
        var links = new List<GroundCrossing>();
        var here = new List<StuckSpot>();
        var nextLink = 0;
        var bends = 0;
        for (var i = 0; i + 1 < path.Corners.Count; i++)
        {
            var start = path.Corners[i];
            var end = path.Corners[i + 1];
            if (nextLink < path.Links.Count && path.Links[nextLink].Corner == i)
                links.Add(path.Links[nextLink++] with { Corner = points.Count - 1 });
            else
            {
                here.Clear();
                foreach (var spot in crossings)
                    if (StuckRouteCosts.CrossesOnFoot(spot, start, end)) here.Add(spot);
                if (here.Count > 0)
                {
                    if (++bends > 16) return null;
                    // An original corner inside the spot cannot be kept. Include the next ordinary segment.
                    while (i + 2 < path.Corners.Count && (nextLink >= path.Links.Count || path.Links[nextLink].Corner != i + 1)
                        && here.Exists(spot => Vector3.DistanceSquared(spot.Position, end) <= StuckRouteCosts.Radius * StuckRouteCosts.Radius))
                    {
                        i++;
                        var next = path.Corners[i + 1];
                        foreach (var spot in crossings)
                            if (!here.Contains(spot) && StuckRouteCosts.CrossesOnFoot(spot, end, next)) here.Add(spot);
                        end = next;
                    }
                    if (LocalBend(s, start, end, here, rules) is not { } bend) return null;
                    points.Add(bend.Enter);
                    points.Add(bend.Leave);
                }
            }
            points.Add(end);
        }
        var result = new GroundPath(path.End, points, path.Needed, path.Polygons, path.Searched, links);
        return rules.Learned!.Crossings(result).Count == 0 ? result : null;
    }

    private (Vector3 Enter, Vector3 Leave)? LocalBend(Searcher s, Vector3 start, Vector3 goal, List<StuckSpot> crossings, NavRules rules)
    {
        var forward = goal - start;
        forward.Y = 0;
        var length = forward.Length();
        if (length < 0.001f) return null;
        forward /= length;
        var side = new Vector3(-forward.Z, 0, forward.X);
        var lo = float.MaxValue;
        var hi = float.MinValue;
        var left = float.MaxValue;
        var right = float.MinValue;
        foreach (var spot in crossings)
        {
            var offset = spot.Position - start;
            var along = Vector3.Dot(offset, forward);
            var across = Vector3.Dot(offset, side);
            lo = Math.Min(lo, along);
            hi = Math.Max(hi, along);
            left = Math.Min(left, across);
            right = Math.Max(right, across);
        }
        const float clearance = StuckRouteCosts.Radius + 0.5f;
        (Vector3, Vector3)? best = null;
        var bestCost = float.MaxValue;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var across = attempt == 0 ? left - clearance : right + clearance;
            if (!OnFloor(lo - clearance, across, out var enter) || !OnFloor(hi + clearance, across, out var leave)
                || !Straight(s, start, enter, true) || !Straight(s, enter, leave, true) || !Straight(s, leave, goal, true)) continue;
            var path = new GroundPath(PathEnd.Complete, [start, enter, leave, goal]);
            if (rules.Learned!.Crossings(path).Count != 0) continue;
            var cost = path.Length;
            for (var i = 1; i < path.Corners.Count; i++)
            {
                var a = path.Corners[i - 1];
                var b = path.Corners[i];
                cost += rules.Learned.Extra(a, b) + (rules.StepCosts?.Extra(a, b) ?? 0);
            }
            if (cost < bestCost) { best = (enter, leave); bestCost = cost; }
        }
        return best;

        bool OnFloor(float along, float across, out Vector3 on)
        {
            var t = Math.Clamp(along / length, 0, 1);
            return Locate(s, Vector3.Lerp(start, goal, t) + side * across, 0.05f, Settings.AgentHeight, out _, out on, walkOnly: true);
        }
    }

    /// <summary>Limit the second search's directional refusals to polygons used by the first, actually at the spot.</summary>
    private NavFilter RetryFilter(Searcher s, NavRules rules, int count, List<StuckSpot> crossings)
    {
        var corridor = new HashSet<long>();
        var links = new List<(long Ref, uint Id, bool Walked, Vector3 Start, Vector3 End)>();
        for (var i = 0; i < count; i++)
        {
            var reference = s.Path[i];
            corridor.Add(reference);
            mesh.GetTileAndPolyByRefUnsafe(reference, out var tile, out var poly);
            if (poly.GetPolyType() == DtPolyTypes.DT_POLYTYPE_OFFMESH_CONNECTION)
                links.Add((reference, NavFilter.LinkId(tile, poly), GroundTileBuilder.KindOfArea(poly.GetArea()) == LinkKind.WalkOver,
                    Corner(tile.data, poly.verts[0]), Corner(tile.data, poly.verts[1])));
        }
        var directions = new Dictionary<long, List<Vector3>>();
        var reach = new RcVec3f(StuckRouteCosts.Radius);
        foreach (var spot in crossings)
        {
            var direction = Heading.Direction(spot.Heading);
            foreach (var link in links)
            {
                var delta = link.End - link.Start;
                if (spot.Link != 0 ? spot.Link == link.Id : link.Walked && StuckRouteCosts.Near(spot.Position, link.Start, delta, delta.LengthSquared()))
                    Add(link.Ref, direction);
            }
            if (spot.Link != 0) continue;
            var point = Rc(spot.Position);
            var found = Collect(s, point, reach, filter);
            for (var j = 0; j < found; j++)
            {
                var reference = s.Box[j];
                if (corridor.Contains(reference) && s.Query.ClosestPointOnPoly(reference, point, out var near, out _).Succeeded()
                    && Vector3.DistanceSquared(V(near), spot.Position) <= StuckRouteCosts.Radius * StuckRouteCosts.Radius)
                    Add(reference, direction);
            }
        }
        return new NavFilter(Settings, false, rules, directions);

        void Add(long reference, Vector3 direction)
        {
            if (!directions.TryGetValue(reference, out var list)) directions.Add(reference, list = new());
            list.Add(direction);
        }
    }

    /// <summary>
    /// The corridor pulled tight into corners, each set on the true height of the ground (the detail mesh), and the
    /// corners where a link starts.
    /// </summary>
    private List<Vector3> Corners(Searcher s, Vector3 start, Vector3 end, int count, out List<GroundCrossing>? links)
    {
        var corners = new List<Vector3>();
        links = null;
        var first = 0;
        // The funnel can omit the off-mesh flag when the character already stands at its endpoint.
        // Pull each walking corridor independently and keep the actual connection between the two.
        for (var i = 1; i < count; i++)
        {
            mesh.GetTileAndPolyByRefUnsafe(s.Path[i], out var tile, out var poly);
            if (poly.GetPolyType() != DtPolyTypes.DT_POLYTYPE_OFFMESH_CONNECTION) continue;
            var entered = -1;
            for (var k = poly.firstLink; k != DtDetour.DT_NULL_LINK; k = tile.links[k].next)
            {
                if (tile.links[k].refs == s.Path[i - 1]) { entered = tile.links[k].edge; break; }
            }
            if (entered is not (0 or 1)) return [];
            var far = 1 - entered;
            var on = Corner(tile.data, poly.verts[entered]);
            var off = Corner(tile.data, poly.verts[far]);
            var connection = tile.data.offMeshCons[poly.index - tile.data.header.offMeshBase];
            var kind = GroundTileBuilder.KindOfArea(poly.GetArea());
            // Detour snaps both vertices to its eroded polygons. The mover needs the key point and
            // landing proved against the physical scene; ordinary walk-overs keep their snapped ends.
            var measured = kind is LinkKind.Jump or LinkKind.Drop;
            var from = measured ? V(connection.pos[entered]) : on;
            if (!Pull(first, i, start, on, from)) return [];
            if (i == count - 1) return corners; // The partial corridor has no floor beyond this crossing.
            (links ??= []).Add(new(corners.Count - 1, (uint)connection.userId, kind));
            corners.Add(measured ? V(connection.pos[far]) : off);
            start = off;
            first = i + 1;
        }
        return Pull(first, count, start, end, null) ? corners : [];

        bool Pull(int begin, int past, Vector3 a, Vector3 b, Vector3? exactEnd)
        {
            var corridor = s.Path.AsSpan(begin, past - begin);
            var status = s.Query.FindStraightPath(Rc(a), Rc(b), corridor, corridor.Length, s.Straight, out var n, MaxCorners,
                DtStraightPathOptions.DT_STRAIGHTPATH_AREA_CROSSINGS);
            if (status.Failed() || n == 0 || status.Has(DtStatus.DT_BUFFER_TOO_SMALL)) return false;
            var skip = corners.Count > 0 ? 1 : 0; // The previous crossing already contributed the first point.
            for (var j = skip; j < n; j++)
            {
                var corner = s.Straight[j];
                var at = V(corner.pos);
                var reference = corner.refs != 0 ? corner.refs : corridor[^1];
                if (s.Query.GetPolyHeight(reference, corner.pos, out var height).Succeeded()) at.Y = height;
                corners.Add(j == n - 1 ? exactEnd ?? at : at);
            }
            if (n == skip && exactEnd is { } target && corners[^1] != target) corners.Add(target);
            return true;
        }
    }

    /// <summary>
    /// The tiles not built yet that the search came to the edge of: every border edge of a polygon it reached that
    /// leads into a tile the map doesn't have. Ranked by the cost to that polygon plus the straight distance on to the
    /// goal, the same order the search itself would have gone on in.
    /// </summary>
    private List<TileCoord> MissingFromSearch(Searcher s, Vector3 goal)
    {
        var best = new Dictionary<TileCoord, float>();
        foreach (var node in s.Query.GetNodePool().AsEnumerable())
        {
            if (node.id == 0) continue;
            mesh.GetTileAndPolyByRefUnsafe(node.id, out var tile, out var poly);
            if (tile?.data?.header == null || poly == null) continue;
            var score = node.cost + Vector3.Distance(V(node.pos), goal);
            for (var j = 0; j < poly.vertCount; j++)
            {
                var nei = poly.neis[j];
                if ((nei & DtDetour.DT_EXT_LINK) == 0) continue;
                var side = nei & 0xff;
                if (side > 7) continue;
                var next = new TileCoord(tile.data.header.x + SideX[side], tile.data.header.y + SideZ[side]);
                if (tiles.ContainsKey(next)) continue;
                if (!best.TryGetValue(next, out var known) || score < known) best[next] = score;
            }
        }
        var list = new List<TileCoord>(best.Keys);
        list.Sort((p, q) => best[p].CompareTo(best[q]));
        return list;
    }

    /// <summary>The tiles under a square round a point that are not built, nearest first.</summary>
    private List<TileCoord> MissingAround(Vector3 point, float half)
    {
        var lo = Settings.TileOf(point.X - half, point.Z - half);
        var hi = Settings.TileOf(point.X + half, point.Z + half);
        var list = new List<TileCoord>();
        for (var z = lo.Z; z <= hi.Z; z++)
            for (var x = lo.X; x <= hi.X; x++)
                if (!tiles.ContainsKey(new TileCoord(x, z))) list.Add(new TileCoord(x, z));
        var mine = Settings.TileOf(point);
        list.Sort((p, q) => (Math.Abs(p.X - mine.X) + Math.Abs(p.Z - mine.Z)).CompareTo(Math.Abs(q.X - mine.X) + Math.Abs(q.Z - mine.Z)));
        return list;
    }

    /// <summary>
    /// The nearest point of the map inside the box round <paramref name="point"/>, by Detour's own measure: a polygon
    /// the point stands over counts as no distance at all when it lies within a step (the climb) below or above, so
    /// the floor under a character beats the nearer edge of a ledge beside it; otherwise the straight distance.
    /// Detour's own query also answers with points far outside the box (the nearest point of any polygon whose
    /// bounds touch it); here only points inside the box count.
    /// </summary>
    private bool Locate(Searcher s, Vector3 point, float halfXz, float halfY, out long reference, out Vector3 at, bool walkOnly = false)
    {
        var centre = Rc(point);
        var found = Collect(s, centre, new RcVec3f(halfXz, halfY, halfXz), walkOnly ? walkFilter : filter);
        reference = 0;
        at = default;
        var best = float.PositiveInfinity;
        const float slack = 1e-3f;
        var climb = Settings.AgentClimb;
        for (var i = 0; i < found; i++)
        {
            s.Query.ClosestPointOnPoly(s.Box[i], centre, out var near, out var over);
            var p = V(near);
            if (MathF.Abs(p.X - point.X) > halfXz + slack || MathF.Abs(p.Z - point.Z) > halfXz + slack || MathF.Abs(p.Y - point.Y) > halfY + slack) continue;
            float d;
            if (over)
            {
                var off = MathF.Abs(p.Y - point.Y) - climb;
                d = off > 0 ? off * off : 0;
            }
            else d = Vector3.DistanceSquared(p, point);
            if (d >= best) continue;
            best = d;
            reference = s.Box[i];
            at = p;
        }
        return reference != 0;
    }

    /// <summary>A closed patch of ground smaller than this (polygons) is a pocket when the character isn't on it.</summary>
    private const int PocketLimit = 256;

    /// <summary>A goal on a pocket is taken to the floor joined to the start only this far above or below it (a floor the player stands on).</summary>
    private const float JoinedRise = 2.5f;

    /// <summary>
    /// The walkable point nearest <paramref name="point"/> within the box, of ground joined to where the character
    /// stands at <paramref name="from"/>: a closed pocket of ground (the hollow inside a rock, which the map keeps as
    /// floor of its own) is passed over unless the character stands on it. Null when there is none; where
    /// <paramref name="from"/> is off the map (in the air), the plain nearest point, or with <paramref name="noPockets"/> the nearest
    /// that isn't on a closed pocket. With <paramref name="crossings"/> a pocket a jump, a drop or a door leads onto isn't closed
    /// (<see cref="LedOnto"/>).
    /// </summary>
    public Vector3? NearestJoined(Vector3 point, float halfXz, float halfY, Vector3 from, bool walkOnly = false, bool noPockets = false,
        bool crossings = false)
        => Read((point, halfXz, halfY, from, walkOnly, noPockets, crossings), static (map, s, q) =>
        {
            if (!map.Locate(s, q.from, 1f, map.Settings.AgentHeight, out var startRef, out _))
            {
                if (q.noPockets) return map.LocateJoined(s, q.point, q.halfXz, q.halfY, 0, out _, out var open, q.walkOnly, q.crossings) ? open : (Vector3?)null;
                return map.Locate(s, q.point, q.halfXz, q.halfY, out _, out var plain, q.walkOnly) ? plain : (Vector3?)null;
            }
            return map.LocateJoined(s, q.point, q.halfXz, q.halfY, startRef, out _, out var at, q.walkOnly, q.crossings) ? at : (Vector3?)null;
        });

    /// <summary>A closed patch of ground of at most this many polygons can be a sheet (<see cref="GroundOverSheet"/>).</summary>
    private const int SheetLimit = 4096;

    /// <summary>
    /// The walkable ground straight over <paramref name="goal"/>, at most <paramref name="rise"/> above it, when the goal's nearest floor
    /// <paramref name="floor"/> is a sheet: a closed patch of ground (at most <see cref="SheetLimit"/> polygons) that the character's ground
    /// doesn't join, under other ground, as the invisible sheets under the terrain in Outer La Noscea. The ground over it must be the
    /// character's: joined to where it stands at <paramref name="from"/> (or, with both too large to count, the zone's open ground). From the air
    /// (<paramref name="from"/> off the map), where the flight lands: open ground, or, on a <paramref name="complete"/> map, a patch larger than
    /// the sheet (on a part-built map a deck can look larger than the floor under it). Null otherwise: open ground at the floor, a floor
    /// the character stands on, nothing over it, or ground over it that isn't the character's (a roof or a deck of its own).
    /// </summary>
    public Vector3? GroundOverSheet(Vector3 goal, Vector3 floor, Vector3 from, float rise, bool complete)
        => Read((goal, floor, from, rise, complete), static (map, s, q) =>
        {
            var onMap = map.Locate(s, q.from, 1f, map.Settings.AgentHeight, out var startRef, out _);
            if (!map.Locate(s, q.floor, 0.1f, 0.1f, out var floorRef, out _)) return null;
            // The walkable polygons straight over the goal, from a step over the floor up to the rise over the goal. Looked at before the
            // floor's patch is counted: mostly there are none (the goal's floor is the open ground), and the count is skipped.
            var low = q.floor.Y + map.Settings.AgentClimb;
            var high = q.goal.Y + q.rise;
            if (high <= low) return null;
            var centre = new RcVec3f(q.goal.X, (low + high) / 2, q.goal.Z);
            var found = Collect(s, centre, new RcVec3f(0.01f, (high - low) / 2, 0.01f), map.walkFilter);
            var over = new List<(float Height, long Poly)>();
            for (var i = 0; i < found; i++)
                if (s.Query.GetPolyHeight(s.Box[i], centre, out var height).Succeeded() && height >= low && height <= high) over.Add((height, s.Box[i]));
            if (over.Count == 0 || map.Closed(floorRef, SheetLimit) is not { } sheet || onMap && sheet.Contains(startRef)) return null;
            // Of other ground, the nearest the goal.
            float? best = null;
            long topRef = 0;
            foreach (var (height, poly) in over)
            {
                if (sheet.Contains(poly) || best != null && MathF.Abs(height - q.goal.Y) >= MathF.Abs(best.Value - q.goal.Y)) continue;
                best = height;
                topRef = poly;
            }
            if (best is not { } top) return null;
            var upper = map.Closed(topRef, SheetLimit);
            bool mine;
            if (onMap)
            {
                // Both too large to count: taken for the zone's open ground (the count follows walking only, not doors or jumps).
                if (upper != null) mine = upper.Contains(startRef);
                else mine = map.Closed(startRef, SheetLimit) == null;
            }
            else mine = upper == null || q.complete && upper.Count > sheet.Count;
            return mine ? new Vector3(q.goal.X, top, q.goal.Z) : (Vector3?)null;
        });

    /// <summary>
    /// Ground to stand on near a goal that stands on no ground of its own (a city aetheryte's crystal on its wide base), nearest
    /// <paramref name="lean"/> first, at most <paramref name="most"/>: the point of each walkable polygon nearest <paramref name="lean"/> that
    /// lies within <paramref name="range"/> of the goal across and <paramref name="rise"/> up or down, off any closed pocket the character
    /// isn't on (the base's own top), and with a clear line on the ground towards the goal: from the point the ground runs on (the map's
    /// own ray along it finds it clear) and then stops for good before the goal. A line that leaves the ground and meets it again before
    /// the goal crosses something (a wall, a gap) with ground beyond it: the point is behind that, not at the goal's foot. Whether the
    /// character can walk there is the planner's to find out (a path to it).
    /// </summary>
    public IReadOnlyList<Vector3> StandIns(Vector3 goal, float range, float rise, Vector3 from, Vector3 lean, int most)
        => Read((goal, range, rise, from, lean, most), static (map, s, q) =>
        {
            map.Locate(s, q.from, 1f, map.Settings.AgentHeight, out var startRef, out _);
            var found = Collect(s, Rc(q.goal), new RcVec3f(q.range, q.rise, q.range), map.walkFilter);
            var polygons = s.Box[..found];
            var near = new List<(float D, Vector3 At)>();
            var pockets = new HashSet<long>();
            var open = new HashSet<long>();
            bool Pocket(long poly)
            {
                if (poly == startRef || open.Contains(poly)) return false;
                if (pockets.Contains(poly)) return true;
                var island = map.Closed(poly, PocketLimit);
                if (island != null && !island.Contains(startRef)) { pockets.UnionWith(island); return true; }
                open.Add(poly);
                return false;
            }
            foreach (var poly in polygons)
            {
                if (s.Query.ClosestPointOnPoly(poly, Rc(q.lean), out var closest, out _).Failed()) continue;
                var at = V(closest);
                if (Vector2.Distance(new Vector2(at.X, at.Z), new Vector2(q.goal.X, q.goal.Z)) > q.range || MathF.Abs(at.Y - q.goal.Y) > q.rise) continue;
                if (Pocket(poly)) continue;
                near.Add((Vector3.DistanceSquared(at, q.lean), at));
            }
            near.Sort((a, b) => a.D.CompareTo(b.D));
            var picked = new List<Vector3>();
            foreach (var (_, at) in near)
            {
                if (picked.Count >= q.most) break;
                if (picked.Exists(p => Vector3.DistanceSquared(p, at) < 1f) || !map.FacesGoal(s, at, q.goal, Pocket)) continue;
                picked.Add(at);
            }
            return (IReadOnlyList<Vector3>)picked;
        });

    /// <summary>The line from a stand-in to its goal is looked at every this many yalms across.</summary>
    private const float FacingStep = 0.5f;

    /// <summary>
    /// Whether the ground runs on from <paramref name="at"/> towards <paramref name="goal"/>, clear by the map's ray, and then stops for good
    /// before it (closed pockets, as <paramref name="pocket"/> says, aren't ground here): <see cref="StandIns"/>.
    /// </summary>
    private bool FacesGoal(Searcher s, Vector3 at, Vector3 goal, Func<long, bool> pocket)
    {
        var flat = new Vector2(goal.X - at.X, goal.Z - at.Z);
        var length = flat.Length();
        if (length < FacingStep) return true;
        var lastGround = at;
        var left = false;
        for (var d = FacingStep; d < length; d += FacingStep)
        {
            var x = at.X + flat.X * d / length;
            var z = at.Z + flat.Y * d / length;
            var y = at.Y + (goal.Y - at.Y) * d / length;
            var ground = Height(s, x, z, y, Settings.AgentClimb + 1f, walkOnly: true, out var polygon) is { } h && !pocket(polygon) ? h : (float?)null;
            if (ground is not { } height)
            {
                left = true;
                continue;
            }
            if (left) return false;
            lastGround = new Vector3(x, height, z);
        }
        return lastGround == at || TurnClear(s, at, lastGround);
    }

    /// <summary>
    /// <see cref="Locate"/>, nearest first, leaving out polygons on a closed pocket (fewer than <see cref="PocketLimit"/>
    /// polygons all told) that <paramref name="startRef"/> isn't on, nor, with <paramref name="crossings"/>, led onto.
    /// </summary>
    private bool LocateJoined(Searcher s, Vector3 point, float halfXz, float halfY, long startRef, out long reference, out Vector3 at, bool walkOnly = false,
        bool crossings = false)
    {
        var centre = Rc(point);
        var found = Collect(s, centre, new RcVec3f(halfXz, halfY, halfXz), walkOnly ? walkFilter : filter);
        var ranked = new List<(float D, long Ref, Vector3 At)>();
        for (var i = 0; i < found; i++)
            if (Measure(s, s.Box[i], point, centre, halfXz, halfY) is { } m) ranked.Add((m.D, s.Box[i], m.At));
        ranked.Sort((a, b) => a.D.CompareTo(b.D));
        HashSet<long>? pockets = null;
        foreach (var (_, poly, near) in ranked)
        {
            if (pockets != null && pockets.Contains(poly)) continue;
            if (poly != startRef)
            {
                var island = Closed(poly, PocketLimit);
                if (island != null && !island.Contains(startRef) && !(crossings && LedOnto(island, startRef)))
                {
                    (pockets ??= new HashSet<long>()).UnionWith(island);
                    continue;
                }
            }
            reference = poly;
            at = near;
            return true;
        }
        reference = 0;
        at = default;
        return false;
    }

    /// <summary>Every polygon joined to <paramref name="start"/> when there are fewer than <paramref name="limit"/>; null when there are more.</summary>
    private HashSet<long>? Closed(long start, int limit)
    {
        var seen = new HashSet<long> { start };
        var queue = new Queue<long>();
        queue.Enqueue(start);
        while (queue.Count > 0)
        {
            mesh.GetTileAndPolyByRefUnsafe(queue.Dequeue(), out var tile, out var poly);
            for (var k = poly.firstLink; k != DtDetour.DT_NULL_LINK; k = tile.links[k].next)
            {
                var next = tile.links[k].refs;
                if (next == 0 || seen.Contains(next)) continue;
                mesh.GetTileAndPolyByRefUnsafe(next, out var nextTile, out var nextPoly);
                if (!floorFilter.PassFilter(next, nextTile, nextPoly)) continue;
                if (seen.Count >= limit) return null;
                seen.Add(next);
                queue.Enqueue(next);
            }
        }
        return seen;
    }

    /// <summary>
    /// Whether jumps, drops or doors lead onto a closed pocket from open ground or from the one <paramref name="startRef"/> is on, over other
    /// pockets too. One that only leads off it doesn't count, nor one the character missed (<see cref="RejectLink"/>).
    /// </summary>
    private bool LedOnto(HashSet<long> pocket, long startRef)
    {
        var seen = new HashSet<long>(pocket);
        var landings = new Queue<HashSet<long>>();
        landings.Enqueue(pocket);
        while (landings.Count > 0)
            foreach (var start in CrossingsOnto(landings.Dequeue()))
            {
                if (seen.Contains(start)) continue;
                if (Closed(start, PocketLimit) is not { } before || before.Contains(startRef)) return true;
                seen.UnionWith(before);
                landings.Enqueue(before);
            }
        return false;
    }

    /// <summary>The polygons where a jump, a drop or a door that ends on <paramref name="landing"/> starts.</summary>
    private List<long> CrossingsOnto(HashSet<long> landing)
    {
        // A tile carries the links that start in it, and they end no further than its neighbours.
        var round = new HashSet<TileCoord>();
        foreach (var reference in landing)
        {
            mesh.GetTileAndPolyByRefUnsafe(reference, out var under, out _);
            for (var x = -1; x <= 1; x++)
                for (var z = -1; z <= 1; z++) round.Add(new TileCoord(under.data.header.x + x, under.data.header.y + z));
        }
        var rejected = Volatile.Read(ref rejectedLinks);
        var starts = new List<long>();
        foreach (var coord in round)
        {
            if (!tiles.TryGetValue(coord, out var entry) || entry.Ref == 0) continue;
            var tile = mesh.GetTileByRef(entry.Ref);
            if (tile?.data?.offMeshCons == null) continue;
            foreach (var connection in tile.data.offMeshCons)
            {
                var poly = tile.data.polys[connection.poly];
                if (GroundTileBuilder.KindOfArea(poly.GetArea()) is not (LinkKind.Jump or LinkKind.Drop or LinkKind.Door)
                    || rejected.Contains((uint)connection.userId)) continue;
                long from = 0, to = 0;
                for (var k = poly.firstLink; k != DtDetour.DT_NULL_LINK; k = tile.links[k].next)
                {
                    if (tile.links[k].edge == 0) from = tile.links[k].refs;
                    else to = tile.links[k].refs;
                }
                if (from == 0 || to == 0) continue;
                if (landing.Contains(to)) starts.Add(from);
                if ((connection.flags & DtDetour.DT_OFFMESH_CON_BIDIR) != 0 && landing.Contains(from)) starts.Add(to);
            }
        }
        return starts;
    }

    /// <summary><see cref="Locate"/>'s measure of one polygon: null when its nearest point lies outside the box.</summary>
    private (float D, Vector3 At)? Measure(Searcher s, long poly, Vector3 point, RcVec3f centre, float halfXz, float halfY)
    {
        const float slack = 1e-3f;
        s.Query.ClosestPointOnPoly(poly, centre, out var near, out var over);
        var p = V(near);
        if (MathF.Abs(p.X - point.X) > halfXz + slack || MathF.Abs(p.Z - point.Z) > halfXz + slack || MathF.Abs(p.Y - point.Y) > halfY + slack) return null;
        if (!over) return (Vector3.DistanceSquared(p, point), p);
        var off = MathF.Abs(p.Y - point.Y) - Settings.AgentClimb;
        return (off > 0 ? off * off : 0, p);
    }

    /// <summary>
    /// Every polygon whose bounds touch the box into the searcher's buffer, which grows (and stays grown) until it
    /// holds them all; how many there are.
    /// </summary>
    private static int Collect(Searcher s, RcVec3f centre, RcVec3f half, IDtQueryFilter use)
    {
        while (true)
        {
            var collect = new DtCollectPolysQuery(s.Box, s.Box.Length);
            s.Query.QueryPolygons(centre, half, use, ref collect);
            if (!collect.Overflowed()) return collect.NumCollected();
            s.Box = new long[s.Box.Length * 2];
        }
    }

    /// <summary>
    /// Goes over every border edge between built tiles and says how much of it is joined: Recast builds each tile on
    /// its own, and where the two sides disagree (a patch too small to keep on one side, heights a step apart) the
    /// map has a gap along the border. An edge not wholly joined is walked a cell at a time, and a stretch counts as a
    /// gap where the point just across the border lies on a polygon of the neighbour at the edge's height (within a
    /// step): there a path could cross and can't. An edge on the border with no ground across it (a floor that ends
    /// at a drop or a wall just past the line) is unjoined but not broken.
    /// </summary>
    internal BorderCheck CheckBorders() => Read(0, static (map, s, _) => map.Borders(s));

    private BorderCheck Borders(Searcher s)
    {
        {
            int portals = 0, joined = 0, partly = 0, unjoined = 0, broken = 0;
            var brokenLength = 0f;
            var gaps = new List<(Vector3, Vector3)>();
            Span<bool> covered = stackalloc bool[256];
            var reach = new RcVec3f(Settings.CellSize * 0.25f, Settings.AgentClimb + Settings.CellHeight, Settings.CellSize * 0.25f);
            foreach (var (coord, (tile, reference)) in tiles)
            {
                if (reference == 0) continue;
                var detour = mesh.GetTileByRef(reference);
                var data = detour.data;
                for (var p = 0; p < data.header.polyCount; p++)
                {
                    var poly = data.polys[p];
                    for (var j = 0; j < poly.vertCount; j++)
                    {
                        var nei = poly.neis[j];
                        if ((nei & DtDetour.DT_EXT_LINK) == 0) continue;
                        var side = nei & 0xff;
                        if (side > 7) continue;
                        var next = new TileCoord(coord.X + SideX[side], coord.Z + SideZ[side]);
                        if (!tiles.TryGetValue(next, out var other) || other.Ref == 0) continue;
                        portals++;
                        covered.Clear();
                        var any = false;
                        for (var k = poly.firstLink; k != DtDetour.DT_NULL_LINK; k = detour.links[k].next)
                        {
                            var link = detour.links[k];
                            if (link.edge != j) continue;
                            any = true;
                            for (int b = link.bmin; b <= link.bmax; b++) covered[b] = true;
                        }
                        var share = 0;
                        foreach (var c in covered) if (c) share++;
                        if (any && share >= 250)
                        {
                            joined++;
                            continue;
                        }
                        if (any) partly++;
                        else unjoined++;
                        // Every stretch of the edge with no link, walked in steps of a cell: where the neighbour has
                        // walkable ground right across the border (the point a little over the line lies on one of
                        // its polygons, at this edge's height within a step), a path could cross there and can't.
                        var a = Corner(data, poly.verts[j]);
                        var bEnd = Corner(data, poly.verts[(j + 1) % poly.vertCount]);
                        var edgeLength = Vector3.Distance(a, bEnd);
                        var steps = Math.Max(1, (int)MathF.Ceiling(edgeLength / Settings.CellSize));
                        var outward = new Vector3(SideX[side], 0, SideZ[side]) * (Settings.CellSize * 0.75f);
                        var edgeBroken = false;
                        Vector3? gapFrom = null, gapTo = null;
                        for (var k = 0; k <= steps; k++)
                        {
                            var t = (k + 0.5f) / (steps + 1);
                            var hit = false;
                            if (!covered[(int)(t * 255)])
                            {
                                var point = Vector3.Lerp(a, bEnd, t);
                                hit = s.Query.FindNearestPoly(Rc(point + outward), reach, filter, out var found, out var near, out var over).Succeeded()
                                      && found != 0 && over && MathF.Abs(near.Y - point.Y) <= reach.Y
                                      && mesh.GetTileAndPolyByRef(found, out var foundTile, out _).Succeeded()
                                      && foundTile.data.header.x == next.X && foundTile.data.header.y == next.Z;
                                if (hit)
                                {
                                    gapFrom ??= point;
                                    gapTo = point;
                                }
                            }
                            if ((!hit || k == steps) && gapFrom != null)
                            {
                                var length = Vector3.Distance(gapFrom.Value, gapTo!.Value) + edgeLength / (steps + 1);
                                edgeBroken = true;
                                brokenLength += length;
                                gaps.Add((gapFrom.Value, gapTo.Value));
                                gapFrom = gapTo = null;
                            }
                        }
                        if (edgeBroken) broken++;
                    }
                }
            }
            return new BorderCheck(portals, joined, partly, unjoined, broken, brokenLength, gaps);
        }
    }

    /// <summary>
    /// The cost of getting from <paramref name="from"/> into every polygon joined to it on the map (links taken as the search takes
    /// them, swimming at its cost), by one flood out from it (Dijkstra over the polygons, under one read lock): what the search's own
    /// steps cost, from the middle of one shared edge to the next, as Detour's flood weighs them. For tables of times across a whole
    /// zone (<see cref="TravelTimeGrid"/>): one flood instead of a search for each place. Null when the point is off the map.
    /// </summary>
    /// <param name="halfXz">The point is put on the map within this across</param>
    /// <param name="halfY">and this up or down.</param>
    /// <param name="links">
    /// The zone's links, taken as extra steps (<see cref="FloodLink"/>): where the flood settles the ground a link is taken from, the ground
    /// it lands on costs the way to the holder plus the link's cost, and the flood goes on from there. A link whose ends aren't on the map is
    /// passed over. Null or empty: the ground alone.
    /// </param>
    public IReadOnlyList<FloodPolygon>? CostsFrom(Vector3 from, float halfXz, float halfY, IReadOnlyList<FloodLink>? links = null)
        => Read((from, halfXz, halfY, links), static (map, s, q) =>
        {
            if (!map.Locate(s, q.from, q.halfXz, q.halfY, out var start, out var at)) return (IReadOnlyList<FloodPolygon>?)null;
            return map.CostsFrom(start, at, q.links is { Count: > 0 } ? map.LinkEnds(s, q.links) : null);
        });

    /// <summary>A link's taking-off point is put on the map within this across and this up or down (the holder often stands off the ground).</summary>
    public const float FloodLinkAcross = 4f, FloodLinkRise = 6f;
    /// <summary>A link's landing is put on the map within this across and this up or down (it is where the character stands).</summary>
    private const float FloodLandingAcross = 3f, FloodLandingRise = 4f;

    /// <summary>A link with both its ends on the map: the point it is taken from, and the polygon and point it lands on.</summary>
    private readonly record struct LinkEnd(Vector3 From, long ToPolygon, Vector3 To, float Cost, bool IntoBuilding);

    /// <summary>The links with both ends on the map, by the polygon each is taken from.</summary>
    private Dictionary<long, List<LinkEnd>> LinkEnds(Searcher s, IReadOnlyList<FloodLink> links)
    {
        var ends = new Dictionary<long, List<LinkEnd>>();
        foreach (var link in links)
        {
            if (!float.IsFinite(link.Cost) || link.Cost < 0) continue;
            if (!Locate(s, link.From, FloodLinkAcross, FloodLinkRise, out var fromPolygon, out var from)) continue;
            if (!Locate(s, link.To, FloodLandingAcross, FloodLandingRise, out var toPolygon, out var to)) continue;
            if (!ends.TryGetValue(fromPolygon, out var list)) ends[fromPolygon] = list = new List<LinkEnd>();
            list.Add(new LinkEnd(from, toPolygon, to, link.Cost, link.IntoBuilding));
        }
        return ends;
    }

    /// <summary>
    /// A polygon the flood reached: its cost and entry, the polygon it came from and the edge it came through, whether it is plain ground,
    /// the cost of the walk before the first link on the way (null: none taken) and whether the way went into a building by a link.
    /// </summary>
    private readonly record struct FloodNode(float Cost, Vector3 Entry, long Parent, Vector3 A, Vector3 B, bool Plain, float? BeforeLinks = null, bool Inside = false);

    /// <summary>A step is pulled straight from at most this many polygons back (see <see cref="CostsFrom(long, Vector3, Dictionary{long, List{LinkEnd}})"/>).</summary>
    private const int PullBack = 8;

    /// <summary>
    /// The flood itself. Each step goes from where a polygon was entered to the nearest point of the edge into the next; across plain
    /// ground (no water, no links) it is pulled straight where it can be: from where an earlier polygon (up to <see cref="PullBack"/>
    /// back) was entered, when the straight line from there passes through every edge between, which stays inside those polygons. Without
    /// that the steps bend at every edge of the map's tiles, a twelfth or so longer than the walk (the search's own corridors are pulled
    /// straight afterwards; a flood's can't be).
    /// </summary>
    private List<FloodPolygon> CostsFrom(long start, Vector3 at, Dictionary<long, List<LinkEnd>>? links)
    {
        mesh.GetTileAndPolyByRefUnsafe(start, out var startTile, out var startPoly);
        var nodes = new Dictionary<long, FloodNode> { [start] = new(0, at, 0, at, at, IsPlain(startPoly)) };
        var settled = new HashSet<long>();
        var queue = new PriorityQueue<long, float>();
        queue.Enqueue(start, 0);
        var reached = new List<FloodPolygon>();
        Span<(Vector3 A, Vector3 B)> crossed = stackalloc (Vector3, Vector3)[PullBack];
        while (queue.TryDequeue(out var current, out var cost))
        {
            if (!settled.Add(current)) continue;
            var node = nodes[current];
            mesh.GetTileAndPolyByRefUnsafe(current, out var tile, out var poly);
            reached.Add(Footprint(tile, poly, cost, node.Entry) with { BeforeLinks = node.BeforeLinks });
            // The zone's links taken here: the landing is entered at the link's end with no polygon before it, so nothing is pulled
            // straight across a link. None after going into a building.
            if (links != null && !node.Inside && links.TryGetValue(current, out var here))
                foreach (var link in here)
                {
                    var walked = cost + Vector3.Distance(node.Entry, link.From);
                    var landed = walked + link.Cost;
                    if (settled.Contains(link.ToPolygon) || nodes.TryGetValue(link.ToPolygon, out var was) && was.Cost <= landed) continue;
                    mesh.GetTileAndPolyByRefUnsafe(link.ToPolygon, out _, out var landingPoly);
                    nodes[link.ToPolygon] = new FloodNode(landed, link.To, 0, link.To, link.To, IsPlain(landingPoly), node.BeforeLinks ?? walked, link.IntoBuilding);
                    queue.Enqueue(link.ToPolygon, landed);
                }
            for (var k = poly.firstLink; k != DtDetour.DT_NULL_LINK; k = tile.links[k].next)
            {
                var link = tile.links[k];
                var next = link.refs;
                if (next == 0 || settled.Contains(next)) continue;
                mesh.GetTileAndPolyByRefUnsafe(next, out var nextTile, out var nextPoly);
                if (!filter.PassFilter(next, nextTile, nextPoly) || PortalEdge(tile, poly, link, current, nextTile, nextPoly) is not { } edge) continue;
                var (a, b) = edge;
                var door = Nearest(a, b, node.Entry);
                var total = cost + filter.GetCost(Rc(node.Entry), Rc(door), current, tile, poly, current, tile, poly, next, nextTile, nextPoly);
                if (node.Plain && IsPlain(nextPoly))
                {
                    var back = node;
                    for (var n = 0; n < PullBack && back.Parent != 0; n++)
                    {
                        crossed[n] = (back.A, back.B);
                        back = nodes[back.Parent];
                        if (!back.Plain) break;
                        var pulled = Nearest(a, b, back.Entry);
                        if (!Crosses(back.Entry, pulled, crossed[..(n + 1)])) continue;
                        var straight = back.Cost + Vector3.Distance(back.Entry, pulled);
                        if (straight < total) (total, door) = (straight, pulled);
                    }
                }
                if (nodes.TryGetValue(next, out var known) && known.Cost <= total) continue;
                nodes[next] = new FloodNode(total, door, current, a, b, IsPlain(nextPoly), node.BeforeLinks, node.Inside);
                queue.Enqueue(next, total);
            }
        }
        return reached;
    }

    private static bool IsPlain(DtPoly poly)
        => poly.GetPolyType() != DtPolyTypes.DT_POLYTYPE_OFFMESH_CONNECTION && poly.GetArea() == GroundTileBuilder.DetourGround;

    private static Vector3 Nearest(Vector3 a, Vector3 b, Vector3 p)
    {
        var ab = b - a;
        var t = ab.LengthSquared() < 1e-8f ? 0.5f : Math.Clamp(Vector3.Dot(p - a, ab) / ab.LengthSquared(), 0f, 1f);
        return a + t * ab;
    }

    /// <summary>Whether the line from <paramref name="from"/> to <paramref name="to"/> passes through every one of the edges (across, a hair's leeway).</summary>
    private static bool Crosses(Vector3 from, Vector3 to, ReadOnlySpan<(Vector3 A, Vector3 B)> edges)
    {
        var p = new Vector2(from.X, from.Z);
        var r = new Vector2(to.X - from.X, to.Z - from.Z);
        foreach (var (a, b) in edges)
        {
            var q = new Vector2(a.X, a.Z);
            var s = new Vector2(b.X - a.X, b.Z - a.Z);
            var across = r.X * s.Y - r.Y * s.X;
            if (MathF.Abs(across) < 1e-6f) return false;
            var qp = q - p;
            var t = (qp.X * s.Y - qp.Y * s.X) / across;
            var u = (qp.X * r.Y - qp.Y * r.X) / across;
            const float leeway = 1e-3f;
            if (t < -leeway || t > 1 + leeway || u < -leeway || u > 1 + leeway) return false;
        }
        return true;
    }

    /// <summary>
    /// The way from one polygon into the next (Detour's portal): a link's end where either is a link (both ends the same point), else
    /// the shared edge, cut to the part a link along a tile's border covers. Null where the link names no edge.
    /// </summary>
    private static (Vector3 A, Vector3 B)? PortalEdge(DtMeshTile tile, DtPoly poly, DtLink link, long from, DtMeshTile nextTile, DtPoly nextPoly)
    {
        if (poly.GetPolyType() == DtPolyTypes.DT_POLYTYPE_OFFMESH_CONNECTION)
        {
            if (link.edge >= poly.vertCount) return null;
            var end = Corner(tile.data, poly.verts[link.edge]);
            return (end, end);
        }
        if (nextPoly.GetPolyType() == DtPolyTypes.DT_POLYTYPE_OFFMESH_CONNECTION)
        {
            for (var k = nextPoly.firstLink; k != DtDetour.DT_NULL_LINK; k = nextTile.links[k].next)
            {
                if (nextTile.links[k].refs != from) continue;
                if (nextTile.links[k].edge >= nextPoly.vertCount) return null;
                var end = Corner(nextTile.data, nextPoly.verts[nextTile.links[k].edge]);
                return (end, end);
            }
            return null;
        }
        if (link.edge >= poly.vertCount) return null;
        var a = Corner(tile.data, poly.verts[link.edge]);
        var b = Corner(tile.data, poly.verts[(link.edge + 1) % poly.vertCount]);
        if (link.side != 0xff && (link.bmin != 0 || link.bmax != 255))
            (a, b) = (Vector3.Lerp(a, b, link.bmin / 255f), Vector3.Lerp(a, b, link.bmax / 255f));
        return (a, b);
    }

    /// <summary>A polygon's bounds and corners across, for <see cref="CostsFrom(Vector3, float, float, IReadOnlyList{FloodLink})"/> and <see cref="Footprints"/>.</summary>
    private static FloodPolygon Footprint(DtMeshTile tile, DtPoly poly, float cost, Vector3 entry)
    {
        var low = new Vector2(float.MaxValue);
        var high = new Vector2(float.MinValue);
        var corners = new Vector2[poly.vertCount];
        for (var v = 0; v < poly.vertCount; v++)
        {
            var c = Corner(tile.data, poly.verts[v]);
            corners[v] = new Vector2(c.X, c.Z);
            low = Vector2.Min(low, corners[v]);
            high = Vector2.Max(high, corners[v]);
        }
        return new FloodPolygon(cost, entry, low, high, corners);
    }

    /// <summary>
    /// Every walkable or swimmable polygon the map holds (links left out), with its bounds across and its middle as the entry (cost 0):
    /// where there is ground at all, joined to anything or not.
    /// </summary>
    public IReadOnlyList<FloodPolygon> Footprints() => Read(0, static (map, _, _) =>
    {
        var all = new List<FloodPolygon>();
        foreach (var (_, reference) in map.tiles.Values)
        {
            if (reference == 0 || map.mesh.GetTileByRef(reference) is not { data: { } data } tile) continue;
            var baseRef = map.mesh.GetPolyRefBase(tile);
            for (var i = 0; i < data.header.polyCount; i++)
            {
                var poly = data.polys[i];
                if (poly.GetPolyType() == DtPolyTypes.DT_POLYTYPE_OFFMESH_CONNECTION || !map.filter.PassFilter(baseRef | (long)i, tile, poly)) continue;
                all.Add(Footprint(tile, poly, 0, Centre(tile, poly)));
            }
        }
        return (IReadOnlyList<FloodPolygon>)all;
    });

    private static Vector3 Corner(DtMeshData data, int index) => new(data.verts[index * 3], data.verts[index * 3 + 1], data.verts[index * 3 + 2]);

    /// <summary>
    /// Asks a question of the map under the shared lock, with a Detour query object of its own that goes back to the
    /// pool when the question is answered (or throws). The question is a static function of the map, the searcher and
    /// the state handed in, so that asking makes no garbage.
    /// </summary>
    private T Read<TState, T>(TState state, Func<GroundMap, Searcher, TState, T> question)
    {
        gate.EnterReadLock();
        try
        {
            var s = searchers.TryTake(out var pooled) ? pooled : new Searcher(mesh);
            try { return question(this, s, state); }
            finally { searchers.Add(s); }
        }
        finally { gate.ExitReadLock(); }
    }

    private static RcVec3f Rc(Vector3 v) => new(v.X, v.Y, v.Z);
    private static Vector3 V(RcVec3f v) => new(v.X, v.Y, v.Z);

    public void Dispose() => gate.Dispose();

    /// <summary>A Detour query object and its buffers: one question at a time uses it.</summary>
    private sealed class Searcher(DtNavMesh mesh)
    {
        public readonly DtNavMeshQuery Query = new(mesh);
        /// <summary>The any-angle search and its buffers, once the map was asked by it.</summary>
        public AnyAngleSearch? AnyAngle;
        /// <summary>That search stopped at its limit during the question being answered.</summary>
        public bool GaveUp;
        /// <summary>Polygons its next try is to keep off (<see cref="AnyAngle(Searcher, long, Vector3, long, Vector3, NavFilter, NavRules?)"/>).</summary>
        public readonly HashSet<long> Dear = new();
        /// <summary>The corridor of the cheapest way it has so far, the same as a set, and the ground beside it with the list that is built from.</summary>
        public readonly List<long> Best = new(), Reached = new();
        public readonly HashSet<long> Open = new(), Beside = new();
        /// <summary>The parts of a piece of a walk that lie on cheap ground, and on any (<see cref="Cheap"/>).</summary>
        public readonly List<(double From, double To)> CheapParts = new(), Parts = new();
        public long[] Path = new long[MaxPathPolygons];
        /// <summary>A second corridor, built while <see cref="Repaired"/> tries one; swapped with <see cref="Path"/> when tried.</summary>
        public long[] Kept = new long[MaxPathPolygons];
        public readonly DtStraightPath[] Straight = new DtStraightPath[MaxCorners];
        public readonly long[] Ray = new long[MaxRayPolygons];
        /// <summary>The polygons a box touches; grows when a box touches more.</summary>
        public long[] Box = new long[256];
        /// <summary>
        /// A flood out from a point (<see cref="WalkCosts"/>): its polygons, the one each was reached from, and Detour's cost there
        /// (portal to portal, too rough on big polygons: the walk along the corridor is measured instead).
        /// </summary>
        public readonly long[] Flood = new long[MaxFloodPolygons], FloodParents = new long[MaxFloodPolygons];
        public readonly float[] FloodCosts = new float[MaxFloodPolygons];
    }

    /// <summary>A flood for walking costs stops after this many polygons (the landings it is for lie a few yalms from the goal).</summary>
    private const int MaxFloodPolygons = 1024;

}
