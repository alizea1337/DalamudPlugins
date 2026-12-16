using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Provenance.Core.Logic.Inventory;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Text;
using Provenance.Modules.Relics.Logic;
using Xunit;

namespace Provenance.Tests;

public class RelicJourneyTests
{
    // Quinnana SpecialShop 1770637 and QuestClassJobReward rows 25, 26, 29.
    private const uint Coffer = 38809;
    private static readonly RelicLine Carpenter = new(8, new(38715, 1770637, 33913, 750, 0),
    [
        new(1, 70267, 1045068, 38715, 38726, 590, [70266], [new(38772, 60, [])]),
        new(2, 70268, 1045068, 38726, 38737, 620, [70266], [new(38780, 90, [])]),
        new(3, 70304, 1045068, 38737, 39732, 625, [70266, 70303], [new(39789, 90, [])]),
    ], null);
    private static readonly RelicLine Smith = new(9, new(38716, 1770637, 33913, 750, 0),
        [new(1, 70267, 1045068, 38716, 38727, 590, [70266], [])], null);

    private static RelicReading Reading(bool gate = false) => new(
        gate ? new HashSet<uint> { 70266, 70303 } : new HashSet<uint> { 70266 },
        new Dictionary<uint, uint>(), new Dictionary<uint, int>
        {
            [38715] = 1, [38772] = 60, [38780] = 90, [39789] = 90, [38716] = 1,
        }, [], true, new Dictionary<uint, int> { [33913] = 1500 });

    private static RelicStock Stock(RelicReading reading) => new(true,
        [new(2500, 1, RelicPlace.Equipped, 0, 0, Job: 8), new(2501, 1, RelicPlace.Chest, 3, 0, Job: 9),
            .. reading.Held.Select((p, i) => new RelicSlot(p.Key, p.Value, RelicPlace.Bag, 1, i,
                p.Key == 38716 ? 9u : Carpenter.Stages.Any(s => s.Previous == p.Key) ? 8u : 0))],
        new ItemReservations([]));

    private static RelicRoute Plan(RelicReading reading, int cap = 1) =>
        RelicRoute.Plan([Carpenter, Smith], Coffer, reading, Stock(reading), cap, false,
            (job, status, _, _) => status, 0);

    [Fact]
    public void OneStartStopsAtTheStoryGateAndGivesTheNextClassItsTurn()
    {
        var route = Plan(Reading(), 3);
        Assert.Equal(new uint[] { 38726, 38737, 38727 }, route.Stages.Select(s => s.Tool));
        var journey = route.Start();
        var finished = new Dictionary<uint, int>();
        journey.Record(8, Carpenter.Stages[0], finished);
        journey.Record(8, Carpenter.Stages[1], finished);
        var resumed = JsonConvert.DeserializeObject<RelicJourney>(JsonConvert.SerializeObject(journey))!;
        resumed.Record(8, Carpenter.Stages[1], finished);
        Assert.Equal(2, resumed.Count);
        Assert.Equal(8u, resumed.NextJob);
        // Even a missing or stored tool must never send a restart back for another base.
        var next = RelicProgress.Reconcile(Carpenter, Coffer, Reading() with { CompletedStages = finished });
        Assert.Equal(3, next.Next!.Stage.Number);
        var gate = Assert.IsType<RelicReason.StoryQuest>(next.QuestBlocker);
        Assert.Equal(70303u, gate.Quest);
        var smith = RelicProgress.Reconcile(Smith, Coffer, Reading()).WithPlan(9, Stock(Reading()), Coffer);
        var snapshot = new RelicSnapshot(new Dictionary<uint, RelicStatus> { [8] = next, [9] = smith }, new Dictionary<uint, uint>());
        Assert.Equal(9u, resumed.SelectNext(snapshot, 3,
            status => Assert.IsType<RelicReason.StoryQuest>(status.QuestBlocker).Instruction("The Joy of Zoi", "Chora-Zoi")));
        Assert.Contains("The Joy of Zoi", resumed.Summary(id => id == 8 ? "CRP" : "BSM"));
    }

    [Fact]
    public void StageLimitIsSharedAndNeverZero()
    {
        Assert.Single(Plan(Reading(true)).Stages);
        Assert.Single(Plan(Reading(true), 0).Stages);
        var route = Plan(Reading(true), 3);
        Assert.Equal(new uint[] { 38726, 38737, 39732 }, route.Stages.Select(s => s.Tool));
        var journey = route.Start();
        foreach (var stage in Carpenter.Stages) journey.Record(8, stage, new());
        Assert.Equal(3, journey.Count);
        Assert.True(journey.AtLimit(3));
        Assert.True(journey.AtLimit(1));
    }

    private static RelicReading WithoutBase(int balance = 1500) => Reading() with
    {
        Held = new Dictionary<uint, int> { [38772] = 60 },
        Currencies = new Dictionary<uint, int> { [33913] = balance },
    };

    private static RelicStatus Offer(RelicReading reading, int limit, long spent = 0, RelicLine? line = null) =>
        RelicProgress.Reconcile(line ?? Carpenter, Coffer, reading).WithPlan(8, Stock(reading), Coffer,
            scripLimit: limit, scripSpent: spent);

    [Fact]
    public void TheFreeCofferAndReadableStorageAlwaysTakePriorityOverScrips()
    {
        var noBase = WithoutBase();
        Assert.False(Offer(noBase, 0).CanStart);
        Assert.Null(Offer(noBase, 0).Plan?.Purchase);
        var available = Offer(noBase, 750);
        Assert.True(available.CanStart);
        Assert.Equal(Carpenter.Base, available.Plan!.Purchase);
        var stored = Offer(noBase with { StoredBases = new HashSet<uint> { 38715 } }, 750);
        Assert.False(stored.CanStart);
        var free = Offer(noBase with { Held = new Dictionary<uint, int> { [Coffer] = 1, [38772] = 60 } }, 750);
        Assert.True(free.CanStart);
        Assert.Equal(Coffer, free.Plan!.Coffer);
        Assert.Null(free.Plan.Purchase);
        Assert.False(Offer(noBase with { InventoryLoaded = false }, 750).CanStart);
        Assert.False(Offer(noBase with { Currencies = new Dictionary<uint, int>() }, 750).CanStart);
    }

    [Fact]
    public void BasePriceNeedsFreshConsentAndBothTheBalanceAndTheRunsRemainingAllowance()
    {
        var ready = Offer(WithoutBase(), 800);
        var changed = Offer(WithoutBase(), 800, line: Carpenter with { Base = Carpenter.Base with { Cost = 780 } });
        Assert.True(changed.CanStart);
        Assert.False(changed.MatchesConsent(ready));
        var shortfall = Offer(WithoutBase(578), 750);
        Assert.False(shortfall.CanStart);
        Assert.Contains("172", shortfall.BaseProblem);
        var blocked = Offer(WithoutBase(), 1450, 750);
        Assert.False(blocked.CanStart);
        Assert.Contains("Purple Scrips for relic bases per run", blocked.BaseProblem);
        Assert.Contains("50", blocked.BaseProblem);
        Assert.True(Offer(WithoutBase(), 1500, 750).CanStart);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void ABaseOrderSurvivesRestartAndSettlesOnceOnlyOnBothExactChanges(int place)
    {
        var ready = Offer(WithoutBase(), 1500);
        var run = new RelicRunState { Job = 8, Previous = 38715, Tool = 38726, Quest = 70267,
            BaseConsent = Carpenter.Base, ScripSpent = 750 };
        var presses = 0;
        bool Buy(int cap) => run.BuyBase(ready, 8, cap, () => Assert.NotNull(run.Pending), () => { ++presses; return true; });
        Assert.False(Buy(1499));
        Assert.True(Buy(1500));
        Assert.False(Buy(1500));
        run = JsonConvert.DeserializeObject<RelicRunState>(JsonConvert.SerializeObject(run))!;
        Assert.False(Buy(1500));
        Assert.Equal(1, presses);
        var stock = Stock(WithoutBase());
        var gained = stock with { Slots = [.. stock.Slots, new(38715, 1, (RelicPlace)place, 2, 1, Job: 8)] };
        Assert.False(run.ReceiveBase(stock, 750));
        Assert.False(run.ReceiveBase(gained with { Loaded = false }, 750));
        Assert.False(run.ReceiveBase(gained, null));
        Assert.False(run.ReceiveBase(gained, 749));
        Assert.False(run.ReceiveBase(gained, 1500));
        Assert.Equal(750, run.ScripSpent);
        Assert.True(run.ReceiveBase(gained, 750));
        Assert.False(run.ReceiveBase(gained, 750));
        Assert.Equal(1500, run.ScripSpent);
        Assert.Null(run.Pending);
        Assert.False(Buy(3000));
    }

    [Fact]
    public void WholeRunShowsEveryToolAndPurchaseAndRefusesUnnamedStagesItemsAndPrices()
    {
        var reading = WithoutBase() with
        {
            Held = new Dictionary<uint, int> { [38772] = 60, [38780] = 90, [38716] = 1 },
        };
        var seen = new List<long>();
        RelicStatus Preview(uint job, RelicStatus status, long spent, IReadOnlyDictionary<uint, int> used)
        {
            seen.Add(spent);
            return status.WithProduction(GilOrder(500, 2, 30), [], 180, 0, spent);
        }
        var route = RelicRoute.Plan([Carpenter, Smith], Coffer, reading, Stock(reading), 4, false, Preview, 0, 750);
        Assert.Equal(new long[] { 0, 60, 120 }, seen);
        var text = route.Consent(id => id == 8 ? "CRP" : "BSM", id => $"Item{id}", "Quinnana", _ => "Purple Scrips");
        foreach (var name in new[] { "CRP", "BSM", "Item38715", "Item38726", "Item38737", "Item38716", "Item38727",
            "Quinnana", "750", "Purple Scrips", "Item500", "180 gil" })
            Assert.Contains(name, text);
        var saved = route.Start();
        var approved = route.Stages[0];
        Assert.True(saved.Covers(approved));
        Assert.False(saved.Covers(approved with { Job = 10 }));
        Assert.False(saved.Covers(approved with { Purchase = Carpenter.Base with { Cost = 760 } }));
        Assert.False(saved.Covers(approved with { Purchases = [new(501, 2, 30)] }));
        Assert.True(saved.Covers(approved with { Purchases = [new(500, 3, 30)] }));
        Assert.False(saved.Covers(approved with { Purchases = [new(500, 2, 31)] }));
        Assert.True(saved.Covers(approved with { Purchases = [] }));
        Assert.False(saved.Covers(approved with { Number = 3, Quest = 70304, Previous = 38737, Tool = 39732 }));
    }

    private static Plan GilOrder(uint id, int count, uint price) => new(new()
        { [id] = new() { ItemId = id, Supply = Supply.Vendor, Needed = count, VendorUnitPrice = price } }, [], []);

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void NamedVendorItemsCanBeBoughtAgainUpToTheLiveLimitAcrossPassesAndRestart(int cap)
    {
        var reading = Reading();
        var route = RelicRoute.Plan([Carpenter], Coffer, reading, Stock(reading), cap, false,
            (_, s, _, _) => s.WithProduction(GilOrder(500, 2, 40), [], 240, 0), 0);
        var status = RelicProgress.Reconcile(Carpenter, Coffer, reading).WithPlan(8, Stock(reading), Coffer);
        var run = route.Start().BeginStage(status, Stock(reading));
        Assert.False(run.AllowsOrder(501, 1, 40));
        Assert.False(run.AllowsOrder(500, 3, 41));
        Assert.Null(run.Ordered(new(500, 2, 40, 0, 123, 42, 500)));
        Assert.True(run.SettleVendor(refunded: false));
        run = JsonConvert.DeserializeObject<RelicRunState>(JsonConvert.SerializeObject(run))!;
        var more = status.WithProduction(GilOrder(500, 4, 40), [], 240, 0, run.GilSpent);
        Assert.True(run.Approves(more));
        Assert.False(run.NeedsPurchaseApproval(more));
        Assert.True(run.AllowsOrder(500, 4, 40));
        Assert.Null(run.BlockPurchase(160, 240, 0));
        Assert.NotNull(run.BlockPurchase(160, 239, 0));
        Assert.NotNull(run.BlockPurchase(160, 240, 239));
        var changed = status.WithProduction(GilOrder(501, 4, 40), [], 240, 0, run.GilSpent);
        Assert.True(run.NeedsPurchaseApproval(changed));
        Assert.True(run.ApprovePurchases(changed, changed));
        Assert.True(run.Approves(changed));
    }

    [Fact]
    public void OnlyTheFirstClassCanUseTheCofferAndTheSharedScripAllowanceStopsTheThird()
    {
        var reading = WithoutBase() with { Held = new Dictionary<uint, int> { [Coffer] = 1, [38772] = 60 } };
        var route = RelicRoute.Plan([Carpenter, Smith], Coffer, reading, Stock(reading), 3, false,
            (_, s, _, _) => s, 0, 750);
        Assert.Equal(Coffer, route.Stages[0].Coffer);
        Assert.Equal(Smith.Base, route.Stages[1].Purchase);
        var both = WithoutBase();
        var limited = RelicRoute.Plan([Carpenter, Smith], Coffer, both, Stock(both), 3, false,
            (_, s, _, _) => s, 0, 1499);
        Assert.Equal(Carpenter.Base, Assert.Single(limited.Stages).Purchase);
    }

    [Fact]
    public void FreshStageKeepsOnlyTheRunBudgetAndRequiresConsentForANewClass()
    {
        var journey = Plan(Reading(), 1).Start();
        var first = new RelicRunState { Job = 8, Journey = journey, GilSpent = 120, ScripSpent = 750,
            Converted = 12, RetriesLeft = 0, Items = [new(38772, 60, false)], Delivered = true };
        journey.Record(8, Carpenter.Stages[0], new());
        journey.FinishClass("Gate");
        var reading = Reading();
        var stock = Stock(reading);
        var smith = RelicProgress.Reconcile(Smith, Coffer, reading).WithPlan(9, stock, Coffer);
        var next = journey.BeginStage(smith, stock, first);
        Assert.Equal(9u, next.Job);
        Assert.Equal(38716u, next.Previous);
        Assert.Empty(next.Items);
        Assert.Equal(0, next.Converted);
        Assert.Null(next.RetriesLeft);
        Assert.Equal(750, next.ScripSpent);
        Assert.Equal(120, next.GilSpent);
        Assert.Equal(30, next.GilLeft(150, 0));
        Assert.Contains("by 5 gil", next.BlockPurchase(35, 150, 0));
        Assert.True(next.NeedsPurchaseApproval(smith));
        Assert.True(next.ApprovePurchases(smith, smith));
        Assert.False(next.NeedsPurchaseApproval(smith));
    }

    [Fact]
    public void BaseConfirmationRechecksTheLivePriceBalanceAndLimitAndIsNeverRepeated()
    {
        var ready = Offer(WithoutBase(), 1500);
        var run = new RelicRunState { Job = 8, Previous = 38715, Tool = 38726, Quest = 70267, BaseConsent = Carpenter.Base };
        Assert.True(run.BuyBase(ready, 8, 750, () => { }, () => true));
        Assert.True(run.CanConfirmBase(ready, 8, 750));
        Assert.False(run.CanConfirmBase(ready, 8, 749));
        Assert.False(run.CanConfirmBase(ready, 9, 750));
        Assert.False(run.CanConfirmBase(Offer(WithoutBase(1499), 750), 8, 750));
        Assert.False(run.CanConfirmBase(Offer(WithoutBase(), 750, line: Carpenter with
            { Base = Carpenter.Base with { Cost = 730 } }), 8, 750));
        Assert.False(run.CanConfirmBase(Offer(Reading(), 750), 8, 750));
        run.Pending!.Button = "confirm";
        Assert.False(run.CanConfirmBase(ready, 8, 750));
        Assert.Contains("749", run.BaseReceiptProblem(1, 749));
        Assert.Contains("750", run.BaseReceiptProblem(1, 749));
    }

    [Fact]
    public void RestoreTheOriginalGearsetOnlyWithItsCapturedOrUpdatedTool()
    {
        var run = new RelicRunState { Job = 8, Previous = 38715, Tool = 38726, Delivered = true,
            Gearset = 3, GearsetTool = 2500, GearsetHands = new() { [4] = 38726 } };
        Assert.True(run.MayRestore(2500));
        Assert.False(run.MayRestore(38726));
        Assert.False(run.MayRestore(0));
        run.GearsetTool = 38715;
        run.GearsetHands[3] = 38726;
        Assert.True(run.MayRestore(38726));
        Assert.False(run.MayRestore(38715));
        run.GearsetHands[3] = 38715;
        Assert.False(run.MayRestore(38715));
    }

    [Fact]
    public void AClassStoppedDuringProductionCanOnlyRestoreItsOriginalUnchangedGearset()
    {
        var run = new RelicRunState { Job = 8, Previous = 38715, Gearset = 3, GearsetTool = 38715 };
        Assert.False(run.MayRestore(38715));
        run.BetweenStages = true;
        Assert.True(run.MayRestore(38715));
        Assert.False(run.MayRestore(2500));
        run.Pending = new() { Decision = RelicDecision.Deliver };
        Assert.False(run.MayRestore(38715));
    }

    [Fact]
    public void AfterAClassStopsAnUnopenedCofferNeedsNewConsentForTheNextJob()
    {
        var reading = WithoutBase() with { Held = new Dictionary<uint, int> { [Coffer] = 1 } };
        var run = new RelicRunState { Job = 8, Quest = 70267, Previous = 38715, Tool = 38726, Coffer = Coffer,
            BetweenStages = true, Journey = new() { Jobs = [8, 9] } };
        run.Journey.FinishClass("No spare");
        var stock = Stock(reading);
        var snapshot = RelicProgress.Snapshot([Smith], Coffer, reading,
            (job, status) => status.WithPlan(job, stock, Coffer), run);
        var smith = snapshot.Classes[9];
        Assert.True(smith.CanStart);
        Assert.True(smith.FromCoffer);
        Assert.True(run.Journey.BeginStage(smith, stock, run).NeedsPurchaseApproval(smith));
    }

    [Fact]
    public void ReviewAllowsQuantityChangesOnlyForPreviouslyApprovedMaterials()
    {
        var first = Offer(WithoutBase(), 750) with { Purchases = [new(500, 2, 40)] };
        var run = new RelicJourney { Jobs = [8], Approved = [RelicApproval.From(8, first)] }
            .BeginStage(first, Stock(WithoutBase()));
        var shown = first with { Purchases = [new(500, 2, 40), new(501, 1, 50)] };
        Assert.False(run.ApprovePurchases(shown with { Purchases = [new(500, 2, 40), new(501, 2, 50)] }, shown));
        Assert.False(run.ApprovePurchases(shown with { Purchases = [new(500, 2, 41), new(501, 1, 50)] }, shown));
        Assert.True(run.ApprovePurchases(shown with { Purchases = [new(500, 4, 40), new(501, 1, 50)] }, shown));
    }

    [Fact]
    public void ApprovingAnotherItemDoesNotWithdrawPreviouslyNamedMaterialsForThisStage()
    {
        var status = Offer(WithoutBase(), 750).WithProduction(GilOrder(500, 2, 40), [], 300, 0);
        var run = new RelicJourney { Jobs = [8], Approved = [RelicApproval.From(8, status)] }
            .BeginStage(status, Stock(WithoutBase()));
        var extra = status.WithProduction(GilOrder(501, 1, 50), [], 300, 0);
        Assert.True(run.ApprovePurchases(extra, extra));
        Assert.True(run.AllowsOrder(501, 1, 50));
        Assert.True(run.AllowsOrder(500, 4, 40));
        Assert.True(run.Approves(status));
        Assert.False(run.AllowsOrder(500, 4, 41));
    }

    [Fact]
    public void CorrectedUnitPriceFollowsTheLiveQuantityAcrossPasses()
    {
        var status = Offer(WithoutBase(), 750).WithProduction(GilOrder(500, 3, 40), [], 300, 0);
        var run = new RelicJourney { Jobs = [8], Approved = [RelicApproval.From(8, status)] }
            .BeginStage(status, Stock(WithoutBase()));
        run.Quote(500, 3, 45);
        var changed = status.WithProduction(GilOrder(500, 1, 40), [], 45, 0, quotes: run.VendorQuotes);
        Assert.True(changed.CanStart);
        Assert.Equal(45, Assert.Single(changed.Purchases).Cost);
        Assert.True(run.ApprovePurchases(changed, changed));
        Assert.Null(run.Ordered(500, 3, 45));
        run = JsonConvert.DeserializeObject<RelicRunState>(JsonConvert.SerializeObject(run))!;
        var more = status.WithProduction(GilOrder(500, 4, 40), [], 180, 0,
            quotes: run.VendorQuotes, approved: run.ApprovedOrders);
        Assert.Equal(180, Assert.Single(more.Purchases).Cost);
        Assert.True(run.Approves(more));
        Assert.False(run.AllowsOrder(500, 4, 40));
    }

    [Fact]
    public void AChangedQuoteOverridesTheEstimateUntilTheNamedPurchaseHasBeenMade()
    {
        var status = Offer(WithoutBase(), 750).WithProduction(GilOrder(500, 3, 40), [], 200, 0);
        var run = new RelicRunState { Job = 8, Tool = 38726, Quest = 70267, Previous = 38715,
            Journey = new() { Jobs = [8], Approved = [RelicApproval.From(8, status)] } };
        run.Quote(500, 3, 45);
        var updated = status.WithProduction(GilOrder(500, 3, 40), [], 200, 0, quotes: run.VendorQuotes);
        Assert.Equal(135, Assert.Single(updated.Purchases).Cost);
        Assert.True(run.NeedsPurchaseApproval(updated));
        Assert.False(run.ApprovePurchases(updated, status));
        Assert.True(run.ApprovePurchases(updated, updated));
        Assert.True(run.AllowsOrder(500, 3, 45));
        Assert.False(run.AllowsOrder(500, 3, 40));
        Assert.False(status.WithProduction(GilOrder(500, 3, 40), [], 125, 0, quotes: run.VendorQuotes).CanStart);
        run.Ordered(500, 3, 45);
        Assert.Empty(run.VendorQuotes);
    }

    [Fact]
    public void ReplacingAGilPromptAtTheSameVendorCannotUseTheOriginalApproval()
    {
        var shape = QuestionShape.FromMacro(@"Purchase <num(lnum2)> <ennoun(Item,3,lnum1,lnum2,1)> for <kilo(lnum3,\,)> gil?");
        var order = new RelicOrder(500, 3, 45);
        var prompt = order.Confirmation([shape], (item, count, cost) => $"Purchase {count} Item{item} for {cost} gil?");
        Assert.True(prompt!.Fits("Purchase 3 Item500 for 135 gil?"));
        Assert.False(prompt.Fits("Purchase 3 Item501 for 135 gil?"));
        Assert.False(prompt.Fits("Purchase 3 Item500 for 136 gil?"));
        Assert.False(prompt.Fits("Purchase 4 Item500 for 135 gil?"));
        Assert.Null(order.Confirmation([], (_, _, _) => "unverified"));
    }

    [Fact]
    public void ARefusedUnconfirmedQuoteRequiresThePlayerAndFreshConsentWithoutResettingSpending()
    {
        var ready = Offer(WithoutBase(), 1500);
        var journey = new RelicJourney { Jobs = [8], Approved = [RelicApproval.From(8, ready)] };
        var stock = Stock(WithoutBase());
        var run = journey.BeginStage(ready, stock);
        run.ScripSpent = 750;
        Assert.True(run.BuyBase(ready, 8, 1500, () => { }, () => true));
        Assert.False(run.CancelUnconfirmedBase(stock, 750));
        Assert.False(run.CancelUnconfirmedBase(stock with { Loaded = false }, 1500));
        Assert.False(run.CancelUnconfirmedBase(Stock(Reading()), 1500));
        run.Pending!.Button = "confirm";
        Assert.False(run.CancelUnconfirmedBase(stock, 1500));
        run.Pending.Button = "order";
        Assert.True(run.CancelUnconfirmedBase(stock, 1500));
        Assert.Null(run.Pending);
        Assert.Equal(750, run.ScripSpent);
        Assert.True(run.NeedsPurchaseApproval(ready));
        Assert.False(run.BuyBase(ready, 8, 1500, () => { }, () => true));
        var revised = Offer(WithoutBase(), 1500, line: Carpenter with { Base = Carpenter.Base with { Cost = 735 } });
        Assert.True(run.ApprovePurchases(revised, revised));
        Assert.True(run.BuyBase(revised, 8, 1500, () => { }, () => true));
    }

    [Fact]
    public void ANewlyStartableClassCannotOrderOrConfirmUntilItsPlanIsApproved()
    {
        var ready = Offer(WithoutBase(), 750);
        var journey = new RelicJourney { Jobs = [8] };
        var run = journey.BeginStage(ready, Stock(WithoutBase()));
        Assert.True(run.NeedsPurchaseApproval(ready));
        Assert.False(run.BuyBase(ready, 8, 750, () => { }, () => true));
        Assert.True(run.ApprovePurchases(ready, ready));
        Assert.True(run.BuyBase(ready, 8, 750, () => { }, () => true));
        Assert.DoesNotContain(ready.Steps(8, run), reason => reason is RelicReason.BaseTool);
        journey.Approved.Clear();
        Assert.False(run.CanConfirmBase(ready, 8, 750));
    }

    [Fact]
    public void APriceChangeBeforeTheOrderInvalidatesConsentEvenAfterRestart()
    {
        var ready = Offer(WithoutBase(), 750);
        var journey = new RelicJourney { Jobs = [8], Approved = [RelicApproval.From(8, ready)] };
        var run = journey.BeginStage(ready, Stock(WithoutBase()));
        run.WithdrawApproval();
        run = JsonConvert.DeserializeObject<RelicRunState>(JsonConvert.SerializeObject(run))!;
        Assert.True(run.NeedsPurchaseApproval(ready));
        Assert.False(run.BuyBase(ready, 8, 750, () => { }, () => true));
    }
}
