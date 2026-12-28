using System;
using System.Collections.Generic;
using System.Numerics;

namespace Provenance.Core.Logic.Nav.Ground;

/// <summary>How a search on the ground map ended.</summary>
public enum PathEnd : byte
{
    /// <summary>The path reaches the walkable point nearest the goal.</summary>
    Complete,
    /// <summary>
    /// The goal can't be reached on the ground from the start, with every tile the search came to built: the path
    /// ends at the reachable point that lies nearest the goal (a drop, a jump, flying or a gate may be needed).
    /// </summary>
    Unreachable,
    /// <summary>
    /// The search ran into tiles that are not built yet (<see cref="GroundPath.Needed"/>): the path ends at the
    /// point nearest the goal it could reach so far. Build those tiles and search again.
    /// </summary>
    NeedsTiles,
    /// <summary>No walkable ground near the start, and every tile there is built.</summary>
    StartOffMesh,
    /// <summary>No walkable ground near the goal, and every tile there is built.</summary>
    GoalOffMesh,
}

/// <summary>A link followed between this corner and the next one on a ground path.</summary>
public readonly record struct GroundCrossing(int Corner, uint Link, LinkKind? Kind);

/// <summary>
/// The result of <see cref="GroundMap.FindPath"/>: the corners to walk through, from the start's point on the ground to
/// the end, pulled tight round corners. The last corner is a point on the ground map, never the raw goal: where the
/// goal itself is off the ground (a node on a rock, a point in the air), the path ends at the walkable point nearest it.
/// </summary>
public sealed class GroundPath
{
    /// <summary>A side ledge this far above a goal on a different floor is too high to count as arrival.</summary>
    internal const float BesideAbove = 1.5f;

    private static readonly IReadOnlyList<Vector3> NoCorners = Array.Empty<Vector3>();
    private static readonly IReadOnlyList<TileCoord> NoTiles = Array.Empty<TileCoord>();
    private static readonly IReadOnlyList<GroundCrossing> NoLinks = Array.Empty<GroundCrossing>();

    public GroundPath(PathEnd end, IReadOnlyList<Vector3>? corners = null, IReadOnlyList<TileCoord>? needed = null, int polygons = 0, int searched = 0,
        IReadOnlyList<GroundCrossing>? links = null)
    {
        End = end;
        Links = links ?? NoLinks;
        Corners = corners ?? NoCorners;
        Needed = needed ?? NoTiles;
        Polygons = polygons;
        Searched = searched;
        var length = 0f;
        for (var i = 1; i < Corners.Count; i++) length += Vector3.Distance(Corners[i - 1], Corners[i]);
        Length = length;
        RoutingCost = length;
        foreach (var crossing in Links)
        {
            if (crossing.Kind is not { } kind || crossing.Corner < 0 || crossing.Corner >= Corners.Count - 1) continue;
            var across = Vector3.Distance(Corners[crossing.Corner], Corners[crossing.Corner + 1]);
            RoutingCost += NavFilter.LinkCost(kind, across) - across;
        }
    }

    public PathEnd End { get; }

    /// <summary>From the start's point on the ground to the end; empty when the start or the goal is off the map.</summary>
    public IReadOnlyList<Vector3> Corners { get; }

    /// <summary>Along the corners, in yalms.</summary>
    public float Length { get; }

    /// <summary>Distance plus the shipped and learned costs along this walk, for comparing it with local transport.</summary>
    public float RoutingCost { get; internal set; }

    /// <summary>The ground route still crosses a recent repeated failure after trying to go round it.</summary>
    public bool CrossesRepeatedSpot { get; internal set; }

    internal void ApplyCosts(NavRules rules) => RoutingCost = CostUnder(rules);

    /// <summary>What the way costs with the rules' extra costs on its steps, its own routing cost left as it is.</summary>
    internal float CostUnder(NavRules rules)
    {
        var cost = RoutingCost;
        var nextLink = 0;
        for (var i = 0; i + 1 < Corners.Count; i++)
        {
            GroundCrossing? link = nextLink < Links.Count && Links[nextLink].Corner == i ? Links[nextLink++] : null;
            cost += rules.Extra(Corners[i], Corners[i + 1], link?.Link ?? 0, link == null || link.Value.Kind == LinkKind.WalkOver);
        }
        return cost;
    }

    /// <summary>
    /// For <see cref="PathEnd.NeedsTiles"/>: the tiles to build before searching again, the most promising first (those
    /// the search reached at the lowest cost plus the straight distance on to the goal).
    /// </summary>
    public IReadOnlyList<TileCoord> Needed { get; }

    /// <summary>How many polygons the path runs through (for statistics).</summary>
    public int Polygons { get; }

    /// <summary>
    /// How many polygons the search looked at. When the goal is out of reach that is every polygon reachable from
    /// the start (as far as the map is built): the size of the start's island.
    /// </summary>
    internal int Searched { get; }

    /// <summary>
    /// What the any-angle search says the way costs (length seen from above, links at their price), where it was the one that found it
    /// (<see cref="WaySearch.Polyanya"/>); null for Detour's ways.
    /// </summary>
    internal double? SearchCost { get; init; }

    /// <summary>The any-angle search was asked and stopped at its limit, so that this is Detour's answer.</summary>
    internal bool SearchGaveUp { get; set; }

    public bool IsComplete => End == PathEnd.Complete;

    /// <summary>
    /// Where the path takes a <see cref="GroundLink"/>: the corner where it starts (the next corner is where it
    /// lands), the link's id and how it is traversed.
    /// </summary>
    public IReadOnlyList<GroundCrossing> Links { get; }

    internal bool CanWalkLinks()
    {
        foreach (var link in Links)
            if (link.Kind != LinkKind.WalkOver) return false;
        return true;
    }

    /// <summary>Every crossing has both endpoints in travel order and can be taken by the trip driver.</summary>
    internal bool CanTraverseLinks()
    {
        var previous = -1;
        foreach (var crossing in Links)
        {
            if (crossing.Corner <= previous || crossing.Corner >= Corners.Count - 1 ||
                crossing.Kind is not (LinkKind.WalkOver or LinkKind.Jump or LinkKind.Drop or LinkKind.Door)) return false;
            previous = crossing.Corner;
        }
        return true;
    }

    public override string ToString() => $"{End}: {Corners.Count} corners, {Length:0.0} yalms" + (Needed.Count > 0 ? $", needs {string.Join(" ", Needed)}" : "");
}
