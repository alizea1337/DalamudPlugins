using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Logic.Nav.Air;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Nav.Maps;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>The zone's maps (<see cref="NavMaps"/>) as the trip planner asks them. Every wait is bounded.</summary>
public sealed class NavTripMaps : ITripMaps
{
    /// <summary>A path waits this long at most for its ground tiles.</summary>
    public static readonly TimeSpan WalkWait = TimeSpan.FromSeconds(12);
    /// <summary>
    /// A flight waits this long at most for the flight map (built after the tiles round the character) while it is really being made: a
    /// few seconds more are worth less than a whole way walked. As long as a plan's time (<see cref="Budget"/>) allows with
    /// <see cref="FlightSearch"/> left after it.
    /// </summary>
    public static readonly TimeSpan FlightWait = TimeSpan.FromSeconds(23);
    /// <summary>In a fight, or while nothing is being made, it waits this long at most.</summary>
    private static readonly TimeSpan ShortFlightWait = TimeSpan.FromSeconds(12);
    /// <summary>What a longer wait leaves of the plan's time for finding the flight.</summary>
    private static readonly TimeSpan FlightSearch = TimeSpan.FromSeconds(8);
    /// <summary>
    /// All the waits of one plan together end after this, within <see cref="Trip.PlanLimit"/> and the 40 seconds a trip
    /// (Travel) gives a path being worked out.
    /// </summary>
    public static readonly TimeSpan Budget = TimeSpan.FromSeconds(35);
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(200);
    /// <summary>The ground under a free point's floor is looked for this far either side of it.</summary>
    private const float FloorSlack = 2.5f;

    private readonly NavMaps maps;
    private readonly NavMaps.TripSnapshot trip;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly TimeSpan remaining;

    /// <summary>One per plan: its waits share <see cref="Budget"/>.</summary>
    public NavTripMaps(NavMaps maps) : this(maps, Budget) { }

    /// <param name="leftOut">The jumps and drops this plan may not take (<see cref="LeftOutLedges.Links"/>).</param>
    public NavTripMaps(NavMaps maps, TimeSpan remaining, IReadOnlySet<uint>? leftOut = null)
    {
        this.maps = maps;
        this.remaining = remaining < Budget ? remaining : Budget;
        trip = maps.SnapshotTrip(leftOut);
        trip.Waited = times.Waited;
    }

    private readonly PlanTimes times = new();

    /// <summary>Where the plan's time went (<see cref="PlanTimes.Line"/>), for the debug log.</summary>
    internal string TimesLine => times.Line;

    public bool Current => maps.Current(trip);
    internal bool WaitedForMap => trip.WaitedForMap;
    /// <summary>
    /// The character was fighting when the plan began: the flight map isn't waited for any longer than <see cref="ShortFlightWait"/>. A fight
    /// that starts during the wait doesn't shorten it.
    /// </summary>
    internal bool Fighting { get; init; }
    /// <summary>The plan is waiting for the zone's flight map right now.</summary>
    internal bool WaitingForFlight => waitingForFlight;
    private volatile bool waitingForFlight;

    /// <summary>
    /// A pending search needs more tiles. A ready search with no point found has checked the whole area. A nearby goal standing on
    /// floor of its own high over or deep under the ground joined to the character keeps that floor when the character may fly (a
    /// roof only reached by air); on foot the ground below stays, as a way up the map doesn't join may still lead there. A goal a little
    /// under the ground whose nearest floor is a sheet below it, joined to nothing, takes the character's ground over it (from the air, the
    /// ground the flight lands on). A goal with none of the character's ground near it takes the ground there that one of the
    /// <paramref name="links"/> that can be taken now sets the character down on (on foot, one it can walk to), and only without one the
    /// nearest ground further off. Where the goal's height is known (<paramref name="knownHeight"/>: not the character's own standing in for
    /// it), the nearest the goal of all these grounds is taken, so a platform far over or under the goal isn't.
    /// </summary>
    internal static NavAnswer<Vector3?> ResolveFloor(NavMaps maps, RouteFloor floor, Vector3 from, Vector3 goal, bool mayFly,
        Func<IReadOnlyList<NavLink>>? links = null, bool knownHeight = false)
    {
        if (floor == RouteFloor.Exact) return new(NavStatus.Ready, null);
        if (floor == RouteFloor.Flag) return maps.NearestJoined(goal, 3f, 400f, from);
        var near = maps.NearestJoined(goal, NearAcross, 200f, from);
        if (!near.IsReady) return near;
        if (near.Value is { } nearest && maps.GroundOverSheet(goal, nearest, from, SheetRise) is { IsReady: true, Value: { } over })
            return new(NavStatus.Ready, over);
        if (mayFly && near.Value is { } joined && MathF.Abs(joined.Y - goal.Y) > OwnFloorDrop)
        {
            var own = maps.Nearest(goal, OwnFloorAcross, OwnFloorRise, walkOnly: true);
            if (!own.IsReady) return own;
            if (own.Value != null) return own;
        }
        if (near.Value != null) return near;
        var usable = links?.Invoke() ?? [];
        Vector3? landed = null;
        foreach (var landing in usable.Select(l => l.To).Distinct())
        {
            // Only inside the box searched below: a landing further off asks for no tiles of its own.
            if (MathF.Abs(landing.X - goal.X) > FarAcross || MathF.Abs(landing.Z - goal.Z) > FarAcross) continue;
            var there = maps.NearestJoined(goal, NearAcross, 200f, landing, noPockets: true);
            if (!there.IsReady) return there;
            if (there.Value is not { } ground || landed is { } nearer && Vector3.Distance(nearer, goal) <= Vector3.Distance(ground, goal)
                || !mayFly && !LeadsThere(maps, usable, from, landing)) continue;
            if (!knownHeight) return there;
            landed = ground;
        }
        // None of the character's ground lies this near across, so none of it is nearer.
        if (landed is { } beside && Vector3.Distance(beside, goal) <= NearAcross) return new(NavStatus.Ready, beside);
        var far = maps.NearestJoined(goal, FarAcross, 300f, from);
        if (!far.IsReady || landed is not { } on) return far;
        return far.Value is { } walked && Vector3.Distance(walked, goal) < Vector3.Distance(on, goal) ? far : new(NavStatus.Ready, on);
    }

    /// <summary>
    /// Whether the character can walk to a link that sets it down at <paramref name="landing"/>, from where it stands or from where another
    /// such link sets it down. Only a link that leaves from a closed pocket no jump, drop or door leads onto is ruled out
    /// (<see cref="GroundMap.NearestJoined"/>): two larger grounds count as joined. Only the whole map can say no: on a part-built one open
    /// ground can look like a pocket.
    /// </summary>
    private static bool LeadsThere(NavMaps maps, IReadOnlyList<NavLink> links, Vector3 from, Vector3 landing)
    {
        if (maps.Progress.Phase != MapPhase.Ready) return true;
        var landings = new List<Vector3> { landing };
        for (var i = 0; i < landings.Count; i++)
            foreach (var link in links.Where(l => l.To == landings[i]).DistinctBy(l => l.From))
            {
                if (WalksTo(link, from)) return true;
                foreach (var before in links.Select(l => l.To).Distinct())
                    if (!landings.Contains(before) && WalksTo(link, before)) landings.Add(before);
            }
        return false;

        bool WalksTo(NavLink link, Vector3 start)
        {
            var reach = link.Holder.Type == LinkTrigger.Aetheryte ? LinkPlanner.CrystalReach : LinkPlanner.HolderReach;
            return maps.NearestJoined(link.From, reach, reach, start, noPockets: true, crossings: true) is not { IsReady: true, Value: null };
        }
    }

    /// <summary>Ground this far to either side of a goal lies near it.</summary>
    private const float NearAcross = 5f;

    /// <summary>With no ground near a goal, ground this far to either side of it is looked for.</summary>
    private const float FarAcross = 40f;

    /// <summary>A goal at most this far under the ground over a sheet is taken onto that ground (the Kobold marker lies 2 under it).</summary>
    private const float SheetRise = 3f;

    /// <summary>Walkable floor this close under or over a nearby goal is the goal's own (it stands on it).</summary>
    private const float OwnFloorAcross = 1f, OwnFloorRise = 2f;

    /// <summary>
    /// Joined ground this far above or below a goal standing on floor of its own isn't where the goal is. A hollow in a rock or a
    /// ledge by the path lies about level with the ground beside it, so the joined ground wins there.
    /// </summary>
    private const float OwnFloorDrop = 10f;

    private TimeSpan Left(TimeSpan most)
    {
        var left = remaining - clock.Elapsed;
        return left < TimeSpan.Zero ? TimeSpan.Zero : left < most ? left : most;
    }

    /// <summary>What is left of this plan's time (extra candidates are dropped when it runs out).</summary>
    public TimeSpan SearchTime => Left(Budget);

    /// <summary>
    /// A plan made on these maps, and the map it was made on (the fingerprints the lab tool prints for the same tiles), read
    /// after the plan's waits for tiles, in one look at the ground map, on the plan's own thread.
    /// </summary>
    public async Task<(TripPlan Plan, string Map)> PlanOnMap(TripRequest request, CancellationToken cancel, IReadOnlyList<NavLink> links,
        TripVariation variation, TripTimeModel model, IReadOnlyList<ZoneExit>? exits = null)
    {
        var plan = await TripPlanner.Plan(this, request, cancel, links, variation, model, exits).ConfigureAwait(false);
        times.End();
        var around = TripReplay.Around(request.From, request.To);
        return (plan, maps.MapPrint(trip, s => TripReplay.Box(request.From, request.To, around, s)));
    }

    public IDisposable? CheckingLanding() => times.Begin(PlanPart.Landing);

    public Task<NavAnswer<GroundPath?>> Walk(Vector3 from, Vector3 to, CancellationToken cancel)
        => Timed(() => maps.FindTripPath(from, to, Left(WalkWait), cancel, trip));

    private async Task<NavAnswer<GroundPath?>> Timed(Func<Task<NavAnswer<GroundPath?>>> search)
    {
        using var timed = times.Begin(PlanPart.Ground);
        return await search().ConfigureAwait(false);
    }

    public Task<NavAnswer<GroundPath?>> WalkAvoiding(Vector3 from, Vector3 to, IReadOnlyList<Vector3> avoid, CancellationToken cancel)
        => Timed(() => maps.FindTripPathAvoiding(from, to, avoid, Left(WalkWait), cancel, trip));

    public Task<NavAnswer<GroundPath?>> WalkOnFloor(Vector3 from, Vector3 to, CancellationToken cancel)
        => Timed(() => maps.FindWalkingPath(from, to, Left(WalkWait), cancel, trip));

    /// <summary>How long a plan with <paramref name="left"/> of its time waits for the flight map.</summary>
    internal static TimeSpan FlightPatience(bool beingMade, bool fighting, TimeSpan left)
    {
        var least = left < ShortFlightWait ? left : ShortFlightWait;
        if (!beingMade || fighting) return least;
        var most = left - FlightSearch < FlightWait ? left - FlightSearch : FlightWait;
        return most > least ? most : least;
    }

    public async Task<NavStatus> FlightReady(CancellationToken cancel)
    {
        try { return await AwaitFlight(cancel).ConfigureAwait(false); }
        finally { waitingForFlight = false; }
    }

    private async Task<NavStatus> AwaitFlight(CancellationToken cancel)
    {
        var wait = Stopwatch.StartNew();
        var time = Left(Budget);
        while (true)
        {
            var p = maps.Progress;
            switch (p.Phase)
            {
                case MapPhase.Off: return NavStatus.Off;
                case MapPhase.NotMapped or MapPhase.Failed: return maps.BlockingStatus ?? NavStatus.NotReady;
            }
            if (p.Phase is MapPhase.Building or MapPhase.Ready)
            {
                if (p.Flight == FlightState.NotHere) return NavStatus.NoFlightHere;
                if (p.Flight == FlightState.Failed) return NavStatus.NoFlightMap;
                if (p.Flight == FlightState.Ready && maps.AirFor(trip) != null) return NavStatus.Ready;
            }
            var left = FlightPatience(p.Phase is MapPhase.Reading or MapPhase.Building, Fighting, time) - wait.Elapsed;
            if (left <= TimeSpan.Zero || cancel.IsCancellationRequested) return NavStatus.NotReady;
            trip.WaitedForMap = waitingForFlight = true;
            var from = wait.Elapsed;
            try { await Task.Delay(left < Poll ? left : Poll, cancel).ConfigureAwait(false); }
            catch (OperationCanceledException) { return NavStatus.NotReady; }
            finally { times.Waited((wait.Elapsed - from).TotalSeconds); }
        }
    }

    public bool FlightNow => maps.Progress is { Phase: MapPhase.Building or MapPhase.Ready, Flight: FlightState.Ready } && maps.AirFor(trip) != null;

    public Vector3? Lift(Vector3 point, AirMode mode) => maps.AirFor(trip) is { } air && air.Snap(point, mode, out var free) ? free : null;

    public Vector3? DiveSurface(Vector3 free) => maps.AirFor(trip)?.DiveSurface(free);

    public float? SolidUnder(Vector3 free)
        => maps.AirFor(trip)?.SolidUnder(free) is { } floor && (maps.HeightAt(free.X, free.Z, floor, ITripMaps.WaterTop) is { IsReady: true, Value: null }
            || maps.HeightAt(free.X, free.Z, floor, ITripMaps.WaterTop, walkOnly: true) is { IsReady: true, Value: not null }) ? floor : null;

    public Vector3? AirNear(Vector3 point, AirMode mode, Vector3 from)
        => maps.AirFor(trip) is { } air && air.Snap(point, mode, from, out var free) ? free : null;

    public AirPath Fly(Vector3 from, Vector3 to, AirMode mode) => Fly(from, to, mode, CancellationToken.None);

    public AirPath Fly(Vector3 from, Vector3 to, AirMode mode, CancellationToken cancel)
    {
        using var timed = times.Begin(PlanPart.Flight);
        return maps.AirFor(trip) is { } air ? air.Find(from, to, mode, cancel) : AirPath.None(AirReason.StartNotFree);
    }

    public bool NoLanding(Vector3 point) => maps.NoLanding(point);

    public bool? SmallIsland(Vector3 point, float maxSpan) => maps.SmallIsland(point, maxSpan) is { IsReady: true } answer ? answer.Value : null;
    public bool? SmallIsland(Vector3 point) => maps.SmallIsland(point) is { IsReady: true } answer ? answer.Value : null;

    public bool QuestGateAhead(Vector3 from, Vector3 to) => maps.QuestGateAhead(from, to);

    public bool GroundTurnClear(Vector3 from, Vector3 to) => maps.GroundTurnClear(trip, from, to);

    public float? WalkHeight(Vector3 from, Vector3 to) => maps.WalkHeight(trip, from, to);

    public bool AirTurnClear(Vector3 from, Vector3 to) => maps.AirTurnClear(trip, from, to);
    public bool AirShortcutClear(Vector3 from, Vector3 to) => AirTurnClear(from, to);

    public bool AirPathClear(IReadOnlyList<Vector3> points) => maps.AirPathClear(trip, points);

    public float? FreeHeight(Vector3 from, Vector3 to) => maps.AirFreeHeight(trip, from, to);

    public bool GroundPathClear(IReadOnlyList<Vector3> points) => maps.GroundPathClear(trip, points);

    public WallRoom? WallDistance(Vector3 point, float reach) => maps.WallDistance(trip, point, reach);

    public Vector3? RandomPointWithin(Vector3 centre, float radius, float rise, ulong seed) => maps.RandomPointWithin(trip, centre, radius, rise, seed);

    public Vector3? JoinedGroundNear(Vector3 point, float across, float rise, Vector3 from)
        => maps.NearestJoined(point, across, rise, from, noPockets: true) is { IsReady: true } near ? near.Value : null;

    public IReadOnlyList<Vector3> StandIns(Vector3 goal, float range, float rise, Vector3 from, Vector3 lean, int most)
        => maps.StandIns(goal, range, rise, from, lean, most);

    public IReadOnlyList<Vector3>? GroundCurve(IReadOnlyList<Vector3> points, float clearance) => maps.GroundCurve(trip, points, clearance);

    public SideRoom? FreeWidth(Vector3 from, Vector3 to, float reach) => maps.FreeWidth(trip, from, to, reach);

    /// <summary>The margin the plan's own ground map was built with (its tiles' erosion).</summary>
    public float WallMargin => trip.Visit?.Ground.Settings.AgentRadius ?? GroundSettings.Game.AgentRadius;

    public NavAnswer<float?> GroundUnder(Vector3 point, float depth)
    {
        // With a flight map: the floor of the free space the point is in, which is clear straight down by its making.
        if (maps.AirFor(trip) is { } air)
        {
            if (air.FloorUnder(point) is not { } floor || point.Y - floor > depth + air.Settings.Margin) return new(NavStatus.Ready, null);
            var at = maps.HeightAt(point.X, point.Z, floor, FloorSlack, walkOnly: true);
            return at.Value > point.Y ? new(at.Status, null) : at;
        }
        // Without one (it failed): the highest walkable ground below, a few yalms at a time.
        for (var below = 0f; below <= depth; below += 4f)
        {
            var at = maps.HeightAt(point.X, point.Z, point.Y - below - 2f, 2f, walkOnly: true);
            if (!at.IsReady || at.Value <= point.Y) return at;
        }
        return new(NavStatus.Ready, null);
    }
}
