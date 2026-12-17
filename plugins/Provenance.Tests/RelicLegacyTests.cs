using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Provenance.Core.Logic.Inventory;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Relics.Logic;
using Xunit;

namespace Provenance.Tests;

public class RelicLegacyTests
{
    // tool-shops.csv, recipes.csv, tool-recovery.csv and master-viii.csv
    private static readonly RelicShopRow Saw = new(1769554, 0, 2, 8436, [new(2327, 1), new(8155, 1), new(8032, 1)]);
    private static readonly RelicShopRow Lucis = new(1769555, 0, 2, 10132, [new(8436, 1), new(10100, 5, 1), new(10124, 5)]);
    private static readonly RelicShopRow Pick = new(1769521, 0, 2, 8444, [new(2532, 1), new(8155, 1), new(8040, 1)]);
    private static readonly RelicShopRow Mammon = new(1769551, 0, 2, 10140, [new(8444, 1), new(10108, 1), new(10124, 5)]);
    private static readonly RelicShopRow Mining = new(1769521, 3, 2, 8040, [new(8030, 30), new(8150, 2)]);
    private static readonly RelicShopRow Mastery = new(1769551, 3, 2, 10108, [new(8030, 30), new(10120, 15)]);
    private static readonly RelicRecipeRow Plywood = new(30417, 0, 0, 1, false, [new(7612, 1), new(8150, 2)]);
    private static readonly RelicRecipeRow Orb = new(30925, 0, 0, 1, false, [new(10112, 3), new(7596, 1), new(7590, 1)]);
    private static readonly RelicShopRow Final = new(1770333, 0, 2, 33154, [new(33210, 60)]);
    private static readonly RelicCollectable[] Parts =
    [
        new(36311, new(1200, 1420, 0, 1, 2, 0), Recipe: new(34603, true, [new(33186, 1)], null), Shop: 3866630),
        new(36319, new(1230, 1480, 0, 1, 2, 0), Recipe: new(34611, true, [new(33194, 2)], null), Shop: 3866630),
        new(36327, new(1330, 1610, 0, 1, 2, 0), Recipe: new(34619, true, [new(33202, 2)], null), Shop: 3866630),
    ];
    private static RelicStage Resplendent => LegacyRows.Resplendent(new(33154, 9, 500), Final, 72,
        [new(33194, 0, [Parts[0]]), new(33202, 0, [Parts[1]]), new(33210, 60, [Parts[2]])]);
    private static RelicStage Supra => LegacyRows.Lucis(new(8436, 9, 75), Saw, 66075, Plywood);
    private static RelicStage Crafter => LegacyRows.Lucis(new(10132, 9, 90), Lucis, 66075, Orb);
    private static RelicStage Miner => LegacyRows.Lucis(new(8444, 17, 75), Pick, 66182, seal: Mining);

    [Fact]
    public void TalanUsesTheClassQuestAndSeparateCraftAndGatherShops()
    {
        Assert.Equal(new uint[] { 66075, 66959 }, Supra.StoryGates);
        Assert.Equal(2327u, Supra.Previous);
        Assert.Equal(8436u, Crafter.Previous);
        Assert.Equal(30417u, Supra.Components[1].Recipe!.Id);
        Assert.False(Supra.Components[1].Hq);
        Assert.Equal(30925u, Crafter.Components[0].Recipe!.Id);
        Assert.True(Crafter.Components[0].Hq);
        Assert.Equal(5, Crafter.Components[0].Quantity);
        var last = LegacyRows.Lucis(new(10140, 17, 90), Mammon, 66182, seal: Mastery);
        Assert.Equal(2532u, Miner.Previous);
        Assert.Equal(8444u, last.Previous);
        Assert.Equal(10120u, last.Components[0].Barter!.Extra!.Value.Item);
        Assert.Equal(2u, Miner.Components[1].Barter!.Extra!.Value.Count);
        Assert.Throws<InvalidDataException>(() => LegacyRows.Lucis(new(8444, 17, 75), Pick, 66182, seal: Mastery));
        Assert.Throws<InvalidDataException>(() => LegacyRows.Lucis(new(8436, 9, 75), Saw with { Index = 1 }, 66075, Plywood));
    }

    [Fact]
    public void LimbethHasThreeMatchingExpertConversionsAndNoPredecessor()
    {
        Assert.Equal(0u, Resplendent.Previous);
        Assert.Equal(69139u, Assert.Single(Resplendent.StoryGates));
        Assert.Equal(new uint[] { 34603, 34611, 34619 }, Resplendent.Conversions.Select(c => c.CraftingRecipe!.Id));
        Assert.Equal(60, Assert.Single(Resplendent.Components).Quantity);
        Assert.Throws<InvalidDataException>(() => LegacyRows.Resplendent(new(33154, 9, 500), Final, 72,
            [Resplendent.Conversions[0] with { Sources = [Parts[0] with { Shop = 3866629 }] }, .. Resplendent.Conversions.Skip(1)]));
        Assert.Equal(-1, RelicExchange.MenuEntry(["Obsolete Resplendent Materials Exchange"], "Resplendent Materials Exchange"));
        Assert.Equal(1, RelicExchange.MenuEntry(["Obsolete Resplendent Materials Exchange", "Resplendent Materials Exchange"], "Resplendent Materials Exchange"));
    }

    private static RelicStock Stock(params RelicSlot[] items) => new(true, items, new ItemReservations([]));
    private static RelicSlot Bag(uint item, int count = 1, bool hq = false, int? rating = null) =>
        new(item, count, RelicPlace.Bag, 1, (int)item, Hq: hq, Rating: rating);
    private static RelicSlot Worn(uint job) => new(500, 1, RelicPlace.Equipped, 0, 0, Job: job);
    private static RelicSlot Tool(uint item, uint job) => new(item, 1, RelicPlace.Chest, 0, 1, Job: job);

    [Fact]
    public void MiningSealNeedsBothInputsAndExactReceiptWithoutAnAcceptedQuest()
    {
        var before = Stock(Worn(16), Tool(2532, 16), Bag(8155), Bag(8030, 30), Bag(8150, 2));
        var batch = RelicPlan.From(16, Miner, before).Barter!;
        var swap = RelicSwap.Components(batch);
        Assert.True(swap.Matches(3, 8040, 1, [new(8030, 30), new(8150, 2)]));
        Assert.False(swap.Matches(3, 8040, 1, [new(8030, 30)]));
        var receipt = RelicPending.Barter(before, batch);
        Assert.Equal(Receipt.Wait, receipt.Check(Miner, Stock(Bag(8040), Bag(8150, 2)), 16, null));
        Assert.Equal(Receipt.Confirmed, receipt.Check(Miner, Stock(Bag(8040)), 16, null));
        Assert.False(RelicPlan.From(16, Miner, Stock(Worn(16), Tool(2532, 16), Bag(8155), Bag(8030, 30))).Ready);
    }

    [Fact]
    public void LucisRequiresTheSpareAndConsumesTheHqStackAndMoonstones()
    {
        var stock = Stock(Worn(8), Tool(8436, 8), Bag(10100, 5, true), Bag(10124, 6));
        Assert.True(stock.CanDeliver(8, Crafter, 500));
        Assert.False(stock.CanDeliver(8, Crafter, 8436));
        var receipt = RelicPending.Delivery(Crafter, stock);
        Assert.Equal(Receipt.Wait, receipt.Check(Crafter, Stock(Tool(10132, 8), Bag(10124, 2)), 8, null));
        Assert.Equal(Receipt.Wait, receipt.Check(Crafter, Stock(Tool(10132, 8), Tool(8436, 8), Bag(10124)), 8, null));
        Assert.Equal(Receipt.Confirmed, receipt.Check(Crafter, Stock(Tool(10132, 8), Bag(10124)), 8, null));
    }

    [Fact]
    public void LimbethReplansFromMeasuredReturnsAndNeverTakesTheEquippedTool()
    {
        var stage = Resplendent;
        var work = ResplendentWork.Plan(stage, new Dictionary<uint, int> { [33210] = 17, [33202] = 5 }, []);
        Assert.Equal(20, work.MaterialA);
        Assert.Equal(62, work.Crafts); // 22 C + 20 B + 20 A
        var waiting = Stock(Worn(8), Bag(36311, rating: 1420), Bag(36327, rating: 1610));
        Assert.Equal(33210u, RelicPlan.From(8, stage, waiting, produce: true).Trade!.Component);
        var pending = RelicPending.Conversion(waiting, 36311, 33194);
        Assert.Equal(Receipt.Wait, pending.Check(stage, Stock(Bag(33194, 1)), 8, null));
        Assert.Equal(Receipt.Confirmed, pending.Check(stage, Stock(Bag(33194, 2)), 8, null));
        var ready = Stock(Worn(8), Bag(33210, 61));
        Assert.True(RelicPlan.From(8, stage, ready).Ready);
        Assert.True(ready.CanDeliver(8, stage, 0));
        Assert.True(RelicSwap.Upgrade(stage).Matches(0, 33154, 1, [new(33210, 60)]));
        var receipt = RelicPending.Delivery(stage, ready);
        Assert.Equal(Receipt.Wait, receipt.Check(stage, Stock(Worn(8), Tool(33154, 8)), 8, null));
        Assert.Equal(Receipt.Confirmed, receipt.Check(stage, Stock(Worn(8), Tool(33154, 8), Bag(33210)), 8, null));
    }

    private static readonly RelicPurchase Base = new(2327, 262445, 1, 1000, 66075) { Row = 10 };
    private static readonly RelicPurchase Reclaim = new(10132, 262445, 1, 1000, 66075) { Row = 22, Achievement = 1078 };
    private static readonly RelicPurchase A = new(33186, 1770487, 33913, 25, 0) { Row = 1 };
    private static readonly RelicPurchase Book = new(29484, 1770502, 33913, 100, 66959) { Row = 40 };
    private static readonly RelicPurchase Stones = new(10124, 1441793, 20, 4000, 0) { Company = 1, Rank = 9, Row = 8 };
    private static RelicLine Carpenter => new(8, Base, [Supra, Crafter], null)
        { Recovery = Reclaim, Supplies = [Stones] };
    private static RelicLine Expert => new(8, new(0, 0, 0, 0, 0), [Resplendent], null)
        { BookItem = 29484, Supplies = [A, Book] };
    private static RelicReading Reading(RelicStock stock, bool buy = false, uint achievement = 0,
        int rank = 9, int limit = 0, int purple = 1000, bool learned = true) =>
        new(new HashSet<uint> { 66075, 66959, 69139 }, new Dictionary<uint, uint>(),
            stock.Slots.ToDictionary(s => s.Item, s => s.Count), [], true,
            new Dictionary<uint, int> { [1] = 1000, [20] = 25000, [33913] = purple })
        { Legacy = new(buy, 1, rank, limit, new HashSet<uint> { achievement }, learned ? new HashSet<uint> { 1, 72 } : []) };

    [Fact]
    public void RecoveryIsOptInAndNeedsThisClassQuestAndTheRightGroup()
    {
        var stock = Stock(Worn(8), Bag(8155), Bag(8032));
        RelicStatus Plan(RelicReading read) => RelicProgress.Reconcile(Carpenter, 0, read)
            .WithPlan(8, stock, 0, gilLimit: new(1000));
        Assert.False(Plan(Reading(stock, achievement: 1078)).CanStart);
        Assert.Empty(Plan(Reading(stock, achievement: 1078)).Orders);
        var baseOnly = Plan(Reading(stock, true, 1079));
        Assert.True(baseOnly.CanStart);
        Assert.Equal(Base, Assert.Single(baseOnly.Orders).Offer);
        var finished = Plan(Reading(stock, true, 1078));
        Assert.True(finished.CanStart);
        Assert.Equal(Reclaim, Assert.Single(finished.Orders).Offer);
        Assert.Equal(0u, finished.Next!.Stage.Previous);
        Assert.False(Plan(Reading(stock, true, 1078) with { Completed = new HashSet<uint> { 66959 } }).CanStart);
        Assert.False(Plan(Reading(stock, true, 1078) with { StoredBases = new HashSet<uint> { 10132 } }).CanStart);
    }

    [Fact]
    public void SealsAreLimitedByRankAndRunSpend()
    {
        var stock = Stock(Worn(8), Tool(8436, 8), Bag(10100, 5, true));
        RelicStatus Check(int rank, int limit, long spent = 0) => RelicProgress.Reconcile(Carpenter, 0,
            Reading(stock, rank: rank, limit: limit)).WithPlan(8, stock, 0, produce: true, sealSpent: spent);
        Assert.False(Check(9, 0).CanStart);
        Assert.False(Check(8, 20000).CanStart);
        Assert.False(Check(9, 20000, 1).CanStart);
        Assert.True(Check(9, 20000).CanStart);
        Assert.Equal(20000, Assert.Single(Check(9, 20000).Orders).Cost);
    }

    [Fact]
    public void BookAndMaterialAreSeparateApprovalsAndTheScripLimitIsShared()
    {
        var stock = Stock(Worn(8));
        RelicStatus Check(int cap, int balance, bool learned = true, long spent = 0) =>
            RelicProgress.Reconcile(Expert, 0, Reading(stock, purple: balance, learned: learned))
                .WithPlan(8, stock, 0, produce: true, scripLimit: cap, scripSpent: spent);
        Assert.False(Check(99, 100, false).CanStart);
        Assert.Equal(Book, Assert.Single(Check(100, 100, false).Orders).Offer);
        Assert.False(Check(750, 1000, spent: 100).CanStart);
        Assert.Contains("50", Check(750, 700).BaseProblem);
        var ready = Check(850, 750, spent: 100);
        Assert.True(ready.CanStart);
        Assert.Equal(30, Assert.Single(ready.Orders).Count);
        Assert.Equal(5, ready.BuyNow!.Count);
        Assert.Equal(90, ready.Next!.CraftsAtBestRating);
        var approval = RelicApproval.From(8, ready);
        Assert.False(approval.Covers(approval with { Supplies = [new(A, 31)] }));
        Assert.False(approval.Covers(approval with { Supplies = [new(A with { Cost = 20 }, 30)] }));
        var consent = new RelicRoute([8], [approval]).Consent(_ => "CRP", id => $"Item{id}", "Limbeth", _ => "Scrips");
        Assert.Contains("Item33186", consent);
        Assert.Contains("750", consent);
        Assert.DoesNotContain("Give up", consent);
    }

    [Fact]
    public void TrancheRequiresTheExactDebitAndCannotBeRepeatedOnResume()
    {
        var stock = Stock(Worn(8));
        var status = RelicProgress.Reconcile(Expert, 0, Reading(stock)).WithPlan(8, stock, 0, produce: true, scripLimit: 750);
        var route = new RelicRoute([8], [RelicApproval.From(8, status)]);
        var state = route.Start().BeginStage(status, stock);
        var saved = false;
        Assert.False(state.OrderSupply(status, stock, 8, 999, () => { }, () => true));
        Assert.True(state.OrderSupply(status, stock, 8, 1000, () => saved = true, () => saved));
        Assert.False(state.OrderSupply(status, stock, 8, 1000, () => { }, () => true));
        var loaded = Newtonsoft.Json.JsonConvert.DeserializeObject<RelicRunState>(Newtonsoft.Json.JsonConvert.SerializeObject(state))!;
        var after = Stock(Worn(8), Bag(33186, 5));
        Assert.False(loaded.ReceiveSupply(after, 874));
        Assert.False(loaded.ReceiveSupply(after with { Loaded = false }, 875));
        Assert.False(loaded.ReceiveSupply(stock, 875));
        Assert.True(loaded.ReceiveSupply(after, 875));
        Assert.False(loaded.ReceiveSupply(after, 875));
        Assert.Equal(125, loaded.ScripSpent);
        Assert.Equal(25, Assert.Single(loaded.Journey!.Approved.Single().Supplies).Count);
        Assert.False(loaded.Approves(status));
    }

    [Fact]
    public void FinishedLucisIsAReceiptForTheToolAndGilOnly()
    {
        var before = Stock(Worn(8), Tool(8436, 8));
        var status = RelicProgress.Reconcile(Carpenter, 0, Reading(before, true, 1078)).WithPlan(8, before, 0, gilLimit: new(1000));
        var state = new RelicRoute([8], [RelicApproval.From(8, status)]).Start().BeginStage(status, before);
        Assert.True(state.OrderSupply(status, before, 8, 1000, () => { }, () => true));
        Assert.False(state.ReceiveSupply(before, 0));
        Assert.False(state.ReceiveSupply(Stock(Worn(8), Tool(10132, 9)), 0));
        Assert.True(state.ReceiveSupply(Stock(Worn(8), Tool(8436, 8), Tool(10132, 8)), 0));
        Assert.True(state.Delivered);
        Assert.Equal(1000, state.GilSpent);
    }

    [Theory]
    [InlineData(9, true, 0, false)]
    [InlineData(9, true, 20000, true)]
    [InlineData(9, false, 20000, false)]
    [InlineData(8, true, 20000, false)]
    public void LiveLimitAndRankAreRecheckedForTheCompanyConfirmation(int rank, bool sameFunds, int limit, bool expected)
    {
        var stock = Stock(Worn(8), Tool(8436, 8), Bag(10100, 5, true));
        RelicStatus Plan(int r, int cap) => RelicProgress.Reconcile(Carpenter, 0, Reading(stock, rank: r, limit: cap))
            .WithPlan(8, stock, 0, produce: true);
        var status = Plan(9, 20000);
        var state = new RelicRoute([8], [RelicApproval.From(8, status)]).Start().BeginStage(status, stock);
        Assert.True(state.OrderSupply(status, stock, 8, 25000, () => { }, () => true));
        Assert.Equal(expected, state.CanConfirmSupply(Plan(rank, limit), stock, 8, sameFunds ? 25000 : 24999));
        Assert.True(state.ReceiveSupply(Stock(Worn(8), Bag(10124)), 21000));
        Assert.Equal(4000, state.SealsSpent);
    }

    [Fact]
    public void ScripRowsAreBoundToThisTabAndTheUnderlyingEntry()
    {
        var offer = A with { Category = 7 };
        var view = new InclusionShopView(true, 3801094, 0, 2, [50], [1, 7], 10, 1, true);
        var row = new InclusionRow(1, 1, 33186, 1, 1, 33913, 25, 1, 33186, 1, 25, 33913);
        Assert.True(LegacyCounter.Matches(offer, view, [row]));
        Assert.False(LegacyCounter.Matches(offer, view with { SelectedTab = 1 }, [row]));
        Assert.False(LegacyCounter.Matches(offer, view, [row with { EntryPrice = 26 }]));
        Assert.False(LegacyCounter.Matches(offer, view, [row with { EntryCurrency = 33914 }]));
        Assert.False(LegacyCounter.Matches(offer with { Row = 0 }, view, [row]));
        Assert.False(LegacyCounter.Matches(offer, view, [row, row]));
    }

    [Fact]
    public void OnlyTheNamedSealRowAndUnitPriceAreAccepted()
    {
        Assert.True(LegacyCounter.SealRow("Moonstone", "Moonstone", "4,000", 4000, 1));
        Assert.False(LegacyCounter.SealRow("Moonstone", "Moonstone", "4,000", 4000, 2));
        Assert.False(LegacyCounter.SealRow("Moonstone", "Moonstone", "400", 4000, 1));
        Assert.False(LegacyCounter.SealRow("Moonstone", "Replica Moonstone", "4,000", 4000, 1));
    }

    [Fact]
    public void TrackerUsesTheGameCounterAndOnlyAnExplicitClaimState()
    {
        var tools = ToolAchievement.All;
        Assert.Equal(36, tools.Count);
        Assert.Equal(85, tools.Sum(t => t.Milestones.Count));
        var miner = tools.Single(t => t.Id == 203);
        Assert.Equal(16u, miner.Job);
        var progress = miner.Read(id => id is 185 or 191 or 201, null, null);
        Assert.Equal(3u, progress.Current);
        Assert.Equal(15u, progress.Required);
        var fish = tools.Single(t => t.Id == 2832);
        Assert.Equal(18u, fish.Job);
        Assert.Null(fish.Read(_ => false, new(2831, 200, 340), true).Current);
        Assert.Null(fish.Read(_ => false, new(2832, 1141, 1140), null).Current);
        var partial = fish.Read(_ => false, new(2832, 900, 1140), false);
        Assert.Equal(900u, partial.Current);
        Assert.Equal(1140u, partial.Required);
        Assert.Null(partial.Unclaimed);
        Assert.Null(fish.Read(_ => true, null, null).Unclaimed);
        Assert.True(fish.Read(_ => true, null, false).Unclaimed);
        Assert.False(fish.Read(_ => true, null, true).Unclaimed);
    }

    [Fact]
    public void MissingEarnedToolsNeverStartTheirUpgradeAgain()
    {
        var stock = Stock(Worn(8));
        var seen = Reading(stock) with { CompletedStages = new Dictionary<uint, int> { [8] = 1 } };
        Assert.Null(RelicProgress.Reconcile(Expert, 0, seen).Next);
        var supra = RelicProgress.Reconcile(Carpenter, 0, seen);
        Assert.Equal(10132u, supra.Next!.Stage.Tool);
        Assert.Empty(supra.Orders);
        Assert.Contains(new RelicReason.PreviousTool(8436), supra.Missing);
        var earned = seen with { CompletedStages = new Dictionary<uint, int> { [8] = 2 } };
        Assert.Null(RelicProgress.Reconcile(Carpenter, 0, earned).Next);
        var recover = Reading(stock, true, 1078) with { CompletedStages = earned.CompletedStages };
        Assert.Equal(10132u, RelicProgress.Reconcile(Carpenter, 0, recover).BuyNow!.Offer.Item);
    }

    [Fact]
    public void UnresolvedSuppliesRequireReviewAndCheckPreexistingInventory()
    {
        var stock = Stock(Worn(8));
        var status = RelicProgress.Reconcile(Expert, 0, Reading(stock)).WithPlan(8, stock, 0, produce: true, scripLimit: 750);
        var state = new RelicRoute([8], [RelicApproval.From(8, status)]).Start().BeginStage(status, stock);
        Assert.True(state.OrderSupply(status, stock, 8, 1000, () => { }, () => true));
        Assert.NotNull(state.ForgetBlocker);
        var review = RelicPurchaseReview.For(state, null)!;
        Assert.Equal(5, review.Quantity);
        Assert.Equal(125, review.Cost);
        Assert.False(state.CancelUnconfirmedBase(stock, 875));
        Assert.True(state.Press(state.Pending!, "confirm", () => { }, () => true));
        Assert.Same(review.Order, state.ConfirmedOrder);
        Assert.False(state.ReceiveSupply(stock, 875));
        Assert.True(state.PurchaseDisputed);
        Assert.Equal(PurchaseOutcome.Pending, state.SettleConfirmedBase(stock, 1000));
        Assert.Equal(PurchaseOutcome.Received, state.SettleConfirmedBase(Stock(Worn(8), Bag(33186, 5)), 875));
        Assert.Null(state.ForgetBlocker);
    }

    [Fact]
    public void LowerPayoutGetsAReviewEvenWhenItWouldTakeAnotherPurchase()
    {
        var stock = Stock(Worn(8), Bag(36311, 4, rating: 1420), Bag(36311, rating: 1200));
        var state = new RelicRunState { Job = 8, Series = RelicSeries.Resplendent };
        var reading = Reading(Stock(Worn(8))) with { Collectables = [new(36311, 1420, 4), new(36311, 1200)] };
        var status = RelicProgress.Reconcile(Expert, 0, reading).WithPlan(8, stock, 0, state, true, 750, 125);
        Assert.False(status.CanStart);
        Assert.Contains("25", status.BaseProblem);
        Assert.Equal(1200, status.Plan?.Low?.Rating);
    }

    [Fact]
    public void KeptPartsDoNotReduceTheNextTrancheAndExistingMaterialsStayReserved()
    {
        var stock = Stock(Worn(8), Bag(33210, 59), Bag(36327, rating: 1330), Bag(33194));
        var state = new RelicRunState { Job = 8, Series = RelicSeries.Resplendent };
        Assert.True(state.Decide(stock.LowCopies(Resplendent), false, 3, Resplendent));
        var reading = Reading(stock) with { Collectables = [new(36327, 1330)] };
        var snapshot = RelicProgress.Snapshot([Expert], 0, reading, run: state);
        var status = snapshot.Classes[8].WithPlan(8, stock, 0, state, true, 750);
        Assert.Equal(1, status.BuyNow?.Count);
        Assert.Contains(new RelicHold(33210, 59, false), status.Plan!.Items);
        Assert.Contains(new RelicHold(33194, 1, false), status.Plan.Items);
        Assert.Null(status.Plan.Trade);
    }

    [Fact]
    public void NoPredecessorNeverSelectsAnUnreadableGearset()
    {
        var stock = Stock(Worn(8)) with { Gearsets = [new(0, 8, 0)], GearsetUpdatesAvailable = true };
        var state = new RelicRunState { Job = 8, Tool = 33154, Delivered = true };
        state.CaptureGearsets(stock);
        Assert.Equal(-1, state.NextGearset(stock, 0));
        Assert.Empty(state.GearsetHands!);
    }

    [Fact]
    public void SharedMoonstonesAreCountedOnceInMultiClassConsent()
    {
        var stock = Stock(Worn(8), Tool(8436, 8), Bag(10100, 5, true), Bag(10124, 5),
            Tool(501, 16), Tool(8444, 16), Bag(10108));
        var last = LegacyRows.Lucis(new(10140, 17, 90), Mammon, 66182, seal: Mastery);
        var miner = new RelicLine(16, Base with { Item = 2532 }, [Miner, last], null) { Supplies = [Stones] };
        var reading = Reading(stock, limit: 20000) with { Completed = new HashSet<uint> { 66075, 66182, 66959 } };
        var route = RelicRoute.Plan([Carpenter, miner], 0, reading, stock, 2, true, (_, status, _, _) => status, 0);
        Assert.Equal(2, route.Stages.Count);
        Assert.Empty(route.Stages[0].Supplies);
        Assert.Equal(20000, Assert.Single(route.Stages[1].Supplies).Cost);
        var blocked = reading with { Legacy = reading.Legacy! with { SealLimit = 0 } };
        Assert.Single(RelicRoute.Plan([Carpenter, miner], 0, blocked, stock, 2, true, (_, status, _, _) => status, 0).Stages);
    }

    [Fact]
    public void StaleDropdownSlotsAreRejectedEvenWithOneMatchingCategory()
    {
        var view = new InclusionShopView(true, 3801094, 2, 1, [10, 10, 50], [7], 10, -1, true);
        var row = new InclusionRow(1, 1, 33186, 1, 1, 33913, 25, 1, 33186, 1, 25, 33913);
        Assert.False(LegacyCounter.Matches(A with { Category = 7 }, view, [row]));
    }

    [Fact]
    public void BlockedHandInDoesNotAuthoriseAnUnrelatedSealPurchase()
    {
        var single = Stock(Worn(8), Tool(8436, 8), Bag(10100, 5, true));
        var split = Stock(Worn(8), Tool(8436, 8), Bag(10100, 2, true), Bag(10100, 3, true));
        var status = RelicProgress.Reconcile(Carpenter, 0, Reading(single, limit: 20000));
        Assert.False(status.WithPlan(8, split, 0, produce: true).CanStart);
    }

    [Fact]
    public void TrackerOnlyTimesOutWhileItCanReadAndResetsBetweenCharacters()
    {
        var queue = new AchievementRequests();
        Assert.True(queue.ResetFor(1, true));
        Assert.False(queue.ResetFor(1, true));
        queue.Pause(60000);
        Assert.True(queue.CanRequest(1721, 60001));
        queue.Sent(1721, 60001);
        Assert.False(queue.CanRequest(1722, 60002));
        Assert.True(queue.Waiting(61000));
        Assert.False(queue.Waiting(64000));
        Assert.False(queue.CanRequest(1721, 64000));
        Assert.True(queue.CanRequest(1722, 64000));
        queue.Sent(1722, 64000);
        queue.Pause(65000);
        Assert.True(queue.CanRequest(1722, 65001));
        queue.Sent(1722, 65001);
        queue.Pause(65002);
        Assert.False(queue.CanRequest(1722, 65003));
        Assert.False(queue.CanRequest(1723, 120000));
        Assert.True(queue.ResetFor(2, true));
        Assert.True(queue.CanRequest(1721, 120001));
        Assert.True(queue.ResetFor(2, false));
    }

    [Fact]
    public void SupraAcceptsASingleHqPaymentAndVerifiesItWasSpent()
    {
        var before = Stock(Worn(8), Tool(2327, 8), Bag(8032, hq: true), Bag(8155));
        var status = RelicProgress.Reconcile(Carpenter, 0, Reading(before)).WithPlan(8, before, 0);
        Assert.True(status.CanStart);
        Assert.Empty(status.Orders);
        Assert.Contains(new RelicHold(8032, 1, false, true), status.Plan!.Items);
        Assert.True(before.CanDeliver(8, Supra, 500));
        var receipt = RelicPending.Delivery(Supra, before);
        Assert.Equal(Receipt.Wait, receipt.Check(Supra, Stock(Tool(8436, 8), Bag(8032, hq: true)), 8, null));
        Assert.Equal(Receipt.Confirmed, receipt.Check(Supra, Stock(Tool(8436, 8)), 8, null));
    }

    [Fact]
    public void ReserveAPartialIngredientStackWhileBuyingTheRest()
    {
        var stock = Stock(Worn(8), Tool(8436, 8), Bag(10112, 14), Bag(10124, 5));
        var urushi = Stones with { Item = 10112, Cost = 600 };
        var line = Carpenter with { Supplies = [Stones, urushi] };
        var status = RelicProgress.Reconcile(line, 0, Reading(stock, limit: 600)).WithPlan(8, stock, 0, produce: true);
        Assert.True(status.CanStart);
        Assert.Contains(new RelicHold(10112, 14, false), status.Plan!.Items);
        var state = new RelicRoute([8], [RelicApproval.From(8, status)]).Start().BeginStage(status, stock);
        state.Items = status.Plan.Items;
        Assert.True(state.OrderSupply(status, stock, 8, 25000, () => { }, () => true));
        Assert.True(state.ReceiveSupply(Stock(Worn(8), Tool(8436, 8), Bag(10112, 15), Bag(10124, 5)), 24400));
        Assert.Contains(new RelicHold(10112, 15, false), state.Items);
    }

    [Fact]
    public void PreflightIncludesTheNextCraftBeforeSpendingOnTheInputs()
    {
        var stock = Stock(Worn(8), Tool(8436, 8), Bag(10124, 5));
        var urushi = Stones with { Item = 10112, Cost = 600 };
        var line = Carpenter with { Supplies = [Stones, urushi] };
        var lucis = RelicProgress.Reconcile(line, 0, Reading(stock, limit: 9000)).WithPlan(8, stock, 0, produce: true);
        Assert.Equal(10112u, lucis.BuyNow!.Offer.Item);
        Assert.Equal(10100u, Assert.Single(lucis.Plan!.Production).ItemId);
        var expert = RelicProgress.Reconcile(Expert, 0, Reading(stock)).WithPlan(8, stock, 0, produce: true, scripLimit: 750);
        Assert.Equal(33186u, expert.BuyNow!.Offer.Item);
        var craft = Assert.Single(expert.Plan!.Production);
        Assert.Equal(36311u, craft.ItemId);
        Assert.Equal(5, craft.Count);
        Assert.Equal(1420, craft.Collectability);
    }

    [Fact]
    public void FullResplendentJourneyPacesPurchasesCraftsAndReceipts()
    {
        var line = Expert;
        var stage = line.Stages.Single();
        var counts = new Dictionary<uint, int>();
        var ratings = Parts.ToDictionary(s => s.Item, s => s.Rating.Wanted);
        var crafts = new Dictionary<uint, int>();
        var orders = 0;
        var balance = 750;
        RelicRunState? state = null;
        RelicStock StockNow() => Stock([Worn(8), .. counts.Where(p => p.Value > 0)
            .Select(p => Bag(p.Key, p.Value, rating: ratings.TryGetValue(p.Key, out var r) ? r : null))]);
        for (var turn = 0; turn < 120; turn++)
        {
            var stock = StockNow();
            var reading = Reading(stock, purple: balance) with
            {
                Collectables = stock.Slots.Where(s => s.Rating.HasValue)
                    .Select(s => new RatedItem(s.Item, s.Rating!.Value, s.Count)).ToArray(),
            };
            var status = RelicProgress.Reconcile(line, 0, reading).WithPlan(8, stock, 0, state, true, 750, state?.ScripSpent ?? 0);
            Assert.True(status.CanStart);
            state ??= new RelicRoute([8], [RelicApproval.From(8, status)]).Start().BeginStage(status, stock);
            Assert.True(state.Approves(status));
            state.Items = status.Plan!.Items;
            if (status.BuyNow is { } order)
            {
                Assert.Equal(5, order.Count);
                Assert.True(state.OrderSupply(status, stock, 8, balance, () => { }, () => true));
                balance -= (int)order.Cost;
                counts[33186] = order.Count;
                Assert.True(state.ReceiveSupply(StockNow(), balance));
                orders++;
            }
            else if (status.Plan.Trade is { } trade)
            {
                var receipt = RelicPending.Conversion(stock, trade.Source.Item, trade.Component);
                counts[trade.Source.Item]--;
                counts[trade.Component] = counts.GetValueOrDefault(trade.Component) + 2;
                Assert.Equal(Receipt.Confirmed, receipt.Check(stage, StockNow(), 8, null));
                state.Converted++;
            }
            else if (status.Plan.Production.Count > 0)
            {
                var target = Assert.Single(status.Plan.Production);
                Assert.True(state.TryPass([target], stage.SplitQuotas));
                var source = Parts.Single(s => s.Item == target.ItemId);
                var input = source.Recipe!.Ingredients.Single();
                counts[input.ItemId] -= input.Amount * target.Count;
                Assert.True(counts[input.ItemId] >= 0);
                counts[target.ItemId] = target.Count;
                crafts[target.ItemId] = crafts.GetValueOrDefault(target.ItemId) + target.Count;
            }
            else
            {
                Assert.Equal(6, orders);
                Assert.Equal(750, state.ScripSpent);
                Assert.Equal(90, state.Converted);
                Assert.All(Parts, p => Assert.Equal(30, crafts[p.Item]));
                Assert.True(stock.CanDeliver(8, stage, 0));
                var receipt = RelicPending.Delivery(stage, stock);
                Assert.Equal(Receipt.Confirmed, receipt.Check(stage, Stock(Worn(8), Tool(33154, 8)), 8, null));
                return;
            }
        }
        Assert.Fail("Did not reach the 60-material hand-in.");
    }

    [Fact]
    public void LimbethRejectsAnotherClassMaterialEvenWhenTheCostIsSixty()
    {
        var changed = Final with { Costs = [new(33211, 60)] };
        Assert.Throws<InvalidDataException>(() => LegacyRows.Resplendent(new(33154, 9, 500), changed, 72,
            [Resplendent.Conversions[0], Resplendent.Conversions[1], Resplendent.Conversions[2] with { Item = 33211 }]));
    }
}
