using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using DotRecast.Detour;
using Provenance.Core.Logic.Nav.Ground.Search;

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
    /// The corridor pulled tight may be this much longer, in yalms, than the search says: Detour's rounding of a shared stretch (an eighth of a
    /// yalm at most) moves a corner a little. More than that is another corner (<see cref="OwnLine"/>).
    /// </summary>
    private const double Astray = 0.1;
    /// <summary>How often the search is asked again to keep off what made its ways dear, before Detour's way is held against them.</summary>
    private const int MostTries = 3;

    /// <summary>Added to the price of a way over a spot one got stuck at over and over: any way round it is better, as in today's answers.</summary>
    private const double StuckAgain = 1e6;

    /// <summary>The tiles as that search reads them; made with its first question.</summary>
    private TileViews? views;

    /// <summary>How many tiles' views are kept, and their size in memory: for measuring.</summary>
    internal (int Count, long Bytes) Views => views is { } v ? (v.Kept, v.Bytes) : default;

    /// <summary>The nodes the search may make for one way before it gives up.</summary>
    internal int SearchLimit { get; set; } = AnyAngleSearch.MostNodes;

    /// <summary>
    /// The way by the any-angle search, its corridor in the searcher's path as Detour's search would leave it, or null for anything but a way
    /// found: then Detour is asked, which also knows how near one can get and which tiles are missing.
    /// </summary>
    /// <remarks>
    /// Exact on plain, level ground and over links: the shortest way costs nothing extra, so it is the cheapest and is taken as it is. What the
    /// search doesn't know (water, shipped and learned costs, a line to keep away from, slopes) is not exact: where its way costs more than the
    /// least there can be, it is asked again to keep off the polygons that made it dear, Detour's way joins the ways found (and, where that one
    /// is cheaper, the shortest over no other dear ground than Detour crossed), and the cheapest by today's price is taken
    /// (<see cref="Weigh"/>). So a way is never dearer than Detour's, but it need not be the cheapest there is.
    /// </remarks>
    private Way? AnyAngle(Searcher s, long startRef, Vector3 start, long goalRef, Vector3 goal, NavFilter filter, NavRules? rules)
    {
        HashSet<long>? open = null;
        s.Dear.Clear();
        if (Ask(false) is not { } shortest) return null;
        var (dry, price) = (false, double.PositiveInfinity);
        var best = shortest;
        long[] corridor = [];
        var least = Least(shortest, start, goal, s.AnyAngle!.Cost);
        if (Weigh(s, shortest, start, filter, rules, ref dry) - least <= WorthTaking) return shortest;

        Hold(shortest);
        for (var tries = 0; tries < MostTries; tries++)
        {
            var before = (dry, s.Dear.Count);
            // Nothing costs less than its length, so once the shortest way that is left is dearer than the best one, so are all the others.
            if (Ask(dry) is not { } other || s.AnyAngle.Cost >= price) break;
            Hold(other);
            if (before == (dry, s.Dear.Count)) break;
        }

        var status = s.Query.FindPath(startRef, goalRef, Rc(start), Rc(goal), filter, s.Path, out var count, MaxPathPolygons);
        if (!status.Failed() && count > 0 && s.Path[count - 1] == goalRef
            && Pulled(s, PathEnd.Complete, null, count, start, goalRef, goal, filter, rules) is var detours && detours.Path.Corners.Count > 0 && Hold(detours))
        {
            open = new HashSet<long>(corridor);
            if (Ask(dry) is { } straighter && Weigh(s, straighter, start, filter, rules, ref dry) <= price + WorthTaking) return straighter;
        }
        corridor.CopyTo(s.Path, 0);
        return best;

        // Whether the way, or the one that goes round where it got stuck over and over, is the cheapest so far.
        bool Hold(Way way)
        {
            var its = Weigh(s, way, start, filter, rules, ref dry);
            if (its >= StuckAgain && RoundStuck(s, way, startRef, start, rules) is var round && !ReferenceEquals(round.Path, way.Path))
                (way, its) = (round, Weigh(s, round, start, filter, rules, ref dry));
            if (its >= price - WorthTaking) return false;
            (best, price, corridor) = (way, its, s.Path.AsSpan(0, way.Count).ToArray());
            return true;
        }

        Way? Ask(bool dry)
        {
            var known = LazyInitializer.EnsureInitialized(ref views, () => new TileViews(mesh));
            var search = s.AnyAngle ??= new AnyAngleSearch(mesh, known, tiles.ContainsKey);
            var end = search.Find(startRef, start, [new Goal(goalRef, goal)], filter, dry, s.Dear.Count > 0 ? s.Dear : null, open, SearchLimit);
            s.GaveUp |= end == SearchEnd.GaveUp;
            if (end != SearchEnd.Found || search.Corridor(s.Path) is not (> 0 and var count)) return null;
            var corners = Corners(s, start, goal, count, out var links);
            if (corners.Count == 0) return null;
            if (links == null && Across(corners) > search.Cost + Astray && !Swims(s, count)) corners = OwnLine(s, start, goal, goalRef, search);
            return new Way(new GroundPath(PathEnd.Complete, corners, null, count, search.Nodes, links) { SearchCost = search.Cost }, count, goalRef, goal);
        }
    }

    /// <summary>
    /// The way's corners as the search has them, set on the height of the ground: Detour keeps the stretch two tiles share in 255ths of the
    /// edge only, and where a corner lies at its end, the corridor pulled tight can go round the next corner instead.
    /// </summary>
    private static List<Vector3> OwnLine(Searcher s, Vector3 start, Vector3 goal, long goalRef, AnyAngleSearch search)
    {
        var corners = new List<Vector3> { OnGround(s.Path[0], start) };
        foreach (var (at, polygon) in search.Turns()) corners.Add(OnGround(polygon, new Vector3((float)at.X, start.Y, (float)at.Z)));
        corners.Add(OnGround(goalRef, goal));
        return corners;

        Vector3 OnGround(long polygon, Vector3 at) => s.Query.GetPolyHeight(polygon, Rc(at), out var height).Succeeded() ? at with { Y = height } : at;
    }

    private static double Across(List<Vector3> corners)
    {
        var length = 0.0;
        for (var i = 1; i < corners.Count; i++) length += Vector2.Distance(new(corners[i - 1].X, corners[i - 1].Z), new(corners[i].X, corners[i].Z));
        return length;
    }

    /// <summary>
    /// The least any way between the two can cost, from what the shortest costs seen from above: on foot it also has to climb from the one's
    /// height to the other's. (A link may climb for less than that, so with one on the shortest way only the length counts; one that is on
    /// another way alone, and saves more by its climb than it costs, is overlooked.)
    /// </summary>
    private static double Least(in Way shortest, Vector3 start, Vector3 goal, double cost)
        => shortest.Path.Links.Count > 0 ? cost : Math.Sqrt(cost * cost + (double)(goal.Y - start.Y) * (goal.Y - start.Y));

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
        if (rules is { Avoid: not null } or { StepCosts: not null } or { Learned: not null } || Swims(s, way.Count))
        {
            var first = 0;
            for (var i = 1; i < way.Count - 1; i++)
            {
                mesh.GetTileAndPolyByRefUnsafe(s.Path[i], out var tile, out var poly);
                if (poly.GetPolyType() != DtPolyTypes.DT_POLYTYPE_OFFMESH_CONNECTION) continue;
                var entered = 0;
                for (var k = poly.firstLink; k != DtDetour.DT_NULL_LINK; k = tile.links[k].next)
                    if (tile.links[k].refs == s.Path[i - 1]) entered = tile.links[k].edge;
                price += WeighWalk(s, first, i, start, Corner(tile.data, poly.verts[entered]), filter, rules, ref swims);
                start = Corner(tile.data, poly.verts[1 - entered]);
                first = i + 1;
            }
            price += WeighWalk(s, first, way.Count, start, way.End, filter, rules, ref swims);
        }
        return price;
    }

    private bool Swims(Searcher s, int count)
    {
        for (var i = 0; i < count; i++)
        {
            mesh.GetTileAndPolyByRefUnsafe(s.Path[i], out _, out var poly);
            if (poly.GetArea() == GroundTileBuilder.DetourWater) return true;
        }
        return false;
    }

    /// <summary>What the polygons under a walk add to it, piece by piece, one to a polygon.</summary>
    private double WeighWalk(Searcher s, int begin, int past, Vector3 from, Vector3 to, NavFilter filter, NavRules? rules, ref bool swims)
    {
        var corridor = s.Path.AsSpan(begin, past - begin);
        s.Query.FindStraightPath(Rc(from), Rc(to), corridor, corridor.Length, s.Straight, out var n, MaxCorners, DtStraightPathOptions.DT_STRAIGHTPATH_ALL_CROSSINGS);
        var extra = 0.0;
        for (var i = 0; i + 1 < n; i++)
        {
            var polygon = s.Straight[i].refs;
            var (a, b) = (V(s.Straight[i].pos), V(s.Straight[i + 1].pos));
            var length = Vector3.Distance(a, b);
            if (length < 1e-4f || polygon == 0) continue;
            mesh.GetTileAndPolyByRefUnsafe(polygon, out var tile, out var poly);
            if (poly.GetArea() == GroundTileBuilder.DetourWater && !AlongShore(tile, poly, a, b))
            {
                extra += (Settings.SwimCost - 1) * length;
                swims = true;
            }
            var avoided = filter.AvoidPolygons?.Contains(polygon) == true;
            if (avoided) extra += AvoidLine.Factor * length;
            if (avoided || rules?.Extra(a, b) > 0) s.Dear.Add(polygon);
        }
        return extra;
    }

    /// <summary>Whether a piece of a walk through a water polygon runs along an edge of it with dry ground beyond: that is walked, not swum.</summary>
    private bool AlongShore(DtMeshTile tile, DtPoly water, Vector3 a, Vector3 b)
    {
        const float on = 0.001f;
        for (var link = water.firstLink; link != DtDetour.DT_NULL_LINK; link = tile.links[link].next)
        {
            var edge = tile.links[link].edge;
            if (edge >= water.vertCount) continue;
            Vector3 p = Corner(tile.data, water.verts[edge]), q = Corner(tile.data, water.verts[(edge + 1) % water.vertCount]);
            if (Off(a) > on || Off(b) > on) continue;
            mesh.GetTileAndPolyByRefUnsafe(tile.links[link].refs, out _, out var beyond);
            if (beyond.GetArea() == GroundTileBuilder.DetourGround) return true;

            float Off(Vector3 v) => MathF.Abs((q.X - p.X) * (v.Z - p.Z) - (q.Z - p.Z) * (v.X - p.X)) / MathF.Max(1e-6f, Vector2.Distance(new(p.X, p.Z), new(q.X, q.Z)));
        }
        return false;
    }
}
