using System;
using System.Collections.Generic;
using System.Numerics;
using DotRecast.Core.Numerics;
using DotRecast.Detour;

namespace Provenance.Core.Logic.Nav.Ground;

/// <summary>
/// Extra cost for a step of a ground search, in yalms (never below 0): where the learned stuck spots plug in, a soft
/// cost that steers round a spot and never forbids it (the owner's rule; the store itself, up to 64 spots a zone and
/// 512 in all, each kept 14 days, is stage 4's step 5). Called for every step the search weighs, on the searching
/// thread, so it must answer fast and from data it doesn't change while searches run.
/// </summary>
public interface IStepCosts
{
    /// <summary>What a step from <paramref name="from"/> to <paramref name="to"/> costs on top of its length.</summary>
    float Extra(Vector3 from, Vector3 to);
}

/// <summary>Which off-mesh connections a caller can traverse between ground polygons.</summary>
public enum GroundLinkUse : byte { All, WalkOver, Movement }

/// <summary>What one ground search must keep to beyond the map itself. <see cref="None"/>: nothing.</summary>
public sealed record NavRules
{
    public static readonly NavRules None = new();

    public GroundLinkUse Links { get; init; }

    /// <summary>Links (<see cref="GroundLink.Id"/>) that failed this session: never taken again until the next one.</summary>
    public IReadOnlySet<uint>? BadLinks { get; init; }

    /// <summary>Shipped costs for steps within special areas of the zone.</summary>
    public IStepCosts? StepCosts { get; init; }

    /// <summary>Directional costs from failures on this player's trips.</summary>
    public StuckRouteCosts? Learned { get; init; }

    /// <summary>Where to report that the only available route still crosses a repeatedly blocked spot.</summary>
    public Action<string>? Report { get; init; }

    /// <summary>
    /// A line the search keeps away from (a trip's first way, when a second one is looked for): its cost goes into the search only,
    /// never into the way's routing cost, which stays what the way costs to walk.
    /// </summary>
    public AvoidLine? Avoid { get; init; }

    /// <summary>Query-time penalties for a segment, used both during the search and for the corners it returns.</summary>
    internal float Extra(Vector3 from, Vector3 to, uint link = 0, bool walked = true)
    {
        var cost = Learned?.Extra(from, to, link, walked) ?? 0;
        if (walked && StepCosts is { } extra && extra.Extra(from, to) is var areaCost && areaCost > 0)
            cost += areaCost;
        return cost;
    }
}

/// <summary>
/// The ground search's query filter: which polygons and links may be used, and what a step costs. A polygon costs
/// its length (times <see cref="GroundSettings.SwimCost"/> on water), as Detour's default filter had it; a link costs
/// what taking it costs (<see cref="LinkCost"/>); <see cref="NavRules"/> refuse links that failed this visit and
/// add the learned stuck spots' costs. With no links in the map and no rules its answers are
/// Detour's default filter's to the bit, so the map's paths are what they were.
/// </summary>
/// <remarks>
/// Every cost stays at least the straight length of its step (penalties are added, an interaction's time is the
/// larger of the two), so the search's straight-line estimate still never overshoots and it keeps finding the cheapest
/// way. A link's kind travels in its Detour area (<see cref="GroundTileBuilder.LinkArea"/>), its id in the connection's
/// user id. Immutable: one filter may serve many searches at once.
/// </remarks>
public sealed class NavFilter : IDtQueryFilter
{
    /// <summary>What a jump costs on top of its length, in yalms: it is taken only when it saves more than this (the owner's rule).</summary>
    public const float JumpCost = 15f;
    /// <summary>What a drop off a ledge costs on top of its length, in yalms.</summary>
    public const float DropCost = 5f;
    /// <summary>The character's speed on foot (<c>MoveControl</c>), turning an interaction's time into yalms.</summary>
    public const float RunSpeed = 6f;

    private readonly int include;
    private readonly int exclude;
    private readonly float swimCost;
    private readonly NavRules rules;
    private readonly Dictionary<long, List<Vector3>>? retryDirections;
    private readonly IReadOnlySet<long>? avoidPolygons;

    /// <param name="walkOnly">Walked ground only: no tops of water and no links (landing, the step out of water).</param>
    public NavFilter(GroundSettings settings, bool walkOnly = false, NavRules? rules = null)
        : this(settings, walkOnly, rules, null) { }

    /// <param name="avoidPolygons">The polygons <see cref="NavRules.Avoid"/>'s line runs through: a step through one costs more (<see cref="AvoidLine"/>).</param>
    internal NavFilter(GroundSettings settings, bool walkOnly, NavRules? rules, Dictionary<long, List<Vector3>>? retryDirections,
        IReadOnlySet<long>? avoidPolygons = null)
    {
        this.avoidPolygons = avoidPolygons;
        include = walkOnly ? (int)GroundFlags.Walk : (int)(GroundFlags.Walk | GroundFlags.Swim | GroundFlags.Link);
        exclude = walkOnly ? (int)GroundFlags.Swim : 0;
        swimCost = settings.SwimCost;
        this.rules = rules ?? NavRules.None;
        this.retryDirections = retryDirections;
    }

    /// <summary>All the ground there is for this filter; null: no limit. For a search that only matters where it stays on it.</summary>
    internal IReadOnlySet<long>? Only { get; init; }

    /// <summary>The polygons <see cref="NavRules.Avoid"/>'s line runs through, as given.</summary>
    internal IReadOnlySet<long>? AvoidPolygons => avoidPolygons;

    /// <summary>
    /// How long an interaction link takes, in seconds, from the first word with its holder to standing at the other
    /// end (talk, menu, Yes/No, the ride or the loading screen). Starting values, to be tuned once measured in game;
    /// a gil price never counts (the owner's rule: ferries and lifts are always taken when they help).
    /// </summary>
    public static float InteractionSeconds(LinkKind kind) => kind switch
    {
        LinkKind.Lift => 12f,
        LinkKind.Shard => 10f,
        LinkKind.Transporter => 15f,
        LinkKind.Cosmoliner => 15f,
        LinkKind.WardSubdivision => 15f,
        _ => 0f,
    };

    /// <summary>
    /// What taking a link costs, in yalms, for a link <paramref name="length"/> yalms from end to end: a jump or a drop
    /// its length plus <see cref="JumpCost"/> or <see cref="DropCost"/>; a door its length; an interaction (a lift, a
    /// shard, a ferry, a cosmoliner, a ward's other half) its time at <see cref="RunSpeed"/>, or its length when that is more.
    /// </summary>
    public static float LinkCost(LinkKind kind, float length) => kind switch
    {
        LinkKind.Jump => length + JumpCost,
        LinkKind.Drop => length + DropCost,
        LinkKind.Door => length,
        _ => MathF.Max(length, InteractionSeconds(kind) * RunSpeed),
    };

    public bool PassFilter(long refs, DtMeshTile tile, DtPoly poly)
    {
        if ((poly.flags & include) == 0 || (poly.flags & exclude) != 0) return false;
        if (Only is { } only && !only.Contains(refs)) return false;
        if (poly.GetPolyType() != DtPolyTypes.DT_POLYTYPE_OFFMESH_CONNECTION) return true;
        var kind = GroundTileBuilder.KindOfArea(poly.GetArea());
        if (rules.Links == GroundLinkUse.WalkOver && kind != LinkKind.WalkOver) return false;
        if (rules.Links == GroundLinkUse.Movement && kind is not (LinkKind.WalkOver or LinkKind.Jump or LinkKind.Drop or LinkKind.Door)) return false;
        return rules.BadLinks is not { Count: > 0 } bad || !bad.Contains(LinkId(tile, poly));
    }

    public float GetCost(RcVec3f pa, RcVec3f pb, long prevRef, DtMeshTile prevTile, DtPoly prevPoly, long curRef, DtMeshTile curTile, DtPoly curPoly,
        long nextRef, DtMeshTile nextTile, DtPoly nextPoly)
    {
        var length = RcVec3f.Distance(pa, pb);
        var from = new Vector3(pa.X, pa.Y, pa.Z);
        var to = new Vector3(pb.X, pb.Y, pb.Z);
        // PassFilter is blind to direction. For the retry, prefer any other corridor to traversing these
        // polygons forwards. Keep every cost finite, then check the pulled corners before accepting the result.
        var retry = 0f;
        if (retryDirections != null && retryDirections.TryGetValue(curRef, out var headings))
            foreach (var direction in headings)
                if (Vector3.Dot(to - from, direction) > 1e-5f) { retry = 1_000_000f; break; }
        // A second way keeps away from the first's line on every step, a jump, a drop or a door beside it included (else it would favour
        // a jump next to the first way's corridor).
        var avoid = rules.Avoid is { } line ? line.Extra(from, to) + (avoidPolygons?.Contains(curRef) == true ? AvoidLine.Factor * length : 0) : 0;
        if (curPoly.GetPolyType() == DtPolyTypes.DT_POLYTYPE_OFFMESH_CONNECTION && GroundTileBuilder.KindOfArea(curPoly.GetArea()) is { } kind)
        {
            return retry + LinkCost(kind, length) + rules.Extra(from, to, LinkId(curTile, curPoly), kind == LinkKind.WalkOver) + avoid;
        }
        var cost = curPoly.GetArea() == GroundTileBuilder.DetourWater ? length * swimCost : length * 1f;
        return retry + cost + rules.Extra(from, to) + avoid;
    }

    /// <summary>The id of the link an off-mesh polygon stands for (<see cref="GroundLink.Id"/>).</summary>
    internal static uint LinkId(DtMeshTile tile, DtPoly poly)
    {
        var index = poly.index - tile.data.header.offMeshBase;
        return index >= 0 && index < tile.data.offMeshCons.Length ? (uint)tile.data.offMeshCons[index].userId : 0;
    }
}
