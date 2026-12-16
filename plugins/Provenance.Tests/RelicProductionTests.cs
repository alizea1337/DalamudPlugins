using System;
using System.Linq;
using Provenance.Core.Logic.Inventory;
using Provenance.Core.Logic.Production;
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
    public void TwoPassesPerShortfallEvenAfterResumeOrAnInterveningChange()
    {
        var run = new RelicRunState();
        ProductionItem[] first = [new(201, false, 3, 1000), new(302, false, 2)];
        Assert.True(run.TryPass(first));
        Assert.True(run.TryPass([new(201, false, 2, 1000)]));
        var resumed = new RelicRunState { ProductionPasses = run.ProductionPasses };
        Assert.True(resumed.TryPass(first.Reverse().ToArray()));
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
    public void ReservedStageStockIncludesNewLowCopiesAndIntermediatesUntilDelivery()
    {
        var stock = Stock(Chip, Chip with { Slot = 1, Rating = 200 }, new(302, 2, RelicPlace.Bag, 1, 2),
            new(400, 3, RelicPlace.Bag, 1, 3), new(400, 2, RelicPlace.Bag, 1, 4, Hq: true));
        stock.Reservations.Reserve("other", 400, false, 1, DateTime.UnixEpoch);
        var run = new RelicRunState { Materials = { [400] = 4 } };
        run.Items = RelicPlan.From(16, Stage, stock, run, produce: true).Items;
        Assert.Contains(new RelicHold(201, 2, true), run.Items);
        Assert.Contains(new RelicHold(302, 2, false), run.Items);
        Assert.Contains(new RelicHold(400, 2, false), run.Items);
        Assert.Contains(new RelicHold(400, 2, false, Hq: true), run.Items);
        var entries = run.Items.Select(i => new ItemReservation
            { ItemId = i.Item, Hq = i.Hq, Collectable = i.Collectable, Owner = RelicExchange.Owner }).ToList();
        Assert.All(entries, entry => Assert.True(run.StillNeeds(entry, Stage)));
        Assert.False(run.StillNeeds(new ItemReservation { ItemId = 302, Hq = true }, Stage));
        Assert.False(run.StillNeeds(new ItemReservation { ItemId = 400, Collectable = true }, Stage));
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
    public void VendorAllowanceIncludesPendingOrdersAndSurvivesASecondPass()
    {
        var run = new RelicRunState { GilLimit = 1000 };
        run.BeginGilPass(5000);
        run.CountGil(5000, 400);
        Assert.Equal(600, run.GilLeft(2000, 0));
        run.CountGil(4600, 400);
        run.CountGil(4800, 400);
        Assert.Equal(400, run.GilSpent);
        run.CountGil(4500, 400);
        run.BeginGilPass(4500);
        run.CountGil(4475, 25);
        Assert.Equal(525, run.GilSpent);
        Assert.Equal(475, run.GilLeft(2000, 0));
        Assert.Equal(75, run.GilLeft(1000, 600));
        Assert.Equal(0, run.GilLeft(0, 600));
        Assert.Equal(0, new RelicRunState().GilLeft(1000, 0));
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
        Assert.True(run.Retry(1, first.Low, replace: true));
        var retry = RelicPlan.From(16, Stage, stock, run, produce: true);
        Assert.Null(retry.Low);
        Assert.Equal(2, Assert.Single(retry.Production).Count);
        Assert.False(run.Approved(first.Low!));
        Assert.False(run.Retry(10, first.Low, replace: true));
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
        Assert.True(run.Retry(1, low, replace: true));
        var after = RelicPlan.From(16, stage, stock, run, produce: true);
        Assert.Empty(after.Production);
        Assert.Equal(low, after.Low);
        Assert.True(run.Accept(low));
        Assert.Null(RelicPlan.From(16, stage, stock, run, produce: true).Low);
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
    public void ADeclinedOrderFreesItsPriceButNeverRefundsAnObservedDebit()
    {
        var run = new RelicRunState { GilLimit = 900 };
        run.BeginGilPass(5000);
        run.CountGil(4980, 0);
        run.CountGil(4980, 500);
        Assert.True(run.OverLimit(0, 900));
        Assert.False(run.OverLimit(500, 900));
        run.CountGil(4980, 0);
        Assert.Equal(20, run.GilSpent);
        run.CountGil(4999, 0);
        Assert.Equal(880, run.GilLeft(900, 0));
        run.CountGil(4999, 500);
        run.EndGilPass(4999);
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
        Assert.Equal(low, resumed.ObserveCopies(after, Stage));
        Assert.False(resumed.Approved(low));
        Assert.Null(resumed.ObserveCopies(after, Stage));
    }

    [Fact]
    public void SurplusGatheredItemsAndCrystalsStayHeldInExactQuality()
    {
        var stock = Stock(new(302, 7, RelicPlace.Bag, 1, 0), new(2, 20, RelicPlace.Bag, 2001, 0));
        stock.Reservations.Reserve("other", 2, false, 14, DateTime.UnixEpoch);
        var run = new RelicRunState { Materials = { [2] = 9 } };
        var plan = RelicPlan.From(16, Stage, stock, run, produce: true);
        Assert.Contains(new RelicHold(302, 7, false), plan.Items);
        Assert.Contains(new RelicHold(2, 6, false), plan.Items);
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
