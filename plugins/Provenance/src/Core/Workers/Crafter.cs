using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Conditions;
using ECommons;
using ECommons.Automation;
using ECommons.Automation.UIInput;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Provenance.Core.Game;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Crafting;
using Provenance.Core.Logic.Estimating;
using Provenance.Core.Logic.Inventory;
using Provenance.Core.Logic.Planning;
using EventFramework = FFXIVClientStructs.FFXIV.Client.Game.Event.EventFramework;
using Step = Provenance.Core.Logic.Crafting.CraftStep;
using static Provenance.Core.Logic.Crafting.CraftEffects;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Workers;

/// <summary>One recipe to craft a number of times.</summary>
/// <param name="Hq">Aim for high quality (ordered items the user wants HQ); otherwise the fastest rotation.</param>
/// <param name="Quality">A quality to aim for instead (collectables); null uses <paramref name="Hq"/>.</param>
/// <param name="Cosmic">A Cosmic Exploration mission recipe: made in the mission's own crafting log, from the Cosmopouch.</param>
/// <param name="SteadyHand">Stellar Steady Hand uses the mission lends (Raphael plans with them).</param>
/// <param name="UseConsumables">Eat and take medicine as set under Settings, Crafting (the Cosmic loop only when its suggestion was taken).</param>
/// <param name="LiveRecipe">
/// A recipe the game may adjust to the crafter's level (allied society quest recipes: "the difficulty of this quest has
/// been synced to your current level"): its numbers are read from the game and logged next to the sheet's, and the
/// rotation is worked out for the game's when they differ.
/// </param>
/// <param name="MaterialMiracle">Material Miracle uses the Cosmic mission still lends (one per craft whose rotation doesn't reach full quality).</param>
/// <param name="ShareSteadyHand">A Cosmic mission's final item: its crafts share the Stellar Steady Hand charges out (<see cref="SteadyHandSplit"/>); otherwise a craft may plan with all that are left.</param>
/// <param name="UseLiveCharges">A standalone Cosmic batch follows duty actions replenished when a mission reaches a score target.</param>
internal sealed record CraftJob(RecipeInfo Recipe, int Crafts, bool Hq, int? Quality = null, bool Cosmic = false, int SteadyHand = 0, bool UseConsumables = true,
    bool LiveRecipe = false, int MaterialMiracle = 0, bool ShareSteadyHand = false, bool UseLiveCharges = false,
    bool RequireHq = false)
{
    public int? TargetQuality => CraftGoal.Target(Recipe, Hq, Quality);
}

/// <summary>
/// Crafts a queue of recipes, one synthesis at a time: right job and gearset, repair, food and
/// medicine, a Raphael rotation for the current stats, ingredients, then the rotation action by
/// action. Ticked every frame on the framework thread. Pause and stop always land between crafts,
/// so no materials are lost.
/// </summary>
internal sealed unsafe partial class Crafter
{
    private const uint BasicSynthesis = 100001;

    private readonly CoreContext core;
    private Raphael raphael => core.Raphael;
    private DateTime synthStarted;
    private FirstCraftAction firstAction = new();
    private DateTime lastCraftEnded;
    private int actionsUsed;
    private readonly Action<string, bool> log;
    /// <summary>Recipes still to craft, in order (ingredients before the items that use them).</summary>
    private readonly List<CraftJob> pending = new();
    private readonly CraftAvailability availability = new();
    private readonly HashSet<string> warnedOnce = new();
    private CraftConsumable? serving;
    /// <summary>A Quick Synthesis batch under way (<see cref="QuickSynthesizer"/>); null when none.</summary>
    private QuickSynthesizer? quick;
    /// <summary>The batch Solve chose for the current recipe instead of a rotation; 0 for a normal craft.</summary>
    private int quickBatch;
    /// <summary>Crafts of the batch under way already counted (the bags are read every frame, so the run sees each one as it lands).</summary>
    private int quickCredited;
    /// <summary>Recipes whose Quick Synthesis didn't start this run: crafted normally from then on.</summary>
    private readonly HashSet<uint> quickRefused = new();

    private CraftProgress Progress { get; set; } = new();
    public CraftBatchStatus BatchStatus => Progress.BatchStatus;
    public CraftBatchStatus ObserveBatchScene(DateTime now, bool busy) => Progress.ObserveScene(now, busy);
    private Step step => Progress.Step;
    private DateTime waitUntil;
    private DateTime deadline;
    private int attempts;
    private int preClickReplans;
    private CraftResult? result;
    private IngredientSwaps swaps;
    private RecipeGear? recipeGear;
    private Task<RaphaelSolution>? solving;
    private RaphaelRequest? solvingFor;
    private List<uint> macro = new();
    /// <summary>The solution <see cref="macro"/> came from (null: none, or Basic Synthesis alone).</summary>
    private RaphaelSolution? planned;
    /// <summary>The request <see cref="planned"/> was solved for.</summary>
    private RaphaelRequest? plannedFor;
    /// <summary>What the serve process was asked to prepare for <see cref="planned"/> (null: this rotation isn't re-planned).</summary>
    private RaphaelRequest? serveRequest;
    /// <summary>The numbers of the rotation <see cref="serveRequest"/> is for.</summary>
    private SimSettings? serveSim;
    /// <summary><see cref="serveRequest"/>'s key, worked out once (the serve process is kept alive with it every frame).</summary>
    private string? serveKey;
    /// <summary>
    /// A re-plan sent to Raphael for the step at <see cref="actionIndex"/>, waited for up to <see cref="Replanning.Wait"/>.
    /// <c>Refusal</c>: asked because the game refused the action at <see cref="actionIndex"/> (<see cref="Refusal"/>).
    /// </summary>
    private readonly record struct PendingReplan(long Id, Task<ServeAnswer> Answer, DateTime Since, int Step, CraftReading Reading,
        bool Refusal, long Started, int ActionsLeft, TimeSpan WaitLimit);
    private PendingReplan? replanning;
    private readonly List<double> replanTimes = new();
    private bool timingCraft;
    /// <summary>A re-plan began with actions that take no step (Heart and Soul): the actions up to here are on its step still, not re-planned again.</summary>
    private int replanCoversUntil = -1;
    /// <summary>Since when the Synthesis window's step number has been missing or behind (default: it can).</summary>
    private DateTime stepUnreadSince;
    /// <summary>The first action of the rotation a full re-plan wrote (-1: none this craft).</summary>
    private int replannedFrom = -1;
    /// <summary>The craft makes a later recipe's equipment piece or a part for it: its rotation adds no quality, and it doesn't react to conditions.</summary>
    private bool normalQualityPart;
    /// <summary>
    /// The queue is a piece of a longer list (the Crafting Log): equipment that any recipe takes as an ingredient, and the parts made for it, get no quality,
    /// whether or not that recipe is queued. An HQ copy of the equipment would wait for the player when the recipe's turn comes.
    /// </summary>
    public bool PlainEquipmentParts { get; init; }
    private (Data.GameCatalog Catalog, IReadOnlySet<uint> Items)? equipmentParts;

    private IReadOnlySet<uint> EquipmentParts()
    {
        var catalog = core.Plans.Catalog!;
        if (equipmentParts is not { } known || known.Catalog != catalog)
            equipmentParts = known = (catalog, CraftWithoutQuality.PartsWithoutQuality([.. catalog.Recipes], RecipeGear.ItemOf));
        return known.Items;
    }

    /// <summary>HQ items this run crafted and hasn't used: the equipment picker may take such a piece for the player.</summary>
    private readonly RunCraftedHq runHq = new();
    /// <summary>The equipment piece an HQ copy of went into the synthesis just started (0: none).</summary>
    private uint hqPieceIn;
    /// <summary>The actions for this craft, including changes made for its live conditions.</summary>
    private List<uint> rotation = new();
    /// <summary>Follows the current synthesis when the rotation can be checked against the game.</summary>
    private CraftWatch? watch;
    /// <summary>The quality the rotation of this craft was planned to reach (Normal steps throughout).</summary>
    private int rotationQuality = -1;
    /// <summary>The action of the rotation the game's numbers were last checked before (each one once).</summary>
    private int watchedAt = -1;
    private int watchedStep;
    private CraftReading watchedReading;
    /// <summary>The action of the rotation a reaction put in (not from the plan); -1 for none.</summary>
    private int addedAt = -1;
    /// <summary>The condition of the step the next action goes on.</summary>
    private CraftCondition stepCondition;
    /// <summary>Since when the game's numbers differ from the prediction (they can lag a moment behind the window).</summary>
    private DateTime differsSince;
    /// <summary>The quality and step number the Synthesis window showed last.</summary>
    private int seenQuality = -1, seenStep = -1;
    /// <summary>A rotation that falls short of HQ, waiting for its HQ chance before the run log says so.</summary>
    private (RaphaelRequest Request, RaphaelSolution Solution, string Text, string Hint, bool React, bool EnhancedGood, DateTime Since)? qualityNote;
    /// <summary>The HQ ingredients the rotation in use was worked out for (null: not an HQ craft).</summary>
    private IReadOnlyList<int>? macroHq;
    private int actionIndex;
    private int stepIndexBefore = -1;
    /// <summary>Fresh solves the Steady Hand check before Synthesize asked for this craft (<see cref="SteadyHandOpening"/>).</summary>
    private int openingResolves;
    /// <summary>The rotation in hand was worked out with no Steady Hand charges, as that check's last resort.</summary>
    private bool openingWithout;
    /// <summary>
    /// The no-charge fallback was taken in this mission attempt (<see cref="SteadyHandBalance.Attempt"/>) at this balance:
    /// later crafts keep it, rather than solve twice again each, until the balance changes.
    /// </summary>
    private (int Attempt, int Left)? withoutSteadyHand;
    private bool fallback;
    /// <summary>Since when the game hasn't taken an action of the synthesis under way.</summary>
    private readonly CraftStall stall = new();
    private int doneThisJob;
    private bool pauseRequested => Progress.PauseRequested;
    private bool leaveStanceOnPause => Progress.LeaveStanceOnPause;
    private CraftSetupRequest? submittedSetup;
    private bool retryingSetup;
    private MissionRecipeSetup? missionSetup;
    private DateTime lastEquip;
    /// <summary>When the class changed to was first seen; its gear may still be on its way.</summary>
    private DateTime? classSeen;

    /// <summary>A <see cref="CraftJob.LiveRecipe"/> job: the game's numbers for the recipe when they differ from the sheet's (null: the sheet's).</summary>
    private LiveRecipe? live;
    /// <summary>The crafting log's numbers for the recipe were compared with the sheet's (once per job).</summary>
    private bool liveChecked;
    /// <summary>The synthesis window's numbers were compared with the ones the rotation was worked out for (this craft).</summary>
    private bool windowChecked;
    /// <summary>The synthesis window showed other numbers: the next craft gets a rotation for them.</summary>
    private bool solveAgainAfterCraft;

    /// <summary>A specialist action (Heart and Soul, Quick Innovation) was refused this session: rotations leave them out from then on.</summary>
    private bool specialistRefused;

    /// <summary>
    /// Actions a rotation can't do without: they save or restore durability, so going on without one could break the
    /// item. Any other action the game refuses is skipped, and Basic Synthesis finishes whatever progress is left.
    /// </summary>
    private static readonly HashSet<uint> Essential = new() { 4574, 4631, 4639, 100003, 100467, 100475, StellarSteadyHand };

    /// <summary>A rotation can use both specialist actions, one Crafter's Delineation each: specialist rotations only with this many in the bags.</summary>
    private const int DelineationsPerCraft = 2;

    /// <summary>An expedition may reserve ingredients of either quality for hand-in.</summary>
    public Func<uint, bool, int>? AvailableIngredient { get; init; }

    /// <summary>With inventory counting off: how many of an item in this quality are the player's own, and never crafted with.</summary>
    public Func<uint, bool, int>? PlayersOwn { get; init; }

    private IReadOnlyDictionary<uint, int>? reservedHq;

    /// <summary>
    /// The activity this crafter works for (its key, as it reserves items under): it may use its own reserved items.
    /// Null: every reserved item is left alone.
    /// </summary>
    public string? ReservationOwner { get; init; }

    /// <summary>Items reserved for other activities (<see cref="Reservations"/>): never crafted with, eaten or drunk.</summary>
    private ItemReservations Holds => Reservations.For(core.Config);

    // The player's own can be the ones reserved for another activity too: left out once, as the plan counts them.
    private int LeftAlone(uint id, bool hq) => Math.Max(Holds.Held(id, hq, ReservationOwner), PlayersOwn?.Invoke(id, hq) ?? 0);
    private bool AnyLeftAlone(uint id) => LeftAlone(id, false) > 0 || LeftAlone(id, true) > 0;

    private int IngredientCount(uint id, bool hq)
    {
        var limit = AvailableIngredient?.Invoke(id, hq);
        var reserved = hq ? reservedHq?.GetValueOrDefault(id) ?? 0 : 0;
        var held = LeftAlone(id, hq);
        if (recipeGear?.ItemId == id) return ItemReservations.Free(recipeGear.Stock.Available(hq, reserved, limit), held);
        return IngredientStock.Usable(GameState.BagCount(id, hq), reserved, limit, held);
    }

    /// <summary>Copies of a crafting food or medicine in this quality that aren't reserved for another activity.</summary>
    private int ConsumableCount(uint id, bool hq) => ItemReservations.Free(GameState.BagCount(id, hq), Holds.Held(id, hq, ReservationOwner));

    /// <summary>Raised after every finished craft, so the run can account for the materials it used.</summary>
    public event Action<RecipeInfo>? Crafted;

    public Crafter(CoreContext core, Action<string, bool> log)
    {
        this.core = core;
        this.log = log;
        extraction = new Gathering.Upkeep(core, log, automaticReduction: false);
    }

    /// <summary>Extract when the recipe changes or crafting ends, using the gatherer's bag-space rule.</summary>
    private readonly Gathering.Upkeep extraction;
    private CraftMateria materia = new();

    /// <summary>Extraction manages its own free-slot limit while the bags are changing.</summary>
    public bool ExtractingMateria => extraction.Extracting;

    public CraftJob? Current { get; private set; }
    public int CraftsDone { get; private set; }
    public int CraftsTotal { get; private set; }
    public int DoneThisRecipe => doneThisJob;
    public string Status { get; private set; } = "";
    public string? Failure => Progress.Failure;
    /// <summary>The recipe a failure belongs to alone (an equipment piece nobody chose, no rotation); 0 when the failure is the run's.</summary>
    public uint FailedRecipe { get; private set; }
    public bool ResultNeedsReview => Progress.ResultNeedsReview;
    public string CurrentAction { get; private set; } = "";
    public int ActionNumber => Math.Min(actionIndex, Steps.Count);
    public int ActionCount => Steps.Count;
    /// <summary>The rotation ready for the next synthesis, including while its button is waiting to be pressed.</summary>
    public int PlannedActionCount => expertPlan != null && planned?.Sim is { } sim
        ? ExpertStrategy.EstimatedActions(sim) : macro.Count;

    /// <summary>Time available for the current synthesis, sampled on the framework thread.</summary>
    public Func<double?>? MissionSecondsLeft { get; init; }

    private int RemainingActions(int? reserve = null)
    {
        var timings = core.Config.Timings;
        var job = Current!;
        // A missing mission clock is never permission to start or continue a longer expert attempt.
        var needsClock = job.Cosmic && (reserve != null || expertPlan != null);
        return Replanning.ActionBudget(MissionSecondsLeft?.Invoke(), timings.SecondsPerAction, job.Crafts - doneThisJob - 1,
            reserve ?? PlannedActionCount, timings.SecondsBetweenCrafts, needsClock);
    }
    /// <summary>The actions of the craft under way, or the rotation between crafts.</summary>
    private List<uint> Steps => MidCraft ? rotation : macro;
    public IReadOnlyList<CraftJob> Upcoming => pending.ToList();
    /// <summary>The last rotation worked out: recipe, stats, HQ ingredients, steps and the quality it reaches (bug report).</summary>
    public string LastSolve { get; private set; } = "";
    /// <summary>The rotation’s planned quality before any condition reactions or Material Miracle (-1 if unknown).</summary>
    public int LastPlannedQuality { get; private set; } = -1;

    /// <summary>Stellar Steady Hand used since <see cref="Begin"/>: a mission lends its uses for all its crafts together.</summary>
    public int SteadyHandUsed { get; private set; }

    /// <summary>Material Miracle used since <see cref="Begin"/> (a mission lends its uses for all its crafts together).</summary>
    public int MiracleUsed { get; private set; }

    private const uint StellarSteadyHand = CosmicCraftActions.SteadyHandId;
    private const uint MaterialMiracle = CosmicCraftActions.MiracleId;
    internal const uint MaterialMiracleStatus = 4220;
    /// <summary>Material Miracle was used this craft, or isn't wanted (decided before its first step).</summary>
    private bool miracleDecided;
    private DateTime miracleWaitUntil;
    private int? miracleSubmittedAt;
    public List<(CraftJob Job, int Done, string? Skipped)> History { get; } = new();

    public bool Finished => Progress.Finished;
    public bool IsPaused => step == Step.Paused;
    /// <summary>None of the remaining recipes can be started in this gathering window.</summary>
    public bool WaitingForReadyRecipe => step == Step.WaitingForReadyRecipe;
    public bool Started => step != Step.Idle;

    private CraftJob? UnfinishedCurrent => Current != null && doneThisJob < Current.Crafts ? Current : null;

    /// <summary>Whether an available recipe can start with the materials in the bags.</summary>
    public bool HasReadyWork() => UnfinishedCurrent is { } current && ReadyToCraft(current) || pending.Any(ReadyToCraft);

    public int ReservedHq(uint id) => reservedHq?.GetValueOrDefault(id) ?? 0;

    /// <summary>Include recipes waiting for materials so a partial batch cannot jump ahead of a prerequisite.</summary>
    public IEnumerable<(RecipeInfo Recipe, int Left)> RemainingBatches()
    {
        // A strict HQ job spends the reserved HQ, which a space batch can't predict: it offers nothing, and holds back
        // the same recipe's later job.
        if (UnfinishedCurrent is { } current && (current.RequireHq || availability.CanTry(current.Recipe)))
            yield return (current.Recipe, current.RequireHq ? 0 : current.Crafts - doneThisJob);
        foreach (var job in pending)
            if (job.RequireHq || availability.CanTry(job.Recipe)) yield return (job.Recipe, job.RequireHq ? 0 : job.Crafts);
    }

    public Func<RecipeInfo, bool>? CanCraftBetweenWindows { get; init; }
    /// <summary>Recheck one craft selected to free space. A missing recipe withdraws it and requests a handoff.</summary>
    public Func<RecipeInfo?, bool>? CanStartForSpace { get; set; }
    /// <summary>The host needs the free slots for its own plan (a batch crafted to make room): no materia meanwhile.</summary>
    public Func<bool>? HoldMateria { get; init; }
    /// <summary>Slots the host's plan still fills: materia leaves them free.</summary>
    public Func<int>? SlotsSpokenFor { init => extraction.SlotsSpokenFor = value; }
    /// <summary>Recipes in the list with crafts still to do.</summary>
    public int RecipesLeft => pending.Count + (UnfinishedCurrent != null ? 1 : 0);
    private bool Allowed(CraftJob job) => !availability.BetweenWindows || CanCraftBetweenWindows?.Invoke(job.Recipe) != false;
    private bool ReadyToCraft(CraftJob job) => Allowed(job) && availability.CanTry(job.Recipe) && Missing(job) == null;

    /// <summary>A gathering or fishing window is due. Its next gap may try those gearsets again.</summary>
    public void AllowDeferredJobs() => availability.RetryDeferred();
    /// <summary>A synthesis is under way; stopping now would lose materials.</summary>
    public bool MidCraft => step is Step.Synthesize or Step.Acting or Step.WaitResult || quick != null;
    /// <summary>The synthesis button was pressed and its result is still outstanding.</summary>
    public bool SynthesisUnderWay => MidCraft && (result != null || quick is { Started: true });
    /// <summary>A synthesis, or Quick Synthesis' count dialog, that a stop sees out first.</summary>
    public bool MustSettleFirst => SynthesisUnderWay || quick is { Opening: true };

    private CraftHandoff Handoff => CraftRepair.Handoff(doneThisJob, Current?.Crafts, pauseRequested);
    /// <summary>A final result is counted but its repair and handover still need ticks.</summary>
    public bool FinalRepairPending => Progress.FinalRepairPending(doneThisJob, Current?.Crafts);
    public bool FinishingCraft => MidCraft || FinalRepairPending;

    public void Begin(IEnumerable<CraftJob> jobs, bool betweenWindows = false, IReadOnlyDictionary<uint, int>? keepHq = null)
    {
        reservedHq = keepHq;
        FailedRecipe = 0;
        EndLanding();
        extraction.Cancel();
        materia = new();
        pending.Clear();
        availability.Begin(betweenWindows);
        History.Clear();
        warnedOnce.Clear();
        serving = null;
        preClickReplans = 0;
        normalQualityPart = false;
        hqPieceIn = 0;
        DropQuick();
        quickRefused.Clear();
        // A new run starts with none of its own HQ items; a list between gathering windows belongs to the same run.
        if (!betweenWindows) runHq.Clear();
        EndResultWatch();
        pending.AddRange(jobs.Where(j => j.Crafts > 0));
        floors = CheckList(pending);
        CraftsTotal = pending.Sum(j => j.Crafts);
        CraftsDone = 0;
        Current = null;
        Progress = new();
        // Nothing of an earlier list carries over: a rotation still being worked out, the one in use, its quality.
        solving = null;
        solvingFor = null;
        lastPlan = null;
        macro.Clear();
        macroHq = null;
        planned = null;
        plannedFor = null;
        EndReplan("dropped (new crafting list)");
        SummariseReplans();
        DropReplanner("a new crafting list");
        watch = null;
        expertPlan = null;
        qualityNote = null;
        LastPlannedQuality = -1;
        SteadyHandUsed = 0;
        MiracleUsed = 0;
        ForgetOpening();
        ForgetLive();
        Go(Step.NextRecipe);
    }

    private void ForgetOpening()
    {
        openingResolves = 0;
        openingWithout = false;
    }

    private void ForgetLive()
    {
        live = null;
        liveChecked = false;
        windowChecked = false;
        solveAgainAfterCraft = false;
    }

    /// <summary>Pause after the craft that's under way (or right away between crafts).</summary>
    public void RequestPause(bool stopping = false)
    {
        // A stop cancels a pending handover. There is no gathering job to close the log for.
        Progress.RequestPause(stopping, FinishingCraft);
    }

    /// <summary>Pause after the current craft and close the crafting log, so gathering can take over.</summary>
    public void RequestYield()
    {
        Progress.RequestYield();
        if (IsPaused || WaitingForReadyRecipe) Pause();
    }

    public void Resume()
    {
        Progress.Resume();
        lastPlan = null;
        if (step is Step.Paused or Step.WaitingForReadyRecipe || step == Step.LeaveStance && Progress.AfterLeave == Step.Paused)
        {
            if (serving?.Expired(DateTime.UtcNow) == true) serving = null;
            preClickReplans = 0;
            var next = Current != null && doneThisJob < Current.Crafts ? Step.SwitchJob : Step.NextRecipe;
            if (step == Step.LeaveStance) Progress.AfterLeave = next;
            else Go(next);
        }
    }

    /// <summary>Gathering is done: craft everything left, skipping recipes whose materials are missing.</summary>
    public void FinalPass()
    {
        availability.FinalPass();
        Resume();
    }

    /// <summary>Getting off the mount before crafting: since when, and how often the button was pressed.</summary>
    private DateTime dismountSince;
    private int dismountPresses;
    private ulong? descentRequest;

    private void EndLanding()
    {
        if (descentRequest is { } ours && Game.Navigator.ActiveRequest == ours) Game.Navigator.Stop();
        descentRequest = null;
        dismountSince = default;
        dismountPresses = 0;
    }

    /// <summary>
    /// Nothing about crafting works on a mount (the job change, the log, the synthesis), and the run can arrive
    /// mounted or in the air (after travelling ahead to a timed node). Gets off first, landing when flying; when a
    /// landing doesn't take, tries a descent the worker can cancel on handoff. True while still on the mount.
    /// </summary>
    private bool GetOffMount()
    {
        var c = Services.Condition;
        if (!MountedOrFlying)
        {
            EndLanding();
            return false;
        }
        var now = DateTime.UtcNow;
        if (dismountSince == default) dismountSince = now;
        if (now - dismountSince > TimeSpan.FromSeconds(40))
        {
            var reason = L("Couldn't get off the mount to craft.");
            if (result != null) Fail(reason, reviewResult: true);
            else CannotPrepare(reason);
            return true;
        }
        if (Game.Navigator.Busy) { Status = L("Flying down to the ground to craft"); return true; }
        // Every third press a descent of its own, which the worker can identify and cancel (descentRequest).
        if (c[ConditionFlag.InFlight] && dismountPresses > 0 && dismountPresses % 3 == 0
            && Services.Objects.LocalPlayer is { } me && Game.Navigator.NearestPoint(me.Position, 5f, 60f) is { } ground)
        {
            if (Game.Navigator.MoveTo(ground, true, mayMount: false)) descentRequest = Game.Navigator.ActiveRequest;
            dismountPresses++;
            Wait(1);
            return true;
        }
        dismountPresses++;
        Status = c[ConditionFlag.InFlight] ? L("Landing to craft") : L("Getting off the mount to craft");
        ActionManager.Instance()->UseAction(ActionType.GeneralAction, 23);
        Wait(1.5);
        return true;
    }

    public void Tick()
    {
        // The run ended: a note still waiting for its HQ chance isn't said any more.
        if (Finished || step == Step.Idle) qualityNote = null;
        if (Finished || step is Step.Idle or Step.Paused) return;
        try
        {
            // A Quick Synthesis batch runs to its counted end first: a pause or stop quits it through its own window.
            if (quick != null) { QuickTick(); return; }
            // Accepted input can still be on its way while the game looks idle. Observe it before yielding or sending more.
            if (AwaitSubmittedSetup()) return;
            // A yield before the synthesis click releases the worker even if it is still trying to land.
            // A repair already in progress finishes its confirmation before handing over.
            if (pauseRequested && (step is Step.SwitchJob or Step.Consumables or Step.Solve or Step.OpenRecipe or Step.Ingredients
                || step == Step.Repair && deadline == default || step == Step.Materia && !extraction.MateriaPending || step == Step.Synthesize && result == null))
            {
                // After a final result, the repair still gets its first input before we hand over.
                if (!FinalRepairPending)
                {
                    solving = null;
                    Pause();
                    return;
                }
            }
            // A previous window may have paused mid-batch on a different recipe. Only the framework
            // tick may check the live inventory, as the player can resume from the drawing thread.
            if (step == Step.SwitchJob && Current != null && doneThisJob < Current.Crafts && !Allowed(Current))
            {
                DeferCurrent();
                return;
            }
            // Crafting: the serve process stays (it ends a few minutes after the last tick in a pause, and when the run stops).
            if (serveKey != null && !WaitingForReadyRecipe)
            {
                if (!core.Config.Crafting.ReactToConditions) DropReplanner("adapting to crafting conditions was turned off");
                else if (!raphael.Server.KeepAlive(serveKey)) raphael.Server.Prepare(serveRequest!, serveSim!, serveKey);
            }
            // Our own Acting and WaitResult steps keep running until the result is confirmed.
            if (step is Step.SwitchJob or Step.LeaveStance or Step.Repair && WaitForSynthesis()) return;
            if (step == Step.Repair && CraftRepair.SkipFinal(doneThisJob >= Current!.Crafts,
                    GameState.CurrentJob == Current.Recipe.Job.ClassJobId(),
                    Services.Condition[ConditionFlag.Mounted] || Services.Condition[ConditionFlag.InFlight]))
            {
                DebugLog.Write("crafter", "skipped final repair while mounted, flying or on a different job");
                Go(Step.NextRecipe);
                return;
            }
            if (DateTime.UtcNow < waitUntil) return;
            // Extraction is optional and has no current recipe to defer if dismounting fails.
            if (step is Step.SwitchJob or Step.Repair or Step.Consumables or Step.OpenRecipe or Step.Ingredients or Step.Synthesize && GetOffMount()) return;
            // Seated, the game won't open the crafting log: the character stands up first (the activities wait meanwhile).
            if (step is Step.SwitchJob or Step.Repair or Step.Materia or Step.OpenRecipe or Step.Synthesize && Seat.StandFirst("crafting")) return;
            if (WaitingForReadyRecipe)
            {
                // Fresh materials or a new gathering window can make a recipe available again.
                if (pauseRequested) Pause();
                else if (HasReadyWork()) Go(Step.NextRecipe);
                else Wait(1);
                return;
            }
            FlushQualityNote();
            // Both the solver and the recipe window need the physical stock, even while the log locks an item.
            var needsStock = step == Step.Ingredients || step == Step.Solve && solving == null ||
                             step == Step.Consumables && serving == null || step == Step.Synthesize && result == null && deadline == default;
            if (needsStock && Current is { Cosmic: false })
            {
                recipeGear ??= RecipeGear.For(Current.Recipe);
                if (recipeGear != null && !recipeGear.Refresh())
                {
                    Fail(L("Couldn't check your bags before crafting. Check your inventory and try again."));
                    return;
                }
            }
            // The previous craft can use up the last available ingredients. Defer the rest
            // before spending food or planning a rotation for an item we cannot make yet.
            if (step is Step.Consumables or Step.Solve && availability.CheckMaterialsBeforeSetup(serving != null, solving != null)
                && Missing(Current!) != null)
            {
                DebugLog.Write("crafter", $"deferred recipe {Current!.Recipe.RecipeId}: materials missing before setup");
                DeferCurrent();
                return;
            }
            switch (step)
            {
                case Step.NextRecipe: NextRecipe(); break;
                case Step.LeaveStance: LeaveStance(); break;
                case Step.SwitchJob: SwitchJob(); break;
                case Step.Repair: Repair(); break;
                case Step.Materia: Materia(); break;
                case Step.Consumables: Consumables(); break;
                case Step.Solve: Solve(); break;
                case Step.OpenRecipe: OpenRecipe(); break;
                case Step.Ingredients: Ingredients(); break;
                case Step.Synthesize: Synthesize(); break;
                case Step.Acting: Acting(); break;
                case Step.WaitResult: WaitResult(); break;
                case Step.AfterCraft: AfterCraft(); break;
            }
        }
        catch (Exception e)
        {
            Services.Log.Error(e, "Crafter step {Step} failed", step);
            // A synthesis under way holds the materials: its result needs a look, as every other mid-craft failure's does.
            Fail(L($"Crafting hit an error: {e.Message}"), reviewResult: SynthesisUnderWay);
        }
    }

    // ------------------------------------------------------------------ steps

    private void ArchiveFinishedRecipe(bool failing = false)
    {
        if (Current == null || Handoff != CraftHandoff.FinishRecipe) return;
        History.Add((Current, doneThisJob, null));
        Current = null;
        try { core.Config.Save(); }
        catch (Exception e) when (failing)
        {
            // A second error must not hide the original failure or interrupt cleanup.
            Services.Log.Warning("Could not save crafting settings after a failed step ({Type})", e.GetType().Name);
        }
    }

    private void NextRecipe()
    {
        if (Progress.ArchiveAndPauseIfRequested(() => ArchiveFinishedRecipe(), PreparePause))
        {
            EnterStep();
            return;
        }
        if (Current == null)
        {
            if (pending.Count == 0)
            {
                // The last craft's spiritbond isn't wasted: gear at 100% gives its materia before the crafting ends.
                if (MateriaNow()) Go(Step.Materia);
                else EndOfQueue();
                return;
            }
            if (!QueueReady()) return;
            // While deferring, take the first recipe that can be crafted now; otherwise strictly in order.
            var next = availability.ReadyRecipesOnly ? pending.FirstOrDefault(ReadyToCraft) : pending[0];
            if (next == null)
            {
                var blocked = availability.BlockedReason;
                if (!availability.BetweenWindows && blocked != null) { Fail(blocked); return; }
                if (MateriaNow()) { Go(Step.Materia); return; }
                Status = blocked == null ? L("Waiting for materials") : L("Waiting for the next gathering or fishing window");
                CurrentAction = "";
                Go(Step.WaitingForReadyRecipe);
                return;
            }
            // Check the outgoing gear before switching jobs. Leave the next recipe queued so a pause
            // or a change in bag space during extraction cannot bypass its material check.
            if (Missing(next) == null && MateriaNow(next)) { Go(Step.Materia); return; }
            pending.Remove(next);
            Current = next;
            Progress.StartRecipe();
            doneThisJob = 0;
            preClickReplans = 0;
            normalQualityPart = false;
            quickBatch = 0;
            macro.Clear();
            ForgetOpening();
            ForgetLive();
            DropReplanner("another recipe");
        }

        var catalog = core.Plans.Catalog!;
        if (Missing(Current) is { } missing)
        {
            if (SpaceCraft.ReturnOnShortage(Current.RequireHq, CanStartForSpace)) return;
            var reason = L($"missing {missing.Amount}× {catalog.ItemName(missing.ItemId)} in your bags");
            var message = L($"Skipped {catalog.ItemName(Current.Recipe.ItemId)}: {reason}.");
            if (Current.RequireHq) { Fail(message); return; }
            log(message, true);
            History.Add((Current, doneThisJob, reason));
            CraftsTotal -= Current.Crafts - doneThisJob;
            Current = null;
            Go(Step.NextRecipe);
            return;
        }

        if (CanStartForSpace?.Invoke(Current.Recipe) == false) return;
        Status = L($"Getting ready for {catalog.ItemName(Current.Recipe.ItemId)}");
        Go(Step.SwitchJob);
    }

    private bool WaitForSynthesis()
    {
        var now = DateTime.UtcNow;
        if (now < waitUntil) return true;
        // Acting and WaitResult own our synthesis. The pending-result check is defensive
        // in case a future setup path reaches this guard before the window is visible.
        var ready = Progress.Repair.Check(now, result != null, Visible("Synthesis"), Visible("SynthesisSimple"),
            Services.Condition[ConditionFlag.ExecutingCraftingAction]);
        if (ready == RepairReadiness.Ready) return false;
        if (ready == RepairReadiness.TimedOut)
        {
            Fail(L("A synthesis is still open. Finish it before starting again."));
            return true;
        }
        Status = L("Finish your current synthesis first.");
        Wait(0.2);
        return true;
    }

    private void LeaveStanceFor(Step destination)
    {
        Progress.AfterLeave = destination;
        Go(Step.LeaveStance);
    }

    /// <summary>Closes the recipe log so the job can change, items can be used or gear repaired.</summary>
    private void LeaveStance()
    {
        if (!InStanceOrLog)
        {
            Go(Progress.AfterLeave);
            return;
        }
        if (Progress.CloseFailure(DateTime.UtcNow) is { } failure)
        {
            Fail(failure);
            return;
        }
        if (Addon("RecipeNote") is var note && note != null) note->Close(true);
        if (Addon(CosmicNotebook) is var cosmic && cosmic != null) cosmic->Close(true);
        Wait(0.5);
    }

    private void SwitchJob()
    {
        var job = Current!.Recipe.Job.ClassJobId();
        var equipped = GameState.CurrentJob;
        if (equipped == job)
        {
            // After a change of ours, the materia check and the repair read the new class's gear.
            if (deadline != default)
            {
                classSeen ??= DateTime.UtcNow;
                var since = DateTime.UtcNow - classSeen.Value;
                if (!Gearsets.Settled(since, out var allOn)) { Wait(0.1); return; }
                DebugLog.Write("crafter", string.Create(System.Globalization.CultureInfo.InvariantCulture, $"the new class's gear: {(allOn ? "went on" : "the whole gearset wasn't seen on, going on")} {since.TotalSeconds:0.0} s after the class changed"));
            }
            Go(!Current.Cosmic && materia.Equipped(equipped) ? Step.Materia : Step.Repair);
            return;
        }
        if (equipped != 0 && (InStanceOrLog || Visible("Synthesis")))
        {
            LeaveStanceFor(Step.SwitchJob);
            return;
        }
        if (deadline == default)
        {
            Status = L($"Switching to {Current.Recipe.Job}");
            deadline = DateTime.UtcNow + SetupWindow;
            lastEquip = default;
            lastPlan = null;
        }
        if (DateTime.UtcNow > deadline) { CannotPrepare(L($"Couldn't switch to {Current.Recipe.Job}.")); return; }
        if (equipped != 0 && !GameState.Occupied && DateTime.UtcNow - lastEquip > TimeSpan.FromSeconds(2.5) && !Services.Condition[ConditionFlag.Gathering]
            && !Services.Condition[ConditionFlag.Fishing] && !Services.Condition[ConditionFlag.Casting])
        {
            var gearset = GameState.BestGearset(job);
            if (gearset < 0) { CannotPrepare(L($"Save a gearset for {Current.Recipe.Job} to craft this recipe.")); return; }
            if (GameState.EquipGearset(gearset)) TrackSetup(job);
            lastEquip = DateTime.UtcNow;
        }
        Wait(0.3);
    }

    private void RepairFailed(string reason)
    {
        CloseIfOpen("Repair");
        if (CraftRepair.Failure(doneThisJob >= Current!.Crafts) == RepairStep.Fail) { Fail(reason); return; }
        log(reason, true);
        Go(Step.NextRecipe);
    }

    private void Repair()
    {
        var threshold = core.Config.Crafting.RepairBelow;
        var condition = threshold > 0 ? GameState.LowestGearCondition() : 100;
        var next = CraftRepair.Next(threshold, condition, doneThisJob >= Current!.Crafts);
        if (next == RepairStep.NextRecipe) { CloseIfOpen("Repair"); Go(Step.NextRecipe); return; }
        if (next == RepairStep.Ready)
        {
            CloseIfOpen("Repair");
            Go(Step.Consumables);
            return;
        }
        if (InStanceOrLog) { LeaveStanceFor(Step.Repair); return; }
        var guard = Progress.Repair;
        if (!guard.Started)
        {
            Status = L("Repairing gear");
            log(L($"Gear below {threshold}%; repairing."), false);
        }
        var now = DateTime.UtcNow;
        switch (guard.BeforeInput(now, Scene.Busy, deadline))
        {
            case RepairReadiness.Wait: Wait(0.2); return;
            case RepairReadiness.TimedOut:
                RepairFailed(SelfRepair.TimedOut);
                return;
        }
        var step = SelfRepair.Step();
        if (step.Problem is { } problem) { RepairFailed(problem); return; }
        if (step.Sent)
        {
            deadline = CraftRepair.OnInput(now, deadline);
            lastPlan = null;
        }
        Wait(step.Wait);
    }

    private static bool MountedOrFlying => Services.Condition[ConditionFlag.Mounted] || Services.Condition[ConditionFlag.InFlight];

    private bool MateriaNow(CraftJob? next = null)
    {
        if (HoldMateria?.Invoke() == true) return false;
        if (materia.EligibleLast(DateTime.UtcNow, GameState.CurrentJob, Current?.Recipe.Job.ClassJobId()) is not { } last)
            return false;
        if (MountedOrFlying)
        {
            if (core.Config.Run.ExtractMateria) DebugLog.Write("crafter", "skipped materia check while mounted or flying");
            return false;
        }
        return extraction.MateriaDueBeforeCraft(last, next == null ? null : (next.Recipe.RecipeId, next.Cosmic),
            incomingGear: Current != null);
    }

    private void AfterMateria()
    {
        if (pauseRequested) Pause();
        else if (Current == null) Go(Step.NextRecipe);
        else if (GameState.CurrentJob != Current.Recipe.Job.ClassJobId()) RecoverRecipeJob();
        else Go(Step.Repair);
    }

    private void EndOfQueue()
    {
        Status = L("All crafts done");
        if (InStanceOrLog) LeaveStanceFor(Step.Finished);
        else Go(Step.Finished);
    }

    /// <summary>Check the outgoing or newly equipped crafting gear, respecting the free-slot limit.</summary>
    private void Materia()
    {
        if (extraction.MateriaPending)
        {
            // Mounting or a manual class change can finish between starting extraction and its first tick.
            var changed = materia.EligibleLast(DateTime.UtcNow, GameState.CurrentJob, Current?.Recipe.Job.ClassJobId()) == null;
            extraction.Tick(yieldAfterPiece: leaveStanceOnPause || MountedOrFlying, jobChanged: changed);
            if (extraction.MateriaPending) { Status = extraction.Status; return; }
            if (extraction.MateriaHandedOff && !leaveStanceOnPause)
                DebugLog.Write("crafter", "stopped materia extraction after mounting or changing job");
            materia.End(DateTime.UtcNow, changed ? null : Gathering.Upkeep.FullySpiritbonded() > 0, extraction.MateriaHandedOff);
            AfterMateria();
            return;
        }
        // NextRecipe already compared the queued recipe for outgoing gear. A newly equipped
        // crafter has a Current recipe instead, which still needs its mission check.
        if (!MateriaNow(Current)) { AfterMateria(); return; }
        if (InStanceOrLog || Visible("Synthesis")) { LeaveStanceFor(Step.Materia); return; }
        if (extraction.BeginMateria()) { Status = extraction.Status; return; }
        DebugLog.Write("crafter", "materia extraction couldn't start (combat, a mount or the crafting stance); trying again later");
        materia.End(DateTime.UtcNow, piecesLeft: true);
        AfterMateria();
    }

    private void Consumables()
    {
        if (Current is not { UseConsumables: true }) { serving = null; Go(Step.Solve); return; }
        var now = DateTime.UtcNow;
        if (serving == null)
        {
            if (NextServing(report: true) is not { } next) { Go(Step.Solve); return; }
            if (InStanceOrLog) { LeaveStanceFor(Step.Consumables); return; }
            serving = new CraftConsumable(next.Item, next.Hq, now);
            Status = next.Item.Kind == ConsumableKind.Medicine ? L("Taking medicine") : L("Eating");
        }
        var item = serving.Item;
        var stock = GameState.BagCount(item.ItemId, serving.Hq);
        // The bags' count for the receipt; only the copies not reserved for another activity may be used.
        var free = ConsumableCount(item.ItemId, serving.Hq);
        var seconds = GameState.BuffSecondsLeft(item, serving.Hq);
        var busy = GameState.ItemUseBlocker();
        var actionStatus = busy == ItemBusy.None ? GameState.ActionStatus(ActionType.Item, GameState.ItemActionId(item.ItemId, serving.Hq)) : 0;
        switch (serving.Next(now, seconds, BuffNeeded(), stock, busy == ItemBusy.None && actionStatus == 0))
        {
            case ServingAction.Use:
                if (stock > 0 && free <= 0)
                {
                    // Only reserved copies left: look again (the other quality, or crafting without it).
                    serving = null;
                    break;
                }
                // A move or a gear change can invalidate the detour before using food or medicine.
                if (CanStartForSpace?.Invoke(Current.Recipe) == false) { serving = null; return; }
                var accepted = GameState.UseItem(item.ItemId, serving.Hq);
                serving.Submitted(now, stock, accepted);
                lastPlan = null;
                DebugLog.Write("crafter", $"{item.Kind} {item.ItemId}{(serving.Hq ? " HQ" : "")}: attempt {serving.Attempts} {(accepted ? "accepted" : "refused")}, {stock} in the bags before");
                break;
            case ServingAction.Active:
                warnedOnce.Add("active" + item.ItemId);
                DebugLog.Write("crafter", $"{item.Kind} {item.ItemId}: effect confirmed, {seconds:0} s left");
                serving = null;
                break;
            case ServingAction.Missing:
                serving = null; // Recheck the bags for a normal-quality serving or report the missing item.
                break;
            case ServingAction.Failed:
                DebugLog.Write("crafter", $"{item.Kind} {item.ItemId}: effect unconfirmed after {serving.Attempts} attempts, {stock} in bags, {seconds:0} s left, blocker {busy}, action status {actionStatus}");
                serving = null;
                CannotPrepare(L($"Couldn't confirm the effect of {item.Name} before crafting. Check the item and its cooldown."));
                return;
        }
        Wait(0.25);
    }

    private (ConsumableInfo Item, bool Hq)? NextServing(bool report)
    {
        var (food, medicine) = core.Config.Consumables.For(Discipline.Hand);
        var needed = BuffNeeded();
        foreach (var choice in new[] { food, medicine })
        {
            if (choice.ItemId == 0) continue;
            if (core.Plans.Catalog!.Consumable(choice.ItemId) is not { } item)
            {
                if (report && warnedOnce.Add("unknown" + choice.ItemId))
                    log(L($"Couldn't identify the effect of {core.Plans.Catalog.ItemName(choice.ItemId)}. Crafting without it."), true);
                continue;
            }
            var (hq, stock) = CraftConsumable.StockFor(choice.Hq, ConsumableCount(item.ItemId, false), ConsumableCount(item.ItemId, true));
            var seconds = GameState.BuffSecondsLeft(item, hq);
            if (seconds > needed)
            {
                if (report && warnedOnce.Add("active" + item.ItemId))
                    DebugLog.Write("crafter", $"{item.Kind} {item.ItemId}: selected effect already active, {seconds:0} s left");
                continue;
            }
            if (stock > 0) return (item, hq);
            if (report && warnedOnce.Add("none" + item.ItemId))
                log(L($"No {item.Name} left; crafting without it."), true);
        }
        return null;
    }

    private CraftPreparation? preparation;
    /// <summary>The Craftsmanship, Control and CP the rotation in hand was planned with.</summary>
    private int[]? macroStats;
    /// <summary>The class and stats the last recipe was planned with; null once the class, the gear, the food or a pause may have changed them.</summary>
    private (uint Job, int[] Stats)? lastPlan;

    /// <summary>
    /// How long food and medicine must last for the next craft not to lose them partway: the craft's steps at the time
    /// an action takes here, and half a minute more (at least a minute and a half).
    /// </summary>
    private double BuffNeeded() => Math.Max(90, core.Config.Timings.SecondsPerAction * Math.Max(macro.Count, 25) + 30);

    /// <summary>
    /// Before the next craft: food or medicine picked and in the bags would run out during it, or the stats are no longer
    /// the ones the rotation was planned with (a buff ran out with nothing left to renew it).
    /// </summary>
    private bool RefreshDue()
    {
        return Current is { UseConsumables: true } && (NextServing(report: false) != null ||
            macroStats != null && macro.Count > 0 && !GameState.LiveStats(Discipline.Hand).SequenceEqual(macroStats));
    }

    private void Solve()
    {
        quickBatch = 0;
        var r = Current!.Recipe;
        if (solving != null && GameState.CurrentJob != r.Job.ClassJobId()) solving = null;
        if (solving == null)
        {
            var stats = GameState.LiveStats(Discipline.Hand);
            var ready = (preparation ??= new()).Check(GameState.CurrentJob, r.Job.ClassJobId(), stats,
                macro.Count > 0 ? macroStats : null, DateTime.UtcNow, lastPlan);
            if (ready == CraftReadiness.EquipJob) { RecoverRecipeJob(); return; }
            if (ready == CraftReadiness.UseRotation) { Go(Step.OpenRecipe); return; }
            if (ready == CraftReadiness.Unavailable) { CannotPrepare(L($"Couldn't read stable crafting stats for {r.Job}. Check the equipped gearset.")); return; }
            if (ready == CraftReadiness.Wait)
            {
                Status = L("Reading your stats");
                Wait(0.3);
                return;
            }
            lastPlan = (GameState.CurrentJob, stats);
            // Far above a recipe that wants no quality: the game's Quick Synthesis instead of a rotation.
            if (CanStartForSpace == null && (quickBatch = QuickSynthesizer.Plan(Current!, doneThisJob, stats, core.Config.Crafting, pending,
                    id => IngredientCount(id, false), quickRefused)) > 0)
            {
                Go(Step.OpenRecipe);
                return;
            }
            if (macro.Count > 0)
            {
                DebugLog.Write("crafter", $"stats now {string.Join("/", stats)}, the rotation was planned for {string.Join("/", macroStats!)}: planning again");
                macro.Clear();
            }
            Services.Log.Information("Solving {Recipe} at Craftsmanship {C}, Control {Co}, CP {Cp}, level {L}", r.RecipeId, stats[0], stats[1], stats[2], GameState.JobLevel(r.Job.ClassJobId()));
            var c = core.Config.Crafting;
            var manipulation = core.Plans.Catalog!.ManipulationQuest.TryGetValue(r.Job.ClassJobId(), out var quest) && QuestManager.IsQuestComplete(quest);
            var hqIn = Current.Cosmic ? null : HqIngredients(Current);
            var specialist = c.UseSpecialistActions && GameState.SpecialistEquipped() && !Current.Cosmic && !specialistRefused;
            if (specialist && GameState.Delineations < DelineationsPerCraft)
            {
                specialist = false;
                if (warnedOnce.Add("delineations"))
                    log($"Fewer than {DelineationsPerCraft} {core.Plans.Catalog!.ItemName(GameState.Delineation)} in the bags ({GameState.Delineations}): "
                        + "specialist actions use one each, so the rotations leave them out.", true);
            }
            macroStats = stats;
            var request = new RaphaelRequest(r.RecipeId, GameState.JobLevel(r.Job.ClassJobId()), stats[0], stats[1], stats[2],
                manipulation, specialist,
                Current.TargetQuality, hqIn, PlansWithout(Current) ? 0 : SteadyHandFor(Current),
                Live: Current.LiveRecipe ? live : null);
            Status = L("Working out the rotation");
            DebugLog.Write("crafter", $"solve recipe {r.RecipeId} ({core.Plans.Catalog!.ItemName(r.ItemId)}), level {request.Level}, stats {request.Craftsmanship}/{request.Control}/{request.Cp}, "
                                      + $"Steady Hand {request.SteadyHand}, target {request.TargetQuality?.ToString() ?? "max"}, specialist {request.Specialist}, manipulation {request.Manipulation}, cosmic {Current.Cosmic}"
                                      + (request.Live is { } l ? $", the game's numbers ({l})" : ""));
            raphael.ForgetFailure(request);
            macroHq = hqIn;
            solvingFor = request;
            solving = raphael.Solve(request, forCraft: true);
            Wait(0.1);
            return;
        }
        if (!solving.IsCompleted) { Wait(0.1); return; }
        var task = solving;
        solving = null;
        if (!task.IsCompletedSuccessfully)
        {
            normalQualityPart = false;
            var why = task.Exception?.GetBaseException().Message ?? "cancelled";
            // A solve the Steady Hand check asked for: the check decides what comes next (no charges, or stop before Synthesize).
            if (openingResolves > 0)
            {
                DebugLog.Write("crafter", $"[!] the solve before Synthesize failed ({why}), Steady Hand {solvingFor?.SteadyHand}");
                macro.Clear();
                planned = null;
                plannedFor = null;
                Go(Step.Synthesize);
                return;
            }
            // No quality wanted: Basic Synthesis finishes the item just the same.
            if (Current.TargetQuality == 0)
            {
                log(L($"{why} Finishing {core.Plans.Catalog!.ItemName(r.ItemId)} with Basic Synthesis instead."), true);
                macro = new List<uint> { BasicSynthesis };
                planned = null;
                plannedFor = null;
                Go(Step.OpenRecipe);
                return;
            }
            CannotPrepare(L($"Raphael couldn't plan {core.Plans.Catalog!.ItemName(r.ItemId)}. {why}"), onlyThisRecipe: true);
            return;
        }
        var solution = task.Result;
        if (!PlanReady(r, solution)) return;
        // A part a later recipe takes in its equipment slot, and the parts made for it, get no quality: the game's picker is
        // given only NQ pieces or HQ ones this run crafted (anything else waits for the player), and far above the recipe the
        // fastest rotation's Delicate Synthesis fills the quality (2026-12-20 report). Nor does it react to conditions (WatchStep); a re-plan after a refusal is swapped too.
        normalQualityPart = solvingFor is { TargetQuality: 0 }
            && CraftWithoutQuality.PartsWithoutQuality([r, .. pending.Select(j => j.Recipe)], RecipeGear.ItemOf,
                PlainEquipmentParts ? EquipmentParts() : null).Contains(r.ItemId);
        if (normalQualityPart && CraftWithoutQuality.WithoutQuality(solution) is { } plain)
        {
            DebugLog.Write("crafter", $"recipe {r.RecipeId} is or goes into a later recipe's equipment piece: rotation {string.Join(" ", solution.Actions)} "
                                      + $"becomes {string.Join(" ", plain.Actions)}, which adds no quality");
            solution = plain;
        }
        macro = solution.Actions.ToList();
        planned = solution;
        plannedFor = solvingFor;
        // Prepare the live solver while the recipe opens and the ingredients go in.
        WarmReplanner();
        LastPlannedQuality = solution.FinalQuality;
        DebugLog.Write("crafter", $"rotation {macro.Count} steps, quality {solution.FinalQuality} of {solution.MaxQuality}: {string.Join(" ", macro)}");
        var name = core.Plans.Catalog!.ItemName(r.ItemId);
        if (solvingFor is { } asked)
            LastSolve = $"{name} (recipe {r.RecipeId}{(Current.Hq ? ", HQ" : "")}): Craftsmanship {asked.Craftsmanship}, Control {asked.Control}, CP {asked.Cp}, level {asked.Level}, "
                        + $"HQ ingredients {(asked.AnyHqIngredients ? string.Join("/", asked.HqIngredients!) : "none")}, {solution.Actions.Count} steps, quality {solution.FinalQuality} of {solution.MaxQuality}";
        // A Normal-condition projection cannot certify the item that will land in the bags.
        if (Current.RequireHq && solution.ReachesMax && warnedOnce.Add("HQ result"))
            log(L("Full quality is predicted under normal conditions. A poor step can change the result. The order stops if a required item comes out NQ."), false);
        // Aiming for HQ but even the best rotation falls short: say so once, with what would help.
        if (Current.Hq && Current.Quality == null && !Current.Cosmic && solution is { ReachesMax: false, MaxQuality: > 0, FinalQuality: >= 0 }
            && warnedOnce.Add($"quality {r.RecipeId} {solution.FinalQuality}"))
        {
            var allHq = macroHq != null && Current.Recipe.Ingredients.Where(i => !Items.IsCrystal(i.ItemId)).Select(i => i.Amount).SequenceEqual(macroHq);
            var head = L($"{name}: the best rotation reaches {solution.FinalQuality:N0} of {solution.MaxQuality:N0} quality");
            var hint = allHq ? L("Food and medicine (Character page) or better gear raise it.") : L("More HQ ingredients, food and medicine (Character page) or better gear raise it.");
            // A required result needs its warning before the click. Optional estimates can wait.
            if (Current.RequireHq)
                log(L($"{head}. HQ is uncertain. An NQ result will stop this order. {hint}"), true);
            else if (solvingFor is { } asked2 && solution.Simulable && CraftActions.NormalConditions(r.RecipeId))
                qualityNote = (asked2, solution, head, hint, core.Config.Crafting.ReactToConditions, CraftActions.EnhancedGood(), DateTime.UtcNow);
            else log(L($"{head}, so it comes out HQ only sometimes. {hint}"), true);
        }
        Go(Step.OpenRecipe);
    }

    /// <summary>
    /// The Stellar Steady Hand charges this craft plans with: what the mission still lends, shared over the final item's
    /// crafts still to make when the job shares them (this one and the sharing jobs still waiting).
    /// </summary>
    private int SteadyHandFor(CraftJob job)
    {
        var left = SteadyHandLeft(job);
        if (!job.ShareSteadyHand) return left;
        var craftsLeft = job.Crafts - doneThisJob + pending.Where(j => j.ShareSteadyHand).Sum(j => j.Crafts);
        return SteadyHandSplit.ForCraft(left, craftsLeft);
    }

    /// <summary>
    /// What the mission still lends this job, from the shared balance (<see cref="CoreContext.SteadyHand"/>): the duty
    /// action slot's count when it can be read, else the last reliable count less the uses confirmed since.
    /// </summary>
    private int SteadyHandLeft(CraftJob job)
    {
        var balance = core.SteadyHand.Balance;
        return CosmicCraftActions.Left(job.SteadyHand, SteadyHandUsed, job.UseLiveCharges, balance.Known, balance.Uses);
    }

    /// <summary>
    /// What a running craft may still count on, from the duty action slot only (<see cref="CosmicCraftActions.SeenMidCraft"/>):
    /// null while it can't be read. A slot not yet lower after a use only counts one more, which never takes a charge.
    /// </summary>
    private int? SteadyHandSeen(CraftJob job)
        => CosmicCraftActions.SeenMidCraft(job.SteadyHand, SteadyHandUsed, job.UseLiveCharges, DutyActions.Charges(StellarSteadyHand));

    /// <summary>
    /// The HQ ingredients a craft of this job gets, per ingredient of the recipe in its order (crystals left out, as
    /// Raphael takes them): the HQ ones in the bags go in first (see <see cref="Ingredients"/>). Null when the craft
    /// doesn't aim for HQ.
    /// </summary>
    private int[]? HqIngredients(CraftJob job)
        => job.Hq && job.Quality == null
            ? job.Recipe.Ingredients.Where(i => !Items.IsCrystal(i.ItemId) && GameState.CanBeHq(i.ItemId))
                .Select(i => Math.Min(i.Amount, IngredientCount(i.ItemId, true))).ToArray()
            : null;

    private void OpenRecipe()
    {
        var id = Current!.Recipe.RecipeId;
        if (Current.Cosmic) { OpenCosmicRecipe(id); return; }
        if (SelectedRecipe() == id && Ready("RecipeNote"))
        {
            // A quest recipe the game adjusts: once the log shows it, plan for the game's numbers if they differ.
            if (Current.LiveRecipe && !liveChecked)
            {
                liveChecked = true;
                if (CheckLiveRecipe())
                {
                    macro.Clear();
                    Go(Step.Solve);
                    return;
                }
            }
            Wait(0.4);
            Go(Step.Ingredients, keepWait: true);
            return;
        }
        if (deadline == default) deadline = DateTime.UtcNow + SetupWindow;
        if (DateTime.UtcNow > deadline) { Fail(L("The recipe didn't open.")); return; }
        Status = L("Opening the recipe");
        var agent = AgentRecipeNote.Instance();
        if (Scene.Busy || agent == null) return;
        // Opening a different recipe can reuse the same notebook id.
        recipeGear?.PrepareAgain(closedLog: true);
        agent->OpenRecipeByRecipeId(id);
        TrackSetup(id);
        Wait(1);
    }

    /// <summary>The mission's crafting log (Cosmic Exploration).</summary>
    private const string CosmicNotebook = "WKSRecipeNotebook";
    private static string MissionRecipeOpenFailure => L("The mission's crafting log didn't open on its recipe.");

    /// <summary>
    /// A mission recipe: the game opens the mission's own crafting log for it, listing only the mission's recipes;
    /// the right one is picked by its row (as Artisan does it).
    /// </summary>
    private void OpenCosmicRecipe(uint id)
    {
        var now = DateTime.UtcNow;
        missionSetup ??= new(now);
        var notebook = Addon(CosmicNotebook);
        var ready = notebook != null && GenericHelpers.IsAddonReady(notebook);
        if (ready && SelectedRecipe() == id) { Wait(0.4); Go(Step.Ingredients, keepWait: true); return; }
        if (deadline == default) deadline = now + MissionRecipeSetup.Window;
        if (now > deadline || missionSetup.Expired(now)) { Fail(MissionRecipeOpenFailure); return; }
        Status = L("Opening the mission's recipe");
        if (Scene.Busy) return;
        var row = ready ? RecipeRow(id) : -1;
        var input = row >= 0 ? MissionRecipeInput.SelectRow : MissionRecipeInput.OpenList;
        var agent = row < 0 ? AgentRecipeNote.Instance() : null;
        if (row < 0 && agent == null) return;
        if (!missionSetup.TrySubmit(input, now, out var repeated)) { Fail(MissionRecipeOpenFailure); return; }
        if (row >= 0)
        {
            Callback.Fire(notebook, false, 0, row);
            Wait(0.6);
        }
        else
        {
            agent->OpenRecipeByRecipeId(id);
            Wait(1);
        }
        submittedSetup = new(row >= 0 ? id : null, DateTime.UtcNow, MissionRecipeSetup.Window, repeated);
        retryingSetup = false;
    }

    private TimeSpan SetupWindow => step == Step.SwitchJob ? TimeSpan.FromSeconds(15)
        : Current!.Cosmic ? MissionRecipeSetup.Window : TimeSpan.FromSeconds(10);

    private void TrackSetup(uint? expected) => submittedSetup = new(expected, DateTime.UtcNow, SetupWindow, retryingSetup);

    private bool AwaitSubmittedSetup()
    {
        if (submittedSetup is not { } request) return false;
        var now = DateTime.UtcNow;
        if (now < waitUntil) return true;
        uint? observed = null;
        if (step == Step.SwitchJob)
            observed = GameState.CurrentJob;
        else if (Addon(Current!.Cosmic ? CosmicNotebook : "RecipeNote") is var notebook && notebook != null && notebook->IsVisible && GenericHelpers.IsAddonReady(notebook))
        {
            var selected = SelectedRecipe();
            // A mission opens a list first. Its own recipe must be present before the worker can select the row.
            if (request.ExpectedId.HasValue || selected == Current.Recipe.RecipeId || RecipeRow(Current.Recipe.RecipeId) >= 0)
                observed = selected;
        }
        switch (request.Observe(observed, now))
        {
            case CraftSetupProgress.Applied:
                submittedSetup = null;
                retryingSetup = false;
                if (missionSetup != null)
                {
                    var input = request.ExpectedId.HasValue ? MissionRecipeInput.SelectRow : MissionRecipeInput.OpenList;
                    missionSetup.Confirm(input);
                    if (input == MissionRecipeInput.OpenList) deadline = now + MissionRecipeSetup.Window;
                }
                return false;
            case CraftSetupProgress.Waiting:
                Wait(0.2);
                return true;
            default:
                if (!pauseRequested && !request.Repeated)
                {
                    // Keep observing the first request while the normal scene and job checks decide if a retry can be sent.
                    if (!retryingSetup) { retryingSetup = true; deadline = now + SetupWindow; }
                    return false;
                }
                if (step == Step.SwitchJob)
                {
                    var reason = L($"Couldn't confirm the gearset change to {Current!.Recipe.Job}.");
                    if (pauseRequested) Fail(reason);
                    else CannotPrepare(reason);
                }
                else Fail(L("Couldn't confirm the recipe in the crafting log."));
                return true;
        }
    }

    /// <summary>The row of a recipe in the list the open crafting log shows, or -1.</summary>
    private static int RecipeRow(uint id)
    {
        var note = RecipeNote.Instance();
        if (note == null || note->RecipeList == null) return -1;
        var list = note->RecipeList->RecipesSpan;
        for (var i = 0; i < list.Length && i < note->RecipeList->RecipeCount; i++)
            if (list[i].RecipeId == id) return i;
        return -1;
    }

    /// <summary>A mission recipe's ingredients come from the Cosmopouch: HQ ones first (they start the craft with quality), then NQ.</summary>
    private void CosmicIngredients()
    {
        if (macro.Count == 0) { Go(Step.Solve); return; }
        if (!Ready(CosmicNotebook) || SelectedRecipe() != Current!.Recipe.RecipeId)
        {
            if (missionSetup?.Expired(DateTime.UtcNow) == true) Fail(MissionRecipeOpenFailure);
            else Go(Step.OpenRecipe);
            return;
        }
        var entry = SelectedEntry();
        if (entry == null) { Wait(0.3); return; }
        var ingredients = entry->Ingredients;
        var full = true;
        for (var i = 0; i < ingredients.Length; i++)
        {
            ref var ing = ref ingredients[i];
            if (ing.ItemId != 0 && ing.Amount != 0 && ing.NQCount + ing.HQCount < ing.Amount) full = false;
        }
        if (full) { attempts = 0; Go(Step.Synthesize); return; }
        // An ingredient input is a callback: never while the game has scene tasks pending; a busy tick spends no attempt.
        if (Scene.Busy)
        {
            if (deadline == default) deadline = DateTime.UtcNow.AddSeconds(30);
            if (DateTime.UtcNow >= deadline) Fail(L("The scene stayed busy while filling in the ingredients."));
            else Wait(0.2);
            return;
        }
        deadline = default;
        if (++attempts > 6)
        {
            // Nothing left to put in: the mission's supplies are used up.
            Fail(L("The mission's supplies ran out before the craft could start."));
            return;
        }
        var notebook = new AddonMaster.WKSRecipeNotebook((nint)Addon(CosmicNotebook));
        if (attempts % 2 == 1) notebook.HQItemInput();
        else notebook.NQItemInput();
        Wait(0.4);
    }

    /// <summary>
    /// Assigns ingredients one click at a time. Aiming for HQ: the HQ ones first (they start the craft with
    /// quality); otherwise NQ first and HQ for the rest.
    /// </summary>
    private void Ingredients()
    {
        if (Current!.Cosmic) { CosmicIngredients(); return; }
        var ready = Ready("RecipeNote");
        if (!ready && recipeGear != null)
        {
            ChoosePiece(Current, recipeGear, notebookReady: false);
            return;
        }
        if (!ready || SelectedRecipe() != Current.Recipe.RecipeId)
        {
            ReopenRecipe(recipeGear);
            return;
        }
        // The fresh bag slots include any piece the picker has locked. A genuine shortage
        // must take the same defer or ran-out path as a stackable ingredient.
        if (Missing(Current) is { } missing)
        {
            if (SpaceCraft.ReturnOnShortage(Current.RequireHq, CanStartForSpace)) return;
            var catalog = core.Plans.Catalog!;
            if (availability.BetweenWindows)
            {
                DebugLog.Write("crafter", $"deferred recipe {Current.Recipe.RecipeId}: materials missing during ingredient selection");
                DeferCurrent();
                return;
            }
            var reason = L($"ran out of {catalog.ItemName(missing.ItemId)}");
            var message = L($"Stopped crafting {catalog.ItemName(Current.Recipe.ItemId)} after {doneThisJob}: {reason}.");
            if (Current.RequireHq) { Fail(message); return; }
            log(message, true);
            History.Add((Current, doneThisJob, reason));
            CraftsTotal -= Current.Crafts - doneThisJob;
            Current = null;
            Go(Step.NextRecipe);
            return;
        }

        if (quickBatch > 0) { StartQuick(); return; }
        if (!CheckIngredientPlan(HqIngredients(Current))) return;

        var entry = SelectedEntry();
        if (entry == null) { Wait(0.3); return; }
        if (recipeGear != null && !ChoosePiece(Current, recipeGear)) return;
        var ingredients = entry->Ingredients;
        var hqFirst = Current.Hq && Current.Quality == null;
        for (var i = 0; i < ingredients.Length; i++)
        {
            ref var ing = ref ingredients[i];
            if (ing.ItemId == 0 || ing.Amount == 0 || i == recipeGear?.Index) continue;
            var pick = CraftStartCheck.Pick(ing.Amount, (ing.NQCount, ing.HQCount),
                (IngredientCount(ing.ItemId, false), IngredientCount(ing.ItemId, true)), hqFirst);
            if (pick == IngredientPick.Ready || pick == IngredientPick.UpgradeHq && warnedOnce.Contains("hq swap")) continue;
            if (Scene.Busy)
            {
                if (deadline == default) deadline = DateTime.UtcNow.AddSeconds(30);
                if (DateTime.UtcNow >= deadline) Fail(L("The scene stayed busy while filling in the ingredients."));
                return;
            }
            deadline = default;
            if (!swaps.TrySpend(pick))
            {
                if (pick == IngredientPick.UpgradeHq)
                {
                    warnedOnce.Add("hq swap");
                    log(L("The NQ ingredients the game put in didn't swap for HQ ones, so this craft starts with less quality."), true);
                    continue;
                }
                Fail(AvailableIngredient != null ? L("Couldn't leave the ingredients reserved for hand-in in your bags.")
                    : Holds.HeldAnyQuality(ing.ItemId, ReservationOwner) > 0 ? L("Couldn't leave the items held for another activity in your bags. Check the selected ingredients.")
                    : reservedHq?.GetValueOrDefault(ing.ItemId) > 0 ? L("Couldn't keep the HQ items reserved for this order. Check the selected ingredients.")
                    : L("Couldn't fill in the ingredients."));
                return;
            }
            if (++attempts > 60) { Fail(L("Couldn't fill in the ingredients.")); return; }
            var hq = pick is IngredientPick.Hq or IngredientPick.UpgradeHq or IngredientPick.SwapToHq;
            if (Addon("RecipeNote") is var note && note != null)
            {
                new AddonMaster.RecipeNote((nint)note).Material((uint)i, hq);
                recipeGear?.IngredientClicked();
            }
            Wait(0.15);
            return;
        }
        Go(Step.Synthesize);
    }

    // If a last-minute change also invalidates the rotation, solve directly. Going
    // through ingredient selection first would charge the same change twice.
    private bool CheckIngredientPlan(int[]? available, bool selectionChanged = false)
    {
        var bounded = recipeGear != null || selectionChanged;
        var plan = CraftStartCheck.IngredientPlan(macroHq, available, bounded ? preClickReplans : 0, selectionChanged);
        if (plan == CraftStart.Click) return true;
        if (plan == CraftStart.Stop)
        {
            Fail(L("The selected ingredients keep changing. Check the recipe before starting again."));
            return false;
        }
        if (bounded) preClickReplans++;
        if (plan == CraftStart.Solve) macro.Clear();
        Go(plan == CraftStart.Solve ? Step.Solve : Step.Ingredients);
        return false;
    }

    // The expedition guard can suspend ticking during a scene. Observe the row without advancing or answering it.
    public void ObserveEquipment(bool busy)
    {
        if (recipeGear is { Choosing: true } gear && Services.Framework.IsInFrameworkUpdateThread)
            gear.Observe(Addon("RecipeNote"), SelectedEntry(), busy);
    }

    private void ReopenRecipe(RecipeGear? gear)
    {
        if (gear != null && !gear.TryReopen()) Fail(L("The selected recipe changed before synthesis."));
        else Go(Step.OpenRecipe);
    }

    private bool ChoosePiece(CraftJob job, RecipeGear gear, bool notebookReady = true)
    {
        var id = gear.ItemId;
        var wasManual = gear.Manual;
        var previousNotice = gear.Notice;
        var available = (IngredientCount(id, false), IngredientCount(id, true));
        var action = notebookReady
            ? gear.Tick(Addon("RecipeNote"), SelectedEntry(), available, job.RequireHq, runHq.Unused(id), PlayersOwn?.Invoke(id, false) > 0)
            : gear.Tick(null, null, available, job.RequireHq, runHq.Unused(id));
        if (action == GearAction.Ready) return true;
        var name = core.Plans.Catalog!.ItemName(id);
        if (action == GearAction.Stop)
        {
            if (gear.Notice == GearNotice.NotebookNotReady)
            {
                ReopenRecipe(gear);
                return false;
            }
            // Nobody chose the piece, or the choice couldn't be confirmed: that is this recipe's, not the run's.
            if (gear.Notice is not (GearNotice.SceneBusy or GearNotice.InputTimeout)) FailedRecipe = Current!.Recipe.RecipeId;
            Fail(gear.Notice switch
            {
                GearNotice.Cancelled => L($"Selection of {name} was cancelled. No craft started."),
                GearNotice.SceneBusy => L("The scene stayed busy while filling in the ingredients."),
                GearNotice.InputTimeout => L("The remaining ingredients took too long to prepare. Check the crafting log before resuming."),
                GearNotice.PickerTimeout => L($"Time ran out while choosing {name}. Check the crafting log before resuming."),
                _ => L($"Couldn't confirm which {name} to use. Check the piece in the crafting log before resuming."),
            });
            return false;
        }
        if (action == GearAction.Manual)
        {
            Status = gear.Notice switch
            {
                GearNotice.ClearFirst => L($"Clear the selection for {name} in the crafting log, then choose the piece to use."),
                GearNotice.NotUsable => L($"The chosen {name} can't be used for this craft. Clear it in the crafting log and choose another."),
                _ => GearIngredient.Prompt(name, available, job.RequireHq),
            };
            if (!wasManual || previousNotice != gear.Notice) log(Status, true);
        }
        else Status = L($"Selecting {name} in the crafting log");
        Wait(0.1);
        return false;
    }

    private void Synthesize()
    {
        if (result is { Outcome: not CraftOutcome.Unknown }) { Fail(L("The craft ended before its start could be confirmed."), reviewResult: true); return; }
        if (Visible("Synthesis"))
        {
            if (result == null) { Fail(L("Another synthesis is already open.")); return; }
            var activeRecipe = ActiveRecipe();
            if (activeRecipe == 0 && DateTime.UtcNow < deadline) { Wait(0.1); return; }
            if (!result.MatchesRecipe(activeRecipe)) { Fail(L("Couldn't confirm the recipe in the synthesis window."), reviewResult: true); return; }
            synthStarted = DateTime.UtcNow;
            firstAction = new();
            preClickReplans = 0;
            actionsUsed = 0;
            // Time between two crafts of the same recipe, for estimates.
            if (lastCraftEnded != default && doneThisJob > 0 && synthStarted - lastCraftEnded < TimeSpan.FromSeconds(30))
            {
                var t = core.Config.Timings;
                t.SecondsBetweenCrafts = Math.Clamp(Timings.Blend(t.SecondsBetweenCrafts, (synthStarted - lastCraftEnded).TotalSeconds), 1, 20);
            }
            actionIndex = 0;
            actionGate = new CraftActionGate(result);
            fallback = false;
            stall.Reset();
            stepIndexBefore = -1;
            stepUnreadSince = default;
            ForgetOpening();
            windowChecked = false;
            rotation = macro.ToList();
            rotationQuality = planned?.FinalQuality ?? -1;
            watch = StartWatch(out var notWatching);
            watchedAt = -1;
            addedAt = -1;
            // A re-plan still out from a craft that ended early: its answer isn't wanted.
            if (replanning is { } stale) raphael.Server.GiveUp(stale.Id);
            EndReplan("dropped (new synthesis)");
            SummariseReplans();
            timingCraft = watch != null;
            replanCoversUntil = -1;
            replannedFrom = -1;
            if (watch != null) WarmReplanner();
            differsSince = default;
            seenQuality = seenStep = -1;
            miracleDecided = false;
            miracleWaitUntil = default;
            miracleSubmittedAt = null;
            DebugLog.Write("crafter", $"synthesis started: recipe {Current!.Recipe.RecipeId}, craft {doneThisJob + 1} of {Current.Crafts}, rotation {macro.Count} steps; "
                                      + (watch != null ? "checking each crafting step" : "not reacting: " + notWatching));
            Status = L($"Crafting {core.Plans.Catalog!.ItemName(Current!.Recipe.ItemId)}");
            Go(Step.Acting);
            return;
        }
        if (deadline == default)
        {
            // Also runs on a retry, but never once the synthesis window has opened.
            var job = Current!;
            if (result != null) { Fail(UnconfirmedSynthesis(), reviewResult: true); return; }
            // Travel, extraction or the previous result can have changed the available space.
            if (!Allowed(job)) { DeferCurrent(); return; }
            if (CanStartForSpace?.Invoke(job.Recipe) == false) return;
            if (GameState.CurrentJob != job.Recipe.Job.ClassJobId()) { RecoverRecipeJob(); return; }
            var servingDue = job.UseConsumables && NextServing(report: false) != null;
            var start = CraftStartCheck.Decide(plannedFor, GameState.LiveStats(Discipline.Hand), job.UseConsumables, preClickReplans, servingDue);
            if (start == CraftStart.Stop) { CannotPrepare(L($"Couldn't confirm your {job.Recipe.Job} stats before starting the craft. Check the equipped gearset.")); return; }
            if (start != CraftStart.Click)
            {
                preClickReplans++;
                EndResultWatch();
                // Keep the planned duration for the renewal. Solve checks the resulting live stats before reusing the rotation.
                if (start == CraftStart.CheckConsumables) { Go(Step.Consumables); return; }
                macro.Clear();
                planned = null;
                plannedFor = null;
                DropReplanner("crafting stats changed before synthesis");
                Go(Step.Solve);
                return;
            }
            if (!SteadyHandChecked(job)) return;
            var notebook = Addon(job.Cosmic ? CosmicNotebook : "RecipeNote");
            if (notebook != null && GenericHelpers.IsAddonReady(notebook))
            {
                if (SelectedRecipe() != job.Recipe.RecipeId) { Fail(L("The selected recipe changed before synthesis.")); return; }
                // A planner or a preceding craft can change what remains available after ingredient selection.
                if (Missing(job) != null)
                {
                    Go(Step.Ingredients); // Report the missing ingredient or defer this recipe if more is still coming.
                    return;
                }
                var button = job.Cosmic ? new AddonMaster.WKSRecipeNotebook(notebook).SynthesizeButton
                    : new AddonMaster.RecipeNote(notebook).Addon->SynthesizeButton;
                if (notebook->IsVisible && button != null && button->AtkResNode != null && button->IsEnabled && button->AtkResNode->IsVisible())
                {
                    if (recipeGear != null && !ChoosePiece(job, recipeGear)) return;
                    if (CraftStartCheck.CheckSelection(job.RequireHq, AvailableIngredient != null || job.Recipe.Ingredients.Any(i => AnyLeftAlone(i.ItemId)),
                            job.Recipe.Ingredients, reservedHq)
                        && !SelectedIngredientsFit(job))
                    {
                        CheckIngredientPlan(recipeGear == null ? null : HqIngredients(job), selectionChanged: true);
                        return;
                    }
                    if (!PrepareQuality(job)) return;
                    var before = QualifiedCount(job);
                    if (job.RequireHq && before == null)
                    {
                        Fail(L("Couldn't check your bags before crafting. Check your inventory and try again."));
                        return;
                    }
                    result = new CraftResult(job.Recipe.ItemId, job.Recipe.RecipeId, before + Math.Max(1, job.Recipe.Yield));
                    Services.Chat.LogMessage += OnCraftLog;
                    hqPieceIn = recipeGear is { SelectedHq: true } gearIn ? gearIn.ItemId : 0;
                    button->ClickAddonButton(notebook);
                }
            }
            deadline = DateTime.UtcNow.AddSeconds(8);
            Wait(0.5);
            return;
        }
        if (DateTime.UtcNow > deadline)
        {
            if (result != null) { Fail(UnconfirmedSynthesis(), reviewResult: true); return; }
            if (++attempts > 2) { Fail(UnconfirmedSynthesis()); return; }
            deadline = default;
        }
        Wait(0.3);
    }

    // ------------------------------------------------------------------ Quick Synthesis

    private void StartQuick()
    {
        var job = Current!;
        quick = new QuickSynthesizer(job.Recipe, quickBatch, id => IngredientCount(id, false));
        quickBatch = 0;
        quickCredited = 0;
        CurrentAction = L("Quick Synthesis");
        Status = L($"Quick Synthesis: {core.Plans.Catalog!.ItemName(job.Recipe.ItemId)} ({quick.Count})");
    }

    /// <summary>
    /// The batch under way, one frame. Before it starts any trouble means a normal craft (and no Quick Synthesis for that
    /// recipe again this run); after, the crafts the bags confirm are counted one by one, and anything that doesn't add up
    /// stops the run for a look.
    /// </summary>
    private void QuickTick()
    {
        var job = Current!;
        var batch = quick!;
        var step = batch.Tick(pauseRequested);
        var name = core.Plans.Catalog!.ItemName(job.Recipe.ItemId);
        switch (step.Action)
        {
            case QuickAction.NotStarted:
                quick = null;
                // A stop before the count went in isn't the game refusing: after a resume the recipe may try again.
                if (!pauseRequested) quickRefused.Add(job.Recipe.RecipeId);
                CurrentAction = "";
                Go(Step.Solve);
                return;
            case QuickAction.Done or QuickAction.Doubt:
                var hq = batch.HqMade;
                quick = null;
                CurrentAction = "";
                CreditQuick(job, step.Count - quickCredited, hq);
                if (step.Count < quickCredited) DebugLog.Write("crafter", $"[!] quick synthesis: {quickCredited} counted during the batch, {step.Count} at its end");
                log(L($"Quick Synthesis made {quickCredited}× {name} ({doneThisJob} of {job.Crafts})."), false);
                if (step.Action == QuickAction.Doubt)
                {
                    quickRefused.Add(job.Recipe.RecipeId);
                    Fail(step.Count == 0 && !batch.Started
                            ? L("A Quick Synthesis window or its count dialog is open. Close it, then start again.")
                            : L($"Quick Synthesis of {name} didn't end as expected: {step.Count} of {batch.Count} counted in your bags. Check your bags and materials before starting again."),
                        reviewResult: batch.Started);
                    return;
                }
                if (Handoff == CraftHandoff.Pause) { Pause(); return; }
                Wait(0.6);
                Go(Step.AfterCraft, keepWait: true);
                return;
            default:
                // Each craft counts as it lands: the run's accounting, and a yield it asks for, come per craft as in a normal craft.
                if (batch.Started && batch.Counted is var counted && counted > quickCredited) CreditQuick(job, counted - quickCredited, 0);
                Status = batch.Made >= 0 ? L($"Quick Synthesis: {name} ({batch.Made} of {batch.Count})") : L($"Quick Synthesis: {name} ({batch.Count})");
                return;
        }
    }

    /// <summary>The crafts a batch made, one at a time, as a normal craft counts them (the run accounts for materials per craft).</summary>
    private void CreditQuick(CraftJob job, int made, int hq)
    {
        if (hq > 0) runHq.Crafted(job.Recipe.ItemId, hq);
        for (var i = 0; i < made; i++)
        {
            materia.Confirmed(job.Recipe.RecipeId, job.Recipe.Job.ClassJobId(), job.Cosmic);
            quickCredited++;
            doneThisJob++;
            CraftsDone++;
            lastCraftEnded = DateTime.UtcNow;
            Crafted?.Invoke(job.Recipe);
        }
    }

    /// <summary>Lets go of a batch (a new list, the run ended or failed): Quit when it is under way.</summary>
    private void DropQuick()
    {
        if (quick?.Abandon() == true)
            log(QuickSynthesizer.LeftRunning, true);
        quick = null;
        quickBatch = 0;
    }

    /// <summary>
    /// A Cosmic craft whose mission lends Stellar Steady Hand: the charges its rotation was worked out for against what the
    /// mission lends now (a re-plan mid-craft can only spend fewer, never more). True to click Synthesize;
    /// otherwise it went to work the rotation out again, or stopped with nothing used up (<see cref="SteadyHandOpening"/>).
    /// </summary>
    private bool SteadyHandChecked(CraftJob job)
    {
        var without = PlansWithout(job);
        if (!job.Cosmic || job.SteadyHand <= 0 && !without) return true;
        var plannedWith = planned != null && plannedFor is { } asked && macro.Count > 0 ? asked.SteadyHand : -1;
        var balance = SteadyHandFor(job);
        var next = SteadyHandOpening.Decide(plannedWith, balance, openingResolves, without);
        if (next == OpeningStep.Proceed)
        {
            // The no-charge rotation starts: later crafts of this attempt keep to it while the balance stays as it is.
            if (without && plannedWith == 0 && balance > 0) withoutSteadyHand = (core.SteadyHand.Balance.Attempt, SteadyHandLeft(job));
            return true;
        }
        DebugLog.Write("crafter", $"before Synthesize: rotation for {plannedWith} Steady Hand, the mission lends {balance} now; {next}");
        if (next == OpeningStep.Stop)
        {
            CannotPrepare(L($"Couldn't work out a rotation for the {CraftActions.Name(StellarSteadyHand)} charges the mission still lends, so the craft didn't start."), onlyThisRecipe: true);
            return false;
        }
        openingResolves++;
        openingWithout = next == OpeningStep.SolveWithout;
        EndResultWatch();
        macro.Clear();
        planned = null;
        plannedFor = null;
        DropReplanner("the Steady Hand charges changed before synthesis");
        Go(Step.Solve);
        return false;
    }

    /// <summary>
    /// This craft plans with no Steady Hand charges: the check before Synthesize chose that as its last resort, now or
    /// earlier in this mission attempt at the same balance.
    /// </summary>
    private bool PlansWithout(CraftJob job)
        => openingWithout || job.Cosmic && withoutSteadyHand is { } w && w.Attempt == core.SteadyHand.Balance.Attempt && w.Left == SteadyHandLeft(job);

    private static int? QualifiedCount(CraftJob job)
    {
        if (!job.RequireHq) return null;
        var inv = InventoryManager.Instance();
        if (inv == null) return null;
        for (var bag = InventoryType.Inventory1; bag <= InventoryType.Inventory4; bag++)
        {
            var page = inv->GetInventoryContainer(bag);
            if (page == null || !page->IsLoaded) return null;
        }
        return GameState.BagCount(job.Recipe.ItemId, true);
    }

    private bool SelectedIngredientsFit(CraftJob job)
    {
        if (job.RequireHq && (macroHq == null || HqIngredients(job) is not { } now || !macroHq.SequenceEqual(now))) return false;
        var entry = SelectedEntry();
        if (entry == null) return false;
        foreach (ref readonly var item in entry->Ingredients)
        {
            if (item.ItemId == 0 || item.Amount == 0) continue;
            var hq = IngredientCount(item.ItemId, true);
            var planned = CraftStartCheck.PlannedHq(item.Amount, hq, job.RequireHq);
            if (!CraftStartCheck.IngredientsFit(item.Amount, (item.NQCount, item.HQCount),
                    (IngredientCount(item.ItemId, false), hq), planned)) return false;
        }
        return true;
    }

    /// <summary>Plays the rotation: one action, then wait until the game has applied it.</summary>
    private void Acting()
    {
        var synth = Addon("Synthesis");
        if (!ReadyForCraftAction(synth, out var stepIndex, out var openingAction)) return;
        // Sitting down at the start of synthesis can delay the first accepted move.
        if (actionIndex == 0 && !fallback && DateTime.UtcNow - synthStarted < TimeSpan.FromSeconds(1))
        {
            Wait(0.1);
            return;
        }
        if (!windowChecked && (Current!.LiveRecipe || ProtectQuality))
        {
            if (!CheckSynthesisWindow(synth)) return;
            windowChecked = true;
        }

        if (expertPlan != null && (!RiskEnabled || watch is not { Active: true })) { HandOverQuality(); return; }
        // Material Miracle before the first step, when the rotation doesn't reach full quality.
        if (actionIndex == 0 && !fallback && !miracleDecided && !TryMiracle()) return;

        // Read this step before deciding whether to replace the rest of the rotation.
        if (replanning != null && !ReplanArrived(synth)) return;
        if (watch is { Active: true } && (ProtectQuality || !fallback && actionIndex < rotation.Count)
            && watchedAt != actionIndex && !WatchStep(synth)) return;

        // Action readiness can take several seconds after WatchStep. Never act on a different step.
        if (watch is { Active: true } && watchedAt == actionIndex && watchedStep >= 0)
        {
            var check = Replanning.CheckStepNumber(watchedStep, stepIndex, UnreadFor(stepIndex, watchedStep));
            if (check == ReplanValidity.Unreadable) { Wait(0.05); return; }
            if (check == ReplanValidity.StepChanged)
            {
                Fail(L("The synthesis step changed while planning. Finish this craft manually."), reviewResult: true);
                return;
            }
        }

        if (ProtectQuality && !GuardAction(synth)) return;
        var job = Current!.Recipe.Job.ClassJobId();
        uint raphaelId;
        if (!fallback && actionIndex < rotation.Count) raphaelId = rotation[actionIndex];
        else
        {
            if (!fallback)
            {
                log(L("The rotation ended before the item was finished; completing it with Basic Synthesis. The next craft gets a fresh rotation."), true);
                // Planned on stats that weren't right: plan the next one again from the live numbers.
                macro = new List<uint>();
                planned = null;
            }
            fallback = true;
            StopWatching("the rotation ended before the item was finished");
            // Finished another way than planned: the quality it ends at isn't known.
            LastPlannedQuality = -1;
            raphaelId = BasicSynthesis;
        }

        if (Current.Cosmic && expertPlan == null && !fallback && !CosmicCraftActions.CanUseAtCurrentStep(raphaelId, HasStatus(SteadyHandStatus)))
        {
            if (ProtectQuality) { HandOverQuality(); return; }
            FinishWithoutSteadyHand();
            return;
        }
        var (type, id) = CraftActions.For(raphaelId, job);
        CurrentAction = CraftActions.Name(raphaelId);
        // An unreadable slot (-1) doesn't block it while the shared balance still has charges: the game decides then.
        if (!GameState.CanUse(type, id) || raphaelId == StellarSteadyHand && CosmicCraftActions.SteadyHandOut(DutyActions.Charges(StellarSteadyHand), SteadyHandLeft(Current)))
        {
            // The first action gets a little longer: the craft can take a moment to accept actions.
            if (deadline == default) deadline = DateTime.UtcNow.AddSeconds(actionIndex == 0 ? 4 : 2);
            if (DateTime.UtcNow < deadline) { Wait(0.1); return; }
            if (expertPlan != null) { HandOverQuality(); return; }
            var why = $"the game says {GameState.ActionStatus(type, id)}, step {actionIndex + 1} of {rotation.Count}";
            if (UsesDelineation(raphaelId) && !specialistRefused)
            {
                specialistRefused = true;
                log(L("Specialist actions are left out of the rotations from now on (one was refused)."), true);
            }
            // The rest of this rotation was planned with that action in it (and a first-step action like Reflect only
            // works first): the next craft gets a rotation worked out afresh, instead of the same one going wrong again.
            // Not for an action a reaction put in: the plan itself is fine.
            var putIn = !fallback && (actionIndex == addedAt || replannedFrom >= 0 && actionIndex >= replannedFrom);
            if (!putIn) solveAgainAfterCraft = true;
            // A craft whose refusal the worker can model asks Raphael at once from the state without it; nothing of
            // the old rest goes to the game until that is settled (ReplanArrived).
            var ruledOut = false;
            if (!fallback && RefusalReplan(raphaelId, synth, out ruledOut))
            {
                log(L($"Couldn't use {CurrentAction} ({why}); going on without it."), true);
                LastPlannedQuality = -1;
                deadline = default;
                return;
            }
            if (ProtectQuality) { HandOverQuality(); return; }
            // A prediction that already went on without the refused action (no time left to ask Raphael) stays in use for a rotation that
            // goes on without it; the watch keeps reacting to the steps after it.
            if (!ruledOut || Essential.Contains(raphaelId)) StopWatching($"the game refused {CurrentAction}");
            DebugLog.Write("crafter", $"[!] step {actionIndex + 1}/{rotation.Count} {CurrentAction} ({id}) refused: {GameState.ActionStatus(type, id)}; "
                                      + $"step in the window {stepIndex}, animation lock {ActionManager.Instance()->AnimationLock:0.00}, specialist {GameState.SpecialistEquipped()}, "
                                      + $"delineations {GameState.Delineations}; "
                                      + (putIn ? "a reaction put it in, the rotation stays" : "the next craft gets a new rotation"));
            // Not one the rotation hangs on: go on without it, and Basic Synthesis finishes what progress is left at the end.
            if (!fallback && !Essential.Contains(raphaelId))
            {
                log(L($"Couldn't use {CurrentAction} ({why}); going on without it."), true);
                LastPlannedQuality = -1;
                actionIndex++;
                deadline = default;
                return;
            }
            // Basic Synthesis itself refused: said once, and tried again only for so long.
            var again = fallback && stall.Running;
            if (fallback && stall.NotTaken(DateTime.UtcNow, stepIndex)) { FailStalled(); return; }
            if (!again) log(L($"Couldn't use {CurrentAction} ({why}); finishing with Basic Synthesis."), true);
            fallback = true;
            LastPlannedQuality = -1;
            deadline = default;
            return;
        }
        // Even with reactions off, use the actual condition to verify CP and duration on a buff refresh.
        if (SynthesisStep.Read(synth) != stepIndex || actionGate is not { } gate) { UnconfirmedAction(); return; }
        var actual = (CraftCondition)synth->AtkValues[12].Int;
        if (!gate.Begin(raphaelId, DateTime.UtcNow, Signal(raphaelId), actual)) { UnconfirmedAction(); return; }
        stepIndexBefore = stepIndex;
        // Even a false return may be followed by a late update. Never submit twice on the same evidence.
        var sent = GameState.Use(type, id);
        if (!sent) gate.Rejected();
        DebugLog.Write("crafter", $"step {actionIndex + 1}/{rotation.Count} {CurrentAction} ({id}){(fallback ? " fallback" : "")}: {(sent ? "sent" : "rejected, waiting for result")}; window step {stepIndex}, condition {actual}"
            + (openingAction && sent ? "; first action " + firstAction.Sent(DateTime.UtcNow - synthStarted) : ""));
        if (!sent) { Wait(0.1); return; }
        actionsUsed++;
        if (!fallback)
        {
            if (watch is { Active: true }) watch.Used(raphaelId, stepCondition, allowRisk: expertPlan != null);
            actionIndex++;
        }
        Wait(0.25);
    }

    private void FailStalled() => Fail(L($"The game keeps refusing {CurrentAction}. Finish this craft manually."), reviewResult: true);

    private void FinishWithoutSteadyHand()
    {
        if (ProtectQuality) { HandOverQuality(); return; }
        log(L($"{CraftActions.Name(StellarSteadyHand)} is not active. Finishing with Basic Synthesis."), true);
        fallback = true;
        solveAgainAfterCraft = true;
        LastPlannedQuality = -1;
    }

    private void WaitResult()
    {
        var now = DateTime.UtcNow;
        if (deadline == default) deadline = now.AddSeconds(8);
        var busy = Visible("Synthesis") || Services.Condition[ConditionFlag.ExecutingCraftingAction];
        // The last mission craft need not reopen its notebook. Only the notebook gets a
        // shorter grace period; the game still has the full eight seconds to report a result.
        var cosmic = Current!.Cosmic;
        var settled = Ready(cosmic ? CosmicNotebook : "RecipeNote") || now >= (cosmic ? deadline.AddSeconds(-6.5) : deadline);
        var count = !busy && settled && result!.Outcome == CraftOutcome.Created ? QualifiedCount(Current) : null;
        switch (result!.Resolve(busy, settled, now >= deadline, count))
        {
            case ResultStep.Wait: Wait(0.2); return;
            case ResultStep.Count: break;
            case ResultStep.QualityMiss:
                var item = core.Plans.Catalog!.ItemName(Current.Recipe.ItemId);
                Fail(L($"Crafted {item}, but couldn't confirm the required HQ quantity. Check your bags before restarting the order."),
                    reviewResult: true);
                return;
            case ResultStep.Failed: Fail(L("The synthesis failed or was cancelled. Check your materials before starting again."), reviewResult: true); return;
            default: Fail(L("Couldn't confirm the craft result. Check the item before starting again."), reviewResult: true); return;
        }
        // The run's own HQ items, for the equipment picker: what this craft made, less the HQ piece that went into it.
        if (result.Hq) runHq.Crafted(Current.Recipe.ItemId, Math.Max(1, Current.Recipe.Yield));
        if (hqPieceIn != 0) runHq.Used(hqPieceIn);
        hqPieceIn = 0;
        EndResultWatch();
        materia.Confirmed(Current!.Recipe.RecipeId, Current.Recipe.Job.ClassJobId(), Current.Cosmic);
        doneThisJob++;
        CraftsDone++;
        CurrentAction = "";
        lastCraftEnded = DateTime.UtcNow;
        if (actionsUsed > 0 && synthStarted != default)
        {
            // Seconds per action, measured on this craft, for estimates.
            var t = core.Config.Timings;
            var perAction = (lastCraftEnded - synthStarted).TotalSeconds / actionsUsed;
            if (perAction is > 0.5 and < 10) t.SecondsPerAction = Timings.Blend(t.SecondsPerAction, perAction);
        }
        var name = core.Plans.Catalog!.ItemName(Current!.Recipe.ItemId);
        log(L($"Crafted {name} ({doneThisJob} of {Current.Crafts})."), false);
        var latestQuality = seenStep > stepIndexBefore ? seenQuality : -1;
        // Cosmic history compares the next unassisted plan with this one. Keep the
        // achieved quality for the report below, including any Material Miracle gains.
        expertPlan = null;
        DebugLog.Write("crafter", $"quality evidence: recipe {Current.Recipe.RecipeId}, planned {rotationQuality}, "
            + $"solver quality target {planned?.MaxQuality ?? -1}, last observed {seenQuality} at step {seenStep}, confirmed final {latestQuality}");
        if (watch is { } w)
        {
            watch = null;
            // The window shows the last action's result when its step number moved on after it; otherwise the simulator's
            // numbers hold as long as they matched the game's.
            var updated = seenStep != stepIndexBefore;
            var final = updated ? seenQuality : w.Active ? w.PredictedQuality : -1;
            DebugLog.Write("crafter", $"reacted {w.GoodReactions}× on Good, {w.ExcellentReactions}× on Excellent, {w.PoorReactions}× on Poor, {w.OtherReactions}× on other steps ({w.Replans} re-planned); final quality {final} (window {seenQuality}{(updated ? "" : " from before the last action")}, "
                                      + $"simulator {w.PredictedQuality}{(w.Active ? "" : ", stopped: " + w.Stopped)}), planned {rotationQuality}");
            if (ConditionReaction.Summary(w.GoodReactions, w.ExcellentReactions, final, rotationQuality, w.Replans, w.OtherReactions, w.PoorReactions) is { } reacted) log(reacted, false);
        }
        SummariseReplans();
        if (Current.Cosmic && (macro.Contains(StellarSteadyHand) || Current.UseLiveCharges && Current.SteadyHand > 0)) macro.Clear();
        DebugLog.Write("crafter", $"crafted {name} ({doneThisJob} of {Current.Crafts}), {actionsUsed} actions, rotation quality {LastPlannedQuality}, Steady Hand used {SteadyHandUsed}");
        Crafted?.Invoke(Current.Recipe);
        if (solveAgainAfterCraft)
        {
            // The synthesis window showed numbers the rotation wasn't worked out for, or the game refused one of its
            // actions: a new one for the next craft.
            solveAgainAfterCraft = false;
            macro.Clear();
        }
        // The delineations ran low: the next craft's rotation leaves the specialist actions out.
        // (A re-plan may have put them in this craft's rotation too: the next one is worked out again then, without them.)
        if ((macro.Any(UsesDelineation) || rotation.Any(UsesDelineation)) && GameState.Delineations < DelineationsPerCraft) macro.Clear();
        if (Handoff == CraftHandoff.Pause) { Pause(); return; }
        Wait(0.6);
        Go(Step.AfterCraft, keepWait: true);
    }

    private void AfterCraft()
    {
        if (Handoff == CraftHandoff.Pause) { Pause(); return; }

        // Only a counted synthesis reaches this point, after the inventory and gear have had time to settle.
        var sameJob = GameState.CurrentJob == Current!.Recipe.Job.ClassJobId();
        var threshold = sameJob ? core.Config.Crafting.RepairBelow : 0;
        var condition = threshold > 0 ? GameState.LowestGearCondition() : 100;
        var plan = CraftRepair.Next(threshold, condition, doneThisJob >= Current.Crafts);
        var repair = CraftRepair.AfterCraft(plan, pauseRequested, leaveStanceOnPause, WaitForSynthesis);
        if (repair == RepairStep.Wait) return;

        if (repair is RepairStep.NextRecipe or RepairStep.ArchiveAndPause)
        {
            if (!sameJob && core.Config.Crafting.RepairBelow > 0)
                DebugLog.Write("crafter", "skipped final repair check after a job change");
            // Archive and pause together so a resume cannot start new work past the synthesis check.
            if (repair == RepairStep.ArchiveAndPause) NextRecipe();
            else Go(Step.NextRecipe);
            return;
        }
        if (!sameJob) { Go(Step.SwitchJob); return; }
        if (repair == RepairStep.Repair) { Go(Step.Repair); return; }
        // A dropped rotation (the mission's Steady Hand uses changed) is worked out again before the next craft.
        var next = RefreshDue() ? Step.Consumables
            : macro.Count == 0 ? Step.Solve : Step.Ingredients;
        Go(next, keepWait: true);
    }

    // ------------------------------------------------------------------ reacting to crafting conditions

    // Crafting buffs by status id (as Artisan reads them, RawInformation/Character/Buffs.cs).
    private const uint InnerQuietStatus = 251, ExpedienceStatus = 3812;

    /// <summary>
    /// Starts following the live craft once the simulator reproduces Raphael's starting rotation.
    /// </summary>
    private CraftWatch? StartWatch(out string why)
    {
        if (!Reacting(out why, permitPassive: true)) return null;
        var solution = planned!;
        var job = Current!;
        var settings = solution.Sim! with { RequiredGain = CraftGoal.RequiredGain(job.Recipe, solution.InitialQuality) };
        return CraftWatch.For(settings, solution.InitialQuality, solution.MaxQuality, macro, solution.FinalQuality, out why,
            CraftActions.ConditionMask(job.Recipe.RecipeId), expert: job.Cosmic || job.Recipe.Expert, enhancedGood: CraftActions.EnhancedGood());
    }

    /// <summary>
    /// Checks the player's setting, recipe conditions and availability of a verifiable starting rotation.
    /// </summary>
    private bool Reacting(out string why, bool permitPassive = false)
    {
        var job = Current!;
        why = "";
        if (!core.Config.Crafting.ReactToConditions && !(permitPassive && job.Recipe.RequiredQuality > 0)) { why = "turned off"; return false; }
        if (!CraftConditions.SupportedMask(CraftActions.ConditionMask(job.Recipe.RecipeId)))
        { why = "unsupported recipe conditions"; return false; }
        if (planned is not { Simulable: true } solution || !solution.Actions.SequenceEqual(macro))
        {
            why = "Raphael didn't say what this rotation was worked out for";
            return false;
        }
        return true;
    }

    /// <summary>
    /// Material Miracle (Cosmic Exploration): a good condition every step for 45 seconds. Used before a craft's first step
    /// only when its rotation falls short of full quality (crafts that already get there stay as they are), the mission
    /// still lends a use and the worker can adapt to its conditions. Waits briefly for action readiness and confirmation.
    /// </summary>
    private bool TryMiracle()
    {
        var job = Current!;
        var allowance = CosmicCraftActions.Allowance(job.MaterialMiracle, MiracleUsed, job.UseLiveCharges);
        if (!MiracleOpening.ShouldCheck(miracleSubmittedAt, core.Config.Crafting.ReactToConditions, allowance,
            rotationQuality, planned?.MaxQuality ?? -1))
        {
            miracleDecided = true;
            return true;
        }
        if (planned is not { } p || watch is not { Active: true } w)
        {
            if (miracleSubmittedAt != null) { UnconfirmedAction(); return false; }
            miracleDecided = true;
            DebugLog.Write("crafter", "Material Miracle skipped: the worker cannot follow this rotation");
            return true;
        }
        var now = DateTime.UtcNow;
        if (miracleWaitUntil == default) miracleWaitUntil = now.AddSeconds(5);
        var charges = DutyActions.Charges(MaterialMiracle);
        var effect = HasStatus(MaterialMiracleStatus);
        var ready = miracleSubmittedAt == null && GameState.CanUse(ActionType.Action, MaterialMiracle);
        switch (MiracleOpening.Decide(miracleSubmittedAt, charges, effect, ready, now >= miracleWaitUntil))
        {
            case MiracleDecision.Use:
                miracleSubmittedAt = charges;
                miracleWaitUntil = now.AddSeconds(3);
                GameState.Use(ActionType.Action, MaterialMiracle);
                Wait(0.25);
                return false;
            case MiracleDecision.Wait:
                Wait(0.1);
                return false;
            case MiracleDecision.Confirmed:
                MiracleUsed++;
                w.ConditionRerolled();
                DebugLog.Write("crafter", $"Material Miracle confirmed ({MiracleUsed} used in this run), slot {miracleSubmittedAt} to {charges}, effect {effect}");
                log(L($"Used Material Miracle: the rotation alone reaches {rotationQuality:N0} of {p.MaxQuality:N0} quality."), false);
                break;
            case MiracleDecision.Skip:
                if (miracleSubmittedAt != null) { UnconfirmedAction(); return false; }
                if (effect) w.ConditionRerolled();
                DebugLog.Write("crafter", $"Material Miracle skipped: slot {charges}, effect {effect}, ready {ready}, submitted at {miracleSubmittedAt}");
                break;
        }
        miracleDecided = true;
        return true;
    }

    private static bool HasStatus(uint id) => Services.Objects.LocalPlayer?.StatusList.Any(s => s.StatusId == id) == true;

    /// <summary>
    /// Gets the serve process ready for this recipe's rotation (it prepares in the background; the same rotation again
    /// changes nothing). The request is the one the rotation was solved for, with the options raphael-cli kept (it drops the
    /// specialist actions, then Manipulation, when it fails with them).
    /// </summary>
    private void WarmReplanner()
    {
        if (Current == null || expertPlan != null || !Reacting(out _) || plannedFor is not { } asked || planned?.Sim is not { } sim)
        {
            // End the process prepared for an earlier rotation; forgetting only its key would leave it running.
            DropReplanner("this craft doesn't adapt to conditions");
            return;
        }
        // The Steady Hand charges stay: a re-plan may spend those the craft still has (the solve line says how many).
        serveRequest = asked with { Specialist = asked.Specialist && sim.HeartAndSoul, Manipulation = asked.Manipulation && sim.Manipulation };
        serveSim = sim;
        serveKey = serveRequest.CacheKey;
        raphael.Server.Prepare(serveRequest, sim, serveKey);
    }

    /// <summary>This crafter's rotation isn't re-planned any more: its serve process ends (when it's still this one's).</summary>
    private void DropReplanner(string why)
    {
        if (serveKey != null) raphael.Server.EndFor(serveKey, why);
        serveRequest = null;
        serveSim = null;
        serveKey = null;
    }

    /// <summary>The run stopped or ended: the serve process goes now, not a few minutes later.</summary>
    public void Release(string why)
    {
        DropQuick();
        runHq.Clear();
        hqPieceIn = 0;
        recipeGear?.Interrupted(why);
        EndLanding();
        extraction.Cancel();
        EndResultWatch();
        if (replanning is { } waiting)
        {
            raphael.Server.GiveUp(waiting.Id);
            EndReplan("dropped (run ended)");
        }
        SummariseReplans();
        DropReplanner(why);
    }

    private void StopWatching(string why)
    {
        if (watch is not { Active: true } w) return;
        w.Stop(why);
        DebugLog.Write("crafter", $"[!] no more reacting this craft: {why}");
    }

    /// <summary>
    /// Before the next action: the game's numbers against the simulator's, then check whether to change
    /// the rest of the rotation. False while waiting a moment for numbers that differ (the buffs can lag behind the window).
    /// </summary>
    private bool WatchStep(AtkUnitBase* synth)
    {
        var w = watch!;
        if (synth->AtkValuesCount <= 15)
        {
            StopWatching("the Synthesis window has fewer values than expected");
            return true;
        }
        var reading = ReadStep(synth);
        if (Current!.Cosmic) w.Miracle = HasStatus(MaterialMiracleStatus);
        if (w.Compare(reading, out var condition, DateTime.UtcNow) is { } differs)
        {
            if (differsSince == default) differsSince = DateTime.UtcNow;
            if (DateTime.UtcNow - differsSince < TimeSpan.FromSeconds(1.5)) { Wait(0.1); return false; }
            differsSince = default;
            StopWatching($"before step {actionIndex + 1} the game shows {differs}; the game: {reading}; the simulator: {w.Predicted}");
            return true;
        }
        differsSince = default;
        watchedAt = actionIndex;
        watchedStep = synth->AtkValues[15].Int;
        watchedReading = reading;
        stepCondition = condition;
        // The mission lends fewer Stellar Steady Hand charges than the rest of the rotation counts on (the player or
        // another craft used some): the prediction keeps what is left, so a re-plan or small edit spends no more.
        if (Current.Cosmic && SteadyHandSeen(Current) is { } seen && w.Predicted.SteadyHandCharges is var before && w.LimitSteadyHand(seen))
            DebugLog.Write("crafter", $"step {actionIndex + 1}: the mission now lends {w.Predicted.SteadyHandCharges} Steady Hand, the rest counted on {before}");
        if (expertPlan != null) return ChooseExpert(w, condition);
        if (!core.Config.Crafting.ReactToConditions || fallback || actionIndex >= rotation.Count) return true;
        var rest = rotation.GetRange(actionIndex, rotation.Count - actionIndex);
        // A part for an equipment piece gets no quality: no reacting to Good or Excellent steps. The watch still follows the
        // craft for RefusalReplan; its answer is swapped too (RefusalArrived). Refused essential actions take the fallback, as on any craft.
        if (normalQualityPart) return true;
        // The step a re-plan already began with Heart and Soul or Quick Innovation: its actions stand.
        if (actionIndex <= replanCoversUntil || !w.CanReact(condition, rest)) return true;
        w.ActionBudget = RemainingActions();
        var (decision, waitLimit) = w.PlanStep(condition, rest, core.Config.Timings.SecondsPerAction);
        switch (decision)
        {
            case ReplanStep.Follow:
                return true;
            case ReplanStep.Cheap:
                CheapReaction(condition, waitLimit == TimeSpan.Zero ? "mission time is short" : $"{w.FailedSolves} re-plans on Normal steps failed in a row");
                return true;
        }
        var blocked = serveKey == null ? "not prepared for this rotation"
            : w.RestReachesCap(condition, rest) ? "the rotation already reaches the most quality it aims for"
            : Replanning.Blocked(w.Predicted, raphael.Server.NotReady(serveKey));
        // Heart and Soul and Quick Innovation only with a Crafter's Delineation for each, and not after the game refused one.
        var from = Replanning.WithoutSpecialist(w.Predicted, specialistRefused || GameState.Delineations < DelineationsPerCraft);
        // A re-plan is checked against its step when it comes back: never sent from a step that can't be read.
        var stepIndex = synth->AtkValues[15].Int;
        if (blocked == null)
            switch (Replanning.DispatchStep(stepIndex, UnreadFor(stepIndex)))
            {
                case StepDispatch.Wait:
                    // This step is read and checked again next frame.
                    watchedAt = -1;
                    Wait(0.05);
                    return false;
                case StepDispatch.Skip:
                    blocked = "the synthesis step couldn't be read";
                    break;
            }
        if (blocked == null && SendReplan(from, condition, stepIndex, reading, false, waitLimit))
        {
            Wait(0.05);
            return false;
        }
        CheapReaction(condition, blocked ?? "Raphael is busy");
        return true;
    }

    private bool SendReplan(in SimState from, CraftCondition condition, int step, CraftReading reading, bool refusal, TimeSpan waitLimit)
    {
        var started = Stopwatch.GetTimestamp();
        var left = rotation.Count - actionIndex - (refusal ? 1 : 0);
        if (raphael.Server.Solve(serveKey!, from, condition) is not { } sent)
        {
            DebugLog.Write("crafter", $"re-plan step {step}, {condition}, {left} actions left: refused (request not sent)");
            return false;
        }
        replanning = new(sent.Id, sent.Answer, DateTime.UtcNow, step, reading, refusal, started, left, waitLimit);
        return true;
    }

    private void RecordAnswer(ServeAnswer answer)
    {
        // The process reader timestamps receipt. Waiting for the framework thread to poll can add several frames.
        var elapsed = Stopwatch.GetElapsedTime(replanning!.Value.Started, answer.ReceivedAt);
        var outcome = answer.Outcome != ServeOutcome.Solved ? $"refused ({answer.Outcome})"
            : elapsed <= replanning.Value.WaitLimit ? "answered in time" : "answered after the wait limit";
        EndReplan(outcome, answer.ReceivedAt);
    }

    private void EndReplan(string outcome, long? ended = null)
    {
        if (replanning is not { } request) return;
        LogReplan(request.Step, (CraftCondition)request.Reading.ConditionCode, request.ActionsLeft,
            outcome, request.Started, ended ?? Stopwatch.GetTimestamp());
        replanning = null;
    }

    private void LogReplan(int step, CraftCondition condition, int left, string outcome, long started, long ended)
    {
        var ms = Stopwatch.GetElapsedTime(started, ended).TotalMilliseconds;
        replanTimes.Add(ms);
        DebugLog.Write("crafter", $"re-plan step {step}, {condition}, {left} actions left: {outcome}, {ms:0.0} ms");
    }

    private void SummariseReplans()
    {
        if (!timingCraft && replanTimes.Count == 0) return;
        DebugLog.Write("crafter", ReplanTiming.Summary(replanTimes) is { } t
            ? $"re-plans: {t.Count}, min {t.Min:0.0} ms, median {t.Median:0.0} ms, max {t.Max:0.0} ms"
            : "re-plans: 0");
        replanTimes.Clear();
        timingCraft = false;
    }

    /// <summary>How long the step number has been missing or behind the expected step, counting this read (zero when it's readable).</summary>
    private TimeSpan UnreadFor(int stepIndex, int minimum = 0)
    {
        var now = DateTime.UtcNow;
        if (stepIndex >= minimum)
        {
            stepUnreadSince = default;
            return TimeSpan.Zero;
        }
        if (stepUnreadSince == default) stepUnreadSince = now;
        return now - stepUnreadSince;
    }

    /// <summary>
    /// Waiting for Raphael's re-plan of this step: true once it's settled (the new rest of the rotation, or the cheap reaction
    /// after an error, no rotation or <see cref="Replanning.Wait"/> without an answer).
    /// </summary>
    private bool ReplanArrived(AtkUnitBase* synth)
    {
        var (id, answer, since, step, requested, refusal, _, _, waitLimit) = replanning!.Value;
        var condition = (CraftCondition)requested.ConditionCode;
        var w = watch!;
        var liveStep = SynthesisStep.Read(synth);
        var validity = Replanning.CheckStep(step, requested, liveStep, liveStep < 0 ? default : ReadStep(synth),
            UnreadFor(liveStep, step), core.Config.Crafting.ReactToConditions && serveKey != null);
        if (validity == ReplanValidity.Unreadable) { Wait(0.05); return false; }
        if (validity != ReplanValidity.Current)
        {
            raphael.Server.GiveUp(id);
            EndReplan(validity switch
            {
                ReplanValidity.StepChanged => "dropped (step changed)",
                ReplanValidity.Disabled => "dropped (adapting turned off)",
                _ => "dropped (step readings changed)",
            });
            if (validity == ReplanValidity.StepChanged)
            {
                Fail(L("The synthesis step changed while planning. Finish this craft manually."), reviewResult: true);
                return false;
            }
            // A refused action already invalidated the old rotation. Otherwise keep it, even if
            // the solver returned an answer or a shutdown error before the switch took effect.
            if (refusal && validity == ReplanValidity.Disabled) { HandOverQuality(); return false; }
            if (refusal) { RefusalFallback("the game's numbers changed while planning"); return true; }
            watchedAt = -1;
            return true;
        }
        if (refusal) return RefusalArrived(id, answer, since, condition, waitLimit);
        if (!answer.IsCompleted && DateTime.UtcNow - since < waitLimit) { Wait(0.05); return false; }
        w.ActionBudget = RemainingActions();
        if (!answer.IsCompleted)
        {
            EndReplan($"no answer within {waitLimit.TotalSeconds:0.##} seconds");
            raphael.Server.GiveUp(id);
            w.SolveFailed(condition);
            CheapReaction(condition, $"no answer within {waitLimit.TotalSeconds:0.##} seconds");
            return true;
        }
        var a = answer.Result;
        RecordAnswer(a);
        if (a.Outcome != ServeOutcome.Solved)
        {
            w.SolveFailed(condition);
            CheapReaction(condition, a.Outcome == ServeOutcome.NoSolution ? "Raphael found no rotation from here" : "Raphael failed: " + a.Error);
            return true;
        }
        var rest = rotation.GetRange(actionIndex, rotation.Count - actionIndex);
        var state = Replanning.Summary(w.Predicted, w.Settings);
        if (w.Replan(condition, rest, a.Actions, out var quality, out var beaten, out var why) is not { } actions)
        {
            DebugLog.Write("crafter", $"step {actionIndex + 1} is {condition}: re-planned ({state}), not taken: {why} "
                                      + $"(predicted quality {w.Shown(quality)}, cheap reaction {w.Shown(beaten)})");
            CheapReaction(condition, "the re-plan wasn't taken");
            return true;
        }
        var changed = !actions.SequenceEqual(rest);
        if (changed)
        {
            rotation.RemoveRange(actionIndex, rotation.Count - actionIndex);
            rotation.AddRange(actions);
            replannedFrom = replannedFrom < 0 ? actionIndex : Math.Min(replannedFrom, actionIndex);
            var lead = RaphaelSim.FromIds(actions) is { } sim ? Replanning.LeadingNonSteps(sim) : 0;
            if (lead > 0) replanCoversUntil = actionIndex + lead;
        }
        DebugLog.Write("crafter", $"step {actionIndex + 1} is {condition}: re-planned (Raphael {a.Ms} ms; {state}): "
                                  + (changed ? $"{actions.Count} actions from here, {string.Join(" ", actions.Take(3).Select(CraftActions.Name))}…" : "the rotation stays")
                                  + $"; predicted quality {w.Shown(quality)}, cheap reaction {w.Shown(beaten)}");
        return true;
    }

    /// <summary>
    /// The game refused the action at <see cref="actionIndex"/> of a craft: when the worker can model the refusal and
    /// the solver is ready, the watch goes on without it and Raphael is asked from the step as the game shows it, whatever
    /// action comes next (a following one that takes no step, too). False: the guarded fallback takes it, as on any craft.
    /// </summary>
    /// <param name="ruledOut">The watch's prediction went on without the refused action (true even when no re-plan was sent).</param>
    private bool RefusalReplan(uint raphaelId, AtkUnitBase* synth, out bool ruledOut)
    {
        ruledOut = false;
        if (!core.Config.Crafting.ReactToConditions || watch is not { Active: true } w || RaphaelSim.FromId(raphaelId) is not { } refused) return false;
        var modelled = Refusal.RuledOut(w.Predicted, refused) != null;
        var ready = serveKey != null && Replanning.Blocked(w.Predicted, raphael.Server.NotReady(serveKey)) == null;
        // The condition or buffs may have changed while waiting for the action to become available.
        var stepIndex = SynthesisStep.Read(synth);
        if (!Refusal.Replans(watchedAt == actionIndex && stepIndex >= 0 && stepIndex == watchedStep, Essential.Contains(raphaelId), modelled, ready)) return false;
        if (ReadStep(synth) != watchedReading || !w.RuleOut(raphaelId)) return false;
        ruledOut = true;
        var from = Replanning.WithoutSpecialist(w.Predicted, specialistRefused || GameState.Delineations < DelineationsPerCraft);
        w.ActionBudget = RemainingActions();
        var tail = rotation.GetRange(actionIndex + 1, rotation.Count - actionIndex - 1);
        var waitLimit = w.SolveWait(stepCondition, tail, core.Config.Timings.SecondsPerAction);
        if (waitLimit == TimeSpan.Zero || !SendReplan(from, stepCondition, stepIndex, ReadStep(synth), true, waitLimit)) return false;
        // A re-plan's cover of this step (Heart and Soul first) no longer stands.
        replanCoversUntil = -1;
        DebugLog.Write("crafter", $"step {actionIndex + 1} is {stepCondition}: {CraftActions.Name(raphaelId)} refused, asking Raphael from {Replanning.Summary(w.Predicted, w.Settings)} without it");
        return true;
    }

    /// <summary>Raphael's answer after a refusal (<see cref="Refusal.Settle"/>): true once it's settled.</summary>
    private bool RefusalArrived(long id, Task<ServeAnswer> answer, DateTime since, CraftCondition condition, TimeSpan waitLimit)
    {
        var w = watch!;
        var expired = DateTime.UtcNow - since >= waitLimit || answer.IsCompleted && !answer.IsCompletedSuccessfully;
        var oldTail = rotation.GetRange(actionIndex + 1, rotation.Count - actionIndex - 1);
        var received = answer.IsCompletedSuccessfully ? answer.Result : null;
        if (received != null) w.ActionBudget = RemainingActions();
        var outcome = Refusal.Settle(w.Settings, w.Predicted, oldTail, received, expired, condition, w.ActionBudget);
        if (outcome.Step == RefusalStep.Wait) { Wait(0.05); return false; }
        if (received != null) RecordAnswer(received);
        else EndReplan(answer.IsFaulted || answer.IsCanceled ? "refused" : $"no answer within {waitLimit.TotalSeconds:0.##} seconds");
        if (outcome.Step == RefusalStep.Skip)
        {
            raphael.Server.GiveUp(id);
            RefusalFallback(outcome.Why);
            return true;
        }
        var actions = outcome.Actions;
        var quality = $"predicted quality {w.Shown(outcome.Quality)}";
        // A part for an equipment piece gets no quality: the re-plan's Delicate Synthesis becomes Careful Synthesis when that
        // still finishes. Otherwise Raphael's re-plan stays: a finished craft beats one that fails on durability.
        if (normalQualityPart && actions.Contains(RaphaelSim.Id(SimAction.DelicateSynthesis)))
        {
            if (CraftWithoutQuality.TailWithoutQuality(w.Settings, w.Predicted, actions) is { } plain)
            {
                actions = plain;
                quality = "Delicate Synthesis swapped, adds no quality";
            }
            else quality += "; [!] keeps Delicate Synthesis (no swap finishes the craft), so this part may get quality";
        }
        rotation.RemoveRange(actionIndex, rotation.Count - actionIndex);
        rotation.AddRange(actions);
        replannedFrom = replannedFrom < 0 ? actionIndex : Math.Min(replannedFrom, actionIndex);
        var lead = RaphaelSim.FromIds(actions) is { } sim ? Replanning.LeadingNonSteps(sim) : 0;
        if (lead > 0) replanCoversUntil = actionIndex + lead;
        w.RefusalReplanned(condition);
        DebugLog.Write("crafter", $"step {actionIndex + 1} is {condition}: re-planned after the refusal: "
                                  + $"{actions.Count} actions from here, {string.Join(" ", actions.Take(3).Select(CraftActions.Name))}...; {quality}");
        return true;
    }

    /// <summary>The refusal's re-plan wasn't taken: stop following the craft and go on without the refused action, as on any craft.</summary>
    private void RefusalFallback(string why)
    {
        StopWatching($"the game refused {CurrentAction}; its re-plan wasn't taken: {why}");
        actionIndex++;
    }

    /// <summary>The cheap reaction (<see cref="ConditionReaction"/>) takes this step, with why it wasn't re-planned (debug log).</summary>
    private void CheapReaction(CraftCondition condition, string why)
    {
        var w = watch!;
        DebugLog.Write("crafter", $"step {actionIndex + 1} is {condition}: cheap reaction ({why})");
        if (w.React(condition, rotation.GetRange(actionIndex, rotation.Count - actionIndex)) is { } edit)
        {
            var was = rotation[actionIndex];
            rotation.RemoveRange(actionIndex, rotation.Count - actionIndex);
            rotation.AddRange(edit.Actions);
            if (edit.Choice.Added) addedAt = actionIndex;
            DebugLog.Write("crafter", $"step {actionIndex + 1} is {condition}: planned {CraftActions.Name(was)}, now {edit.Choice.Edit}; "
                                      + $"predicted quality {w.Shown(edit.Choice.KeptQuality)} -> {w.Shown(edit.Choice.ChosenQuality)}");
        }
    }

    /// <summary>
    /// The step as the game shows it: progress, quality, durability and condition from the Synthesis window (AtkValues 5, 9,
    /// 7 and 12, as Artisan reads them), the CP and the crafting buffs from the player.
    /// </summary>
    internal static CraftReading ReadStep(AtkUnitBase* synth)
    {
        var values = synth->AtkValues;
        var progress = values[5].Int;
        var quality = values[9].Int;
        var durability = values[7].Int;
        var condition = values[12].Int;
        var me = Services.Objects.LocalPlayer;
        int Param(uint id) => me?.StatusList.FirstOrDefault(s => s.StatusId == id) is { } status ? status.Param : 0;
        bool Has(uint id) => me?.StatusList.Any(s => s.StatusId == id) == true;
        var wasteNot = Param(WasteNot2Status);
        if (wasteNot == 0) wasteNot = Param(WasteNotStatus);
        return new CraftReading(progress, quality, durability, (int)(me?.CurrentCp ?? 0), condition, Param(InnerQuietStatus), Param(InnovationStatus),
            Param(VenerationStatus), Param(GreatStridesStatus), wasteNot, Param(ManipulationStatus), Param(MuscleMemoryStatus),
            Has(HeartAndSoulStatus), Has(TrainedPerfectionStatus), Has(SteadyHandStatus), Has(ExpedienceStatus), Param(FinalAppraisalStatus));
    }

    /// <summary>The run log's note about a rotation that falls short of HQ, once its HQ chance is known (or after a few seconds without).</summary>
    private void FlushQualityNote()
    {
        if (qualityNote is not { } note) return;
        var estimate = raphael.HqEstimateFor(note.Request, note.Solution, note.React, note.EnhancedGood);
        if (estimate == null && DateTime.UtcNow - note.Since < TimeSpan.FromSeconds(5)) return;
        qualityNote = null;
        log(estimate is { } e
            ? L($"{note.Text}. Estimated with the Good and Excellent steps that come along: {HqChance.Describe(e.HqPercent, note.React && raphael.Server.Works)}. {note.Hint}")
            : L($"{note.Text}, so it comes out HQ only sometimes. {note.Hint}"), true);
    }

    // ------------------------------------------------------------------ recipes the game adjusts

    /// <summary>
    /// The recipe's numbers in the sheet: its recipe level, and progress, quality and durability with the recipe's
    /// factors applied (as the game computes them).
    /// </summary>
    private static LiveRecipe? SheetNumbers(uint recipeId)
    {
        if (Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Recipe>().GetRowOrDefault(recipeId) is not { } r) return null;
        if (r.RecipeLevelTable.ValueNullable is not { } level) return null;
        return Scaled(r, (int)r.RecipeLevelTable.RowId, level);
    }

    private static LiveRecipe Scaled(Lumina.Excel.Sheets.Recipe r, int rlvl, Lumina.Excel.Sheets.RecipeLevelTable level)
        => new(rlvl, (int)(level.Difficulty * (long)r.DifficultyFactor / 100), (int)(level.Quality * (long)r.QualityFactor / 100),
            (int)(level.Durability * (long)r.DurabilityFactor / 100));

    /// <summary>
    /// With the recipe open in the crafting log: compares the recipe level the game uses with the sheet's and writes
    /// both to the debug log. A different level (the quest syncing the recipe to the crafter's) gives the numbers of that
    /// level to plan with. True when they changed what the rotation was worked out for.
    /// </summary>
    private bool CheckLiveRecipe()
    {
        var entry = SelectedEntry();
        var id = Current!.Recipe.RecipeId;
        if (entry == null || SheetNumbers(id) is not { } sheet) return false;
        var rlvl = (int)entry->RecipeLevelTableId;
        DebugLog.Write("crafter", $"recipe {id} in the crafting log: recipe level {rlvl}, difficulty {entry->Difficulty}, quality {entry->Quality}, durability {entry->Durability}, "
                                  + $"class level {entry->ClassJobLevel}; the sheet: {sheet}");
        if (rlvl <= 0 || rlvl == sheet.RecipeLevel) return false;
        var row = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Recipe>().GetRow(id);
        if (Services.Data.GetExcelSheet<Lumina.Excel.Sheets.RecipeLevelTable>().GetRowOrDefault((uint)rlvl) is not { } level) return false;
        var numbers = Scaled(row, rlvl, level);
        if (live == numbers) return false;
        live = numbers;
        DebugLog.Write("crafter", $"[!] recipe {id}: the game uses recipe level {rlvl}, not the sheet's {sheet.RecipeLevel}; planning with {numbers}");
        return true;
    }

    /// <summary>
    /// At the start of a synthesis: the progress, quality and durability the synthesis window shows, next to the sheet's
    /// and the ones the rotation was worked out for (debug log). Require a match before any duty or crafting
    /// action on a compulsory or risky craft. On other adjusted recipes, correct the next rotation.
    /// </summary>
    private bool CheckSynthesisWindow(AtkUnitBase* addon)
    {
        var synth = (FFXIVClientStructs.FFXIV.Client.UI.AddonSynthesis*)addon;
        var progress = Number(synth->MaxProgress);
        var quality = Number(synth->MaxQuality);
        var durability = Number(synth->StartingDurability);
        if (ProtectQuality)
        {
            if (CraftGoal.MatchesWindow(planned, progress, quality, durability)
                && watch is { Active: true } w && w.Compare(ReadStep(addon), out _) == null) return true;
            if (DateTime.UtcNow - synthStarted < TimeSpan.FromSeconds(6)) Wait(0.1);
            else HandOverQuality();
            return false;
        }
        var id = Current!.Recipe.RecipeId;
        var sheet = SheetNumbers(id);
        var numbers = live ?? sheet;
        DebugLog.Write("crafter", $"recipe {id} at the start of the synthesis: progress {progress}, quality {quality}, durability {durability}; "
                                  + $"the sheet: {sheet?.ToString() ?? "unknown"}; planned with {numbers?.ToString() ?? "unknown"}");
        if (progress <= 0 || durability <= 0 || numbers is not { } p) return true;
        if (p.Progress == progress && p.Durability == durability && (quality <= 0 || p.Quality == quality)) return true;
        var rlvl = SelectedEntry() is var e && e != null && e->RecipeLevelTableId > 0 ? (int)e->RecipeLevelTableId : p.RecipeLevel;
        live = new LiveRecipe(rlvl, progress, quality > 0 ? quality : p.Quality, durability);
        solveAgainAfterCraft = true;
        DebugLog.Write("crafter", $"[!] recipe {id}: the synthesis window's numbers differ from the plan's; the next craft is planned with {live}");
        return true;
    }

    /// <summary>A number a text node shows ("3,500" → 3500); 0 when it has none.</summary>
    internal static int Number(AtkTextNode* node)
    {
        if (node == null) return 0;
        var digits = new string(node->NodeText.ToString().Where(char.IsDigit).ToArray());
        return int.TryParse(digits, out var n) ? n : 0;
    }

    // ------------------------------------------------------------------ helpers

    private string UnconfirmedSynthesis()
    {
        var recipe = Current!.Recipe;
        var name = core.Plans.Catalog!.ItemName(recipe.ItemId);
        return CraftStartCheck.Unconfirmed(name, recipe.RecipeId, recipe.Job.ClassJobId(), GameState.CurrentJob);
    }

    private void RecoverRecipeJob()
    {
        if (++preClickReplans > 2) { CannotPrepare(L($"Couldn't keep the {Current!.Recipe.Job} gearset equipped.")); return; }
        Go(Step.SwitchJob);
    }

    private void CannotPrepare(string reason, bool onlyThisRecipe = false)
    {
        var recipe = Current!.Recipe;
        if (!availability.Defer(recipe, reason, pending.Select(j => j.Recipe).Append(recipe), onlyThisRecipe))
        {
            if (onlyThisRecipe) FailedRecipe = recipe.RecipeId;
            Fail(reason);
            return;
        }
        EndLanding();
        DeferCurrent();
        if (availability.BetweenWindows || HasReadyWork())
            log(L($"{reason} The unfinished crafts stay queued."), true);
    }

    private void DeferCurrent()
    {
        var job = Current!;
        pending.Insert(0, job with { Crafts = job.Crafts - doneThisJob });
        if (doneThisJob > 0) History.Add((job with { Crafts = doneThisJob }, doneThisJob, null));
        Current = null;
        Go(Step.NextRecipe);
    }

    private bool PreparePause()
    {
        if (leaveStanceOnPause && availability.BetweenWindows) materia.HandBack();
        EndLanding();
        return leaveStanceOnPause && (InStanceOrLog || Visible("Synthesis"));
    }

    private void Pause()
    {
        Progress.Pause(PreparePause());
        EnterStep();
    }

    private void Fail(string message, bool reviewResult = false)
    {
        // A batch let go mid-way is quit, its confirmed crafts counted, and its result needs a look.
        if (quick is { Started: true } q && Current is { } job)
        {
            reviewResult = true;
            var (made, hq) = (q.Counted, q.HqMade);
            quick = null;
            q.Abandon();
            // A failing handler must not stop the failure itself from landing.
            try { CreditQuick(job, made - quickCredited, hq); }
            catch (Exception e) { Services.Log.Warning("Could not count the Quick Synthesis crafts after a failed step ({Type})", e.GetType().Name); }
            if (QuickSynthesizer.WindowOpen) log(QuickSynthesizer.LeftRunning, true);
        }
        DropQuick();
        // A final repair or handover can fail after the last result was confirmed.
        var counts = (Done: doneThisJob, Total: Current?.Crafts);
        // After a failed or unconfirmed craft the run's HQ count may be wrong: protect every HQ piece from here.
        runHq.Clear();
        hqPieceIn = 0;
        ArchiveFinishedRecipe(failing: true);
        EndLanding();
        extraction.Cancel();
        EndResultWatch();
        Progress.Fail(message, counts.Done, counts.Total, reviewResult);
        Status = message;
        CurrentAction = "";
        solving = null;
        EnterStep();
    }

    private void Go(Step next, bool keepWait = false)
    {
        Progress.Go(next, doneThisJob, Current?.Crafts);
        EnterStep(keepWait);
    }

    private void EnterStep(bool keepWait = false)
    {
        var next = step;
        if (next == Step.Paused) { Status = L("Paused"); CurrentAction = ""; }
        if (next == Step.LeaveStance && Progress.AfterLeave == Step.Paused) Status = L("Closing the crafting log");
        if (next == Step.Finished) Status = L("All crafts done");
        if (next is Step.Finished or Step.Failed)
        {
            EndReplan("dropped (crafting stopped)");
            SummariseReplans();
            DropReplanner(next == Step.Finished ? "all crafts done" : "crafting stopped");
        }
        preparation = null;
        submittedSetup = null;
        retryingSetup = false;
        if (next is not (Step.OpenRecipe or Step.Ingredients)) missionSetup = null;
        deadline = default;
        classSeen = null;
        if (next is not Step.Ingredients) { attempts = 0; swaps = default; }
        if (recipeGear != null && next is not (Step.Ingredients or Step.Synthesize))
        {
            var forServing = next == Step.LeaveStance && Progress.AfterLeave == Step.Consumables;
            var preparing = forServing || next is Step.Consumables or Step.Solve or Step.OpenRecipe;
            if (!preparing || !recipeGear.PrepareAgain(forServing))
            {
                recipeGear.Interrupted(next == Step.Failed ? Failure ?? "craft failed" : next.ToString());
                recipeGear = null;
            }
        }
        if (!keepWait) waitUntil = DateTime.UtcNow;
    }

    private void Wait(double seconds) => waitUntil = DateTime.UtcNow.AddSeconds(seconds);

    private void OnCraftLog(ILogMessage message)
    {
        if (result == null || !Services.Framework.IsInFrameworkUpdateThread || message.Address == 0) return;
        // The entry is valid only during this callback. Read the relationship, not names.
        // The sheet's IntegerParameter(1) is index 0 in Dalamud's parameter list.
        var source = ((LogMessageQueueItem*)message.Address)->SourceKind switch
        {
            EntityRelationKind.LocalPlayer => CraftSource.Self,
            EntityRelationKind.None => CraftSource.None,
            _ => CraftSource.Other,
        };
        var (item, kind) = message.TryGetIntParameter(0, out var raw) && raw > 0 ? Dalamud.Utility.ItemUtil.GetBaseId((uint)raw) : (0u, default);
        result.Observe(message.LogMessageId, item, source, kind == Dalamud.Utility.ItemKind.Hq);
    }

    private void EndResultWatch()
    {
        if (result == null) return;
        Services.Chat.LogMessage -= OnCraftLog;
        result = null;
        actionGate = null;
    }

    private Ingredient? Missing(CraftJob job) => job.Cosmic ? null : MissingIngredient(job.Recipe);

    private Ingredient? MissingIngredient(RecipeInfo recipe)
    {
        foreach (var ing in recipe.Ingredients)
        {
            var byQuality = recipeGear?.ItemId == ing.ItemId || AvailableIngredient != null || reservedHq?.GetValueOrDefault(ing.ItemId) > 0
                || AnyLeftAlone(ing.ItemId);
            var available = byQuality ? IngredientCount(ing.ItemId, false) + IngredientCount(ing.ItemId, true) : GameState.BagCount(ing.ItemId);
            if (available < ing.Amount) return ing;
        }
        return null;
    }

    private static AtkUnitBase* Addon(string name)
        => GenericHelpers.TryGetAddonByName<AtkUnitBase>(name, out var a) ? a : null;

    private static bool Visible(string name) => Addon(name) is var a && a != null && a->IsVisible;

    private static bool InStanceOrLog => GameState.InCraftingStance || Visible("RecipeNote") || Visible(CosmicNotebook);

    private static bool Ready(string name) => Addon(name) is var a && a != null && GenericHelpers.IsAddonReady(a);

    private static void CloseIfOpen(string name)
    {
        if (Addon(name) is var a && a != null && a->IsVisible) a->Close(true);
    }

    private static RecipeNote.RecipeEntry* SelectedEntry()
    {
        var note = RecipeNote.Instance();
        return note == null || note->RecipeList == null ? null : note->RecipeList->SelectedRecipe;
    }

    private static uint SelectedRecipe() => SelectedEntry() is var e && e != null ? e->RecipeId : 0u;

    // Read only with the synthesis window open. The event handler runs the craft;
    // the recipe notebook can already have a different recipe selected.
    internal static uint ActiveRecipe()
    {
        var events = EventFramework.Instance();
        var craft = events == null ? null : events->GetCraftEventHandler();
        return craft == null ? 0u : craft->RecipeId;
    }
}
