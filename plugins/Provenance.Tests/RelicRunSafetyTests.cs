using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Provenance.Core.Logic.Inventory;
using Provenance.Core.Logic.Run;
using Provenance.Core.Logic.Text;
using Provenance.Modules.Relics.Logic;
using Xunit;

namespace Provenance.Tests;

public class RelicRunSafetyTests
{
    private const uint Coffer = 38809;
    private static readonly RelicLine Carpenter = new(8, new(38715, 1770637, 33913, 750, 0),
    [
        new(1, 70267, 1045068, 38715, 38726, 590, [70266], []),
        new(2, 70268, 1045068, 38726, 38737, 620, [70266], []),
        new(3, 70304, 1045068, 38737, 39732, 625, [70266, 70303], []),
    ], null);
    private static readonly RelicReading Reading = new(new HashSet<uint> { 70266 }, new Dictionary<uint, uint>(),
        new Dictionary<uint, int>(), [], true, new Dictionary<uint, int> { [33913] = 1000 });
    private static readonly RelicStock Stock = new(true, [new(2500, 1, RelicPlace.Equipped, 0, 0, Job: 8)], new ItemReservations([]));

    private static RelicStatus Offer(RelicReading reading) =>
        RelicProgress.Reconcile(Carpenter, Coffer, reading).WithPlan(8, Stock, Coffer, scripLimit: 750);

    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 8)]
    public void OnlyALongerRunMovesPastAStoppedClass(int cap, uint next)
    {
        var journey = new RelicJourney { Jobs = [9, 8] };
        var blocked = new RelicStatus(null, [new RelicReason.StoryQuest(70303, false)]);
        var snapshot = new RelicSnapshot(new Dictionary<uint, RelicStatus> { [9] = blocked, [8] = Offer(Reading) },
            new Dictionary<uint, uint>());
        Assert.Equal(next, journey.SelectNext(snapshot, cap, _ => "The Joy of Zoi"));
        Assert.Equal("The Joy of Zoi", journey.Reasons[9]);
        Assert.Equal(0u, journey.SelectNext(snapshot, 1, _ => "The Joy of Zoi"));
    }

    [Theory]
    [InlineData(38726, 0, 2)]
    [InlineData(0, 70267, 1)]
    [InlineData(38715, 70268, 2)]
    [InlineData(0, 0, 3)]
    public void SavedProgressOnlyFillsAGapInTheUpgradeAndJournalEvidence(uint tool, uint quest, int stage)
    {
        var reading = Reading with
        {
            Held = new Dictionary<uint, int> { [tool] = 1 },
            Accepted = new Dictionary<uint, uint> { [quest] = 8 },
            CompletedStages = new Dictionary<uint, int> { [8] = 2 },
        };
        Assert.Equal(stage, RelicProgress.Reconcile(Carpenter, Coffer, reading).Next?.Stage.Number);
    }

    [Theory]
    [InlineData(38726)]
    [InlineData(2500)]
    public void AManuallyChangedSetIsLeftAloneAfterDelivery(uint replacement)
    {
        var journey = new RelicJourney { Jobs = [8] };
        var run = journey.BeginStage(Offer(Reading), Stock);
        run.Gearset = 3;
        run.GearsetTool = run.Previous;
        run.GearsetHands = new() { [3] = run.Previous };
        run.Delivered = true;
        run.ManualGearsetUpdate = true;
        run = JsonConvert.DeserializeObject<RelicRunState>(JsonConvert.SerializeObject(run))!;
        Assert.Equal(0, run.Journey!.Count);
        Assert.False(run.NeedsRestore(1, replacement));
        run.ManualGearsetUpdate = false;
        Assert.False(run.NeedsRestore(1, replacement));
        run.GearsetTool = 2500;
        Assert.True(run.NeedsRestore(1, 2500));
        Assert.False(run.NeedsRestore(3, 2500));
    }

    [Fact]
    public void UnreadStorageNeedsAnExplicitTickForThisPurchaseAtStartAndAtReview()
    {
        var unknown = Reading with { StorageUnknown = true };
        var status = Offer(unknown);
        var route = RelicRoute.Plan([Carpenter], Coffer, unknown, Stock, 1, false, (_, s, _, _) => s, 0, 750);
        Assert.True(route.CheckStorage);
        var known = RelicRoute.Plan([Carpenter], Coffer, Reading, Stock, 1, false, (_, s, _, _) => s, 0, 750);
        Assert.False(known.CheckStorage);
        Assert.False(known.Matches(route));
        var run = known.Start().BeginStage(status, Stock);
        Assert.True(run.NeedsPurchaseApproval(status));
        Assert.False(run.ApprovePurchases(status, status));
        Assert.False(run.BuyBase(status, 8, 750, () => { }, () => true));
        Assert.True(run.ApprovePurchases(status, status, storageConfirmed: true));
        Assert.True(run.BuyBase(status, 8, 750, () => { }, () => true));
        var approved = route.Start(storageConfirmed: true).BeginStage(status, Stock);
        approved = JsonConvert.DeserializeObject<RelicRunState>(JsonConvert.SerializeObject(approved))!;
        Assert.True(approved.BuyBase(status, 8, 750, () => { }, () => true));
        var found = Offer(unknown with { StoredBases = new HashSet<uint> { 38715 } });
        Assert.False(approved.CanConfirmBase(found, 8, 750));
    }

    [Fact]
    public void StorageNeedsEveryPageOfEveryRetainerThisSessionAndKeepsPositiveReads()
    {
        var storage = new RelicStorage();
        storage.Observe(0, 0, []);
        storage.Observe(11, 0, [38715]);
        Assert.Contains(38715u, storage.Stored);
        Assert.False(storage.Complete(1, [11, 12], 1));
        storage.Observe(12, 0, []);
        Assert.True(storage.Complete(1, [11, 12], 1));
        Assert.False(storage.Complete(2, [11, 12], 1));
        Assert.False(storage.Complete(1, [11, 12], 2));
        Assert.False(storage.Complete(1, null, 1));
        storage.Observe(11, 0, []);
        Assert.Empty(storage.Stored);
        Assert.False(new RelicStorage().Complete(1, [11, 12], 1));
    }

    [Fact]
    public void StorageIsOnlyReadForACofferOrAPossiblePurchase()
    {
        Assert.False(RelicProgress.NeedsStorage(Carpenter, Coffer, Reading, 0));
        Assert.True(RelicProgress.NeedsStorage(Carpenter, Coffer, Reading, 750));
        Assert.True(RelicProgress.NeedsStorage(Carpenter, Coffer, Reading with
            { Held = new Dictionary<uint, int> { [Coffer] = 1 } }, 0));
        Assert.False(RelicProgress.NeedsStorage(Carpenter, Coffer, Reading with
            { Held = new Dictionary<uint, int> { [38726] = 1 } }, 750));
        Assert.False(RelicProgress.NeedsStorage(Carpenter, Coffer, Reading with { InventoryLoaded = false }, 750));
    }

    [Fact]
    public void TheShopQuestBlocksOnlyBuyingAndOnlyUntilItIsComplete()
    {
        var line = Carpenter with { Base = Carpenter.Base with { RequiredQuest = 70303 } };
        RelicStatus Buy(RelicReading reading) =>
            RelicProgress.Reconcile(line, Coffer, reading).WithPlan(8, Stock, Coffer, scripLimit: 750);
        var locked = Buy(Reading);
        Assert.Equal(new RelicReason.StoryQuest(70303, false), locked.QuestBlocker);
        Assert.False(locked.CanStart);
        Assert.Null(Buy(Reading with { Held = new Dictionary<uint, int> { [Coffer] = 1 } }).QuestBlocker);
        var unlocked = Buy(Reading with { Completed = new HashSet<uint> { 70266, 70303 } });
        Assert.True(unlocked.CanStart);
        Assert.Equal(line.Base, unlocked.Plan?.Purchase);
    }

    [Fact]
    public void UnexpectedCurrenciesDoNotMakeAnOfferOrHideTheStage()
    {
        Assert.False(RelicPurchase.PurpleScrips(4, 4, crafter: true));
        Assert.False(RelicPurchase.PurpleScrips(3, 2, crafter: true));
        Assert.True(RelicPurchase.PurpleScrips(4, 2, crafter: true));
        Assert.True(RelicPurchase.PurpleScrips(4, 4, crafter: false));
        var unavailable = Carpenter with { Base = Carpenter.Base with { Cost = 0 } };
        var status = RelicProgress.Reconcile(unavailable, Coffer, Reading).WithPlan(8, Stock, Coffer, scripLimit: 750);
        Assert.NotNull(status.Next);
        Assert.Null(status.BaseOffer);
        Assert.False(status.CanStart);
    }

    [Fact]
    public void ASavedLastStageCannotBypassAnUnfinishedStoryQuest()
    {
        var reading = Reading with { CompletedStages = new Dictionary<uint, int> { [8] = 3 } };
        var status = RelicProgress.Reconcile(Carpenter, Coffer, reading);
        Assert.False(status.Complete);
        Assert.Equal(3, status.Next?.Stage.Number);
        Assert.Equal(new RelicReason.StoryQuest(70303, false), status.QuestBlocker);
    }

    [Fact]
    public void AnUnsentOrderCanRetryWithoutLeavingASavedDecisionOrLosingConsent()
    {
        var offer = Offer(Reading);
        var run = new RelicJourney { Jobs = [8], Approved = [RelicApproval.From(8, offer)] }.BeginStage(offer, Stock);
        string? saved = null;
        Assert.False(run.BuyBase(offer, 8, 750, () => saved = JsonConvert.SerializeObject(run), () => false));
        var resumed = JsonConvert.DeserializeObject<RelicRunState>(saved!)!;
        Assert.Null(resumed.Pending);
        Assert.True(resumed.BuyBase(offer, 8, 750, () => { }, () => true));
        Assert.False(resumed.BuyBase(offer, 8, 750, () => { }, () => true));
        Assert.False(resumed.Press(resumed.Pending!, "confirm", () => saved = JsonConvert.SerializeObject(resumed), () => false));
        var unsent = JsonConvert.DeserializeObject<RelicRunState>(saved!)!;
        Assert.Equal("order", unsent.Pending?.Button);
        Assert.True(unsent.CanConfirmBase(offer, 8, 750));
    }

    [Fact]
    public void TheShopListHasOneFiveSecondWaitAndOnlyAFilledMismatchChangesConsent()
    {
        var guard = new RelicGuard();
        guard.BeginVisit(0);
        guard.Step(RelicStep.BaseList, 1000);
        guard.Step(RelicStep.BaseList, 5999);
        Assert.True(guard.CanPress("baseOrder", 5999));
        Assert.Contains("shop list", guard.Timeout(6000, false));
        var offer = Carpenter.Base with { Row = 0 };
        var row = new ExchangeRow(ExchangeShop.Item, 20, 0, 38715, 1, 33913, 750);
        Assert.Equal(BaseRow.Wait, offer.CheckRow(false, null));
        Assert.Equal(BaseRow.Ready, offer.CheckRow(true, row));
        Assert.Equal(BaseRow.Changed, offer.CheckRow(true, null));
        Assert.Equal(BaseRow.Changed, offer.CheckRow(true, row with { Index = 1 }));
        Assert.Equal(BaseRow.Changed, offer.CheckRow(true, row with { Item = 38716 }));
        Assert.Equal(BaseRow.Changed, offer.CheckRow(true, row with { Currency = 33914 }));
        Assert.Equal(BaseRow.Changed, offer.CheckRow(true, row with { Price = 751 }));
    }

    [Fact]
    public void RefusedDirectExchangesNeverReserveARecoveryEntry()
    {
        var row = new ExchangeRow(ExchangeShop.Currency, 20, 0, 38715, 1, 33913, 750);
        var recorded = 0;
        bool Record() { ++recorded; return true; }
        Assert.False(row.PrepareDirect(20, 1, true, Record));
        Assert.False(row.PrepareDirect(21, 1, false, Record));
        Assert.False(row.PrepareDirect(20, 100, false, Record));
        Assert.Equal(0, recorded);
        Assert.False(row.PrepareDirect(20, 1, false, () => false));
        Assert.True(row.PrepareDirect(20, 99, false, Record));
        Assert.Equal(1, recorded);
    }

    private static RelicRunState ApprovedVendorRun()
    {
        var offer = Offer(Reading) with { Purchases = [new(500, 3, 45)] };
        var run = new RelicJourney { Jobs = [8], Approved = [RelicApproval.From(8, offer)] }.BeginStage(offer, Stock);
        run.Quote(500, 3, 45);
        run.GilSpent = 70;
        return run;
    }

    [Fact]
    public void MissingOrInsufficientApprovalRefusesTheOrderWithoutSpending()
    {
        var run = ApprovedVendorRun();
        Assert.NotNull(run.Ordered(555, 3, 45));
        Assert.NotNull(run.Ordered(500, 3, 46));
        Assert.NotNull(run.Ordered(500, 4, 45));
        Assert.True(run.AllowsOrder(500, 3, 45));
        run.Journey!.Approved.Clear();
        Assert.NotNull(run.Ordered(500, 1, 45));
        Assert.Equal(70, run.GilSpent);
    }

    [Fact]
    public void ThePendingOrderCanRebindAndRefundExactlyOnceAfterRestart()
    {
        var run = ApprovedVendorRun();
        Assert.Null(run.Ordered(new VendorPurchase(500, 2, 45, 7, 123, 42)));
        Assert.False(run.AllowsOrder(500, 2, 45));
        Assert.Equal(160, run.GilSpent);
        run = JsonConvert.DeserializeObject<RelicRunState>(JsonConvert.SerializeObject(run))!;
        var order = Assert.IsType<VendorPurchase>(run.PendingVendor);
        Assert.NotNull(run.ForgetBlocker);
        var prompt = order.Bind((item, count, price) => QuestionShape.Exact($"Buy {count} of {item} for {price * count}?"));
        Assert.True(prompt!.Fits("Buy 2 of 500 for 90?"));
        Assert.False(prompt.Fits("Buy 2 of 500 for 91?"));
        Assert.True(order.CanDecline(123, 42, 7, 9));
        Assert.False(order.CanDecline(124, 42, 7, 9));
        Assert.False(order.CanDecline(123, 43, 7, 9));
        Assert.False(order.CanDecline(123, 42, 9, 9));
        order.Dialog = 9;
        Assert.False(order.CanDecline(123, 42, 7, 10));
        Assert.True(run.SettleVendor(refunded: true));
        Assert.False(run.SettleVendor(refunded: true));
        Assert.Null(run.ForgetBlocker);
        Assert.True(run.AllowsOrder(500, 3, 45));
        Assert.False(run.AllowsOrder(500, 4, 45));
        Assert.Equal(3, run.VendorQuotes[500].Count);
        Assert.Equal(70, run.GilSpent);
    }

    [Fact]
    public void AConfirmationAttemptDoesNotRefundOrPermitAnotherOrder()
    {
        var run = ApprovedVendorRun();
        var order = new VendorPurchase(500, 3, 45, 7, 123, 42);
        Assert.Null(run.Ordered(order));
        order.ConfirmationAttempted = true;
        run = JsonConvert.DeserializeObject<RelicRunState>(JsonConvert.SerializeObject(run))!;
        Assert.False(run.PendingVendor!.CanDecline(123, 42, 7, 9));
        Assert.False(run.SettleVendor(refunded: true));
        Assert.NotNull(run.ForgetBlocker);
        Assert.True(run.SettleVendor(refunded: false));
        Assert.Null(run.ForgetBlocker);
        Assert.False(run.AllowsOrder(500, 1, 45));
        Assert.Equal(205, run.GilSpent);
        run.Pending = new() { Decision = RelicDecision.BuyBase, Button = "confirm" };
        Assert.NotNull(run.ForgetBlocker);
    }

    [Fact]
    public void AShopMismatchOnlyLogsTextForPurchaseShapes()
    {
        var shape = QuestionShape.Of("Purchase ", null, " for ", null, " gil?");
        Assert.Equal("Purchase 2 wool for 90 gil?", VendorPurchase.Describe("Purchase 2 wool for 90 gil?", [shape]));
        Assert.Equal("other (6 chars)", VendorPurchase.Describe("player", [shape]));
        Assert.Equal("other (0 chars)", VendorPurchase.Describe(null, [shape]));
    }

    [Fact]
    public void ABusyBuyMomentCanRetryOnlyUntilTheOriginalDeadline()
    {
        var wait = new VendorBuyWait();
        Assert.True(wait.Busy(1000, true));
        Assert.False(wait.Busy(1500, false));
        Assert.True(wait.Busy(5500, true));
        Assert.False(wait.Expired(5999));
        Assert.True(wait.Expired(6000));
        wait.Sent();
        Assert.False(wait.Expired(12000));
    }

    [Fact]
    public void AnUnsentYesIsStillDeclinableAndAManualRefundNeedsUnchangedGil()
    {
        var buyer = new object();
        var spending = new VendorSpending();
        var now = DateTime.UtcNow;
        var order = new VendorPurchase(500, 2, 45, 7, 123, 42, 110);
        spending.Order(500, 7, 2, 45, now, buyer);
        var saved = new List<bool>();
        void Save() => saved.Add(order.ConfirmationAttempted);
        Assert.False(spending.ConfirmBound(now, buyer, order, Save, () => false));
        Assert.Equal(new[] { true, false }, saved);
        Assert.True(spending.CanDecline(buyer));
        Assert.True(order.CanDecline(123, 42, 7, 9));
        Assert.True(order.CanRefund(7, 110));
        Assert.False(order.CanRefund(7, 20));
        Assert.False(order.CanRefund(9, 110));
        Assert.True(spending.ConfirmBound(now, buyer, order, Save, () => true));
        Assert.False(spending.CanDecline(buyer));
        Assert.False(order.CanRefund(7, 110));
        Assert.False(spending.ConfirmBound(now, buyer, order, Save, () => true));
    }

    [Fact]
    public void AnAmbiguousVendorClickCannotBeRepeatedOrRefundedAfterRestart()
    {
        var run = ApprovedVendorRun();
        var order = new VendorPurchase(500, 2, 45, 7, 123, 42, 110) { Dialog = 9 };
        Assert.Null(run.Ordered(order));
        var buyer = new object();
        var spending = new VendorSpending();
        var now = DateTime.UtcNow;
        spending.Order(500, 7, 2, 45, now, buyer);
        string? saved = null;
        Assert.Throws<InvalidOperationException>(() => spending.ConfirmBound(now, buyer, order,
            () => saved = JsonConvert.SerializeObject(run), () => throw new InvalidOperationException()));
        var resumed = JsonConvert.DeserializeObject<RelicRunState>(saved!)!;
        Assert.Equal((ushort)9, resumed.PendingVendor?.Dialog);
        Assert.False(resumed.SettleVendor(refunded: true));
        Assert.False(spending.ConfirmBound(now, buyer, order, () => { }, () => true));
    }

    [Fact]
    public void AnUnfilledCurrencyIndexArrayDoesNotProveAPriceChange()
    {
        var seen = new bool[2];
        Assert.True(ExchangeRow.IndexReady(seen, 0, 38715, 38715));
        Assert.False(seen[1]);
        Assert.False(ExchangeRow.IndexReady(seen, 0, 38715, 38715));
        Assert.False(ExchangeRow.IndexReady(seen, 1, 38715, 38716));
        Assert.True(ExchangeRow.IndexReady(seen, 1, 38716, 38716));
    }

    [Fact]
    public void ANewerRetainerDepositRulesOutAPurchaseButCacheAloneNeverProvesEmptyPages()
    {
        var storage = new RelicStorage();
        var now = DateTime.UtcNow.AddSeconds(1);
        storage.Observe(0, 0, []);
        storage.ObserveCache(11, DateTime.MinValue, [38715]);
        Assert.Empty(storage.Stored);
        storage.ObserveCache(11, now, [38715]);
        Assert.Contains(38715u, storage.Stored);
        Assert.False(storage.Complete(1, [11], 1));
        storage.Observe(11, 0, []);
        storage.ReadRetainer(11, now.AddSeconds(1));
        storage.ObserveCache(11, now, [38715]);
        Assert.Empty(storage.Stored);
        Assert.True(storage.Complete(1, [11], 1));
        storage.ObserveCache(11, now.AddSeconds(2), [38715]);
        storage.ObserveCache(11, now.AddSeconds(3), []);
        Assert.Contains(38715u, storage.Stored);
    }
}
