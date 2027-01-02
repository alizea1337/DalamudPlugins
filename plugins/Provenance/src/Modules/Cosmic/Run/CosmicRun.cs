using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Run;
using Provenance.Core.Logic.SavedPlaces;
using Provenance.Core.Workers;
using Provenance.Modules.Cosmic.Data;
using Provenance.Modules.Cosmic.Game;
using Provenance.Modules.Cosmic.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Cosmic.Run;

/// <summary>
/// The Cosmic Exploration loop: to the planet, then over and over: pick the class, open the mission board, take the
/// best-paying mission the class reliably golds (silver when none does), craft it (or, for a miner or botanist, gather
/// it: <see cref="StellarGatherer"/>; for a fisher, fish it: <see cref="StellarFisher"/>), report it and note what it came to. It stops at the goal or the time limit, buys the shopping list when the credits are there, and at the
/// Cosmocredit cap spends them (shopping list, then materia when that extra is on). Ticked on the framework thread.
/// </summary>
internal sealed unsafe class CosmicRun : IActivity
{
    private enum Step { Idle, Travel, Choose, SwitchJob, OpenBoard, ReadBoard, Accept, Gather, PrepareCraft, Craft, MasteryScore, Stellar, Critical, SideActivity, Report, Abandon, Buy, Fortunes, Upgrade, Home, ToPlace, Finished }

    /// <summary>For this mission the walk to a crafting place on the planet was made (or wasn't needed).</summary>
    private bool placeTried;
    /// <summary>The crafting place being walked to, and the ones the walk failed to reach this session (skipped from then on).</summary>
    private int placeGoing;
    private readonly HashSet<int> placesFailed = new();

    /// <summary>The longest the loop waits for GP before a chain or boon mission (it's taken with what's there then).</summary>
    private const int GpWaitSeconds = 120;
    /// <summary>The longest the loop waits for a mission to be clear to report or abandon (no window, no scene, not busy).</summary>
    private const int ClearWaitSeconds = 20;

    /// <summary>For the tool and score goals: missions taken in a row only to bring new ones onto a class's board, before it rests.</summary>
    private const int MaxFillers = 3;

    /// <summary>A two-class mission starts another round only with this much of its time left (gathering, then crafting).</summary>
    private const int RoundSeconds = 300;
    /// <summary>Crafts beyond the ones the objective names, at most, while the score is short of gold.</summary>
    private const int MaxExtraCrafts = 8;
    private int extraCrafts;
    private CraftMasterySession? craftMastery;
    private CosmicCraftPlan? craftPlan;
    private StellarSession craftIdentity;
    private CosmicReadWait craftReadWait = new();
    private volatile ImmutableHashSet<uint> incompleteMastery = ImmutableHashSet<uint>.Empty;
    /// <summary>Stellar Steady Hand uses the mission still has (it lends them for all its crafts together).</summary>
    private int steadyHandLeft;
    /// <summary>Material Miracle uses the mission still has, and whether any was used on it (its record notes runs with it apart).</summary>
    private int miracleLeft;
    private bool miracleUsed;

    /// <summary>At most this many rounds of a two-class mission.</summary>
    private const int MaxRounds = 2 * CosmicPlanner.TwoClassRounds;
    /// <summary>The mission's score after the last round, to see a round still adds to it.</summary>
    private uint roundScore;

    /// <summary>Keep this many Cosmocredits when buying materia at the cap.</summary>
    private const int MateriaFloor = 5000;
    /// <summary>This close to the Cosmocredit cap counts as at it: a mission would take it over.</summary>
    private const int CapMargin = 300;

    private readonly CoreContext core;
    private readonly CosmicModule module;
    private readonly Crafter crafter;
    private readonly PlanetTrip trip = new();
    private readonly BookBuyer buyer;
    private readonly FortuneDrawer fortunes;
    private readonly CosmicGatherer gatherer;
    private readonly CriticalRun critical;
    private readonly CosmicSideActivities side;
    private DateTime sideEndedAt, mechResumeSince;
    private readonly ToolUpgrade upgrade;
    private readonly StellarGatherer stellar;
    private readonly StellarFisher fisher;
    /// <summary>Before a chain or boon mission: since when the loop waits for GP, and whether it's done waiting.</summary>
    private DateTime gpWaitSince;
    private bool gpReady;
    /// <summary>Since when the loop waits for the mission to be clear to report or abandon.</summary>
    private DateTime clearWaitSince;
    /// <summary>When a finished crafting mission was first seen still under bronze at its report.</summary>
    private DateTime belowBronzeSince;
    /// <summary>The mission score when the report went out (gatherers' runs note it).</summary>
    private int reportedScore;
    /// <summary>Why the mission is being abandoned, and whether the loop ends after it (with that as the reason).</summary>
    private string abandonWhy = "";
    private bool finishAfterAbandon;
    /// <summary>The abandon is a gatherer mission's stop rule (below bronze at the end), so its record notes the run; never for the loop's own failures.</summary>
    private bool recordAbandon;
    /// <summary>The gatherer's mission stopped on the loop's own problem: what's reported isn't noted as a run.</summary>
    private bool gatherFailed;
    /// <summary>Where the time a mission has left came from last (for the debug log when it changes).</summary>
    private string timeSource = "";
    /// <summary>Per class: missions taken in a row that brought nothing the goal needs (only new ones onto the board).</summary>
    private readonly Dictionary<uint, int> fillers = new();
    /// <summary>The mission under way was taken only to bring new ones onto the board.</summary>
    private bool filler;
    /// <summary>The class's tool and score when the mission was taken, to see what it brought; and when the report's numbers are read.</summary>
    private ToolProgress? toolBefore;
    private long scoreBefore = -1;
    private DateTime measureAt;
    /// <summary>When the run started waiting for the tools' research to show.</summary>
    private DateTime researchSince;
    /// <summary>The gold count when the mission was taken (-1: unknown), so what it paid can be noted without the count's bonus.</summary>
    private int streakBefore = -1;
    /// <summary>The planet the trip under way goes to (a paused trip starts again for it).</summary>
    private Planet? tripTo;
    private Planet? afterExistingMission;
    private uint missionAtLaunch;
    private ulong runCharacter;
    private CosmicReadWait sideReadWait = new();
    /// <summary>The trip to the "After the order" place, when that's set to follow the loop too.</summary>
    private readonly Homecoming home;
    /// <summary>Where the loop was started from (for "Where it started").</summary>
    private (uint Territory, Vector3 Position)? startedFrom;
    /// <summary>What the loop finishes with once the trip home is over.</summary>
    private string? finishAfterHome;
    /// <summary>What happens once the gearset change is done (a two-class mission's next gathering round).</summary>
    private Action? afterSwitch;
    private int rounds;
    /// <summary>The loop finishes with this once the fortunes are drawn (null: it goes on).</summary>
    private string? finishAfterFortunes;
    /// <summary>Drawing failed once this run: not tried again until the next start.</summary>
    private bool fortunesBroken;
    private readonly RunLog log = new(keepRepeats: true);
    private readonly HashSet<string> saidOnce = new();
    /// <summary>The "Selected missions" goal: ticked missions found short of gold this run, and boards in a row per class without a ticked one.</summary>
    private readonly HashSet<uint> shortOfGold = new();
    private readonly Dictionary<uint, int> selectionMisses = new();
    private int boardsWithoutTicked;
    /// <summary>Clicking the Tool Mastery tab closed the board or showed something else: not tried again this run.</summary>
    private bool masteryTabBroken;
    /// <summary>Times the board closed while being read since the last choice; more than three ends the run.</summary>
    private int boardReopens;
    /// <summary>The tab each offered mission was read from, and missions off the special tabs the game wouldn't start.</summary>
    private readonly Dictionary<uint, BoardTab> offeredTab = new();
    private readonly HashSet<uint> refused = new();
    /// <summary>Crafting missions abandoned below bronze after their crafts: left out for the rest of the run (the rotation won't change).</summary>
    private readonly HashSet<uint> belowBronze = new();

    private Step step = Step.Idle;
    private DateTime waitUntil;
    private DateTime deadline;
    private int tries;
    private DateTime startedAt;
    private int creditsAtStart;
    private uint classJob;
    private int classIndex;
    /// <summary>Classes whose board had nothing worth taking since the last finished mission.</summary>
    private readonly HashSet<uint> emptyBoards = new();
    /// <summary>The board tabs this read goes through, the one being read, and whether its button was clicked.</summary>
    private IReadOnlyList<BoardTab> tabs = new[] { BoardTab.Basic };
    private int tab;
    private bool tabClicked;
    private readonly List<uint> offered = new();
    private DateTime missionStarted;
    private int creditsBefore;
    private Tier expected;
    private bool stopAfterCraft;
    private CosmicShopItem? buying;
    private List<CosmicWish> capMateria = [];
    /// <summary>The mission was already under way when the loop took it up: its time and credits aren't all known.</summary>
    private bool resumed;
    /// <summary>This loop sent the report for the mission (so the tier noted is its own).</summary>
    private bool reportSent;
    private Tier reportedTier;
    /// <summary>When the board's missions started being judged, and the latest the loop waits for them.</summary>
    private DateTime judgingSince;
    /// <summary>The mission under way was chosen for gold with the player's food and medicine (Selected missions): its crafts eat them.</summary>
    private bool eatForMission;
    /// <summary>Cosmocredits spent at the trader during this run, so what was earned still adds up.</summary>
    private int spent;
    private int creditsBeforeBuying;
    /// <summary>Times the plan was worked out again while nothing could be taken (a stuck plan ends the run after a few).</summary>
    private int replans;

    /// <param name="angler">The plugin's rod-fishing session runner, for the fisher's own missions and its half of a two-class mission.</param>
    public CosmicRun(CoreContext core, CosmicModule module, Core.Game.Fishing.Angler angler)
    {
        this.core = core;
        this.module = module;
        crafter = new Crafter(core, Log)
        {
            MissionSecondsLeft = SecondsForRecipe,
        };
        buyer = new BookBuyer(core, Log) { BeforeExchange = SavePurchase };
        fortunes = new FortuneDrawer(Log);
        gatherer = new CosmicGatherer(core, Log, angler);
        critical = new CriticalRun(core, crafter, gatherer);
        side = new CosmicSideActivities(core);
        upgrade = new ToolUpgrade(Log);
        stellar = new StellarGatherer(core, Log);
        fisher = new StellarFisher(core, Log, angler);
        home = new Homecoming(core, Log);
    }

    // ------------------------------------------------------------------ as an activity

    string IActivity.Name => "cosmic";
    string IActivity.BusyMessage => L("The Cosmic Exploration loop is going; stop it first.");
    string? IActivity.StatusLine => Status;
    void IActivity.Stop(string? reason, bool problem, bool now) => Stop(reason, problem);
    void IActivity.Note(string text) => Log(text, true);

    /// <summary>Paused from outside (the character didn't stand up): as the Pause button, with the reason in the log.</summary>
    bool IActivity.PauseFor(string reason)
    {
        if (!Working) return false;
        Pause();
        if (!Paused && !Pausing) return false;
        Log(reason, true);
        return true;
    }
    bool IActivity.Pausable => !Stopping;
    /// <summary>Resumed from outside (another plugin over IPC): as the Resume button, with the reason in the log.</summary>
    bool IActivity.ResumeFor(string reason)
    {
        if (!Paused && !Pausing) return false;
        Resume();
        if (Paused || Pausing) return false;
        Log(reason, false);
        return true;
    }
    void IActivity.Unload()
    {
        // As a problem: nothing ticks after this, so a craft under way can't be waited for.
        Stop(L("Provenance was unloaded."), problem: true);
        // Nothing listens to the angler once the plugin goes, whether or not a rod was still coming in.
        gatherer.Release();
        fisher.Release();
    }

    public bool Active => step is not (Step.Idle or Step.Finished);
    public bool ReelingIn => fisher.ReelingIn || gatherer.ReelingIn;
    /// <summary>The loop acts on its own right now (not paused).</summary>
    public bool Working => Active && !Paused;
    /// <summary>With Fisher ticked the loop fishes (AutoHook is paused for it).</summary>
    public RunWork Work => Active && Settings.Classes.Contains(FisherClass) ? RunWork.Fishing : RunWork.None;
    private const uint FisherClass = 18;
    /// <summary>Paused: nothing moves until <see cref="Resume"/>.</summary>
    public bool Paused { get; private set; }
    /// <summary>Asked to pause while crafting: it pauses once the item under way is finished.</summary>
    public bool Pausing { get; private set; }
    /// <summary>Asked to stop: it stops once the item under way is finished.</summary>
    public bool Stopping => Active && stopAfterCraft;

    /// <summary>
    /// Pauses: right away (the trip, buying, fortunes and gathering stop where they are; fishing reels in), or after the
    /// item being crafted. A mission's own time keeps running meanwhile.
    /// </summary>
    public void Pause()
    {
        // A stop on its way ends the run at the end of this craft: a pause would lose it.
        if (!Active || Paused || Pausing || stopAfterCraft) return;
        if (Crafting && crafter.Started && !crafter.Finished)
        {
            crafter.RequestPause();
            Pausing = true;
            Status = L("Pausing after this craft");
            Log(L("Pause asked for; finishing the item being crafted first."), false);
            return;
        }
        trip.Pause();
        buyer.Cancel();
        fortunes.Cancel();
        if (step == Step.Critical) critical.Pause();
        if (step == Step.SideActivity) side.Stop();
        gatherer.Cancel();
        upgrade.Cancel();
        stellar.Cancel();
        fisher.Cancel();
        if (step is Step.Home or Step.ToPlace) home.Cancel();
        Paused = true;
        Status = L("Paused");
        Log(L("Paused."), false);
    }

    /// <summary>Carries on with the step it paused in. Walking, purchases and gathering rounds start again from where the player is.</summary>
    public void Resume()
    {
        if (!Active || !(Paused || Pausing)) return;
        var was = Paused;
        Paused = Pausing = false;
        Log(L("Resumed."), false);
        if (Crafting) { crafter.Resume(); return; }
        if (!was) return;
        switch (step)
        {
            case Step.Travel:
                if ((tripTo ?? CosmicPlanner.TargetPlanet(Settings)) is { } planet) trip.Resume(planet);
                break;
            case Step.Gather:
                if (Mission is { } m) StartRound2(m);
                break;
            case Step.Stellar:
                if (Mission is { } sm) Worker(sm).Resume(sm, missionStarted, !resumed, runCharacter);
                break;
            case Step.Accept:
            case Step.Report:
            case Step.Abandon:
                // A fresh wait for the mission to be clear.
                clearWaitSince = default;
                break;
            case Step.Home:
                if (!home.Begin(core.Config.AfterOrder, startedFrom)) { var r = finishAfterHome ?? L("Done."); finishAfterHome = null; Finish(r, false); }
                break;
            case Step.ToPlace:
                placeTried = false;
                Go(Step.OpenBoard);
                break;
            case Step.Upgrade:
            case Step.SideActivity:
                Go(Step.Choose, 0.5);
                break;
            case Step.Critical:
                critical.Resume();
                break;
            case Step.Fortunes:
            case Step.Buy:
                // Worked out again from what's at hand (the cap and goal checks start buying or drawing again).
                if (finishAfterFortunes is { } reason) { finishAfterFortunes = null; FinishAfterFortunes(reason); }
                else Go(Step.Choose, 0.5);
                break;
        }
    }
    public string Status { get; private set; } = "";
    public string? Problem { get; private set; }
    public IReadOnlyList<CompactLine> Lines => log.Lines;
    public CosmicMission? Mission { get; private set; }
    public int Missions { get; private set; }
    public int Golds { get; private set; }
    public int Earned => Math.Max(0, Game.Cosmic.Credits - creditsAtStart + spent);
    public TimeSpan Elapsed => Active ? DateTime.UtcNow - startedAt : TimeSpan.Zero;
    /// <summary>A gatherer's or fisher's own mission under way (kind, score, rank, time left, points visited or the fish tally), for a bug report.</summary>
    public IEnumerable<string> DescribeGathering() => stellar.Describe().Concat(fisher.Describe());

    /// <summary>The worker for an own mission: the fisher's, or the miner's and botanist's.</summary>
    private IStellarWorker Worker(CosmicMission m) => m.IsFisherMission ? fisher : stellar;

    /// <summary>What the crafter is doing right now, for the page.</summary>
    private bool Crafting => step == Step.Craft || step == Step.Critical && critical.Crafting;
    public string CraftStatus => Crafting ? crafter.Status : "";

    private CosmicSettings Settings => core.Config.Cosmic;
    private CosmicData? Data => core.Plans.Catalog?.Cosmic();

    /// <summary>Why the loop can't start, or null when it did.</summary>
    public string? Start()
    {
        if (Active) return null;
        if (core.Activities.Blocker(this) is { } busy) return busy;
        // With Fisher ticked the loop fishes its missions: AutoHook is paused for it.
        if (OtherPlugins.StartBlocker(Settings.Classes.Contains(FisherClass) ? RunWork.Fishing : RunWork.None, lookFirst: true) is { } inTheWay) return inTheWay;
        if (!Services.ClientState.IsLoggedIn || !Services.PlayerState.IsLoaded || Services.PlayerState.ContentId == 0 || Services.Objects.LocalPlayer == null) return L("Log in first.");
        if (Navigator.CantMove is { } cantMove) return cantMove;
        if (Data is not { } data) return L("Still reading the game data.");
        if (SettlePurchase() is { } receipt) return receipt;
        if (!Settings.Classes.Any(c => c is >= 8 and <= 18)) return L("Tick at least one class to work with.");
        if (CosmicPlanner.TargetPlanet(Settings) is not { } planet)
            return L($"Cosmic Exploration isn't open yet: it starts with the quest \"{Game.Cosmic.UnlockQuestName(Planet.SinusArdorum)}\".");
        if (!Game.Cosmic.Unlocked(planet)) return L($"{planet.Name()} isn't open yet: it opens with the quest \"{Game.Cosmic.UnlockQuestName(planet)}\".");
        if (Raphael.ExecutablePath() == null && Settings.Classes.Any(c => c is >= 8 and <= 15)) return L("Provenance's crafting solver (raphael-cli.exe) is missing next to it, so missions can't be worked out. Reinstalling Provenance brings it back.");
        var existingId = Game.Cosmic.ActiveMission;
        var existingOp = Game.Cosmic.CurrentPlanet.HasValue ? MechOperation.Read() : default;
        var now = GameState.ServerTime();
        if (CosmicSideRules.PlayerOwns(existingOp, now, Settings.Has(CosmicExtra.MechOps), Settings.ApplyAsPilot))
            return L("Your current mech operation or pilot application is waiting in the game.");
        if (existingId != 0)
        {
            if (data.Mission(existingId) is not { } existing) return L("The game has an active mission whose details are unavailable.");
            if (!existing.IsCraft && !existing.IsOwnMission && !existing.Is(MissionKind.Critical))
                return L($"The active mission \"{existing.Name}\" needs to be completed by hand.");
            var enabled = existing.Is(MissionKind.Critical)
                ? Settings.Has(CosmicExtra.RedAlerts) && Settings.Has(CosmicExtra.CriticalMissions)
                : BoardProblem(existing, Ticked(existing)) == null;
            if (CosmicGoals.AdoptionProblem(existing, Settings.Classes, enabled, AdvancesGoal(existing, data)) is { } why)
                return L($"The mission \"{existing.Name}\" is already under way. {why}");
        }

        core.Config.LastLoop = "cosmic";
        log.Clear();
        saidOnce.Clear();
        critical.ResetSession();
        side.ResetSession();
        sideEndedAt = mechResumeSince = default;
        emptyBoards.Clear();
        fillers.Clear();
        shortOfGold.Clear();
        incompleteMastery = ImmutableHashSet<uint>.Empty;
        craftMastery = null;
        craftPlan = null;
        selectionMisses.Clear();
        boardsWithoutTicked = 0;
        masteryTabBroken = false;
        // A mission the last run carried on or failed at says nothing about this run's first one.
        resumed = craftFailed = gatherFailed = recordAbandon = false;
        boardReopens = 0;
        refused.Clear();
        belowBronze.Clear();
        belowBronzeSince = default;
        module.Planner.ClearRunState();
        researchSince = default;
        ResetMeasure();
        DebugLog.BeginSession("cosmic");
        DebugLog.Write("cosmic", $"planet {planet}, classes {string.Join("/", Settings.Classes)}, goal {Settings.Goal} {Settings.CreditsTarget}, time limit {Settings.TimeLimitMinutes}, "
                                 + $"extras {Settings.Extras}, no EX {Settings.NoExMissions}, shopping {Settings.Shopping.Count}, consumables {Settings.EatsConsumables} (suggestion taken {Settings.UseConsumables}), credits {Game.Cosmic.Credits}");
        if (CosmicPlanner.ByClass(Settings.Goal)) LogTools();
        Problem = null;
        Missions = Golds = 0;
        spent = 0;
        fortunesBroken = false;
        classIndex = 0;
        startedAt = DateTime.UtcNow;
        startedFrom = Services.Objects.LocalPlayer is { } me ? (Services.ClientState.TerritoryType, me.Position) : null;
        finishAfterHome = null;
        creditsAtStart = Game.Cosmic.Credits;
        stopAfterCraft = false;
        eatForMission = false;
        // The tool and score goals pick their planet once the run is on one: start from where you are.
        if (CosmicPlanner.ByClass(Settings.Goal) && Game.Cosmic.CurrentPlanet is { } here) planet = here;
        afterExistingMission = null;
        runCharacter = Services.PlayerState.ContentId;
        missionAtLaunch = existingId;
        if ((existingId != 0 || CosmicSideRules.PlayerOwns(existingOp, now, false, false)) &&
            Game.Cosmic.CurrentPlanet is { } current && current != planet)
        {
            afterExistingMission = planet;
            planet = current;
        }
        Log(L($"Started on {planet.Name()}: {GoalText()}."), false);
        BeginTrip(planet);
        Go(Step.Travel);
        return null;
    }

    private bool AdvancesGoal(CosmicMission mission, CosmicData data)
    {
        switch (Settings.Goal)
        {
            case CosmicGoal.Cosmocredits:
                return Game.Cosmic.Credits < Math.Min(Settings.CreditsTarget, Planets.CosmocreditCap - CapMargin)
                    && mission.Reward.Cosmocredits > 0;
            case CosmicGoal.ShoppingList:
                var currency = module.Planner.ShoppingCurrency(Settings, data, mission.Planet);
                return CosmicGoals.FundsPurchase(mission, currency, CosmicPlanner.CostIn(Settings, data, currency), module.Planner.Currency(currency));
            case CosmicGoal.ClassLevel:
                return CosmicGoals.AdvancesLevel(mission, module.Planner.LevelOf(mission.ClassJob), Settings.LevelTarget);
            case CosmicGoal.ClassScore:
                return CosmicResearch.Score(mission.ClassJob) is var score and >= 0 && score < Settings.ScoreTarget;
            case CosmicGoal.Tools:
                return CanResearch(mission.ClassJob) || mission.SecondClassJob != 0 && CanResearch(mission.SecondClassJob);
            default:
                return true;
        }

        bool CanResearch(uint job) => data.Tools is { } table && CosmicResearch.Tool(job) is { } tool
            && CosmicTools.Useful(tool, table, Math.Clamp(Settings.ToolTarget, 0, CosmicTools.FinalStage), mission.Reward.Research, CosmicPicker.Multiplier(Tier.Gold)) > 0;
    }

    /// <summary>Stops the loop. A craft under way is finished first; a mission under way stays as it is.</summary>
    public void Stop(string? reason = null, bool problem = false)
    {
        reason ??= Provenance.Core.Logic.Text.Loc.L("Stopped.");
        if (!Active) return;
        if (step is Step.Home or Step.ToPlace)
        {
            home.Cancel();
            finishAfterHome = null;
            Finish(reason, problem);
            return;
        }
        if (Crafting && crafter.FinishingCraft && !problem && !Paused)
        {
            stopAfterCraft = true;
            // The stop takes the place of a pause asked for before it: the craft's own step ends the run.
            Pausing = false;
            crafter.RequestPause();
            Status = L("Stopping after this craft");
            return;
        }
        Finish(reason, problem);
    }

    /// <param name="goHome">Finished on its own (goal, time limit, shopping list): the "After the order" trip follows when it's set for the loop too.</param>
    private void Finish(string reason, bool problem, bool missionLeft = true, bool goHome = false, bool closeMissionWindows = true)
    {
        capMateria.Clear();
        Paused = Pausing = false;
        if (step == Step.Critical) critical.Stop();
        if (step == Step.SideActivity) side.Stop();
        crafter.Release("the run ended");
        if (goHome && !problem && core.Config.AfterOrder.AfterCosmic && Game.Cosmic.ActiveMission == 0)
        {
            trip.Cancel();
            buyer.Cancel();
            fortunes.Cancel();
            gatherer.Cancel();
            stellar.Cancel();
            fisher.Cancel();
            Game.Cosmic.CloseBoard();
            Interact.Close("WKSRecipeNotebook");
            if (home.Begin(core.Config.AfterOrder, startedFrom))
            {
                finishAfterHome = reason;
                Log(L($"{reason} Heading back."), false);
                Status = L("Heading back");
                step = Step.Home;
                return;
            }
        }
        trip.Cancel();
        buyer.Cancel();
        fortunes.Cancel();
        gatherer.Cancel();
        upgrade.Cancel();
        stellar.Cancel();
        fisher.Cancel();
        if (step == Step.ToPlace) home.Cancel();
        afterSwitch = null;
        module.Planner.ClearRunState();
        if (closeMissionWindows)
        {
            Game.Cosmic.CloseBoard();
            Interact.Close("WKSRecipeNotebook");
        }
        if (problem) Problem = reason;
        if (missionLeft && Game.Cosmic.ActiveMission is var m and not 0 && Data?.Mission(m) is { } left)
            reason += left.Is(MissionKind.Critical) ? L($" The critical mission \"{left.Name}\" is still under way.")
                : L($" The mission \"{left.Name}\" is still under way: report or abandon it in its window.");
        Log(reason, problem);
        Status = problem ? L($"Stopped: {reason}") : reason;
        step = Step.Finished;
        Mission = null;
        core.Config.Save();
    }

    public void Tick()
    {
        // Stopped (or paused) mid-fishing: the rod is reeled in and stowed even though nothing else moves.
        if (!Active || Paused)
        {
            gatherer.WindDown();
            stellar.WindDown();
            fisher.WindDown();
            return;
        }
        if (stellar.WindingDown)
        {
            stellar.WindDown();
            if (stellar.WindingDown) return;
        }
        if (gatherer.WindingDown)
        {
            gatherer.WindDown();
            if (gatherer.WindingDown) return;
        }
        if (Pausing)
        {
            crafter.Tick();
            if (crafter.IsPaused || crafter.Finished) { Pausing = false; Paused = true; Status = L("Paused"); }
            return;
        }
        if (DateTime.UtcNow < waitUntil) return;
        try
        {
            switch (step)
            {
                case Step.Travel: TickTravel(); break;
                case Step.Choose: Choose(); break;
                case Step.SwitchJob: SwitchJob(); break;
                case Step.OpenBoard: OpenBoard(); break;
                case Step.ReadBoard: ReadBoard(); break;
                case Step.Accept: Accept(); break;
                case Step.Gather: TickGather(); break;
                case Step.PrepareCraft: PrepareCraft(); break;
                case Step.Craft: TickCraft(); break;
                case Step.MasteryScore: CheckMasteryScore(); break;
                case Step.Stellar: TickStellar(); break;
                case Step.Critical: TickCritical(); break;
                case Step.SideActivity: TickSideActivity(); break;
                case Step.Report: Report(); break;
                case Step.Abandon: TickAbandon(); break;
                case Step.Buy: TickBuy(); break;
                case Step.Fortunes: TickFortunes(); break;
                case Step.Upgrade: TickUpgrade(); break;
                case Step.Home: TickHome(); break;
                case Step.ToPlace: TickToPlace(); break;
            }
        }
        catch (Exception e)
        {
            Services.Log.Error(e, "Cosmic loop step {Step} failed", step);
            Finish(L($"The Cosmic Exploration loop hit an error: {e.Message}"), true);
        }
    }

    // ------------------------------------------------------------------ steps

    private void TickTravel()
    {
        trip.Tick();
        Status = trip.Status;
        if (!trip.Finished) return;
        if (trip.Failed) { Finish(trip.Failure ?? L("Couldn't get to the planet."), true); return; }
        Go(Step.Choose, 1.5);
    }

    private void Choose()
    {
        boardReopens = 0;
        if (SettlePurchase() is { } receipt) { Finish(receipt, true); return; }
        // Asked to stop during a craft that never came to its pause (it failed, or the mission ended first): no new mission.
        if (stopAfterCraft) { Finish(L("Stopped."), false); return; }
        var data = Data!;
        placeTried = false;
        if (Game.Cosmic.ActiveMission is var active and not 0)
        {
            if (!CosmicGoals.OwnsMission(active, missionAtLaunch, Mission?.Id ?? 0))
            {
                Finish(L("A different mission started while the run was choosing its next mission."), true, missionLeft: false, closeMissionWindows: false);
                return;
            }
            missionAtLaunch = 0;
            craftPlan = null;
            if (data.Mission(active) is { } criticalMission && criticalMission.Is(MissionKind.Critical))
            {
                if (!critical.TryStart(data, Settings.Classes, criticalMission))
                { Finish(L($"The active critical mission \"{criticalMission.Name}\" has no current collection site. Check its mission window."), true); return; }
                Mission = criticalMission;
                Go(Step.Critical);
                return;
            }
            if (data.Mission(active) is { IsCraft: true } tc && tc.Is(MissionKind.TwoClass))
            {
                classJob = tc.ClassJob;
                Mission = tc;
                expected = Tier.Bronze;
                resumed = true;
                rounds = 0;
                roundScore = Game.Cosmic.Score;
                missionStarted = DateTime.UtcNow;
                creditsBefore = Game.Cosmic.Credits;
                reportSent = false;
                ResetMeasure();
                LendMiracle(tc);
                Log(L($"Carrying on with \"{tc.Name}\", already under way."), false);
                StartRound(tc);
                return;
            }
            if (data.Mission(active) is { IsCraft: true } m && m.ClassJob is >= 8 and <= 15)
            {
                classJob = m.ClassJob;
                Mission = m;
                expected = m.Mastery ? Tier.None : Tier.Bronze;
                resumed = true;
                ResetMeasure();
                LendMiracle(m);
                Log(L($"Carrying on with \"{m.Name}\", already under way."), false);
                if (GameState.CurrentJob != classJob) { EquipFor(classJob); return; }
                BeginCraft(m);
                return;
            }
            if (data.Mission(active) is { IsOwnMission: true } g)
            {
                classJob = g.ClassJob;
                Mission = g;
                expected = g.Mastery ? Tier.None : Tier.Bronze;
                resumed = true;
                ResetMeasure();
                Log(L($"Carrying on with \"{g.Name}\", already under way."), false);
                if (GameState.CurrentJob != classJob) { EquipFor(classJob); return; }
                BeginStellar(g);
                return;
            }
            var activeName = data.Mission(active)?.Name ?? "?";
            Finish(L($"The mission \"{activeName}\" is under way and isn't one the loop does; finish or abandon it first."), true);
            return;
        }

        missionAtLaunch = 0;
        var credits = Game.Cosmic.Credits;
        if (Settings.Shopping.Count > 0)
        {
            if (data.Shop.Count == 0) { Finish(L("The Cosmocredit trader's stock couldn't be read from the game data, so the shopping list can't be bought."), true); return; }
            var unknown = Settings.Shopping.Where(w => data.Shop.All(x => x.ItemId != w.ItemId)).ToList();
            foreach (var w in unknown)
            {
                Settings.Shopping.Remove(w);
                Log(L($"Took {core.Plans.Catalog?.ItemName(w.ItemId) ?? L("an item")} off the shopping list: the trader doesn't sell it (any more)."), true);
            }
            if (unknown.Count > 0) core.Config.Save();
        }
        var classPlan = CosmicPlanner.ByClass(Settings.Goal) ? module.Planner.Plan(fresh: true) : null;
        var end = CompletedGoal(credits, classPlan);
        var op = Game.Cosmic.CurrentPlanet.HasValue ? MechOperation.Read() : default;
        var now = GameState.ServerTime();
        var occupied = CosmicSideRules.PlayerOwns(op, now, false, false);
        var playerOperation = CosmicSideRules.PlayerOwns(op, now, Settings.Has(CosmicExtra.MechOps), Settings.ApplyAsPilot)
            ? L("Your current mech operation or pilot application is waiting in the game.") : null;
        if (side.WaitingForExit) { Go(Step.SideActivity); return; }
        if (occupied && playerOperation == null)
        {
            if (end != null) { Finish(end, false, missionLeft: false, closeMissionWindows: false); return; }
            if (BeginSide(mech: true, search: false)) return;
            if (mechResumeSince == default) mechResumeSince = DateTime.UtcNow;
            if (DateTime.UtcNow - mechResumeSince >= TimeSpan.FromSeconds(15))
            { Finish(L("The game has an active mech operation that the expedition could not resume."), true, closeMissionWindows: false); return; }
            Status = L("Waiting to resume the current mech operation");
            Wait(0.5);
            return;
        }
        mechResumeSince = default;
        switch (CriticalSchedule.BetweenMissions(playerOperation != null, end != null, () => critical.TryStart(data, Settings.Classes)))
        {
            case CosmicBoundary.PlayerOperation:
                Finish(playerOperation!, false, missionLeft: false, closeMissionWindows: false);
                return;
            case CosmicBoundary.GoalReached:
                FinishAfterFortunes(end!);
                return;
            case CosmicBoundary.Critical:
                Mission = critical.Mission;
                Log(critical.Status, false);
                Go(Step.Critical);
                return;
        }
        if (afterExistingMission is { } requestedPlanet)
        {
            afterExistingMission = null;
            BeginTrip(requestedPlanet);
            Go(Step.Travel);
            return;
        }
        if (Settings.Goal == CosmicGoal.ShoppingList)
        {
            var here = Settings.Shopping.Where(BuyableHere).ToList();
            var affordable = Affordable();
            if (affordable.Count > 0)
            {
                StartBuying(affordable, L("Buying from the shopping list"));
                return;
            }
            if (here.Count == 0)
            {
                var destination = Settings.Shopping.Select(w => Item(w)?.Planet).FirstOrDefault(p => p.HasValue && Game.Cosmic.Unlocked(p.Value));
                if (destination is not { } target) { FinishAfterFortunes(L("The remaining items are sold on planets you have yet to unlock.")); return; }
                BeginTrip(target);
                Go(Step.Travel);
                return;
            }
        }
        // Near the cap more credits would be lost: spend some first (materia only with nothing on the shopping list).
        if (Settings.Shopping.Count != 0 || !Settings.Has(CosmicExtra.MateriaAtCap)) capMateria.Clear();
        if (capMateria.Count > 0)
        {
            var next = capMateria[0];
            var item = Item(next);
            var outputs = item == null ? 0 : ExchangeBalance.Affordable(next.Count, item.Count, item.Cost, credits - MateriaFloor);
            if (outputs > 0)
            {
                StartBuying([new CosmicWish { ItemId = next.ItemId, Count = outputs }], L("Buying materia with surplus Cosmocredits"));
                return;
            }
            capMateria.Clear();
        }
        if (credits >= Planets.CosmocreditCap - CapMargin)
        {
            var affordable = Affordable().Where(w => Item(w)?.Currency == Planets.Cosmocredit).ToList();
            if (affordable.Count > 0) { StartBuying(affordable, L("At the Cosmocredit cap: buying from the shopping list")); return; }
            if (Settings.Shopping.Count == 0 && Settings.Has(CosmicExtra.MateriaAtCap) && MateriaOrders(credits) is { Count: > 0 } materia)
            {
                capMateria = materia;
                StartBuying(capMateria, L("At the Cosmocredit cap: buying materia"));
                return;
            }
            if (saidOnce.Add("cap"))
                Log(L("Cosmocredits are at the cap, so what missions pay beyond it is lost. Put something on the shopping list, or turn on \"Buy materia at the Cosmocredit cap\"."), true);
        }

        if (Game.Cosmic.CurrentPlanet is { } planetHere)
        {
            var planetCredits = GameState.CurrencyCount(planetHere.CreditItem());
            if (planetCredits >= Planets.PlanetCreditCap - FortuneDrawer.Price)
            {
                if (Settings.Has(CosmicExtra.CosmicFortunes) && !fortunesBroken && FortuneDrawer.CanDraw(planetHere)) { StartFortunes(planetHere, null); return; }
                if (saidOnce.Add("planetcap"))
                    Log(L($"{planetCredits:N0} of {Planets.PlanetCreditCap:N0} {planetHere.Name()} credits: what missions pay beyond the cap is lost. Turn on Cosmic Fortunes (extras) to spend them."), true);
            }
            if (planetHere.Dronebit() is var bit and not 0 && GameState.CurrencyCount(bit) >= Planets.DronebitCap - 500)
            {
                var modules = Affordable().Where(w => Item(w)?.Dronebits == true).ToList();
                if (modules.Count > 0) { StartBuying(modules, L("Near the dronebit cap: buying Drone Modules from the shopping list")); return; }
                if (saidOnce.Add("dronecap"))
                {
                    var dronebitHint = Settings.Shopping.Any(w => Item(w) is { Dronebits: true } it && it.Planet == planetHere)
                        ? L("The Drone Modules on the shopping list can't be paid for yet.")
                        : L($"Put {planetHere.Name()} Drone Modules on the shopping list to spend them.");
                    Log(L($"{GameState.CurrencyCount(bit):N0} of {Planets.DronebitCap:N0} dronebits: what missions pay beyond the cap is lost. {dronebitHint}"), true);
                }
            }
        }

        if (classPlan != null && ChooseByClass(classPlan)) return;

        if (BeginSide(Settings.Has(CosmicExtra.MechOps), Settings.Has(CosmicExtra.ArtifactSearch))) return;

        var plan = classPlan ?? module.Planner.Plan(fresh: true);
        var usable = plan.Classes.Where(c => c.Problem == null && c.Ranking.Best != null).Select(c => c.ClassJob).ToList();
        if (usable.Count > 0) replans = 0;
        if (usable.Count == 0)
        {
            var why = plan.Problem ?? string.Join(" ", plan.Classes.Select(c => c.Problem ?? L($"{CosmicPlanner.JobName(c.ClassJob)}: no mission it can open reaches silver with this gear.")));
            if (plan.Problem == null && plan.Classes.Any(c => c.Pending))
            {
                if (plan.Settled)
                {
                    if (++replans > 4) { Finish(L("Working out the missions took too long; try again in a while (what was worked out is kept)."), true); return; }
                    module.Planner.Replan();
                }
                Status = L("Working out rotations");
                Wait(1);
                return;
            }
            if (Settings.Goal == CosmicGoal.ShoppingList && plan.Planet is { } shopPlanet &&
                module.Planner.ShoppingCurrency(Settings, data, shopPlanet) is var currency && currency != Planets.Cosmocredit)
            {
                var name = core.Plans.Catalog?.ItemNamePlural(currency) ?? L("currency");
                var requirement = currency == shopPlanet.ExplorationToken() ? L("Select a class with an open EX+ mission and allow EX missions.") :
                    L("Select a class with an open dronebit-paying mission.");
                Finish(L($"Your list needs more {name} on {shopPlanet.Name()}. {requirement} Your shopping list is saved."), true);
                return;
            }
            // The tool and score goals: this class reaches nothing here with its gear; another planet for it, else another class.
            if (CosmicPlanner.ByClass(Settings.Goal) && plan.Focus is { } stuck && plan.Planet is { } there)
            {
                // The score goal stays on its planet, so that class rests (another class goes on, or the run ends with why).
                if (Settings.Goal == CosmicGoal.Tools) module.Planner.Avoid.Add((stuck, there));
                else module.Planner.Resting[stuck] = L("none of its missions here reaches silver with its gear; it gets another look after another class's mission");
                Log(Settings.Goal == CosmicGoal.Tools
                    ? L($"{CosmicPlanner.JobName(stuck)}: none of the missions that bring what it needs on {there.Name()} reaches silver with its gear; looking elsewhere.")
                    : L($"{CosmicPlanner.JobName(stuck)}: none of the missions that bring what it needs on {there.Name()} reaches silver with its gear; resting it."), false);
                Go(Step.Choose, 0.5);
                return;
            }
            Finish(why.Length > 0 ? why : L("None of the ticked classes can take a mission."), true);
            return;
        }
        // The best class first; the next one when its board had nothing worth taking.
        var left = usable.Where(c => !emptyBoards.Contains(c)).ToList();
        // Selected missions: only classes with ticked missions left, in turn (a board without one sends its class behind).
        if (Settings.Goal == CosmicGoal.SelectedMissions)
            left = MissionSelection.OrderClasses(left, c => SelectedLeft(c).Count, c => selectionMisses.GetValueOrDefault(c));
        if (left.Count == 0)
        {
            if (Settings.Goal == CosmicGoal.SelectedMissions)
            {
                // Name what's still ticked and why none of its classes can go now.
                var waiting = Settings.Classes.Where(c => SelectedLeft(c).Count > 0).ToList();
                var whyNot = waiting.Select(c => L($"{CosmicPlanner.JobName(c)}: {(emptyBoards.Contains(c) ? L("its board had nothing it reaches silver on just now") : plan.Classes.FirstOrDefault(p => p.ClassJob == c)?.Problem ?? L("no mission it can open reaches silver with this gear"))}"));
                Finish(L($"Still ticked: {MissionSelection.Names(waiting.SelectMany(SelectedLeft))}. None of their classes can go now. {string.Join("; ", whyNot)}."), true);
                return;
            }
            Finish(L("The boards had nothing the ticked classes reliably reach silver on right now. Try again in a while; the basic missions change as missions are done."), true);
            return;
        }
        classJob = Settings.Goal == CosmicGoal.SelectedMissions ? left[0] : left[Math.Min(classIndex, left.Count - 1)];
        if (GameState.CurrentJob != classJob) { EquipFor(classJob); return; }
        Go(Step.OpenBoard);
    }

    private void EquipFor(uint job)
    {
        var gearset = GameState.BestGearset(job);
        if (gearset < 0) { Finish(L($"There's no gearset saved for {CosmicPlanner.JobName(job)}."), true); return; }
        Game.Cosmic.CloseBoard();
        GameState.EquipGearset(gearset);
        Status = L($"Switching to {CosmicPlanner.JobName(job)}");
        deadline = DateTime.UtcNow.AddSeconds(10);
        Go(Step.SwitchJob, 0.8, keepDeadline: true);
    }

    private void SwitchJob()
    {
        if (GameState.CurrentJob == classJob && !Services.Condition[ConditionFlag.Casting])
        {
            if (afterSwitch is { } then) { afterSwitch = null; Wait(0.8); then(); return; }
            if (Mission is { IsOwnMission: true } g && Game.Cosmic.ActiveMission == g.Id) { Wait(0.8); BeginStellar(g); return; }
            Go(Mission != null && Game.Cosmic.ActiveMission == Mission.Id ? Step.Craft : Step.OpenBoard, 0.8);
            if (step == Step.Craft) BeginCraft(Mission!);
            return;
        }
        if (DateTime.UtcNow > deadline) { Finish(L($"Couldn't switch to {CosmicPlanner.JobName(classJob)}."), true); return; }
        Wait(0.3);
    }

    private void OpenBoard()
    {
        if (ToCraftingPlace()) return;
        if (Game.Cosmic.BoardOpen)
        {
            // A ticked mission is taken whatever the extras say, so "Selected missions" reads the provisional tab too, and
            // the Tool Mastery tab while a ticked master mission of the class is still to do.
            var selectedGoal = Settings.Goal == CosmicGoal.SelectedMissions;
            var kinds = MissionSelection.BoardKinds(Settings.EnabledKinds(), selectedGoal, selectedGoal && SelectedLeft(classJob).Any(m => m.Mastery));
            tabs = CosmicBoard.TabsToRead(kinds, Game.Cosmic.CurrentPlanet, !masteryTabBroken);
            tab = 0;
            tabClicked = false;
            offered.Clear();
            offeredTab.Clear();
            Go(Step.ReadBoard, 0.6);
            return;
        }
        if (deadline == default) deadline = DateTime.UtcNow.AddSeconds(12);
        if (DateTime.UtcNow > deadline) { Finish(L("The mission board didn't open. Is the planet's mission panel showing?"), true); return; }
        Status = L("Opening the mission board");
        Game.Cosmic.OpenBoard();
        Wait(1.2);
    }

    /// <summary>
    /// Reads the basic tab, then the provisional one when chained, weather or time missions are wanted, then (on Auxesia)
    /// the Tool Mastery one when master missions are, then takes the best mission.
    /// </summary>
    private void ReadBoard()
    {
        if (!Game.Cosmic.BoardOpen)
        {
            // The Tool Mastery tab is known from the window's layout only: if clicking it closed the board, leave it alone.
            if (tab < tabs.Count && tabs[tab] == BoardTab.Mastery && tabClicked)
                MasteryTabFailed("the board closed");
            if (++boardReopens > 3) { Finish(L("The mission board kept closing while it was being read."), true); return; }
            Go(Step.OpenBoard);
            return;
        }
        if (tab < tabs.Count)
        {
            var want = tabs[tab];
            if (!tabClicked)
            {
                // A tab already showing may have no button to click; that's fine, it's read as it is.
                if (!Game.Cosmic.ShowTab(want) && Game.Cosmic.BoardTab != (uint)want)
                {
                    if (want != BoardTab.Basic)
                    {
                        // No button for it (Tool Mastery shows on Auxesia only): nothing on that tab to read.
                        if (saidOnce.Add("notab" + want)) DebugLog.Write("cosmic", $"board tab {want} has no button to click; read without it");
                        tab++;
                        deadline = default;
                        return;
                    }
                    // The basic tab's button can be busy for a moment after the board opens: try again, then read what shows.
                    if (deadline == default) deadline = DateTime.UtcNow.AddSeconds(3);
                    if (DateTime.UtcNow < deadline) { Wait(0.3); return; }
                }
                tabClicked = true;
                deadline = default;
                Status = L("Reading the mission board");
                Wait(0.7);
                return;
            }
            // The tab asked for must be showing; a slow switch otherwise reads the other one twice.
            if (Game.Cosmic.BoardTab != (uint)want)
            {
                // Give the switch a moment; then read what shows (the same missions twice count once).
                if (deadline == default) deadline = DateTime.UtcNow.AddSeconds(3);
                if (DateTime.UtcNow < deadline) { Wait(0.3); return; }
                if (want == BoardTab.Mastery)
                {
                    MasteryTabFailed($"tab {Game.Cosmic.BoardTab} showed instead");
                    deadline = default;
                    tab++;
                    tabClicked = false;
                    return;
                }
                if (saidOnce.Add("tab" + want)) Services.Log.Debug("Board tab {Want} asked for, {Shown} showing", want, Game.Cosmic.BoardTab);
            }
            deadline = default;
            foreach (var id in Game.Cosmic.Board() ?? new List<uint>())
            {
                offered.Add(id);
                offeredTab.TryAdd(id, want);
            }
            tab++;
            tabClicked = false;
            judgingSince = DateTime.UtcNow;
            return;
        }

        var data = Data!;
        var job = core.Plans.Profile?.Job(classJob);
        if (job == null) { Finish(L($"{CosmicPlanner.JobName(classJob)}'s stats aren't known. Check your character on the Character page."), true); return; }
        var selectedGoal = Settings.Goal == CosmicGoal.SelectedMissions;
        var board = CosmicBoard.Sort(offered, data.Mission, classJob, m => refused.Contains(m.Id) ? CosmicBoard.Refused
            : belowBronze.Contains(m.Id) ? L("Ended below bronze after its crafts; left out for the rest of this run")
            : incompleteMastery.Contains(m.Id) ? IncompleteMasteryReason
            : BoardProblem(m, Ticked(m)));
        // Ticked missions are judged first, so their rotations are asked for (and worked out) before the rest of the board's.
        var candidates = selectedGoal ? MissionSelection.TickedFirst(board.Candidates, Ticked) : board.Candidates.ToList();
        var consumables = CosmicPlanner.InUse(core);
        var byClass = CosmicPlanner.ByClass(Settings.Goal);
        var worth = module.Planner.Worth(Settings, data, classJob, candidates);
        // A ticked crafting mission short of gold is judged again with the player's food and medicine, eaten for it if that golds.
        var held = selectedGoal && consumables == null ? CosmicPlanner.Held(core) : null;
        var eatsFor = new HashSet<uint>();
        Judgement? Craft(CosmicMission m, (uint Food, bool FoodHq, uint Potion, bool PotionHq)? food)
            => module.Planner.Judge(m, Settings.Goal == CosmicGoal.ClassLevel ? module.Planner.LevelOf(classJob) : job.Level,
                job.Stats, job.Manipulation, food);
        Judgement? JudgeOne(CosmicMission m)
        {
            if (m.IsOwnMission) return module.Planner.JudgeGatherer(m);
            if (m.Is(MissionKind.TwoClass)) return module.Planner.JudgeTwoClass(m);
            if (!Ticked(m) || consumables != null) return Craft(m, consumables);
            // Both rotations are asked for at once, so the one with food isn't queued behind the rest of the board's.
            var plain = Craft(m, consumables);
            var fed = held == null ? null : Craft(m, held);
            var ticked = MissionSelection.JudgeTicked(plain, held == null ? null : () => fed);
            if (ticked is { Eat: true }) eatsFor.Add(m.Id);
            return ticked?.Judgement;
        }
        var localCurrency = module.Planner.ShoppingNeedsLocalCurrency(data, Game.Cosmic.CurrentPlanet ?? Planet.SinusArdorum);
        var useful = !(byClass || localCurrency) || worth == null ? candidates : candidates.Where(m => worth(m, Tier.Gold, module.Planner.Record(m.Id)) > 0).ToList();
        var ranking = CosmicPicker.Rank(useful, JudgeOne, module.Planner.Record, worth, anyTier: byClass || localCurrency);
        // Nothing on the board brings what the goal needs: the quickest mission it golds brings new ones (no abandoning, so
        // the gold streak holds), a few times; then the class rests and another one goes on.
        filler = false;
        if ((byClass || localCurrency) && ranking.Best == null && !ranking.Skipped.Any(x => x.Reason == CosmicPlanner.StillWorking))
        {
            if (fillers.GetValueOrDefault(classJob) >= MaxFillers)
            {
                if (localCurrency) emptyBoards.Add(classJob);
                else module.Planner.Resting[classJob] = L("its board has had nothing it needs for a while; it gets another look after another class's mission");
                Log(L($"{CosmicPlanner.JobName(classJob)}: the board still has nothing it needs; resting it until another class has done a mission."), false);
                Go(Step.Choose, 0.5);
                return;
            }
            var quick = CosmicPicker.Rank(candidates, JudgeOne, module.Planner.Record, (_, _, _) => 1);
            if (quick.Best != null)
            {
                ranking = quick;
                filler = true;
            }
        }
        // Every offered mission judged before picking, so a better one still being worked out isn't passed over; after
        // a minute the best of those judged, and with none judged at all, more waiting (up to five minutes).
        var solving = ranking.Skipped.Count(x => x.Reason == CosmicPlanner.StillWorking);
        if (solving > 0)
        {
            var waited = DateTime.UtcNow - judgingSince;
            // A ticked mission still being worked out is waited for longer: taking another meanwhile would pass it over.
            var tickedWaiting = selectedGoal && MissionSelection.WaitsFor(ranking, Ticked, waited);
            if (waited < TimeSpan.FromSeconds(Raphael.ThinkSeconds) || ranking.Best == null && waited < TimeSpan.FromMinutes(5) || tickedWaiting)
            {
                Status = tickedWaiting && waited >= TimeSpan.FromSeconds(Raphael.ThinkSeconds)
                    ? L($"Working out the rotation of a ticked mission ({MissionSelection.Names(MissionSelection.StillWorkingOn(ranking, Ticked))})")
                    : L($"Working out rotations for the board's missions ({candidates.Count - solving} of {candidates.Count})");
                Wait(0.5);
                return;
            }
            if (selectedGoal && MissionSelection.StillWorkingOn(ranking, Ticked) is { Count: > 0 } unsolved)
                Log(L($"{MissionSelection.Names(unsolved)}: the rotation still isn't worked out after {MissionSelection.TickedSolveLimit.TotalMinutes:0} minutes, so another mission is taken meanwhile."), true);
            if (ranking.Best == null) { Finish(L("Working out the rotations for the board's missions took too long."), true); return; }
        }
        if (classJob is 16 or 17 or 18) LogGatherJudgements(candidates.Where(m => m.IsOwnMission));
        DebugLog.Write("cosmic", $"board for {classJob}: [{string.Join(",", offered.Distinct())}]; ranked: "
                                 + string.Join("; ", ranking.Choices.Take(6).Select(c => $"{c.Mission.Id} {c.Mission.Label} {c.Judgement.Tier} {c.CreditsPerHour:0}/h ({c.Judgement.Reason})"))
                                 + (ranking.Choices.Count > 6 ? $" (+{ranking.Choices.Count - 6} more)" : "")
                                 + "; skipped: " + CosmicBoard.Describe(ranking.Skipped.Concat(board.Skipped), board.Unknown));
        // "Master missions" ticked: an available one goes first, whatever it pays (the player's choice).
        var preferMastery = Settings.Has(CosmicExtra.MasterMissions);
        var choice = filler ? ranking.Best : CosmicBoard.Preferred(ranking.Choices, preferMastery);
        if (selectedGoal)
        {
            var pick = MissionSelection.Pick(ranking, Ticked, preferMastery ? m => m.Mastery : null);
            foreach (var below in pick.BelowGold.Where(b => shortOfGold.Add(b.Mission.Id)))
                Log(L($"{below.Mission.Label}: {below.Reason} Left out for the rest of this run."), false);
            selectionMisses[classJob] = pick.Selected ? 0 : selectionMisses.GetValueOrDefault(classJob) + 1;
            boardsWithoutTicked = pick.Selected ? 0 : boardsWithoutTicked + 1;
            if (MissionSelection.GivesUp(boardsWithoutTicked))
            {
                var stillTicked = Settings.Classes.SelectMany(SelectedLeft).ToList();
                Finish(L($"No ticked mission showed on {boardsWithoutTicked} boards in a row; stopping. Still ticked: {MissionSelection.Names(stillTicked)}. They may need other weather, another time of day, an earlier mission in their chain, or more of their class's missions done."), false);
                return;
            }
            if (pick.Choice != null && !pick.Selected)
                DebugLog.Write("cosmic", $"no ticked mission on {classJob}'s board that reaches gold; taking {pick.Choice.Mission.Id} meanwhile");
            choice = pick.Choice;
        }
        if (choice is not { } best)
        {
            if (byClass)
            {
                module.Planner.Resting[classJob] = L("nothing on its board reaches silver with its gear right now; it gets another look after another class's mission");
                Log(L($"{CosmicPlanner.JobName(classJob)}: nothing on the board it reliably reaches silver on with this gear; resting it for now."), false);
                Go(Step.Choose, 0.5);
                return;
            }
            Log(L($"{CosmicPlanner.JobName(classJob)}: nothing on the board it reliably reaches silver on with this gear; trying another class."), false);
            emptyBoards.Add(classJob);
            classIndex = 0;
            Go(Step.Choose, 0.5);
            return;
        }
        if (filler)
        {
            fillers[classJob] = fillers.GetValueOrDefault(classJob) + 1;
            Log(L($"{CosmicPlanner.JobName(classJob)}: nothing on the board brings what it needs; taking the quickest mission to bring new ones."), false);
        }
        else if (byClass || localCurrency) fillers[classJob] = 0;
        Mission = best.Mission;
        expected = best.Judgement.Tier;
        craftPlan = best.Judgement.CraftPlan;
        eatForMission = selectedGoal && eatsFor.Contains(best.Mission.Id);
        if (eatForMission) Log(best.Mission.Mastery ? L($"{best.Mission.Label}: the recipe needs your food and medicine.")
            : L($"{best.Mission.Label}: gold needs your food and medicine, so they're used for this mission."), false);
        gpReady = false;
        gpWaitSince = default;
        Status = L($"Taking {best.Mission.Label}");
        Go(Step.Accept);
    }

    private void Accept()
    {
        var m = Mission!;
        var active = Game.Cosmic.ActiveMission;
        if (active != 0 && active != m.Id) { Finish(L("A different mission started before this offer was accepted."), true, missionLeft: false, closeMissionWindows: false); return; }
        if (active == m.Id)
        {
            Game.Cosmic.CloseBoard();
            toolBefore = CosmicResearch.Tool(m.ClassJob);
            scoreBefore = CosmicResearch.Score(m.ClassJob);
            measureAt = default;
            streakBefore = Game.Cosmic.GoldStreak;
            LendMiracle(m);
            Log(m.Mastery ? L($"Took {m.Label}.") : L($"Took {m.Label} (expecting {expected.Word()})."), false);
            if (m.IsOwnMission)
            {
                resumed = false;
                BeginStellar(m);
                return;
            }
            if (m.Is(MissionKind.TwoClass))
            {
                missionStarted = DateTime.UtcNow;
                creditsBefore = Game.Cosmic.Credits;
                reportSent = false;
                reportedTier = Tier.None;
                rounds = 0;
                roundScore = 0;
                StartRound(m);
                return;
            }
            BeginCraft(m);
            return;
        }
        if (deadline != default && DateTime.UtcNow < deadline) { Wait(0.3); return; }
        if (m.IsGatherMission && m.Goal.Estimable() && !gpReady && !WaitForGp()) return;
        // Taking a mission is an agent call: never while the game has scene tasks pending, and only as long as a report waits.
        if (Scene.Busy)
        {
            if (clearWaitSince == default) clearWaitSince = DateTime.UtcNow;
            if (DateTime.UtcNow - clearWaitSince > TimeSpan.FromSeconds(ClearWaitSeconds))
            {
                Finish(L($"Couldn't take the mission \"{m.Name}\": the game stayed busy."), true);
                return;
            }
            Wait(0.5);
            return;
        }
        clearWaitSince = default;
        // A pause, scene or earlier attempt can leave this choice waiting across a settings change.
        // Choose also picks up the mission if the game confirms the earlier attempt in the meantime.
        if (craftPlan != null && !craftPlan.CanAccept(m, module.Planner.CraftPolicy))
        {
            craftPlan = null;
            eatForMission = false;
            if (filler) fillers[classJob] = Math.Max(0, fillers.GetValueOrDefault(classJob) - 1);
            Go(Step.Choose, 0.5);
            return;
        }
        if (++tries > 3)
        {
            // Off a special tab (provisional, Tool Mastery) the game may list missions it won't start: choose again without it.
            if (offeredTab.TryGetValue(m.Id, out var from) && from != BoardTab.Basic)
            {
                refused.Add(m.Id);
                Log(L($"The game wouldn't start \"{m.Name}\"; choosing another mission (it's left out for the rest of this run)."), true);
                Go(Step.Choose, 0.5);
                return;
            }
            Finish(L($"Couldn't take the mission \"{m.Name}\"."), true);
            return;
        }
        Game.Cosmic.Accept(m.Id);
        deadline = DateTime.UtcNow.AddSeconds(4);
        Go(Step.Accept, 0.5, keepDeadline: true);
    }

    private void BeginCraft(CosmicMission m)
    {
        craftMastery = null;
        craftIdentity = new(runCharacter, Services.ClientState.TerritoryType, m.Id, m.Is(MissionKind.TwoClass) ? m.SecondClassJob : m.ClassJob);
        craftReadWait = new();
        if (!m.Is(MissionKind.TwoClass))
        {
            extraCrafts = 0;
            roundScore = 0;
            missionStarted = DateTime.UtcNow;
            creditsBefore = Game.Cosmic.Credits;
            reportSent = false;
            reportedTier = Tier.None;
        }
        if (m.Is(MissionKind.Master))
        {
            if (CosmicBoard.WorkProblem(m) is { } problem) { Finish(problem, true); return; }
            craftMastery = new CraftMasterySession(m, missionStarted, Settings.Goal == CosmicGoal.SelectedMissions);
            if (resumed) miracleLeft = 0;
            Go(Step.MasteryScore);
            return;
        }
        judgingSince = DateTime.UtcNow;
        Go(Step.PrepareCraft);
    }

    // Both workers can have used a charge. A mastery target can also refill the duty slot.
    private void ReadCharges(CosmicMission m)
    {
        steadyHandLeft = m.Action == StellarAction.SteadyHand ? core.SteadyHand.Balance.Left(m.ActionCharges) : 0;
        if (m.Action == StellarAction.MaterialMiracle && DutyActions.Charges(CosmicData.MaterialMiracle) is >= 0 and var miracle)
            miracleLeft = miracle;
        if (m.Mastery) return;
        steadyHandLeft = Math.Min(m.ActionCharges, steadyHandLeft);
        miracleLeft = Math.Min(m.ActionCharges, miracleLeft);
    }

    private Judgement? RefreshCraftPlan(CosmicMission m)
    {
        var job = core.Plans.Profile?.Job(m.ClassJob);
        if (job is not { Level: > 0 } || job.Stats.Length < 3)
            return new(Tier.None, Basis.Estimated, L($"{CosmicPlanner.JobName(m.ClassJob)}'s stats aren't known. Check your character on the Character page."), 0);
        var charges = m.Action == StellarAction.SteadyHand ? steadyHandLeft : miracleLeft;
        return module.Planner.Judge(m with { ActionCharges = charges }, job.Level, job.Stats, job.Manipulation,
            eatForMission ? CosmicPlanner.Held(core) : CosmicPlanner.InUse(core));
    }

    private void PrepareCraft()
    {
        var m = Mission!;
        // A two-class mission starts here on the gatherer. Its worker equips the crafter before Synthesize.
        if (!m.Is(MissionKind.TwoClass) && WaitForCraftMission(m)) return;
        ReadCharges(m);
        // When resuming, or if a charge was spent after selection, check every stage before using supplies.
        if (m.Steps.Count > 1 && !m.Is(MissionKind.TwoClass)
            && (craftPlan == null || craftPlan.Policy != module.Planner.CraftPolicy || !craftPlan.Matches(m, steadyHandLeft, miracleLeft)))
        {
            var fresh = RefreshCraftPlan(m);
            if (fresh == null)
            {
                if (DateTime.UtcNow - judgingSince >= TimeSpan.FromSeconds(Raphael.ThinkSeconds))
                {
                    Finish(L("Working out the mission's rotations took too long."), true);
                    return;
                }
                Status = steadyHandLeft + miracleLeft == 1
                    ? L("The next rotation is unknown. Keeping the last charge for the final craft.")
                    : L("Working out rotations");
                Wait(0.3);
                return;
            }
            if (fresh.CraftPlan == null) { Finish(fresh.Reason, true); return; }
            craftPlan = fresh.CraftPlan;
            expected = fresh.Tier;
        }
        var jobs = MissionJobs(m, steadyHandLeft);
        if (jobs.Count == 0) { Finish(L($"The recipes of \"{m.Name}\" weren't found."), true); return; }
        crafter.Begin(jobs);
        Go(Step.Craft);
    }

    private static string IncompleteMasteryReason => L("The second mastery target was missed on this run");

    private bool WaitForCraftMission(CosmicMission m, bool closing = false)
    {
        var observed = StellarPlayer.Observe(craftIdentity, craftReadWait, out _);
        if (observed == StellarObservation.Active) return false;
        if (observed == StellarObservation.Wait)
        {
            Status = L("Waiting for the mission details");
            Wait(0.3);
            return true;
        }
        if (CraftMasterySession.StopWhenGone(observed, stopAfterCraft, reportSent))
            Finish(L("Stopped."), false, missionLeft: false, closeMissionWindows: false);
        else if (observed == StellarObservation.Expired && craftMastery == null)
        {
            crafter.Release("craft mission ended");
            Go(Step.Report);
        }
        else if (observed == StellarObservation.Expired)
        {
            if (!reportSent) incompleteMastery = incompleteMastery.Add(m.Id);
            if (closing) return false;
            // Ran out mid-synthesis: the craft under way ends first (bounded), so reporting and the board find no Synthesis window.
            switch (craftMastery!.Expired(crafter.SynthesisUnderWay || Interact.Ready("Synthesis") != null, DateTime.UtcNow))
            {
                case MasteryExpiry.FinishCraft:
                    Status = L("The mission's time ran out; waiting for the craft under way to end");
                    // Only a synthesis already pressed is played out: Synthesize is never pressed for an ended mission.
                    if (crafter.SynthesisUnderWay) crafter.Tick();
                    else Wait(0.3);
                    return true;
                case MasteryExpiry.GiveUp:
                    Finish(L("The mission's time ran out during a craft, and the Synthesis window didn't close."), true, missionLeft: false, closeMissionWindows: false);
                    return true;
            }
            crafter.Release("Tool Mastery mission ended");
            Go(Step.Report);
        }
        else Finish(observed == StellarObservation.Unavailable ? L("The mission data could not be read in time.") : L("The active mission or class changed."),
            true, missionLeft: false, closeMissionWindows: false);
        return true;
    }

    private double? CraftTimeLeft(CosmicMission m, uint score)
    {
        var limit = m.TimeLimitAt(score);
        double? local = missionStarted == default ? null : limit - (DateTime.UtcNow - missionStarted).TotalSeconds;
        var (left, source) = CosmicPicker.CraftClock(limit, resumed, Game.Cosmic.GameSecondsLeft(limit), local);
        if (source != timeSource)
        {
            DebugLog.Write("cosmic", $"time left of {m.Id} from the {source}");
            timeSource = source;
        }
        return left;
    }

    private double? SecondsForRecipe()
    {
        if (Mission is not { } m || SteadyHandWatch.Mission != m.Id) return null;
        var timings = core.Config.Timings;
        return CosmicPicker.SecondsForRecipe(CraftTimeLeft(m, Game.Cosmic.Score), ActionCounts(crafter.Upcoming),
            timings.SecondsPerAction, timings.SecondsBetweenCrafts);
    }

    private IEnumerable<(int Crafts, int? Actions)> ActionCounts(IEnumerable<CraftJob> jobs)
        => jobs.Select(j => (j.Crafts, craftPlan?.ActionsFor(j.Recipe.RecipeId)));

    private void CheckMasteryScore()
    {
        var m = Mission!;
        if (WaitForCraftMission(m)) return;
        if (stopAfterCraft) { Finish(L("Stopped."), false); return; }
        var session = craftMastery!;
        var now = DateTime.UtcNow;
        var score = Game.Cosmic.Score;
        var supplies = CraftMasterySession.HasSupplies(m, item => GameState.BagCount(item));
        if (EndMasteryWork(m, session.Next(score, CraftTimeLeft(m, score), supplies, now, TimeUp()))) return;
        // A score target replenishes the duty actions. Steady Hand comes from the balance shared with the Crafter page
        // (the slot's count when it can be read, else the allowance less the uses confirmed); Material Miracle from its slot.
        ReadCharges(m);
        var jobs = MissionJobs(m, steadyHandLeft);
        if (jobs.Count == 0) { Finish(L($"The recipes of \"{m.Name}\" weren't found."), true); return; }
        session.Started(score, now);
        crafter.Begin(jobs);
        Go(Step.Craft);
    }

    private bool EndMasteryWork(CosmicMission m, (MasteryCraftAction Action, string Reason) decision)
    {
        var (action, why) = decision;
        if (action == MasteryCraftAction.Craft) return false;
        if (action == MasteryCraftAction.Wait)
        {
            Status = L("Waiting for the mission details");
            Wait(0.3);
            return true;
        }
        crafter.Release("Tool Mastery crafting ended");
        if (action == MasteryCraftAction.Leave) { Finish(why, true); return true; }
        // The run's time limit, below the first target: the mission stays under way for the player (Finish says so).
        if (action == MasteryCraftAction.Stop)
        {
            Finish(L($"Stopped after {Settings.TimeLimitMinutes} minutes, as set, before {m.Label} reached its first target ({craftMastery!.Score:N0} points); it's left running."), false);
            return true;
        }
        var score = craftMastery!.Score;
        if (m.MasteryStage(score) < CosmicMission.TopMasteryStage && Settings.Goal == CosmicGoal.SelectedMissions)
            incompleteMastery = incompleteMastery.Add(m.Id);
        Log(L($"{m.Label}: {why} ({score:N0} points)."), action == MasteryCraftAction.Abandon);
        if (action == MasteryCraftAction.Report) Go(Step.Report);
        else
        {
            incompleteMastery = incompleteMastery.Add(m.Id);
            StartAbandon(why, finish: false);
        }
        return true;
    }

    private void TickCraft()
    {
        // Check before every synthesis, including repeats. Let a craft already started settle its receipt.
        if ((craftMastery != null || crafter.MidCraft && !crafter.SynthesisUnderWay) && WaitForCraftMission(Mission!)) return;
        if (craftMastery is { SynthesisWasStarted: false } preparing && !crafter.SynthesisUnderWay && !crafter.Finished)
        {
            if (stopAfterCraft) { Finish(L("Stopped."), false); return; }
            var score = Game.Cosmic.Score;
            var plannedSeconds = crafter.PlannedActionCount * Math.Max(3, core.Config.Timings.SecondsPerAction);
            if (EndMasteryWork(Mission!, preparing.BeforeSynthesis(score, CraftTimeLeft(Mission!, score), plannedSeconds, DateTime.UtcNow, TimeUp()))) return;
        }
        crafter.Tick();
        if (craftMastery != null && crafter.SynthesisUnderWay) craftMastery.SynthesisStarted(DateTime.UtcNow);
        if (!Stopping) Status = crafter.Status.Length > 0 ? crafter.Status : L("Crafting");
        if (stopAfterCraft && (crafter.IsPaused || craftMastery != null && crafter.Finished)) { Finish(L("Stopped."), false); return; }
        if (!crafter.Finished) return;
        if (crafter.Failure is { } why)
        {
            // Leave this mission with the player, rather than reporting it or spending another attempt.
            if (crafter.ResultNeedsReview) { Finish(why, true); return; }
            // Something to show for it: report that much; otherwise give the mission up.
            if (craftMastery != null)
            {
                craftFailed = true;
                incompleteMastery = incompleteMastery.Add(Mission!.Id);
                craftMastery.Finished(DateTime.UtcNow, why);
                Go(Step.MasteryScore);
                return;
            }
            if (Game.Cosmic.Rank > Tier.None)
            {
                Log(L($"Crafting stopped early: {why} Reporting what's done."), true);
                craftFailed = true;
                Go(Step.Report, 1);
                return;
            }
            StartAbandon(L($"Crafting stopped: {why}"), finish: true);
            return;
        }
        steadyHandLeft = Math.Max(0, steadyHandLeft - crafter.SteadyHandUsed);
        if (crafter.MiracleUsed > 0) miracleUsed = true;
        miracleLeft = Math.Max(0, miracleLeft - crafter.MiracleUsed);
        if (craftMastery != null)
        {
            craftMastery.Finished(DateTime.UtcNow);
            Go(Step.MasteryScore);
            return;
        }
        // Short of gold with supplies left: one more of the final item (score adds up per item), while it still adds.
        if (Mission is { } more && !more.Is(MissionKind.TwoClass) && Game.Cosmic.ActiveMission == more.Id && Game.Cosmic.Rank < Tier.Gold)
        {
            var score = Game.Cosmic.Score;
            var rose = score > roundScore;
            DebugLog.Write("cosmic", $"after the crafts: rank {Game.Cosmic.Rank}, score {score} (was {roundScore}), extra crafts {extraCrafts}, time left {CraftTimeLeft(more, score):0} s, Steady Hand left {steadyHandLeft}");
            roundScore = score;
            if (rose && extraCrafts < MaxExtraCrafts && OneMore(more) is { Count: > 0 } jobs)
            {
                extraCrafts++;
                Log(L($"{Game.Cosmic.Rank} so far ({score:N0}); supplies are left, so crafting another for gold."), false);
                crafter.Begin(jobs);
                return;
            }
        }
        if (Mission is { } tc && tc.Is(MissionKind.TwoClass))
        {
            if (Game.Cosmic.ActiveMission != tc.Id) { Go(Step.Report, 0.5); return; }
            var score = Game.Cosmic.Score;
            var rose = score > roundScore;
            roundScore = score;
            if (Game.Cosmic.Rank < Tier.Gold && rose && rounds < MaxRounds && CraftTimeLeft(tc, score) > RoundSeconds && !TimeUp())
            {
                Log(L($"Round {rounds} done: {Game.Cosmic.Rank.Word()} so far ({score:N0}), going round again for gold."), false);
                StartRound(tc);
                return;
            }
        }
        Go(Step.Report, 1.5);
    }

    /// <summary>
    /// The crafts for one more of a mission's final item (with the steps in between), when the Cosmopouch still holds
    /// the supplies for it; empty otherwise (and for missions of several different items).
    /// </summary>
    private List<CraftJob> OneMore(CosmicMission m)
    {
        if (m.Final is not { } final || m.Targets.Select(t => t.ItemId).Distinct().Count() > 1 || core.Plans.Catalog == null) return [];
        var single = m with { Targets = new[] { new MissionTarget(final.ItemId, 1) } };
        var crafts = CosmicPicker.Crafts(single);
        var supplies = 0;
        for (var i = 0; i < m.Steps.Count; i++)
            if (m.Steps[i].IngredientId == m.SuppliedItem) supplies += crafts[i] * m.Steps[i].IngredientAmount;
        // The supplies can sit in the bags or the Cosmopouch: both count.
        var have = m.SuppliedItem == 0 ? 0 : GameState.BagCount(m.SuppliedItem);
        DebugLog.Write("cosmic", $"one more {final.ItemId}: {supplies} of {m.SuppliedItem} needed, {have} at hand (pouch {GameState.PouchCount(m.SuppliedItem)})");
        if (m.SuppliedItem == 0 || have < supplies) return [];
        ReadCharges(m);
        // Even a single recipe may have spent its only charge. Price the actual extra
        // batch with the current balance and settings, or keep the score already earned.
        if (RefreshCraftPlan(single)?.CraftPlan is not { } refreshed) return [];
        craftPlan = refreshed;
        var jobs = MissionJobs(single, steadyHandLeft);
        var timings = core.Config.Timings;
        var left = m.TimeLimitSeconds <= 0 ? double.MaxValue : CraftTimeLeft(m, Game.Cosmic.Score);
        return CosmicPicker.CanRepeat(left, ActionCounts(jobs), timings.SecondsPerAction, timings.SecondsBetweenCrafts) ? jobs : [];
    }

    /// <summary>
    /// Allow a compulsory part its share of the mission's charges. The worker tracks actual use and
    /// distributes any Steady Hand left over among the final crafts, odd charges included.
    /// </summary>
    /// <param name="m">The mission, with the targets to craft (one more of the final item: just that one).</param>
    private List<CraftJob> MissionJobs(CosmicMission m, int charges)
    {
        var catalog = core.Plans.Catalog!;
        var batches = CosmicCraftPlan.Batches(m, craftPlan, step => catalog.CosmicRecipe(step.RecipeId) ?? catalog.Recipe(step.RecipeId),
            charges, miracleLeft);
        var jobs = batches.Select(b => new CraftJob(b.Recipe, b.Crafts, true, null, Cosmic: true, SteadyHand: b.SteadyHand,
            UseConsumables: Settings.EatsConsumables || eatForMission, MaterialMiracle: b.MaterialMiracle, ShareSteadyHand: b.ShareSteadyHand)).ToList();
        DebugLog.Write("cosmic", $"crafts of {m.Id}: [{string.Join(", ", jobs.Select(j => $"{j.Recipe.RecipeId}x{j.Crafts} Steady Hand {j.SteadyHand}{(j.ShareSteadyHand ? " shared" : "")}, Material Miracle {j.MaterialMiracle}"))}]");
        return jobs;
    }

    /// <summary>A two-class round: the gatherer's gearset, the material for one craft, then the crafter crafts it.</summary>
    private void StartRound(CosmicMission m)
    {
        rounds++;
        if (GameState.CurrentJob != m.ClassJob)
        {
            classJob = m.ClassJob;
            afterSwitch = () => StartRound2(m);
            EquipFor(m.ClassJob);
            return;
        }
        StartRound2(m);
    }

    private void StartRound2(CosmicMission m)
    {
        var first = m.Steps[0];
        var crafts = Math.Max(1, CosmicPicker.Crafts(m)[0]);
        gatherer.Begin(m, first.IngredientId, crafts * first.IngredientAmount, runCharacter);
        Go(Step.Gather);
    }

    private void TickGather()
    {
        gatherer.Tick();
        Status = gatherer.Status;
        if (!gatherer.Finished) return;
        if (gatherer.Failure is { } why)
        {
            if (gatherer.Interrupted) { Finish(why, true, missionLeft: false, closeMissionWindows: false); return; }
            if (Game.Cosmic.ActiveMission != Mission!.Id) { Go(Step.Report, 0.5); return; }
            if (gatherer.FailureKind.AfterTwoClassFailure(Game.Cosmic.Rank > Tier.None) == StellarResult.Report) { Log(L($"{why} Reporting what's done."), true); craftFailed = true; Go(Step.Report, 1); return; }
            StartAbandon(why, finish: true);
            return;
        }
        BeginCraft(Mission!);
    }

    /// <summary>A gatherer's or fisher's own mission, just taken (or carried on with): gathered or fished until it's time to report or give up.</summary>
    private void BeginStellar(CosmicMission m)
    {
        missionStarted = DateTime.UtcNow;
        creditsBefore = Game.Cosmic.Credits;
        reportSent = false;
        reportedTier = Tier.None;
        gatherFailed = false;
        // Carried on with: the time limit counts from now, the latest it can end (the game's timer is used when there is one).
        if (resumed) DebugLog.Write("cosmic", $"carried-on mission {m.Id}: its time left counts from now unless the game's timer can be read");
        Worker(m).Begin(m, missionStarted, !resumed, runCharacter);
        Go(Step.Stellar);
    }

    private void TickStellar()
    {
        var m = Mission!;
        var worker = Worker(m);
        worker.Tick();
        Status = worker.Status;
        if (!worker.Finished) return;
        DebugLog.Write("cosmic", $"own mission {m.Id} ended: {worker.Outcome} ({worker.Reason}), score {Game.Cosmic.Score}, rank {Game.Cosmic.Rank}, {worker.Progress}");
        if (worker.Outcome == StellarResult.Interrupted)
        {
            Finish(worker.Reason, true, missionLeft: false, closeMissionWindows: false);
            return;
        }
        if (Game.Cosmic.ActiveMission != m.Id) { Go(Step.Report, 0.5); return; }
        switch (worker.Outcome)
        {
            case StellarResult.Report:
                Log(L($"{m.Label}: {worker.Reason}."), false);
                Go(Step.Report, 0.5);
                return;
            case StellarResult.Abandon:
                StartAbandon(L($"{m.Label}: {worker.Reason}."), finish: false, record: true);
                return;
            default:
                // The loop's own problem (travel, the route, a stand, a window): not a run of the mission to learn from.
                var why = worker.Failure ?? (m.IsFisherMission ? L("Fishing stopped.") : L("Gathering stopped."));
                gatherFailed = true;
                if (Game.Cosmic.CanReport(m)) { Log(L($"{why} Reporting what's done."), true); Go(Step.Report, 1); return; }
                StartAbandon(why, finish: true);
                return;
        }
    }

    /// <summary>Gives the mission up once nothing's in the way (a window, a scene, an action under way); then the loop goes on, or ends.</summary>
    /// <param name="record">A gatherer mission's stop rule gave it up: its record notes the run (with the score it had now).</param>
    private void StartAbandon(string why, bool finish, bool record = false)
    {
        abandonWhy = why;
        finishAfterAbandon = finish;
        recordAbandon = record;
        reportedScore = (int)Game.Cosmic.Score;
        Go(Step.Abandon);
    }

    private void TickAbandon()
    {
        var m = Mission;
        if (m is { IsCraft: true, Mastery: true } && craftMastery != null && WaitForCraftMission(m, closing: true)) return;
        if (m == null || Game.Cosmic.ActiveMission != m.Id)
        {
            if (m != null && m.IsOwnMission && !m.Mastery && recordAbandon && !resumed)
            {
                if (!Settings.Records.TryGetValue(m.Id, out var record)) Settings.Records[m.Id] = record = new MissionRecord();
                record.AddGatherRun(Tier.None, reportedScore, (DateTime.UtcNow - missionStarted).TotalSeconds);
                core.Config.Save();
            }
            recordAbandon = false;
            Mission = null;
            resumed = craftFailed = gatherFailed = false;
            ResetMeasure();
            if (finishAfterAbandon) { Finish(L($"{abandonWhy} The mission was abandoned."), true, missionLeft: false); return; }
            Log(L($"{abandonWhy} The mission was abandoned."), true);
            Go(Step.Choose, 1.5);
            return;
        }
        if (deadline != default && DateTime.UtcNow < deadline) { Wait(0.3); return; }
        // An own mission given up by its stop rules that has a medal by now (it can come a moment late): reported instead.
        // A crafter's Master mission is checked on every try, right before abandoning: a late score may bring its first target.
        if ((m.IsOwnMission && recordAbandon && tries == 0 || m is { IsCraft: true, Mastery: true }) && Game.Cosmic.CanReport(m))
        {
            Log(L($"{m.Label} reached its reporting target."), false);
            recordAbandon = false;
            Go(Step.Report, 0.5);
            return;
        }
        if (Game.Cosmic.AbandonBlocker(m.IsOwnMission) is { } blocked)
        {
            if (clearWaitSince == default) clearWaitSince = DateTime.UtcNow;
            if (DateTime.UtcNow - clearWaitSince > TimeSpan.FromSeconds(ClearWaitSeconds))
            {
                Finish(L($"{abandonWhy} Couldn't abandon the mission \"{m.Name}\": {blocked}."), true);
                return;
            }
            Status = L($"Waiting to abandon the mission: {blocked}");
            Wait(0.5);
            return;
        }
        clearWaitSince = default;
        if (++tries > 3) { Finish(L($"{abandonWhy} Couldn't abandon the mission \"{m.Name}\"."), true); return; }
        Status = L("Abandoning the mission");
        DebugLog.Write("cosmic", $"abandoning {m.Id}: {abandonWhy} (score {Game.Cosmic.Score}, rank {Game.Cosmic.Rank}, noted as a run {recordAbandon})");
        Game.Cosmic.Abandon(m.IsOwnMission);
        deadline = DateTime.UtcNow.AddSeconds(5);
        Go(Step.Abandon, 0.5, keepDeadline: true);
    }

    /// <summary>The board's gatherer missions with their estimate against gold, for the first runs' debug log.</summary>
    private void LogGatherJudgements(IEnumerable<CosmicMission> missions)
    {
        foreach (var m in missions)
        {
            var input = m.Goal.Estimable() ? module.Planner.EstimateInput(m) : null;
            var estimate = input != null ? MissionScore.Estimate(input) : null;
            var record = module.Planner.Record(m.Id);
            DebugLog.Write("cosmic", $"gatherer {m.Id} {m.Label} {m.Goal}: gold {m.Gold}, silver {m.Silver}, bronze {m.Bronze}"
                                     + (estimate != null ? $", estimate {estimate.Score:0} in {estimate.Visits} visits ({estimate.Seconds:0} s; GP {input!.MaxGp}, boon {input.BoonChance}%, attempts {input.Attempts}, "
                                                           + $"hop {input.TravelSeconds:0.0} s, learned [{string.Join(",", input.Learned.Keys)}], first visit {estimate.FirstVisit.Points:0} points)" : "")
                                     + (record is { Recent.Count: > 0 } r ? $", runs [{string.Join(",", r.Recent.Select(x => $"{x.Tier}:{x.Score}"))}]" : ", untried")
                                     + $" -> {module.Planner.JudgeGatherer(m).Tier} ({module.Planner.JudgeGatherer(m).Reason})");
        }
    }

    /// <summary>
    /// Before a chain or boon mission: full GP first (the estimate counts on it), drinking a cordial when that's on, for
    /// at most <see cref="GpWaitSeconds"/>. True once it's time to take the mission.
    /// </summary>
    private bool WaitForGp()
    {
        if (Services.Objects.LocalPlayer is not { } p) return false;
        if (gpWaitSince == default) gpWaitSince = DateTime.UtcNow;
        var waited = (DateTime.UtcNow - gpWaitSince).TotalSeconds;
        if (p.CurrentGp >= p.MaxGp || waited > GpWaitSeconds)
        {
            gpReady = true;
            DebugLog.Write("cosmic", $"GP before the mission: {p.CurrentGp} of {p.MaxGp} after {waited:0} s");
            return true;
        }
        if (core.Config.Run.UseCordials && !Services.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Mounted]
            && Core.Logic.Gathering.GpBudget.Pick(Cordials.Ready(), (int)p.CurrentGp, (int)p.MaxGp, (int)p.MaxGp) is { } cordial && Cordials.Drink(cordial))
        {
            Log(L($"Drank a {Cordials.Name(cordial)} (+{cordial.Gp} GP) before the mission."), false);
            Wait(1.5);
            return false;
        }
        Status = L($"Waiting for full GP before the mission ({p.CurrentGp} of {p.MaxGp})");
        Wait(1);
        return false;
    }

    private void Report()
    {
        var m = Mission!;
        if (m.IsCraft && m.Mastery && craftMastery != null && WaitForCraftMission(m, closing: true)) return;
        if (Game.Cosmic.ActiveMission != m.Id)
        {
            if (!reportSent)
            {
                // Gone before the loop reported it (its time ran out, or it was ended by hand): nothing to note.
                Log(L($"\"{m.Name}\" ended before it was reported."), true);
                ResetMeasure();
                Mission = null;
                resumed = craftFailed = gatherFailed = false;
                Go(Step.Choose, 1.5);
                return;
            }
            // Reported: the class's research and score are read a moment later, once the game has counted them.
            if (measureAt == default) { measureAt = DateTime.UtcNow.AddSeconds(1.5); Wait(1.5); return; }
            var gained = Game.Cosmic.Credits - creditsBefore;
            var (research, scoreGained) = Brought(m);
            var seconds = (DateTime.UtcNow - missionStarted).TotalSeconds;
            var tier = reportedTier;
            if (!resumed)
            {
                if (!Settings.Records.TryGetValue(m.Id, out var record)) Settings.Records[m.Id] = record = new MissionRecord();
                // Noted without the gold count's bonus, which depends on the golds before it, not on the mission.
                var bonus = tier == Tier.Gold && CosmicPicker.KeepsStreak(m.Rank) && streakBefore >= 0 ? CosmicPicker.StreakBonus(streakBefore % 6 + 1) : 0;
                if (bonus > 0) DebugLog.Write("cosmic", $"gold count {streakBefore} -> {Game.Cosmic.GoldStreak}: +{bonus:P0} on {gained} Cosmocredits, noted as {gained / (1 + bonus):0}");
                // With Material Miracle the tier says what the rotation and its conditions came to together: noted apart.
                var quality = craftFailed || !m.IsCraft ? 0 : crafter.LastPlannedQuality;
                // A full wallet cut the pay short: it says nothing about the mission's reward.
                var creditsKnown = Game.Cosmic.Credits < Planets.CosmocreditCap;
                if (!creditsKnown) DebugLog.Write("cosmic", $"Cosmocredits at the cap: {gained} not noted as {m.Id}'s pay");
                if (m.Mastery) record.AddMasteryReward(Math.Max(0, gained), seconds, scoreGained, creditsKnown);
                else
                {
                    record.Add(tier, (int)Math.Round(Math.Max(0, gained) / (1 + bonus)), seconds, miracleUsed ? 0 : quality, scoreGained, creditsKnown);
                    if (miracleUsed) record.AddMiracle(tier, quality);
                }
                if (m.IsOwnMission && !m.Mastery && !gatherFailed) record.AddGatherRun(tier, reportedScore, seconds);
            }
            // Tool Mastery: the game keeps no best stage, so the one reported is noted (resumed runs count too: the score is the game's).
            if (m.Mastery)
            {
                var mastery = Settings.Selection.MasteryHistory.Report(runCharacter, m, reportedScore);
                DebugLog.Write("cosmic", $"Tool Mastery {m.Id}: score {reportedScore}, stage {m.MasteryStage((uint)Math.Max(0, reportedScore))}, best {mastery.BestStage}, unread {mastery.Unread}");
                // A crafter needs a confirmed second target. Gathering keeps its existing unread-score rule.
                if (reportedScore <= 0)
                {
                    if (m.IsCraft) incompleteMastery = incompleteMastery.Add(m.Id);
                    Log(m.IsCraft ? L($"{m.Label}: its mastery score couldn't be read. Its tick stays set.")
                        : L($"{m.Label}: its mastery score couldn't be read, so it counts as done under Selected missions; tick it to do it again."), true);
                }
            }
            resumed = craftFailed = gatherFailed = false;
            Missions++;
            side.ReportedMission();
            if (tier == Tier.Gold) Golds++;
            if (!m.Mastery && MissionSelection.ReachedInFull(m, tier, reportedScore)) Settings.Selection.GoldReached(m.Id);
            var below = !m.Mastery && tier < expected;
            var note = below ? L($" (expected {expected.Word()}; noted for next time)") : "";
            var scoreText = scoreGained is > 0 ? L($", +{scoreGained:N0} class score") : "";
            var result = m.Mastery ? L($"{m.Label}, score {reportedScore:N0} (Tool Mastery)")
                : m.IsOwnMission ? L($"{tier.Name()}: {m.Label} (score {reportedScore:N0})") : L($"{tier.Name()}: {m.Label}");
            Log(L($"{result}, +{Math.Max(0, gained):N0} Cosmocredits{research}{scoreText} in {seconds / 60:0.0} min{note}."), below);
            core.Config.Save();
            emptyBoards.Clear();
            // Another class did a mission: the ones resting get another look, with their boards' fillers counted afresh.
            foreach (var c in module.Planner.Resting.Keys.Where(c => c != m.ClassJob).ToList())
            {
                module.Planner.Resting.Remove(c);
                fillers[c] = 0;
            }
            measureAt = default;
            Mission = null;
            if (stopAfterCraft) { Finish(L("Stopped."), false); return; }
            Go(Step.Choose, 1.5);
            return;
        }
        if (deadline != default && DateTime.UtcNow < deadline) { Wait(0.3); return; }
        // Only with nothing in the way: no gathering window, nothing under way, no scene, and bronze at least.
        if (Game.Cosmic.ReportBlocker(m.IsOwnMission, m) is { } blocked)
        {
            if (clearWaitSince == default)
            {
                clearWaitSince = DateTime.UtcNow;
                DebugLog.Write("cosmic", $"report of {m.Id} waits: {blocked}");
            }
            if (DateTime.UtcNow - clearWaitSince > TimeSpan.FromSeconds(ClearWaitSeconds))
            {
                Finish(L($"Couldn't report the mission \"{m.Name}\": {blocked}."), true);
                return;
            }
            Status = L($"Waiting to report: {blocked}");
            Wait(0.5);
            return;
        }
        clearWaitSince = default;
        // A crafting mission done with every craft but still under bronze: reporting it earns nothing (and a send the game
        // ignores would end the run). After a moment for the score to settle, it is abandoned instead.
        if (m.IsCraft && !m.Mastery && Game.Cosmic.ActiveMission == m.Id && Game.Cosmic.Rank == Tier.None)
        {
            if (belowBronzeSince == default) belowBronzeSince = DateTime.UtcNow;
            if (DateTime.UtcNow - belowBronzeSince < TimeSpan.FromSeconds(3)) { Wait(0.5); return; }
            belowBronzeSince = default;
            belowBronze.Add(m.Id);
            StartAbandon(L("Below bronze after the crafts; it's left out for the rest of this run."), finish: false);
            return;
        }
        belowBronzeSince = default;
        if (++tries > 4) { Finish(L($"Couldn't report the mission \"{m.Name}\"."), true); return; }
        reportedTier = m.Mastery ? Tier.None : Game.Cosmic.Rank;
        reportedScore = (int)(m.IsCraft && m.Mastery ? Math.Max(craftMastery?.Score ?? 0, Game.Cosmic.Score) : Game.Cosmic.Score);
        Status = L("Reporting");
        reportSent |= Game.Cosmic.Report(m.IsOwnMission, m);
        deadline = DateTime.UtcNow.AddSeconds(5);
        Go(Step.Report, 0.5, keepDeadline: true);
    }

    private void TickCritical()
    {
        critical.Tick();
        if (!Stopping || !Crafting) Status = critical.Status;
        if (stopAfterCraft && (crafter.IsPaused || critical.Recovering != null))
        {
            // The craft the stop waited for failed: waiting for the mission to clear could take its whole time limit.
            if (critical.Recovering is { } why) Log(why, true);
            Finish(L("Stopped."), false);
            return;
        }
        if (!critical.Done) return;
        if (critical.Failure is { } problem) { Finish(problem, true, closeMissionWindows: false); return; }
        if (critical.Completed) { Missions++; emptyBoards.Clear(); }
        Log(critical.Status, false);
        Mission = null;
        Go(Step.Choose, 1);
    }

    private bool BeginSide(bool mech, bool search)
    {
        if (!(mech || search) || !side.TryStart(mech, Settings.ApplyAsPilot, search)) return false;
        sideEndedAt = mechResumeSince = default;
        Mission = null;
        Status = side.Status;
        Log(Status, false);
        sideReadWait = new();
        Go(Step.SideActivity);
        return true;
    }

    private void TickSideActivity()
    {
        side.Tick();
        Status = side.Status;
        if (!side.Done) return;
        if (sideEndedAt == default)
        {
            Log(Status, side.Failure != null);
            sideEndedAt = DateTime.UtcNow;
        }
        if (Settings.PendingPurchase != null && Settings.PurchaseOwner != runCharacter)
        {
            Finish(L("The character who started the exchange must check its receipt."), true, closeMissionWindows: false);
            return;
        }
        var unreadable = side.RecoveryUnreadable;
        if (sideReadWait.Pending(DateTime.UtcNow, !unreadable)) { Status = L("Waiting for the side activity to load"); return; }
        if (unreadable) { Finish(L("The side activity could not be read in time."), true, closeMissionWindows: false); return; }
        if ((SettlePurchase() ?? side.RecoveryProblem()) is { } problem) { Finish(problem, true, closeMissionWindows: false); return; }
        if (side.WaitingForExit)
        {
            if (TimeUp()) { Finish(L($"Stopped after {Settings.TimeLimitMinutes} minutes, as set."), false); return; }
            if (DateTime.UtcNow - sideEndedAt >= TimeSpan.FromMinutes(20))
            { Finish(L("The game still shows your mech operation as active. Check its mission window."), true); return; }
            Status = L("Waiting for the current mech operation to end");
            Wait(1);
            return;
        }
        Go(Step.Choose, 1);
    }

    private bool craftFailed;

    // ------------------------------------------------------------------ buying

    private CosmicShopItem? Item(CosmicWish w) => Data?.Shop.FirstOrDefault(x => x.ItemId == w.ItemId);

    /// <summary>Sold where the loop is: the Cosmocredit trader's stock anywhere, Drone Modules only on their planet.</summary>
    private bool BuyableHere(CosmicWish w)
        => Item(w) is { } item && (item.Planet == null || item.Planet == Game.Cosmic.CurrentPlanet);

    /// <summary>
    /// The shopping list's items that what's at hand pays for now (each in its own currency), in list order: whole,
    /// and, for one whose whole count costs more than its currency holds at its cap, as many as it pays for.
    /// </summary>
    private List<CosmicWish> Affordable()
    {
        var budget = new Dictionary<uint, int>();
        var list = new List<CosmicWish>();
        foreach (var w in Settings.Shopping)
        {
            if (!BuyableHere(w) || Item(w) is not { } item) continue;
            if (!budget.TryGetValue(item.Currency, out var have)) have = GameState.CurrencyCount(item.Currency);
            var count = ExchangeBalance.Affordable(w.Count, item.Count, item.Cost, have);
            if (count == 0) continue;
            budget[item.Currency] = have - (int)ExchangeBalance.CostFor(count, item.Count, item.Cost);
            list.Add(new CosmicWish { ItemId = w.ItemId, Count = count });
        }
        return list;
    }

    /// <summary>The top crafter and gatherer materia, one of each in turn, down to <see cref="MateriaFloor"/> Cosmocredits.</summary>
    private List<CosmicWish> MateriaOrders(int credits)
    {
        var materia = Data!.TopMateria;
        if (materia.Count == 0) return new List<CosmicWish>();
        var budget = credits - MateriaFloor;
        var counts = new int[materia.Count];
        for (var i = 0; budget >= materia[i % materia.Count].Cost; i++)
        {
            budget -= materia[i % materia.Count].Cost;
            counts[i % materia.Count]++;
        }
        return materia.Select((m, i) => new CosmicWish { ItemId = m.ItemId, Count = counts[i] }).Where(w => w.Count > 0).ToList();
    }

    private void StartBuying(List<CosmicWish> wishes, string why)
    {
        var data = Data!;
        var planet = Game.Cosmic.CurrentPlanet ?? CosmicPlanner.TargetPlanet(Settings) ?? Planet.SinusArdorum;
        var here = Interact.Nearest(ObjectKind.EventNpc, id => CosmicData.TraderIds.Contains(id));
        var orders = new List<BookOrder>(1);
        foreach (var w in wishes)
        {
            if (data.Shop.FirstOrDefault(x => x.ItemId == w.ItemId) is not { } item) continue;
            if (core.Plans.Catalog is not { } catalog || CosmicExchange.Offer(item, planet, catalog, here?.BaseId) is not { } offer) continue;
            // One receipt at a time, including when a long shopping list needs several visits.
            var outputs = Math.Min(Math.Max(1, w.Count), 99 * item.Count);
            orders.Add(new BookOrder(item.ItemId, offer, outputs));
            buying = item;
            break;
        }
        if (orders.Count == 0) { Finish(L("Nothing on the list could be bought from the Cosmocredit trader."), true); return; }
        Game.Cosmic.CloseBoard();
        Log(why + ".", false);
        creditsBeforeBuying = Game.Cosmic.Credits;
        buyer.Begin(orders);
        Go(Step.Buy);
    }

    private void TickBuy()
    {
        buyer.Tick();
        Status = buyer.Status;
        if (!buyer.Finished) return;
        spent += Math.Max(0, creditsBeforeBuying - Game.Cosmic.Credits);
        var receipt = SettlePurchase();
        if (buyer.Failure is { } why) { Finish(why, true); return; }
        if (receipt != null) { Finish(receipt, true); return; }
        buying = null;
        core.Config.Save();
        if (Settings.Goal == CosmicGoal.ShoppingList && Settings.Shopping.Count == 0) { FinishAfterFortunes(L("Bought everything on the shopping list.")); return; }
        Go(Step.Choose, 1);
    }

    private bool SavePurchase(int owned, int balance, int count)
    {
        if (buying is not { } item || Settings.PendingPurchase != null || !Services.PlayerState.IsLoaded || Services.PlayerState.ContentId == 0) return false;
        Settings.PendingPurchase = new(item.ItemId, item.Currency, owned, balance, item.Count, item.Cost, count);
        Settings.PurchaseOwner = Services.PlayerState.ContentId;
        core.Config.Save();
        return true;
    }

    private string? SettlePurchase()
    {
        if (Settings.PendingPurchase is not { } receipt) return null;
        if (!Services.PlayerState.IsLoaded || Settings.PurchaseOwner != Services.PlayerState.ContentId)
            return L("The character who started the exchange must check its receipt.");
        if (!receipt.Received(GameState.ReceivedCount(receipt.Item), GameState.CurrencyCount(receipt.Currency)))
            return L("Check the last planetary exchange in your bags before starting another run.");
        var list = capMateria.Count > 0 ? capMateria : Settings.Shopping;
        if (!ArtifactRun.RecordPurchased(Settings, receipt) && list.FirstOrDefault(w => w.ItemId == receipt.Item) is { } wish)
        {
            wish.Count = Math.Max(0, wish.Count - receipt.Units * receipt.Exchanges);
            if (wish.Count == 0) list.Remove(wish);
        }
        ClearPurchase();
        return null;
    }

    public void ReviewPurchase()
    {
        if (!Active && Services.PlayerState.IsLoaded && Settings.PurchaseOwner == Services.PlayerState.ContentId && SettlePurchase() != null)
            ClearPurchase();
    }

    public void ReviewDrone(ArtifactModule saved)
    {
        if (Active || !Services.Framework.IsInFrameworkUpdateThread || !Services.ClientState.IsLoggedIn || !Services.PlayerState.IsLoaded ||
            Game.Cosmic.CurrentPlanet is not { } planet ||
            Settings.PendingPurchase != null || Settings.ArtifactModules?.Contains(saved) != true ||
            Data?.Shop.Any(i => i.ItemId == saved.Item && i.Planet == planet && i.Dronebits) != true) return;
        var records = ArtifactSearch.Records(planet);
        if (records.Length != 3) return;
        var found = ArtifactSearch.Mark(planet).HasValue || records.Any(id => GameState.BagCount(id) > 0);
        var reviewed = saved.AfterReview(Services.PlayerState.ContentId, saved.Item, GameState.BagCount(saved.Item), found);
        if (reviewed == saved) return;
        Settings.ArtifactModules.Remove(saved);
        if (reviewed != null) Settings.ArtifactModules.Add(reviewed);
        core.Config.Save();
    }

    private void ClearPurchase()
    {
        Settings.PendingPurchase = null;
        Settings.PendingArtifactModule = false;
        Settings.PurchaseOwner = 0;
        core.Config.Save();
    }

    // ------------------------------------------------------------------ fortunes

    /// <summary>Draws the planet's credits; then goes on (<paramref name="thenFinish"/> null) or finishes with that.</summary>
    private void StartFortunes(Planet planet, string? thenFinish)
    {
        Game.Cosmic.CloseBoard();
        finishAfterFortunes = thenFinish;
        Log(L($"Drawing cosmic fortunes with {planet.Name()} credits."), false);
        fortunes.Begin(planet);
        Go(Step.Fortunes);
    }

    /// <summary>Finishes, drawing the planet's credits first when Cosmic Fortunes is on and there's enough for a draw.</summary>
    private void FinishAfterFortunes(string reason)
    {
        if (Settings.Has(CosmicExtra.CosmicFortunes) && !fortunesBroken && Game.Cosmic.CurrentPlanet is { } p && FortuneDrawer.CanDraw(p))
        {
            StartFortunes(p, reason);
            return;
        }
        Finish(reason, false, goHome: true);
    }

    /// <summary>
    /// Before a crafter takes a mission: to the crafting place on this planet, when one is ticked and the character isn't
    /// there (the Places page's rules, always on this planet: never off it to craft). Without one it crafts where it
    /// stands, as before: no monsters attack on the planets. The mission's time starts once it's taken, so the walk
    /// comes first. True when the walk set off.
    /// </summary>
    private bool ToCraftingPlace()
    {
        if (placeTried || !ClassJobs.IsCrafter(classJob)) return false;
        placeTried = true;
        var (at, place) = PlaceChooser.ForCrafting(core, cosmic: true, skip: placesFailed);
        if (at != CraftAt.Place || place == null || !home.BeginSpot(place, p => p.CraftHere)) return false;
        placeGoing = place.Id;
        Log(L($"Going to the crafting place ({PlaceWords.Describe(place)}) before taking the mission."), false);
        Status = L("Going to the crafting place");
        Go(Step.ToPlace);
        return true;
    }

    private void TickToPlace()
    {
        home.Tick();
        Status = home.Status.Length > 0 ? home.Status : L("Going to the crafting place");
        if (!home.Finished) return;
        if (home.Dropped)
        {
            // Removed or unticked on the Places page on the way: the rules choose again.
            Log(L("The crafting place was removed or unticked on the way; choosing again."), false);
            placeTried = false;
        }
        else if (home.Failure is { } why)
        {
            placesFailed.Add(placeGoing);
            Log(L($"Couldn't get to the crafting place: {why} It's skipped for the rest of this session; crafting here instead."), true);
        }
        Go(Step.OpenBoard, 0.5);
    }

    private void TickHome()
    {
        home.Tick();
        Status = home.Status.Length > 0 ? home.Status : L("Heading back");
        if (!home.Finished) return;
        if (home.Failure is { } why) Log(L($"Couldn't get back: {why}"), true);
        var reason = finishAfterHome ?? L("Done.");
        finishAfterHome = null;
        Finish(reason, false);
    }

    private void TickFortunes()
    {
        fortunes.Tick();
        Status = fortunes.Status;
        if (!fortunes.Finished) return;
        if (fortunes.Failure != null)
        {
            // Without draws the credits would go over the cap again right away: don't try again this run.
            fortunesBroken = true;
            // His menu can still be up, and the character busy with it.
            if (fortunes.StillLeaving()) return;
        }
        if (fortunes.Failure == null && fortunes.Draws == 0 && Game.Cosmic.CurrentPlanet is { } p
            && GameState.CurrencyCount(p.CreditItem()) >= Planets.PlanetCreditCap - FortuneDrawer.Price)
        {
            Log(L("Cosmic Fortunes: no fortune could be drawn; leaving them for this run."), true);
            fortunesBroken = true;
        }
        if (fortunes.Failure is { } why)
        {
            Log(L($"Cosmic Fortunes: {why}"), true);
            fortunes.Cancel();
        }
        if (finishAfterFortunes is { } reason) { finishAfterFortunes = null; Finish(reason, false, goHome: true); return; }
        Go(Step.Choose, 1);
    }

    // ------------------------------------------------------------------ helpers

    private bool TimeUp() => Settings.TimeLimitMinutes > 0 && DateTime.UtcNow - startedAt >= TimeSpan.FromMinutes(Settings.TimeLimitMinutes);

    private string? CompletedGoal(int credits, CosmicPlan? classes)
    {
        if (TimeUp()) return L($"Stopped after {Settings.TimeLimitMinutes} minutes, as set.");
        return Settings.Goal switch
        {
            CosmicGoal.Cosmocredits when credits >= Math.Min(Settings.CreditsTarget, Planets.CosmocreditCap - CapMargin)
                => L($"Goal reached: {credits:N0} Cosmocredits."),
            CosmicGoal.ShoppingList when Settings.Shopping.Count == 0 => L("The shopping list is empty."),
            CosmicGoal.ClassLevel when classes?.AllDone == true => L($"Every selected class has reached level {Settings.LevelTarget}."),
            CosmicGoal.Tools when classes?.AllDone == true => L($"Goal reached: every ticked class's tool is at {ToolName(Settings.ToolTarget)} or past it."),
            CosmicGoal.ClassScore when classes?.AllDone == true => L($"Goal reached: every ticked class has {Settings.ScoreTarget:N0} class score or more."),
            CosmicGoal.SelectedMissions when Data != null && Settings.Classes.All(c => SelectedLeft(c).Count == 0) => SelectionDone(),
            _ => null,
        };
    }

    /// <summary>The class's ticked missions still to do on gold, on the planet the loop works on.</summary>
    private List<CosmicMission> SelectedLeft(uint job)
    {
        if (Data is not { } data || CosmicPlanner.TargetPlanet(Settings) is not { } planet) return new List<CosmicMission>();
        var level = core.Plans.Profile?.Job(job)?.Level ?? 0;
        module.Planner.Candidates(data, planet, job, level, Game.Cosmic.Loaded, out var closed);
        var shut = closed.Where(c => c.Reason != CosmicPlanner.ExLeftOut).Select(c => c.Mission.Rank).ToHashSet();
        return MissionSelection.Remaining(data.For(planet, job).Where(m => m.ClassJob == job && !refused.Contains(m.Id) && !belowBronze.Contains(m.Id)), Settings.Selection,
            module.Planner.DoneInFull, shortOfGold, TickProblem, rank => !shut.Contains(rank), runCharacter);
    }

    /// <summary>
    /// Why a ticked mission still isn't taken: a tick overrides the extras, not red alerts, "Leave out EX and EX+ missions",
    /// a missing second class or a Tool Mastery mission's tool short of its final stage.
    /// </summary>
    private string? TickProblem(CosmicMission m) => TickProblem(m, useJournal: false);

    public string? TickProblem(CosmicMission m, bool useJournal)
        => incompleteMastery.Contains(m.Id) ? IncompleteMasteryReason
            : BoardProblem(m, ticked: true, useJournal);

    private bool Ticked(CosmicMission m) => Settings.Goal == CosmicGoal.SelectedMissions && MissionSelection.Listable(m)
        && Settings.Selection.IsSelected(module.Planner.CurrentCharacter, m, module.Planner.DoneInFull(m));

    private string? BoardProblem(CosmicMission m, bool ticked, bool useJournal = false)
    {
        var tool = !m.Is(MissionKind.Master) ? null : useJournal
            ? module.ToolJournal.Reading(m.ClassJob).Record?.Tool?.Held : module.Planner.ToolStage(m.ClassJob);
        return CosmicBoard.RunProblem(m, tool, Settings.EnabledKinds(), Settings.NoExMissions, Settings.Classes, ticked);
    }

    /// <summary>The closing words of "Selected missions": done on gold, and what's ticked but short of gold or still left out.</summary>
    private string SelectionDone()
    {
        var blocked = Data is { } data && CosmicPlanner.TargetPlanet(Settings) is { } planet
            ? Settings.Classes.SelectMany(c => MissionSelection.TickedButBlocked(data.For(planet, c).Where(m => m.ClassJob == c), Settings.Selection,
                module.Planner.DoneInFull, TickProblem, runCharacter)).Distinct().ToList()
            : new List<CosmicMission>();
        if (shortOfGold.Count == 0 && blocked.Count == 0) return L("Every ticked mission reached its target.");
        var parts = new List<string>();
        if (shortOfGold.Count > 0) parts.Add(L($"{shortOfGold.Count} don't reach gold with this gear (see the log)"));
        if (blocked.Count > 0) parts.Add(L($"{MissionSelection.Names(blocked)} could not be taken or finished (see Selected missions)"));
        return L($"Every other ticked mission reached its target. Still ticked: {string.Join("; ", parts)}.");
    }

    /// <summary>The Tool Mastery tab didn't behave like a board tab: it's left alone for the rest of the run.</summary>
    private void MasteryTabFailed(string what)
    {
        if (masteryTabBroken) return;
        masteryTabBroken = true;
        DebugLog.Write("cosmic", $"Tool Mastery tab (button 20) didn't show its missions: {what}; not used again this run");
        Log(L("The board's Tool Mastery tab didn't show its missions; master missions are left out for the rest of this run."), true);
    }

    private string GoalText() => Settings.Goal switch
    {
        CosmicGoal.Cosmocredits => L($"up to {Settings.CreditsTarget:N0} Cosmocredits"),
        CosmicGoal.ShoppingList => L("the shopping list"),
        CosmicGoal.Tools => L($"cosmic tools up to {ToolName(Settings.ToolTarget)}"),
        CosmicGoal.ClassScore => L($"class score up to {Settings.ScoreTarget:N0}"),
        CosmicGoal.ClassLevel => L($"class levels up to {Settings.LevelTarget}"),
        CosmicGoal.SelectedMissions => L("the ticked missions on gold"),
        _ => L("until stopped"),
    } + (Settings.TimeLimitMinutes > 0 ? L($", for at most {Settings.TimeLimitMinutes} minutes") : "");

    /// <summary>A stage's name as players know it, the same for every class ("v0.4", "Cosmic v1.2", "Stellar", "of Stars").</summary>
    public static string ToolName(int stage) => stage switch
    {
        <= 7 => $"v0.{stage + 1}",
        8 => "Cosmic",
        <= 12 => $"Cosmic v1.{stage - 8}",
        13 => "Stellar",
        <= 15 => $"Stellar v1.{stage - 13}",
        16 => "Hyper",
        <= 18 => $"Hyper v1.{stage - 16}",
        _ => "of Stars",
    };

    /// <summary>
    /// The tool and class score goals before the board: wait for the tools' numbers, upgrade any ticked class's tool
    /// that has the research, stop at the goal, then the class and the planet the planner picked (flying there when
    /// it's another). True when it took the step; false: the class is picked and the board comes next.
    /// </summary>
    private bool ChooseByClass(CosmicPlan plan)
    {
        var data = Data!;
        var tools = Settings.Goal == CosmicGoal.Tools;
        var known = Settings.Goal == CosmicGoal.ClassLevel || (tools ? CosmicResearch.Loaded : Settings.Classes.Any(c => c is >= 8 and <= 18 && CosmicResearch.Score(c) >= 0));
        if (!known)
        {
            if (researchSince == default) researchSince = DateTime.UtcNow;
            if (DateTime.UtcNow - researchSince > TimeSpan.FromSeconds(20))
            {
                Finish(tools
                    ? L("The cosmic tools' research didn't show. Open the Cosmic Research window once (on the planet's panel), then start again.")
                    : L("The class scores didn't show. Open the Class Tracker once (on the planet's panel), then start again."), true);
                return true;
            }
            Status = tools ? L("Reading the cosmic tools") : L("Reading the class scores");
            Wait(1);
            return true;
        }
        researchSince = default;

        if (Settings.Goal == CosmicGoal.Tools && data.Tools is { } table)
        {
            var target = Math.Clamp(Settings.ToolTarget, 0, CosmicTools.FinalStage);
            foreach (var c in Settings.Classes.Where(c => c is >= 8 and <= 18).Distinct().OrderByDescending(Settings.Weight))
            {
                if (module.Planner.Barred.ContainsKey(c) || CosmicResearch.Tool(c) is not { } tool || tool.Held >= target || !CosmicTools.Ready(tool, table)) continue;
                var name = CosmicPlanner.JobName(c);
                if (!Settings.UpgradeTools)
                {
                    FinishAfterFortunes(L($"{name}'s tool has all the research for its next stage. Upgrade it at Researchingway, then start again."));
                    return true;
                }
                if (!Settings.UpgradeWithMateria && ToolUpgrade.HasMateria(data, tool))
                {
                    Finish(L($"{name}'s tool has materia melded and is ready to upgrade, which can lose the materia: take the materia out or upgrade it yourself, or turn on \"Upgrade tools that have materia in them\"."), true);
                    return true;
                }
                Game.Cosmic.CloseBoard();
                Log(L($"{name}'s tool has the research for {ToolName(tool.Held + 1)}: upgrading it at Researchingway."), false);
                upgrade.Begin(data, c, Game.Cosmic.CurrentPlanet ?? Planet.SinusArdorum, tool);
                Go(Step.Upgrade);
                return true;
            }
        }

        if (plan.Focus is not { } focus || plan.Planet is not { } where)
        {
            if (plan.Problem != null) { Finish(plan.Problem, true); return true; }
            Status = L("Working out the next class");
            Wait(1);
            return true;
        }
        if (Game.Cosmic.CurrentPlanet != where)
        {
            Game.Cosmic.CloseBoard();
            Log(L($"{CosmicPlanner.JobName(focus)}: going to {where.Name()}, where its missions bring the most."), false);
            BeginTrip(where);
            Go(Step.Travel);
            return true;
        }
        return false;
    }

    private void TickUpgrade()
    {
        upgrade.Tick();
        Status = upgrade.Status;
        if (!upgrade.Finished) return;
        if (upgrade.Failure is { } why)
        {
            // A question left for the player is still open: the run stops there instead of going on with the class left out.
            if (upgrade.LeftQuestion) { Finish(why, true); return; }
            var name = CosmicPlanner.JobName(upgrade.ClassJob);
            // A failure after the tool was upgraded (putting it on, leaving his counter) isn't a failed upgrade: say what happened.
            if (upgrade.Upgraded)
            {
                module.Planner.Barred[upgrade.ClassJob] = L($"its tool was upgraded, but then this went wrong: {why.TrimEnd('.')}");
                Log(L($"{name}'s tool was upgraded, but then this went wrong: {why} {name} is left out for the rest of this run."), true);
            }
            else
            {
                module.Planner.Barred[upgrade.ClassJob] = L($"its tool upgrade didn't go through this run: {why.TrimEnd('.')}");
                Log(L($"{name}'s tool upgrade didn't go through: {why} {name} is left out for the rest of this run."), true);
            }
            Go(Step.Choose, 1);
            return;
        }
        // The new tool changes the class's stats: read the character again before the missions are judged.
        core.Plans.CheckCharacter();
        module.Planner.Replan();
        Go(Step.Choose, 1);
    }

    /// <summary>A mission taken (or carried on with): the Material Miracle uses it lends, none used yet.</summary>
    private void LendMiracle(CosmicMission m)
    {
        miracleLeft = m.Action == StellarAction.MaterialMiracle ? m.ActionCharges : 0;
        miracleUsed = false;
    }

    private void BeginTrip(Planet planet)
    {
        tripTo = planet;
        trip.Begin(planet);
    }

    /// <summary>No tool or score to compare with (a mission the run didn't take itself, or one that's over).</summary>
    private void ResetMeasure()
    {
        toolBefore = null;
        scoreBefore = -1;
        measureAt = default;
        streakBefore = -1;
    }

    /// <summary>What a reported mission brought the class: its research (", research II +60, III +45") and class score.</summary>
    private (string Research, int? Score) Brought(CosmicMission m)
    {
        var text = "";
        if (toolBefore is { } before && CosmicResearch.Tool(m.ClassJob) is { } after && after.Held == before.Held)
        {
            var parts = Enumerable.Range(0, CosmicTools.Types).Where(i => after.Have(i) != before.Have(i))
                .Select(i => $"{CosmicTools.Numeral(i + 1)} {after.Have(i) - before.Have(i):+#;-#}").ToList();
            if (parts.Count > 0) text = L($", research {string.Join(", ", parts)}");
            var expectedResearch = string.Join(", ", m.Reward.Research.Where(g => g.ClassJob == m.ClassJob)
                .Select(g => $"{CosmicTools.Numeral(g.Type)} {g.Amount}x{CosmicPicker.Multiplier(reportedTier)}"));
            DebugLog.Write("tools", $"{m.Id} {reportedTier}: research expected [{expectedResearch}], got [{string.Join(", ", parts)}]; "
                                    + $"stage {after.Held}, now [{string.Join(",", after.Current)}]");
        }
        int? score = null;
        if (scoreBefore >= 0 && CosmicResearch.Score(m.ClassJob) is >= 0 and var now && now >= scoreBefore)
        {
            score = (int)(now - scoreBefore);
            DebugLog.Write("tools", $"{m.Id} {reportedTier}: class score {scoreBefore} -> {now} (+{score}), table {m.Reward.Score}x{CosmicPicker.Multiplier(reportedTier)}{(filler ? ", filler" : "")}");
        }
        toolBefore = null;
        scoreBefore = -1;
        return (text, score);
    }

    /// <summary>Each ticked class's tool and score at the start, with the game's next-stage needs against the shipped table.</summary>
    private void LogTools()
    {
        var table = Data?.Tools;
        foreach (var c in Settings.Classes.Where(c => c is >= 8 and <= 18).Distinct().OrderBy(c => c))
        {
            var tool = CosmicResearch.Tool(c);
            var needs = string.Join(",", Enumerable.Range(1, CosmicTools.Types).Select(t => CosmicResearch.Needed(c, t)));
            var tableNeeds = tool != null && table != null ? string.Join(",", Enumerable.Range(0, CosmicTools.Types).Select(i => table.Required(tool.Held + 1, i))) : "?";
            var raw = CosmicResearch.Raw(c);
            DebugLog.Write("tools", $"class {c}, weight {Settings.Weight(c)}: stage {tool?.Held.ToString() ?? "?"} (open up to {tool?.Unlocked.ToString() ?? "?"}; game {raw.Held}/{raw.Unlocked}), "
                                    + $"research [{(tool == null ? "?" : string.Join(",", tool.Current))}], game needs [{needs}], table needs [{tableNeeds}], score {CosmicResearch.Score(c)}");
        }
        DebugLog.Write("tools", $"goal {Settings.Goal}, tool target {Settings.ToolTarget}, score target {Settings.ScoreTarget}, upgrade {Settings.UpgradeTools}, with materia {Settings.UpgradeWithMateria}");
    }

    private void Log(string text, bool problem)
    {
        log.Add(text, problem);
        Services.Log.Information("[Cosmic] {Text}", text);
        DebugLog.Write("cosmic", (problem ? "[!] " : "") + text);
    }

    private void Go(Step next, double wait = 0, bool keepDeadline = false)
    {
        if (next != step)
        {
            tries = 0;
            clearWaitSince = default;
            DebugLog.Write("cosmic", $"step {step} -> {next}; mission {Game.Cosmic.ActiveMission}, score {Game.Cosmic.Score}, rank {Game.Cosmic.Rank}, job {GameState.CurrentJob}");
        }
        step = next;
        if (!keepDeadline) deadline = default;
        if (wait > 0) Wait(wait);
    }

    private void Wait(double seconds) => waitUntil = DateTime.UtcNow.AddSeconds(seconds);
}
