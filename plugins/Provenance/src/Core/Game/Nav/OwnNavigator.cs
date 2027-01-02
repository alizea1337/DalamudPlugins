using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Config;
using Dalamud.Game.ClientState.Objects.Enums;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.Game.WKS;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;
using Provenance.Core.Logic.Gathering;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Air;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Nav.Maps;
using Provenance.Core.Logic.Nav.Move;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Game.Nav;

/// <summary>
/// Provenance's own navigation as trips use it (<see cref="Navigator"/>). The decisions are the
/// <see cref="TripDriver"/>'s; this reads the game for it once a frame, works the way out on the thread pool
/// (<see cref="TripPlanner"/>), presses mount, jump and dismount when the trip asks, hands the heading to the movement
/// hooks (<see cref="MoveHooks"/>) and resets the idle timers on frames our input really moved the character. With no trip
/// the hooks are off. The zone's links from the shipped table (lifts, ferries, shards, cosmoliners, a ward's other half)
/// go to the planner once their conditions are read here (<see cref="LinkOffer"/>), and a link on the way is taken by a
/// <see cref="LinkTaker"/>; one that fails by its own fault is not used again this session.
/// Framework thread only. Other plugins can ask <c>Provenance.Nav.IsRunning</c> whether it moves the character (Plugin.cs offers it).
/// </summary>
internal sealed unsafe class OwnNavigator : IDisposable
{
    private const uint MountRoulette = 9, Jump = 2, Dismount = 23;
    /// <summary>
    /// Sprint's General Action (the game's GeneralAction sheet, row 4 "Sprint", which is Action 3; checked against the game's data in
    /// December 2026) and its status (Status sheet row 50, "Sprint").
    /// </summary>
    private const uint Sprint = 4, SprintStatus = 50;
    /// <summary>Sprint's own row in the Action sheet, whose recast the general action runs on.</summary>
    private const uint SprintAction = 3;
    /// <summary>
    /// Jog's status (Status sheet row 4209, "Jog": "Movement speed is increased. Effect ends upon entering battle."), which Sprint grants as
    /// it runs out (Action 3's text; checked against the game's data in December 2026).
    /// </summary>
    private const uint JogStatus = 4209;
    /// <summary>
    /// Stellar Sprint, the Cosmic zones' own sprint (Status sheet row 4398: "Movement speed is increased."; checked against the game's data
    /// in December 2026). It speeds the walk like Sprint, so it counts as Sprint for the trip's timing and for not pressing Sprint again.
    /// </summary>
    private const uint StellarSprintStatus = 4398;
    /// <summary>MoveTo arrives this near.</summary>
    private const float MoveToRange = 0.6f;
    /// <summary>"Ready" when the ground this far round the character is built.</summary>
    private const float ReadyAround = 16f;
    private static readonly TimeSpan LegacyEvery = TimeSpan.FromSeconds(1);
    /// <summary>A link's holder this near the character must be in the object table, or the link isn't offered (a quest NPC, a Cosmic stage not reached).</summary>
    private const float HolderSeenWithin = 50f;

    private readonly Configuration config;
    private readonly NavMaps maps;
    private Vector3? describedGoal;
    private readonly MoveHooks hooks = new();
    private readonly TripDriver driver;
    private readonly MoveMeasures measures;
    private readonly SpeedBook speeds;
    /// <summary>The teleport choice's map times (another zone's saved map, or this zone's live one).</summary>
    private readonly ZoneTravelTimes travelTimes;
    private NodeTourCache tourCache = new();
    private WeakReference<GroundMap>? tourGround;
    private (long Yard, float Range, bool Fly, bool Ride) tourConditions;
    private IReadOnlyList<NavLink> tourLinks = [];
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly Stopwatch sinceLegacy = new();
    /// <summary>Notes already said in the chat, by zone.</summary>
    private readonly HashSet<(uint, string)> said = new();
    /// <summary>The plan being made, and the map it was made on (read in its task, after its waits for tiles).</summary>
    private Task<(TripPlan Plan, string Map)>? planning;
    /// <summary>The lab tool's arguments for the plan being made, as logged when it was asked.</summary>
    private string planningReplay = "";
    private TripRequest? planningRequest, planningOwner;
    private NavTripMaps? planningMaps;
    private RoutePlanWindow planWindow;
    private bool retryingPlan;
    private double nextCoverageCheck;
    private GroundMap? planningGround, routeGround;
    private long planningRevision, routeRevision;
    private CancellationTokenSource? cancel;
    private bool announce;
    private string lastNote = "";
    /// <summary>The first frame looked for the movement hooks.</summary>
    private bool hooksLooked;
    private TripPhase lastPhase;
    private string lastOutcome = "none yet";
    private bool disposed;
    private LinkTable? linkTable;
    private bool linkTableTried;
    private uint linksZone = uint.MaxValue;
    private IReadOnlyList<NavLink> zoneLinks = Array.Empty<NavLink>();
    /// <summary>Links that failed this session: never offered again until the plugin starts afresh.</summary>
    private readonly HashSet<uint> badLinks = new();
    /// <summary>
    /// Links this character can't take (its menu entry never there, its holder refusing): offered again once another
    /// character is logged in, as the misses that led to them are forgotten then (<see cref="SameCharacter"/>).
    /// </summary>
    private readonly HashSet<uint> characterBadLinks = new();
    private LinkTaker? taker;
    /// <summary>
    /// A housing district's aethernet stops as its list last showed them, by zone and place name: attuned or not. Learned
    /// for one character (<see cref="housingFor"/>, its internal id, never logged): another character, or logging out,
    /// starts afresh.
    /// </summary>
    private readonly Dictionary<(uint Zone, uint Place), bool> housingStops = new();
    private ulong housingFor;
    /// <summary>Links whose menu entry wasn't found this session (and character): the second time they are bad links too.</summary>
    private readonly MenuMisses menuMisses = new();
    /// <summary>Links whose holder refused every talk, counted the same way: passing once, ruled out the second time.</summary>
    private readonly MenuMisses holderRefusals = new();

    public OwnNavigator(Configuration config, MapWatch navigation)
    {
        this.config = config;
        maps = navigation.Maps;
        measures = navigation.Experience.Measures;
        speeds = navigation.Experience.Speeds;
        travelTimes = new ZoneTravelTimes(maps, line => DebugLog.Write("travel", line));
        driver = new TripDriver(OpenAhead, Environment.TickCount, navigation.Experience.Trips, measures, speeds, navigation.Experience.Refusals, groundTo: GroundTo,
            solid: SolidWithin);
    }

    /// <summary>The player stopped a trip (moved the character, or asked): the activity it served stops too.</summary>
    public event Action<NavFailure>? StoppedByPlayer;

    /// <summary>A trip gave way to another plugin that moves the character: the activity it served waits for the player.</summary>
    public event Action? SteeredByOther;

    /// <summary>A trip ended by itself or by a failure (not a plain stop), with the seed of its plans (<c>/prov nav soak</c> reads it).</summary>
    public event Action<NavEnd, int?>? TripEnded;

    private int? lastPlanSeed;

    /// <summary>The seed of the plans of the latest trip (null before the first plan).</summary>
    public int? PlanSeed => lastPlanSeed;

    public string Name => L("Provenance's navigation");
    public string MapName => L("Provenance's map");

    public string? ReadinessProblem => maps.ReadinessProblem;

    /// <summary>The ground round the character is built (a path waits a bounded time for the rest).</summary>
    public bool Ready
        => maps.Progress.Phase is MapPhase.Building or MapPhase.Ready
           && Services.Objects.LocalPlayer is { } me && maps.BuiltAround(me.Position, ReadyAround);

    public float BuildProgress => maps.Progress.Phase is MapPhase.Ready ? 1f : maps.Progress.Percent / 100f;

    public bool Busy => driver.Busy;

    /// <summary>
    /// When our input last moved the character (UTC). The game counts injected movement as no input, so the
    /// stay-active keeper (<see cref="StayActiveTimers"/>) treats this as Provenance working, a trip outside a run included.
    /// </summary>
    public DateTime? MovedCharacterAt { get; private set; }

    /// <summary>A yard target can be checked again once a crossing, landing or transport has finished.</summary>
    internal bool FinishingCrossing => driver.Trip is { Over: false } trip
        && (trip.NeedsFooting || trip.Phase is TripPhase.Link or TripPhase.Land);

    public ulong? ActiveRequest => driver.ActiveRequest;

    public LinkEventState LinkEventFor(ulong request) => driver.LinkEventFor(request, taker?.InteractedLink);

    public bool AtLinkFor(ulong request, bool moved) => driver.HoldAtLinkFor(request, moved);

    public bool Pathfinding => driver.Pathfinding;
    public string? RouteMapStatus { get; private set; }

    /// <summary>The plan being worked out waits for the zone's flight map; null otherwise.</summary>
    public string? FlightMapStatus => planning is { IsCompleted: false } && planningMaps is { WaitingForFlight: true } ? L("Waiting for this zone's flight map") : null;
    public Vector3? ResolvedFloor => driver.Trip is { Over: false, Request: { FloorHint: not null } request } ? request.To : null;

    public bool Landing => driver.Trip is { Landing: true };
    public bool HoldForTransfer(bool moved) => driver.HoldForTransfer(moved);
    public bool CanRedirect(ulong request) => driver.CanRedirect(request);

    public bool ToEndSpot => driver.Trip is { ToEndSpot: true };

    public NavFailure? Failure => driver.Failure;

    /// <summary>
    /// Why the character can't be moved at all (the movement hooks weren't found), or null. Known from the first frame after
    /// loading, when <see cref="Tick"/> looks for the hooks; only read here, from any thread.
    /// </summary>
    public string? MoveFailure => hooks.Failure;

    /// <summary>
    /// For a run's start check (asked from page draws too): why no run that moves the character can start, or null. Only reads
    /// what the first frame's look for the hooks found (<see cref="Tick"/>); it never makes a hook itself.
    /// </summary>
    public string? CantMove => hooks.Failure;

    /// <summary>For <c>/prov selfcheck</c>: the movement hooks' patterns and hooks, how Sprint's readiness reads, and the riding speed steps.</summary>
    public IEnumerable<Logic.Diagnostics.CheckItem> SelfCheck()
        => hooks.SelfCheck().Append(SprintCheck()).Concat(RideUnlocks.SelfCheck(Services.ClientState.TerritoryType));

    /// <summary>
    /// Sprint's readiness as the trips read it (the general action's status) beside its recast, so a check in game shows whether the
    /// read is right: ready while the recast runs is a wrong read (every press would be refused). Framework thread, only reading.
    /// </summary>
    private static Logic.Diagnostics.CheckItem SprintCheck()
    {
        const string feature = "Own navigation";
        var am = ActionManager.Instance();
        if (am == null)
            return Logic.Diagnostics.CheckItem.Broken(feature, Logic.Diagnostics.CheckKind.Structure, "Sprint's readiness",
                "the game's action manager wasn't found", "Sprint is never pressed on long walks");
        var status = am->GetActionStatus(ActionType.GeneralAction, Sprint);
        var running = am->IsRecastTimerActive(ActionType.Action, SprintAction);
        var elapsed = am->GetRecastTimeElapsed(ActionType.Action, SprintAction);
        var total = am->GetRecastTime(ActionType.Action, SprintAction);
        var read = $"Sprint's readiness (general action {Sprint}: status {status}, read as {(status == 0 ? "ready" : "not ready")}; recast "
                   + (running ? $"{elapsed:0.0} of {total:0.0} s" : "not running") + ")";
        return status == 0 && running && total - elapsed > 0.5f
            ? Logic.Diagnostics.CheckItem.Broken(feature, Logic.Diagnostics.CheckKind.Structure, read, "Sprint reads as ready while its recast runs",
                "Sprint is pressed and refused on long walks")
            : Logic.Diagnostics.CheckItem.Ok(feature, Logic.Diagnostics.CheckKind.Structure, read);
    }

    public NavShort? Short => driver.Short;

    /// <summary>
    /// Exact mode (<c>/prov nav exact on|off</c>): trips asked for from now on are planned without variation. For the
    /// session only: never saved, on no page; the bug report states it.
    /// </summary>
    public bool Exact
    {
        get => driver.Exact;
        set => driver.Exact = value;
    }

    /// <summary>Movement state for a bug report, including an early copy of any take-off trace still being sampled.</summary>
    public string Report(bool turnCamera)
        => $"Own movement: hooks {(hooks.Ready ? "found" : hooks.Failure != null ? "missing" : "not set up yet")}{(hooks.Ready && !hooks.HasCamera ? ", no camera hook" : "")}, "
           + $"camera turning {(turnCamera ? "on" : "off")}, exact mode {(driver.Exact ? "on" : "off")}; trip: {RouteMapStatus ?? (driver.Trip is { Over: false } t ? t.Phase.ToString() : "none")}; last: {lastOutcome}"
           + (flightTrace.Pending is { } pending ? "\n" + pending : "");

    public bool MoveTo(Vector3 destination, bool fly, LinkRules rules, bool mayMount = true, RouteFloor floor = RouteFloor.Exact,
        TripMisses? misses = null)
        => Go(destination, fly, MoveToRange, mayMount, announce: floor == RouteFloor.Flag, rules, floor: floor, misses: misses);

    public bool MoveCloseTo(Vector3 destination, bool fly, float range, LinkRules rules, bool mayMount = true, bool preciseEnd = false,
        double? mapWaitSeconds = null, RouteFloor floor = RouteFloor.Exact, float variedWithin = 0, bool exactLanding = false, bool rideFollows = false,
        float rise = 0, bool landOnGoal = false, LandingArea? landIn = null, ulong? continuing = null, bool targetMoved = false, bool redirect = false,
        bool knownHeight = false, TripMisses? misses = null)
        => Go(destination, fly, MathF.Max(range, preciseEnd ? 0.10f : 0.5f), mayMount, announce: false, rules, preciseEnd, floor, mapWaitSeconds, variedWithin,
            exactLanding, rideFollows, rise, landOnGoal, landIn, continuing, targetMoved, redirect, knownHeight, misses);

    /// <summary>
    /// A trip (the one going on carries on when it goes there already, or takes the new goal when it moved a little).
    /// False when it can't start now, with <see cref="Failure"/>.
    /// </summary>
    /// <param name="mayMount">It may mount up where the zone allows: false for a trip that carries something a mount would drop, or chases an enemy.</param>
    /// <param name="variedWithin">
    /// The caller's own range when the trip may end at a varied spot inside it (<see cref="TripRequest.VariedEnd"/>,
    /// <see cref="TripRequest.EndRange"/>); 0: the end is as asked.
    /// </param>
    /// <param name="exactLanding">A flight lands on the first spot that works (<see cref="TripRequest.ExactLanding"/>).</param>
    /// <param name="rideFollows">The caller mounts up straight after this walk (<see cref="TripRequest.RideFollows"/>).</param>
    /// <param name="rise">How far above or below the goal counts as there (<see cref="TripRequest.Rise"/>); 0: the usual.</param>
    /// <param name="landOnGoal">A flight lands on the goal itself (<see cref="TripRequest.LandOnGoal"/>).</param>
    /// <param name="landIn">A flight lands anywhere in this area (<see cref="TripRequest.LandIn"/>).</param>
    /// <param name="continuing">The active request when Travel follows the same moving target.</param>
    /// <param name="targetMoved">Travel saw the target itself move: the trip is a pursuit (<see cref="TripDriver.Go"/>).</param>
    /// <param name="redirect">The caller's goal changed for another while moving: the trip under way takes it (<see cref="TripDriver.Go"/>).</param>
    /// <param name="rules">The links it never takes (<see cref="TripRequest.Links"/>).</param>
    /// <param name="knownHeight">The goal's height is its own (<see cref="TripRequest.KnownHeight"/>).</param>
    /// <param name="misses">The ledges missed so far for whoever asks (<see cref="TripDriver.Go"/>).</param>
    public bool Go(Vector3 to, bool mayFly, float range, bool mayMount, bool announce, LinkRules rules, bool preciseEnd = false,
        RouteFloor floor = RouteFloor.Exact, double? mapWaitSeconds = null, float variedWithin = 0, bool exactLanding = false, bool rideFollows = false,
        float rise = 0, bool landOnGoal = false, LandingArea? landIn = null, ulong? continuing = null, bool targetMoved = false, bool redirect = false,
        bool knownHeight = false, TripMisses? misses = null)
    {
        if (disposed) return false;
        // A trip takes over from a direct drive: a caller still steering is told on its next ask.
        if (drive != null) Interrupt(DriveStop.Trip, "a trip took over");
        RestoreWalking();
        if (Services.Objects.LocalPlayer is not { } me)
        {
            End(new NavFailure(L("The character isn't there."), Retryable: true));
            return false;
        }
        var zone = Services.ClientState.TerritoryType;
        if (maps.RouteProblemFor(zone) is { } problem)
        {
            End(new NavFailure(problem));
            return false;
        }
        if (!hooks.Ensure())
        {
            End(new NavFailure(hooks.Failure ?? L("Provenance's movement isn't available.")));
            return false;
        }
        var state = State();
        var row = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(zone);
        var request = new TripRequest(me.Position, to, range,
            MayFly: mayFly && (state.Flying || state.Diving || Travel.MayFlyHere()),
            MayMount: mayMount && (row?.Mount ?? false),
            Mounted: state.Mounted, Flying: state.Flying, Diving: state.Diving)
            { PreciseEnd = preciseEnd, VariedEnd = variedWithin > 0 && !preciseEnd, EndRange = preciseEnd ? 0 : variedWithin, ExactLanding = exactLanding, RideFollows = rideFollows && (row?.Mount ?? false), Floor = floor, KnownHeight = knownHeight, LandOnGoal = landOnGoal, LandIn = landIn, MapWaitSeconds = mapWaitSeconds,
              Links = rules, Rise = preciseEnd ? TripPlanner.BesideRise : rise,
              Occupied = preciseEnd ? Array.Empty<Vector3>() : PlayersNear(to, MathF.Max(variedWithin, 0f) + OccupiedReach + LandingReach) };
        var lookedFor = driver.Trip is { Over: false } before ? before.Request.Floor : RouteFloor.Exact;
        // A cast refuses only a new trip: the one going on may be casting its own mount.
        var (result, plan) = driver.Go(request, zone, Now, Refusal(starting: !driver.Busy), waitingForMap: RouteMapStatus != null,
            character: NavigationExperience.Character, continuing: continuing, targetMoved: targetMoved, redirect: redirect, misses: misses);
        // A new trip ends the one going on: its times are written before the new one starts.
        NoteTimes();
        switch (result)
        {
            case GoResult.Refused:
                CancelPlanning();
                Release();
                Note($"[!] not moving to {NavText.Where(to)}: {driver.Failure?.Text}");
                return false;
            case GoResult.Same:
                if (lookedFor == RouteFloor.Nearby && driver.Trip?.Request.Floor == RouteFloor.Exact)
                    Note($"the goal is in view at {NavText.Where(to)}, where it was looked for: the way under way is kept");
                return true;
            case GoResult.AsCloseAsItGets:
                return true;
            case GoResult.Retargeted:
                this.announce = announce;
                if (driver.Trip is not { } changed || changed.Phase == TripPhase.Planning) break;
                if (planningRequest != null && (plan == null || changed.WaitingForReplanMap))
                {
                    if (changed.WaitingForTransfer) CancelPlanning(keepLink: true);
                    else if (planning == null)
                    {
                        planningRequest = changed.MapDestination(planningRequest);
                        plan = null; // The wait already has a deadline and a next coverage check.
                    }
                }
                Note(changed.RetargetLine(to, plan));
                break;
            default:
                Release();
                routeGround = null;
                if (zone != saidZone) said.Clear();
                saidZone = zone;
                this.announce = announce;
                lastNote = "";
                lastPhase = TripPhase.Planning;
                forbiddenNoted = null;
                Note($"trip to {NavText.Where(to)} from {NavText.Where(me.Position)} ({Vector3.Distance(me.Position, to):0} yalms, within {range:0.#}"
                     + $"{(request.MayFly ? ", may fly" : "")}{(request.MayMount ? ", may mount" : "")}{(state.Mounted ? ", mounted" : "")}{(request.InAir ? ", in the air" : "")})");
                break;
        }
        if (plan != null)
        {
            // While a target is moving, keep both its advertised wait and the next tile check.
            var waiting = result == GoResult.Retargeted ? RouteMapStatus : null;
            var next = nextCoverageCheck;
            StartPlanning(plan, pendingReplan: result == GoResult.Retargeted && planningRequest != null ? planWindow : null);
            if (waiting != null) { RouteMapStatus = waiting; nextCoverageCheck = next; }
        }
        return true;
    }

    private uint saidZone;

    /// <summary>Stops the trip; the last failure stays as it was.</summary>
    public void Stop()
    {
        if (driver.Busy) Note("stopped");
        routeGround = null;
        CancelPlanning();
        driver.Stop(now: Now);
        NoteTimes();
        if (drive != null) Interrupt(DriveStop.Stopped, "the navigator was stopped");
        Release();
    }

    /// <summary>The map flag, in whatever zone, across: a flag has no height.</summary>
    public (uint Zone, Vector2 At)? Flag
    {
        get
        {
            var agent = AgentMap.Instance();
            if (agent == null || agent->FlagMarkerCount == 0) return null;
            var flag = agent->FlagMapMarkers[0];
            return (flag.TerritoryId, new Vector2(flag.XFloat, flag.YFloat));
        }
    }

    public Vector3? FlagPoint => Flag is { } flag && flag.Zone == Services.ClientState.TerritoryType
        ? new Vector3(flag.At.X, Services.Objects.LocalPlayer?.Position.Y ?? 0, flag.At.Y) : null;

    /// <summary>The floors over each other at a spot of this zone, of the ground joined to where the character stands (<see cref="Logic.Run.FlagFloors"/>).</summary>
    public IReadOnlyList<float> FloorsAt(Vector2 at)
        => Services.Objects.LocalPlayer is { } me
            ? Logic.Run.FlagFloors.At((y, within) => maps.NearestJoined(new Vector3(at.X, y, at.Y), 0.5f, within, me.Position) is { IsReady: true, Value: { } floor } ? floor.Y : null, me.Position.Y)
            : [];

    public Vector3? NearestPoint(Vector3 near, float halfXz, float halfY) => GroundNear(near, halfXz, halfY);

    // A single short ring, only on built ground with a direct walk back to the stand.
    public Vector3? OpenGroundNear(Vector3 stand, Vector3? below, bool launch = false)
    {
        if (maps.Nearest(stand, 2, 2, walkOnly: true) is not { IsReady: true, Value: { } floor }) return null;
        IEnumerable<Vector3> Candidates()
        {
            if (below is { } first) yield return first;
            foreach (var sample in Logic.Run.Landing.Ring(floor, 6f))
                if (maps.Nearest(sample, 2, 2, walkOnly: true) is { IsReady: true, Value: { } spot })
                    yield return spot;
        }
        var snapshot = maps.SnapshotTrip();
        return Logic.Run.Landing.OpenApproach(launch ? stand : floor, Candidates(), Travel.RoofOver,
            (a, b) => maps.GroundTurnClear(snapshot, a, b));
    }

    /// <summary>
    /// A walk to open ground for a take-off that can't start where the character stands: straight to an open spot close by, or
    /// along the ground to one farther out (round a camp's tents).
    /// </summary>
    private IReadOnlyList<Vector3>? LaunchWay(Vector3 from)
    {
        if (OpenGroundNear(from, null, launch: true) is { } near) return [from, near];
        if (maps.Nearest(from, 2, 2, walkOnly: true) is not { IsReady: true, Value: { } floor }) return null;
        IEnumerable<Vector3> Candidates()
        {
            foreach (var radius in Logic.Run.Landing.LaunchRadii)
                foreach (var sample in Logic.Run.Landing.Ring(floor, radius))
                    if (maps.Nearest(sample, 2, 2, walkOnly: true) is { IsReady: true, Value: { } spot })
                        yield return spot;
        }
        var snapshot = maps.SnapshotTrip();
        return Logic.Run.Landing.LaunchPath(floor, Candidates(), Travel.RoofOver, (a, b) => maps.WalkNow(snapshot, a, b));
    }

    public Vector3? CoveredFloor(Vector3 guess, bool knownHeight, bool mayFly, LinkRules rules)
    {
        if (Services.Objects.LocalPlayer is not { } me) return null;
        var from = me.Position;
        var zone = Services.ClientState.TerritoryType;
        if (maps.RouteCoverageFor(zone, from, guess) != RouteCoverage.Covered) return null;
        var answer = NavTripMaps.ResolveFloor(maps, RouteFloor.Nearby, from, guess, mayFly, () => UsableLinks(zone, from, rules), knownHeight);
        return answer is { IsReady: true, Value: { } floor } && maps.RouteCoverageFor(zone, from, floor) == RouteCoverage.Covered ? floor : null;
    }

    /// <summary>The nearest walkable point of ground joined to where the character stands (a closed pocket is passed over).</summary>
    private Vector3? GroundNear(Vector3 near, float halfXz, float halfY)
    {
        var answer = Services.Objects.LocalPlayer is { } me
            ? maps.NearestJoined(near, halfXz, halfY, me.Position)
            : maps.Nearest(near, halfXz, halfY);
        return answer.IsReady ? answer.Value : null;
    }

    /// <inheritdoc cref="Navigator.WalkEnd"/>
    public (bool Ready, Vector3? End) WalkEnd(Vector3 to)
    {
        if (Services.Objects.LocalPlayer is not { } me
            || maps.RouteCoverageFor(Services.ClientState.TerritoryType, me.Position, to) != RouteCoverage.Covered) return (false, null);
        return (true, maps.WalkNow(maps.SnapshotTrip(), me.Position, to)?[^1]);
    }

    public Task<List<Vector3>>? GroundPath(Vector3 from, Vector3 to)
        => maps.FindWalkingPath(from, to, TimeSpan.FromSeconds(8)).ContinueWith(t =>
            t.IsCompletedSuccessfully && t.Result is { IsReady: true, Value: { } path } ? path.Corners.ToList() : new List<Vector3>(),
            TaskScheduler.Default);

    /// <summary>
    /// Every frame (framework thread), in a try of its own. The first one looks for the movement hooks (made disabled; nothing
    /// moves), so a run's start check and the Navigation page know after a game update that nothing can move, before any trip.
    /// </summary>
    public void Tick()
    {
        if (disposed) return;
        try
        {
            if (!hooksLooked)
            {
                hooksLooked = true;
                hooks.Ensure();
            }
            TickTrip();
        }
        catch (Exception e)
        {
            Services.Log.Error(e, "Provenance's navigation failed");
            if (drive != null) Interrupt(DriveStop.Fault, "the navigation ran into an error");
            End(new NavFailure(L("Provenance's navigation ran into an error (the log has it); stopped.")));
        }
    }

    private void TickTrip()
    {
        if (driver.NeedsCharacter)
            driver.ResolveCharacter(NavigationExperience.Character, Services.ClientState.TerritoryType, Now);
        if (planning != null && planningMaps is { WaitedForMap: true })
            driver.UpdateMapWait(ref planWindow, L("The map for the new destination was not ready in time."));
        if (planning is { IsCompleted: false } && planningMaps is { Current: false } && planningRequest is { } stale)
            ReviewMap(stale, null);
        if (planning is { IsCompleted: false } && planWindow.Remaining(Now) == TimeSpan.Zero)
        {
            if (planningMaps is { } unfinished) Note($"the search ran out of time; what it was still at counts as the rest: {unfinished.TimesLine}");
            driver.PlanningExpired(Now, planWindow);
            CancelPlanning(keepLink: true);
        }
        if (planningRequest != null && planning == null) CheckRouteMap();
        if (planning is { IsCompleted: true } done)
        {
            planning = null;
            var (plan, map) = done.IsCompletedSuccessfully ? done.Result : (TripPlan.Fail(L("Working out the way failed (the log has why).")), "");
            if (!done.IsCompletedSuccessfully) Services.Log.Warning(done.Exception?.InnerException ?? done.Exception, "Planning a trip failed");
            Planned(plan, map);
        }

        WatchHousingAethernet();
        if (driver.Trip is { Over: false } travelling && Services.Objects.LocalPlayer is { } player && routeGround is { } ground)
        {
            if ((!ReferenceEquals(ground, maps.Ground) || travelling.UsesChangedTile(ground.ChangesSince(ref routeRevision), ground.Settings, player.Position))
                && travelling.MapChanged(Now))
            {
                routeGround = null;
                // An outstanding retarget was also planned against the previous geometry. A link under way is kept: the trip
                // works the way out again only once across (MapChanged), and a new taker would no longer know its holder.
                CancelPlanning(keepLink: travelling.Phase == TripPhase.Link);
            }
        }
        var sense = World();
        var order = driver.Tick(sense);
        TraceFlightStart(sense.Character, order);
        // A gate that let nobody through is shut for everybody; a missed jump or drop is this trip's own (LeftOutLedges).
        if (order.Rejected is { Kind: LinkKind.Door } rejected) RejectCrossing(rejected);
        if (order.Take is { } link) TakeLink(link);
        else taker = null;
        if (driver.Trip is { } trip)
        {
            if (trip.Phase != lastPhase)
            {
                Note($"{lastPhase} -> {trip.Phase}");
                lastPhase = trip.Phase;
            }
            if (trip.Note.Length > 0 && trip.Note != lastNote)
            {
                lastNote = trip.Note;
                Say(trip.Note);
            }
            if (trip.TakeCreepLine() is { } creep) Note(creep);
            while (trip.TakeLedgeLine() is { } ledge) Note(ledge);
        }
        if (order.Plan is { } again) StartPlanning(again);
        // These cases ask again from the far side, or once the character stands. An ordinary step keeps its map wait.
        else if (planningRequest != null && driver.Trip is { SteppingOffShortcut: true } or { WaitingForTransfer: true } or { FindingItsFeet: true })
            CancelPlanning(keepLink: true);

        if (order.Hooks)
        {
            if (!hooks.Active) hooks.Enable(config.Navigation.TurnCamera);
            hooks.Camera(config.Navigation.TurnCamera);
            hooks.Steer(order.Move, order.Heading, order.Pitch, order.Creep ? Trip.CreepInput : order.Lift ? 0f : 1f);
        }
        else if (!TickDrive()) Release();
        if (!Press(order.Press) && driver.Trip is { } refusedTrip)
        {
            if (order.Press == TripPress.Mount)
            {
                NoteForbidden("Mount", flight: false);
                refusedTrip.MountRefused();
            }
            if (order.Press == TripPress.Jump && refusedTrip.Phase == TripPhase.TakeOff) refusedTrip.TakeOffJumpRefused();
            if (order.Press == TripPress.Jump && refusedTrip.Phase == TripPhase.Crossing)
            {
                hooks.Steer(false, 0, 0);
                refusedTrip.JumpRefused(Now);
            }
        }
        if (order.ResetIdle) MovedCharacterAt = DateTime.UtcNow;

        if (driver.TakeEnd() is { } end)
        {
            routeGround = null;
            CancelPlanning();
            lastOutcome = end.Text;
            if (end.Failure is { TakeOffRefused: true }) NoteForbidden("the take-off", flight: true);
            Note(end.Arrived ? lastOutcome : $"[!] {lastOutcome}{(end.Failure!.Retryable ? " (passing)" : "")}");
            if (announce)
            {
                if (end.Arrived) Echo.Print(lastOutcome);
                else Services.Chat.PrintError("[Provenance] " + end.Failure!.Text);
            }
            announce = false;
            if (end.Failure is { ByPlayer: true } mine) StoppedByPlayer?.Invoke(mine);
            if (end.Failure is { SteeringRequest: not null }) SteeredByOther?.Invoke();
            TripEnded?.Invoke(end, lastPlanSeed);
        }
        NoteTimes();
    }

    /// <summary>
    /// A trip that has ended (arrived, failed, stopped or replaced): its estimated and real times per kind, once, so the
    /// time model's fixed values can be corrected from reports.
    /// </summary>
    private void NoteTimes()
    {
        while (driver.TakeEndedLedge() is { } ledge) Note(ledge);
        if (driver.TakeTimes() is { } times) Note(times);
        if (driver.TakeMeasured() is { } measured) Note(measured);
    }

    /// <summary>How the character would go at a ledge now. Framework thread.</summary>
    private static LedgeTerms Terms(bool mounted)
    {
        var me = Services.Objects.LocalPlayer;
        return new(mounted, HasStatus(me, JogStatus), HasStatus(me, SprintStatus) || HasStatus(me, StellarSprintStatus));
    }

    private void RejectCrossing(GroundLink link)
    {
        maps.RejectGroundLink(Services.ClientState.TerritoryType, link.Id);
        Note($"avoiding {link.Kind} {link.Id} at {NavText.Where(link.From)} for this visit");
    }

    /// <summary>A link on the way: taken by its taker, frame by frame, until it says how it went.</summary>
    private void TakeLink(NavLink link)
    {
        if (taker == null || !ReferenceEquals(taker.Link, link))
        {
            taker = new LinkTaker(link, Now, Services.Objects.LocalPlayer?.Position ?? link.From);
            Note($"taking {link}");
        }
        var step = taker.Tick(Now);
        if (step.Done)
        {
            taker = null;
            Note($"took {link.What}");
            // Said once it has happened (the fare is taken with the ride).
            if (link.Paid) Echo.Print(L($"Took {link.What} ({link.Gil} gil): the quicker way there."));
            // Taken: a refusal or a missing entry before was passing, so the counts start afresh.
            holderRefusals.Forget(link.Id);
            menuMisses.Forget(link.Id);
            var mount = Travel.MountStatus;
            if (driver.LinkTaken(Now, Services.Objects.LocalPlayer?.Position, mayMount: mount == 0)) Note("mounting again for the rest of the way");
            else if (mount != 0 && driver.Trip?.Request.MayMount == true) Note($"no mount for the rest of the way: the game takes none here now ({mount})");
        }
        else if (step.Failure != null)
        {
            taker = null;
            // Only the link's own failures keep it out for the session; a fight or another window doesn't.
            var refusedOut = step.HolderRefused && holderRefusals.Missed(link.Id);
            var bad = step.Bad || refusedOut || step.EntryMissing && menuMisses.Missed(link.Id);
            var forAll = step.Bad && !step.ForCharacter;
            if (bad) (forAll ? badLinks : characterBadLinks).Add(link.Id);
            Note($"[!] {step.Failure} ({link}){(bad ? forAll ? "; not used again this session" : step.Bad ? "; not used again for this character" : refusedOut ? $"; its holder refused {MenuMisses.MostMisses} times, not used again for this character" : $"; its menu entry wasn't found {MenuMisses.MostMisses} times, not used again for this character" : "")}");
            // A link that has just turned bad (its holder kept refusing, its menu entry kept missing) is then the link's own
            // failure: the trip asks once for a way without it.
            driver.LinkFailed(step.Failure, Now, bad, step.Retryable && !bad, step.LeftForPlayer);
        }
    }

    /// <summary>
    /// What the aethernet's list shows while it is open in a housing district: which stops (by place name) are attuned.
    /// The game keeps no other record of a district's attunement that Provenance can read, so this is learned as the list
    /// is seen, for the session.
    /// </summary>
    private void WatchHousingAethernet()
    {
        SameCharacter();
        if (Interact.Ready("TelepotTown") == null) return;
        var agent = AgentTelepotTown.Instance();
        if (agent == null || agent->Data == null) return;
        var data = agent->Data;
        var zone = Services.ClientState.TerritoryType;
        for (byte i = 0; i < data->AetheryteCount && i < 64; i++)
        {
            var e = data->Entries[i];
            if (e.PlaceNameId != 0) housingStops[(zone, e.PlaceNameId)] = !(e.IsLocked || e.IsUnusable);
        }
    }

    /// <summary>
    /// The zone's links usable now (framework thread; <see cref="LinkOffer"/> decides): not failed this session, quests
    /// done, a town's stops attuned, a district's stop not seen locked, a Cosmic stop from its grade on, the holder there
    /// when it should be in sight; none in a fight or a duty; none that the trip's <paramref name="rules"/> leave out.
    /// </summary>
    private IReadOnlyList<NavLink> UsableLinks(uint zone, Vector3? me, LinkRules rules)
    {
        var all = LinksOf(zone);
        if (all.Count == 0) return all;
        var ui = UIState.Instance();
        var c = Services.Condition;
        SameCharacter(); // another character: its own bad links go
        var facts = new LinkFacts
        {
            Bad = characterBadLinks.Count == 0 ? badLinks : badLinks.Union(characterBadLinks).ToHashSet(),
            QuestDone = q => QuestManager.IsQuestComplete(q),
            Gil = GameState.BagCount(1),
            Attuned = row => ui != null && ui->IsAetheryteUnlocked(row),
            HousingAttuned = place => SameCharacter() && housingStops.TryGetValue((zone, place), out var open) ? open : null,
            HighestLevel = all.Any(l => l.Level > 0) ? HighestLevel() : null,
            Grade = all.Any(l => l.Grade > 0) ? Grade(zone) : null,
            HolderMissing = l => me is { } position && Vector3.Distance(position, l.From) <= HolderSeenWithin && LinkHolders.Find(l) == null,
            Fighting = c[ConditionFlag.InCombat],
            InDuty = c[ConditionFlag.BoundByDuty] || c[ConditionFlag.BoundByDuty56] || c[ConditionFlag.BoundByDuty95],
            CosmicZone = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(zone)?.TerritoryIntendedUse.RowId == CosmicUse,
        };
        return LinkOffer.Usable(all, facts, rules);
    }

    /// <summary>The highest level any class of the character has; null when it can't be read now.</summary>
    private static int? HighestLevel()
    {
        if (!Services.PlayerState.IsLoaded) return null;
        var level = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.ClassJob>().Where(j => j.ExpArrayIndex >= 0)
            .Max(j => (int)Services.PlayerState.GetClassJobLevel(j));
        return level > 0 ? level : null;
    }

    /// <summary>
    /// What was learned for one character (a district's stops, the menu entries never found) is forgotten once another
    /// one is logged in, or none: true while it is still the same one.
    /// </summary>
    private bool SameCharacter()
    {
        var now = Services.ClientState.IsLoggedIn && Services.PlayerState.IsLoaded ? Services.PlayerState.ContentId : 0;
        if (now == housingFor) return now != 0;
        housingFor = now;
        housingStops.Clear();
        menuMisses.Clear();
        holderRefusals.Clear();
        characterBadLinks.Clear();
        return false;
    }

    /// <summary>The <c>TerritoryIntendedUse</c> of Cosmic Exploration's zones.</summary>
    private const uint CosmicUse = 60;

    /// <summary>The Cosmic Exploration zone's development grade now (a <c>WKSDevGrade</c> row), or null when it can't be read here.</summary>
    private static int? Grade(uint zone)
    {
        var m = WKSManager.Instance();
        if (m == null || !m->IsLoaded || m->TerritoryId != zone) return null;
        var grade = m->State.DevGrade;
        return grade == 0 ? null : grade;
    }

    /// <summary>A shard in the saved spot's half of the ward if the player is in its other half.</summary>
    internal Vector3? OtherWardDivision(uint zone, int currentDivision, Vector3 goal)
    {
        LinksOf(zone);
        var network = linkTable?.Networks.FirstOrDefault(n => n.Territory == zone && n.Kind == LinkTableKind.HousingShard);
        return network == null ? null : Logic.Nav.YardSpot.OtherDivision(network.Stops, currentDivision, goal);
    }

    /// <summary>Where the shipped table puts a town's aetheryte or aethernet shard (<see cref="Navigator.CrystalPlace"/>).</summary>
    public Vector3? CrystalPlace(uint aetheryteId) => Links()?.CrystalPlace(aetheryteId);

    /// <summary>The zone's links from the shipped table, with the fares the game charges and the levels it asks for now (none when it can't be read).</summary>
    private IReadOnlyList<NavLink> LinksOf(uint zone)
    {
        if (zone == linksZone) return zoneLinks;
        var table = Links();
        linksZone = zone;
        zoneLinks = table == null ? Array.Empty<NavLink>() : ZoneLinks.WithLevels(ZoneLinks.WithFares(ZoneLinks.Of(table, zone), LinkTaker.Fare), LinkTaker.Level);
        return zoneLinks;
    }

    /// <summary>The shipped table, read once; null when it can't be read (logged).</summary>
    private LinkTable? Links()
    {
        if (linkTableTried) return linkTable;
        linkTableTried = true;
        try
        {
            using var stream = typeof(OwnNavigator).Assembly.GetManifestResourceStream("Provenance.Resources.links.json")
                               ?? throw new System.IO.InvalidDataException("links.json isn't in the plugin");
            linkTable = LinkTable.Read(stream);
        }
        catch (Exception e)
        {
            Services.Log.Warning(e, "The zones' links (links.json) couldn't be read; Provenance's navigation takes no lifts, ferries or shards");
        }
        return linkTable;
    }

    // Reads the active keyboard or gamepad config on the framework thread.
    // https://dalamud.dev/api/Dalamud.Game.Config/Enums/UiControlOption/#flyingcontroltype
    private static uint? ControlSetting(UiControlOption option)
    {
        try { return Services.GameConfig.TryGet(option, out uint value) ? value : null; }
        catch (AggregateException) { return null; } // Dalamud's UiControl section has a faulted initialisation task.
    }

    /// <summary>The game as the driver needs it, read once.</summary>
    private NavWorld World()
    {
        var c = Services.Condition;
        var me = Services.Objects.LocalPlayer;
        var state = State();
        RefreshLegacy();
        var takingOff = driver.Trip?.Phase == TripPhase.TakeOff;
        var sense = new TripSense(Now, me?.Position ?? Vector3.Zero, me?.Rotation ?? 0, state.Mounted, state.Flying, state.Diving,
            Busy: c[ConditionFlag.Mounting] || c[ConditionFlag.Mounting71] || c[ConditionFlag.MountOrOrnamentTransition]
                  || c[ConditionFlag.Casting],
            MayLearn: !c[ConditionFlag.InCombat] && !c[ConditionFlag.BoundByDuty] && !c[ConditionFlag.BoundByDuty56] && !c[ConditionFlag.BoundByDuty95],
            MoveState: takingOff || driver.Trip is { NeedsFooting: true } ? JumpLog.ReadMoveState(me?.Address ?? 0) : (byte)0,
            InCombat: c[ConditionFlag.InCombat],
            DoorOpen: driver.Trip?.WaitingDoor is { } door && me != null ? GateReader.IsOpen(door) : null,
            Jumping: c[ConditionFlag.Jumping] || c[ConditionFlag.Jumping61],
            ManualTakeOff: takingOff ? TripSense.ReadManualTakeOff(ControlSetting(UiControlOption.FlyingControlType)) : null,
            Swimming: c[ConditionFlag.Swimming],
            // Asked only while the trip walks on foot, the one time it may press Sprint.
            SprintReady: driver.Trip is { Phase: TripPhase.Walk } && !state.Mounted && SprintReady(),
            Sprinting: driver.Busy && (HasStatus(me, SprintStatus) || HasStatus(me, StellarSprintStatus)),
            Jogging: driver.Busy && HasStatus(me, JogStatus));
        var frame = MoveHooks.Frame;
        return new NavWorld(sense, Services.ClientState.TerritoryType,
            HookFault: hooks.Fault != null,
            Present: Services.ClientState.IsLoggedIn && me != null,
            Loading: c[ConditionFlag.BetweenAreas] || c[ConditionFlag.BetweenAreas51],
            Cutscene: c[ConditionFlag.OccupiedInCutSceneEvent] || c[ConditionFlag.WatchingCutscene] || c[ConditionFlag.WatchingCutscene78],
            KnockedOut: c[ConditionFlag.Unconscious],
            Talking: c[ConditionFlag.OccupiedInEvent] || c[ConditionFlag.OccupiedInQuestEvent],
            Casting: c[ConditionFlag.Casting],
            Refusal: Refusal(starting: false),
            Input: hooks.Active ? hooks.Input : InputSeen.None,
            InjectedLastFrame: hooks.Active && frame - hooks.InjectedFrame <= 1);
    }

    /// <summary>How far past the caller's reach another player still counts for a varied end spot, in yalms.</summary>
    private const float OccupiedReach = 2f;

    /// <summary>
    /// Another player this much further out still counts, for a flight's landing (<see cref="LandingChoice.Crowded"/>): landings lie on
    /// the goal's ground up to the walking window and the search across from it away from the goal.
    /// </summary>
    private const float LandingReach = 12f;

    /// <summary>
    /// Where other players stand within <paramref name="reach"/> of <paramref name="goal"/>, across: positions only, no names (they
    /// reach the trip's log as numbers). Read on the framework thread when a destination is requested.
    /// </summary>
    private static Vector3[] PlayersNear(Vector3 goal, float reach)
    {
        var found = new List<Vector3>();
        foreach (var o in Services.Objects)
            if (o.ObjectKind == ObjectKind.Pc && o.GameObjectId != Services.Objects.LocalPlayer?.GameObjectId
                && Vector2.Distance(new Vector2(o.Position.X, o.Position.Z), new Vector2(goal.X, goal.Z)) <= reach)
                found.Add(o.Position);
        return found.ToArray();
    }

    /// <summary>Whether the game would take a press of Sprint now: its action status (off its recast, allowed here).</summary>
    private static bool SprintReady()
    {
        var am = ActionManager.Instance();
        return am != null && am->GetActionStatus(ActionType.GeneralAction, Sprint) == 0;
    }

    private static bool HasStatus(Dalamud.Game.ClientState.Objects.SubKinds.IPlayerCharacter? me, uint status)
    {
        if (me == null) return false;
        foreach (var s in me.StatusList)
            if (s.StatusId == status) return true;
        return false;
    }

    /// <summary>Mounted, flying, diving: one read of the game's conditions.</summary>
    private static (bool Mounted, bool Flying, bool Diving) State()
    {
        var c = Services.Condition;
        return (c[ConditionFlag.Mounted], c[ConditionFlag.InFlight], c[ConditionFlag.Diving]);
    }

    /// <summary>Why navigation doesn't move the character now, or null. <paramref name="starting"/>: also not during a cast.</summary>
    private NavFailure? Refusal(bool starting)
    {
        var c = Services.Condition;
        if (Services.ClientState.IsPvP) return new NavFailure(L("Provenance's navigation doesn't move the character in PvP."));
        if ((c[ConditionFlag.BoundByDuty] || c[ConditionFlag.BoundByDuty56] || c[ConditionFlag.BoundByDuty95]) && maps.Progress.Phase == MapPhase.NotMapped)
            return new NavFailure(L("Provenance's navigation doesn't move the character in duties."));
        if (c[ConditionFlag.Crafting] || c[ConditionFlag.ExecutingCraftingAction] || c[ConditionFlag.PreparingToCraft])
            return new NavFailure(L("The character is crafting; it moves once that's done."), Retryable: true);
        if (c[ConditionFlag.Gathering] || c[ConditionFlag.ExecutingGatheringAction])
            return new NavFailure(L("The character is gathering; it moves once that's done."), Retryable: true);
        if (c[ConditionFlag.Fishing]) return new NavFailure(L("The character is fishing; it moves once that's done."), Retryable: true);
        if (starting && c[ConditionFlag.Casting]) return new NavFailure(L("The character is casting; it moves once that's done."), Retryable: true);
        return null;
    }

    private void Planned(TripPlan plan, string map)
    {
        if (driver.Trip is not { Over: false } live || planningOwner == null || !live.OwnsQuery(planningOwner)
            || planningRequest is not { } original || Services.Objects.LocalPlayer is not { } player || Services.ClientState.TerritoryType != saidZone)
        {
            CancelPlanning();
            return;
        }
        // Said before the checks below, which may still discard the plan (a blocked take-off, an edge that isn't open).
        if (map.Length > 0) Note($"plan made on the map: {map}");
        if (planningMaps is { } asked) Note(asked.TimesLine);
        foreach (var met in plan.ExitsMet)
            Note($"a way into a zone exit was left out: kind {met.Kind}, to zone {met.To}, {met.Space.Shape} round {Spot(met.Space.Middle)}, "
                 + $"{Spot(met.Space.Size)} yalms long{(met.Listed ? "" : ", not in the shipped table")}{(plan.Failure != null ? "; no other way was found" : "")}");
        if (RouteChoice.Line(plan) is { Length: > 0 } candidates) Note(candidates);
        if (plan.Candidates.Where(c => c.Dropped).Select(c => c.Kind).ToList() is { Count: > 0 } dropped)
            Note($"extra searches dropped for time ({string.Join(", ", dropped.Select(RouteChoice.Name))}); to plan it alike: navlab trip {planningReplay} {TripReplay.DropOption(dropped)}");
        if (!ReviewMap(original, plan)) return;
        var state = State();
        var request = original with { To = planningOwner.FloorHint != null ? planningOwner.To : original.To,
            From = player.Position, Mounted = state.Mounted, Flying = state.Flying, Diving = state.Diving };
        plan = plan.CheckDeparture(request, FlightStartBlocked, out var walk, (a, b) => planningMaps?.AirTurnClear(a, b) == true);
        if (walk != null && ReferenceEquals(live.Request, planningOwner) && !Services.Condition[ConditionFlag.Swimming]
            && live.LaunchWalk(request, LaunchWay) is { } approach
            && (planningExits == null || new ExitGuard(planningExits, request).Entered(approach.Legs) == null))
        {
            Note("the start of the flight is obstructed; moving once to open ground before planning again");
            plan = approach;
        }
        else if (walk != null)
        {
            Note("the start of the flight is obstructed; looking for a ground route");
            StartPlanning(RetryDestination(original) with { MayFly = false }, retry: true);
            return;
        }
        var missed = false;
        if (plan.Failure == null && request.WalkOff
            && plan.Legs.FirstOrDefault(l => l.Drop >= 0 && l.Drop + 1 < l.Points.Count) is { } walkOff
            && ((missed = live.Misses.LeftOut.ShutsWalkOff(walkOff.Points[walkOff.Drop], Terms(request.Mounted || plan.MountFirst))) ? "missed there before on this trip"
                : DropShut(walkOff.Points[walkOff.Drop], walkOff.Points[walkOff.Drop + 1], request.To)) is { } shut)
        {
            Note($"not walking off at {NavText.Where(walkOff.Points[walkOff.Drop])}: {shut}; working the way out again without it");
            StartPlanning(RetryDestination(original) with { WalkOff = false, WalkOffMissed = missed }, retry: true);
            return;
        }
        if (!driver.PlannedFor(planningOwner, plan, planWindow, Now, out var reaim, inAir: request.InAir, position: request.From))
        {
            if (reaim != null) StartPlanning(reaim, retry: true);
            else CancelPlanning(keepLink: true);
            return;
        }
        planningRequest = null;
        if (plan.Failure is { } noWay && driver.Trip is { KeptItsWay: true })
            Note($"no way to the goal's new place ({noWay}); the way under way ends within reach of it and is kept");
        // Once a goal: a report then shows whether the map lacks the water or air over it, and which switched colliders are there.
        if (plan is { MapAnswer: true, Retryable: false } && request.MayFly && request.To != describedGoal)
        {
            describedGoal = request.To;
            if (maps.DescribeColumn(request.To) is { } column) Note(column);
        }
        if (plan.Failure == null)
        {
            maps.Show(plan.OverlayPath());
            Note($"way (about {plan.Seconds:0} s): {string.Join(", then ", plan.Legs.Select(l => l.Link is { } link ? $"take {link}" : l.Crossing is { } crossing
                     ? $"{crossing.Kind} {crossing.Id} at {NavText.Where(crossing.From)}" : $"{(l.Kind == LegKind.Fly ? l.Land ? "fly and land" : "fly" : "walk")} {l.Length:0} yalms ({l.Points.Count} corners)"))}"
                 + (plan.MountFirst ? ", mounting first" : "") + (plan.Note.Length > 0 ? $"; {plan.Note}" : ""));
            if (plan.Note.Length > 0) Say(plan.Note);
            // The first corners, so a report shows how the way starts (a take-off that doubles back, a steep first climb).
            if (plan.Legs.FirstOrDefault(l => l.Kind != LegKind.Link) is { } first)
                Note($"starts {(first.Kind == LegKind.Fly ? "in the air" : "on foot")}: {string.Join(" > ", first.Points.Take(6).Select(Spot))}"
                     + (first.Kind != LegKind.Fly || request.InAir ? "" : first.Ramp is { } ramp ? $"; {ramp.Line}" : "; takes off straight up"));
        }
        if (plan.Failure == null)
        {
            routeGround = planningGround;
            routeRevision = planningRevision;
        }
        if (plan.Failure == null) NoteExits(plan, request);
        if (driver.Trip is { TimeLimit: > 0 } trip && plan.Failure == null) Note($"time limit {trip.TimeLimit:0} s");
        // Recovery shares its original search deadline, even when the target keeps moving.
        if (reaim != null) StartPlanning(reaim, retry: live.HasOwnSnag);
        else if (!plan.WalkToLaunch && plan.Failure == null && driver.Trip is { WayEnd: { } end } t && Vector3.Distance(end, t.Request.To) is var off and > 1f)
            Note($"the way ends {off:0.0} yalms from the goal itself, as near as the map's ground reaches");
    }

    /// <summary>The map range a refusal was written down for last, so that pressing on in it doesn't repeat the line.</summary>
    private Vector3? forbiddenNoted;

    /// <summary>Writes down when the game refused Mount or a take-off inside a map range that forbids it: the map knows nothing of those.</summary>
    private void NoteForbidden(string what, bool flight)
    {
        if (Services.Objects.LocalPlayer is not { } me || RangeReader.Forbidding(me.Position, flight) is not var (space, noMounts, noFlight)
            || forbiddenNoted == space.Middle) return;
        forbiddenNoted = space.Middle;
        Note($"{what} was refused at {Spot(me.Position)}, inside a map range that forbids {(noMounts ? noFlight ? "mounts and flight" : "mounts" : "flight")}: "
             + $"{space.Shape} round {Spot(space.Middle)}, {Spot(space.Size)} yalms long");
    }

    /// <summary>The zone, and its loading screen, whose exits were counted in the log.</summary>
    private (uint Zone, uint Load) exitsCounted;

    /// <summary>The exits the plan under way is kept out of; null while they couldn't be read.</summary>
    private IReadOnlyList<ZoneExit>? planningExits;

    /// <summary>
    /// The exits of <paramref name="zone"/>, where the character is, as they are now, each compared with the shipped table of zone lines (<see cref="ZoneExit.Compared"/>); null while the
    /// layout isn't settled: a plan is then kept out of none, as the trips always were.
    /// </summary>
    private List<ZoneExit>? ReadExits(uint zone)
    {
        if (RangeReader.Exits() is not { } read) return null;
        var exits = ZoneExit.Compared(read, zone, Borders.Table);
        var here = (zone, GameState.AreaLoads.Sequence);
        if (exitsCounted != here)
        {
            exitsCounted = here;
            Note($"zone exits here: {read.Count}, {read.Count(e => e.Active)} of them on, {exits.Count(e => e.Listed)} as the shipped table has them (it has {Borders.Table.From(zone).Count()})");
        }
        return exits;
    }

    /// <summary>Writes down when the way taken enters an exit all the same: one the trip is meant to cross, or one the table doesn't have.</summary>
    private void NoteExits(TripPlan plan, TripRequest request)
    {
        if (planningExits is not { } exits || ZoneExit.Entered(plan.Legs, exits) is not var (leg, exit)) return;
        var ends = exit.Space.Contains(request.To) ? "; the goal lies in it" : exit.Space.Contains(request.From) ? "; the start lies in it" : "";
        Note($"the way enters a zone exit on leg {leg + 1} of {plan.Legs.Count} ({plan.Legs[leg].Kind}): kind {exit.Kind}, to zone {exit.To}, "
             + $"{exit.Space.Shape} round {Spot(exit.Space.Middle)}, {Spot(exit.Space.Size)} yalms long{ends}");
    }

    /// <summary>
    /// The live look <see cref="OpenDrop"/> asks for (framework thread). The plain cast hits only surfaces with the 0x4000 bit and passes some
    /// railings, the unseen walls along cliff paths and some ground, so 0x2000 is asked for too. Water carries that bit as well and holds nobody.
    /// </summary>
    private static bool SolidWithin(Vector3 from, Vector3 way, float length)
    {
        if (BGCollisionModule.RaycastMaterialFilter(from, way, out _, length)) return true;
        var framework = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.Instance();
        var collision = framework == null ? null : framework->BGCollisionModule;
        if (collision == null || collision->ShuttingDown) return false;
        // Mask and value, as the plain cast has them for its own bit.
        int* filter = stackalloc int[] { 0x2000, 0, 0x2000, 0 };
        RaycastHit hit = default;
        return collision->RaycastMaterialFilter(&hit, &from, &way, length, 1, filter)
               && (hit.Material & (Surfaces.Fishing | Surfaces.DiveRoof | Surfaces.DiveExit)) == 0;
    }

    /// <summary>The short way into the flight map, checked once on the framework thread before steering.</summary>
    private static bool FlightStartBlocked(Vector3 from, Vector3 to)
    {
        // Just above the character's feet so a ray going down sees the floor they stand on.
        var origin = from + new Vector3(0, 0.05f, 0);
        var delta = to - origin;
        var length = delta.Length();
        const float slack = 0.01f;
        if (length <= slack) return false;
        var framework = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.Instance();
        var collision = framework == null ? null : framework->BGCollisionModule;
        if (collision == null || collision->ShuttingDown) return true;
        // A zero filter value accepts any of the three collision bits, including ordinary terrain with only 0x2000.
        int* filter = stackalloc int[] { (int)Surfaces.CollisionKinds, 0, 0, 0 };
        var direction = delta / length;
        var left = length - slack;
        for (var hits = 0; hits < 8 && left > 0; hits++)
        {
            RaycastHit hit = default;
            if (!collision->RaycastMaterialFilter(&hit, &origin, &direction, left, 1, filter)) return false;
            if (AirMapBuilder.Kind(hit.Material, ColliderOrigin.Part) == AirSolid.Solid) return true;
            // Diveable water and barriers that only stop walkers can have solid ground behind them.
            var passed = Math.Clamp(hit.Distance, 0, left) + slack;
            origin += direction * passed;
            left -= passed;
        }
        return left > 0;
    }

    /// <summary>The walk-off is checked for a railing or wall at these heights over its edge.</summary>
    private static readonly float[] DropRailAt = { 0.6f, 1.4f };
    /// <summary>The ground where a walk-off comes down may lie at most this far under the ground the planner found there.</summary>
    private const float DropGapSlack = 0.6f;

    /// <summary>
    /// Whether the edge of a walk-off isn't open, by the game's collision (framework thread): something solid across it
    /// at knee or chest height (a railing, a wall), or no ground right under where it comes down (a gap). The plain
    /// reason, or null when it is open.
    /// </summary>
    private static string? DropShut(Vector3 edge, Vector3 below, Vector3 goal)
    {
        var across = new Vector3(below.X - edge.X, 0, below.Z - edge.Z);
        if (across.Length() < 0.3f) across = new Vector3(goal.X - edge.X, 0, goal.Z - edge.Z);
        if (across.Length() < 1e-3f) return null;
        var way = Vector3.Normalize(across);
        var reach = MathF.Max(1.5f, across.Length() + 0.5f);
        foreach (var up in DropRailAt)
            if (BGCollisionModule.RaycastMaterialFilter(edge + new Vector3(0, up, 0), way, out _, reach)) return "something solid across its edge (a railing or a wall)";
        // Straight down where it comes down, a yalm out and at the ground below: the ground must be there.
        var fall = edge.Y - below.Y + 0.5f + DropGapSlack;
        foreach (var at in new[] { edge + way, below })
        {
            var from = new Vector3(at.X, edge.Y + 0.5f, at.Z);
            if (!BGCollisionModule.RaycastMaterialFilter(from, -Vector3.UnitY, out var hit, fall) || hit.Point.Y < below.Y - DropGapSlack)
                return "no ground right under where it comes down (a gap)";
        }
        return null;
    }

    /// <summary>A choice the player should know of: in the chat once a zone visit (every time for the test command).</summary>
    private void Say(string note)
    {
        if (announce || said.Add((saidZone, note))) Echo.Print(note);
    }

    private bool ReviewMap(TripRequest request, TripPlan? plan)
    {
        var now = Now;
        var action = planWindow.ReviewMap(planningMaps?.Current == true, planningGround?.Revision != planningRevision, plan, now);
        if (action == MapQueryAction.Retry) StartPlanning(RetryDestination(request), retry: true);
        else if (action == MapQueryAction.Expire || planWindow.Remaining(now) == TimeSpan.Zero)
        {
            driver.PlanningExpired(now, planWindow);
            CancelPlanning(keepLink: true);
        }
        else return true;
        return false;
    }

    private TripRequest RetryDestination(TripRequest original)
        => driver.Trip?.MapDestination(original) ?? original;

    private void StartPlanning(TripRequest request, bool retry = false, RoutePlanWindow? pendingReplan = null)
    {
        CancelPlanning();
        if (driver.Trip is not { Over: false } trip) return;
        if (!retry)
            planWindow = RoutePlanWindow.ForTrip(trip, Now, pendingReplan);
        retryingPlan = retry;
        planningRequest = request;
        trip.QueueQuery();
        nextCoverageCheck = 0;
    }

    private void CheckRouteMap()
    {
        var now = Now;
        if (now < nextCoverageCheck || driver.Trip is not { Over: false } trip || planningRequest is not { } original
            || Services.ClientState.TerritoryType != saidZone || Services.Objects.LocalPlayer is not { } player) return;
        var from = player.Position;
        var coverage = maps.RouteCoverageFor(saidZone, from, original.To);
        if (!MayPlan(coverage, now)) return;
        var state = State();
        var request = trip.Departing(original, from, state.Mounted, state.Flying, state.Diving);
        if (original.Floor != RouteFloor.Exact && original.FloorHint == null)
        {
            var answer = NavTripMaps.ResolveFloor(maps, original.Floor, from, original.To, request.MayFly,
                () => UsableLinks(saidZone, from, request.Links), original.KnownHeight);
            if (!answer.IsReady && !MayPlan(RouteCoverage.MissingTiles, now)) return;
            if (answer.Value is { } floor)
            {
                if (!MayPlan(maps.RouteCoverageFor(saidZone, from, floor), now)) return;
                request = request with { To = floor, FloorHint = original.To };
            }
            else if (original.Floor == RouteFloor.Flag)
            {
                var pending = !answer.IsReady;
                driver.Stop(new NavFailure(pending ? L("The ground at the flag is still being mapped.") : L("Couldn't find walkable ground at the flag."),
                    Retryable: pending, MapRequest: pending ? driver.ActiveRequest : null), now);
                CancelPlanning();
                return;
            }
        }
        RouteMapStatus = null;
        if (trip.Phase == TripPhase.Planning || request.FloorHint != trip.Request.FloorHint)
            trip.UpdatePlanningRequest(trip.Request with { From = from, To = request.To, FloorHint = request.FloorHint,
                Mounted = state.Mounted, Flying = state.Flying, Diving = state.Diving });
        planningOwner = trip.ReleaseQuery(now);
        var leftOut = trip.Misses.LeftOut.Links(Terms(request.Mounted));
        if (leftOut != null) Note($"jumps and drops left out of this way: {string.Join(", ", leftOut)}");
        var tripMaps = new NavTripMaps(maps, planWindow.QueryTime(Now, retryingPlan), leftOut) { Fighting = Services.Condition[ConditionFlag.InCombat] };
        planningMaps = tripMaps;
        planningGround = maps.Ground;
        planningRevision = planningGround?.Revision ?? 0;
        cancel = new CancellationTokenSource();
        var token = cancel.Token;
        // The links' conditions are read here, on the framework thread; the planner only gets plain data.
        var links = UsableLinks(saidZone, from, request.Links);
        // Every plan of the trip gets the trip's seed and exact mode, so its choices hold through re-plans.
        var variation = trip.Variation;
        var times = TimeModel();
        NoteAsked(request, variation, links, times);
        var exits = planningExits = ReadExits(saidZone);
        planning = Task.Run(() => tripMaps.PlanOnMap(request, token, links, variation, times, exits), token);
    }

    /// <summary>
    /// The time model for a plan asked now, read on the framework thread: the movement values measured on this PC, with
    /// the take-off time of the game's take-off mode, and this character's riding and flying speeds in this zone from the speed
    /// book (before the zone is measured, the estimate from its speed steps and this character's other zones, <see cref="SpeedEstimate"/>,
    /// else the assumed 12 and 20), how long Sprint will last when the game says it is ready (never in a fight, where the
    /// trip doesn't press it), and whether Jog is on (its status, or Sprint's, which Jog follows; never in a fight, where it does nothing).
    /// </summary>
    private TripTimeModel TimeModel() => TripTimesIn(saidZone);

    /// <summary>
    /// The time model a trip asked now in <paramref name="zone"/> is planned with (<see cref="TimeModel"/>'s rules: Sprint when ready, Jog when
    /// on, neither in a fight), for choices that weigh a trip before it is asked (the aethernet hop). Framework thread.
    /// </summary>
    public TripTimeModel TripTimesIn(uint zone)
    {
        var fighting = Services.Condition[ConditionFlag.InCombat];
        var me = Services.Objects.LocalPlayer;
        return TimesIn(zone) with
        {
            SprintSeconds = !fighting && SprintReady() ? TripTimeModel.SprintDuration : 0,
            Jogging = !fighting && (HasStatus(me, JogStatus) || HasStatus(me, SprintStatus) || HasStatus(me, StellarSprintStatus)),
        };
    }

    /// <summary>
    /// The time model for trips in <paramref name="zone"/>, read on the framework thread: the movement values measured on this PC (the take-off
    /// time of the game's take-off mode) and this character's speeds in that zone from the speed book, estimated before its first ride from
    /// the zone's speed steps unlocked (<see cref="RideUnlocks"/>, <see cref="SpeedEstimate"/>). No Sprint: whether it will be ready
    /// isn't known (<see cref="TimeModel"/> adds it for a plan asked now).
    /// </summary>
    public TripTimeModel TimesIn(uint zone)
        => SpeedEstimate.Times(speeds, measures.Times(TripSense.ReadManualTakeOff(ControlSetting(UiControlOption.FlyingControlType))),
            NavigationExperience.Character, zone, RideUnlocks.Of);

    /// <summary>
    /// For the teleport choice and the aethernet hop (<see cref="Travel"/>): the planned seconds from each place to a goal in a zone, on its
    /// live map or its saved one (<see cref="ZoneTravelTimes"/>), on the thread pool, ridden only where the caller may ride and the zone allows
    /// it (a town is walked; a zone with no row isn't ridden, as the trips themselves). <paramref name="times"/>: the model to plan with (null:
    /// <see cref="TimesIn"/>, no Sprint). None while the own maps are off.
    /// </summary>
    public Task<IReadOnlyList<float?>?>? TravelTimes(uint zone, Vector3 goal, float range, IReadOnlyList<Vector3> froms, bool mayFly, CancellationToken cancel,
        LinkRules rules, bool mayMount = true, TripTimeModel? times = null)
    {
        if (!maps.Enabled) return null;
        // Availability (quests, bad links and live holders) is read on the framework thread, and so are the exits of the zone the character is in.
        var here = zone == Services.ClientState.TerritoryType;
        var links = UsableLinks(zone, here ? Services.Objects.LocalPlayer?.Position : null, rules);
        return travelTimes.Estimate(zone, goal, range, froms, mayFly, times ?? TimesIn(zone), cancel,
            mayMount: mayMount && MayRideIn(zone), links: links, exits: here ? ReadExits(zone) : null);
    }

    public void LoadAhead(uint zone)
    {
        if (maps.Enabled) travelTimes.LoadAhead(zone);
    }

    /// <summary>Snapshot the character and links once on the framework thread for the whole tour.</summary>
    public NodeTourAsk? NodeTimes(Vector3 start, Vector3[] points, float range)
    {
        var zone = Services.ClientState.TerritoryType;
        if (!maps.Enabled || maps.Territory != zone || !Ready) return null;
        var links = UsableLinks(zone, start, default);
        var times = TimesIn(zone);
        var ride = MayRideIn(zone);
        var fly = ride && Travel.MayFlyHere();
        if (maps.Ground is not { } ground) return null;
        var conditions = (maps.YardRevision, range, fly, ride);
        if (tourGround == null || !tourGround.TryGetTarget(out var previous) || previous != ground
            || conditions != tourConditions || !links.SequenceEqual(tourLinks))
        {
            tourGround = new(ground);
            tourConditions = conditions;
            tourLinks = links.ToArray();
            tourCache = new();
        }
        return new NodeTourAsk(start, points, DateTime.UtcNow, (goal, from, cancel) =>
            travelTimes.Estimate(zone, goal, range, from, fly, times, cancel, ride, links, nodeTour: true), tourCache);
    }

    /// <summary>The zone allows riding (its <c>TerritoryType</c> row says so; none: not, as for the trips themselves).</summary>
    public static bool MayRideIn(uint zone) => Services.Data.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(zone)?.Mount ?? false;

    /// <summary>
    /// Everything the planner is asked, for the debug log: the seed, exact mode, which map it plans on (the ground map's
    /// revision, the zone's tiles built and the flight map's state; the fingerprints the lab tool prints for the same tiles
    /// follow with the plan, as "plan made on the map": a seed replays only on the same map) and the request as the lab
    /// tool's trip arguments (with the measured times that aren't the starting values: they decide between candidates), so
    /// a report's trip can be planned again offline.
    /// </summary>
    private void NoteAsked(TripRequest request, TripVariation variation, IReadOnlyList<NavLink> links, TripTimeModel times)
    {
        var p = maps.Progress;
        planningReplay = TripReplay.Arguments(saidZone, request, variation, links, times, search: maps.WaySearch);
        lastPlanSeed = variation.Seed;
        Note($"plan asked: seed {variation.Seed}, exact mode {(variation.Exact ? "on" : "off")}"
             + (variation.TakeBest ? ", the best way (after getting stuck)" : variation.Keep is { } keep ? $", keeps the {keep.ToString().ToLowerInvariant()} way" : "")
             + $", map of zone {p.Territory} at revision {planningRevision} ({p.TilesDone}/{p.TilesTotal} tiles, flight {p.Flight}), {links.Count} usable link(s)"
             + (request.FloorHint is { } hint ? $", goal moved onto its floor from {Spot(hint)}" : "")
             + $"; replay: navlab trip {planningReplay}");
    }

    private bool MayPlan(RouteCoverage coverage, double now)
    {
        var step = driver.CheckPlanWindow(ref planWindow, coverage, now, maps.ReadinessProblem, maps.Progress.Percent, out var waiting);
        if (step == RoutePlanStep.Plan) return true;
        RouteMapStatus = waiting;
        if (step == RoutePlanStep.Wait) nextCoverageCheck = now + 0.15;
        else CancelPlanning(keepLink: true);
        return false;
    }

    private void CancelPlanning(bool keepLink = false)
    {
        driver.Trip?.CancelQuery();
        cancel?.Cancel();
        cancel = null;
        planningRequest = null;
        planningOwner = null;
        planningMaps = null;
        planningExits = null;
        RouteMapStatus = null;
        planning = null;
        if (!keepLink) taker = null;
    }

    /// <summary>Whether the map has a straight walk from a to b (a gate it counts as open, when the way is blocked there).</summary>
    private bool OpenAhead(Vector3 a, Vector3 b)
    {
        var answer = maps.Walkable(a, b);
        return answer.IsReady && answer.Value;
    }

    /// <summary>Whether the map has ground all the way from a to b itself (how far a step aside may go).</summary>
    private bool GroundTo(Vector3 a, Vector3 b)
    {
        var answer = maps.WalkableTo(a, b);
        return answer.IsReady && answer.Value;
    }

    private static bool Press(TripPress press)
    {
        var id = press switch
        {
            TripPress.Mount => MountRoulette,
            TripPress.Jump => Jump,
            TripPress.Dismount => Dismount,
            TripPress.Sprint => Sprint,
            _ => 0u,
        };
        if (id == 0) return true;
        // Seated, the game refuses the mount: the character stands up first (the activities wait), the trip presses again.
        if (press == TripPress.Mount && Seat.StandFirst("mounting up")) return false;
        var am = ActionManager.Instance();
        if (am == null) return false;
        var status = am->GetActionStatus(ActionType.GeneralAction, id);
        if (status != 0)
        {
            Note($"{press}: the game said no ({status})");
            return false;
        }
        if (press == TripPress.Mount) AnswerWatch.Mounting();
        var used = am->UseAction(ActionType.GeneralAction, id);
        if (used && press == TripPress.Dismount) Travel.DismountsPressed++;
        Note(used ? $"{press} pressed" : $"{press}: the game declined the action");
        return used;
    }

    /// <summary>The "Legacy" movement type, read once a second (the player may change it).</summary>
    private void RefreshLegacy()
    {
        if (sinceLegacy.IsRunning && sinceLegacy.Elapsed < LegacyEvery) return;
        sinceLegacy.Restart();
        hooks.Legacy = ControlSetting(UiControlOption.MoveMode) == 1;
    }

    /// <summary>The trip ends with a reason; the hooks are off.</summary>
    private void End(NavFailure why)
    {
        CancelPlanning();
        driver.Stop(why, Now);
        Release();
        if (driver.TakeEnd() is { } end) lastOutcome = end.Text;
    }

    private void Release()
    {
        hooks.Disable();
        RestoreWalking();
    }

    // ---- Direct drive: a caller steers straight along a heading, while no trip of the navigator's own runs ----

    private readonly record struct DriveAsk(float Heading, bool Walk, bool Move, uint Frame);

    private DriveAsk? drive;
    private bool driveFresh;
    private bool? walkBefore, walkSet;
    // The player's own turning, seen in the character's rotation (the heading steered since the last frame, or null held still).
    private readonly HeadingWatch headingWatch = new();
    private float? lastSteered;

    /// <summary>Why the direct drive stopped by itself (<see cref="DriveStop.None"/> while it runs or after <see cref="ReleaseDrive"/>).</summary>
    public DriveStop DriveStopped { get; private set; }

    /// <summary>
    /// Steers the character along <paramref name="heading"/> (the game's rotation, radians) this frame and the next, through
    /// the same input hooks a trip uses, at walking pace when <paramref name="walk"/>; with <paramref name="move"/> false it holds
    /// the drive without moving (the hooks stay on, so the player's own input is still noticed). The caller asks again every frame: a
    /// drive not asked for on this frame or the one before (<see cref="DriveLapse"/>) is let go by itself, so a
    /// caller that stops being ticked can't leave the character running. False, and nothing moves, while a trip runs, when
    /// the hooks are missing, or once the drive stopped by itself (<see cref="DriveStopped"/>: the player's own movement, turning
    /// or jumping, a hook fault, a trip, or an ask missed), until <see cref="ReleaseDrive"/>. Framework thread.
    /// </summary>
    public bool Drive(float heading, bool walk, bool move = true)
    {
        if (disposed || DriveStopped != DriveStop.None) return false;
        // Also checked here: when the navigator itself skipped frames, the stale ask must not be renewed as if nothing happened.
        if (drive is { } old && DriveLapse.Lapsed(old.Frame, MoveHooks.Frame))
        {
            Interrupt(DriveStop.Lapsed, "not asked for again");
            return false;
        }
        if (driver.Busy)
        {
            // Refused, not stopped: with no drive of its own yet, nothing of the caller's was taken over.
            if (drive != null) Interrupt(DriveStop.Trip, "a trip runs");
            return false;
        }
        if (!hooks.Ensure())
        {
            DriveStopped = DriveStop.Unavailable;
            return false;
        }
        if (drive == null)
        {
            driveFresh = true;
            Note("direct drive");
        }
        drive = new DriveAsk(heading, walk, move, MoveHooks.Frame);
        return true;
    }

    /// <summary>The direct drive is asked for on this frame and has not stopped: a caller may face and jump.</summary>
    private bool Driving => drive is { } ask && DriveStopped == DriveStop.None && ask.Frame == MoveHooks.Frame && !driver.Busy;

    /// <summary>Lets go of a direct drive at once (never a trip's steering), the walking toggle as the player had it.</summary>
    public void ReleaseDrive()
    {
        DriveStopped = DriveStop.None;
        if (drive == null) return;
        drive = null;
        Note("direct drive released");
        if (!driver.Busy) Release();
    }

    /// <summary>
    /// Presses Jump for a direct-drive caller, as a trip does: only while the drive is asked for this frame and has not stopped,
    /// and only when the game says Jump can be used now.
    /// </summary>
    public bool PressJump() => !disposed && Driving && Press(TripPress.Jump);

    /// <summary>The drive stops by itself; the caller learns why on its next ask, and it stays stopped until <see cref="ReleaseDrive"/>.</summary>
    private void Interrupt(DriveStop why, string text)
    {
        drive = null;
        DriveStopped = why;
        Note($"direct drive stopped: {text}");
    }

    /// <summary>A frame of the direct drive, when one is asked for: false lets the hooks go.</summary>
    private bool TickDrive()
    {
        if (drive is not { } ask) return false;
        if (DriveLapse.Lapsed(ask.Frame, MoveHooks.Frame))
        {
            // A caller that missed a frame has stale timing (a run-up, a flight): it must not carry on as if nothing happened.
            Interrupt(DriveStop.Lapsed, "not asked for again");
            return false;
        }
        if (driveFresh)
        {
            // A drive starts with the hooks' notes of earlier input and faults cleared.
            driveFresh = false;
            hooks.Enable(config.Navigation.TurnCamera);
            headingWatch.Reset();
            lastSteered = null;
            if (Rotation() is { } first) headingWatch.Turned(first, null);
        }
        else if (hooks.Fault != null)
        {
            Interrupt(DriveStop.Fault, $"the movement override failed ({hooks.Fault})");
            return false;
        }
        else if (hooks.Input != InputSeen.None)
        {
            Interrupt(hooks.Input == InputSeen.Other ? DriveStop.Other : DriveStop.Player, $"{hooks.Input} input took over");
            return false;
        }
        else if (MoveHooks.PlayerTurnsOrJumps())
        {
            Interrupt(DriveStop.Player, "the player turned or jumped (a turn or jump key, both mouse buttons or auto-run)");
            return false;
        }
        else if (Rotation() is { } rotation && headingWatch.Turned(rotation, lastSteered, Airborne()))
        {
            Interrupt(DriveStop.Player, $"the player turned or jumped ({headingWatch.Why})");
            return false;
        }
        // Re-enabling clears the hooks' notes of input, so it only comes after they were read above.
        else if (!hooks.Active) hooks.Enable(config.Navigation.TurnCamera);
        hooks.Camera(config.Navigation.TurnCamera);
        if (ask.Move) SetWalking(ask.Walk);
        hooks.Steer(ask.Move, ask.Heading, 0);
        lastSteered = ask.Move ? ask.Heading : null;
        return true;
    }

    /// <summary>The local player is in the air (a jump or a fall), from the game's conditions and the character's own flag.</summary>
    private static bool Airborne()
    {
        var c = Services.Condition;
        if (c[ConditionFlag.Jumping] || c[ConditionFlag.Jumping61]) return true;
        var me = FFXIVClientStructs.FFXIV.Client.Game.Control.Control.GetLocalPlayer();
        return me != null && me->IsJumping();
    }

    /// <summary>The local player's rotation, looked up fresh; null when there is none.</summary>
    private static float? Rotation()
    {
        var me = FFXIVClientStructs.FFXIV.Client.Game.Control.Control.GetLocalPlayer();
        return me == null ? null : me->Rotation;
    }

    /// <summary>
    /// Turns the standing character to face <paramref name="heading"/> on the spot, for a direct-drive caller (only while its drive
    /// is asked for this frame and has not stopped), with the game's own <c>GameObject.SetRotation</c> (FFXIVClientStructs): the
    /// movement input is seen from the character's rotation, so a step that starts facing away would back-pedal. The rotation is
    /// not put back on release: the character faces where the drive last turned it, as after any walk. The local player is looked
    /// up fresh. Framework thread.
    /// </summary>
    public bool Face(float heading)
    {
        if (disposed || !Driving) return false;
        var me = FFXIVClientStructs.FFXIV.Client.Game.Control.Control.GetLocalPlayer();
        if (me == null) return false;
        me->SetRotation(heading);
        headingWatch.Faced();
        return true;
    }

    /// <summary>The game's walk toggle for the drive (set on frames that move); the player's own setting is kept and put back on release.</summary>
    private void SetWalking(bool walk)
    {
        var control = FFXIVClientStructs.FFXIV.Client.Game.Control.Control.Instance();
        if (control == null) return;
        walkBefore ??= control->IsWalking;
        if (control->IsWalking != walk) control->IsWalking = walk;
        walkSet = walk;
    }

    /// <summary>
    /// Puts the player's walk toggle back, unless it no longer holds what the drive set: the game writes it too (on a dismount, a
    /// landing, Sprint) and so may the player, so a change is left as it is and never counted as the player taking over.
    /// </summary>
    private void RestoreWalking()
    {
        var set = walkSet;
        walkSet = null;
        if (walkBefore is not { } before) return;
        walkBefore = null;
        var control = FFXIVClientStructs.FFXIV.Client.Game.Control.Control.Instance();
        if (control != null && (set is not { } ours || control->IsWalking == ours)) control->IsWalking = before;
    }

    private double Now => clock.Elapsed.TotalSeconds;

    private static void Note(string text) => DebugLog.Write("nav", text);

    private static string Spot(Vector3 p) => FormattableString.Invariant($"({p.X:0.0} {p.Y:0.0} {p.Z:0.0})");

    private readonly TakeOffTrace flightTrace = new();

    private void TraceFlightStart(TripSense sense, DriverOrder order)
    {
        if (flightTrace.Sample(driver.Trip is { Over: false } t ? t.Phase : null, sense, order) is { } line)
            Note(line);
    }

    public void Dispose()
    {
        if (disposed) return;
        CancelPlanning();
        driver.Stop(now: Now);
        disposed = true;
        drive = null;
        DriveStopped = DriveStop.None;
        RestoreWalking();
        hooks.Dispose();
    }
}
