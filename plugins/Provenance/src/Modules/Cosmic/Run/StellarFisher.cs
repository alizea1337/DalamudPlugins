using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Game.Fishing;
using Provenance.Core.Logic.Fishing;
using Provenance.Modules.Cosmic.Data;
using Provenance.Modules.Cosmic.Game;
using Provenance.Modules.Cosmic.Logic;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Cosmic.Run;

/// <summary>
/// A fisher's own stellar mission, from taking it to the moment it's reported or given up: to the mission's fishing hole,
/// onto one of its shipped places to stand (the one that worked last time first, else the nearest), facing the water,
/// and the plugin's angler in mission mode (<see cref="FisherMissions.Plan"/>: the fish that count, the mission's bait,
/// Collect, Stellar Hookset, Multihook) with a tally of what was caught across every session (<see cref="FisherTally"/>).
/// Wary fish, a hole that's done for a while or a place the line can't be cast from move it to another stand, a few times
/// at most. It stops by the agreed rules (<see cref="StellarGathering.Decide"/>), lands what's on the line and stows the
/// rod, and says whether to report or abandon; <see cref="CosmicRun"/> does that. Every wait is bounded. Ticked on the
/// framework thread; game objects are looked up fresh each tick.
/// </summary>
internal sealed unsafe class StellarFisher : IStellarWorker
{
    private enum Step { Idle, Starting, Resuming, Choose, Travel, Land, Face, CastCheck, Jiggle, Fishing, AwaitMedal, Leave, Interrupted, Done }
    private enum Stowing { Waiting, Done, TakenOver, NeedsReview }

    private const uint LandOrDismount = 23;
    /// <summary>A score change this soon after a catch is logged as that catch's.</summary>
    private const double CatchScoreSeconds = 60;
    /// <summary>
    /// Fish in by the tally wait this long for the game's medal (it comes a moment after the catch): then a kind that isn't
    /// timed ends by the stop rules, and a time attack still without a medal is a miscount.
    /// </summary>
    private const double MedalWaitSeconds = 8;
    /// <summary>The rod comes in at once (a bite is let go) once the mission has fewer seconds left than this while winding down.</summary>
    private const double LastSeconds = 10;
    /// <summary>The longest the rod gets to come in and be stowed before the mission ends anyway.</summary>
    private const double WindDownSeconds = 35;

    private readonly CoreContext core;
    private readonly Action<string, bool> log;
    private readonly Angler rod;
    private readonly StellarFishingSession fishingSession = new();
    private FishingGearOwnership gear => fishingSession.Gear;
    private StellarSession session => fishingSession.Mission;
    private bool initialised;
    private CosmicReadWait readWait = new();
    private readonly Travel travel = new();

    private Step step = Step.Idle;
    private DateTime waitUntil;
    private DateTime deadline;

    private CosmicMission mission = null!;
    private FisherPlan? plan;
    private FisherTally? tally;
    private FishingSpotInfo? spot;
    private FishingArea? area;
    private DateTime takenAt;
    private bool takenExact;
    private string timeSource = "";

    /// <summary>The stand being used (index into the area's stands), the ones that didn't work this mission, and moves made.</summary>
    private int stand = -1;
    private readonly HashSet<int> failedStands = new();
    private int moves;
    private int restarts;
    /// <summary>After wary fish: where they turned wary (the next stand is far enough from there).</summary>
    private Vector3? waryFrom;
    private bool standRemembered;
    private int landPresses;
    private int walks;
    private int faceTries;
    private int jiggles;
    private DateTime walkUntil;
    private DateTime? combatSince;

    // Fishing.
    private bool subscribed;
    private int sessions;
    private readonly List<string> signals = new();
    private bool baitOut;
    private bool nothingLeft;
    /// <summary>Since when every fish is in by the tally (null: not all in).</summary>
    private DateTime? fishInSince;
    /// <summary>The medal showed while the tally was still short (logged once).</summary>
    private bool shortNoted;
    /// <summary>Winding down with the bite let go (time nearly up).</summary>
    private bool hurried;
    private uint lastScore;
    private string lastCatch = "";
    private DateTime lastCatchAt;
    private uint scoreAtCatch;
    private int catches;

    // Ending.
    private StellarResult pending;
    private string pendingReason = "";
    private bool requestRodStop;
    private DateTime windDownUntil;

    public StellarFisher(CoreContext core, Action<string, bool> log, Angler angler)
    {
        this.core = core;
        this.log = log;
        rod = angler;
    }

    public string Status { get; private set; } = "";
    public string? Failure { get; private set; }
    public StellarResult Outcome { get; private set; }
    public string Reason { get; private set; } = "";
    public bool Finished => step == Step.Done;
    public bool ReelingIn => fishingSession.WindingDown;
    public string Progress => tally is { } t ? $"{t.Describe()}, {sessions} sessions, {moves} stand moves" : "";

    private CosmicSettings Settings => core.Config.Cosmic;
    private GatherData? Gather => core.Plans.Catalog?.Gather;
    private bool OurRod => rod.Active && rod.BelongsTo(gear);
    private bool InMission => session.Active(StellarPlayer.Read());
    private void ObserveGear() => gear.Observe(DateTime.UtcNow, rod.RodOut, false, Services.Condition[ConditionFlag.Gathering]);

    public void Begin(CosmicMission m, DateTime taken, bool exact, ulong character)
    {
        mission = m;
        fishingSession.Begin(new(character, m.Planet.Territory(), m.Id, m.ClassJob), DetachRod);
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
        failedStands.Clear();
        signals.Clear();
        stand = -1;
        moves = restarts = sessions = catches = 0;
        waryFrom = null;
        standRemembered = false;
        baitOut = nothingLeft = false;
        fishInSince = null;
        shortNoted = hurried = false;
        lastCatch = "";
        lastScore = Game.Cosmic.Score;
        tally = new FisherTally(m);
        var gather = Gather;
        plan = gather != null ? FisherMissions.Plan(m, gather.Fish) : null;
        spot = gather?.Spot(m.FishingSpot);
        area = m.MapMarker == 0 ? null : CosmicRoutes.Table.FishingAt(m.MapMarker);
        var left = SecondsLeft();
        DebugLog.Write("stellar", $"fisher mission {m.Id} {m.Label}: goal {m.Goal} (text {m.Objective?.Text}), marker {m.MapMarker}, hole {m.FishingSpot} ({(spot != null ? "known" : "not in the fish data")}), "
                                  + $"bronze/silver/gold {m.Bronze}/{m.Silver}/{m.Gold}, variety {m.FishVariety}, count {m.FishCount}, targets [{string.Join(", ", m.Targets.Select(t => $"{t.ItemId}x{t.Count}"))}], "
                                  + $"scored [{string.Join(",", m.ScoredItems)}], counting [{string.Join(",", plan?.Counting ?? Array.Empty<uint>())}], known [{string.Join(",", plan?.Known.Select(f => f.ItemId) ?? Array.Empty<uint>())}], "
                                  + $"catch: {plan?.Catch.Describe() ?? "no fish data"}, bait [{BaitText()}], "
                                  + $"stands {area?.Stands.Count ?? 0}, remembered {(Remembered() is { } r ? $"{r.X:0.0},{r.Y:0.0},{r.Z:0.0}" : "none")}, action {m.Objective?.Action} x{m.Objective?.ActionCharges}, "
                                  + $"time left {left?.ToString("0") ?? "?"} s ({timeSource}), score {lastScore}, rank {Game.Cosmic.Rank}, duty actions: {DutyActions.Describe()}, carried on {!exact}");
        if (!exact) DebugLog.Write("stellar", "carried on: the tally counts from now (a time attack takes the game's medal for its fish being in)");
        step = Step.Choose;
        Status = L("Starting the mission");
        // Nothing to fish with or at: stop with the reason rather than guess.
        if (gather == null || plan == null) { Fail(L("The fish data isn't read yet.")); return; }
        if (m.FishingSpot == 0) { Fail(L("Its fishing hole couldn't be told from the game data.")); return; }
        if (FisherMissions.SkipReason(plan, spot != null, area != null) is { } why) Fail(why + ".");
    }

    public void Resume(CosmicMission m, DateTime taken, bool exact, ulong character)
    {
        if (!initialised || mission?.Id != m.Id || Finished || tally == null) { Begin(m, taken, exact, character); return; }
        readWait = new();
        step = Step.Resuming;
        Status = L("Waiting for the mission to load");
    }

    private void ResumeReady()
    {
        var m = mission;
        travel.Cancel();
        Navigator.Stop();
        restarts = 0;
        DebugLog.Write("stellar", $"resumed fisher mission {m.Id}: {tally!.Describe()}, stand {stand}, moves {moves}, score {Game.Cosmic.Score}");
        step = Step.Choose;
        Status = L("Carrying on with the mission");
    }

    public void Cancel()
    {
        travel.Cancel();
        Navigator.Stop();
        if (!gear.Foreign && (OurRod || gear.MayRelease(FishingGear.Rod)))
        {
            if (!fishingSession.WindingDown)
            {
                windDownUntil = DateTime.UtcNow.AddSeconds(WindDownSeconds);
                requestRodStop = true;
            }
            fishingSession.WindingDown = true;
        }
        else Release();
        if (!Finished) step = Step.Idle;
    }

    public void WindDown()
    {
        if (!fishingSession.WindingDown || !Services.Framework.IsInFrameworkUpdateThread) return;
        var live = StellarPlayer.Read();
        if (requestRodStop)
        {
            requestRodStop = false;
            if (!session.Active(live)) windDownUntil = DateTime.UtcNow.AddSeconds(10);
            else if (OurRod) rod.RequestStop();
        }
        if (!session.Active(live)) { StowAfterChange(live, windDownUntil); return; }
        ObserveGear();
        if (gear.Foreign || rod.Active && !OurRod) { Release(); return; }
        if (OurRod && DateTime.UtcNow < windDownUntil) { rod.Tick(); return; }
        if (OurRod)
        {
            DebugLog.Write("stellar", $"the rod didn't come in within {WindDownSeconds:0} s of stopping; stowing it");
            rod.Stop(now: true);
        }
        if (gear.MayRelease(FishingGear.Rod) && rod.RodOut && DateTime.UtcNow < windDownUntil.AddSeconds(5))
        {
            if (!Scene.Busy && DateTime.UtcNow >= waitUntil) { RodGame.Use(FishingIds.Quit); Wait(1); }
            return;
        }
        Release();
    }

    // Keep the angler listening for a manual cast until its own rod is down. Its mission plan must never run here.
    private Stowing StowAfterChange(StellarSession live, DateTime until)
    {
        var now = DateTime.UtcNow;
        if (!session.SamePlace(live) || live.Job != FishAccess.Fisher) { Release(); return Stowing.Done; }
        ObserveGear();
        if (gear.Foreign || rod.Active && !OurRod) { Release(); return Stowing.TakenOver; }
        if (!gear.MayRelease(FishingGear.Rod)) { Release(); return Stowing.Done; }
        if (now >= until)
        {
            var stillOut = rod.RodOut;
            Release();
            if (stillOut) log(L("The rod is still out. Put it away before starting another run."), true);
            return stillOut ? Stowing.NeedsReview : Stowing.Done;
        }
        if (now < waitUntil || Scene.Busy || Services.Condition[ConditionFlag.OccupiedInCutSceneEvent] ||
            Services.Condition[ConditionFlag.WatchingCutscene] || Services.Condition[ConditionFlag.WatchingCutscene78]) return Stowing.Waiting;
        var state = RodGame.Read().State;
        if (OurRod && state == FishingState.ConfirmingCollectable && Angler.CollectablePrompt() == true && Interact.Yes())
        {
            Wait(0.7);
            return Stowing.Waiting;
        }
        var action = session.StowRod(live, gear, rod.Active && !OurRod, RodGame.Phase(state));
        if (action != 0 && RodGame.Ready(action)) { RodGame.Use(action); Wait(0.7); }
        return Stowing.Waiting;
    }

    /// <summary>Lets go of the angler at once (the plugin unloading): the rod is told to stop and nothing listens any more.</summary>
    public void Release() => fishingSession.Release(DetachRod);

    private void DetachRod()
    {
        if (OurRod) rod.Stop(now: true);
        requestRodStop = false;
        Unsubscribe();
    }

    public IEnumerable<string> Describe()
    {
        if (step == Step.Idle && mission == null) yield break;
        // Over, and another mission (or none) under way now: nothing of this one is current any more.
        if (step == Step.Done && Game.Cosmic.ActiveMission != mission?.Id) yield break;
        var stands = area?.Stands.Count ?? 0;
        yield return $"fisher mission: step {step}, {mission?.Id} goal {mission?.Goal}, {tally?.Describe() ?? "no tally"} (left {(tally?.Left is { } l && l != int.MaxValue ? l.ToString() : "-")}), "
                     + $"bait [{BaitText()}], stand {stand} of {stands} (moves {moves}, failed [{string.Join(",", failedStands)}]), sessions {sessions}, catches {catches}, "
                     + $"signals [{string.Join(",", signals.TakeLast(8))}], time left {SecondsLeft()?.ToString("0") ?? "?"} s ({timeSource}), score {Game.Cosmic.Score}, rank {Game.Cosmic.Rank}, "
                     + $"angler {(rod.Active ? "fishing" : "idle")} {rod.Status}, outcome {Outcome} {Reason}";
    }

    /// <summary>"45947 x5 (have 3), 45948 x999 (have 12)": the mission's bait, what it hands out and what's at hand.</summary>
    private string BaitText()
        => mission == null ? "" : string.Join(", ", mission.Baits.Select(b => $"{b.ItemId} x{(b.Unlimited ? "unlimited" : b.Count.ToString())} (have {Have(b.ItemId)})"));

    private int Have(uint item) => mission.Baits.Count > 0 ? GameState.PouchCount(item) : GameState.BagCount(item);

    private Vector3? Remembered()
        => mission != null && Settings.MarkerStands.TryGetValue(mission.MapMarker, out var p) && p is { Length: 3 } ? new Vector3(p[0], p[1], p[2]) : null;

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
        // A stopped session still reeling in (after a pause): let it finish before anything else.
        var observation = StellarPlayer.Observe(session, readWait, out var live);
        if (observation == StellarObservation.Wait) return;
        if (step is Step.Starting or Step.Resuming && observation != StellarObservation.Active)
        {
            Failure = observation == StellarObservation.Unavailable ? L("The mission data could not be read in time.") : L("The active mission or class changed.");
            Finish(observation == StellarObservation.Expired ? StellarResult.Failed : StellarResult.Interrupted, Failure);
            return;
        }
        if (step == Step.Interrupted || observation != StellarObservation.Active)
        {
            if (step != Step.Interrupted)
            {
                Unsubscribe();
                travel.Cancel();
                Navigator.Stop();
                Failure = observation == StellarObservation.Unavailable ? L("The mission data could not be read in time.") : L("The active fishing mission or class changed.");
                Status = L("Putting the rod away");
                waitUntil = default;
                deadline = DateTime.UtcNow.AddSeconds(10);
                step = Step.Interrupted;
            }
            var stowing = StowAfterChange(live, deadline);
            if (stowing == Stowing.TakenOver) Finish(StellarResult.Interrupted, L("Another fishing or gathering interaction is in progress."));
            else if (stowing == Stowing.NeedsReview) Finish(StellarResult.Interrupted, L("Put the rod away before starting another run."));
            else if (stowing == Stowing.Done) Finish(session.Expired(live) ? StellarResult.Failed : StellarResult.Interrupted, Failure!);
            return;
        }
        ObserveGear();
        if (gear.Foreign || rod.Active && !OurRod)
        {
            Release();
            Failure = L("Another fishing or gathering interaction is in progress.");
            Finish(CosmicGatherFailure.ForeignRod.StellarOutcome(), Failure);
            return;
        }
        if (step == Step.Starting) { StartReady(); return; }
        if (step == Step.Resuming) { ResumeReady(); return; }
        if (fishingSession.WindingDown) { WindDown(); return; }
        if (step == Step.Leave) { Leave(); return; }
        if (step == Step.Fishing && OurRod) rod.Tick();
        if (DateTime.UtcNow < waitUntil) return;
        var me = Services.Objects.LocalPlayer;
        if (me == null || Services.Condition[ConditionFlag.BetweenAreas]) return;
        if (Game.Cosmic.Failed) { Fail(L("The mission failed.")); return; }
        NoteScore();
        var fishIn = FishIn;
        if (!fishIn) fishInSince = null;
        else fishInSince ??= DateTime.UtcNow;
        var medalWaitOver = fishInSince is { } since && (DateTime.UtcNow - since).TotalSeconds > MedalWaitSeconds;
        var (verdict, why) = StellarGathering.Decide(new StellarState
        {
            Goal = mission.Goal,
            MasteryStage = mission.MasteryStage(Game.Cosmic.Score),
            Rank = Game.Cosmic.Rank,
            SecondsLeft = SecondsLeft(),
            FishIn = fishIn,
            BaitOut = baitOut,
            NothingLeft = nothingLeft,
            MedalWaitOver = medalWaitOver,
        });
        if (verdict != StellarVerdict.KeepGathering)
        {
            // A time attack's medal with the tally short: the tally missed a fish the game counted (logged to learn from).
            if (mission.Goal.ScoresTime() && Game.Cosmic.Rank >= Tier.Bronze && !fishIn && !shortNoted)
            {
                shortNoted = true;
                DebugLog.Write("stellar", $"the medal is up but the tally is short: {tally?.Describe()} (left {tally?.Left}), counting [{string.Join(",", plan?.Counting ?? Array.Empty<uint>())}]");
            }
            DebugLog.Write("stellar", $"stop: {verdict}, {why}; {tally?.Describe()}, score {Game.Cosmic.Score}, rank {Game.Cosmic.Rank}, bait [{BaitText()}], "
                                      + $"time left {SecondsLeft()?.ToString("0") ?? "?"} s ({timeSource})");
            // With the time nearly up the bite on the line is let go: the report can't wait for it.
            var hurry = SecondsLeft() is { } left && left <= StellarGathering.ReportMargin(mission.Goal);
            StartLeaving(verdict == StellarVerdict.Report ? StellarResult.Report : StellarResult.Abandon, why, hurry);
            return;
        }
        // Every fish of a time attack in by the tally, and still no medal after the wait: the tally counted something the game didn't.
        if (mission.Goal.ScoresTime() && medalWaitOver)
        {
            Fail(L("Every fish the mission asks for is caught by Provenance's count, but the game doesn't count them all."));
            return;
        }

        switch (step)
        {
            case Step.Choose: Choose(me); return;
            case Step.Travel: TravelTick(); return;
            case Step.Land: LandTick(me); return;
            case Step.Face: FaceTick(me); return;
            case Step.CastCheck: CastCheckTick(me); return;
            case Step.Jiggle: JiggleTick(); return;
            case Step.Fishing: FishingTick(); return;
            case Step.AwaitMedal: AwaitMedal(); return;
        }
    }

    /// <summary>Every fish the mission asks for is in by the tally (never on the kinds that go on until the stop rules end them).</summary>
    private bool FishIn => tally is { Left: 0 };

    // ------------------------------------------------------------------ getting to a place to stand

    private FishingStand Stand => area!.Stands[stand];

    private void Choose(IGameObject me)
    {
        if (OurRod) { rod.Tick(); Wait(0.2); return; }
        var stands = area!.Stands;
        var next = FisherStands.Choose(stands, me.Position, failedStands, Remembered(), waryFrom);
        waryFrom = null;
        if (next < 0)
        {
            // Every stand failed this round: give them another go while moves are left.
            if (moves >= FisherStands.MaxMoves || failedStands.Count == 0) { Fail(L("None of the places to stand at the mission's fishing hole worked.")); return; }
            DebugLog.Write("stellar", $"every stand failed once ({failedStands.Count}); trying them again");
            failedStands.Clear();
            next = FisherStands.Choose(stands, me.Position, failedStands, Remembered());
            if (next < 0) { Fail(L("None of the places to stand at the mission's fishing hole worked.")); return; }
        }
        stand = next;
        restarts = 0;
        var s = Stand;
        DebugLog.Write("stellar", $"stand {stand} of {stands.Count} at {s.Position.X:0.0},{s.Position.Y:0.0},{s.Position.Z:0.0}, facing {FisherStands.Facing(s):0.00}; "
                                  + $"{Vector3.Distance(me.Position, s.Position):0} yalms away, moves {moves}, failed [{string.Join(",", failedStands)}]");
        var target = s.Position;
        travel.GoTo(L("the mission's fishing hole"), mission.Planet.Territory(), new Vector2(target.X, target.Z), SpotStands.StandRange, () => target);
        step = Step.Travel;
        Status = L("Going to the mission's fishing hole");
    }

    private void TravelTick()
    {
        travel.Tick();
        Status = travel.Status.Length > 0 ? travel.Status : L("Going to the mission's fishing hole");
        if (travel.Current == Travel.State.Failed)
        {
            StandFailed(L($"Couldn't get to a place to stand: {travel.Failure}"));
            return;
        }
        if (travel.Current != Travel.State.Arrived) return;
        landPresses = walks = faceTries = jiggles = 0;
        combatSince = null;
        step = Step.Land;
    }

    /// <summary>This stand doesn't work (no way there, no landing, no cast): note it and take another, a few times at most.</summary>
    private void StandFailed(string why)
    {
        travel.Cancel();
        Navigator.Stop();
        DebugLog.Write("stellar", $"stand {stand} failed: {why}");
        if (stand >= 0) failedStands.Add(stand);
        if (++moves > FisherStands.MaxMoves) { Fail(L($"Couldn't fish at the mission's places to stand: {why.TrimEnd('.')}.")); return; }
        log(L($"{why.TrimEnd('.')}. Trying another place to stand."), false);
        step = Step.Choose;
        Wait(0.5);
    }

    /// <summary>Off the mount, onto the stand itself (a landing can slide off it), not in the water.</summary>
    private void LandTick(IGameObject me)
    {
        var c = Services.Condition;
        if (c[ConditionFlag.InFlight] || c[ConditionFlag.Mounted])
        {
            if (++landPresses > 8) { StandFailed(L("Couldn't get off the mount at a place to stand")); return; }
            Status = c[ConditionFlag.InFlight] ? L("Landing") : L("Getting off the mount");
            var am = ActionManager.Instance();
            if (am != null) am->UseAction(ActionType.GeneralAction, LandOrDismount);
            Wait(1.2);
            return;
        }
        if (!SpotStands.At(me.Position, Stand.Position))
        {
            if (Navigator.Moving(walkUntil)) { Status = L("Walking onto the place to stand"); return; }
            Navigator.Stop();
            if (++walks > 3) { StandFailed(L("Couldn't step onto a place to stand")); return; }
            Status = L("Walking onto the place to stand");
            Navigator.MoveTo(Stand.Position, false, mayMount: false);
            walkUntil = DateTime.UtcNow.AddSeconds(10);
            Wait(0.5);
            return;
        }
        Navigator.Stop();
        if (c[ConditionFlag.Swimming] || c[ConditionFlag.Diving]) { StandFailed(L("A place to stand is in the water")); return; }
        faceTries = 0;
        step = Step.Face;
    }

    /// <summary>Turns to the stand's point to face (client side, as the order run's fishing does), then lets it settle a second.</summary>
    private void FaceTick(IGameObject me)
    {
        var facing = FisherStands.Facing(Stand);
        if (SpotStands.Faces(me.Rotation, facing) || ++faceTries > 5)
        {
            if (faceTries > 5) DebugLog.Write("stellar", $"facing stayed at {me.Rotation:0.00} instead of {facing:0.00}");
            Status = L("Checking the cast");
            deadline = DateTime.UtcNow.AddSeconds(4);
            step = Step.CastCheck;
            Wait(1);
            return;
        }
        Status = L("Facing the water");
        ((GameObjectStruct*)me.Address)->SetRotation(facing);
        Wait(0.2);
    }

    /// <summary>
    /// The line can be cast from here: fish. Otherwise a moment, then a yalm forward (onto the mesh) twice, then the next
    /// stand. A fight is waited out, for a minute at most.
    /// </summary>
    private void CastCheckTick(IGameObject me)
    {
        var c = Services.Condition;
        if (c[ConditionFlag.InCombat])
        {
            combatSince ??= DateTime.UtcNow;
            if ((DateTime.UtcNow - combatSince.Value).TotalSeconds > 60) { Fail(L("A fight kept the character from fishing for a minute.")); return; }
            Status = L("In combat; fishing after the fight");
            Wait(1);
            return;
        }
        combatSince = null;
        if (c[ConditionFlag.InFlight] || c[ConditionFlag.Mounted]) { landPresses = walks = 0; step = Step.Land; return; }
        if (GameState.CurrentJob != FishAccess.Fisher) { Fail(L("The character isn't a Fisher any more.")); return; }
        RefreshMasteryBait();
        if (FisherMissions.BaitLeft(plan!.Catch, Have) <= 0)
        {
            DebugLog.Write("stellar", $"no mission bait at hand before casting: [{BaitText()}]");
            if (FisherMissions.HasLimitedBait(mission)) { baitOut = true; return; }
            Fail(L("The mission's bait is unavailable."));
            return;
        }
        if (Angler.CanCastHere()) { StartSession(); return; }
        if (DateTime.UtcNow < deadline) { Status = L("Checking the cast"); Wait(0.3); return; }
        if (jiggles >= 2) { StandFailed(L("The line can't be cast from a place to stand")); return; }
        jiggles++;
        if (Navigator.NearestPoint(SpotStands.Ahead(me.Position, me.Rotation), 0.5f, 1f) is not { } ahead) { deadline = DateTime.UtcNow.AddSeconds(2); return; }
        Status = L("Stepping forward to cast");
        Navigator.MoveTo(ahead, false, mayMount: false);
        walkUntil = DateTime.UtcNow.AddSeconds(4);
        step = Step.Jiggle;
        Wait(0.3);
    }

    private void JiggleTick()
    {
        if (Navigator.Moving(walkUntil)) return;
        Navigator.Stop();
        faceTries = 0;
        step = Step.Face;
    }

    // ------------------------------------------------------------------ fishing

    private void RefreshMasteryBait()
    {
        if (mission.Mastery && Gather is { } data)
            plan = FisherMissions.Plan(mission, data.Fish, Have);
    }

    private void StartSession()
    {
        var gather = Gather!;
        Subscribe();
        var fishing = core.Config.Fishing;
        rod.Begin(AnglerJob.ForMission(plan!.Catch, spot!, gather.Fish, () => tally!.Left, tally!.Counts, fishing.UseBuffs, fishing.UseCordials, gather.FishAt(spot!.Id)) with { Ownership = gear });
        sessions++;
        DebugLog.Write("stellar", $"session {sessions} at stand {stand}: {plan.Catch.Describe()}, {tally.Describe()}, left {(tally.Left == int.MaxValue ? "until the stop rules" : tally.Left.ToString())}, "
                                  + $"bait [{BaitText()}], buffs {fishing.UseBuffs}, cordials {fishing.UseCordials}, routes [{string.Join(", ", rod.Plan?.TargetRoutes.Select(r => $"{r.Fish.ItemId} on {r.Bait}") ?? Array.Empty<string>())}], "
                                  + $"duty actions: {DutyActions.Describe()}");
        if (!rod.Active)
        {
            Fail(rod.Failure ?? L("Fishing didn't start."));
            return;
        }
        step = Step.Fishing;
        Status = L("Fishing");
    }

    private void FishingTick()
    {
        Status = L($"Fishing ({tally!.Describe()}, score {Game.Cosmic.Score:N0}, {RankText()})");
        if (rod.Active) return;
        var signal = rod.Signal;
        if (signal == AnglerSignal.NoBait) RefreshMasteryBait();
        signals.Add(signal.ToString());
        var (next, why) = FisherStands.AfterSession(ToEnd(signal), tally.Left, FisherMissions.BaitLeft(plan!.Catch, Have),
            FisherMissions.HasLimitedBait(mission), moves, restarts, rod.Failure);
        DebugLog.Write("stellar", $"session {sessions} over: {signal} after {rod.Casts} casts{(rod.Failure != null ? $" ({rod.Failure})" : "")}; {tally.Describe()}, bait [{BaitText()}], "
                                  + $"score {Game.Cosmic.Score}, rank {Game.Cosmic.Rank} -> {next} ({why})");
        switch (next)
        {
            case FisherNext.Fish:
                restarts++;
                deadline = DateTime.UtcNow.AddSeconds(4);
                step = Step.CastCheck;
                Wait(1);
                return;
            case FisherNext.NextStand:
                moves++;
                if (signal == AnglerSignal.Wary) waryFrom = Stand.Position;
                else failedStands.Add(stand);
                log(L($"{Capital(why)}; moving to another place to stand."), false);
                step = Step.Choose;
                Wait(1);
                return;
            case FisherNext.BaitOut:
                baitOut = true;
                return;
            case FisherNext.NothingLeft:
                nothingLeft = true;
                return;
            case FisherNext.FishIn:
                fishInSince ??= DateTime.UtcNow;
                step = Step.AwaitMedal;
                Status = L("Waiting for the mission to count the fish");
                return;
            default:
                Fail(why.TrimEnd('.') + ".");
                return;
        }
    }

    /// <summary>
    /// The session ended with every fish in by the tally: the stop rules end the mission once the game's medal shows, or
    /// after the wait for it (<see cref="Tick"/>). Should neither happen (the tally changed), it fishes on.
    /// </summary>
    private void AwaitMedal()
    {
        if (fishInSince is { } at && (DateTime.UtcNow - at).TotalSeconds <= MedalWaitSeconds + 5) { Wait(0.3); return; }
        DebugLog.Write("stellar", $"waited for the medal without the stop rules ending it ({tally?.Describe()}, rank {Game.Cosmic.Rank}); fishing on");
        deadline = DateTime.UtcNow.AddSeconds(4);
        step = Step.CastCheck;
    }

    private static CatchEnd ToEnd(AnglerSignal signal) => signal switch
    {
        AnglerSignal.Done => CatchEnd.Done,
        AnglerSignal.Wary => CatchEnd.Wary,
        AnglerSignal.Amiss => CatchEnd.Amiss,
        AnglerSignal.NoBait => CatchEnd.NoBait,
        AnglerSignal.CantCast => CatchEnd.CantCast,
        AnglerSignal.WindowClosed => CatchEnd.WindowClosed,
        AnglerSignal.NoTargets => CatchEnd.NoTargets,
        _ => CatchEnd.Stopped,
    };

    private void Subscribe()
    {
        if (subscribed) return;
        rod.Caught += OnCaught;
        subscribed = true;
    }

    private void Unsubscribe()
    {
        if (!subscribed) return;
        rod.Caught -= OnCaught;
        subscribed = false;
    }

    /// <summary>A fish landed: into the tally, into the debug log (size, stars, collectable, the score at the catch), and the stand remembered.</summary>
    private void OnCaught(FishCatch c)
    {
        if (tally == null || mission == null || !InMission || !OurRod) return;
        var counted = tally.Add(c.ItemId, c.Amount, c.Collectable);
        catches++;
        if (FisherMissions.CountsHole(mission) && mission.AreaFish.Count > 0 && !mission.AreaFish.Contains(c.ItemId))
            DebugLog.Write("stellar", $"landed {c.ItemId}, which isn't one of hole {mission.FishingSpot}'s fish [{string.Join(",", mission.AreaFish)}]: the hole may be the wrong one");
        var score = Game.Cosmic.Score;
        lastCatch = $"{c.ItemId} x{c.Amount}";
        lastCatchAt = DateTime.UtcNow;
        scoreAtCatch = score;
        DebugLog.Write("stellar", $"catch {c.ItemId} x{c.Amount}: size {c.Size}, stars {c.Stars}, collectable {c.Collectable}, large {c.Large}, counts {counted}; "
                                  + $"{tally.Describe()} (left {(tally.Left == int.MaxValue ? "-" : tally.Left.ToString())}), score {score} (was {lastScore} before), rank {Game.Cosmic.Rank}, "
                                  + $"stand {stand}, bait [{BaitText()}], duty actions: {DutyActions.Describe()}");
        if (!standRemembered && stand >= 0 && area != null)
        {
            standRemembered = true;
            var p = Stand.Position;
            if (Remembered() is not { } known || Vector3.Distance(known, p) > FisherStands.SameStand)
            {
                Settings.MarkerStands[mission.MapMarker] = new[] { p.X, p.Y, p.Z };
                core.Config.Save();
            }
        }
    }

    /// <summary>Score changes in the debug log, with the catch before them (how size and collectability score is still being learned).</summary>
    private void NoteScore()
    {
        var score = Game.Cosmic.Score;
        if (score == lastScore) return;
        var after = lastCatch.Length > 0 && (DateTime.UtcNow - lastCatchAt).TotalSeconds <= CatchScoreSeconds
            ? $" after catch {lastCatch} ({(DateTime.UtcNow - lastCatchAt).TotalSeconds:0.0} s ago, {scoreAtCatch} at the catch)" : "";
        DebugLog.Write("stellar", $"score {lastScore} -> {score} (+{(long)score - lastScore}), rank {Game.Cosmic.Rank}{after}, {tally?.Describe()}");
        lastScore = score;
    }

    private string RankText() => mission.Mastery ? L($"mastery stage {mission.MasteryStage(Game.Cosmic.Score) + 1} of 3")
        : Game.Cosmic.Rank == Tier.None ? L("no medal yet") : Game.Cosmic.Rank.Word();

    private static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    // ------------------------------------------------------------------ ending

    /// <summary>Lands what's on the line (or, short of time, lets it go), reels in and stows the rod, then ends with <paramref name="result"/>.</summary>
    private void StartLeaving(StellarResult result, string why, bool hurry = false)
    {
        travel.Cancel();
        Navigator.Stop();
        pending = result;
        pendingReason = why;
        deadline = DateTime.UtcNow.AddSeconds(WindDownSeconds);
        if (OurRod)
        {
            hurried = hurry;
            if (hurry) rod.Stop();
            else rod.RequestStop();
        }
        step = Step.Leave;
        Status = result == StellarResult.Report ? L("Putting the rod away to report") : L("Putting the rod away");
        Leave();
    }

    private void Leave()
    {
        if (OurRod && !hurried && SecondsLeft() is { } left && left < LastSeconds)
        {
            DebugLog.Write("stellar", $"{left:0} seconds left while reeling in: letting the bite go");
            hurried = true;
            rod.Stop();
        }
        if (OurRod && DateTime.UtcNow < deadline) { rod.Tick(); return; }
        if (OurRod)
        {
            DebugLog.Write("stellar", $"the rod didn't come in within {WindDownSeconds:0} s; stopping it");
            rod.Stop(now: true);
        }
        if (gear.MayRelease(FishingGear.Rod) && rod.RodOut && DateTime.UtcNow < deadline.AddSeconds(5))
        {
            if (!Scene.Busy && DateTime.UtcNow >= waitUntil)
            {
                RodGame.Use(FishingIds.Quit);
                Wait(1);
            }
            return;
        }
        if (Services.Condition[ConditionFlag.Fishing]) DebugLog.Write("stellar", "the rod was still out when the mission ended");
        Finish(pending, pendingReason);
    }

    private void Fail(string why)
    {
        Failure = why;
        DebugLog.Write("stellar", "failed: " + why);
        if (OurRod || gear.MayRelease(FishingGear.Rod)) { StartLeaving(StellarResult.Failed, why); return; }
        Finish(StellarResult.Failed, why);
    }

    private void Finish(StellarResult result, string why)
    {
        // The medal can come a moment after the last catch: one there by now is reported rather than given up.
        if (result == StellarResult.Abandon && mission != null && Game.Cosmic.CanReport(mission))
        {
            DebugLog.Write("stellar", $"{Game.Cosmic.Rank} by the time the rod was in: reporting instead of giving it up");
            result = StellarResult.Report;
            why = why.Replace(L(", below bronze"), "") + (mission.Mastery ? L(", reporting the mastery score") : L($", reporting {Game.Cosmic.Rank.Word()}"));
        }
        travel.Cancel();
        Navigator.Stop();
        Unsubscribe();
        Outcome = result;
        Reason = why;
        step = Step.Done;
        DebugLog.Write("stellar", $"fisher mission {mission?.Id} ends: {result} ({why}); {tally?.Describe()}, sessions {sessions}, catches {catches}, stand moves {moves}, "
                                  + $"signals [{string.Join(",", signals)}], score {Game.Cosmic.Score}, rank {Game.Cosmic.Rank}");
        Status = result switch { StellarResult.Report => L("Reporting"), StellarResult.Abandon => L("Giving the mission up"), _ => why };
    }

    private void Wait(double seconds) => waitUntil = DateTime.UtcNow.AddSeconds(seconds);
}
