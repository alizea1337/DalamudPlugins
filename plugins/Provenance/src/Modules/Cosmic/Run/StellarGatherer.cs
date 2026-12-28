using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Gathering;
using Provenance.Core.Workers.Gathering;
using Provenance.Modules.Cosmic.Data;
using Provenance.Modules.Cosmic.Game;
using Provenance.Modules.Cosmic.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Cosmic.Run;

/// <summary>
/// A miner's or botanist's own stellar mission, from taking it to the moment it's reported or given up: round the
/// mission area's gathering points in the shortest order (the shipped route, else the points found by searching the
/// area), skipping the ones used up, and in each point the actions for the mission's kind (chains and boons by the
/// mission-score planner after every action, item counts and time attack by the yield planner, collectables by the
/// collectable rotation with Collector's Stellar Standard, Greater Reach when it lights up). It stops by the agreed
/// rules (<see cref="StellarGathering.Decide"/>) and says whether to report or abandon; <see cref="CosmicRun"/> does
/// that. Every wait is bounded. Ticked on the framework thread; game objects are looked up fresh each tick.
/// </summary>
internal sealed unsafe class StellarGatherer : IStellarWorker
{
    private enum Step { Idle, Starting, Resuming, Prepare, Choose, Travel, Search, Open, Node, Leave, Done }

    /// <summary>Greater Reach is usable while this status is on (ICE's reading).</summary>
    private const uint GreaterReachStatus = 4437;
    private const uint LandOrDismount = 23;
    /// <summary>A live gathering point this close to a route point is that point.</summary>
    private const float SamePoint = 12f;
    /// <summary>Closer than this to a point with no live node there: it's used up (gathering points show from much further).</summary>
    private const float SeenFrom = 40f;
    /// <summary>Rounds of the route without one point opening before the mission is given up on.</summary>
    private const int EmptyRounds = 2;
    /// <summary>Aim for collectables whose window shows no tiers.</summary>
    private const int CollectableFallbackAim = 1000;

    private readonly CoreContext core;
    private readonly Action<string, bool> log;
    private readonly Travel travel = new();

    private Step step = Step.Idle;
    private readonly StellarGatheringSession gathering = new();
    private StellarSession session => gathering.Mission;
    private bool initialised;
    private CosmicReadWait readWait = new();
    private DateTime waitUntil;
    private DateTime deadline;

    private CosmicMission mission = null!;
    private CosmicRoute? route;
    private readonly List<RouteNode> points = new();
    private NodeTourAsk? nodeTimes;
    private MissionRoute tour = new(Array.Empty<Vector3>());
    /// <summary>
    /// What the local clock counts the mission's time limit from: when it was taken (<see cref="takenExact"/>), or when the
    /// run took it up (a mission already under way: the latest it can end, for when the game's timer can't be read).
    /// </summary>
    private DateTime takenAt;
    private bool takenExact;
    private string timeSource = "";

    private int target = -1;
    private int visits;
    private int openedThisRound;
    private int emptyRounds;
    private int travelFails;
    private int searches;
    private int interactTries;
    private int approachWalks;
    private bool cordialTried;
    private DateTime prospectAt;

    // In a gathering point.
    private int chain;
    private int nodeHits;
    private int lastIntegrity;
    private uint lastScore;
    private uint nodeScoreAtOpen;
    private DateTime? noWindowSince;
    private IEnumerator<GatherAction>? plan;
    private Task<IReadOnlyList<GatherAction>>? solving;
    private bool collectableFull;
    private bool fallbackAimNoted;
    private readonly Dictionary<GatherAction, DateTime> usedAt = new();
    private DateTime standardAt;
    private StellarReducer? reduction;
    /// <summary>No progress at the point (attempts, collectability, GP, score, which window) since then: after <see cref="StuckSeconds"/> it's left.</summary>
    private DateTime progressAt;
    private (bool Collectable, int Integrity, int Collectability, uint Gp, uint Score) progress;
    private const double StuckSeconds = 12;
    /// <summary>Greater Reach sent at this point without the attempts or GP changing; after two it isn't tried again here.</summary>
    private int reachTries;
    /// <summary>Times the window was closed with nothing to gather here.</summary>
    private int closeTries;
    private int lastGp;
    private StellarResult pending;
    private string pendingReason = "";

    public StellarGatherer(CoreContext core, Action<string, bool> log)
    {
        this.core = core;
        this.log = log;
    }

    public string Status { get; private set; } = "";
    public string? Failure { get; private set; }
    public StellarResult Outcome { get; private set; }
    /// <summary>Why it stopped (for the loop's log).</summary>
    public string Reason { get; private set; } = "";
    public bool Finished => step == Step.Done;
    public string Progress => $"visits {visits}";

    public bool WindingDown => gathering.CloseReduction || gathering.Departure != null && step != Step.Leave;

    public void WindDown()
    {
        if (!Services.Framework.IsInFrameworkUpdateThread) return;
        if (gathering.CloseReduction)
        {
            var live = StellarPlayer.Read();
            if (session.SamePlace(live) && (live.Mission == 0 || live.Mission == session.Mission)) reduction?.Close();
            gathering.CloseReduction = false;
        }
        if (gathering.Departure != null && step != Step.Leave && CloseNode() == LeaveGathering.NeedsReview) log(GatheringDeparture.ManualClose, true);
    }

    private CosmicSettings Settings => core.Config.Cosmic;
    private GameCatalog? Catalog => core.Plans.Catalog;

    /// <param name="taken">When the mission was taken, or (<paramref name="exact"/> false) when the run took it up, already under way.</param>
    public void Begin(CosmicMission m, DateTime taken, bool exact, ulong character)
    {
        mission = m;
        gathering.Begin(new(character, m.Planet.Territory(), m.Id, m.ClassJob));
        reduction = m.Goal == GatherGoal.Reduction ? new StellarReducer() : null;
        readWait = new();
        takenAt = taken;
        takenExact = exact;
        Failure = null;
        Outcome = StellarResult.None;
        Reason = "";
        initialised = false;
        step = Step.Starting;
        Status = L("Waiting for the mission to load");
    }

    private void StartReady()
    {
        var m = mission;
        initialised = true;
        var exact = takenExact;
        timeSource = "";
        visits = openedThisRound = emptyRounds = travelFails = searches = 0;
        chain = nodeHits = lastIntegrity = 0;
        target = -1;
        plan = null;
        solving = null;
        usedAt.Clear();
        fallbackAimNoted = false;
        lastScore = Game.Cosmic.Score;
        points.Clear();
        route = CosmicRoutes.For(m);
        if (route != null) points.AddRange(route.Nodes);
        else if (Settings.MarkerPoints.TryGetValue(m.MapMarker, out var found) && Catalog != null)
            foreach (var id in found.Distinct())
                foreach (var pos in Catalog.Gather.Positions(id))
                    points.Add(new RouteNode(id, pos, pos));
        tour = new MissionRoute(points.Select(p => p.Position).ToList());
        var left = SecondsLeft();
        DebugLog.Write("stellar", $"mission {m.Id} {m.Label}: goal {m.Goal} (text {m.Objective?.Text}), class {m.ClassJob}, marker {m.MapMarker}, "
                                  + $"{(route != null ? $"route of {route.Nodes.Count} points" : $"no route, {points.Count} points found before")}, bronze/silver/gold {m.Bronze}/{m.Silver}/{m.Gold}, "
                                  + $"targets [{string.Join(", ", (m.Objective?.Targets ?? m.Targets).Select(t => $"{t.ItemId}x{t.Count}"))}], scored [{string.Join(",", m.ScoredItems)}], "
                                  + $"action {m.Action} x{m.ActionCharges}, time left {left?.ToString("0") ?? "?"} s ({timeSource}), score {lastScore}, rank {Game.Cosmic.Rank}, "
                                  + $"duty actions: {DutyActions.Describe()}, carried on {!exact}");
        // No game counter of the points visited is known (what the collected counters count isn't confirmed): a mission
        // carried on with counts its visits from here, and the time and empty-round rules end it otherwise.
        if (!exact)
            DebugLog.Write("stellar", $"carried on: visits counted from now (collected counters {Game.Cosmic.Collected.Total}/{Game.Cosmic.Collected.Individual})");
        step = Step.Prepare;
        Status = L("Starting the mission");
    }

    /// <summary>
    /// Carries on after a pause: the same mission keeps what it counted (visits, rounds, points done) and chooses its
    /// next point afresh; another mission starts over (<see cref="Begin"/>).
    /// </summary>
    public void Resume(CosmicMission m, DateTime taken, bool exact, ulong character)
    {
        if (!initialised || mission?.Id != m.Id || Finished) { Begin(m, taken, exact, character); return; }
        readWait = new();
        step = Step.Resuming;
        Status = L("Waiting for the mission to load");
    }

    private void ResumeReady()
    {
        var m = mission;
        reduction?.Resume();
        StopTravel();
        plan = null;
        solving = null;
        target = -1;
        DebugLog.Write("stellar", $"resumed mission {m.Id}: visits {visits}, round {tour.Rounds}, score {Game.Cosmic.Score}");
        step = Step.Prepare;
        Status = L("Carrying on with the mission");
    }

    public void Cancel()
    {
        if (step is not (Step.Idle or Step.Done) && reduction != null) gathering.CloseReduction = true;
        if (gathering.Opening.Confirmed || gathering.Opening.PendingUntil > DateTimeOffset.UtcNow)
            gathering.Departure ??= new GatheringDeparture(DateTimeOffset.UtcNow, gathering.Opening);
        StopTravel();
        if (!Finished) step = Step.Idle;
    }

    /// <summary>What it's doing, for a bug report (no names).</summary>
    public IEnumerable<string> Describe()
    {
        if (step == Step.Idle && mission == null) yield break;
        // Over, and another mission (or none) under way now: nothing of this one is current any more.
        if (step == Step.Done && Game.Cosmic.ActiveMission != mission?.Id) yield break;
        yield return $"gatherer mission: step {step}, {mission?.Id} goal {mission?.Goal}, score {Game.Cosmic.Score}, rank {Game.Cosmic.Rank}, "
                     + $"time left {SecondsLeft()?.ToString("0") ?? "?"} s ({timeSource}), visits {visits}, round {tour.Rounds}, empty rounds {emptyRounds}, "
                     + $"points {points.Count} ({(route != null ? "route" : "found")}), target {target}, chain {chain}, outcome {Outcome} {Reason}";
    }

    /// <summary>Seconds the mission has left: the game's own timer while it agrees with the local clock, else the local clock.</summary>
    private double? SecondsLeft()
    {
        if (mission == null) return null;
        var (left, source) = Game.Cosmic.SecondsLeft(mission, takenAt, takenExact);
        if (source != timeSource)
        {
            if (timeSource.Length > 0) DebugLog.Write("stellar", $"time left now from the {source} (was {timeSource})");
            timeSource = source;
        }
        return left;
    }

    public void Tick()
    {
        if (step is Step.Idle or Step.Done) return;
        var observation = StellarPlayer.Observe(session, readWait, out var live);
        if (observation == StellarObservation.Wait) return;
        if (step is Step.Starting or Step.Resuming && observation != StellarObservation.Active)
        {
            Failure = observation == StellarObservation.Unavailable ? L("The mission data could not be read in time.") : L("The active mission or class changed.");
            Finish(observation == StellarObservation.Expired ? StellarResult.Failed : StellarResult.Interrupted, Failure);
            return;
        }
        if (observation != StellarObservation.Active)
        {
            Failure = observation == StellarObservation.Unavailable ? L("The mission data could not be read in time.") : L("The active gathering mission or class changed.");
            var result = session.Expired(live) ? StellarResult.Failed : StellarResult.Interrupted;
            if (step != Step.Leave) { StartLeaving(result, Failure); return; }
            pending = result;
            pendingReason = Failure;
        }
        if (step == Step.Leave) { Leave(); return; }
        var open = Game.Cosmic.GatheringWindowOpen || Services.Condition[ConditionFlag.Gathering];
        var access = gathering.Opening.Observe(DateTimeOffset.UtcNow, open, open || gathering.Opening.PendingUntil.HasValue ? Services.Targets.Target?.GameObjectId : null);
        if (access == NodeAccess.Foreign)
        { Failure = GatheringDeparture.ManualClose; Finish(CosmicGatherFailure.ForeignNode.StellarOutcome(), Failure); return; }
        if (step == Step.Starting) { StartReady(); return; }
        if (step == Step.Resuming) { ResumeReady(); return; }
        if (access == NodeAccess.Pending || DateTime.UtcNow < waitUntil) return;
        if (Services.Condition[ConditionFlag.ExecutingGatheringAction] || Services.Condition[ConditionFlag.Casting]) { Wait(0.1); return; }
        if (Services.Objects.LocalPlayer is not { } me) return;
        if (Game.Cosmic.Failed) { Fail(L("The mission failed.")); return; }
        var (verdict, why) = StellarGathering.Decide(new StellarState
        {
            Goal = mission.Goal,
            MasteryStage = mission.MasteryStage(Game.Cosmic.Score),
            TimedReduction = mission.Goal == GatherGoal.Reduction && mission.Objective?.Text == 110,
            Rank = Game.Cosmic.Rank,
            SecondsLeft = SecondsLeft(),
            // The point that's open counts once it's done (a limited-points mission's last one is still worked).
            Visits = step == Step.Node ? visits - 1 : visits,
            MaxVisits = StellarGathering.MaxVisits(mission.Goal),
            NoPointsLeft = emptyRounds >= EmptyRounds,
        });
        if (verdict != StellarVerdict.KeepGathering)
        {
            DebugLog.Write("stellar", $"stop: {verdict}, {why}; score {Game.Cosmic.Score}, rank {Game.Cosmic.Rank}, visits {visits}, time left {SecondsLeft()?.ToString("0") ?? "?"} s ({timeSource})");
            StartLeaving(verdict == StellarVerdict.Report ? StellarResult.Report : StellarResult.Abandon, why);
            return;
        }

        if (reduction != null && step is Step.Prepare or Step.Choose)
        {
            var reducing = reduction.Tick();
            if (reduction.Failure is { } problem) { Fail(problem); return; }
            if (reducing) { Status = L("Reducing the mission's collectables"); return; }
        }
        if (Scene.Busy) return;
        switch (step)
        {
            case Step.Prepare: Prepare(); return;
            case Step.Choose: Choose(me); return;
            case Step.Travel: TravelTick(); return;
            case Step.Search: SearchTick(me); return;
            case Step.Open: OpenTick(me); return;
            case Step.Node: NodeTick(); return;
        }
    }

    // ------------------------------------------------------------------ getting round the points

    /// <summary>Prospect / Triangulate first (the mission's gathering points only show with it), on foot.</summary>
    private void Prepare()
    {
        Prospect();
        step = Step.Choose;
        Wait(0.5);
    }

    private static bool Prospected => GatherActions.HasStatus(GatherActions.Prospect(GameState.CurrentJob).Status);

    private void Prospect()
    {
        if (Services.Condition[ConditionFlag.Mounted] || DateTime.UtcNow < prospectAt) return;
        prospectAt = DateTime.UtcNow.AddSeconds(10);
        var (action, status) = GatherActions.Prospect(GameState.CurrentJob);
        if (!GatherActions.HasStatus(status) && GameState.CanUse(ActionType.Action, action)) GatherActions.Use(action);
    }

    /// <summary>The live gathering point at route point <paramref name="i"/> (by its data id, near its position), targetable or not.</summary>
    private IGameObject? LiveAt(int i)
    {
        if (i < 0 || i >= points.Count) return null;
        var p = points[i];
        return Services.Objects
            .Where(o => o.ObjectKind == ObjectKind.GatheringPoint && o.BaseId == p.Id && Vector3.Distance(o.Position, p.Position) < SamePoint)
            .OrderBy(o => o.IsTargetable ? 0 : 1)
            .FirstOrDefault();
    }

    private void StopTravel()
    {
        nodeTimes?.Cancel();
        nodeTimes = null;
        travel.Cancel();
        Navigator.Stop();
    }

    private void Choose(IGameObject me)
    {
        if (nodeTimes?.Waiting(DateTime.UtcNow) == true) return;
        if (points.Count == 0) { StartSearch(); return; }
        // Used up: a point in view whose node isn't targetable, or that isn't there at all though it would show from here
        // (only judged with Prospect / Triangulate on, without which the points don't show).
        var prospected = Prospected;
        for (var i = 0; i < points.Count; i++)
        {
            if (tour.IsDone(i)) continue;
            var live = LiveAt(i);
            if (live is { IsTargetable: true }) continue;
            if (live != null || prospected && Vector3.Distance(me.Position, points[i].Position) < SeenFrom)
            {
                tour.Done(i);
                DebugLog.Write("stellar", $"point {i} ({points[i].Id}) skipped: {(live != null ? "used up (not targetable)" : "not there")}");
            }
        }
        var order = tour.Order(me.Position);
        var landings = order.Select(i => points[i].Landing).ToArray();
        if (!Navigator.TryNodeOrder(ref nodeTimes, me.Position, landings, 3f, out var timed)) return;
        if (timed != null) order = timed.Select(i => order[i]).ToArray();
        if (order.Length == 0)
        {
            emptyRounds = openedThisRound == 0 ? emptyRounds + 1 : 0;
            DebugLog.Write("stellar", $"round {tour.Rounds} done: {openedThisRound} opened, empty rounds {emptyRounds}");
            openedThisRound = 0;
            tour.NewRound();
            if (emptyRounds >= EmptyRounds) return; // the stop rules end it on the next tick
            Wait(1);
            return;
        }
        target = order[0];
        DebugLog.Write("stellar", $"next point {target} ({points[target].Id}); order [{string.Join(",", order)}], round {tour.Rounds}");
        var landing = points[target].Landing;
        var dest = landing;
        travel.GoTo(L("a gathering point"), mission.Planet.Territory(), new Vector2(landing.X, landing.Z), 3f, () => dest, landing.Y);
        step = Step.Travel;
        Status = L("Going to a gathering point");
    }

    private void TravelTick()
    {
        travel.Tick();
        Status = travel.Status.Length > 0 ? travel.Status : L("Going to a gathering point");
        if (travel.Current == Travel.State.Failed)
        {
            log(L($"Couldn't get to a gathering point: {travel.Failure}"), true);
            if (target >= 0) tour.Done(target);
            if (++travelFails > 3) { Fail(L("Couldn't get to the mission's gathering points.")); return; }
            step = Step.Choose;
            Wait(1);
            return;
        }
        if (travel.Current != Travel.State.Arrived) return;
        travelFails = 0;
        interactTries = approachWalks = 0;
        cordialTried = false;
        deadline = DateTime.UtcNow.AddSeconds(25);
        step = Step.Open;
    }

    /// <summary>No route and no point found yet: around the mission area until gathering points show.</summary>
    private void StartSearch()
    {
        if (mission.Marker is not { } marker) { Fail(L("The mission's area isn't known, and there's no route for it.")); return; }
        if (++searches > 6) { emptyRounds = EmptyRounds; DebugLog.Write("stellar", "searched the area 6 times without a gathering point"); return; }
        var centre = new Vector2(marker.X, marker.Z);
        var to = searches == 1 ? centre : centre + new Vector2(MathF.Cos(searches * 2.1f), MathF.Sin(searches * 2.1f)) * marker.Radius * 0.6f;
        travel.GoTo(L("the mission area"), mission.Planet.Territory(), to, 15f, null);
        step = Step.Search;
        Status = L("Looking for the mission's gathering points");
    }

    private void SearchTick(IGameObject me)
    {
        if (FindInArea(me)) { step = Step.Choose; return; }
        travel.Tick();
        Status = travel.Status.Length > 0 ? travel.Status : L("Looking for the mission's gathering points");
        if (travel.Current == Travel.State.Failed) { Fail(L($"Couldn't get to the mission area: {travel.Failure}")); return; }
        if (travel.Current != Travel.State.Arrived) return;
        Prospect();
        if (!FindInArea(me)) StartSearch();
        else step = Step.Choose;
    }

    /// <summary>Gathering points in view in the mission's area that aren't known yet: added (and remembered for next time).</summary>
    private bool FindInArea(IGameObject me)
    {
        if (route != null || mission.Marker is not { } marker || Catalog is not { } catalog) return false;
        var centre = new Vector2(marker.X, marker.Z);
        var added = false;
        foreach (var o in Services.Objects.Where(o => o.ObjectKind == ObjectKind.GatheringPoint && o.IsTargetable
                                                      && Vector2.Distance(new Vector2(o.Position.X, o.Position.Z), centre) <= marker.Radius + 40))
        {
            if (points.Any(p => p.Id == o.BaseId && Vector3.Distance(p.Position, o.Position) < SamePoint)) continue;
            points.Add(new RouteNode(o.BaseId, o.Position, o.Position));
            catalog.Gather.Learn(o.BaseId, o.Position);
            if (!Settings.MarkerPoints.TryGetValue(mission.MapMarker, out var ids)) Settings.MarkerPoints[mission.MapMarker] = ids = new List<uint>();
            if (!ids.Contains(o.BaseId)) ids.Add(o.BaseId);
            added = true;
        }
        if (!added) return false;
        catalog.Gather.SaveLearned();
        core.Config.Save();
        // The new points join the route, the ones done so far stay done.
        var done = Enumerable.Range(0, tour.Count).Where(tour.IsDone).ToList();
        tour = new MissionRoute(points.Select(p => p.Position).ToList());
        foreach (var i in done) tour.Done(i);
        DebugLog.Write("stellar", $"found points in the area: now {points.Count} ({string.Join(",", points.Select(p => p.Id))})");
        return true;
    }

    /// <summary>The game opens a point from under 3.5 yalms across and 3 up or down (a little margin kept).</summary>
    private static bool InReach(Vector3 node, Vector3 me)
        => Vector2.Distance(new Vector2(node.X, node.Z), new Vector2(me.X, me.Z)) < 3.2f && MathF.Abs(node.Y - me.Y) < 2.7f;

    /// <summary>At the point: land, walk up to it, top up GP with a cordial when that's on, and open it.</summary>
    private void OpenTick(IGameObject me)
    {
        if (GatheringWindow.Open() != null || CollectableWindow.Open() != null || Services.Condition[ConditionFlag.Gathering])
        {
            Navigator.Stop();
            OnPointOpened();
            return;
        }
        var live = LiveAt(target);
        var c = Services.Condition;
        var mounted = c[ConditionFlag.InFlight] || c[ConditionFlag.Mounted];
        if (live == null && !Prospected && DateTime.UtcNow < deadline)
        {
            // The points only show with Prospect / Triangulate, which works on foot.
            if (mounted) ActionManager.Instance()->UseAction(ActionType.GeneralAction, LandOrDismount);
            else Prospect();
            Status = L("Looking for the gathering point");
            Wait(1);
            return;
        }
        if (live is not { IsTargetable: true })
        {
            DebugLog.Write("stellar", $"point {target} ({points[target].Id}) {(live == null ? "isn't there" : "is used up")} on arrival");
            tour.Done(target);
            step = Step.Choose;
            return;
        }
        if (DateTime.UtcNow > deadline)
        {
            log(L("Couldn't open a gathering point in time; on to the next."), false);
            tour.Done(target);
            step = Step.Choose;
            return;
        }
        if (InReach(live.Position, me.Position))
        {
            if (mounted && interactTries >= 2)
            {
                // Opening didn't land us: land first.
                ActionManager.Instance()->UseAction(ActionType.GeneralAction, LandOrDismount);
                Status = L("Landing");
                Wait(1.2);
                return;
            }
            if (!mounted && !cordialTried && TopUpGp()) return;
            if (!mounted) Prospect();
            if (++interactTries > 5) { log(L("A gathering point wouldn't open; on to the next."), false); tour.Done(target); step = Step.Choose; return; }
            Status = L("Opening the gathering point");
            InteractWith(live);
            Wait(1.2);
            return;
        }
        if (mounted)
        {
            ActionManager.Instance()->UseAction(ActionType.GeneralAction, LandOrDismount);
            Status = L("Landing");
            Wait(1.2);
            return;
        }
        if (Navigator.Busy) return;
        // Provenance's own navigation couldn't make the last walk: said once, and opened from here (no new walk).
        if (approachWalks is > 0 and < 2 && Navigator.Failure is { Retryable: false } navWhy)
        {
            log(L($"Walking up to the gathering point: {navWhy.Text}"), false);
            approachWalks = 2;
        }
        Navigator.Stop();
        if (approachWalks >= 2)
        {
            // As close as the ground gets: try opening from here.
            if (++interactTries > 5) { tour.Done(target); step = Step.Choose; return; }
            InteractWith(live);
            Wait(1.2);
            return;
        }
        approachWalks++;
        Status = L("Walking up to the gathering point");
        var goal = Navigator.NearestPoint(live.Position, 3f, 4f) ?? live.Position;
        Navigator.MoveCloseTo(goal, false, 0.8f, mayMount: false);
        Wait(0.5);
    }

    /// <summary>
    /// A cordial before opening, when that's on and one closes a GP gap without much going to waste (chains, boons and
    /// collectables spend GP; the other kinds barely do). True when one was drunk.
    /// </summary>
    private bool TopUpGp()
    {
        cordialTried = true;
        if (!core.Config.Run.UseCordials || !(mission.WorkGoal.Estimable() || mission.WorkGoal.HasCollectables() || reduction != null) || Services.Objects.LocalPlayer is not { } p) return false;
        if (GpBudget.Pick(Cordials.Ready(), (int)p.CurrentGp, (int)p.MaxGp, (int)p.MaxGp) is not { } cordial || !Cordials.Drink(cordial)) return false;
        log(L($"Drank a {Cordials.Name(cordial)} (+{cordial.Gp} GP) before the gathering point."), false);
        Wait(1.5);
        return true;
    }

    private void InteractWith(IGameObject node)
    {
        if (Interact.With(node)) gathering.Opening = new GatheringInteraction(node.GameObjectId, DateTimeOffset.UtcNow);
    }

    private void OnPointOpened()
    {
        visits++;
        openedThisRound++;
        emptyRounds = 0;
        nodeHits = 0;
        lastIntegrity = 0;
        plan = null;
        solving = null;
        noWindowSince = null;
        progressAt = DateTime.UtcNow;
        progress = default;
        reachTries = closeTries = lastGp = 0;
        collectableFull = Services.Objects.LocalPlayer is { } p && p.CurrentGp >= CollectableRotation.FullRotationGp;
        nodeScoreAtOpen = Game.Cosmic.Score;
        var (total, single) = Game.Cosmic.Collected;
        DebugLog.Write("stellar", $"opened point {target} ({(target >= 0 ? points[target].Id : 0)}), visit {visits}: GP {Services.Objects.LocalPlayer?.CurrentGp}, "
                                  + $"chain so far {chain}, Greater Reach lit {GatherActions.HasStatus(GreaterReachStatus)}, score {nodeScoreAtOpen}, rank {Game.Cosmic.Rank}, "
                                  + $"collected {total}/{single}, time left {SecondsLeft()?.ToString("0") ?? "?"} s");
        step = Step.Node;
        Status = L("Gathering");
    }

    private void OnPointClosed()
    {
        var (total, single) = Game.Cosmic.Collected;
        DebugLog.Write("stellar", $"left point {target}: {nodeHits} gathers, score {nodeScoreAtOpen} -> {Game.Cosmic.Score}, rank {Game.Cosmic.Rank}, "
                                  + $"chain {chain}, collected {total}/{single}");
        if (target >= 0) tour.Done(target);
        plan = null;
        solving = null;
        step = Step.Choose;
        Wait(0.5);
    }

    // ------------------------------------------------------------------ in a gathering point

    private void NodeTick()
    {
        NoteScore();
        var masterpiece = CollectableWindow.Open();
        var window = masterpiece == null ? GatheringWindow.Open() : null;
        if ((masterpiece != null || window != null) && Stuck(masterpiece, window)) return;
        if (masterpiece != null) { noWindowSince = null; WorkCollectable(masterpiece); return; }
        if (window != null) { noWindowSince = null; WorkGathering(window); return; }
        if (Services.Condition[ConditionFlag.Gathering])
        {
            // Still at the point with neither window there: give it a moment, then close what's open and move on.
            noWindowSince ??= DateTime.UtcNow;
            var waited = (DateTime.UtcNow - noWindowSince.Value).TotalSeconds;
            if (waited > 12) { DebugLog.Write("stellar", "no gathering window for 12 s while at a point; moving on"); OnPointClosed(); return; }
            if (waited > 6)
            {
                Interact.Close("GatheringMasterpiece");
                Interact.Close("Gathering");
            }
            Wait(0.3);
            return;
        }
        OnPointClosed();
    }

    /// <summary>
    /// Nothing has changed at the point for <see cref="StuckSeconds"/> (an action that doesn't go off, a window at no
    /// attempts that stays open): close the windows and move on. True when it did.
    /// </summary>
    private bool Stuck(CollectableWindow? masterpiece, GatheringWindow? window)
    {
        var now = (masterpiece != null, masterpiece?.Integrity ?? window!.Integrity, masterpiece?.Collectability ?? 0,
            Services.Objects.LocalPlayer?.CurrentGp ?? 0, Game.Cosmic.Score);
        if (now != progress)
        {
            progress = now;
            progressAt = DateTime.UtcNow;
            return false;
        }
        if ((DateTime.UtcNow - progressAt).TotalSeconds < StuckSeconds) return false;
        DebugLog.Write("stellar", $"no progress at point {target} for {StuckSeconds:0} s ({(masterpiece != null ? "collectable" : "gathering")} window, attempts {now.Item2}); leaving it");
        Interact.Close("GatheringMasterpiece");
        Interact.Close("Gathering");
        OnPointClosed();
        return true;
    }

    /// <summary>Score changes in the debug log, with what came before them (the open questions: per gather, per item, does a chain carry on).</summary>
    private void NoteScore()
    {
        var score = Game.Cosmic.Score;
        if (score == lastScore) return;
        var (total, single) = Game.Cosmic.Collected;
        DebugLog.Write("stellar", $"score {lastScore} -> {score} (+{(long)score - lastScore}), rank {Game.Cosmic.Rank}, chain {chain}, gathers here {nodeHits}, collected {total}/{single}");
        lastScore = score;
    }

    private void WorkGathering(GatheringWindow window)
    {
        var integrity = window.Integrity;
        // Gathers take an attempt each; Solid Reason, Wise to the World and Greater Reach give them back.
        if (lastIntegrity > 0 && integrity < lastIntegrity)
        {
            var hits = lastIntegrity - integrity;
            chain += hits;
            nodeHits += hits;
        }
        if (lastIntegrity > 0 && integrity > lastIntegrity + 1) plan = null;
        // Greater Reach went off (attempts or GP back): it may be tried again at the next lit chain.
        var gp = (int)(Services.Objects.LocalPlayer?.CurrentGp ?? 0);
        if (lastIntegrity > 0 && integrity > lastIntegrity || lastGp > 0 && gp >= lastGp + 150) reachTries = 0;
        lastGp = gp;
        if (lastIntegrity == 0 && window.MaxIntegrity > 0 && Settings.GatherAttempts.GetValueOrDefault(mission.ClassJob) != window.MaxIntegrity)
        {
            Settings.GatherAttempts[mission.ClassJob] = window.MaxIntegrity;
            core.Config.Save();
        }
        lastIntegrity = integrity;
        if (integrity <= 0) { Wait(0.2); return; }

        var slots = window.Slots();
        var wanted = StellarGathering.Wanted(mission, GameState.PouchCount);
        var choices = slots.Select(s => new MissionSlot(s.Index, s.ItemId, s.BoonChance, s.Collectable)).ToList();
        var index = reduction == null ? StellarGathering.PickSlot(mission.WorkGoal, choices, wanted)
            : StellarReduction.SourceSlot(choices, id => Catalog?.Part<CosmicData>().ReducibleItems.Contains(id) == true);
        if (index < 0)
        {
            if (++closeTries > 5) { DebugLog.Write("stellar", "the window wouldn't close with nothing to gather; moving on"); OnPointClosed(); return; }
            DebugLog.Write("stellar", $"nothing to gather at point {target}: slots [{string.Join(", ", slots.Select(s => $"{s.ItemId}{(s.Collectable ? " collectable" : "")} boon {s.BoonChance}"))}], "
                                      + $"wanted [{string.Join(",", wanted)}]");
            Interact.Close("Gathering");
            Wait(1);
            return;
        }
        var slot = slots.First(s => s.Index == index);
        NoteBoon(slot);
        if (slot.Collectable)
        {
            if (reduction != null) reduction.ObserveSource(slot.ItemId, mission.Targets[0].ItemId);
            Status = L("Gathering a collectable");
            window.Gather(slot.Index);
            Wait(0.8);
            return;
        }
        if (mission.WorkGoal.Estimable()) ScoreAction(window, slot);
        else ItemAction(window, slot);
    }

    /// <summary>The boon chance the point shows without the Gifts, for the next estimate.</summary>
    private void NoteBoon(GatherSlot slot)
    {
        if (!mission.WorkGoal.ScoresBoons() || slot.BoonChance <= 0 || Active(GatherAction.Gift1) || Active(GatherAction.Gift2)) return;
        if (Settings.BoonSeen.GetValueOrDefault(mission.Id) == slot.BoonChance) return;
        Settings.BoonSeen[mission.Id] = slot.BoonChance;
        core.Config.Save();
    }

    /// <summary>A Gift's buff is on, or was given a moment ago (its status can take a moment to show).</summary>
    private bool Active(GatherAction a)
        => GatherActions.HasStatus(GatherActions.Status(a)) || usedAt.TryGetValue(a, out var at) && DateTime.UtcNow - at < TimeSpan.FromSeconds(3);

    /// <summary>Chains and boons: the mission-score planner's action for the live state, after every action.</summary>
    private void ScoreAction(GatheringWindow window, GatherSlot slot)
    {
        var p = Services.Objects.LocalPlayer!;
        var job = GameState.CurrentJob;
        var active = new HashSet<GatherAction>();
        foreach (var a in new[] { GatherAction.Gift1, GatherAction.Gift2 })
            if (Active(a)) active.Add(a);
        var onMission = mission.Action == StellarAction.GreaterReach;
        var reachLit = onMission && reachTries < 2 && GatherActions.HasStatus(GreaterReachStatus);
        var state = new ScoreNodeState
        {
            Goal = mission.WorkGoal,
            Integrity = window.Integrity,
            MaxIntegrity = window.MaxIntegrity,
            Gp = (int)p.CurrentGp,
            MaxGp = (int)p.MaxGp,
            BoonChance = Math.Max(0, slot.BoonChance),
            Chain = nodeHits,
            Eureka = GatherActions.HasStatus(GatherActions.EurekaMoment),
            GreaterReachOnMission = onMission,
            GreaterReachReady = reachLit,
            Active = active,
            Learned = GatherActions.LearnedForScore(GameState.JobLevel(job), job),
        };
        var action = MissionScorePlanner.Next(state);
        // The game lights Greater Reach up by its own chain count: trust it over ours when they differ.
        if (action != GatherAction.GreaterReach && reachLit && MissionScorePlanner.GreaterReachWorthIt(state.Integrity, state.MaxIntegrity, state.Gp, state.MaxGp))
        {
            DebugLog.Write("stellar", $"Greater Reach lit at our chain {nodeHits} (whole mission {chain}): using it");
            action = GatherAction.GreaterReach;
        }
        DebugLog.Write("stellar", $"point {target}: attempts {state.Integrity}/{state.MaxIntegrity}, GP {state.Gp}/{state.MaxGp}, boon {state.BoonChance}%, chain {nodeHits} "
                                  + $"(mission {chain}), eureka {state.Eureka}, reach lit {reachLit}, gifts [{string.Join(",", active)}], score {Game.Cosmic.Score} -> {action}");
        Status = L($"Gathering (score {Game.Cosmic.Score:N0}, {RankText()})");
        switch (action)
        {
            case GatherAction.Gather:
                window.Gather(slot.Index);
                Wait(0.5);
                return;
            case GatherAction.GreaterReach:
                // Counted until the attempts or GP show it worked (a lit status the game won't take isn't tried for ever).
                reachTries++;
                if (!DutyActions.Use(CosmicData.GreaterReach))
                {
                    DebugLog.Write("stellar", $"Greater Reach didn't go off ({DutyActions.Describe()}); gathering instead");
                    window.Gather(slot.Index);
                }
                Wait(0.8);
                return;
            default:
                if (GatherActions.Use(action, job)) usedAt[action] = DateTime.UtcNow;
                else window.Gather(slot.Index);
                Wait(0.6);
                return;
        }
    }

    /// <summary>Item counts, limited points and time attack: the yield planner, spending GP freely (every item counts).</summary>
    private void ItemAction(GatheringWindow window, GatherSlot slot)
    {
        var job = GameState.CurrentJob;
        if (mission.Mastery && mission.Action == StellarAction.GreaterReach && reachTries < 2 && GatherActions.HasStatus(GreaterReachStatus)
            && Services.Objects.LocalPlayer is { } player
            && MissionScorePlanner.GreaterReachWorthIt(window.Integrity, window.MaxIntegrity, (int)player.CurrentGp, (int)player.MaxGp))
        {
            reachTries++;
            if (DutyActions.Use(CosmicData.GreaterReach))
            {
                plan = null;
                solving = null;
                Wait(0.8);
                return;
            }
        }
        Status = mission.Goal == GatherGoal.TimeAttack ? L("Gathering against the clock") : L($"Gathering (score {Game.Cosmic.Score:N0}, {RankText()})");
        if (window.Integrity < window.MaxIntegrity && GatherActions.HasStatus(GatherActions.EurekaMoment) && GatherActions.Learned(GatherAction.Wise, GameState.JobLevel(job), job))
        {
            plan = null;
            if (GatherActions.Use(GatherAction.Wise, job)) { Wait(0.6); return; }
        }
        if (plan == null)
        {
            if (solving == null && Catalog is { } catalog)
            {
                var input = MissionScorePlanner.ForItems(NodeInput.For(slot, window, false,
                    catalog.Gather.BaseStats(StellarGathering.GatheringItemLevel(mission.Rank)), Items.IsCrystal(slot.ItemId)));
                solving = GatherSolver.SolveAsync(input);
            }
            if (solving == null) { window.Gather(slot.Index); Wait(0.5); return; }
            if (!solving.IsCompleted) { Status = L("Working out the best actions"); Wait(0.05); return; }
            var actions = solving.IsCompletedSuccessfully ? solving.Result : Array.Empty<GatherAction>();
            DebugLog.Write("stellar", $"point {target}, item {slot.ItemId}: plan [{string.Join(",", actions)}] at attempts {window.Integrity}/{window.MaxIntegrity}, GP {Services.Objects.LocalPlayer?.CurrentGp}");
            plan = actions.GetEnumerator();
            solving = null;
        }
        if (!plan.MoveNext())
        {
            // Plan used up (attempts left over after a proc): gather, and plan again next time.
            plan = null;
            window.Gather(slot.Index);
            Wait(0.5);
            return;
        }
        if (plan.Current == GatherAction.Gather)
        {
            window.Gather(slot.Index);
            Wait(0.5);
            return;
        }
        if (!GatherActions.Use(plan.Current, job)) window.Gather(slot.Index);
        Wait(0.6);
    }

    /// <summary>
    /// A collectable: the collectable rotation towards the window's top tier, with Collector's Stellar Standard (the
    /// next Brazen reaches the most) while it has charges and a single step won't reach the tier.
    /// </summary>
    private void WorkCollectable(CollectableWindow w)
    {
        var p = Services.Objects.LocalPlayer!;
        var job = GameState.CurrentJob;
        if (w.Integrity <= 0) { Wait(0.2); return; }
        var (low, mid, high) = (w.Low, w.Mid, w.High);
        if (low == 0 && mid == 0 && high == 0)
        {
            low = 1;
            mid = high = CollectableFallbackAim;
            if (!fallbackAimNoted) DebugLog.Write("stellar", $"collectable {w.ItemId} shows no tiers; aiming as high as it goes");
            fallbackAimNoted = true;
        }
        var highStandard = GatherActions.HasStatus(GatherActions.CollectorsHighStandard);
        var state = new CollectableState(w.Collectability, w.Integrity, w.MaxIntegrity, w.ScourGain, w.MeticulousGain, w.BrazenGainMax,
            low, mid, high, (int)p.CurrentGp, GameState.JobLevel(job),
            GatherActions.HasStatus(GatherActions.EurekaMoment), GatherActions.HasStatus(GatherActions.Status(GatherAction.Scrutiny)),
            highStandard, GatherActions.HasStatus(GatherActions.CollectorsStandard), 99);
        var (aim, _) = CollectableRotation.Scores(state);
        var charges = mission.Action == StellarAction.CollectorsStandard ? DutyActions.Charges(CosmicData.CollectorsStellarStandard) : 0;
        Status = L($"Collectable: {w.Collectability} of {aim} (score {Game.Cosmic.Score:N0}, {RankText()})");
        if (DateTime.UtcNow - standardAt > TimeSpan.FromSeconds(2)
            && StellarGathering.UseStellarStandard(charges, highStandard, w.Collectability, aim, w.Integrity, w.MeticulousGain, w.ScourGain))
        {
            standardAt = DateTime.UtcNow;
            var used = DutyActions.Use(CosmicData.CollectorsStellarStandard);
            DebugLog.Write("stellar", $"Collector's Stellar Standard at {w.Collectability} of {aim} ({charges} charges): {(used ? "used" : "didn't go off, " + DutyActions.Describe())}");
            if (used) { Wait(0.8); return; }
        }
        var next = CollectableRotation.Next(state, GatherActions.ForCollectables(job), collectableFull);
        DebugLog.Write("stellar", $"collectable {w.ItemId}: {w.Collectability} (tiers {low}/{mid}/{high}), attempts {w.Integrity}/{w.MaxIntegrity}, GP {p.CurrentGp}, "
                                  + $"high standard {highStandard}, score {Game.Cosmic.Score} -> {next}");
        if (!GatherActions.Use(next, job)) GatherActions.Use(GatherAction.Collect, job);
        Wait(0.6);
    }

    private string RankText() => mission.Mastery ? L($"mastery stage {mission.MasteryStage(Game.Cosmic.Score) + 1} of 3")
        : Game.Cosmic.Rank == Tier.None ? L("no medal yet") : Game.Cosmic.Rank.Word();

    // ------------------------------------------------------------------ ending

    /// <summary>Closes the gathering windows (waiting out an action under way), then ends with <paramref name="result"/>.</summary>
    private void StartLeaving(StellarResult result, string why)
    {
        var live = StellarPlayer.Read();
        if (session.SamePlace(live) && (live.Mission == 0 || live.Mission == session.Mission)) reduction?.Close();
        StopTravel();
        pending = result;
        pendingReason = why;
        gathering.Departure ??= new GatheringDeparture(DateTimeOffset.UtcNow, gathering.Opening);
        step = Step.Leave;
        Status = result == StellarResult.Report ? L("Leaving the gathering point to report") : L("Leaving the gathering point");
        Leave();
    }

    private void Leave()
    {
        var action = CloseNode();
        if (action == LeaveGathering.NeedsReview)
        {
            Failure = GatheringDeparture.ManualClose;
            Finish(StellarResult.Interrupted, Failure);
            return;
        }
        if (action == LeaveGathering.Done) Finish(pending, pendingReason);
    }

    private LeaveGathering CloseNode()
    {
        var action = LeaveGathering.Done;
        if (gathering.Departure != null && session.SamePlace(StellarPlayer.Read()))
        {
            var now = DateTimeOffset.UtcNow;
            action = Services.Condition[ConditionFlag.Casting] ? gathering.Departure.Next(now, false, false, false, false, null, readable: false) : Gatherer.LeaveNode(gathering.Departure, now);
        }
        if (action is LeaveGathering.Done or LeaveGathering.NeedsReview) { gathering.Departure = null; gathering.Opening = new(); }
        return action;
    }

    private void Fail(string why)
    {
        if (Game.Cosmic.ActiveMission == mission.Id && Game.Cosmic.CurrentPlanet == mission.Planet) reduction?.Close();
        Failure = why;
        DebugLog.Write("stellar", "failed: " + why);
        if (Game.Cosmic.GatheringWindowOpen || Services.Condition[ConditionFlag.Gathering]) { StartLeaving(StellarResult.Failed, why); return; }
        Finish(StellarResult.Failed, why);
    }

    private void Finish(StellarResult result, string why)
    {
        StopTravel();
        Outcome = result;
        Reason = why;
        step = Step.Done;
        Status = result switch { StellarResult.Report => L("Reporting"), StellarResult.Abandon => L("Giving the mission up"), _ => why };
    }

    private void Wait(double seconds) => waitUntil = DateTime.UtcNow.AddSeconds(seconds);
}
