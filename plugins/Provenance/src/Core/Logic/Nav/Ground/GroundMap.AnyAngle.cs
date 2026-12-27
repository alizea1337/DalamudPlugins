using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using Provenance.Core.Logic.Nav.Ground.Search;

namespace Provenance.Core.Logic.Nav.Ground;

/// <summary>The part of the map that asks the any-angle search (<see cref="WaySearch.Polyanya"/>).</summary>
public sealed partial class GroundMap
{
    /// <summary>The tiles as that search reads them; made with its first question.</summary>
    private TileViews? views;

    /// <summary>How many tiles' views are kept, and their size in memory: for measuring.</summary>
    internal (int Count, long Bytes) Views => views is { } v ? (v.Kept, v.Bytes) : default;

    /// <summary>
    /// The way by the any-angle search, its corridor in the searcher's path as Detour's search would leave it, or null for anything but a way
    /// found: then Detour is asked, which also knows how near one can get and which tiles are missing.
    /// </summary>
    private Way? AnyAngle(Searcher s, long startRef, Vector3 start, long goalRef, Vector3 goal, NavFilter filter, NavRules? rules)
    {
        var known = LazyInitializer.EnsureInitialized(ref views, () => new TileViews(mesh));
        var search = s.AnyAngle ??= new AnyAngleSearch(mesh, known, tiles.ContainsKey);
        if (search.Find(startRef, start, [new Goal(goalRef, goal)], filter) != SearchEnd.Found) return null;
        var count = search.Corridor(s.Path);
        if (count == 0) return null;
        var corners = Corners(s, start, goal, count, out var links);
        if (corners.Count == 0) return null;
        return new Way(new GroundPath(PathEnd.Complete, corners, null, count, search.Nodes, links) { SearchCost = search.Cost }, count, goalRef, goal);
    }
}
