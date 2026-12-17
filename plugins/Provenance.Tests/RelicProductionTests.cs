using System;
using System.Linq;
using Provenance.Core.Logic.Gathering;
using Provenance.Core.Logic.Inventory;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Production;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Relics.Logic;
using Xunit;

namespace Provenance.Tests;

public class RelicProductionTests
{
    private static readonly RelicSlot Tool = new(101, 1, RelicPlace.Equipped, 0, 0, Job: 16);
    private static readonly RelicSlot Spare = new(102, 1, RelicPlace.Chest, 3, 0, Job: 16);
    private static readonly RelicSlot Chip = new(201, 1, RelicPlace.Bag, 1, 0, Rating: 1000);
    private static readonly RelicStage Stage = new(5, 70339, 1045068, 101, 103, 635, [],
        [new(301, 10, [new(201, new(570, 1000, 0, 1, 2, 0))]), new(302, 5, [])]);

    private static RelicStock Stock(params RelicSlot[] slots) => new(true, [Tool, Spare, .. slots], new ItemReservations([]));

    [Fact]
    public void ShortfallUsesFreeExactStockAndRoundsUpAtTheWantedBand()
    {
        var stock = Stock(Chip, new(301, 4, RelicPlace.Bag, 1, 1), new(302, 3, RelicPlace.Bag, 1, 2),
            new(201, 9, RelicPlace.Bag, 1, 3), new(201, 1, RelicPlace.Bag, 1, 4, Rating: 569));
        stock.Reservations.Reserve("other", 301, false, 1, DateTime.UnixEpoch);
        stock.Reservations.Reserve("other", 302, true, 3, DateTime.UnixEpoch);
        stock.Reservations.Reserve(RelicExchange.Owner, 302, false, 2, DateTime.UnixEpoch);

        var plan = RelicPlan.From(16, Stage, stock, produce: true);
        Assert.True(plan.Ready);
        Assert.Equal([new ProductionItem(201, false, 3, 1000), new ProductionItem(302, false, 2)], plan.Production);
        Assert.Equal(569, plan.Low!.Rating);
        Assert.False(RelicPlan.From(16, Stage, stock).Ready);

        // The shop could take another activity's copy. Making more of that item cannot resolve the conflict.
        stock.Reservations.Reserve("other", 201, false, 1, DateTime.UnixEpoch, true);
        Assert.False(RelicPlan.From(16, Stage, stock, produce: true).Ready);
    }

    [Fact]
    public void GainingOneOfFiveEachPassStillStopsAfterTwoAcrossResume()
    {
        var run = new RelicRunState { Job = 16, Quest = Stage.Quest };
        Assert.True(run.TryPass([new(201, false, 5, 1000)]));
        Assert.True(run.TryPass([new(201, false, 4, 1000)]));
        var resumed = Newtonsoft.Json.JsonConvert.DeserializeObject<RelicRunState>(
            Newtonsoft.Json.JsonConvert.SerializeObject(run))!;
        Assert.False(resumed.TryPass([new(201, false, 3, 1000)]));
    }

    [Fact]
    public void FinishingOneTargetAndGainingOneOfFiveOnTheOtherDoesNotGrantAThirdPass()
    {
        var run = new RelicRunState { Job = 16, Quest = Stage.Quest };
        var b = new RelicSlot(302, 2, RelicPlace.Bag, 1, 1);
        var first = RelicPlan.From(16, Stage, Stock(b), run, produce: true).Production;
        Assert.Equal([new ProductionItem(201, false, 5, 1000), new ProductionItem(302, false, 3)], first);
        Assert.True(run.TryPass(first));

        var full = b with { Count = 5 };
        var second = RelicPlan.From(16, Stage, Stock(Chip, full), run, produce: true).Production;
        Assert.Equal(new ProductionItem(201, false, 4, 1000), Assert.Single(second));
        Assert.True(run.TryPass(second));
        var remaining = RelicPlan.From(16, Stage, Stock(Chip with { Count = 2 }, full), run, produce: true);
        Assert.False(run.TryPass(remaining.Production));
    }

    [Fact]
    public void SavedPassesWithAndWithoutCountsMergeIntoTheStageTotal()
    {
        var saved = new RelicRunState { Job = 16, Quest = Stage.Quest };
        Assert.True(saved.TryPass([new(201, false, 5, 1000)]));
        saved.ProductionPasses["201/False/5/1000,302/False/3/0"] = 1;
        saved.ProductionPasses["202/False/900"] = 1;
        Assert.False(saved.TryPass([new(302, false, 1), new(201, false, 3, 1000)]));
        Assert.False(saved.TryPass([new(302, false, 1)]));
        Assert.Equal(3, Assert.Single(saved.ProductionPasses).Value);
        Assert.True(new RelicRunState { Job = 17, Quest = Stage.Quest, ProductionPasses = saved.ProductionPasses }
            .TryPass([new(302, false, 1)]));
        Assert.True(new RelicRunState { Job = 16, Quest = Stage.Quest + 1, ProductionPasses = saved.ProductionPasses }
            .TryPass([new(302, false, 1)]));
    }

    [Fact]
    public void OneQualityRetryUsesOnlyTheSavedRetryBudget()
    {
        var run = new RelicRunState();
        ProductionItem[] targets = [new(201, false, 5, 1000)];
        Assert.True(run.TryPass(targets));
        Assert.True(run.TryPass(targets));
        var review = Stock(Chip with { Rating = 740 }, Chip with { Slot = 1, Rating = 760 }).LowCopies(Stage);
        Assert.True(run.Decide(review, accept: false, budget: 1, replace: Stage));
        Assert.Equal(0, run.RetriesLeft);
        Assert.All(review.Keys, low => Assert.True(run.Keeping(low)));
        var resumed = Newtonsoft.Json.JsonConvert.DeserializeObject<RelicRunState>(
            Newtonsoft.Json.JsonConvert.SerializeObject(run))!;
        Assert.True(resumed.TryPass(targets));
        Assert.Equal(2, Assert.Single(resumed.ProductionPasses).Value);
        Assert.False(resumed.Decide(review, accept: false, budget: 5, replace: Stage));
        Assert.False(resumed.TryPass(targets));
    }

    [Fact]
    public void RetryingOneTargetAfterTwoPassesProducesOnlyThatTarget()
    {
        var run = new RelicRunState { Job = 16, Quest = Stage.Quest };
        var both = RelicPlan.From(16, Stage, Stock(), run, produce: true).Production;
        Assert.True(run.TryPass(both));
        Assert.True(run.TryPass(both));

        var stock = Stock(Chip with { Rating = 580 });
        Assert.True(run.Decide(stock.LowCopies(Stage), accept: false, budget: 1, replace: Stage));
        var retry = RelicPlan.From(16, Stage, stock, run, produce: true);
        Assert.Equal(new ProductionItem(201, false, 5, 1000), Assert.Single(retry.Production));
        Assert.True(run.TryPass(retry.Production));
        Assert.False(run.TryPass(RelicPlan.From(16, Stage, stock, run, produce: true).Production));
    }

    [Fact]
    public void RetryingASurplusLowCopyDoesNotGrantAnotherPassForAnUnrelatedTarget()
    {
        var run = new RelicRunState();
        var stock = Stock(Chip with { Count = 5 }, Chip with { Rating = 580, Slot = 1 });
        var target = RelicPlan.From(16, Stage, stock, run, produce: true).Production;
        Assert.Equal(302u, Assert.Single(target).ItemId);
        Assert.True(run.TryPass(target));
        Assert.True(run.TryPass(target));
        Assert.True(run.Decide(stock.LowCopies(Stage), accept: false, budget: 1, replace: Stage));
        Assert.False(run.TryPass(RelicPlan.From(16, Stage, stock, run, produce: true).Production));
    }

    [Fact]
    public void TwoPassesPerStageEvenAfterResumeOrAnInterveningChange()
    {
        var run = new RelicRunState();
        ProductionItem[] first = [new(201, false, 3, 1000), new(302, false, 2)];
        Assert.True(run.TryPass(first));
        Assert.True(run.TryPass([new(201, false, 2, 1000)]));
        var resumed = new RelicRunState { ProductionPasses = run.ProductionPasses };
        Assert.False(resumed.TryPass(first.Reverse().ToArray()));
        Assert.False(resumed.TryPass(first));
        Assert.False(resumed.TryPass([]));
        var guard = new RelicGuard();
        guard.Enter(42, RelicGuard.ProductionLimit);
        guard.Pressed("equip", 50);
        Assert.True(guard.Expired(42 + RelicGuard.ProductionLimit));
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, true)]
    public void StageProductionRequiresBothSettingsAndAWorkablePreview(bool exchange, bool make, bool expected)
    {
        var enabled = RelicPlan.CanProduce(exchange, make);
        var plan = RelicPlan.From(16, Stage, Stock(), produce: enabled);
        var missing = Stage.Components[0].Missing(0, []);
        var status = new RelicStatus(new(Stage, false, [missing], 0, 0), [new RelicReason.Component(missing)]) { Plan = plan };
        Assert.Equal(expected, enabled);
        Assert.Equal(expected, status.CanStart);
        Assert.False((status with { ProductionProblems = ["A material needs an exchange."] }).CanStart);
        Assert.False((status with { Missing = [new RelicReason.StageQuest(Stage.Quest, 17)] }).CanStart);
        Assert.False((status with { Missing = [new RelicReason.StoryQuest(70338, false)] }).CanStart);
        Assert.False(RelicPlan.From(16, Stage, Stock() with { Slots = [Tool] }, produce: enabled).Ready);
    }

    [Fact]
    public void BarterAndCraftingReserveTheirCombinedNeedUpToFreeStock()
    {
        var stage = RelicTrack.Skysteel.Stage(16, 3, 101, 30291, 485,
            [new(30335, 1, [], Barter: new(1770303, 2, 31127, 10))]);
        var run = new RelicRunState { Materials = { [31127] = 15 } };
        var stock = Stock(new RelicSlot(31127, 30, RelicPlace.Bag, 1, 0));
        var plan = RelicPlan.From(16, stage, stock, run);
        Assert.True(plan.Ready, plan.Problem);
        Assert.Equal(10, plan.Barter!.Units);
        Assert.Equal(new RelicHold(31127, 25, false), Assert.Single(plan.Items));

        var limited = Stock(new RelicSlot(31127, 20, RelicPlace.Bag, 1, 0));
        Assert.Equal(new RelicHold(31127, 20, false), Assert.Single(RelicPlan.From(16, stage, limited, run).Items));

        var mixed = Stock(new(31127, 12, RelicPlace.Bag, 1, 0), new(31127, 8, RelicPlace.Bag, 1, 1, Hq: true));
        mixed.Reservations.Reserve("other", 31127, false, 1, DateTime.UnixEpoch);
        mixed.Reservations.Reserve("other", 31127, true, 5, DateTime.UnixEpoch);
        var holds = RelicPlan.From(16, stage, mixed, run).Items;
        Assert.Equal([new RelicHold(31127, 11, false), new RelicHold(31127, 3, false, Hq: true)], holds);
    }

    [Fact]
    public void StageStockOutlivesThePassButMaterialsDoNotSurviveAStop()
    {
        var stock = Stock(Chip, Chip with { Slot = 1, Rating = 200 }, new(302, 2, RelicPlace.Bag, 1, 2),
            new(400, 3, RelicPlace.Bag, 1, 3), new(400, 2, RelicPlace.Bag, 1, 4, Hq: true),
            new(2, 20, RelicPlace.Bag, 2001, 0));
        stock.Reservations.Reserve("other", 400, false, 1, DateTime.UnixEpoch);
        var run = new RelicRunState();
        run.HoldMaterials(new Plan(new()
        {
            [400] = new() { ItemId = 400, Needed = 4, Supply = Supply.Craft },
            [2] = new() { ItemId = 2, Needed = 9, Supply = Supply.Gather },
            [302] = new() { ItemId = 302, Needed = 3, IsTarget = true }
        }, [], []));
        run.Items = RelicPlan.From(16, Stage, stock, run, produce: true).Items;
        Assert.Contains(new RelicHold(201, 2, true), run.Items);
        Assert.Contains(new RelicHold(302, 2, false), run.Items);
        Assert.Contains(new RelicHold(400, 2, false), run.Items);
        Assert.Contains(new RelicHold(400, 2, false, Hq: true), run.Items);
        Assert.Contains(new RelicHold(2, 9, false), run.Items);
        foreach (var item in run.Items)
            stock.Reservations.Reserve(RelicExchange.Owner, item.Item, item.Hq, item.Count, DateTime.UnixEpoch, item.Collectable);
        var entries = run.Items.Select(i => new ItemReservation
            { ItemId = i.Item, Hq = i.Hq, Collectable = i.Collectable, Owner = RelicExchange.Owner }).ToList();
        Assert.All(entries, entry => Assert.True(run.StillNeeds(entry, Stage)));
        Assert.False(run.StillNeeds(new ItemReservation { ItemId = 302, Hq = true }, Stage));
        Assert.False(run.StillNeeds(new ItemReservation { ItemId = 400, Collectable = true }, Stage));
        var reloaded = Newtonsoft.Json.JsonConvert.DeserializeObject<RelicRunState>(
            Newtonsoft.Json.JsonConvert.SerializeObject(run))!;
        Assert.False(reloaded.StillNeeds(new ItemReservation { ItemId = 400 }, Stage));
        run.ReleaseMaterials(stock.Reservations);
        Assert.Empty(run.Materials);
        Assert.Equal(1, stock.Reservations.HeldAnyQuality(400));
        Assert.Equal(0, stock.Reservations.HeldAnyQuality(2));
        Assert.Equal(2, stock.Reservations.Held(302, false));
        Assert.Equal(2, stock.Reservations.HeldCollectables(201));
        Assert.All(entries, entry => Assert.Equal(entry.ItemId is 201 or 302, run.StillNeeds(entry, Stage)));
        Assert.DoesNotContain(RelicPlan.From(16, Stage, stock, run, produce: true).Items, h => h.Item is 400 or 2);
        run.Delivered = true;
        Assert.All(entries, entry => Assert.False(run.StillNeeds(entry, Stage)));
    }

    [Fact]
    public void TheRatingControlsBothTheCraftTargetAndTheCopiesCreditedOnAReplan()
    {
        var item = new ProductionItem(201, false, 3, 900);
        Assert.Equal(9000, item.CraftQuality);
        Assert.Equal(2, item.CountRated([0, 899, 900, 901]));
        Assert.Null(new ProductionItem(302, false, 5).CraftQuality);
    }

    [Fact]
    public void VendorCostBlocksStartAndQuestAcceptanceBeforeSpendingAPass()
    {
        var vendor = new PlanLine { ItemId = 400, Supply = Supply.Vendor, Needed = 5, FromStock = 2, VendorUnitPrice = 80 };
        var plan = new Plan(new() { [400] = vendor }, [], []);
        var status = new RelicStatus(new(Stage, false, [], 0, 0), [new RelicReason.StageQuest(Stage.Quest, null)])
            { Plan = RelicPlan.From(16, Stage, Stock(), produce: true) };
        var blocked = status.WithProduction(plan, [], 0, 0);
        Assert.False(blocked.CanStart);
        var why = Assert.Single(blocked.ProductionProblems);
        Assert.Contains("Gil for relic materials per run", why);
        Assert.Contains("240", why);
        Assert.DoesNotContain("Security", why);
        Assert.True(status.WithProduction(plan, [], 240, 0).CanStart);
        Assert.False(status.WithProduction(plan, [], 240, 0, spent: 1).CanStart);
        Assert.False(status.WithProduction(plan, [], 500, 239).CanStart);
        Assert.True(status.WithProduction(plan, [], 500, 250, spent: 10).CanStart);
        Assert.Equal(250, RelicRunState.Allowance(500, 250));
        Assert.Equal(0, RelicRunState.Allowance(0, 250));
    }

    [Fact]
    public void AllowanceStopInPassTwoLetsContinueRunThatPassAfterARaise()
    {
        var run = new RelicRunState { Job = 16, Quest = Stage.Quest, GilSpent = 70 };
        var status = new RelicStatus(new(Stage, false, [], 0, 0), [])
            { Plan = RelicPlan.From(16, Stage, Stock(), run, produce: true) };
        var estimate = new Plan(new()
            { [400] = new() { ItemId = 400, Supply = Supply.Vendor, Needed = 1, VendorUnitPrice = 30 } }, [], []);
        var targets = status.Plan.Production;
        Assert.True(run.TryPass(targets));
        Assert.True(status.WithProduction(estimate, [], 100, 0, run.GilSpent).CanStart);
        Assert.True(run.TryPass(targets));
        var reason = run.BlockPurchase(55, 100, 0);
        Assert.Contains("Gil for relic materials per run", reason);
        Assert.Contains("by 25 gil", reason);
        Assert.Contains("125 gil", reason);
        Assert.DoesNotContain("two attempts", reason);
        Assert.Equal(reason, run.BlockPurchase(55, 100, 0));

        var resumed = Newtonsoft.Json.JsonConvert.DeserializeObject<RelicRunState>(
            Newtonsoft.Json.JsonConvert.SerializeObject(run))!;
        Assert.Equal(70, resumed.GilSpent);
        Assert.True(status.WithProduction(estimate, [], 125, 0, resumed.GilSpent).CanStart);
        Assert.True(resumed.TryPass(targets));
        Assert.Null(resumed.BlockPurchase(55, 125, 0));
        Assert.False(resumed.TryPass(targets));
    }

    [Fact]
    public void ASecurityLimitStopKeepsThePassCountedAndNamesBothLimitsWhenBothAreShort()
    {
        var run = new RelicRunState { Job = 16, Quest = Stage.Quest, GilSpent = 70 };
        var targets = RelicPlan.From(16, Stage, Stock(), run, produce: true).Production;
        Assert.True(run.TryPass(targets));
        Assert.True(run.TryPass(targets));
        // Relics allows 500, Security only 100: the player's own cap stops it, so the pass stays used.
        var security = run.BlockPurchase(55, 500, 100);
        Assert.Contains("Security limit is lower", security);
        Assert.False(run.TryPass(targets));

        var both = RelicRunState.VendorProblem(2000, 1000, 1500);
        Assert.Contains("by 1,000 gil", both);
        Assert.Contains("Security limit to at least 2,000 gil", both);
    }

    [Fact]
    public void AllowanceStopRestoresOnlyTheApprovedRetryAfterTwoPasses()
    {
        var run = new RelicRunState { Job = 16, Quest = Stage.Quest };
        var stock = Stock(Chip with { Rating = 580 });
        var both = RelicPlan.From(16, Stage, Stock(), run, produce: true).Production;
        Assert.True(run.TryPass(both));
        Assert.True(run.TryPass(both));
        Assert.True(run.Decide(stock.LowCopies(Stage), accept: false, budget: 1, replace: Stage));
        Assert.True(run.TryPass(RelicPlan.From(16, Stage, stock, run, produce: true).Production));
        Assert.NotNull(run.BlockPurchase(55, 50, 0));

        var resumed = Newtonsoft.Json.JsonConvert.DeserializeObject<RelicRunState>(
            Newtonsoft.Json.JsonConvert.SerializeObject(run))!;
        var retry = RelicPlan.From(16, Stage, stock, resumed, produce: true).Production;
        Assert.Equal(201u, Assert.Single(retry).ItemId);
        Assert.Equal(0, resumed.RetriesLeft);
        Assert.True(resumed.TryPass(retry));
        Assert.Null(resumed.BlockPurchase(55, 55, 0));
        Assert.False(resumed.TryPass(both));
    }

    [Fact]
    public void GatherLogUsesTheRotationsActualBandAndTheRelicBandOncePerTarget()
    {
        var run = new RelicRunState();
        var window = new CollectableState { LowThreshold = 500, MidThreshold = 800, HighThreshold = 950 };
        Assert.Null(run.GatherBand(Stage, 302, window));
        Assert.Equal("gather item=201 aim=950 relic=1000", run.GatherBand(Stage, 201, window));
        Assert.Null(run.GatherBand(Stage, 201, window));
        Assert.Equal("gather item=201 aim=800 relic=1000",
            new RelicRunState().GatherBand(Stage, 201, window with { HighThreshold = 0 }));
    }

    [Fact]
    public void OnlyOutstandingFishIncludingIngredientsRequireTheFishingBlocker()
    {
        var fish = new PlanLine { ItemId = 400, Supply = Supply.Fish, Needed = 2, FromStock = 1 };
        var plan = new Plan(new() { [400] = fish }, [], []);
        var status = new RelicStatus(new(Stage, false, [], 0, 0), []);
        Assert.Equal(RunWork.None, status.ProductionWork);
        Assert.Equal(RunWork.Fishing, status.WithProduction(plan, [], 0, 0).ProductionWork);
        fish.FromStock = 2;
        Assert.Equal(RunWork.None, status.WithProduction(plan, [], 0, 0).ProductionWork);
        fish.Supply = Supply.Gather;
        fish.FromStock = 0;
        Assert.Equal(RunWork.None, status.WithProduction(plan, [], 0, 0).ProductionWork);
    }

    [Fact]
    public void VendorAllowanceFollowsTheLiveLimitsAcrossPassesAndResume()
    {
        var run = new RelicRunState();
        var vendor = new VendorSpending();
        run.BeginGilPass();
        vendor.Order(400, 0, 4, 100, DateTime.UnixEpoch);
        run.CountGil(vendor.Committed);
        Assert.Equal(600, run.GilLeft(1000, 0));
        Assert.Equal(1600, run.GilLeft(2000, 0));
        vendor.Read(4, DateTime.UnixEpoch.AddSeconds(1));
        run.CountGil(vendor.Committed);
        Assert.Equal(400, run.GilSpent);
        run = Newtonsoft.Json.JsonConvert.DeserializeObject<RelicRunState>(
            Newtonsoft.Json.JsonConvert.SerializeObject(run))!;
        Assert.Equal(400, run.GilSpent);
        run.BeginGilPass();
        vendor.Reset();
        vendor.Order(401, 0, 1, 25, DateTime.UnixEpoch);
        run.CountGil(vendor.Committed);
        Assert.Equal(425, run.GilSpent);
        Assert.Equal(1575, run.GilLeft(2000, 0));
        Assert.Equal(175, run.GilLeft(1000, 600));
        Assert.Equal(0, run.GilLeft(0, 600));
        Assert.Equal(1000, new RelicRunState().GilLeft(1000, 0));
    }

    [Fact]
    public void LowerPayoutReplansAndANewCopyAtTheSameRatingNeedsReviewAgain()
    {
        var low = Chip with { Rating = 570 };
        var stock = Stock(low, new(301, 7, RelicPlace.Bag, 1, 1), new(302, 5, RelicPlace.Bag, 1, 2));
        var run = new RelicRunState();
        var first = RelicPlan.From(16, Stage, stock, run, produce: true);
        Assert.True(run.Accept(first.Low!));
        var accepted = RelicPlan.From(16, Stage, stock, run, produce: true);
        Assert.Null(accepted.Low);
        Assert.Equal(1, Assert.Single(accepted.Production).Count);
        run.ReviewNewCopy(first.Low!);
        Assert.Equal(first.Low, RelicPlan.From(16, Stage, stock, run, produce: true).Low);
        Assert.True(run.Decide(stock.LowCopies(Stage), false, 1, Stage));
        var retry = RelicPlan.From(16, Stage, stock, run, produce: true);
        Assert.Null(retry.Low);
        Assert.Equal(2, Assert.Single(retry.Production).Count);
        Assert.False(run.Approved(first.Low!));
        Assert.False(run.Decide(stock.LowCopies(Stage), false, 10, Stage));
    }

    [Fact]
    public void SharedFishingQuotaPlansOnlyTheRemainingUnitsAcrossBothSpecies()
    {
        var stage = Stage with { Components = [new(41304, 170,
            [new(41300, new(9, 21, 0, 1, 2, 0)), new(41301, new(384, 902, 0, 3, 4, 0))])] };
        var stock = Stock(Chip with { Item = 41300, Rating = 21 }, Chip with { Item = 41301, Rating = 902, Slot = 1 });
        var plan = RelicPlan.From(16, stage, stock, produce: true);
        Assert.Equal(new ProductionItem(41301, false, 41, 902), Assert.Single(plan.Production));
    }

    [Fact]
    public void ProductionChecksTheToolAfterEveryClassChangeAndBoundsAnUnconfirmedEquip()
    {
        var tool = new RelicProductionTool();
        Assert.Equal(ToolAction.Equip, tool.Check(10, true, false));
        tool.Pressed();
        Assert.Equal(ToolAction.Wait, tool.Check(20, true, false));
        Assert.Equal(ToolAction.Work, tool.Check(30, true, true));
        Assert.Equal(ToolAction.Work, tool.Check(40, false, false));
        Assert.Equal(ToolAction.Equip, tool.Check(50, true, false));
        tool.Pressed();
        Assert.Equal(ToolAction.Stop, tool.Check(10050, true, false));
    }

    [Fact]
    public void RetryNeverLetsTheShopUseAnUnapprovedPayingCopyInASharedPool()
    {
        var stage = Stage with { Components = [new(301, 5,
            [new(201, new(570, 1000, 0, 1, 2, 0)), new(202, new(570, 1000, 0, 2, 3, 0))])] };
        var stock = Stock(Chip, Chip with { Slot = 1, Rating = 570 }, Chip with { Item = 202, Slot = 2 });
        var run = new RelicRunState();
        var low = RelicPlan.From(16, stage, stock, run, produce: true).Low!;
        Assert.True(run.Decide(stock.LowCopies(stage), false, 1, stage));
        var after = RelicPlan.From(16, stage, stock, run, produce: true);
        Assert.Empty(after.Production);
        Assert.Equal(low, after.Low);
        Assert.True(run.Accept(low));
        Assert.Null(RelicPlan.From(16, stage, stock, run, produce: true).Low);
    }

    [Fact]
    public void ThreeLowFishFinishOnePassAndGetOneDecision()
    {
        var stage = Stage with { Components = [new(301, 6, [new(201, new(570, 1000, 0, 1, 2, 0))])] };
        var run = new RelicRunState();
        var target = Assert.Single(RelicPlan.From(16, stage, Stock(), run, produce: true).Production);
        Assert.True(run.TryPass([target]));
        Assert.Null(run.ObserveCopies(Stock(), stage));
        var fish = new[] { Chip with { Rating = 571 }, Chip with { Rating = 672, Slot = 1 }, Chip with { Rating = 672, Slot = 2 } };
        for (var n = 1; n <= fish.Length; n++)
            Assert.Null(run.ObserveCopies(Stock(fish[..n]), stage, producing: true));

        var ratings = fish.Select(f => f.Rating!.Value).ToArray();
        Assert.Equal(0, target.CountRated(ratings));
        Assert.Equal(3, target.CountRated(ratings, reviewAfterPass: true));
        var review = run.ObserveCopies(Stock(fish), stage)!;
        Assert.Equal(3, review.Values.Sum());
        Assert.Equal(2, review.Count);
        Assert.Null(run.ObserveCopies(Stock(fish), stage));
        Assert.True(run.Decide(review, accept: true, budget: 0, replace: stage));
        var next = RelicPlan.From(16, stage, Stock(fish), run, produce: true);
        Assert.Null(next.Low);
        Assert.Equal(2, Assert.Single(next.Production).Count);
    }

    [Fact]
    public void InterruptedPassKeepsEarlierAndLastCopiesForOneDecisionInTheSameSession()
    {
        var run = new RelicRunState();
        run.RecordPassCopies(Stock(), Stage);
        var first = Chip with { Rating = 610 };
        Assert.Null(run.ObserveCopies(Stock(first), Stage, producing: true));

        var last = Stock(first, Chip with { Slot = 1, Rating = 720 }, Chip with { Slot = 2, Rating = 720 });
        run.RecordPassCopies(last, Stage);
        var review = run.ObserveCopies(last, Stage);
        Assert.NotNull(review);
        Assert.Equal(1, review.Single(p => p.Key.Rating == 610).Value);
        Assert.Equal(2, review.Single(p => p.Key.Rating == 720).Value);
        Assert.True(run.Decide(review, accept: true, budget: 0, replace: Stage));
        Assert.Null(run.ObserveCopies(last, Stage));
    }

    [Fact]
    public void InterruptedUnpaidCopiesStayTogetherWhenProductionIsSwitchedOff()
    {
        var run = new RelicRunState();
        run.RecordPassCopies(Stock(), Stage);
        var last = Stock(Chip with { Rating = 200 }, Chip with { Slot = 1, Rating = 300 });
        run.RecordPassCopies(last, Stage);

        var review = run.ObserveCopies(last, Stage);
        var plan = RelicPlan.From(16, Stage, last, run, produce: false);
        Assert.NotNull(plan.Unpaid);
        var decision = plan.Unpaid.Batch(review);
        Assert.Equal([200, 300], decision.Keys.Select(low => low.Rating).Order());
        Assert.False(run.Decide(decision, accept: true, budget: 0, replace: null));
    }

    [Fact]
    public void InterruptedQualityReviewRestoresOneBatchWithoutApprovedOrRemovedCopies()
    {
        var saved = new RelicRunState();
        var approved = Chip with { Rating = 580 };
        var first = Stock(approved);
        Assert.True(saved.Accept(Assert.Single(first.LowCopies(Stage)).Key));
        Assert.Null(saved.ObserveCopies(first, Stage));
        var a = Chip with { Slot = 1, Rating = 600 };
        var b = Chip with { Slot = 2, Rating = 700 };
        var c = Chip with { Slot = 3, Rating = 800 };
        Assert.Equal(3, saved.ObserveCopies(Stock(approved, a, b, c), Stage)!.Count);
        var resumed = Newtonsoft.Json.JsonConvert.DeserializeObject<RelicRunState>(
            Newtonsoft.Json.JsonConvert.SerializeObject(saved))!;
        var stock = Stock(approved, a, b);
        var review = resumed.ObserveCopies(stock, Stage, resuming: true)!;
        Assert.Equal([600, 700], review.Keys.Select(l => l.Rating).Order());
        Assert.True(resumed.Decide(review, false, 2, Stage));
        Assert.Equal(1, resumed.RetriesLeft);
        Assert.Null(resumed.ObserveCopies(stock, Stage, resuming: true));
    }

    [Fact]
    public void MixedBatchAcceptsOnlyPayingCopiesAndKeepsTheRest()
    {
        var run = new RelicRunState();
        var fish = Stock(Chip with { Rating = 200 }, Chip with { Rating = 700, Slot = 1 },
            Chip with { Rating = 750, Slot = 2 });
        var review = fish.LowCopies(Stage);
        Assert.False(run.Decide(Stock(Chip with { Rating = 200 }).LowCopies(Stage), true, 0, Stage));
        Assert.True(run.Decide(review, true, 0, Stage));
        Assert.All(review.Keys, low =>
        {
            Assert.Equal(low.CanAccept, run.Approved(low));
            Assert.Equal(!low.CanAccept, run.Keeping(low));
        });
        Assert.Null(run.RetriesLeft);
        var plan = RelicPlan.From(16, Stage, fish, run, produce: true);
        Assert.Null(plan.Low);
        Assert.Equal(4, plan.Production.Single(i => i.ItemId == 201).Count);
    }

    [Fact]
    public void ANewLowCopyIsDetectedByRatingEvenIfAnotherCopyLeft()
    {
        var before = Stock(Chip, Chip with { Slot = 1, Rating = 570 });
        var after = Stock(Chip with { Rating = 570 }, Chip with { Slot = 1, Rating = 570 });
        var seen = before.LowCopies(Stage);
        var low = Assert.Single(seen);
        Assert.Equal(570, low.Key.Rating);
        Assert.Equal(1, low.Value);
        Assert.Equal(2, after.LowCopies(Stage)[low.Key]);
        Assert.Empty(Stock(Chip, Chip with { Slot = 1, Rating = null }).LowCopies(Stage));
    }

    [Fact]
    public void ADeclinedOrderFreesItsPriceAndTravelNeverUsesTheAllowance()
    {
        var run = new RelicRunState();
        var vendor = new VendorSpending();
        run.BeginGilPass();
        vendor.Order(400, 0, 5, 100, DateTime.UnixEpoch);
        run.CountGil(vendor.Committed);
        Assert.Contains("Gil for relic materials per run", RelicRunState.VendorProblem(run.GilSpent, 0, 900));
        Assert.Null(RelicRunState.VendorProblem(run.GilSpent, 500, 900));
        vendor.Cancel(declined: true);
        run.CountGil(vendor.Committed);
        Assert.Equal(0, run.GilSpent);
        Assert.Equal(900, run.GilLeft(900, 0));
        vendor.Order(400, 0, 5, 100, DateTime.UnixEpoch);
        vendor.Cancel(declined: false);
        run.CountGil(vendor.Committed);
        Assert.Equal(400, run.GilLeft(900, 0));
    }

    [Fact]
    public void ANewLowCopyWhileStoppedDoesNotInheritAnEarlierDecision()
    {
        var first = Chip with { Rating = 570 };
        var before = Stock(first);
        var run = new RelicRunState();
        var low = RelicPlan.From(16, Stage, before, run, produce: true).Low!;
        Assert.True(run.Accept(low));
        Assert.Null(run.ObserveCopies(before, Stage));
        var resumed = Newtonsoft.Json.JsonConvert.DeserializeObject<RelicRunState>(
            Newtonsoft.Json.JsonConvert.SerializeObject(run))!;
        Assert.True(resumed.Approved(low));
        var after = Stock(first, first with { Slot = 1 });
        Assert.Equal(low, Assert.Single(resumed.ObserveCopies(after, Stage)!).Key);
        Assert.False(resumed.Approved(low));
        Assert.Null(resumed.ObserveCopies(after, Stage));
    }

    [Fact]
    public void ReservationsStopAtTheStageQuantityEvenWithSurplusCopies()
    {
        var stock = Stock(new(302, 7, RelicPlace.Bag, 1, 0), new(2, 20, RelicPlace.Bag, 2001, 0),
            new(301, 3, RelicPlace.Bag, 1, 1), Chip with { Count = 12 });
        stock.Reservations.Reserve("other", 2, false, 14, DateTime.UnixEpoch);
        var run = new RelicRunState { Materials = { [2] = 9 } };
        var plan = RelicPlan.From(16, Stage, stock, run, produce: true);
        Assert.Contains(new RelicHold(302, 5, false), plan.Items);
        Assert.Contains(new RelicHold(201, 4, true), plan.Items);
        Assert.Contains(new RelicHold(301, 3, false), plan.Items);
        Assert.Contains(new RelicHold(2, 6, false), plan.Items);
        var full = Stock(new(301, 15, RelicPlace.Bag, 1, 1), Chip with { Count = 12 });
        Assert.Equal(new RelicHold(301, 10, false), Assert.Single(RelicPlan.From(16, Stage, full, run, produce: true).Items));
    }

    [Fact]
    public void CarpenterNeedsTwentyChairsAndAUsablePredecessorToMakeThem()
    {
        var stage = new RelicStage(1, 70267, 1045068, 38715, 38726, 590, [],
            [new(38772, 60, [new(38756, new(540, 900, 0, 1, 3, 0))])]);
        var tool = Tool with { Item = 38715, Job = 8 };
        var spare = Spare with { Job = 8 };
        var stock = Stock() with { Slots = [tool, spare] };
        var plan = RelicPlan.From(8, stage, stock, produce: true);
        Assert.True(plan.Ready);
        Assert.Equal(new ProductionItem(38756, false, 20, 900), Assert.Single(plan.Production));
        var broken = stock with { Slots = [tool with { Usable = false }, spare] };
        Assert.False(RelicPlan.From(8, stage, broken, produce: true).Ready);
    }

    [Fact]
    public void ChangingClassDuringAnUnconfirmedEquipStopsBeforeAnyWork()
    {
        var tool = new RelicProductionTool();
        Assert.Equal(ToolAction.Equip, tool.Check(10, true, false));
        tool.Pressed();
        Assert.Equal(ToolAction.Stop, tool.Check(20, false, false));
    }

    [Fact]
    public void RepeatedStopRequestsCanOnlyShortenTheProductionDeadline()
    {
        var guard = new RelicGuard();
        guard.Enter(0, RelicGuard.ProductionLimit);
        guard.FinishAction(100);
        guard.FinishAction(200);
        Assert.False(guard.Expired(101));
        Assert.True(guard.Expired(120100));
        guard.Enter(0, 1000);
        guard.FinishAction(100);
        Assert.True(guard.Expired(1000));
    }
}
