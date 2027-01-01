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
    [InlineData(true, true, true)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    public void ATripToAZoneWithoutItsOwnAetheryteMayUseTheAethernet(bool firmament, bool directAetheryte, bool aethernet) =>
        Assert.Equal(aethernet, RelicGuard.UseAethernet(firmament, directAetheryte));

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
    [InlineData(1)]
    [InlineData(3)]
    public void AnUnreadableSavedHandEndsRestoreAndLeavesTheUpdateToThePlayer(int worn)
    {
        var run = new RelicRunState { Delivered = true, Gearset = 3, GearsetTool = 2500 };
        Assert.False(run.NeedsRestore(worn, 0));
        Assert.True(run.ManualGearsetUpdate);
        Assert.False(run.MayRestore(0));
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
    public void A_tool_changing_pages_cannot_disappear_in_a_partial_storage_read()
    {
        var storage = new RelicStorage();
        Assert.True(storage.ObservePages(0, [[38715], [], [], []]));
        Assert.True(storage.Complete(4, [], 0));
        Assert.False(storage.ObservePages(0, [[], null, [], []]));
        Assert.False(storage.Complete(4, [], 0));
        Assert.Contains(38715u, storage.Stored);

        Assert.False(storage.ObservePages(0, [[], []]));
        Assert.False(storage.Complete(4, [], 0));
        Assert.Contains(38715u, storage.Stored);
        Assert.True(storage.ObservePages(0, [[], [38715], [], []]));
        Assert.True(storage.Complete(4, [], 0));
        Assert.True(storage.ObservePages(0, [[], [], [], []]));
        Assert.Empty(storage.Stored);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Seeing_only_the_last_premium_page_is_enough_to_require_both_pages(bool hasTool)
    {
        var storage = new RelicStorage();
        Assert.False(storage.ObservePages(0, [[], [], null, hasTool ? [38715] : []]));
        Assert.False(storage.ObservePages(0, [[], []]));
        Assert.False(storage.Complete(2, [], 0));
        Assert.Equal(hasTool, storage.Stored.Contains(38715u));
        Assert.True(storage.ObservePages(0, [[], [], [], []]));
        Assert.True(storage.Complete(4, [], 0));
        Assert.Empty(storage.Stored);
    }

    [Fact]
    public void A_partial_retainer_view_preserves_positive_evidence_until_every_page_is_read_again()
    {
        var storage = new RelicStorage();
        Assert.True(storage.ObservePages(0, [[], []]));
        Assert.True(storage.ObservePages(11, [[], [38715]]));
        Assert.False(storage.ObservePages(11, [[38716], null]));
        Assert.Contains(38715u, storage.Stored);
        Assert.Contains(38716u, storage.Stored);
        Assert.False(storage.Complete(2, [11], 2));
        Assert.True(storage.ObservePages(11, [[38716], []]));
        Assert.DoesNotContain(38715u, storage.Stored);
        Assert.True(storage.Complete(2, [11], 2));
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
    public void RepeatableCompletionCanUnlockTheShopButNeverCountsAsStoryOrClassProgress()
    {
        var (story, upgrades) = RelicProgress.CompletedQuests([70266, 70267, 70340]);
        Assert.Equal(70266u, Assert.Single(story));
        var line = Carpenter with { Base = Carpenter.Base with { RequiredQuest = 70267 } };
        Assert.NotNull(RelicProgress.Reconcile(line, Coffer, Reading).QuestBlocker);
        var reading = Reading with { Completed = story, CompletedUpgrades = upgrades };
        var offer = RelicProgress.Reconcile(line, Coffer, reading);
        Assert.Null(offer.QuestBlocker);
        Assert.Equal(1, offer.Next?.Stage.Number);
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
    public void ARefusedBaseOrderExplainsTheLimitOrMissingApprovalButAnUnsentPressCanRetry()
    {
        var offer = Offer(Reading);
        var run = new RelicJourney { Jobs = [8], Approved = [RelicApproval.From(8, offer)] }.BeginStage(offer, Stock);
        var reasons = new List<string>();
        var attempts = 0;
        bool Buy(int limit) => run.BuyBase(offer, 8, limit, () => { }, () => { attempts++; return false; }, reasons.Add);
        Assert.False(Buy(750));
        Assert.Empty(reasons);
        Assert.False(Buy(749));
        Assert.Equal(Carpenter.Base.Problem(1000, 749, 0), Assert.Single(reasons));
        run.WithdrawApproval();
        Assert.False(Buy(750));
        Assert.Equal(RelicStatus.PurchaseReminder, reasons[1]);
        Assert.Equal(1, attempts);
        Assert.Null(run.Pending);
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
    public void MissingApprovalOrAnInvalidOrderRefusesTheOrderWithoutSpending()
    {
        var run = ApprovedVendorRun();
        Assert.NotNull(run.Ordered(555, 3, 45));
        Assert.NotNull(run.Ordered(500, 3, 46));
        Assert.NotNull(run.Ordered(500, 0, 45));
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
        Assert.True(run.AllowsOrder(500, 4, 45));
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
        Assert.True(run.AllowsOrder(500, 1, 45));
        Assert.NotNull(run.BlockPurchase(45, 205, 0));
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
    public void TheReceiptAndFailureCleanupHaveIndependentDeadlinesOnBusyFrames()
    {
        var buyer = new object();
        var now = DateTime.UnixEpoch;
        var spending = new VendorSpending();
        spending.Order(500, 7, 2, 45, now, buyer);
        Assert.False(spending.ReceiptExpired(now.AddSeconds(11), buyer));
        Assert.True(spending.ReceiptExpired(now.AddSeconds(12), buyer));
        Assert.False(spending.ReceiptExpired(now.AddSeconds(12), new object()));
        Assert.Equal(500u, spending.PendingFor(buyer));
        var cleanup = new FailureWindowCleanup(17, 42);
        Assert.True(cleanup.Begin(now, 17, 42));
        Assert.False(cleanup.Expired(now.AddSeconds(5)));
        Assert.True(cleanup.Expired(now.AddSeconds(8)));
    }

    [Fact]
    public void OnlyContinuousBusyTimeCountsTowardsTheBuyDeadline()
    {
        var wait = new VendorBuyWait();
        Assert.True(wait.Busy(1000, true));
        Assert.False(wait.Busy(1500, false));
        Assert.True(wait.Busy(5500, true));
        Assert.False(wait.Expired(6000));
        Assert.True(wait.Busy(10499, true));
        Assert.False(wait.Expired(10499));
        Assert.True(wait.Expired(10500));
        Assert.False(wait.Busy(10501, false));
        Assert.False(wait.Expired(10501));
        Assert.True(wait.Busy(11000, true));
        wait.Sent();
        Assert.False(wait.Expired(17000));
    }

    [Fact]
    public void OnlyTheRelicsRecoveryEntryCanBeReviewedOrForgottenWithItsRun()
    {
        var run = ApprovedVendorRun();
        var other = new PendingAction(ActionKind.Purchase, 500, 2, 7, 8, 456, Gil: 90);
        Assert.Null(RelicPurchaseReview.For(run, other));
        Assert.Null(RelicPurchaseReview.For(run, other with { Activity = "orders", Kind = ActionKind.Exchange }));
        var own = other with { Activity = RelicExchange.Owner };
        var restored = JsonConvert.DeserializeObject<PendingAction>(JsonConvert.SerializeObject(own))!;
        var orphan = RelicPurchaseReview.For(run, restored)!;
        Assert.Same(restored, orphan.Recovery);
        Assert.Equal(90, orphan.Cost);
        Assert.False(orphan.Matches(RelicPurchaseReview.For(run, own)));
        Assert.Null(RelicPurchaseReview.For(run, own with { Kind = ActionKind.Delivery }));
        Assert.Null(run.Ordered(new VendorPurchase(500, 2, 45, 7, 123, 42, 110)));
        Assert.Null(RelicPurchaseReview.For(run, other)!.Recovery);
        foreach (var different in new[] { own with { Item = 501 }, own with { Quantity = 1 },
            own with { Before = 6 }, own with { Gil = 91 }, own with { Kind = ActionKind.Exchange } })
            Assert.Null(RelicPurchaseReview.For(run, different)!.Recovery);
        var pending = RelicPurchaseReview.For(run, restored)!;
        Assert.Same(restored, pending.Recovery);
        var seen = pending with { Held = 7, Balance = 20 };
        Assert.Contains("2 × Wool", seen.Describe("Wool"));
        Assert.Contains("90 gil", seen.Describe("Wool"));
        Assert.Contains("7", seen.Describe("Wool"));
        Assert.Contains("110", seen.Describe("Wool"));
        Assert.Contains("20", seen.Describe("Wool"));
        Assert.True(seen.Matches(pending with { Held = 7, Balance = 20 }));
        Assert.False(seen.Matches(seen with { Held = 9 }));
        Assert.False(seen.Matches(seen with { Balance = 110 }));
        Assert.False(seen.Matches(seen with { Recovery = null }));
        Assert.False(seen.Matches(null));
    }

    [Fact]
    public void AStartingToolReviewIdentifiesThePriceAndUnreadableValues()
    {
        var run = new RelicRunState { Pending = new() { Decision = RelicDecision.BuyBase, Incoming = 38715,
            Outgoing = 33913, Price = 750, Before = 900, Button = "confirm" } };
        var review = RelicPurchaseReview.For(run, null)!;
        Assert.Equal(38715u, review.Item);
        var text = review.Describe("Saw");
        Assert.Contains("Saw", text);
        Assert.Contains("750 Purple Scrips", text);
        Assert.Contains("Unknown", text);
        Assert.Contains("900", text);
        Assert.False(review.Matches(RelicPurchaseReview.For(JsonConvert.DeserializeObject<RelicRunState>(
            JsonConvert.SerializeObject(run)), null)));
    }

    [Fact]
    public void AChargeSeenWithUnreadableBagsOrAnOpenWindowCannotBeRefundedLater()
    {
        var vendor = ApprovedVendorRun();
        Assert.Null(vendor.Ordered(new VendorPurchase(500, 2, 45, 7, 123, 42, 110) { ConfirmationAttempted = true }));
        Assert.Equal(PurchaseOutcome.Pending, vendor.SettleConfirmed(null, 20));
        Assert.Equal(PurchaseOutcome.Pending, vendor.SettleConfirmed(7, 110));
        Assert.Equal(160, vendor.GilSpent);

        var offer = Offer(Reading);
        var run = new RelicJourney { Jobs = [8], Approved = [RelicApproval.From(8, offer)] }.BeginStage(offer, Stock);
        Assert.True(run.BuyBase(offer, 8, 750, () => { }, () => true));
        Assert.True(run.Press(run.Pending!, "confirm", () => { }, () => true));
        Assert.Equal(PurchaseOutcome.Pending, run.SettleConfirmedBase(Stock, 250, quiet: false));
        run = JsonConvert.DeserializeObject<RelicRunState>(JsonConvert.SerializeObject(run))!;
        Assert.Equal(PurchaseOutcome.Pending, run.SettleConfirmedBase(Stock, 1000));
        Assert.NotNull(run.ForgetBlocker);
    }

    [Fact]
    public void PlayerCanCancelAnUnconfirmedBaseAfterConsentWasWithdrawn()
    {
        var offer = Offer(Reading);
        var run = new RelicJourney { Jobs = [8], Approved = [RelicApproval.From(8, offer)] }.BeginStage(offer, Stock);
        Assert.True(run.BuyBase(offer, 8, 750, () => { }, () => true));
        run.WithdrawApproval();
        Assert.False(run.CancelUnconfirmedBase(Stock, 250));
        Assert.True(run.CancelUnconfirmedBase(Stock, 1000));
        Assert.Null(run.Pending);
        Assert.True(run.NeedsPurchaseApproval(offer));
    }

    [Fact]
    public void ARejectedBaseCanBeTriedAgainOnlyWithUnchangedLoadedStockAndScrips()
    {
        var offer = Offer(Reading);
        var run = new RelicJourney { Jobs = [8], Approved = [RelicApproval.From(8, offer)] }.BeginStage(offer, Stock);
        Assert.True(run.BuyBase(offer, 8, 750, () => { }, () => true));
        Assert.Equal(PurchaseOutcome.Pending, run.SettleConfirmedBase(Stock, 1000));
        Assert.True(run.Press(run.Pending!, "confirm", () => { }, () => true));
        run = JsonConvert.DeserializeObject<RelicRunState>(JsonConvert.SerializeObject(run))!;
        Assert.Equal(PurchaseOutcome.Pending, run.SettleConfirmedBase(Stock with { Loaded = false }, 1000));
        Assert.Equal(PurchaseOutcome.Pending, run.SettleConfirmedBase(Stock, null));
        Assert.Equal(PurchaseOutcome.NotBought, run.SettleConfirmedBase(Stock, 1000));
        Assert.Null(run.ForgetBlocker);
        Assert.Equal(0, run.ScripSpent);
        Assert.True(run.BuyBase(offer, 8, 750, () => { }, () => true));
        Assert.True(run.Press(run.Pending!, "confirm", () => { }, () => true));
        var gained = Stock with { Slots = [.. Stock.Slots, new(38715, 1, RelicPlace.Chest, 3, 0, Job: 8)] };
        Assert.Equal(PurchaseOutcome.Pending, run.SettleConfirmedBase(gained, 1000));
        Assert.Equal(PurchaseOutcome.Pending, run.SettleConfirmedBase(Stock, 250));
        Assert.Equal(PurchaseOutcome.Pending, run.SettleConfirmedBase(Stock, 1000));
        Assert.NotNull(run.ForgetBlocker);
        Assert.Equal(PurchaseOutcome.Received, run.SettleConfirmedBase(gained, 250));
        Assert.Equal(750, run.ScripSpent);
        Assert.Null(run.ForgetBlocker);
    }

    [Fact]
    public void ARejectedPurchaseAfterYesReturnsGilAndTheQuoteExactlyOnceAfterRestart()
    {
        var run = ApprovedVendorRun();
        var order = new VendorPurchase(500, 2, 45, 7, 123, 42, 110);
        Assert.Null(run.Ordered(order));
        Assert.Equal(PurchaseOutcome.Pending, run.SettleConfirmed(7, 110));
        order.ConfirmationAttempted = true;
        run = JsonConvert.DeserializeObject<RelicRunState>(JsonConvert.SerializeObject(run))!;
        Assert.Equal(PurchaseOutcome.Pending, run.SettleConfirmed(null, 110));
        Assert.Equal(PurchaseOutcome.Pending, run.SettleConfirmed(7, null));
        Assert.Equal(160, run.GilSpent);
        Assert.Equal(PurchaseOutcome.NotBought, run.SettleConfirmed(7, 110));
        Assert.Null(run.PendingVendor);
        Assert.Equal(70, run.GilSpent);
        Assert.Equal(3, run.VendorQuotes[500].Count);
        Assert.True(run.AllowsOrder(500, 4, 45));
        Assert.Equal(PurchaseOutcome.Pending, run.SettleConfirmed(7, 110));
        Assert.Equal(70, run.GilSpent);
    }

    [Theory]
    [InlineData(7, 20)]
    [InlineData(9, 110)]
    [InlineData(9, 19)]
    [InlineData(8, 20)]
    public void APartialVendorReceiptStaysPendingUntilBothChangesAreExact(int held, int gil)
    {
        var run = ApprovedVendorRun();
        Assert.Null(run.Ordered(new VendorPurchase(500, 2, 45, 7, 123, 42, 110) { ConfirmationAttempted = true }));
        Assert.Equal(PurchaseOutcome.Pending, run.SettleConfirmed(held, gil));
        Assert.NotNull(run.ForgetBlocker);
        Assert.Equal(160, run.GilSpent);
        run = JsonConvert.DeserializeObject<RelicRunState>(JsonConvert.SerializeObject(run))!;
        Assert.Equal(PurchaseOutcome.Pending, run.SettleConfirmed(7, 110));
        Assert.Equal(PurchaseOutcome.Received, run.SettleConfirmed(9, 20));
        Assert.Null(run.ForgetBlocker);
        Assert.Equal(160, run.GilSpent);
    }

    [Fact]
    public void TheFinalPurchaseReadRequiresAContinuousQuietWindowAfterTheReceiptTimeout()
    {
        var wait = new RelicSettlement(new object(), 1000);
        Assert.False(wait.Ready(12000, closed: true));
        Assert.False(wait.Ready(13000, closed: true));
        Assert.False(wait.Ready(15999, closed: false));
        Assert.False(wait.Ready(16000, closed: true));
        Assert.False(wait.Ready(18999, closed: true));
        Assert.True(wait.Ready(19000, closed: true));
        Assert.True(wait.Expired(23000));
        Assert.False(wait.Ready(23000, closed: true));

        var afterCleanup = new RelicSettlement(new object(), 0);
        Assert.False(afterCleanup.Ready(20000, closed: true));
        Assert.True(afterCleanup.Ready(23000, closed: true));
        Assert.True(afterCleanup.Expired(30000));
    }

    [Fact]
    public void TheBoundShopperWaitsForBothChangesAndKeepsTheChargeOnTimeout()
    {
        var buyer = new object();
        var now = DateTime.UnixEpoch;
        var spending = new VendorSpending();
        var order = new VendorPurchase(500, 2, 45, 7, 123, 42, 110);
        spending.Order(500, 7, 2, 45, now, buyer);
        Assert.True(spending.ConfirmBound(now, buyer, order, () => { }, () => true));
        Assert.Equal(ExchangeState.Waiting, spending.ReadBound(order, 9, 110, now, buyer));
        Assert.Equal(ExchangeState.Waiting, spending.ReadBound(order, 7, 20, now, buyer));
        Assert.Equal(ExchangeState.Waiting, spending.ReadBound(order, 10, 20, now, buyer));
        Assert.Equal(ExchangeState.Waiting, spending.ReadBound(order, 9, 19, now, buyer));
        Assert.Equal(ExchangeState.Received, spending.ReadBound(order, 9, 20, now, buyer));
        spending.Order(500, 7, 2, 45, now, buyer);
        Assert.Equal(ExchangeState.TimedOut, spending.ReadBound(order, 9, 110, now.AddSeconds(12), buyer));
        Assert.Equal(180, spending.Committed);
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
