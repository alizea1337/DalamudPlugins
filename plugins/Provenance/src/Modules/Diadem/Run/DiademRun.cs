using System.Collections.Generic;
using System;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Game.Quests;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Run;
using Provenance.Core.Workers;
using Provenance.Core.Workers.Fishing;
using Provenance.Modules.Diadem.Data;
using Provenance.Modules.Diadem.Game;
using Provenance.Modules.Diadem.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Diadem.Run;

internal sealed partial class DiademRun : IActivity, IDiademTrip
{
    private enum Step { Idle, Choose, Equip, Enter, Gather, Leave, Inspect, Shop, Fortune, ReadScore, Ingredient, Stopping }

    public const string Key = "diadem";
    private readonly CoreContext core;
    private readonly IActivity? owner;
    private readonly DiademAccess access = new();
    private readonly DiademInspection inspection;
    private readonly DiademGatherer gatherer;
    private readonly RestorationBuyer buyer;
    public KupoRun Fortune { get; }
    public SkywardScores Scores { get; }
    private bool scoreIngredient;
    private bool needsReview, safetyStop;
    private ApprovedProgress? approved;
    private Step step;
    private DiademGoal goal;
    private FortuneStamp stamp;
    private uint recipe, selectedItem;
    private DiademTarget? target;
    private DiademTool? tool;
    private readonly SceneWait sceneWait = new();
    private SkysteelRoute? relic;
    private int quantity, goalCount, beforeInspection, rawAtStart, inspectLimit;
    private bool gathered, inspect, stay, stoppingFortune;
    private ulong character;
    private DateTime started, loadingBy, equipBy, nextEquip, stopBy;
    private string stopReason = "";
    private bool stopProblem;

    public DiademRun(CoreContext core, IActivity? owner = null)
    {
        this.core = core;
        this.owner = owner;
        inspection = new(FreeApproved);
        buyer = new RestorationBuyer(core);
        gatherer = new DiademGatherer(core);
        var parent = owner as DiademRun;
        Scores = parent?.Scores ?? new();
        scoreWeather = parent?.scoreWeather ?? new();
        Fortune = new KupoRun(core);
    }

    private DiademSettings Settings => core.Config.Diadem;
    public string Name => Key;
    public string BusyMessage => L("The Diadem expedition is running.");
    public bool Active => step != Step.Idle;
    private bool Crossing => step is Step.Enter or Step.Leave;
    private bool GatheringOrLeavingNode => step == Step.Gather || step == Step.Stopping && !gatherer.Finished;
    public bool Paused => false;
    public bool Working => Active;
    private bool ForSkyward => goal == DiademGoal.Skyward || owner is DiademRun { goal: DiademGoal.Skyward };
    public RunWork Work => !Active ? RunWork.None : DiademWork.Of(ForSkyward ? DiademGoal.Skyward : goal,
        target?.Job == FishAccess.Fisher, gatherer.Fishing || goal == DiademGoal.Skyward && Fortune.Production is { FishingNow: true },
        ingredient?.Work);
    public bool ReelingIn => gatherer.ReelingIn;
    public string? StatusLine => Active ? Status : null;
    public string Status { get; private set; } = "";
    public string ActivityName => goal switch
    {
        DiademGoal.Shopping => L("Shopping list"),
        DiademGoal.Fortune => L("Kupo of Fortune"),
        DiademGoal.Skyward => L("Skyward score"),
        _ => L("Gathering"),
    };
    public bool Problem { get; private set; }
    public int Scrips => GameState.CurrencyCount(RestorationShop.Scrip);
    /// <summary>What the run gathers, while it gathers.</summary>
    public DiademTarget? Target => Active ? target : null;
    /// <summary>How many of the target the run set out to gather.</summary>
    public int GoalCount => goalCount;
    /// <summary>How long the run has been going.</summary>
    public TimeSpan Elapsed => Active ? DateTime.UtcNow - started : TimeSpan.Zero;

    public void ReviewPurchase()
    {
        if (Active || Settings.PendingPurchase == null || !Services.PlayerState.IsLoaded ||
            Settings.PurchaseOwner != Services.PlayerState.ContentId) return;
        if (buyer.Settle() == null) return;
        Settings.PendingPurchase = null;
        Settings.PurchaseOwner = 0;
        core.Config.Save();
        Status = L("Receipt cleared. Check the remaining shopping quantities before starting.");
    }

    string? IDiademTrip.Failure => Problem ? Status : null;
    bool IDiademTrip.NeedsReview => needsReview;
    bool IDiademTrip.SafetyStop => safetyStop;
    bool IDiademTrip.NeedsObservation => Crossing || GatheringOrLeavingNode;
    int IDiademTrip.Received => approved?.Received ?? GameState.BagCount(selectedItem, false) - rawAtStart;
    void IDiademTrip.Stop(bool now) => Stop(now: now);
    void IDiademTrip.Stop(bool now, bool problem) => Stop(problem: problem, now: now);

    void IDiademTrip.OwnerWaiting(DateTime now)
    {
        // A scene can span the last seconds of a zone change. Keep observing without driving the queue or Leave menu.
        if (DiademWindows.Ready && Services.PlayerState.ContentId == character && GameState.CurrentJob != 0 && Scene.Busy && Stock.BagsReady())
        {
            if (GatheringOrLeavingNode && DiademAccess.Inside)
            {
                gatherer.ObserveNode();
                if (sceneWait.TooLong(now))
                { Stop(L("The current action did not finish. Check your character before restarting."), true, true); return; }
            }
            if (CheckTool(now, scene: true) && Crossing) UpdateAccess(now, observeOnly: true);
            return;
        }
        sceneWait.Over();
        PauseForLoad(now);
    }

    private void PauseForLoad(DateTime now)
    {
        if (Crossing)
            access.PauseArrival(now, DiademWindows.CharacterLoaded && Services.PlayerState.ContentId == character
                ? Services.ClientState.TerritoryType : 0u);
        else if (GatheringOrLeavingNode && DiademAccess.Inside && Services.PlayerState.ContentId == character)
            gatherer.ObserveNode();
        tool?.Pause(now);
    }

    public string? Start(DiademRequest? request = null)
    {
        if (Active) return BusyMessage;
        // Like Logbook crafting, a Kupo recipe can buy ingredients through the hosted order run.
        // Check before leaving. Redeeming vouchers alone never starts a recipe.
        var chosenGoal = request == null ? Settings.Goal : DiademGoal.Gather;
        var chosenRecipe = chosenGoal == DiademGoal.Fortune ? Settings.FortuneRecipe : 0;
        var usesJournal = chosenRecipe != 0 || chosenGoal == DiademGoal.Skyward && SkywardPlan.UsesJournal(Settings.SkywardClasses);
        if (core.Activities.Blocker(owner ?? this, usesJournal) is { } busy) return busy;
        if (OtherPlugins.StartBlocker(lookFirst: true) is { } other) return other;
        if (core.PlaceTest.Running) return L("Finish the trip on the Places page first.");
        if (!Services.ClientState.IsLoggedIn || !Services.PlayerState.IsLoaded || Services.PlayerState.ContentId == 0
            || Loading || Services.ClientState.TerritoryType == 0 || Services.Objects.LocalPlayer is not { IsDead: false }
            || GameState.CurrentJob == 0) return L("Wait for your character to finish loading.");
        if (!Stock.BagsReady()) return L("Wait for your bags to finish loading.");
        if (InOtherDuty) return L("Leave your current duty before starting the Diadem expedition.");
        if (Fisher.GearInUse || core.Angler.Active || core.Activities.All.Any(a => a.ReelingIn)) return L("Put away your fishing gear first.");
        if (core.Plans.Catalog is not { } catalog) return L("The game data is still loading.");
        if (Navigator.CantMove is { } cantMove) return cantMove;
        if (chosenGoal == DiademGoal.Shopping && buyer.Settle() is { } receipt) return receipt;
        if (chosenGoal == DiademGoal.Shopping && Settings.Shopping.Count == 0) return L("Add an item to your shopping list first.");
        goal = chosenGoal;
        selectedItem = request?.ItemId ?? Settings.GatherItem;
        if (request is { Inspected: true } && DiademInspection.RawFor(selectedItem) is > 0 and var raw) selectedItem = raw;
        var resources = catalog.Part<DiademResources>();
        relic = owner == null ? null : SkysteelRoute.For(request, resources.RelicPoints, catalog.ItemName);
        target = goal is DiademGoal.Gather or DiademGoal.Shopping
            ? relic?.Target ?? resources.Targets.FirstOrDefault(t => t.ItemId == selectedItem) : null;
        if (goal == DiademGoal.Skyward && PrepareSkyward(catalog) is { } problem) return problem;
        if (request != null && relic == null && DiademNodes.Refusal(resources.Unconfirmed, selectedItem) is { } refusal)
            return refusal;
        if (relic != null && (!QuestSteps.Accepted(SkysteelRoute.Quest) || QuestSteps.AcceptJob(SkysteelRoute.Quest) != relic.Target.Job))
            return L("Accept the final Skysteel quest on the matching gathering class first.");
        if (goal == DiademGoal.Gather && target == null) return L("Choose an item to gather first.");
        if (goal == DiademGoal.Gather && target != null && !CanEquip(target)) return L("The selected item needs a higher level or a saved gathering gearset.");
        tool = request is { MainHand: > 0 } orderTool && target != null
            ? new(orderTool.MainHand, GameState.CurrentJob, target.Job) : null;
        rawAtStart = target == null ? 0 : GameState.BagCount(target.ItemId, false);
        // Raw items an earlier trip of this visit gathered for this inspection are this order's own.
        var held = request is { Inspected: true, Held: > 0 } && target != null ? Math.Min(request.Value.Held, rawAtStart) : 0;
        rawAtStart -= held;
        // An inspection of held items gathers nothing: no bait or fishing, and the raw stack becomes the approved one.
        var inspectOnly = held > 0 && held >= request!.Value.RawNeeded(DiademInspection.BatchFor(selectedItem));
        if (goal == DiademGoal.Gather && target != null && !inspectOnly && !HasBait(target))
            return L($"Bring {catalog.ItemName(target.Bait)} before setting off for {target.Name}.");
        if (goal == DiademGoal.Gather && target?.Job == FishAccess.Fisher && !inspectOnly && OtherPlugins.StartBlocker(RunWork.Fishing) is { } hook) return hook;
        if (Stock.FreeSlots() <= core.Config.Security.MinFreeSlots && goal != DiademGoal.Shopping && !inspectOnly)
            return L("Your bags have reached the free-slot limit in Settings.");
        character = Services.PlayerState.ContentId;
        goalCount = request?.RawNeeded(DiademInspection.BatchFor(selectedItem)) ?? Math.Clamp(Settings.GatherCount, 1, 9999);
        if (goalCount <= 0) return L("Choose a positive quantity and a material that supports the requested inspection.");
        if (owner != null && target?.Job == FishAccess.Fisher &&
            !(owner is DiademRun parent ? parent.FisherTicked : owner.Work.HasFlag(RunWork.Fishing)))
            return L("This expedition is not set up for fishing.");
        stamp = Settings.Stamp;
        if (goal == DiademGoal.Skyward)
        {
            stamp = Settings.SkywardStamp == FortuneStamp.Left ? FortuneStamp.Left : FortuneStamp.Right;
            playCards = Settings.PlaySkywardCards;
            if (SkywardPlan.UsesJournal(scoreJobs)) Fortune.Production?.StartSession();
        }
        recipe = chosenRecipe;
        inspect = request?.Inspected ?? Settings.InspectAfterGathering;
        approved = request is { Inspected: true } order ? new(order.Count, FreeApproved()) : null;
        scoreIngredient = owner is DiademRun { goal: DiademGoal.Skyward } && inspect && DiademInspection.PointsFor(selectedItem) > 0;
        if (scoreIngredient) scoreJob = target!.Job;
        stay = owner != null && request?.Stay == true;
        gathered = inspectOnly;
        Problem = false;
        needsReview = safetyStop = false;
        loadingBy = default;
        started = DateTime.UtcNow;
        log.Clear();
        skipped.Clear();
        Travel.AdvancedUnstuck = core.Config.Security.AdvancedUnstuck;
        Travel.StuckAfter = TimeSpan.FromSeconds(Math.Clamp(core.Config.Security.StuckSeconds, 3, 30));
        if (owner == null)
        {
            core.Config.LastLoop = Key;
            core.Config.Save();
            DebugLog.BeginSession(Key);
        }
        Move(Step.Choose, L($"Preparing {ActivityName}"));
        return null;
    }

    private static bool Loading => Services.Condition[ConditionFlag.BetweenAreas] || Services.Condition[ConditionFlag.BetweenAreas51];
    private static bool InOtherDuty => !DiademAccess.Inside && (Services.Condition[ConditionFlag.BoundByDuty] ||
        Services.Condition[ConditionFlag.BoundByDuty56] || Services.Condition[ConditionFlag.BoundByDuty95]);

    public void Tick()
    {
        if (!Active) return;
        sceneWait.Over();
        if (owner != null && (owner != core.Activities.Current || !owner.Working))
        { Stop(L("The expedition is no longer running."), true, true); return; }
        var now = DateTime.UtcNow;
        if (!Services.ClientState.IsLoggedIn || Services.Condition[ConditionFlag.LoggingOut] ||
            Services.PlayerState.IsLoaded && Services.PlayerState.ContentId != 0 && Services.PlayerState.ContentId != character)
        { Stop(L("The character changed or logged out."), true, true); return; }
        if (Services.Objects.LocalPlayer is { IsDead: true })
        { Stop(L("Your character can no longer continue this expedition."), true, true); return; }
        if (Loading || !Services.PlayerState.IsLoaded || Services.PlayerState.ContentId == 0 || Services.Objects.LocalPlayer == null ||
            Services.ClientState.TerritoryType == 0 || GameState.CurrentJob == 0 || !Stock.BagsReady())
        {
            ingredient?.OwnerWaiting(now);
            PauseForLoad(now);
            if (loadingBy == default) loadingBy = now + DiademOrder.LoadLimit;
            if (now >= loadingBy) Stop(L("The area did not finish loading."), true, true);
            return;
        }
        loadingBy = default;
        if (step == Step.Stopping) { WindDown(); return; }
        var minutes = core.Config.Security.MaxRunMinutes;
        if (minutes > 0 && now - started >= TimeSpan.FromMinutes(minutes)) { Stop(L("The expedition reached your run time limit."), owner != null); return; }
        // The duty flags can outlast the return to 886. Access still waits for them to clear there.
        var returning = step == Step.Leave && Services.ClientState.TerritoryType == Travel.Firmament;
        if (InOtherDuty && !access.Entering && !returning && step != Step.Ingredient)
        { Stop(L("Your character can no longer continue this expedition."), true, true); return; }
        if (!CheckTool(now)) return;
        if (goal == DiademGoal.Skyward) scoreWeather.Observe(DiademAccess.Inside ? DiademGatherer.CurrentWeather() : 0);
        switch (step)
        {
            case Step.Choose: Choose(); break;
            case Step.ReadScore: ReadScore(now); break;
            case Step.Ingredient: GetIngredient(); break;
            case Step.Equip: Equip(now); break;
            case Step.Enter:
            case Step.Leave:
                if (!UpdateAccess(now, observeOnly: false)) break;
                if (step == Step.Enter && goal == DiademGoal.Skyward) Move(Step.Choose, access.Status);
                else if (step == Step.Enter && tool != null) PrepareGear();
                else if (step == Step.Enter) Gather();
                else Move(Step.Choose, L("Back in the Firmament"));
                break;
            case Step.Gather:
                gatherer.Tick();
                Status = gatherer.Status;
                if (!gatherer.Finished) break;
                if (ForSkyward && gatherer.CloudedDepleted && target != null) scoreWeather.Empty(target);
                if (gatherer.Failure is { } failure)
                {
                    ClassFailure(failure, gatherer.SafetyStop, review: !gatherer.Unavailable);
                    break;
                }
                if (owner != null && ForSkyward && gatherer.CloudedDepleted && target != null &&
                    GameState.BagCount(selectedItem, false) - rawAtStart < DiademInspection.BatchFor(selectedItem))
                {
                    ClassFailure(L($"Could not find an available node for {target.Name}."));
                    break;
                }
                gathered = true;
                DebugLog.Write(Key, $"gatherer finished: {gatherer.Status}");
                Move(Step.Choose, L("Finished gathering"));
                break;
            case Step.Inspect:
                inspection.Tick();
                Status = inspection.Status;
                if (inspection.Failure is { } error) { ClassFailure(error, inspection.SafetyStop, review: true); break; }
                if (!inspection.Done) break;
                if (approved != null && inspection.Submitted == 0)
                { Stop(L("Gathering did not produce an inspectable batch."), true); break; }
                if (goal == DiademGoal.Skyward || scoreIngredient)
                {
                    if (inspection.Submitted == 0) { Stop(L("The bags did not confirm the inspection. Check your resources before restarting."), true); break; }
                    inspectLimit -= inspection.Submitted;
                    RequestScore(ScoreStep.AfterTrade);
                    break;
                }
                if (approved != null) { AfterSupplyInspection(); break; }
                if (goal == DiademGoal.Shopping && Scrips <= beforeInspection)
                { Stop(L("Inspection awarded no more scrips. The shopping list is saved."), true); break; }
                if (goal == DiademGoal.Gather) Stop(L("Gathering and inspection complete."));
                else { gathered = false; Move(Step.Choose, L("Inspection complete")); }
                break;
            case Step.Shop:
                buyer.Tick();
                Status = buyer.Status;
                if (!buyer.Done) break;
                var unsettled = buyer.Settle();
                if (unsettled != null || buyer.Failure != null) { Stop(unsettled ?? buyer.Failure!, true); break; }
                Move(Step.Choose, L("Purchase received"));
                break;
            case Step.Fortune:
                Fortune.Tick();
                Status = Fortune.Status;
                if (Fortune.AwaitingScore) { RequestScore(ScoreStep.BeforeDelivery); break; }
                if (!Fortune.Done) break;
                if (goal != DiademGoal.Skyward) Stop(Fortune.Failure ?? Fortune.Status, Fortune.Failure != null);
                else if (Fortune.Failure is { } reason)
                {
                    if (Fortune.FailureAction == SkywardFailure.RefuseRecipe) RefuseRecipe(reason);
                    else if (Fortune.FailureAction == SkywardFailure.SkipClass) SkipClass(reason);
                    else Stop(reason, true);
                }
                else if (playingCard) { playingCard = false; Move(Step.Choose, Fortune.Status); }
                else RequestScore(ScoreStep.AfterTrade);
                break;
        }
    }

    private bool UpdateAccess(DateTime now, bool observeOnly)
    {
        access.Tick(now, observeOnly);
        Status = access.Status;
        if (access.Failure is not { } why) return access.Done;
        ClassFailure(why, access.SafetyStop, review: true);
        return false;
    }

    private void ClassFailure(string reason, bool safety = false, bool review = false)
    {
        safetyStop = safety || ForSkyward && DiademWindows.AnyDialogue;
        needsReview = review || safetyStop;
        if (goal == DiademGoal.Skyward && !safetyStop) SkipClass(reason);
        else Stop(reason, true);
    }

    private void Choose()
    {
        if (goal == DiademGoal.Skyward) { ChooseSkyward(); return; }
        if (goal == DiademGoal.Fortune)
        {
            if (DiademAccess.Inside) { Leave(); return; }
            Move(Step.Fortune, L("Going to the Kupo of Fortune counter"));
            Fortune.Begin(stamp, recipe);
            return;
        }
        var catalog = core.Plans.Catalog!;
        if (goal == DiademGoal.Shopping)
        {
            if (Settings.Shopping.Count == 0) { Stop(L("Bought everything on the shopping list.")); return; }
            var wish = Settings.Shopping[0];
            var ware = catalog.Part<RestorationShop>().Wares.FirstOrDefault(w => w.Offer.ItemId == wish.ItemId);
            if (ware == null) { Stop(L("Enie no longer offers the next item. Review your shopping list."), true); return; }
            var batch = RestorationShopping.Batch(wish.Count, (int)ware.Offer.Units, ware.Offer.Cost, Scrips);
            if (batch.Items > 0)
            {
                if (DiademAccess.Inside) { Leave(); return; }
                if (buyer.Settle() is { } pending) { Stop(pending, true); return; }
                if (Stock.FreeSlots() <= core.Config.Security.MinFreeSlots) { Stop(L("Make room in your bags before buying from Enie."), true); return; }
                Move(Step.Shop, L($"Buying {ware.Name}"));
                buyer.Begin(ware, batch.Items);
                return;
            }
            if (target == null || !CanEquip(target) || !HasBait(target) && !DiademInspection.HasBatch(target.ItemId) || DiademInspection.ScripsFor(target.ItemId) <= 0)
                target = DiademGatherer.Targets(catalog).Where(t => t.Weather == 0 && CanEquip(t) && (HasBait(t) || DiademInspection.HasBatch(t.ItemId)) &&
                        DiademInspection.BatchFor(t.ItemId) > 0 && DiademInspection.ScripsFor(t.ItemId) > 0)
                    .OrderBy(t => t.Job == GameState.CurrentJob ? 0 : 1)
                    .ThenByDescending(t => (double)DiademInspection.ScripsFor(t.ItemId) / DiademInspection.BatchFor(t.ItemId))
                    .ThenBy(t => t.ItemId).FirstOrDefault();
            if (target == null) { Stop(L("No unlocked gathering target can earn scrips for this purchase."), true); return; }
            var units = DiademInspection.BatchFor(target.ItemId);
            var paid = DiademInspection.ScripsFor(target.ItemId);
            if (units <= 0 || paid <= 0) { Stop(L("The inspection reward could not be read."), true); return; }
            var shortfall = Math.Max(1L, (long)ware.Offer.Cost * ((wish.Count + (long)ware.Offer.Units - 1) / ware.Offer.Units) - Scrips);
            // Return regularly, preserving stock beyond this purchase and the scrip cap.
            var sets = Math.Min((shortfall + paid - 1) / paid, Math.Min(Math.Max(1, 100 / units), Math.Max(0, SkybuilderScrips.Cap - Scrips) / paid));
            inspectLimit = (int)sets * units;
            if (inspectLimit == 0) { Stop(L("Spend some Skybuilders’ Scrips before gathering for this purchase."), true); return; }
            if (DiademInspection.HasBatch(target.ItemId)) { Inspect(); return; }
            if (gathered) { Stop(L("Gathering did not produce an inspectable batch."), true); return; }
            quantity = Math.Max(1, inspectLimit
                - Math.Min(units - 1, GameState.BagCount(target.ItemId)));
        }
        else
        {
            if (gathered)
            {
                if (owner != null && DiademAccess.Inside && !stay) { Leave(); return; }
                if (inspect && target != null)
                {
                    inspectLimit = InspectionReceipt.Quantity(GameState.BagCount(target.ItemId, false) - rawAtStart, goalCount, DiademInspection.BatchFor(target.ItemId));
                    // Points go to the current class. Held items of a visit may have been gathered on another class.
                    if (inspectLimit > 0 && scoreIngredient && GameState.CurrentJob != target.Job) { PrepareGear(); return; }
                    if (inspectLimit > 0) { Inspect(); return; }
                }
                Stop(inspect ? L("Gathering complete. No full inspection batch is left.") : L("Gathering complete."));
                return;
            }
            quantity = approved == null ? goalCount : Math.Max(1, goalCount - Math.Max(0, GameState.BagCount(selectedItem, false) - rawAtStart));
        }
        PrepareGear();
    }

    private int FreeApproved() => Reservations.Free(core.Config, DiademInspection.ApprovedFor(selectedItem), false);

    private void AfterSupplyInspection()
    {
        // Check reservations when the order can hand back the items, after any score check.
        Move(Step.Choose, L("Inspection complete"));
        approved?.Recheck(FreeApproved());
        if (approved?.Refusal is { } refusal) { Stop(refusal, true); return; }
        if (approved is not { Missing: > 0 } progress) { Stop(L("Gathering and inspection complete.")); return; }
        var batch = DiademInspection.BatchFor(selectedItem);
        // RawNeeded sizes the next trip only. The order finishes on the measured approved gain.
        goalCount = new DiademRequest(selectedItem, progress.Missing, true).RawNeeded(batch);
        var held = Math.Max(0, GameState.BagCount(selectedItem, false) - rawAtStart);
        gathered = batch > 0 && held >= batch;
    }

    private void PrepareGear()
    {
        // Changing class before inspecting held items gathers nothing.
        if (!gathered && Stock.FreeSlots() <= core.Config.Security.MinFreeSlots) { ClassFailure(L("Your bags have reached the free-slot limit in Settings.")); return; }
        // Inside, the scene on entry can hold the change up, also one that starts a moment after this: the time the gatherer
        // gives one comes on top.
        equipBy = DateTime.UtcNow.AddSeconds(25) + (DiademAccess.Inside ? DiademSafety.Bound : TimeSpan.Zero);
        nextEquip = default;
        Move(Step.Equip, L("Preparing gathering gear"));
    }

    private static bool CanEquip(DiademTarget t) => PlanService.JobLevel(t.Job) >= t.Level &&
        (GameState.CurrentJob == t.Job || GameState.BestGearset(t.Job) >= 0);

    private static bool HasBait(DiademTarget target) => target.Bait == 0 || GameState.BagCount(target.Bait) > 0;

    private void Equip(DateTime now)
    {
        if (target == null) { ClassFailure(L("The gathering target is unavailable.")); return; }
        if (GameState.CurrentJob == target.Job)
        {
            if (gathered && !DiademAccess.Inside) Move(Step.Choose, L("Going to Flotpassant for inspection"));
            else if (DiademAccess.Inside) Gather();
            else { Move(Step.Enter, L("Going to Aurvael")); access.StartEntry(); }
            return;
        }
        if (tool != null)
        {
            tool.RequestGearset(EquipBlock(), GameState.BestGearset, GameState.EquipGearset);
            if (tool.Failure is { } why) Stop(why, problem: true, now: true);
            return;
        }
        if (now >= equipBy) { ClassFailure(L("Could not change to the gathering job.")); return; }
        if (now < nextEquip) return;
        // Class swaps now also happen between materials inside the Diadem: get off the mount, wait out the rest.
        var block = EquipBlock();
        if (block == DiademToolBlock.Mounted && !Services.Condition[ConditionFlag.InCombat])
        {
            QuestSteps.GetOff();
            nextEquip = now.AddSeconds(1);
            return;
        }
        if (block != DiademToolBlock.None || Services.Condition[ConditionFlag.InCombat]) return;
        var set = GameState.BestGearset(target.Job);
        if (set < 0)
        {
            var reason = L("Save a gearset for the selected gathering job first.");
            if (goal != DiademGoal.Skyward) Stop(reason, true);
            else if (ClassJobs.IsCrafter(scoreJob)) RefuseRecipe(reason);
            else SkipClass(reason);
            return;
        }
        GameState.EquipGearset(set);
        nextEquip = now.AddSeconds(3);
    }

    private bool CheckTool(DateTime now, bool scene = false)
    {
        if (tool == null || target == null) return true;
        var job = GameState.CurrentJob;
        if (!tool.CheckJob(job, now, step == Step.Equip ? equipBy : null))
        {
            Stop(tool.Failure, problem: true, now: true);
            return false;
        }
        var checkingTool = step is Step.Equip or Step.Gather;
        if (checkingTool && QuestSteps.InCutscene)
        {
            tool.Pause(now);
            return false;
        }
        if (!checkingTool || job != target.Job || step == Step.Gather && !gatherer.CanChangeTool)
        {
            tool.Pause(now);
            return true;
        }
        var wearing = GameState.Wearing(tool.Item);
        var block = wearing ? DiademToolBlock.None : scene ? DiademToolBlock.Scene : EquipBlock();
        if (tool.Ready(now, wearing, block, GameState.Equip)) return true;
        if (tool.Failure is { } why) Stop(why, problem: true, now: true);
        else Status = tool.Status;
        return false;
    }

    private static DiademToolBlock EquipBlock()
    {
        if (Scene.Busy) return DiademToolBlock.Scene;
        var c = Services.Condition;
        if (c[ConditionFlag.Mounted] || c[ConditionFlag.InFlight] || c[ConditionFlag.Mounting]
            || c[ConditionFlag.Mounting71] || c[ConditionFlag.MountOrOrnamentTransition]) return DiademToolBlock.Mounted;
        if (Gearsets.WindowOpen()) return DiademToolBlock.GearsetWindow;
        return GameState.Occupied ? DiademToolBlock.Occupied : DiademToolBlock.None;
    }

    private void Gather()
    {
        if (target == null || !DiademAccess.Inside) { ClassFailure(L("Could not enter the Diadem.")); return; }
        Move(Step.Gather, L($"Gathering {target.Name}"));
        gatherer.Start(target, quantity, forScore: ForSkyward, relic: relic);
    }

    private void Inspect()
    {
        if (DiademAccess.Inside) { Leave(); return; }
        if (goal == DiademGoal.Skyward || scoreIngredient) { RequestScore(ScoreStep.BeforeInspection); return; }
        StartInspection();
    }

    private void StartInspection()
    {
        if (target == null) { ClassFailure(L("The gathering target is unavailable.")); return; }
        beforeInspection = Scrips;
        Move(Step.Inspect, L("Going to Flotpassant for inspection"));
        inspection.Start(target.ItemId, inspectLimit, goal == DiademGoal.Skyward || scoreIngredient ? scoreJob : 0, approved);
    }

    private void Leave()
    {
        Move(Step.Leave, L("Returning to the Firmament"));
        access.StartExit();
    }

    private void Move(Step next, string status) { step = next; Status = status; Note(status); }
    private readonly RunLog log = new();

    /// <summary>What the run did, oldest first (the last 50 lines), for the page and the compact card.</summary>
    public IReadOnlyList<CompactLine> Lines => log.Lines;

    public void Note(string text)
    {
        DebugLog.Write(Key, text);
        log.Add(text, Problem);
    }

    public void Stop(string? reason = null, bool problem = false, bool now = false)
    {
        if (!Active) return;
        reason ??= L("Expedition stopped.");
        if (step == Step.Stopping && !now) return;
        if (problem && step is Step.ReadScore or Step.Enter or Step.Leave) needsReview = true;
        Scores.Cancel();
        if (Fortune.AwaitingScore) Fortune.Stop(now);
        if (ingredient?.Result == DiademResult.Working)
        {
            ingredient.Stop(now);
            if (ingredient.Result == DiademResult.Working) { BeginWindDown(reason, problem); return; }
            FinishIngredientStop(reason, problem);
            return;
        }
        if (step is Step.Enter or Step.Leave && access.Stop() is { } reminder) reason += " " + reminder;
        if (step == Step.Inspect) inspection.Stop();
        if (step == Step.Shop) buyer.Stop();
        if (step is Step.Gather or Step.Fortune or Step.Stopping)
        {
            if (step != Step.Stopping) stoppingFortune = step == Step.Fortune;
            if (stoppingFortune) Fortune.Stop(now); else gatherer.Stop(now);
            if (!now && (stoppingFortune ? !Fortune.Done : !gatherer.Finished))
            {
                BeginWindDown(reason, problem);
                return;
            }
        }
        Problem = problem;
        Move(Step.Idle, reason);
    }

    private void BeginWindDown(string reason, bool problem)
    {
        stopReason = reason;
        stopProblem = problem;
        // A craft or a purchase for Potkin's list has two minutes of its own to settle, and says then what it is stuck on.
        stopBy = DateTime.UtcNow.AddSeconds(stoppingFortune ? 130 : 50);
        Move(Step.Stopping, L("Finishing the current action"));
    }

    private void FinishIngredientStop(string reason, bool problem)
    {
        // The child's status can include a Duty Finder registration that needs checking.
        if (ingredient != null && ingredient.Status != L("Expedition stopped.")) reason += " " + ingredient.Status;
        ingredient = null;
        Problem = problem;
        Move(Step.Idle, reason);
    }

    private void WindDown()
    {
        if (DateTime.UtcNow >= stopBy) { Stop(L("The current action did not finish. Check your character before restarting."), true, true); return; }
        if (ingredient?.Result == DiademResult.Working)
        {
            ingredient.Tick();
            if (ingredient.Result != DiademResult.Working) FinishIngredientStop(stopReason, stopProblem);
            return;
        }
        if (stoppingFortune) Fortune.Tick(); else gatherer.Tick();
        if (!(stoppingFortune ? Fortune.Done : gatherer.Finished)) return;
        var unsettled = stoppingFortune ? Fortune.Failure : gatherer.SafetyStop ? gatherer.Failure : null;
        Problem = stopProblem || unsettled != null;
        Move(Step.Idle, unsettled ?? stopReason);
    }

    public void Unload() => Stop(L("Provenance was unloaded."), true, true);
}
