using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using DotRecast.Detour;
using Provenance.Core.Logic.Nav.Ground.Search;
using Provenance.Core.Logic.Nav.Move;

namespace Provenance.Core.Logic.Nav.Ground;

/// <summary>The part of the map that asks the any-angle search (<see cref="WaySearch.Polyanya"/>) and weighs what that search doesn't know.</summary>
public sealed partial class GroundMap
{
    /// <summary>
    /// A way this much cheaper, in yalms, is worth taking instead of the shortest one, and one this near the least there can be needs no other
    /// to be held against it: under it lies the rounding between the search's lengths and the pulled line's.
    /// </summary>
    private const double WorthTaking = 0.01;
    /// <summary>
    /// The corridor pulled tight may be this much longer or shorter, in yalms, than the search says: Detour's rounding of a shared stretch (an eighth of a
    /// yalm at most) moves a corner a little. More than that is another line (<see cref="OwnLine"/>).
    /// </summary>
    private const double Astray = 0.1;
    /// <summary>
    /// A search that made this many nodes for every tile of the map took as long as finding out what is joined to what (<see cref="Islands"/>)
    /// takes: only then is that done.
    /// </summary>
    private const int PatienceForTile = 8;
    /// <summary>
    /// How many polygons beside Detour's way a straighter one is looked for. In real zones seven keep nearly all that a
    /// look over the whole ground finds, for about a third of the time it takes on top; with three the ways in fields stay as bent as Detour's.
    /// </summary>
    private const int StepsAside = 7;
    /// <summary>How often the search is asked again to keep off what made its ways dear, before Detour's way is held against them.</summary>
    private const int MostTries = 3;

    /// <summary>
    /// A search asked after the shortest way, for one that keeps off dear ground, makes at most this many nodes and this many times those of
    /// the shortest way: past that it takes longer than what it may save. Then that much is not known.
    /// </summary>
    private const int LeastFurther = 5000, FurtherShare = 3;

    /// <summary>Added to the price of a way over a spot one got stuck at over and over: any way round it is better, as in today's answers.</summary>
    private const double StuckAgain = 1e6;

    /// <summary>The tiles as that search reads them; made with its first question.</summary>
    private TileViews? views;

    /// <summary>What is joined to what, once a search got long; until a tile changes.</summary>
    private Islands? islands;

    /// <summary>What the views of the tiles hold in memory, on top of the tiles themselves.</summary>
    internal long ViewBytes => Volatile.Read(ref views)?.Bytes ?? 0;

    /// <summary>The nodes the search may make for one way before it gives up.</summary>
    internal int SearchLimit { get; set; } = AnyAngleSearch.MostNodes;

    /// <summary>What the any-angle search knows of a tile and round it holds no longer: the tile is about to change, or just did. Under the map's exclusive lock.</summary>
    private void Forget(TileCoord changed)
    {
        views?.Drop(changed);
        islands = null;
    }

    /// <summary>The log has heard that the search failed: once for a map is enough, each further question there may fail the same way.</summary>
    private int failureSaid;

    /// <summary>
    /// <see cref="AnyAngle"/>, but an error in it is no answer either, so Detour is asked as it is where that search finds nothing. The error is reported once
    /// (<see cref="Report"/>), and this question doesn't try again.
    /// </summary>
    /// <param name="anyAngle">Whether to ask that search at all; false from an error on.</param>
    private Way? AnyAngleIfItCan(ref bool anyAngle, Searcher s, long startRef, Vector3 start, long goalRef, Vector3 goal, NavFilter filter, NavRules? rules)
    {
        if (!anyAngle) return null;
        try
        {
            return AnyAngle(s, startRef, start, goalRef, goal, filter, rules);
        }
        catch (Exception e) when (Report != null && e is not (OperationCanceledException or OutOfMemoryException))
        {
            anyAngle = false;
            s.AnyAngle = null; // Left half-way through: the next question gets a new one.
            if (Interlocked.Exchange(ref failureSaid, 1) == 0)
                Report($"The any-angle search failed ({e.GetType().Name} in {e.TargetSite?.Name}) on the ground from {NavText.Where(start)} to {NavText.Where(goal)}; Detour's search answered. Said once for this map.");
            return null;
        }
    }

    /// <summary>
    /// The way by the any-angle search, its corridor in the searcher's path as Detour's search would leave it, or null for anything but a way
    /// found: then Detour is asked, which also knows how near one can get and which tiles are missing.
    /// </summary>
    /// <remarks>
    /// Exact on plain, level ground and over links, and wherever the straight line is free: the shortest way costs nothing extra, so it is the
    /// cheapest and is taken as it is. Not exact:
    /// <list type="bullet">
    /// <item>Slopes: Detour is asked as well, and the cheaper by today's price is taken (<see cref="Weigh"/>). That price goes straight from corner to
    /// corner, so up and down again between two of them costs nothing, for either way.</item>
    /// <item>Two sheets of ground on one stretch of a tile's border, and a polygon folded over its neighbour: where a way by them could be the shortest, Detour is asked as well
    /// (<see cref="AnyAngleSearch.Floor"/>).</item>
    /// <item>Water, shipped and learned costs: before that the search is asked again to keep off the polygons that made its way dear.</item>
    /// <item>A line to keep away from: Detour's way, and the shortest over no other dear ground than that one crosses.</item>
    /// </list>
    /// So no way is dearer than Detour's, though it need not be the cheapest there is. (Dearer than one of Detour's over a spot one got stuck at over and over it may be, on purpose:
    /// <see cref="StuckAgain"/>.)
    /// </remarks>
    private Way? AnyAngle(Searcher s, long startRef, Vector3 start, long goalRef, Vector3 goal, NavFilter filter, NavRules? rules)
    {
        if (FailAnyAngle) throw new InvalidOperationException("made to fail");
        if (Volatile.Read(ref islands) is { } pieces && !pieces.Joined(startRef, goalRef, filter)) return null;
        var further = SearchLimit;
        HashSet<long>? open = null, beside = null; // These and the corridor kept so far are the searcher's own, for the next question again.
        IReadOnlySet<long>? shut = null;
        s.Dear.Clear();
        var (dry, price) = (false, double.PositiveInfinity);
        Way? best = null;
        var corridor = s.Best;
        corridor.Clear();
        if (filter.AvoidPolygons == null)
        {
            if (Ask() is not { } shortest) return null;
            further = Math.Min(SearchLimit, LeastFurther + s.AnyAngle!.Nodes * FurtherShare);
            var its = Weigh(s, shortest, start, filter, rules, ref dry);
            // No way costs less than the search's least, seen from above, nor, over links or not, than the straight line.
            // Where ground lies over ground at an end, on an upright wall or a tile's border, the way's own corner there can lie yalms over or under the point asked for: the
            // shorter of the two lines counts.
            var straight = Math.Min(Vector3.Distance(start, goal), Vector3.Distance(shortest.Path.Corners[0], shortest.Path.Corners[^1]));
            if (its - Math.Max(s.AnyAngle!.Floor, straight) <= WorthTaking) return shortest;
            Hold(shortest, its);
            shut = s.Dear;
            for (var tries = 0; tries < MostTries && (dry || s.Dear.Count > 0); tries++)
            {
                var before = (dry, s.Dear.Count);
                if (Ask() is not { } other) break;
                Hold(other, Weigh(s, other, start, filter, rules, ref dry));
                if (before == (dry, s.Dear.Count)) break;
            }
        }
        // The shortest way is the very line to keep away from: the search is only asked to straighten what Detour finds.
        else shut = filter.AvoidPolygons;

        var status = s.Query.FindPath(startRef, goalRef, Rc(start), Rc(goal), filter, s.Path, out var count, MaxPathPolygons);
        if (!status.Failed() && count > 0 && s.Path[count - 1] == goalRef && Detours(Pulled(s, PathEnd.Complete, null, count, start, goalRef, goal, filter, rules)) is { } detours)
        {
            open = s.Open;
            open.Clear();
            open.UnionWith(corridor);
            // Only one that is shorter as well, and near Detour's, where looking takes little.
            beside = Beside(s, corridor, StepsAside);
            if (Ask(detours.Path.RoutingCost) is { } straighter) Hold(straighter, Weigh(s, straighter, start, filter, rules, ref dry));
        }
        corridor.CopyTo(s.Path, 0);
        return best;

        // Detour's way where it is the cheapest so far. Over a spot one got stuck at over and over: with a bend round it, or by another corridor, whichever costs less.
        Way? Detours(Way way)
        {
            var bent = Hold(way, Weigh(s, way, start, filter, rules, ref dry));
            var round = RoundStuck(s, way, startRef, start, rules);
            return round.Path != way.Path && Hold(round, Weigh(s, round, start, filter, rules, ref dry)) ? round : bent ? best : null;
        }

        bool InVain() => !LazyInitializer.EnsureInitialized(ref islands, () => new Islands(mesh)).Joined(startRef, goalRef, filter);

        // Keeps the cheapest so far; whether this one is.
        bool Hold(Way way, double its)
        {
            if (its >= StuckAgain && Bent(s, way, rules) is { } bent) (way, its) = (bent, Weigh(s, bent, start, filter, rules, ref dry));
            if (its >= price - WorthTaking) return false;
            (best, price) = (way, its);
            corridor.Clear();
            corridor.AddRange(s.Path.AsSpan(0, way.Count));
            return true;
        }

        // The bag of searchers keeps what is in it for each thread that asked: a search that held the map would keep the map, all its tiles with it, for good.
        Func<TileCoord, bool> Laid()
        {
            var map = new WeakReference<GroundMap>(this);
            return at => map.TryGetTarget(out var it) && it.tiles.ContainsKey(at);
        }

        // Nothing costs less than its length: only a way shorter than the best one is dear can be cheaper.
        Way? Ask(double most = double.PositiveInfinity)
        {
            var known = LazyInitializer.EnsureInitialized(ref views, () => new TileViews(mesh));
            var search = s.AnyAngle ??= new AnyAngleSearch(mesh, known, Laid());
            var end = search.Find(startRef, start, [new Goal(goalRef, goal)], filter, dry, shut?.Count > 0 ? shut : null, open, beside, Math.Min(most, price - WorthTaking), best == null ? SearchLimit : further,
                patience: tiles.Count * PatienceForTile, inVain: Volatile.Read(ref islands) == null ? InVain : null);
            s.GaveUp |= best == null && end == SearchEnd.GaveUp;
            if (end != SearchEnd.Found || search.Corridor(s.Path) is not (> 0 and var count)) return null;
            var corners = Corners(s, start, goal, count, out var links);
            if (corners.Count == 0) return null;
            if (links == null && Math.Abs(Across(corners) - search.Cost) > Astray && !Swims(s, count))
            {
                if (OwnLine(s, corners[0], corners[^1], search) is not { } own) return null;
                corners = own;
            }
            return new Way(new GroundPath(PathEnd.Complete, corners, null, count, search.Nodes, links) { SearchCost = search.Cost }, count, goalRef, goal);
        }
    }

    /// <summary>A corridor and the polygons round it, so many steps away from it.</summary>
    private HashSet<long> Beside(Searcher s, List<long> corridor, int steps)
    {
        var (all, reached) = (s.Beside, s.Reached);
        all.Clear();
        all.UnionWith(corridor);
        reached.Clear();
        reached.AddRange(corridor);
        for (var i = 0; steps > 0; steps--)
            for (var last = reached.Count; i < last; i++)
            {
                mesh.GetTileAndPolyByRefUnsafe(reached[i], out var tile, out var poly);
                for (var k = poly.firstLink; k != DtDetour.DT_NULL_LINK; k = tile.links[k].next)
                    if (tile.links[k].refs is not 0 and var beyond && all.Add(beyond)) reached.Add(beyond);
            }
        return all;
    }

    private Way? Bent(Searcher s, in Way way, NavRules? rules)
        => rules?.Learned?.Crossings(way.Path) is { Count: > 0 } crossings && BendAround(s, way.Path, crossings, rules) is { } bent ? way with { Path = bent } : null;

    /// <summary>
    /// The way's corners as the search has them, set on the height of the ground, where the corridor pulled tight is another line. Two things make it one.
    /// Detour keeps the stretch two tiles share in 255ths of the edge only, and where a corner lies at its end, the pulled line can go round the next corner
    /// instead: then the search's is right. Or the corridor comes back over the border it went out by, from one sheet of ground to another: pulled tight it goes
    /// by both ends of the stretch, or straight past it, and the search's may turn where the two lie yalms apart. So null where the map's own check says
    /// that this line can't be walked: then Detour answers.
    /// </summary>
    /// <param name="start">Where the pulled line begins, and this one too: on an upright wall the ground's height can be another by yalms, and this way and Detour's
    /// would be priced from two places.</param>
    /// <param name="end">Where the pulled line ends, and this one too.</param>
    private List<Vector3>? OwnLine(Searcher s, Vector3 start, Vector3 end, AnyAngleSearch search)
    {
        var corners = new List<Vector3> { start };
        foreach (var (at, polygon) in search.Turns()) corners.Add(OnGround(polygon, new Vector3((float)at.X, start.Y, (float)at.Z)));
        corners.Add(end);
        for (var i = 1; i < corners.Count; i++)
            if (!TurnClear(s, corners[i - 1], corners[i])) return null;
        return corners;

        // Right at a polygon's corner Detour as often as not says the point is outside it and gives no height: the nearest of the polygon does.
        Vector3 OnGround(long polygon, Vector3 at) => s.Query.ClosestPointOnPoly(polygon, Rc(at), out var near, out _).Succeeded() ? at with { Y = near.Y } : at;
    }

    private static double Across(List<Vector3> corners)
    {
        var length = 0.0;
        for (var i = 1; i < corners.Count; i++) length += Vector2.Distance(new(corners[i - 1].X, corners[i - 1].Z), new(corners[i].X, corners[i].Z));
        return length;
    }

    /// <summary>
    /// What a way costs by today's price: its routing cost with the rules' costs on each step between two corners, and the filter's for water
    /// and for the line to keep away from. Its corridor lies in the searcher's path. The polygons it was dear on go into
    /// <see cref="Searcher.Dear"/>, water into <paramref name="swims"/>.
    /// </summary>
    private double Weigh(Searcher s, in Way way, Vector3 start, NavFilter filter, NavRules? rules, ref bool swims)
    {
        double price = rules == null ? way.Path.RoutingCost : way.Path.CostUnder(rules);
        if (rules?.Learned?.Crossings(way.Path).Count > 0) price += StuckAgain;
        if (rules?.Avoid is { } line)
            for (var i = 1; i < way.Path.Corners.Count; i++) price += line.Extra(way.Path.Corners[i - 1], way.Path.Corners[i]);
        var water = Swims(s, way.Count, beside: true);
        if (water || rules is { Avoid: not null } or { StepCosts: not null } or { Learned: not null })
        {
            var (first, wet) = (0, false);
            for (var i = 1; i < way.Count - 1; i++)
            {
                mesh.GetTileAndPolyByRefUnsafe(s.Path[i], out var tile, out var poly);
                if (poly.GetPolyType() != DtPolyTypes.DT_POLYTYPE_OFFMESH_CONNECTION) continue;
                var entered = 0;
                for (var k = poly.firstLink; k != DtDetour.DT_NULL_LINK; k = tile.links[k].next)
                    if (tile.links[k].refs == s.Path[i - 1]) entered = tile.links[k].edge;
                price += WeighWalk(s, first, i, start, Corner(tile.data, poly.verts[entered]), filter, rules, water, ref wet);
                start = Corner(tile.data, poly.verts[1 - entered]);
                first = i + 1;
            }
            price += WeighWalk(s, first, way.Count, start, way.End, filter, rules, water, ref wet);
            // Only a corridor with water in it can keep off it.
            swims |= wet && Swims(s, way.Count);
        }
        return price;
    }

    /// <param name="beside">Also where it only comes past water: by Detour's rounding of a corner the line can lie a little beside its corridor.</param>
    private bool Swims(Searcher s, int count, bool beside = false)
    {
        for (var i = 0; i < count; i++)
        {
            mesh.GetTileAndPolyByRefUnsafe(s.Path[i], out var tile, out var poly);
            if (poly.GetArea() == GroundTileBuilder.DetourWater) return true;
            for (var k = beside ? poly.firstLink : DtDetour.DT_NULL_LINK; k != DtDetour.DT_NULL_LINK; k = tile.links[k].next)
                if (tile.links[k].refs is not 0 and var beyond && mesh.GetPolyArea(beyond, out var area).Succeeded() && area == GroundTileBuilder.DetourWater) return true;
        }
        return false;
    }

    /// <summary>What the polygons under a walk add to it, piece by piece from one crossing Detour names to the next.</summary>
    /// <param name="water">Whether there is any in the way's corridor or right beside it.</param>
    private double WeighWalk(Searcher s, int begin, int past, Vector3 from, Vector3 to, NavFilter filter, NavRules? rules, bool water, ref bool swims)
    {
        var corridor = s.Path.AsSpan(begin, past - begin);
        s.Query.FindStraightPath(Rc(from), Rc(to), corridor, corridor.Length, s.Straight, out var n, MaxCorners, DtStraightPathOptions.DT_STRAIGHTPATH_ALL_CROSSINGS);
        var extra = 0.0;
        var first = 0;
        for (var i = 0; i + 1 < n; i++)
        {
            var polygon = s.Straight[i].refs;
            var a = V(s.Straight[i].pos);
            // Along an edge it shares Detour can name the far end before the crossings on the way there.
            while (i + 2 < n && Back(a, V(s.Straight[i + 1].pos), V(s.Straight[i + 2].pos)))
            {
                s.Straight[i + 1] = s.Straight[i];
                i++;
            }
            var b = V(s.Straight[i + 1].pos);
            var length = Vector3.Distance(a, b);
            if (length < 1e-4f || polygon == 0) continue;
            // Along an edge Detour names no crossing either, and the piece runs on past the polygon it is named for: all those up to the next crossing count.
            first += Math.Max(0, corridor[first..].IndexOf(polygon));
            var next = s.Straight[i + 1].refs is not 0 and var there ? corridor[first..].IndexOf(there) : -1;
            var under = next < 0 ? corridor[first..] : corridor.Slice(first, next + 1);
            var dry = water ? Cheap(s, under, a, b, NoWater, Dry) : 1;
            var swum = length * (1 - dry);
            var (avoided, either) = (0.0, 0.0);
            if (filter.AvoidPolygons != null)
            {
                var off = Cheap(s, under, a, b, OffLine, OffLine);
                avoided = length * (1 - off);
                // Dry only on the line's ground, and off that only in the water: a corridor there costs one or the other, so the cheaper of them.
                if (water) either = length * Math.Max(0, dry + off - Cheap(s, under, a, b, DryOrOff, DryOrOff) - Cheap(s, under, a, b, DryAndOff, DryAndOff));
            }
            extra += (Settings.SwimCost - 1) * swum + AvoidLine.Factor * avoided + Math.Min(Settings.SwimCost - 1, AvoidLine.Factor) * either;
            swims |= swum > 0;
            if (avoided > 0 || rules?.Extra(a, b) > 0) s.Dear.Add(polygon);
        }
        return extra;

        static bool Back(Vector3 from, Vector3 over, Vector3 to)
        {
            Vector2 on = new(over.X - from.X, over.Z - from.Z), back = new(to.X - over.X, to.Z - over.Z);
            return Vector2.Dot(on, back) < 0 && MathF.Abs(on.X * back.Y - on.Y * back.X) < 0.001f * on.Length();
        }

        bool Dry(long beyond) => mesh.GetPolyArea(beyond, out var area).Succeeded() && area == GroundTileBuilder.DetourGround;
        bool NoWater(long under) => !(mesh.GetPolyArea(under, out var area).Succeeded() && area == GroundTileBuilder.DetourWater);
        bool OffLine(long under) => !filter.AvoidPolygons!.Contains(under);
        bool DryAndOff(long under) => Dry(under) && OffLine(under);
        bool DryOrOff(long under) => Dry(under) || OffLine(under);
    }

    /// <summary>
    /// How much of a piece of a walk, from 0 to 1, has cheap ground under it or right beside it: along a shore one walks, and beside the line to keep away from one is off it,
    /// whichever of the polygons there the corridor goes through. So the same line has one price in every corridor.
    /// </summary>
    /// <param name="under">The corridor's polygons the piece runs through or past. By Detour's rounding it can also run beside them.</param>
    /// <param name="cheap">Whether a polygon is cheap to be on.</param>
    /// <param name="beside">Whether one next to the corridor is cheap to walk along.</param>
    private double Cheap(Searcher s, ReadOnlySpan<long> under, Vector3 a, Vector3 b, Func<long, bool> cheap, Func<long, bool> beside)
    {
        if (!DearNear(under)) return 1;
        var (low, all) = (s.CheapParts, s.Parts);
        low.Clear();
        all.Clear();
        foreach (var polygon in under)
        {
            var own = cheap(polygon);
            AddParts(own ? low : all, polygon, a, b);
            mesh.GetTileAndPolyByRefUnsafe(polygon, out var tile, out var poly);
            for (var k = poly.firstLink; k != DtDetour.DT_NULL_LINK; k = tile.links[k].next)
            {
                if (tile.links[k].refs is not (not 0 and var beyond) || tile.links[k].edge >= poly.vertCount) continue;
                if (beside(beyond)) AddParts(low, beyond, a, b);
                else if (!cheap(beyond)) AddParts(all, beyond, a, b);
            }
        }
        all.AddRange(low);
        // Where no polygon is found, the one the piece is named for counts.
        var share = cheap(under[0]) ? 1 - Length(all) + Length(low) : Length(low);
        return share > 0.999 ? 1 : share;

        // Asked first: most pieces have nothing dear anywhere near.
        bool DearNear(ReadOnlySpan<long> polygons)
        {
            foreach (var polygon in polygons)
            {
                if (!cheap(polygon)) return true;
                mesh.GetTileAndPolyByRefUnsafe(polygon, out var tile, out var poly);
                for (var k = poly.firstLink; k != DtDetour.DT_NULL_LINK; k = tile.links[k].next)
                    if (tile.links[k].refs is not 0 and var beyond && tile.links[k].edge < poly.vertCount && !cheap(beyond)) return true;
            }
            return false;
        }

        static double Length(List<(double From, double To)> parts)
        {
            parts.Sort();
            double sum = 0, upTo = 0;
            foreach (var (from, to) in parts)
            {
                sum += Math.Max(0, to - Math.Max(from, upTo));
                upTo = Math.Max(upTo, to);
            }
            return sum;
        }
    }

    /// <summary>
    /// The parts of a line from a to b (0 to 1) that run along an edge of a polygon, just inside it, the line taken as it is and a hair to either side: Detour's rounding of a shared stretch
    /// puts a corner beside the shore it lies on, and the line on from there runs a few thousandths of a yalm off it. Farther inside, the polygon can as well lie over or under the line, on
    /// another storey.
    /// </summary>
    private void AddParts(List<(double From, double To)> parts, long reference, Vector3 a, Vector3 b)
    {
        const double hair = 0.004, slack = 0.001, rim = 0.07; // The rim: half a 255th of the longest edge there is, a tile's.
        mesh.GetTileAndPolyByRefUnsafe(reference, out var tile, out var poly);
        double alongX = (double)b.X - a.X, alongZ = (double)b.Z - a.Z;
        var across = Math.Max(1e-9, Math.Sqrt(alongX * alongX + alongZ * alongZ));
        // Which way round its corners go: a polygon folded over its neighbour goes the other way.
        double round = 0;
        for (int j = 0, k = poly.vertCount - 1; j < poly.vertCount; k = j++)
        {
            Vector3 p = Corner(tile.data, poly.verts[k]), q = Corner(tile.data, poly.verts[j]);
            round += ((double)q.X - a.X) * (p.Z - a.Z) - ((double)p.X - a.X) * (q.Z - a.Z);
        }
        for (var side = -1; side <= 1; side++)
        {
            double x = a.X - alongZ / across * hair * side, z = a.Z + alongX / across * hair * side;
            double from = 0, to = 1;
            for (var j = 0; j < poly.vertCount && from < to; j++)
            {
                var (inside, turn) = Off(j);
                Cut(inside + slack, turn, ref from, ref to);
            }
            for (var j = 0; j < poly.vertCount && from < to; j++)
            {
                var (inside, turn) = Off(j);
                var (begin, end) = (from, to);
                Cut(rim - inside, -turn, ref begin, ref end);
                if (begin < end) parts.Add((begin, end));
            }

            // How far inside an edge the line begins, and how much farther inside it ends.
            (double Inside, double Turn) Off(int j)
            {
                Vector3 p = Corner(tile.data, poly.verts[j]), q = Corner(tile.data, poly.verts[(j + 1) % poly.vertCount]);
                if (round < 0) (p, q) = (q, p);
                double edgeX = (double)q.X - p.X, edgeZ = (double)q.Z - p.Z, edge = Math.Max(1e-9, Math.Sqrt(edgeX * edgeX + edgeZ * edgeZ));
                return ((edgeZ * (x - p.X) - edgeX * (z - p.Z)) / edge, (edgeZ * alongX - edgeX * alongZ) / edge);
            }
        }

        // Leaves of from..to what lies on the right side: where off + t * turn is over 0.
        static void Cut(double off, double turn, ref double from, ref double to)
        {
            if (Math.Abs(turn) < 1e-9) to = off < 0 ? 0 : to;
            else if (turn > 0) from = Math.Max(from, -off / turn);
            else to = Math.Min(to, -off / turn);
        }
    }
}
