using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Logic.Nav.Air;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Maps;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// Maps that are built whole, as the trip planner asks them (no waits): the lab tool's bench maps of a zone, and a zone's saved map loaded
/// for the teleport choice (<see cref="SavedZoneMaps"/>, <see cref="MapTravelTimes"/>). The zone's shipped fixes apply as in game.
/// </summary>
public sealed class LoadedTripMaps(GroundMap ground, AirMap? air, ZoneFixes fixes) : ITripMaps
{
    public NavRules Costs { get; } = fixes.HasCosts ? new NavRules { StepCosts = fixes } : NavRules.None;

    /// <summary>
    /// The extra searches given no time, as the plan in game dropped them (<see cref="TripReplay.Dropped"/>); every other search gets all
    /// the time it wants.
    /// </summary>
    public IReadOnlyCollection<RouteKind> Dropped { get; init; } = Array.Empty<RouteKind>();

    public TimeSpan ExtraTime(RouteKind kind) => Dropped.Contains(kind) ? TimeSpan.Zero : Timeout.InfiniteTimeSpan;

    public Task<NavAnswer<GroundPath?>> Walk(Vector3 from, Vector3 to, CancellationToken cancel)
        => GroundPath(from, to, GroundLinkUse.Movement);

    public Task<NavAnswer<GroundPath?>> WalkOnFloor(Vector3 from, Vector3 to, CancellationToken cancel)
        => GroundPath(from, to, GroundLinkUse.WalkOver);

    public Task<NavAnswer<GroundPath?>> WalkAvoiding(Vector3 from, Vector3 to, IReadOnlyList<Vector3> avoid, CancellationToken cancel)
        => Task.FromResult(new NavAnswer<GroundPath?>(NavStatus.Ready,
            ground.FindPath(from, to, rules: Costs with { Links = GroundLinkUse.Movement, Avoid = new AvoidLine(avoid) })));

    private Task<NavAnswer<GroundPath?>> GroundPath(Vector3 from, Vector3 to, GroundLinkUse use)
        => Task.FromResult(new NavAnswer<GroundPath?>(NavStatus.Ready, ground.FindPath(from, to, rules: Costs with { Links = use })));

    public Task<NavStatus> FlightReady(CancellationToken cancel) => Task.FromResult(air == null ? NavStatus.NoFlightMap : NavStatus.Ready);

    public bool FlightNow => air != null;

    public Vector3? Lift(Vector3 point, AirMode mode) => air != null && air.Snap(point, mode, out var free) ? free : null;

    public Vector3? DiveSurface(Vector3 free) => air?.DiveSurface(free);

    public float? SolidUnder(Vector3 free)
        => air?.SolidUnder(free) is { } floor && (ground.HeightAt(free.X, free.Z, floor, ITripMaps.WaterTop) == null
            || ground.HeightAt(free.X, free.Z, floor, ITripMaps.WaterTop, walkOnly: true) != null)
            ? floor : null;

    public Vector3? AirNear(Vector3 point, AirMode mode, Vector3 from) => air != null && air.Snap(point, mode, from, out var free) ? free : null;

    public AirPath Fly(Vector3 from, Vector3 to, AirMode mode) => air?.Find(from, to, mode) ?? AirPath.None(AirReason.StartNotFree);

    public AirPath Fly(Vector3 from, Vector3 to, AirMode mode, CancellationToken cancel) => air?.Find(from, to, mode, cancel) ?? AirPath.None(AirReason.StartNotFree);

    public bool NoLanding(Vector3 point) => ground.NoLanding(point);
    public bool? SmallIsland(Vector3 point, float maxSpan) => ground.SmallIsland(point, maxSpan);
    public bool? SmallIsland(Vector3 point) => ground.SmallIsland(point);

    public bool GroundTurnClear(Vector3 from, Vector3 to)
        => !fixes.TurnCrossesCost(from, to) && ground.GroundTurnClear(from, to);

    public float? WalkHeight(Vector3 from, Vector3 to) => ground.WalkHeight(from, to);

    public bool AirTurnClear(Vector3 from, Vector3 to) => air?.Clear(from, to) == true;
    public bool AirShortcutClear(Vector3 from, Vector3 to) => AirTurnClear(from, to);

    public float? FreeHeight(Vector3 from, Vector3 to) => air?.FreeAbove(from, to);

    public bool AirPathClear(IReadOnlyList<Vector3> points)
    {
        if (air == null || points.Count < 2) return false;
        for (var i = 1; i < points.Count; i++)
            if (!air.Clear(points[i - 1], points[i])) return false;
        return true;
    }

    public bool GroundPathClear(IReadOnlyList<Vector3> points)
    {
        for (var i = 1; i < points.Count; i++)
            if (fixes.TurnCrossesCost(points[i - 1], points[i])) return false;
        return ground.GroundPathClear(points);
    }

    public WallRoom? WallDistance(Vector3 point, float reach) => ground.WallDistance(point, reach);

    public Vector3? RandomPointWithin(Vector3 centre, float radius, float rise, ulong seed) => ground.RandomPointWithin(centre, radius, rise, seed);

    public Vector3? JoinedGroundNear(Vector3 point, float across, float rise, Vector3 from) => ground.NearestJoined(point, across, rise, from, noPockets: true);

    public IReadOnlyList<Vector3> StandIns(Vector3 goal, float range, float rise, Vector3 from, Vector3 lean, int most)
        => ground.StandIns(goal, range, rise, from, lean, most);

    public IReadOnlyList<Vector3>? GroundCurve(IReadOnlyList<Vector3> points, float clearance)
    {
        if (ground.GroundCurve(points, clearance) is not { } placed) return null;
        for (var i = 1; i < placed.Count; i++)
            if (fixes.TurnCrossesCost(placed[i - 1], placed[i])) return null;
        return placed;
    }

    public SideRoom? FreeWidth(Vector3 from, Vector3 to, float reach) => ground.FreeWidth(from, to, reach);

    /// <summary>The margin the bench's ground was built with (<c>--radius</c>).</summary>
    public float WallMargin => ground.Settings.AgentRadius;

    public NavAnswer<float?> GroundUnder(Vector3 point, float depth)
    {
        if (air != null)
        {
            if (air.FloorUnder(point) is not { } floor || point.Y - floor > depth + air.Settings.Margin) return new(NavStatus.Ready, null);
            var height = ground.HeightAt(point.X, point.Z, floor, 2.5f, walkOnly: true);
            return new(NavStatus.Ready, height <= point.Y ? height : null);
        }
        for (var below = 0f; below <= depth; below += 4f)
        {
            var height = ground.HeightAt(point.X, point.Z, point.Y - below - 2f, 2f, walkOnly: true);
            if (height <= point.Y) return new(NavStatus.Ready, height);
        }
        return new(NavStatus.Ready, null);
    }
}
