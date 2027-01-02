using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Combat;
using Provenance.Core.Logic.Crafting;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Run;
using Provenance.Core.Logic.Scrips;
using Provenance.Core.Workers;
using Provenance.Modules.Orders.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Orders.Run;

internal enum RunPhase
{
    Idle,
    Running,
    /// <summary>Pause asked for; waits for the current node, catch or craft to finish.</summary>
    Pausing,
    Paused,
    /// <summary>Stop asked for during a craft; waits for it to finish so no materials are lost.</summary>
    Stopping,
    Finished,
    Stopped,
}

/// <summary>
/// Learn books, take items out of retainers, buy from vendors, gather and fish (crafting while timed
/// nodes and fish windows are closed), then craft the rest.
/// </summary>
internal enum RunStage { Retainers, Learn, Vendors, Hunt, Gather, Craft, TurnIn, Return, ToPlace, CheckPlace, CheckBags, CheckRecipes }

internal sealed record RunLogEntry(DateTime Time, string Text, bool Problem);

/// <summary>
/// A collectable an item from aetherial reduction comes from, as the Run page shows it: the job that gets it, where,
/// what's going on with it now ("up now", "opens in 12 min, at 16:00 ET", why it can't be had), and how many wait in
/// the bags to be reduced.
/// </summary>
internal sealed record ReductionSource(uint ItemId, uint ClassJobId, string Zone, string State, bool Problem, int Waiting);

/// <summary>
/// Runs an order from start to finish. Books first; then gathering and fishing with Provenance's own
/// gatherer and fisher, one at a time (a fish whose window is open first, then nodes, then fish that
/// always bite; a switch waits for the node or catch under way). When only timed nodes and fish windows
/// are left and none opens for a while, it crafts what already can be crafted, handing back shortly
/// before the next window; then everything left is crafted. Watches the stop rules throughout:
/// knock-outs (with retries), a nearly full inventory, plugins going away, duties.
/// </summary>
internal sealed partial class RunEngine : IDisposable, IActivity
{
    /// <summary>The two workers of the gathering stage; only one works at a time (the fisher keeps its ticks while it reels in).</summary>
    private enum Worker { Land, Fish }

    private int MinFreeSlots => core.Config.Security.MinFreeSlots;
    /// <summary>
    /// A materia extraction is under way. It stops by itself before the bags reach <see cref="MinFreeSlots"/>, so the slot
    /// stop waits for it to finish (rather than leaving its window open and the rest of the gear at 100%), then applies.
    /// </summary>
    private bool ExtractingMateria => Gather.ExtractingMateria || Fish.ExtractingMateria || Crafter.ExtractingMateria;
    private int MaxKnockOuts => core.Config.Security.MaxKnockOuts;
    /// <summary>Time, gil and knockouts carried across the orders in this run.</summary>
    private readonly OrderRunLimits limits = new();

    /// <summary>Gil a vendor stop may still spend under the Security tab's limit; null when there's no limit.</summary>
    private long? GilLeft
    {
        get
        {
            var limit = core.Config.Security.MaxGilPerRun;
            if (vendorSpending != null) return vendorSpending.Remaining(limit);
            return limits.GilLeft(limit, GameState.BagCount(1));
        }
    }

    /// <summary>A line in the run log from outside the run (the security checks), through <see cref="ActivityHost.Note"/>.</summary>
    void IActivity.Note(string text) => Add(text, true);
    private static readonly TimeSpan CheckEvery = TimeSpan.FromMilliseconds(500);

    private readonly CoreContext core;
    private readonly PlanService plans;
    private readonly bool hosted;
    private readonly VendorSpending? vendorSpending;
    private readonly Dictionary<IActivity, RecipeProduction> production = new();
    private readonly StartChecks startChecks;

    private readonly List<RunLogEntry> log = new();
    private readonly Queue<uint> toLearn = new();
    /// <summary>Gathered materials used up by crafting during the run; they count as gathered.</summary>
    private GatherStock gathered = new(BagNq);

    private DateTime nextCheck = DateTime.MinValue;
    private bool pausedForDuty;
    private string? pendingStop;
    private bool pendingStopProblem;
    /// <summary>Time actually spent gathering on land and fishing with the rod, for the learned rates.</summary>
    private double landActiveSeconds, fishActiveSeconds;
    private DateTime lastGatherTick;
    /// <summary>Reads the books and tomes of the learning stage, one at a time.</summary>
    private readonly BookReader reading = new();

    /// <summary>Crafting while waiting for timed nodes or fish windows (still in the gather stage).</summary>
    private bool craftingBetween;
    /// <summary>A hand-back to gathering is under way (crafter finishing its craft and leaving the log).</summary>
    private bool yielding;

    /// <summary>Set by an expedition's production: end the run when only closed timed nodes are left for long (see <see cref="HostedWait"/>).</summary>
    internal bool HandBackForWindows { get; set; }
    /// <summary>Set when the run ended to wait elsewhere for a timed node.</summary>
    internal WindowHandBack? WindowHandBack { get; set; }

    /// <summary>The crafter got this run's recipes; never build them twice (ordered items would be crafted again).</summary>
    private bool craftQueueBuilt;
    /// <summary>The crafting place was already gone to (or tried) for this stretch of crafting.</summary>
    private bool placeTried;
    /// <summary>On the way to a safe place between gathering windows.</summary>
    private bool placeBetween;
    private int placeBetweenId;
    private GatheringWait gatheringWait = new();
    /// <summary>Where the trip before crafting goes ("Inn room in Limsa Lominsa", "the Leynode Mnemo aetheryte").</summary>
    private string toPlaceWhat = "the crafting place";
    /// <summary>The place the trip before crafting goes to (a crafting place, or a spot by an aetheryte), to start over after a knock-out.</summary>
    private Core.Logic.SavedPlaces.SavedPlace? toPlace;
    /// <summary>Crafting places a trip failed to reach this session: the rules choose without them from then on.</summary>
    private readonly HashSet<int> placesFailed = new();

    /// <summary>The label the trip to craft meanwhile goes by ("Inn room in Limsa Lominsa", "the Leynode Mnemo aetheryte").</summary>
    private string placeBetweenWhat = "";

    /// <summary>Trip to the next timed node's spawn area while it's still closed.</summary>
    private readonly Travel nodeTrip = new();
    private TimedSpot? tripSpot;
    private GatheringTally? gatheringTally;
    private uint tripItem;
    private DateTime nextTripCheck;
    private readonly HashSet<TimedSpot> tripFailed = new();

    private readonly ExtrasCleanup cleanup;
    private bool cleaning;

    private bool knockedOut;
    private DateTime knockedOutAt;
    private DateTime revivedAt;

    // ------------------------------------------------------------------ gathering and fishing side by side

    /// <summary>Land → fish: after pausing the gatherer, wait this long in case a node it had just pressed opens after all.</summary>
    private static readonly TimeSpan Handover = TimeSpan.FromSeconds(1.5);
    /// <summary>The gatherer's "nothing to gather" counts after this long (it looks again every 3 s, after upkeep).</summary>
    private static readonly TimeSpan LandSettle = TimeSpan.FromSeconds(6);
    /// <summary>The gatherer found nothing although nodes should be up (given up on for a while): look again after this.</summary>
    private static readonly TimeSpan LandRecheck = TimeSpan.FromMinutes(2);
    /// <summary>A catch (or spearfishing node) still going after this long is let go.</summary>
    private static readonly TimeSpan ReelInPatience = TimeSpan.FromMinutes(2);
    /// <summary>After fishing stops with the rod out, the fisher keeps its ticks this long to reel in.</summary>
    private static readonly TimeSpan WindDown = TimeSpan.FromSeconds(30);

    /// <summary>The worker ticked every frame in the gathering stage.</summary>
    private Worker worker = Worker.Land;
    /// <summary>A hand-over to the other worker is under way (the current one finishes its node or catch first).</summary>
    private Worker? switchingTo;
    /// <summary>Land → fish: the gatherer was paused for the hand-over; the fisher starts at this time.</summary>
    private DateTime handoverAt;
    /// <summary>When the gatherer last became the active worker (its "nothing to gather" is stale until it has looked).</summary>
    private DateTime landActiveSince;
    /// <summary>Since when the active gatherer has said nothing can be gathered.</summary>
    private DateTime? landWaitingSince;
    /// <summary>The gatherer found nothing it could do although targets are up: don't hand back to it before this.</summary>
    private DateTime landIdleUntil;
    /// <summary>The fisher was asked to land its catch and reel in (pause, hand-over, end of gathering) at this time.</summary>
    private DateTime? reelInSince;
    /// <summary>The catch took too long and the fisher was told to let it go.</summary>
    private bool reelInHard;
    /// <summary>Even that didn't bring the rod in or close the spearfishing window: the run stops.</summary>
    private bool fisherStuck;
    private DateTime nextQuitPress;
    /// <summary>After fishing stopped with the rod out: the fisher keeps its ticks until this time to reel in.</summary>
    private DateTime fishWindDownUntil;
    /// <summary>A gathering window opened while the fisher works (the gatherer had pressed the node just before).</summary>
    private DateTime? strayNodeSince;
    /// <summary>The worker's tick kept throwing; the run stops with this.</summary>
    private string? workerError;
    private int workerErrors;
    private DateTime workerErrorsSince;
    /// <summary>The fisher got this run's fish (it is only paused, stopped or asked about after that).</summary>
    private bool fishBegun;
    /// <summary>Since when everything still needed is something neither worker can get.</summary>
    private DateTime? onlyUnreachableSince;
    /// <summary>Per fish target still needed: real time until it bites (from the fisher, refreshed twice a second).</summary>
    private readonly Dictionary<uint, TimeSpan?> fishWaits = new();
    /// <summary>The fish can't all be in before this: the last fish window plus its catches.</summary>
    private DateTime fishWindowsEnd;
    /// <summary>Fish the run caught that went back into the water as bait (mooch, swimbait), for the log.</summary>
    private readonly Dictionary<uint, int> usedAsBait = new();
    /// <summary>
    /// Plain normal-quality counts in the main bags when gathering started (as <see cref="GameState.BagCount(uint, bool)"/>
    /// counts: no high-quality items, no collectables): by-catch is never thrown away below these.
    /// </summary>
    private Dictionary<uint, int> bagsAtStart = new();
    /// <summary>The planning settings the run's current amounts were taken with (each stage takes its own from the plan).</summary>
    private readonly PlannedSettings plannedWith = new();
    /// <summary>Everything owned when the run began: planning again mid-way counts only what the run gained since.</summary>
    private RunStock? stockAtRunStart;

    // The checkpoint shares this run's receipts, persisted together with confirmation of the exchange.
    private void RecordExchange(uint item, long units)
    {
        if (!hosted && stockAtRunStart is { } start && plans.Order.Wants(item))
            StockGains.CreditExchange(start.Exchanged, item, units);
    }

    /// <param name="angler">The plugin's rod-fishing session runner, for the run's fisher.</param>
    public RunEngine(CoreContext core, Core.Game.Fishing.Angler angler)
        : this(core, angler, core.Plans, null, null) { }

    private RunEngine(CoreContext core, Core.Game.Fishing.Angler angler, PlanService plans, IActivity? owner, VendorSpending? vendorSpending)
    {
        this.core = core;
        this.plans = plans;
        this.vendorSpending = vendorSpending;
        hosted = owner != null;
        Crafter = new Crafter(core, Add) { CanCraftBetweenWindows = MayCraftForSpace, HoldMateria = () => orderSpace.Active, SlotsSpokenFor = SlotsStillToFill, PlainEquipmentParts = hosted,
            PlayersOwn = hosted ? (item, hq) => plans.LogStock?.PlayersOwn(item, hq) ?? 0 : null };
        Crafter.Crafted += OnCrafted;
        Shopper = new Shopper(core, Add, () => GilLeft, vendorSpending ?? limits.Vendors, (item, leaveOut) => MaterialStops.OtherVendor(core, item, leaveOut));
        if (!hosted) Shopper.PurchaseBlocker = PurchaseBlocker;
        if (!hosted) Shopper.OrderOutdated = (item, amount) => moreSaddlebagStock ? StartRules.RecheckPurchase(ActivePlan[item], amount) : null;
        if (!hosted) Shopper.StockProblem = () => plans.CanDispatch() ? null : plans.DispatchProblem();
        Retainers = new RetainerRun(core, Add) { StockReady = plans.CanDispatch, StockProblem = plans.DispatchProblem, StillNeeded = hosted ? null : StillNeeded };
        Books = new BookBuyer(core, Add) { Received = RecordExchange, OtherExchange = plans.OtherExchange };
        TurnIn = new Appraiser(core, Add, plans.ProtectedFromAppraisal);
        Hunt = new Hunter(core, Add);
        Home = new Homecoming(core, Add);
        Gather = new Core.Workers.Gathering.Gatherer(core, Add, automaticReduction: !hosted) { ProtectManualNodes = hosted, SlotsSpokenFor = SlotsStillToFill };
        Fish = new Core.Workers.Fishing.Fisher(core, Add, () => GilLeft, angler, automaticReduction: !hosted, spending: vendorSpending ?? limits.Vendors)
            { ProtectManualGear = hosted, SlotsSpokenFor = SlotsStillToFill };
        cleanup = new ExtrasCleanup(Add, id => core.Plans.Catalog?.ItemName(id) ?? L($"item {id}"), id => core.Reservations.Current.Held(id, false));
        startChecks = new StartChecks(core, plans, owner ?? this, () => ActivePlan, () => RetainerWork()?.Count, () => { HuntOrders(out var noSpot); return noSpot; });
        // Every read of a retainer, so stock seen in one first opened mid-run stays old stock after it is taken out.
        if (!hosted) RetainerCache.Captured += ObserveRetainer;
    }

    public RunPhase Phase { get; private set; } = RunPhase.Idle;
    public RunStage Stage { get; private set; } = RunStage.Gather;
    /// <summary>Null until the first run, read as "Not running" in the language in use.</summary>
    private string? headline;
    public string Headline { get => headline ?? L("Not running"); private set => headline = value; }
    public string Detail { get; private set; } = "";
    public DateTime? StartedAt => limits.StartedAt;
    public DateTime? EndedAt { get; private set; }
    public IReadOnlyList<GatherTarget> Targets { get; private set; } = Array.Empty<GatherTarget>();
    public Crafter Crafter { get; }
    public Shopper Shopper { get; }
    /// <summary>The items the run's failure belongs to (a vendor that turned it away, a monster it couldn't find); empty when it is the whole run's.</summary>
    public IReadOnlyCollection<uint> FailedItems { get; private set; } = [];
    public RetainerRun Retainers { get; }
    public BookBuyer Books { get; }
    public Hunter Hunt { get; }
    public Homecoming Home { get; }

    /// <summary>Provenance's own gatherer (nodes, the gathering window, collectables, upkeep).</summary>
    public Core.Workers.Gathering.Gatherer Gather { get; }
    /// <summary>Provenance's own fishing (rod fishing and spearfishing) for the fish targets of the gathering stage.</summary>
    public Core.Workers.Fishing.Fisher Fish { get; }

    /// <summary>Where the run was started (for "back to where the run started").</summary>
    private (uint Territory, System.Numerics.Vector3 Position)? startedAt;
    /// <summary>The finished order's result, shown once the trip home is over.</summary>
    private (RunPhase Phase, string Headline, string Detail, bool Problem)? pendingEnd;
    /// <summary>The learn stage is buying books at exchanges before reading them.</summary>
    private bool buyingBooks;
    public IReadOnlyList<RunLogEntry> Log => log;
    /// <summary>When the next timed node opens or the next fish bites, while only those are left.</summary>
    public TimeSpan? NextWindow { get; private set; }

    string IActivity.Name => "run";
    string IActivity.BusyMessage => L("An order run is going; stop it first.");
    RunWork IActivity.Work => startChecks.Work;
    bool IActivity.Paused => Phase == RunPhase.Paused;
    void IActivity.Unload() => Dispose();

    /// <summary>Paused from outside (the character didn't stand up): as the Pause button, with the reason in the log.</summary>
    bool IActivity.PauseFor(string reason)
    {
        if (Phase is not (RunPhase.Running or RunPhase.Pausing)) return false;
        Pause();
        if (Phase is not (RunPhase.Pausing or RunPhase.Paused)) return false;
        Add(reason, true);
        return true;
    }

    bool IActivity.Pausable => Phase != RunPhase.Stopping;

    bool IActivity.Pausing => Phase == RunPhase.Pausing;

    /// <summary>Resumed from outside (another plugin over IPC): as the Resume button, with the reason in the log.</summary>
    bool IActivity.ResumeFor(string reason)
    {
        if (Phase is not (RunPhase.Paused or RunPhase.Pausing)) return false;
        Resume();
        if (Phase != RunPhase.Running) return false;
        Add(reason, false);
        return true;
    }

    public bool Active => Phase is RunPhase.Running or RunPhase.Pausing or RunPhase.Paused or RunPhase.Stopping;
    /// <summary>The run acts on its own right now: not paused, not waiting out a duty or a knock-out.</summary>
    public bool Working => Phase is RunPhase.Running or RunPhase.Pausing or RunPhase.Stopping && !pausedForDuty && !knockedOut;
    /// <summary>The crafter is the one working right now (craft stage, or crafting between timed nodes).</summary>
    public bool Crafting => Stage == RunStage.Craft || (Stage == RunStage.Gather && craftingBetween);
    /// <summary>The fisher is the one working in the gathering stage (fishing, on its way, or waiting at the water).</summary>
    public bool FishingNow => Active && Stage == RunStage.Gather && !craftingBetween && !cleaning && worker == Worker.Fish;

    private RunSettings Settings => core.Config.Run;

    /// <summary>Earning scrips with collectables before the order itself.</summary>
    private bool scripPhase;
    private int scripRounds;
    /// <summary>
    /// Buying and reading the order's books that the scrips at hand pay for, between rounds of collectables
    /// (scrips stop at a cap, so a big batch of books is earned and bought in turns).
    /// </summary>
    private bool bookStop;
    /// <summary>Order books not bought yet when the current book stop began (to see whether a round got anywhere).</summary>
    private int booksBeforeStop;
    public bool EarningScrips => Active && scripPhase;
    public Appraiser TurnIn { get; private set; } = null!;

    /// <summary>The plan the stages work on: the collectables for scrips first, then the order.</summary>
    private Plan ActivePlan => scripPhase ? plans.ScripPlan : plans.Plan;

    /// <summary>Why a run can't start now, or null when it can.</summary>
    public string? StartBlocker()
    {
        if (!Active && !hosted && Checkpoint != null) return L("Review the interrupted order on the Run page first.");
        return startChecks.StartBlocker(Active);
    }

    // ------------------------------------------------------------------ start / stages

    public void Start()
    {
        if (!Services.Framework.IsInFrameworkUpdateThread)
        {
            Services.Framework.RunOnFrameworkThread(Start);
            return;
        }
        // A run the player starts gives every vendor its chance again (a hosted batch keeps its expedition's list).
        continueQueueFor = null;
        Shopper.ForgetTurnedAway();
        Books.ForgetTurnedAway();
        if (TryStart() is { } why) Notify(L($"Can't start: {why}"), true);
    }

    private ulong? continueQueueFor;

    private string? TryStart(bool queued = false, OrderCheckpoint? recovery = null)
    {
        // Questionable as it is this moment: StartBlocker goes by the last look (the pages ask it every frame).
        OtherPlugins.Look();
        if ((recovery == null ? StartBlocker() : startChecks.StartBlocker(Active)) is { } why) return why;
        gatheringTally = null;
        Gather.ObserveGatheringSlot = null;
        TakeAmounts();
        if (!hosted)
        {
            if (recovery == null && plans.StockAtRunStart != null) plans.StockAtRunStart = null;
            stockAtRunStart = recovery == null ? plans.StockEverywhere() : plans.StockAtRunStart;
            if (stockAtRunStart == null) return L("Wait for your character and bags to load.");
            startedBy = Services.PlayerState.ContentId;
            openAtRunStart = plans.Order.OpenAmounts();
            if (SaveCheckpoint(recovery) is { } problem) return problem;
            plans.TrackSaddlebag(stockAtRunStart);
            doneMarked = false;
            lastGains.Forget();
            notGot.Clear();
            core.Config.LastLoop = "order";
            if (!queued) DebugLog.BeginSession("order");
        }
        DebugLog.Write("run", $"order \"{plans.Order.Name}\": " + string.Join(", ", plans.Order.Lines.Select(l => $"{l.Quantity}x {l.ItemId}{(l.Hq ? " HQ" : "")}{(l.Mode == Provenance.Core.Logic.Orders.OrderMode.RestockTo ? " restock" : "")}{l.SourceNote().Replace(",", "")}")));

        if (!queued) log.Clear();
        FailedItems = [];
        knockedOut = false;
        pausedForDuty = false;
        pendingStop = null;
        craftingBetween = false;
        yielding = false;
        NextWindow = null;
        limits.Start(queued, DateTime.Now, hosted || queued ? 0 : GameState.BagCount(1), core.Config.Security.MaxGilPerRun);
        EndedAt = null;
        Detail = "";
        Targets = Array.Empty<GatherTarget>();
        Phase = RunPhase.Running;
        craftQueueBuilt = false;
        tripSpot = null;
        tripFailed.Clear();
        cleaning = false;
        cleanup.Cancel();
        nextTripCheck = default;
        ResetWorkers();
        fishWindDownUntil = default;
        Crafter.Begin(Array.Empty<CraftJob>());
        scripRounds = 0;
        scripBagWait.Reset();
        plans.ScripStock.Clear();
        leftoverTurnIn = false;
        scripCutShort = false;
        scripYieldForRoom = false;
        restocks.Clear();
        extrasCrafted = false;
        pendingEnd = null;
        if (!queued) startedAt = Services.Objects.LocalPlayer is { } me ? (Services.ClientState.TerritoryType, me.Position) : null;
        randomCraftPlace = null;
        logTrip = null;
        core.PlaceWatch.CraftCache = null;
        placeTried = false;
        placeBetween = false;
        gatheringWait = new();
        tripGear.Reset();
        Core.Game.Travel.AdvancedUnstuck = core.Config.Security.AdvancedUnstuck;
        Core.Game.Travel.StuckAfter = TimeSpan.FromSeconds(Math.Clamp(core.Config.Security.StuckSeconds, 3, 30));
        scripPhase = plans.ScripTasks.Count > 0;
        bookStop = false;
        turnInFirst = scripPhase && startChecks.BagsAtStart() == FullBagsStart.TurnInFirst;
        CheckBeforeSourcing();
        if (Active) Notify(L($"Run started for {plans.Order.Name}."), false);
        return null;
    }

    private CraftFloors? qualityChecks;
    private Plan? qualityPlan;
    private IReadOnlyList<ScripPool>? previousPools;

    private void CheckBeforeSourcing(IReadOnlyList<ScripPool>? earning = null, CraftFloors? pending = null)
    {
        // A rebuild can replace the recipes while an earlier check is still pending.
        previousPools = earning;
        qualityPlan = plans.Plan;
        // Check the main order before buying or gathering its materials, even if a scrip round comes first.
        var recipes = qualityPlan.CraftSteps.Where(line => line is { Crafts: > 0, Recipe.RequiredQuality: > 0 })
            .Select(line => new CraftJob(line.Recipe!, line.Crafts, line.Hq, line.IsTarget ? plans.QualityFor(line.Recipe!.RecipeId) : null));
        qualityChecks = Crafter.CheckList(scripPhase ? recipes.Concat(CraftJobs()) : recipes);
        if (pending != null) qualityChecks = pending.ForCurrentPlan(qualityChecks);
        if (!qualityChecks.Empty || !plans.CanDispatch())
        {
            Stage = RunStage.CheckRecipes;
            Headline = qualityChecks.Empty ? L("Waiting for your bags to load") : L("Checking required quality…");
        }
        else StartSourcing();
    }

    private void StartSourcing()
    {
        if (!StockReadyToDispatch()) return;
        qualityChecks = null;
        qualityPlan = null;
        var earning = previousPools;
        previousPools = null;
        switch (RecipeProductionGuard.AfterQuality(Crafter.CanStartForSpace, plans.LogStock, plans.Plan, scripPhase))
        {
            case RecipeDispatch.HandBack: return;
            case RecipeDispatch.Craft: StartCrafting(); return;
        }
        if (earning != null && TurnInDropped(earning)) return;
        if (turnInFirst)
        {
            // Bags at the free-slot limit with collectables that pay: the appraiser frees the slots before anything else
            // takes one (books, retainers, vendors). It earns scrips, so it counts as a round cut short by the bags.
            scripCutShort = true;
            StartTurnIn(why: L("Your bags are at the free-slot limit; turning in the collectables in them first."));
            return;
        }
        if (scripPhase && ScripBuysNow() > 0)
        {
            // The scrips at hand buy some books or materials now; buying them first leaves room under the cap for the round.
            BeginBookStop();
            return;
        }
        if (scripPhase) LogScripRound("Earning scrips first: ");

        // Retainers first (a book may be with a retainer), then books, vendors, gathering, crafting.
        StartRetainers();
    }

    /// <summary>Restocks of scrip bait this run, per bait: a cap keeps a restock that brings none from going round for ever.</summary>
    private readonly Dictionary<uint, int> restocks = new();
    private const int MaxRestocks = 3;

    /// <summary>
    /// The run started with the bags at the free-slot limit to turn in the collectables in them first (see
    /// <see cref="FullBags"/>): the free-slot stop holds back until that turn-in is over.
    /// </summary>
    private bool turnInFirst;

    // ------------------------------------------------------------------ tick

    /// <summary>Framework thread, every frame.</summary>
    public void Tick() => Tick(null);

    private void Tick(RecipeProduction? recipes)
    {
        if (fishWindDownUntil != default) TickFishWindDown();
        if (continueQueueFor is { } character)
        {
            // The next order is planned from the bags: give them the same moment as between two stages.
            if (Phase == RunPhase.Finished && QueueInterruption(character) == null
                && scripBagWait.Check(DateTime.UtcNow, plans.CanDispatch()) == ScripBagStep.Wait) return;
            continueQueueFor = null;
            if (Phase == RunPhase.Finished) AdvanceQueue(character);
            return;
        }
        ObserveSaddlebag();
        if (!Active) { ObserveReview(); return; }
        if (checkpointOwner != 0 && Services.PlayerState.IsLoaded && checkpointOwner != Services.PlayerState.ContentId)
        {
            Stop(L("The character who started this order is no longer available."), true, now: true);
            return;
        }

        if (UsingUp) lastGains.Forget();
        // The crafter, the gatherer and the fisher need every frame; the checks below only twice a second.
        var working = !pausedForDuty && !knockedOut && Phase is RunPhase.Running or RunPhase.Pausing or RunPhase.Stopping;
        if (!working)
        {
            logCraftPlace?.Reset();
            scripBagWait.Reset();
        }
        if (working && Crafting)
        {
            if (craftingBetween && !yielding && Phase == RunPhase.Running && !orderSpace.Active
                && gatheringWait.ReturnDue(DateTimeOffset.UtcNow, WindowLead))
            {
                yielding = true;
                Crafter.RequestYield();
            }
            // Let accepted crafts and handovers settle. Skipping a reading cannot renew the search.
            var check = CraftPlaceAction.Craft;
            if (logCraftPlace != null)
            {
                if (Phase != RunPhase.Running || yielding || Crafter.Finished || Crafter.SynthesisUnderWay
                    || Crafter.FinalRepairPending || Crafter.ExtractingMateria)
                    logCraftPlace.SkipReading();
                else check = CheckHere(starting: Crafter.CraftsDone == 0);
            }
            if (check == CraftPlaceAction.Hold) { HoldForCraftPlace(); return; }
            if (check == CraftPlaceAction.Craft) Crafter.Tick();
        }
        if (working && Stage == RunStage.Vendors) Shopper.Tick();
        if (working && Stage == RunStage.Retainers) Retainers.Tick();
        if (working && Stage == RunStage.TurnIn) TurnIn.Tick();
        if (Stage == RunStage.Hunt)
        {
            if (working) Hunt.Tick();
            else if (!Hunt.IsPaused && Hunt.ObserveDrops())
                Hunt.CheckDeadline(knockedOut ? CalmInterruption.Knockout : pausedForDuty ? CalmInterruption.Duty : null);
            if (Hunt.UnsafeToContinue) { Stop(Hunt.Failure!, true, now: true); return; }
        }
        var workerTicked = working && Stage == RunStage.Gather && !craftingBetween && !placeBetween && tripSpot == null;
        if (workerTicked) TickWorker(worker);
        // Whoever works (the gatherer, the crafter meanwhile, nobody while paused): a fisher with the rod out, a
        // catch, a spearfishing window or a bait trip still under way keeps its ticks until it has reeled in or
        // closed it (and then pauses, as Pause() asked). Never twice in one frame.
        if (Stage == RunStage.Gather && !pausedForDuty && !knockedOut && !(workerTicked && worker == Worker.Fish)
            && (Fish.Busy || Services.Condition[ConditionFlag.Fishing])) TickWorker(Worker.Fish);
        if ((Stage is RunStage.Return or RunStage.ToPlace || placeBetween && Phase == RunPhase.Running && !InDuty
                && (GameState.AreaLoads.Loading || Services.Objects.LocalPlayer is { IsDead: false })) && !pausedForDuty && !knockedOut && !(Stage == RunStage.Return && Phase == RunPhase.Paused))
            Home.Tick();
        if (working && Stage == RunStage.Learn && buyingBooks) Books.Tick();
        if (DateTime.UtcNow < nextCheck) return;
        nextCheck = DateTime.UtcNow + CheckEvery;

        LookAtGains();
        if (!Services.ClientState.IsLoggedIn) { Stop(L("You logged out."), true, now: true); return; }
        NoteSettingsChange();
        var player = Services.Objects.LocalPlayer;
        if (player == null) { scripBagWait.Reset(); return; } // zoning
        // A duty first: a knock-out in there is the player's own business, not the run's.
        if (HandleDuty()) return;
        // Nor is one while the run is paused. Resumed still down, it counts as a new one with its full time to get up.
        if (Phase == RunPhase.Paused) { knockedOut = false; revivedAt = default; }
        else if (HandleKnockOut(player.IsDead)) return;
        var maxMinutes = core.Config.Security.MaxRunMinutes;
        if (limits.Expired(maxMinutes, DateTime.Now) && Phase == RunPhase.Running)
        {
            Stop(L($"The run reached its time limit of {maxMinutes} minutes (Security tab)."), true);
            return;
        }

        // Even the last tick of an errand can see a loading inventory. It must not trip the
        // full-bag stop before control reaches the gathering handover.
        if (Stage == RunStage.CheckRecipes)
        {
            if (Phase == RunPhase.Pausing) PauseErrand();
            if (Phase != RunPhase.Running) return;
            if (SettingsChangedSincePlanned || (!hosted && plannedWith.OutOfDate(plans.PlannedSettings)) || ScripFishingDisabled)
            {
                PlanAgainForNewSettings();
                return;
            }
            if (!ReferenceEquals(qualityPlan, plans.Plan))
            {
                CheckBeforeSourcing(previousPools, qualityChecks);
                if (qualityChecks == null) return; // No compulsory recipes left. Sourcing has already started.
            }
            var check = plans.CheckFloors(qualityChecks!);
            if (check.State == FloorState.Waiting) return;
            if (check.State != FloorState.Ready) { Stop(Crafter.QualityMessage(check, plans.Catalog), true, now: true); return; }
            if (WaitsForBags(scripBagWait.Check(DateTime.UtcNow, plans.CanDispatch()))) return;
            if (check.Risk) Add(Crafter.QualityMessage(check, plans.Catalog), true);
            StartSourcing();
            return;
        }
        if (Stage == RunStage.CheckBags && Phase == RunPhase.Pausing) PauseErrand();
        if (Stage == RunStage.CheckBags && Phase != RunPhase.Running) return;
        var checkBags = Stage == RunStage.TurnIn || ScripShopping
            || scripPhase && Stage is RunStage.Retainers or RunStage.Vendors or RunStage.Hunt or RunStage.CheckBags;
        // A batch's finished visit to its retainers waits for the bags itself (AfterVisit).
        var ownWait = !checkBags && Stage == RunStage.Retainers && recipes != null && plans.LogStock != null;
        var (bagStep, free) = scripBagWait.AtStage(DateTime.UtcNow, checkBags, Phase == RunPhase.Running && AtHandover && !ownWait,
            () => Stock.BagsReady(verifyCollectables: true), plans.CanDispatch, Stock.FreeSlots);
        if (WaitsForBags(bagStep)) return;
        var bagsFull = bagStep == ScripBagStep.Ready && FullBags.SlotStop(free, MinFreeSlots, turnInFirst && Stage == RunStage.TurnIn);
        if (Phase == RunPhase.Running && (bagsFull || scripYieldForRoom) && TryTurnInForCraftRoom()) return;
        // A paused run takes no slot: the player has until a moment after resuming to make room.
        if (bagsFull && Phase is not (RunPhase.Stopping or RunPhase.Paused) && !(scripYieldForRoom && Phase == RunPhase.Pausing) && !ExtractingMateria)
        { Stop(L($"Only {MinFreeSlots} inventory slots left."), true); return; }

        switch (Stage)
        {
            case RunStage.Learn: TickLearning(); break;
            case RunStage.CheckBags:
                if (SettingsChangedSincePlanned) PlanAgainForNewSettings();
                else StartGatherOrCraft();
                break;
            case RunStage.Retainers:
                if (Retainers.Finished && !Retainers.NeedsReview && Phase != RunPhase.Stopping
                    && recipes != null && plans.LogStock is { } stock)
                {
                    // Keep the finished visit intact until resume, including any recoverable failure.
                    if (Phase == RunPhase.Running) { if (!AskOtherRetainers(stock)) recipes.AfterVisit(stock, Retainers.Failure); }
                    else if (Phase == RunPhase.Pausing) PauseErrand();
                }
                // A visit that finished counts as the pause point too: a pause asked for at its last retainer pauses here.
                else TickErrand(Retainers.Finished, Retainers.Failure, Retainers.IsPaused || Retainers.Finished, Retainers.Status, AfterRetainers);
                break;
            case RunStage.Vendors:
                if (Shopper.Failure != null) FailedItems = Shopper.FailedItems;
                TickErrand(Shopper.Finished, Shopper.Failure, Shopper.IsPaused || Shopper.Finished, Shopper.Status, StartHunt);
                break;
            case RunStage.Hunt:
                if (Hunt.Failure != null) FailedItems = Hunt.FailedItems;
                TickErrand(Hunt.Finished, Hunt.Failure, Hunt.IsPaused, Hunt.Status, StartGatherOrCraft);
                break;
            case RunStage.Return: TickReturn(); break;
            case RunStage.ToPlace: TickToPlace(); break;
            case RunStage.CheckPlace:
                if (Phase == RunPhase.Pausing) PauseErrand();
                else if (Phase == RunPhase.Running) StartCrafting();
                break;
            case RunStage.Gather: TickGathering(free); break;
            // A finished turn-in counts as the pause point, as does a trip to another appraiser: a pause asked for meanwhile
            // pauses there, and Resume goes on.
            case RunStage.TurnIn: TickErrand(TurnIn.Finished, TurnIn.Failure, TurnIn.IsPaused || TurnIn.Finished, TurnIn.Status, AfterTurnIn); break;
            default: TickCrafting(); break;
        }
    }

    // A book stop after a turn-in runs against the order, with the earning flag cleared.
    private bool ScripShopping => Stage == RunStage.Learn && (scripPhase || bookStop || buyingBooks);

    private bool AtHandover => Stage switch
    {
        RunStage.CheckBags => true,
        RunStage.Retainers => Retainers.Finished && Retainers.Failure == null,
        RunStage.Vendors => Shopper.Finished && Shopper.Failure == null,
        RunStage.Hunt => Hunt.Finished && Hunt.Failure == null,
        RunStage.TurnIn => TurnIn.Finished && TurnIn.Failure == null,
        RunStage.Learn => !buyingBooks || Books.Finished && Books.Failure == null,
        RunStage.Gather => Fish.RestockBait != 0 && !craftingBetween,
        _ => false,
    };

    /// <summary>A worker's frame. A tick that keeps throwing stops the run (with the reason) instead of failing every frame.</summary>
    private void TickWorker(Worker which)
    {
        if (workerError != null) return;
        try
        {
            if (which == Worker.Fish) Fish.Tick();
            else Gather.Tick(finishOnly: Phase == RunPhase.Pausing);
        }
        catch (Exception e)
        {
            Services.Log.Error(e, "The {Worker} tick failed", which);
            // A one-off glitch is logged; one that keeps coming back stops the run.
            var now = DateTime.UtcNow;
            if (now - workerErrorsSince > TimeSpan.FromSeconds(10)) { workerErrorsSince = now; workerErrors = 0; }
            if (++workerErrors >= 5) workerError ??= which == Worker.Fish ? L($"Fishing hit an error: {e.Message}") : L($"Gathering hit an error: {e.Message}");
        }
    }

    /// <summary>Retainers and vendors: move on when done, stop on failure, honour pause and stop.</summary>
    private void TickErrand(bool finished, string? failure, bool paused, string status, Action next)
    {
        Detail = status;
        if (failure != null) { Stop(failure, true, now: true); return; }
        if (Phase == RunPhase.Stopping) { Stop(pendingStop ?? L("Stopped."), pendingStopProblem, now: true); return; }
        if (paused && Phase == RunPhase.Pausing) { PauseErrand(); return; }
        if (finished && Phase == RunPhase.Running) next();
    }

    private void PauseErrand()
    {
        Phase = RunPhase.Paused;
        Headline = L("Paused");
        Add(L("Paused."), false);
    }

    /// <summary>
    /// What the gatherer and the fisher go for: the targets, with each item from aetherial reduction swapped for the
    /// collectables it comes from (Levin Quartz and Calamus Root on ephemeral nodes, Purple Palate fished, for
    /// Levinchrome Aethersand). The run's scheduling goes by these; the order's progress by <see cref="Targets"/>.
    /// </summary>
    private List<GatherTarget> workTargets = new();

    /// <summary>
    /// For the gatherer, a reduction target is the collectables it comes from (source item → the target). A
    /// collectable the order needs as itself is never gathered for reduction, and two targets don't share one.
    /// </summary>
    private readonly Dictionary<uint, GatherTarget> reduceFor = new();
    /// <summary>For another activity: how many collectables of an item in the bags are the player's own and aren't to be reduced; null for an order.</summary>
    private Func<uint, int>? playersCollectables;

    // A run notes it in the stock it shares with its checkpoint; between runs an interrupted order's checkpoint notes it itself.
    private void ObserveRetainer(ulong retainer, IReadOnlyDictionary<uint, int> items)
    {
        if (stockAtRunStart != null) stockAtRunStart.Observe(retainer, items);
        else if (Services.PlayerState.ContentId == core.Recovery.Owner) Checkpoint?.Observe(retainer, items);
    }

    /// <summary>Plugin unload: stops a run under way, and always lets the fisher go of the angler (the plugin removes the fishing hooks after).</summary>
    public void Dispose()
    {
        if (!hosted) RetainerCache.Captured -= ObserveRetainer;
        foreach (var child in production.Values) child.Dispose();
        production.Clear();
        if (Active)
        {
            try
            {
                CancelNodeTrip();
                Gather.Pause();
                Gather.Stop();
                if (fishBegun) Fish.Stop(now: true);
            }
            catch (Exception e)
            {
                Services.Log.Error(e, "Stopping the run on unload failed");
            }
            // The crafter listens to the chat during a craft and holds the solver's process. The checkpoint stays for the next start.
            try { Crafter.Release("the plugin was unloaded"); }
            catch (Exception e) { Services.Log.Error(e, "Letting go of the crafter failed"); }
        }
        try { Fish.Dispose(); }
        catch (Exception e) { Services.Log.Error(e, "Letting go of the fisher failed"); }
    }
}
