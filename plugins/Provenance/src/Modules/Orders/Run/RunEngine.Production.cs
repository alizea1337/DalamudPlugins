using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Combat;
using Provenance.Core.Logic.Fishing;
using Provenance.Core.Logic.Gathering;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Run;
using Provenance.Core.Workers;
using Provenance.Core.Workers.Gathering;
using Provenance.Modules.Orders.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Orders.Run;

internal sealed partial class RunEngine
{
    private string? errandReview;

    /// <summary>A child executor owned and ticked by an expedition. The usual order stays available to edit.</summary>
    public IRecipeProduction ProductionFor(IActivity owner)
    {
        if (!production.TryGetValue(owner, out var child)) production.Add(owner, child = new RecipeProduction(core, owner));
        return child;
    }

    // Both the initial plan and a new material tree exposed by a missing withdrawal must be runnable.
    private List<(uint ItemId, string Reason)> RecipeBlocks()
    {
        if (!plans.StockReady) return [(0, L("Wait for your bags to finish loading."))];
        var blocks = plans.Plan.Missing
            .Select(m => (m.ItemId, $"{plans.Catalog!.ItemName(m.ItemId)}: {m.ManualReason ?? L("get this material first")}."))
            .ToList();
        // A missing Fisher gearset belongs to the entries that fish.
        foreach (var issue in plans.Readiness.Where(i => i.Blocking))
            if (issue.ItemId == 0 && issue.ClassJobId == FishAccess.Fisher) blocks.AddRange(PlanBlame.ForFishing(plans.Plan, issue.Text));
            else blocks.Add((issue.ItemId, issue.Text));
        return blocks;
    }

    private sealed class RecipeProduction : IRecipeProduction, IDisposable
    {
        private readonly CoreContext core;
        private readonly IActivity owner;
        private readonly PlanService plans;
        private readonly RunEngine run;
        private readonly VendorSpending spending = new();
        private RecipeProductionGuard guard = new();
        private bool pendingStart;
        private bool stoppingWithRod;
        /// <summary>The stop under way had a purchase to settle first.</summary>
        private bool settlingPurchase;
        /// <summary>What came of it when the game never answered: the player has to look before anything else is bought or handed in.</summary>
        private string? unsettled;
        private GatheringDeparture? departure;
        /// <summary>What went wrong at a node: said once its window is closed.</summary>
        private string? failedAtNode;
        /// <summary>A batch of crafting-log entries is running: a skipped recipe is left out instead of failing the run.</summary>
        private bool batch;
        private readonly Dictionary<uint, string> leftOut = new();
        /// <summary>The recipes the batch went with, and those of them the run's failure belongs to.</summary>
        private IReadOnlyList<RecipeInfo> kept = [];
        private IReadOnlyCollection<uint> failedFor = [];

        public RecipeProduction(CoreContext core, IActivity owner)
        {
            this.core = core;
            this.owner = owner;
            plans = core.Plans.ForRecipeProduction();
            run = new RunEngine(core, core.Angler, plans, owner, spending);
            // Bait stays in the bags: the next fish may take the same.
            run.Shopper.Received = (item, amount) => { if (plans.Plan.BuysAsMaterial(item)) purchase = (item, amount); };
            plans.KeepScripTasks = () => run.EarningScrips;
            run.playersCollectables = id => core.Config.Stock.Inventory ? 0 : StartingBags.Collectable(id);
            plans.RunActive = () => run.Active;
            plans.RunCrafting = () => run.Active && run.Crafting;
        }

        public bool Finished { get; private set; } = true;
        public bool FishingNow => !Finished && (run.FishingNow || run.ReelingIn);
        public bool NeedsReview { get; private set; }
        public bool PausedAfterHunt => Finished && run.Active && run.Stage == RunStage.Hunt && run.Hunt.IsPaused;
        public string? Failure { get; private set; }
        public bool OwnsSynthesis(uint itemId) => !Finished && run.Crafting && run.Crafter.SynthesisUnderWay
            && run.Crafter.Current?.Recipe.ItemId == itemId;
        public bool OwnsGather(uint itemId) => !Finished && run.Active && itemId != 0 && run.Gather.ClickedItem == itemId;
        public bool OwnsCatch(FishingGear kind) => !Finished && run.Active && run.Fish.OwnsCatch(kind);
        public bool OwnsPurchase(uint itemId) => !Finished && run.Active && itemId != 0 && run.Shopper.OrderedItem == itemId;
        private (uint Item, int Amount)? purchase;
        public (uint Item, int Amount)? TakePurchase()
        {
            var taken = purchase;
            purchase = null;
            return taken;
        }
        public IReadOnlyDictionary<uint, string> LeftOut => leftOut;
        public IReadOnlyCollection<uint> FailedFor => failedFor;
        public IReadOnlyCollection<uint> FailedItems => failedFor.Count > 0 ? run.FailedItems : [];
        public IReadOnlyCollection<uint> TryAgain => FailedItems.Intersect(GatherTargets.Results(run.Gather.TryAgain.Concat(run.Gather.Dropped), run.reduceFor)).ToArray();
        public IReadOnlyCollection<uint> Made => batch && plans.LogStock is { } stock ? stock.Completed : [];
        public IReadOnlyCollection<uint> ShortAfterCraft { get; private set; } = [];
        public WindowHandBack? WindowHandBack => run.WindowHandBack;
        public long? GilLeft => spending.Remaining(core.Config.Security.MaxGilPerRun);
        public int ScripSteps => run.ScripSteps;
        public uint CraftingRecipeId => !Finished && run.Active && run.Crafting ? run.Crafter.Current?.Recipe.RecipeId ?? 0 : 0;
        public string Status
        {
            get
            {
                if (Failure != null) return Failure;
                if (departure != null) return L("Leaving the gathering point");
                if (guard.Stopping && run.Active && run.Stage == RunStage.Hunt) return run.Hunt.Status;
                if (guard.CraftHandoffRequested && !Finished) return run.Crafter.Status;
                if (guard.Stopping && !Finished) return stoppingWithRod ? L("Reeling in") : run.Stage == RunStage.Retainers ? run.Retainers.Status : settlingPurchase ? L("Finishing at the shop") : L("Finishing the current craft");
                if (pendingStart) return L("Waiting to start the recipe");
                return run.Detail.Length > 0 ? run.Detail : run.Headline;
            }
        }

        public IEnumerable<string> Describe()
            => Finished ? [] : [.. run.Describe(), .. run.Gather.Describe().Select(l => "gatherer: " + l), .. run.Fish.Describe().Select(l => "fisher: " + l)];

        public StartingBags StartingBags { get; } = new();

        public void StartSession()
        {
            Cancel();
            StartingBags.Forget();
            run.logCraftPlace = null;
            spending.Reset(core.Config.Security.MaxGilPerRun);
            run.Shopper.ForgetTurnedAway();
            run.Books.ForgetTurnedAway();
        }

        public void Begin(RecipeInfo recipe, int minimumQuality = 0, bool strictPlace = false)
        {
            if (!Reset(isBatch: false, handBack: false, strictPlace)) return;
            if (batch) { StartBatch([recipe]); return; }
            plans.PrepareRecipe(recipe, minimumQuality);
            if (run.RecipeBlocks() is [var first, ..]) Failure = first.Reason;
            else Start();
        }

        public void Begin(IReadOnlyList<RecipeInfo> recipes, bool handBackForWindows, bool strictPlace, SpaceCraft? space = null)
        {
            if (!Reset(isBatch: true, handBackForWindows, strictPlace)) return;
            // Others of the batch may be ready to craft while a node that was given up can't be tried again yet.
            run.Gather.LeaveRatherThanRetry |= recipes.Count > 1;
            StartBatch(recipes, space);
        }

        private void StartBatch(IReadOnlyList<RecipeInfo> recipes, SpaceCraft? space = null)
        {
            if (Stock.ForRecipes(core.Config, StartingBags) is not { } stock)
            {
                Failure = L("Wait for your bags to finish loading.");
                NeedsReview = true;
                return;
            }
            Failure = ApplyBatch(PlanBlame.Settle(recipes, PrepareBatch(stock)));
            if (Failure != null) return;
            if (space != null)
            {
                var direct = recipes.Count == 1 ? stock.DirectCraft(plans.Plan, plans.ScripTasks.Count != 0) : null;
                if (!space.Check(direct, stock, Stock.Space(Stock.FreeSlots(), core.Config.Security.MinFreeSlots))) return;
                run.Crafter.CanStartForSpace = recipe =>
                {
                    var fresh = Stock.ForRecipes(core.Config, StartingBags);
                    var current = fresh?.DirectCraft(plans.Plan, plans.ScripTasks.Count != 0);
                    return space.Check(current?.RecipeId == recipe?.RecipeId ? recipe : null, fresh,
                        Stock.Space(Stock.FreeSlots(), core.Config.Security.MinFreeSlots));
                };
            }
            Start();
        }

        /// <param name="noScripRound">
        /// After an ordinary retainer visit the batch earns no more scrips: an exchange item it would still have to earn scrips for
        /// leaves out only the entries that need it.
        /// </param>
        private PlanBlame.Prepare PrepareBatch(RecipeStock stock, IReadOnlyDictionary<uint, int>? scripBags = null, bool noScripRound = false) => recipes =>
        {
            var name = recipes.Count == 1 ? plans.Catalog!.ItemName(recipes[0].ItemId) : L($"{recipes.Count} log entries");
            plans.PrepareRecipes(recipes, name, stock);
            var blocks = run.RecipeBlocks();
            if (noScripRound)
                foreach (var cost in plans.ScripCosts())
                    if (cost.Amount > plans.BuyNowAmount(cost.ItemId))
                    {
                        DebugLog.Write("crafter", $"after the retainer visit item {cost.ItemId} still needs scrips this batch no longer earns: its entries are left out");
                        blocks.Add((cost.ItemId, L($"{plans.Catalog!.ItemName(cost.ItemId)} needs scrips this batch can no longer earn.")));
                    }
            if (scripBags != null)
            {
                // Fewer entries can need fewer collectables. A partial delivery may now be enough.
                var missing = PlanBlame.MissingScripMaterials(plans.ScripPlan, plans.ScripTasks, stock, scripBags);
                foreach (var (item, ingredient) in PlanBlame.BlockedExchanges(plans.ScripCosts(), missing, plans.BuyNowAmount))
                    blocks.Add((item, L($"Still missing {plans.Catalog!.ItemName(ingredient)} for the scrip exchange.")));
            }
            return (plans.Plan, blocks);
        };

        private string? ApplyBatch(PlanBlame.Result settled)
        {
            foreach (var (id, why) in settled.LeftOut) leftOut[id] = why;
            kept = settled.Kept;
            return settled.Failure ?? (kept.Count == 0 ? L("None of these entries can be made.") : null);
        }

        // Stay in this batch to keep its original inventory setting, confirmed deliveries
        // and spending limits. A new batch could exclude the items that just arrived.
        public void AfterVisit(RecipeStock stock, string? failure)
        {
            if (Stock.InBags() is not { } bags)
            {
                // The bags are still loading after the delivery: keep this batch and its confirmed delivery, and look again on the
                // next ticks, for BagsLoadWait at most (a new batch would count the delivered items as starting stock).
                // A gap in the checks (a pause in between) starts the wait over.
                var now = DateTime.UtcNow;
                if (bagsWaitSince == null || now - bagsWaitLast > TimeSpan.FromSeconds(1)) bagsWaitSince = now;
                bagsWaitLast = now;
                if (now - bagsWaitSince < BagsLoadWait) return;
                bagsWaitSince = null;
                run.Stop(L("Wait for your bags to finish loading."), true, now: true);
                return;
            }
            bagsWaitSince = null;
            if (failure != null) run.Add(failure, true);
            PlanBlame.Result settled;
            if (run.scripVisit is { } visit)
            {
                var postVisitTotals = RetainerCache.Totals(core.Config);
                if (PlanBlame.MissingScripMaterials(visit.Round, plans.ScripTasks, stock, bags).Count == 0)
                {
                    stock.ReceiveScripDelivery(bags, visit.BeforeVisit, postVisitTotals);
                    run.StartLearning();
                    return;
                }
                // Compare each smaller round's promised supplies with the delivery before retiring the cache.
                run.scripPhase = false;
                settled = PlanBlame.Settle(kept, PrepareBatch(stock, bags));
                stock.ReceiveScripDelivery(bags, visit.BeforeVisit, postVisitTotals);
            }
            else settled = PlanBlame.AfterDelivery(kept, stock, bags, PrepareBatch(stock, noScripRound: true),
                failure == null ? null : id => L($"Still missing {plans.Catalog!.ItemName(id)}. {failure}"));
            if (ApplyBatch(settled) is { } problem) { run.Stop(problem, true, now: true); return; }
            if (run.scripVisit != null)
            {
                // The smaller round was selected against the pre-delivery plan.
                plans.Invalidate();
                plans.Tick();
            }
            run.scripPhase = run.scripVisit != null && plans.ScripTasks.Count > 0;
            if (run.scripPhase && run.ScripBuysNow() > 0) run.BeginBookStop();
            else if (!run.scripPhase && run.scripVisit != null) run.StartRetainers();
            else run.StartLearning();
        }

        /// <summary>How long a finished retainer visit waits for the bags to load before the batch stops.</summary>
        private static readonly TimeSpan BagsLoadWait = TimeSpan.FromSeconds(5);
        private DateTime? bagsWaitSince;
        private DateTime bagsWaitLast;

        private bool Reset(bool isBatch, bool handBack, bool strictPlace)
        {
            Cancel();
            purchase = null;
            batch = false;
            bagsWaitSince = null;
            Failure = null;
            NeedsReview = false;
            run.windDownNeedsReview = false;
            run.errandReview = null;
            run.scripVisit = null;
            stoppingWithRod = settlingPurchase = false;
            unsettled = null;
            guard = new RecipeProductionGuard();
            run.WindowHandBack = null;
            leftOut.Clear();
            kept = [];
            failedFor = [];
            ShortAfterCraft = [];
            if (core.Activities.Current != owner || !owner.Working)
            {
                Failure = L("The expedition is no longer running.");
                return false;
            }
            // The place is chosen once: a group that comes back for its node crafts where the others do.
            run.logCraftPlace = LogCraftPlace.ForBatch(strictPlace, core.Config.Places.List,
                () => PlaceChooser.SavedWaitPlace(core, run.placesFailed), run.logCraftPlace);
            batch = !LogCraftPlace.UseSingle(isBatch, run.logCraftPlace);
            run.HandBackForWindows = run.Gather.LeaveRatherThanRetry = handBack;
            if (run.logCraftPlace != null && run.LogDestination == null)
            {
                NeedsReview = true;
                Failure = CheckCraftPlace;
                return false;
            }
            return true;
        }

        private void Start()
        {
            run.startChecks.Invalidate();
            pendingStart = true;
            Finished = false;
            Tick();
        }

        public void Tick()
        {
            if (Finished) return;
            if (departure != null)
            {
                var action = Gatherer.LeaveNode(departure, DateTimeOffset.UtcNow);
                if (action == LeaveGathering.NeedsReview)
                {
                    Failure = GatheringDeparture.ManualClose;
                    NeedsReview = true;
                    Cancel();
                    return;
                }
                if (action != LeaveGathering.Done) return;
                departure = null;
                if (failedAtNode != null)
                {
                    Failure = failedAtNode;
                    Cancel();
                    return;
                }
            }
            var synthesis = run.Active && run.Crafting && run.Crafter.MustSettleFirst;
            var fishing = FishingUnderWay;
            var postDrop = run.Active && run.Stage == RunStage.Hunt && run.Hunt.ObserveDrops();
            var scene = Scene.Busy;
            if (batch && run.Active && run.Crafting) run.Crafter.ObserveEquipment(scene);
            if (scene && run.Active && run.Stage == RunStage.Gather) run.Gather.ObserveNode();
            if (postDrop && run.Hunt.CheckDeadline(scene ? CalmInterruption.Unobserved : null)) { HoldHuntFailure(); return; }
            // Only asked once a stop is pending: it scans the object table.
            var defending = guard.Stopping && run.Active && run.Stage == RunStage.Hunt && run.Hunt.Defending;
            var buying = guard.Stopping && run.Active && PurchaseUnderWay;
            settlingPurchase |= buying;
            var craftingBatch = batch && run.Active && run.Crafting;
            var finalRepair = run.Active && run.Crafting && run.Crafter.FinalRepairPending;
            var now = DateTime.UtcNow;
            var craft = craftingBatch || guard.CraftHandoffRequested ? run.Crafter.ObserveBatchScene(now, scene) : default;
            var decision = guard.Next(now, scene, synthesis, fishing, postDrop, defending,
                finalRepair: finalRepair,
                craftReleased: run.Crafter.IsPaused || run.Crafter.Finished,
                logbookCraft: craft, buying: buying);
            if (decision == ProductionAction.FinishHunt)
            {
                run.Hunt.RequestPause();
                run.Hunt.Tick();
                if (run.Hunt.Failure != null) { HoldHuntFailure(); return; }
                decision = guard.AfterHuntTick(run.Hunt.IsPaused);
            }
            else if (decision == ProductionAction.FinishFight)
            {
                // No pause request here: under one the hunter's fight limit pauses beside the attacker instead of failing.
                run.Hunt.Tick();
                if (run.Hunt.UnsafeToContinue) { HoldHuntFailure(); return; }
                decision = guard.AfterFightTick(run.Hunt.Defending, run.Hunt.PostDrop);
            }
            if (decision != ProductionAction.Run) run.logCraftPlace?.SkipReading();
            switch (decision)
            {
                case ProductionAction.Wait: return;
                case ProductionAction.YieldHunt:
                    Finished = true;
                    return;
                case ProductionAction.HuntTimedOut:
                    HoldHuntFailure();
                    return;
                case ProductionAction.FightTimedOut:
                    run.Hunt.GiveUpDefence();
                    HoldHuntFailure();
                    return;
                case ProductionAction.BuyingTimedOut:
                    Failure = StopShoppingRule.Unsettled;
                    NeedsReview = true;
                    Cancel();
                    return;
                case ProductionAction.CloseTimedOut:
                    DebugLog.Write("crafter", $"recipe production stopped ({decision}, step {craft.Step})");
                    Failure = craft.CloseTimeoutMessage;
                    NeedsReview = true;
                    Cancel();
                    return;
                case ProductionAction.StopTimedOut:
                case ProductionAction.SceneTimedOut:
                    Failure = synthesis ? L("Could not confirm the end of synthesis. Check your materials.")
                        : fishing ? L("Could not confirm that the fishing gear was put away. Check the rod before continuing.")
                        : L("The game stayed busy while preparing this recipe.");
                    NeedsReview = RecipeProductionGuard.ReviewTimeout(synthesis, fishing, craftingBatch, finalRepair);
                    DebugLog.Write("crafter", $"recipe production stopped ({decision}, synthesis {synthesis}, fishing {fishing})");
                    if (!NeedsReview && run.Active && run.Stage == RunStage.Gather && run.Gather.NodeClaimed)
                    {
                        // Nothing else starts beside a node that is still open: it is closed first.
                        failedAtNode = Failure;
                        Failure = null;
                        departure = run.Gather.StopAtNode(DateTimeOffset.UtcNow);
                        return;
                    }
                    Cancel();
                    return;
                case ProductionAction.Stop:
                    if (run.windDownNeedsReview || (stoppingWithRod && run.Fish.GearOut))
                    {
                        Failure = CheckFishingGear;
                        NeedsReview = true;
                    }
                    else if (!pendingStart && guard.CraftNeedsReview(run.Crafter.BatchStatus, batch))
                    {
                        Failure = run.Crafter.Failure;
                        NeedsReview = true;
                    }
                    else if (settlingPurchase && (unsettled ?? core.Recovery.Blocker) is { } unconfirmed)
                    {
                        Failure = unconfirmed;
                        NeedsReview = true;
                    }
                    DebugLog.Write("crafter", $"recipe production stopped ({decision}, pending start {pendingStart}, needs review {NeedsReview})");
                    Cancel();
                    return;
                case ProductionAction.FinishCraft:
                    run.Crafter.Tick();
                    return;
                case ProductionAction.ReelIn:
                    if (run.ReelingIn) run.TickFishWindDown(ownsTick: true);
                    else run.Fish.Tick();
                    return;
                case ProductionAction.FinishBuying:
                    if (VendorVisit is { } shopper)
                    {
                        shopper.RequestPause(beforeNextPurchase: true);
                        shopper.Tick();
                        if (shopper.NeedsReview) unsettled = shopper.Status;
                        return;
                    }
                    if (run.Stage == RunStage.Retainers)
                    {
                        run.Retainers.RequestPause();
                        run.Retainers.Tick();
                        return;
                    }
                    if (run.Stage == RunStage.TurnIn)
                    {
                        run.TurnIn.SettleOnly();
                        run.TurnIn.Tick();
                        if (run.TurnIn.Unsettled || run.TurnIn.NeedsReview) unsettled = run.TurnIn.Status;
                        return;
                    }
                    run.Books.SettleOnly();
                    run.Books.Tick();
                    if (run.Books.Unsettled || run.Books.NeedsReview) unsettled = run.Books.Status;
                    return;
            }
            if (pendingStart)
            {
                pendingStart = false;
                if (run.Crafter.CanStartForSpace?.Invoke(kept[0]) == false) { Finished = true; return; }
                Failure = run.TryStart();
                if (Failure != null) Finished = true;
                else CheckEnd();
                return;
            }
            if (!run.Active)
            {
                if (run.ReelingIn) run.TickFishWindDown();
                CheckEnd();
                return;
            }
            plans.Tick();
            // The appraiser checks each item after settling any submission already in flight.
            run.Tick(this);
            if (run.Stage == RunStage.Gather && run.Gather.NeedsReview)
            {
                Failure = GatheringDeparture.ManualClose;
                NeedsReview = true;
                Cancel();
                return;
            }
            CheckEnd();
        }

        /// <summary>The rod or a spearfishing window is out, or the click that opens a node is on its way: a stop puts it away first.</summary>
        private bool FishingUnderWay => run.ReelingIn || run.fishBegun && !run.Fish.IsPaused
            && (run.Fish.HandlingCatch && run.Fish.GearOut || run.Fish.SpearClaimed);

        /// <summary>The visit to a vendor that a stop has to let end first (the run's own shopper, or the fisher's on a trip for bait).</summary>
        private Shopper? VendorVisit => (run.Stage == RunStage.Vendors ? run.Shopper : run.fishBegun ? run.Fish.ActiveShopper : null) is { MustLeaveFirst: true } shopper
            ? shopper : null;

        /// <summary>A purchase, an exchange, a hand-in for scrips or a retainer's visit that a stop has to see settled first.</summary>
        private bool PurchaseUnderWay => VendorVisit != null || run.Stage == RunStage.Learn && run.buyingBooks && run.Books.MustSettleFirst
            || run.Stage == RunStage.TurnIn && run.TurnIn.MustSettleFirst || run.Stage == RunStage.Retainers && run.Retainers.MustSettleFirst;

        private void HoldHuntFailure()
        {
            Failure = run.Hunt.Failure ?? run.Hunt.UnconfirmedReason;
            NeedsReview = true;
            Cancel();
        }

        public void InterruptHuntCheck()
        {
            if (run.Active && run.Stage == RunStage.Hunt) run.Hunt.InterruptQuiet();
        }

        public void ResumeHuntCheck()
        {
            if (!PausedAfterHunt) return;
            guard = new RecipeProductionGuard();
            guard.RequestStop(DateTime.UtcNow, resumeAfterHunt: true);
            run.Hunt.Resume();
            Finished = false;
        }

        private void CheckEnd()
        {
            if (run.Active || run.ReelingIn) return;
            Finished = true;
            NeedsReview = run.Phase == RunPhase.Stopped && run.Stage == RunStage.Hunt && run.Hunt.UnsafeToContinue
                || guard.CraftNeedsReview(run.Crafter.BatchStatus, batch)
                || run.windDownNeedsReview || run.errandReview != null;
            if (run.errandReview != null) Failure = run.errandReview;
            else if (run.windDownNeedsReview) Failure = CheckFishingGear;
            else if (NeedsReview || run.Phase == RunPhase.Stopped && run.WindowHandBack == null)
            {
                Failure = run.Detail;
                if (batch && !NeedsReview)
                {
                    CheckFailedItems();
                    // The crafter failed on one recipe alone (an equipment piece nobody chose, no rotation): that entry is
                    // left out and the others are planned again, instead of trying every entry alone from the start.
                    if (failedFor.Count == 0 && !guard.Stopping && run.Crafter.Failure != null
                        && run.Crafter.FailedRecipe is var failedRecipe and not 0 && kept.Any(r => r.RecipeId == failedRecipe))
                        failedFor = [failedRecipe];
                }
            }
            else if (!batch) Failure = run.Crafter.History.FirstOrDefault(h => h.Skipped != null).Skipped;
            else
            {
                // A batch goes on past a recipe it couldn't make: that entry alone is left out.
                Failure = null;
                foreach (var (job, _, skipped) in run.Crafter.History)
                    if (skipped != null) leftOut.TryAdd(job.Recipe.RecipeId, skipped);
                if (kept.Count > 1 && run.Crafter.History.Any(h => h.Skipped != null) && Stock.InBags() is { } bags)
                    ShortAfterCraft = RecipeStock.ShortAfterCraft(run.Crafter.History.Select(h => (h.Job.Recipe, h.Done, h.Skipped != null)),
                        plans.LogStock?.Refresh(bags, afterRetainers: true) ?? bags);
            }
        }

        // A failed purchase or hunt only affects recipes that still need the missing item.
        private void CheckFailedItems()
        {
            if (run.FailedItems.Count == 0) return;
            if (run.scripPhase || plans.LogStock is not { } stock || Stock.InBags() is not { } bags)
            {
                failedFor = PlanBlame.RecipesNeeding(plans.Plan, kept, run.FailedItems);
                return;
            }
            var held = stock.Refresh(bags, afterRetainers: true);
            var catalog = plans.Catalog!;
            var options = plans.OptionsFor(catalog);
            failedFor = PlanBlame.StillShort(kept, run.FailedItems, run.Detail,
                recipes => Planner.CraftEachOnce(recipes, catalog, held, options, stock.Completed));
        }

        public void RequestStop(bool resumeAfterHunt = false, bool closeCraftingLog = false)
        {
            if (Finished || guard.Stopping) return;
            // A failed close can reach us before the next stage check. Keep its failure even if the crafter has finished.
            guard.RequestStop(DateTime.UtcNow, resumeAfterHunt,
                closeCraftingLog: closeCraftingLog && run.Active && run.Crafting && run.Crafter.Started,
                gathering: run.Active && run.Stage == RunStage.Gather && (run.worker == Worker.Land || run.Gather.NodeClaimed));
            if (run.Active)
            {
                run.CancelNodeTrip();
                if (guard.LeavingNode) departure ??= run.Gather.StopAtNode(DateTimeOffset.UtcNow, run.worker == Worker.Land);
                if (run.Stage == RunStage.ToPlace || run.placeBetween) run.Home.Cancel();
            }
            if (guard.CraftHandoffRequested && !run.Crafter.Finished)
                run.Crafter.RequestYield();
            else if (run.Active && run.Crafting && (run.Crafter.MustSettleFirst || run.Crafter.FinalRepairPending))
                run.Crafter.RequestPause(stopping: true);
            stoppingWithRod = FishingUnderWay;
            // A spearfishing node that is only just opening is left again: asked for a pause, the fisher would gig it to its end.
            if (stoppingWithRod && !run.ReelingIn)
            {
                if (run.Fish.HandlingCatch) run.Fish.RequestPause();
                else run.Fish.Pause();
            }
            Tick();
        }

        public void Cancel()
        {
            if (run.Active) run.Stop(now: true);
            else if (run.ReelingIn) run.StopFisher(now: true);
            if (run.errandReview != null)
            {
                Failure = run.errandReview;
                NeedsReview = true;
            }
            pendingStart = false;
            run.Crafter.CanStartForSpace = null;
            departure = null;
            failedAtNode = null;
            Finished = true;
        }

        public void Dispose()
        {
            Cancel();
            run.Dispose();
            plans.Dispose();
        }
    }
}
