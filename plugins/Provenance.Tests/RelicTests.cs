using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Inventory;
using Provenance.Core.Logic.Planning;
using Provenance.Modules.Relics.Logic;
using Xunit;

namespace Provenance.Tests;

public class RelicTests
{
    // Quinnana, CollectablesShop 3866631. Refine 158 / reward 53, group 60, slot 0.
    private static readonly RelicCollectable Chair = new(38756, new(540, 900, 0, 1, 3, 0));
    private static readonly uint[] Opening = [70000, 69139, 69191, 70266];
    private static readonly RelicLine Carpenter = new(8, new(38715, 1770637, 33913, 750, 0),
    [
        new(1, 70267, 1045068, 38715, 38726, 590, Opening,
            [new(38772, 60, [Chair with { Recipe = new(35401, false, [new(38748, 1)], new(38748, 1770637, 33913, 25, 70266)) }])]),
    ], null);
    private static readonly RelicLine Miner = new(16, new(38723, 1770638, 33914, 750, 0),
        [new(1, 70267, 1045068, 38723, 38734, 590, Opening, [])], null);
    private static readonly RelicLine CarpenterThroughStageThree = Carpenter with
    {
        Stages =
        [
            .. Carpenter.Stages,
            new(2, 70268, 1045068, 38726, 38737, 620, Opening, []),
            new(3, 70304, 1045068, 38737, 39732, 625, [.. Opening, 70303], []),
        ],
    };

    [Fact]
    public void AFailedRelicReadLeavesTheOtherCataloguePartsAvailable()
    {
        var parts = new CatalogParts();
        var errors = new List<Exception>();
        var failure = new InvalidDataException("Broken tool chain");
        parts.Read(typeof(string), () => "Logbook");
        parts.Read(typeof(RelicLine), () => throw failure, errors.Add);
        parts.Read(typeof(int[]), () => new[] { 42 });

        Assert.Same(failure, Assert.Single(errors));
        Assert.Null(parts.Find<RelicLine>());
        Assert.Equal("Logbook", parts.Find<string>());
        Assert.Equal(42, Assert.Single(parts.Find<int[]>()!));
        Assert.Throws<InvalidDataException>(() => parts.Read(typeof(object), () => throw failure));
        Assert.Throws<OutOfMemoryException>(() => parts.Read(typeof(RelicLine), () => throw new OutOfMemoryException(), errors.Add));
        Assert.Single(errors);
    }

    [Fact]
    public void ALogFailureCannotBreakTheCatalogueOrEscapeTheObserver()
    {
        static void UnavailableLog(Exception error) => throw new IOException("Log unavailable", error);
        var parts = new CatalogParts();
        parts.Read(typeof(RelicLine), () => throw new InvalidDataException(), UnavailableLog);
        Assert.Null(parts.Find<RelicLine>());

        var observer = new RelicObserver(() => throw new InvalidOperationException(), () => null, UnavailableLog);
        observer.Observe(visit: 1, now: 0);
        Assert.True(observer.Failed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // An earlier observer failed while the page was closed.
    public void AnObserverFaultIsLoggedOnceAndReadingResumesOnlyAfterReopening(bool sawClose)
    {
        var reads = 0;
        var errors = new List<Exception>();
        var failure = new InvalidOperationException("Journal read failed");
        var checks = 0;
        var observer = new RelicObserver(() => { ++checks; return 1; }, () =>
        {
            if (++reads == 1) throw failure;
            return null;
        }, errors.Add);

        observer.Observe(visit: null, now: 0);
        Assert.Equal(0, reads);
        observer.Observe(visit: 1, now: 3000);
        var checksAtFault = checks;
        observer.Observe(visit: 1, now: 60000);
        Assert.True(observer.Failed);
        Assert.Equal(1, reads);
        Assert.Same(failure, Assert.Single(errors));

        if (sawClose) observer.Observe(visit: null, now: 61000);
        Assert.Equal(checksAtFault, checks);
        Assert.Equal(1, reads);
        observer.Observe(visit: 2, now: 62000);
        observer.Observe(visit: 2, now: 65000);
        Assert.False(observer.Failed);
        Assert.Equal(2, reads);
        Assert.Single(errors);
    }

    [Fact]
    public void LoggingBackInWhileRelicsIsClosedWaitsForTheJournalEvenOnTheSameCharacter()
    {
        ulong character = 42;
        var reads = 0;
        var errors = new List<Exception>();
        var snapshot = new RelicSnapshot(new Dictionary<uint, RelicStatus>(), new Dictionary<uint, uint>());
        var observer = new RelicObserver(() => character, () => { ++reads; return snapshot; }, errors.Add);
        observer.Observe(visit: 1, now: 0);
        observer.Observe(visit: 1, now: 3000);
        Assert.Equal(1, reads);
        Assert.Same(snapshot, observer.Latest(3000));
        character = 0;
        observer.Observe(visit: null, now: 5000);
        Assert.Null(observer.Latest(5000));
        character = 42;
        observer.Observe(visit: 2, now: 10000);
        Assert.Equal(1, reads);
        observer.Observe(visit: 2, now: 13000);
        Assert.Equal(2, reads);
        Assert.Null(observer.Latest(16000));
        Assert.Empty(errors);
    }

    private static readonly RelicSlot Coffer = new(38809, 1, RelicPlace.Bag, 1, 0);
    private static readonly RelicSlot Parts = new(38772, 60, RelicPlace.Bag, 1, 1);
    private static readonly RelicSlot Spare = new(2500, 1, RelicPlace.Equipped, 0, 0, Job: 8);
    private static readonly RelicSlot Saw = new(38715, 1, RelicPlace.Chest, 3, 0, Job: 8);
    private static RelicStock Stock(params RelicSlot[] slots) => new(true, slots, new ItemReservations([]));

    [Fact]
    public void QuinnanasScripBaseCannotBeBoughtWithAnyGilAllowance()
    {
        var reading = new RelicReading(Opening.ToHashSet(), new Dictionary<uint, uint>(),
            new Dictionary<uint, int> { [38772] = 60 }, [], true, new Dictionary<uint, int> { [33913] = 4000 });
        var stock = Stock(Spare, Parts);
        var status = RelicProgress.Reconcile(Carpenter, 38809, reading).WithPlan(8, stock, 38809);
        Assert.Contains(new RelicReason.BaseTool(38715, false), status.Missing);
        Assert.False(status.WithProduction(Plan.Empty, [], 0, 0).CanStart);
        Assert.False(status.WithProduction(Plan.Empty, [], 99999999, 0).CanStart);
        var step = Carpenter.Base.Instruction("Splendorous Saw", "Quinnana", "Purple Crafters’ Scrips");
        Assert.Contains("Splendorous Saw", step);
        Assert.Contains("750 Purple Crafters’ Scrips", step);
        Assert.Contains("Quinnana", step);

        var held = new Dictionary<uint, int> { [38772] = 60, [38715] = 1 };
        var acquired = Stock(Spare, Parts, Saw);
        Assert.True(RelicProgress.Reconcile(Carpenter, 38809, reading with { Held = held }).WithPlan(8, acquired, 38809).CanStart);
    }

    [Fact]
    public void TheCofferMustStillBeTheFixedOneTimeReward()
    {
        Assert.True(RelicProgress.IsCofferReward(false, 1, 38809));
        Assert.False(RelicProgress.IsCofferReward(true, 1, 38809));
        Assert.False(RelicProgress.IsCofferReward(false, 6, 38809));
        Assert.False(RelicProgress.IsCofferReward(false, 1, 38808));
    }

    [Fact]
    public void AcceptedFirstUpgradeWithoutAReadableBaseUsesTheBagCoffer()
    {
        var reading = new RelicReading(Opening.ToHashSet(), new Dictionary<uint, uint> { [70267] = 8 },
            new Dictionary<uint, int> { [38809] = 1, [38772] = 60 }, [], true, new Dictionary<uint, int>());
        var stock = Stock(Coffer, Spare, Parts);
        var status = RelicProgress.Reconcile(Carpenter, 38809, reading).WithPlan(8, stock, 38809);
        Assert.True(status.CanStart);
        Assert.Equal(38809u, status.Plan!.Coffer);
        Assert.Contains(new RelicReason.BaseTool(38715, true), status.Missing);
        var hint = Assert.Single(status.Steps(8, null).OfType<RelicReason.CheckStorage>());
        var text = hint.Instruction("Splendorous Coffer");
        Assert.Contains("retainers", text);
        Assert.Contains("saddlebags", text);
        Assert.Contains("Splendorous Coffer", text);
        Assert.DoesNotContain(status.Missing, reason => reason is RelicReason.PreviousTool or RelicReason.StageQuest);
    }

    [Fact]
    public void AcceptedFirstUpgradeWithAReadableBaseNeverUsesTheCoffer()
    {
        var reading = new RelicReading(Opening.ToHashSet(), new Dictionary<uint, uint> { [70267] = 8 },
            new Dictionary<uint, int> { [38809] = 1, [38772] = 60, [38715] = 1 }, [], true, new Dictionary<uint, int>());
        var stock = Stock(Coffer, Spare, Parts, Saw);
        var status = RelicProgress.Reconcile(Carpenter, 38809, reading).WithPlan(8, stock, 38809);
        Assert.True(status.CanStart);
        Assert.Equal(0u, status.Plan!.Coffer);
        Assert.DoesNotContain(status.Missing, reason => reason is RelicReason.BaseTool);
    }

    [Fact]
    public void AStartingToolInLoadedStoragePreventsCofferUseUntilRetrieved()
    {
        var reading = new RelicReading(Opening.ToHashSet(), new Dictionary<uint, uint> { [70267] = 8 },
            new Dictionary<uint, int> { [38809] = 1, [38772] = 60 }, [], true, new Dictionary<uint, int>(),
            StoredBases: new HashSet<uint> { 38715 });
        var status = RelicProgress.Reconcile(Carpenter, 38809, reading).WithPlan(8, Stock(Coffer, Spare, Parts), 38809);
        Assert.False(status.CanStart);
        Assert.Null(status.Plan);
        Assert.Contains(new RelicReason.PreviousTool(38715), status.Missing);
        Assert.Contains(new RelicReason.CheckStorage(Stored: true), status.Missing);
        Assert.DoesNotContain(status.Missing, reason => reason is RelicReason.BaseTool);
    }

    [Fact]
    public void FirstClassWithOpenGatesCanStartWithItsOneBagCofferAndASpare()
    {
        var stock = Stock(Spare, Coffer, Parts);
        var reading = new RelicReading(Opening.ToHashSet(), new Dictionary<uint, uint>(),
            new Dictionary<uint, int> { [38809] = 1, [38772] = 60 }, [], true, new Dictionary<uint, int>());
        var first = RelicProgress.Reconcile(Carpenter, 38809, reading);
        var ready = first.WithPlan(8, stock, 38809);
        Assert.True(ready.CanStart);
        Assert.Equal(38809u, ready.Plan!.Coffer);
        Assert.Equal(2500u, ready.Plan.Spare);
        Assert.False(ready.ReadyToHandIn);

        Assert.False(first.WithPlan(8, Stock(Coffer, Parts), 38809).CanStart);
        Assert.False(first.WithPlan(8, Stock(Spare, Parts), 38809).CanStart);
        Assert.False(first.WithPlan(8, Stock(Spare, Parts, Coffer with { Place = RelicPlace.Chest }), 38809).CanStart);
        Assert.False(first.WithPlan(8, stock with { Loaded = false }, 38809).CanStart);
        Assert.False(RelicProgress.Reconcile(Carpenter, 38809, reading, first: false).WithPlan(8, stock, 38809).CanStart);
        stock.Reservations.Reserve("other", 38809, false, 1, DateTime.UnixEpoch);
        Assert.False(first.WithPlan(8, stock, 38809).CanStart);
    }

    [Fact]
    public void ConsentNamesCofferClassAndPlannedGilPurchasesAndRejectsChangedStock()
    {
        var reading = new RelicReading(Opening.ToHashSet(), new Dictionary<uint, uint>(),
            new Dictionary<uint, int> { [38809] = 1, [38748] = 20 }, [], true, new Dictionary<uint, int>());
        var material = new RelicSlot(38748, 20, RelicPlace.Bag, 1, 1);
        var stock = Stock(Coffer, Spare, material);
        var status = RelicProgress.Reconcile(Carpenter, 38809, reading).WithPlan(8, stock, 38809, produce: true);
        var vendor = new Plan(new() { [400] = new() { ItemId = 400, Supply = Supply.Vendor, Needed = 3, VendorUnitPrice = 80 } }, [], []);
        var ready = status.WithProduction(vendor, [], 240, 0);
        Assert.True(ready.CanStart);
        var text = ready.Consent("Carpenter", id => id switch
        {
            38809 => "Splendorous Coffer", 38715 => "Splendorous Saw", 38726 => "Augmented Splendorous Saw",
            400 => "Lumber", _ => throw new ArgumentOutOfRangeException(nameof(id)),
        });
        Assert.Contains("Splendorous Coffer", text);
        Assert.Contains("Carpenter", text);
        Assert.Contains("Splendorous Saw", text);
        Assert.Contains("Augmented Splendorous Saw", text);
        Assert.Contains("Lumber", text);
        Assert.Contains("240", text);
        Assert.True(ready.MatchesConsent(ready));
        Assert.False(ready.MatchesConsent(status));
        var held = new Dictionary<uint, int> { [38715] = 1, [38748] = 20 };
        var acquired = Stock(Spare, material, Saw);
        var withoutCoffer = RelicProgress.Reconcile(Carpenter, 38809, reading with { Held = held })
            .WithPlan(8, acquired, 38809, produce: true).WithProduction(vendor, [], 240, 0);
        Assert.True(withoutCoffer.CanStart);
        Assert.False(ready.MatchesConsent(withoutCoffer));
    }

    [Fact]
    public void ResumeCannotAddAnUnnamedPurchaseEvenWithinTheGilLimit()
    {
        var vendor = new Plan(new() { [400] = new() { ItemId = 400, Supply = Supply.Vendor, Needed = 2, VendorUnitPrice = 80 } }, [], []);
        var changed = new Plan(new() { [401] = new() { ItemId = 401, Supply = Supply.Vendor, Needed = 1, VendorUnitPrice = 20 } }, [], []);
        var status = new RelicStatus(null, []);
        var approved = status.WithProduction(vendor, [], 500, 0);
        var state = new RelicRunState { ApprovedVendorItems = approved.VendorItems.ToHashSet() };
        var saved = Newtonsoft.Json.JsonConvert.SerializeObject(state);
        var resumed = Newtonsoft.Json.JsonConvert.DeserializeObject<RelicRunState>(saved)!;

        Assert.True(resumed.Approves(approved));
        Assert.True(resumed.Approves(status));
        Assert.False(resumed.Approves(status.WithProduction(changed, [], 500, 0)));
        Assert.False(new RelicRunState().Approves(approved));
    }

    [Fact]
    public void ContinueOnAnOlderRunRequiresApprovalOfTheDisplayedPurchasesOnce()
    {
        var saved = Newtonsoft.Json.JsonConvert.DeserializeObject<RelicRunState>(
            """{"Job":8,"Previous":38715,"Tool":38726,"Quest":70267,"GilSpent":25}""")!;
        var reading = new RelicReading(Opening.ToHashSet(), new Dictionary<uint, uint> { [70267] = 8 },
            new Dictionary<uint, int> { [38715] = 1, [38748] = 20 }, [], true, new Dictionary<uint, int>());
        var stock = Stock(Saw, Spare, new RelicSlot(38748, 20, RelicPlace.Bag, 1, 1));
        var status = RelicProgress.Reconcile(Carpenter, 38809, reading).WithPlan(8, stock, 38809, saved, produce: true);
        RelicStatus Preview(int count, uint price = 80) => status.WithProduction(new Plan(new()
            { [400] = new() { ItemId = 400, Supply = Supply.Vendor, Needed = count, VendorUnitPrice = price } }, [], []),
            [], 500, 0, saved.GilSpent);
        var shown = Preview(2);
        Assert.False(saved.Approves(shown));
        Assert.False(saved.NeedsPurchaseApproval(status));
        Assert.True(saved.NeedsPurchaseApproval(shown));
        Assert.Equal(475, saved.GilLeft(500, 0));
        var text = shown.Consent("Carpenter", id => id == 400 ? "Lumber" : $"Tool {id}", continuing: true);
        Assert.StartsWith("Approve the purchase list again to continue.", text);
        Assert.Contains("2 × Lumber for 160 gil", text);
        Assert.False(saved.ApprovePurchases(Preview(3), shown));
        Assert.False(saved.ApprovePurchases(Preview(2, 85), shown));
        Assert.False(saved.ApprovePurchases(Preview(2) with { ProductionProblems = ["Over limit"] }, shown));
        Assert.Empty(saved.ApprovedVendorItems);
        Assert.True(saved.ApprovePurchases(Preview(2), shown));

        var resumed = Newtonsoft.Json.JsonConvert.DeserializeObject<RelicRunState>(Newtonsoft.Json.JsonConvert.SerializeObject(saved))!;
        Assert.True(resumed.Approves(shown));
        Assert.False(resumed.NeedsPurchaseApproval(shown));
        Assert.Equal(25, resumed.GilSpent);
    }

    [Fact]
    public void CofferNeedsTheConsentedClassAndBothInventoryChangesEvenOnResume()
    {
        var stock = Stock(Coffer, Spare, Parts);
        var reading = new RelicReading(Opening.ToHashSet(), new Dictionary<uint, uint>(),
            new Dictionary<uint, int> { [38809] = 1, [38772] = 60 }, [], true, new Dictionary<uint, int>());
        var ready = RelicProgress.Reconcile(Carpenter, 38809, reading).WithPlan(8, stock, 38809);
        var stage = Carpenter.Stages[0];
        var run = new RelicRunState { Job = 8, Previous = 38715, Tool = 38726, Quest = 70267 };
        var presses = 0;
        var saved = "";
        bool Open(uint current = 8, bool enabled = true) => run.OpenCoffer(ready, current, enabled,
            () => saved = Newtonsoft.Json.JsonConvert.SerializeObject(run), item =>
            {
                Assert.NotEmpty(saved);
                Assert.Equal(38809u, item);
                ++presses;
                return true;
            });

        Assert.False(Open()); // A saved exchange without explicit coffer consent.
        run.Coffer = 38809;
        Assert.False(Open(9));
        Assert.False(Open(enabled: false));
        Assert.True(Open());
        Assert.False(Open());
        run = Newtonsoft.Json.JsonConvert.DeserializeObject<RelicRunState>(saved)!;
        var pending = Assert.IsType<RelicPending>(run.Pending);
        Assert.False(Open());
        Assert.DoesNotContain(ready.Steps(8, run), reason => reason is RelicReason.BaseTool);
        foreach (var lines in new[] { new[] { Carpenter, Miner }, new[] { Miner, Carpenter } })
        {
            var snapshot = RelicProgress.Snapshot(lines, 38809, reading);
            Assert.All(snapshot.Classes, pair => Assert.DoesNotContain(pair.Value.Steps(pair.Key, run),
                reason => reason is RelicReason.BaseTool or RelicReason.CofferForOtherClass or RelicReason.CheckStorage));
        }
        var equipped = reading with { Held = new Dictionary<uint, int> { [38723] = 1, [38809] = 1 } };
        Assert.Contains(new RelicReason.StageQuest(70267, null), RelicProgress.Reconcile(Miner, 38809, equipped).Steps(16, run));
        var delayed = reading with { Held = new Dictionary<uint, int> { [38772] = 60 } };
        var waiting = RelicProgress.Reconcile(Carpenter, 38809, delayed);
        Assert.DoesNotContain(waiting.Steps(8, run), reason => reason is RelicReason.BaseTool or RelicReason.CheckStorage);
        Assert.Contains(waiting.Steps(8, null), reason => reason is RelicReason.BaseTool);
        var after = Stock(Spare, Parts, Saw);
        Assert.Equal(Receipt.Wait, pending.Check(stage, stock, 8, null, coffer: 38809));
        Assert.Equal(Receipt.Wait, pending.Check(stage, Stock(Spare, Parts), 8, null, coffer: 38809));
        Assert.Equal(Receipt.Wait, pending.Check(stage, Stock(Coffer, Saw), 8, null, coffer: 38809));
        Assert.Equal(Receipt.Pause, pending.Check(stage, Stock(Saw with { Job = 9 }), 8, null, resume: true, coffer: 38809));
        Assert.Equal(Receipt.Pause, pending.Check(stage, Stock(Saw, Saw), 8, null, resume: true, coffer: 38809));
        Assert.Equal(Receipt.Pause, pending.Check(stage, after with { Loaded = false }, 8, null, resume: true, coffer: 38809));
        Assert.Equal(Receipt.Pause, pending.Check(stage, after, 8, null, resume: true, coffer: 38808));
        Assert.Equal(Receipt.Confirmed, pending.Check(stage, after, 8, null, resume: true, coffer: 38809));
        run.Pending = null;
        Assert.False(Open());
        Assert.Equal(1, presses);
    }

    [Fact]
    public void RefusedOrTimedOutCofferUseHandsOpeningBackToTheChosenClass()
    {
        var reading = new RelicReading(Opening.ToHashSet(), new Dictionary<uint, uint>(),
            new Dictionary<uint, int> { [38809] = 1, [38772] = 60 }, [], true, new Dictionary<uint, int>());
        var ready = RelicProgress.Reconcile(Carpenter, 38809, reading).WithPlan(8, Stock(Coffer, Spare, Parts), 38809);
        var run = new RelicRunState { Job = 8, Previous = 38715, Tool = 38726, Quest = 70267, Coffer = 38809 };
        const string expected = "The coffer couldn't be opened. Open it yourself on Carpenter, then press Continue.";
        static string ClassName(uint job) => job == 8 ? "Carpenter" : throw new ArgumentOutOfRangeException(nameof(job));
        var guard = new RelicGuard();
        guard.Enter(0, 10000);
        var timeout = Assert.IsType<string>(guard.Timeout(10000, choosing: false));
        Assert.Equal(timeout, run.DeadlineStop(RelicPhase.Accept, timeout, ClassName));
        Assert.Equal(expected, run.DeadlineStop(RelicPhase.Check, timeout, ClassName));
        run.Coffer = 38809;
        Assert.Equal(expected, run.DeadlineStop(RelicPhase.ChangeClass, timeout, ClassName));
        Assert.Equal(0u, run.Coffer);

        run.Coffer = 38809;
        var attempts = 0;
        Assert.False(run.OpenCoffer(ready, 8, true, () => { }, _ => { attempts++; return false; }));
        Assert.Equal(1, attempts);
        Assert.Null(run.Pending);
        Assert.Equal(expected, run.CofferFailed(ClassName(run.Job)));
        Assert.Equal(0u, run.Coffer);
        Assert.False(ready.WithPlan(8, Stock(Coffer, Spare, Parts), 38809, run).CanStart);

        var after = reading with { Held = new Dictionary<uint, int> { [38715] = 1, [38772] = 60 } };
        Assert.True(RelicProgress.Reconcile(Carpenter, 38809, after).WithPlan(8, Stock(Saw, Spare, Parts), 38809, run).CanStart);
    }

    [Fact]
    public void MissingStoryNamesThePlayersQuestAndKeepsTheCofferClosedUntilItIsDone()
    {
        var story = Opening.SkipLast(1).ToHashSet();
        var journal = new Dictionary<uint, uint> { [70266] = 8 };
        var reading = new RelicReading(story, journal, new Dictionary<uint, int> { [38809] = 1, [38772] = 60 },
            [], true, new Dictionary<uint, int>());
        var stock = Stock(Coffer, Spare, Parts);
        RelicStatus Read() => RelicProgress.Reconcile(Carpenter, 38809, reading).WithPlan(8, stock, 38809);
        Assert.False(Read().CanStart);
        var step = Assert.IsType<RelicReason.StoryQuest>(Read().QuestBlocker);
        Assert.Equal(70266u, step.Quest);
        Assert.Contains("An Original Improvement", step.Instruction("An Original Improvement", "Chora-Zoi"));
        Assert.DoesNotContain(Read().Steps(8, null), reason => reason is RelicReason.BaseTool or RelicReason.StageQuest);
        journal.Clear();
        Assert.False(Read().CanStart);
        story.Add(70266);
        Assert.True(Read().CanStart);
    }

    [Theory]
    [InlineData(70267, 9)]
    [InlineData(70268, 9)]
    [InlineData(70340, 0)]
    public void AnotherOrUnknownClassBlocksSetupEvenAtADifferentStage(uint quest, uint job)
    {
        var journal = new Dictionary<uint, uint> { [quest] = job };
        var reading = new RelicReading(Opening.ToHashSet(), journal,
            new Dictionary<uint, int> { [38715] = 1, [38772] = 60 }, [], true, new Dictionary<uint, int>());
        var stock = Stock(Saw, Spare, Parts);
        RelicStatus Read() => RelicProgress.Reconcile(Carpenter, 38809, reading).WithPlan(8, stock, 38809);
        Assert.False(Read().CanStart);
        Assert.Equal(new RelicReason.StageQuest(quest, job), Read().QuestBlocker);
        Assert.Equal(job, journal[quest]);
        journal.Clear();
        Assert.True(Read().CanStart);
    }

    [Fact]
    public void TheCofferSkipsAnUnderlevelClassAndNamesTheReadyClassBeforeBuying()
    {
        var reading = new RelicReading(Opening.ToHashSet(), new Dictionary<uint, uint>(),
            new Dictionary<uint, int> { [38809] = 1, [38772] = 60 }, [], true, new Dictionary<uint, int>());
        var stock = Stock(Coffer, Spare, Spare with { Item = 2501, Job = 16, Place = RelicPlace.Chest }, Parts);
        var classes = RelicProgress.Snapshot([Miner, Carpenter], 38809, reading,
            (job, status) => status.WithClass(job == 16 ? 89 : 90, true).WithPlan(job, stock, 38809)).Classes;
        var ready = classes[8];
        Assert.True(ready.CanStart);
        Assert.Equal(38809u, ready.Plan!.Coffer);
        Assert.Contains("90", classes[16].ClassProblem);
        Assert.DoesNotContain(classes[16].Missing, reason => reason is RelicReason.Scrips or RelicReason.CurrencyUnknown);
        var step = Assert.Single(classes[16].Steps(16, null).OfType<RelicReason.CofferForOtherClass>());
        Assert.Equal(8u, step.Job);
        var text = step.Instruction("Splendorous Coffer", "Carpenter", "Splendorous Pickaxe");
        Assert.StartsWith("Open Splendorous Coffer as Carpenter", text);
        Assert.Contains("or buy Splendorous Pickaxe", text);
        Assert.DoesNotContain("Quinnana", text);
    }

    [Fact]
    public void TheCofferGoesToAReadyClassWhenTheFirstLacksASpare()
    {
        var reading = new RelicReading(Opening.ToHashSet(), new Dictionary<uint, uint>(),
            new Dictionary<uint, int> { [38809] = 1, [38772] = 60 }, [], true, new Dictionary<uint, int>());
        var stock = Stock(Coffer, Spare, Parts);
        var snapshot = RelicProgress.Snapshot([Miner, Carpenter], 38809, reading,
            prepare: (job, status) => status.WithPlan(job, stock, 38809));
        Assert.Equal(8u, snapshot.FirstReady);
        Assert.True(snapshot.Classes[8].FromCoffer);
        Assert.False(snapshot.Classes[16].FromCoffer);
        Assert.Null(snapshot.Classes[16].Plan);
    }

    [Fact]
    public void ReorderingClassesKeepsTheSavedCofferChoiceEvenAfterAManualHandoff()
    {
        var reading = new RelicReading(Opening.ToHashSet(), new Dictionary<uint, uint>(),
            new Dictionary<uint, int> { [38809] = 1, [38772] = 60 }, [], true, new Dictionary<uint, int>());
        var run = new RelicRunState { Job = 8, Previous = 38715, Tool = 38726, Quest = 70267, Coffer = 38809 };
        RelicSnapshot Read() => RelicProgress.Snapshot([Miner, Carpenter], 38809, reading, run: run);
        Assert.True(Read().Classes[8].FromCoffer);
        run.CofferFailed("Carpenter");
        var manual = Read();
        Assert.Contains(new RelicReason.CofferForOtherClass(38723, 8), manual.Classes[16].Steps(16, run));
        Assert.True(manual.Classes[8].FromCoffer);
        Assert.False(manual.Classes[8].WithPlan(8, Stock(Coffer, Spare, Parts), 38809, run).CanStart);
        Assert.False(RelicProgress.Snapshot([Miner], 38809, reading, run: run).Classes[16].FromCoffer);
        var bases = RelicProgress.BasesToCheck([Miner], run);
        Assert.Contains(38715u, bases);
        var stored = reading with { StoredBases = new HashSet<uint> { 38715 } };
        Assert.True(RelicProgress.Snapshot([Miner], 38809, stored, run: run).Classes[16].FromCoffer);
        Assert.True(RelicProgress.Snapshot([Miner, Carpenter], 38809, reading).Classes[16].FromCoffer);
    }

    [Fact]
    public void TheCofferRespectsStoryAndJournalBlockersAndFallsBackInTickOrder()
    {
        var reading = new RelicReading(Opening.ToHashSet(), new Dictionary<uint, uint>(),
            new Dictionary<uint, int> { [38809] = 1 }, [], true, new Dictionary<uint, int>());
        var gated = Miner with { Stages = [Miner.Stages[0] with { StoryGates = [.. Opening, 70303] }] };
        var story = RelicProgress.Snapshot([gated, Carpenter], 38809, reading);
        Assert.True(story.Classes[8].FromCoffer);
        var journal = reading with { Accepted = new Dictionary<uint, uint> { [70267] = 8 } };
        var taken = RelicProgress.Snapshot([Miner, Carpenter], 38809, journal);
        Assert.True(taken.Classes[8].FromCoffer);
        Assert.False(taken.Classes[16].FromCoffer);
        var blocked = RelicProgress.Snapshot([Miner, Carpenter], 38809, journal, (_, status) => status.WithClass(89, true));
        Assert.True(blocked.Classes[16].FromCoffer);
        Assert.False(blocked.Classes[8].FromCoffer);
    }

    [Fact]
    public void TheFirstClassNeedsTheOpeningStoryAndGetsOneFreeBase()
    {
        var reading = new RelicReading(new HashSet<uint>(), new Dictionary<uint, uint>(),
            new Dictionary<uint, int>(), [], true, new Dictionary<uint, int> { [33913] = 500 });
        var progress = RelicProgress.Reconcile(Carpenter, 38809, reading);
        Assert.Equal(1, progress.Next!.Stage.Number);
        Assert.Equal(Opening, progress.Missing.OfType<RelicReason.StoryQuest>().Select(q => q.Quest));
        Assert.Contains(new RelicReason.BaseTool(38715, true), progress.Missing);
        Assert.Empty(progress.Missing.OfType<RelicReason.Scrips>());
    }

    [Theory]
    [InlineData(false, 0)] // The introduction will award the coffer.
    [InlineData(true, 1)]  // The same coffer, still unopened.
    public void OnlyTheFirstTickedClassGetsTheCoffer(bool introduced, int coffers)
    {
        var reading = new RelicReading(introduced ? Opening.ToHashSet() : new HashSet<uint>(),
            new Dictionary<uint, uint>(), new Dictionary<uint, int> { [38809] = coffers }, [], true,
            new Dictionary<uint, int> { [33913] = 200, [33914] = 0 });

        var classes = RelicProgress.Snapshot([Miner, Carpenter], 38809, reading).Classes;
        Assert.Contains(new RelicReason.BaseTool(38723, true), classes[16].Missing);
        Assert.Empty(classes[16].Missing.OfType<RelicReason.Scrips>());
        if (introduced) Assert.Contains(new RelicReason.CofferForOtherClass(38715, 16), classes[8].Missing);
        else Assert.Contains(new RelicReason.BaseTool(38715, false), classes[8].Missing);
        var estimate = Assert.Single(classes[8].Missing.OfType<RelicReason.Scrips>());
        Assert.Equal(introduced ? 300 : 1050, estimate.Short); // Only supplies count while the coffer is in the bags.
        Assert.Equal(introduced ? 0 : 750, estimate.BaseCost);
        Assert.Equal(300, estimate.SuppliesShort);

        // A duplicate in the saved list mustn't change the order or prevent later classes from loading.
        var reversed = RelicProgress.Snapshot([Carpenter, Carpenter, Miner], 38809, reading).Classes;
        Assert.Equal([8u, 16u], reversed.Keys);
        Assert.Contains(new RelicReason.BaseTool(38715, true), reversed[8].Missing);
        if (introduced)
        {
            Assert.Contains(new RelicReason.CofferForOtherClass(38723, 8), reversed[16].Missing);
            Assert.Empty(reversed[16].Missing.OfType<RelicReason.Scrips>());
        }
        else
        {
            Assert.Contains(new RelicReason.BaseTool(38723, false), reversed[16].Missing);
            Assert.Equal(750, Assert.Single(reversed[16].Missing.OfType<RelicReason.Scrips>()).BaseCost);
        }
    }

    [Theory]
    [InlineData(0, 0, 875)] // Another base plus 13 lots of lumber after using the 4 held.
    [InlineData(0, 1, 125)] // The one-time coffer is still in the bags.
    [InlineData(1, 0, 125)] // The base is already held.
    public void LaterClassesUseTheirOwnToolAndOneBalanceForBaseAndMaterials(int saw, int coffer, int shortBy)
    {
        var held = new Dictionary<uint, int> { [38715] = saw, [38809] = coffer, [38772] = 5, [38748] = 4, [38727] = 1 };
        var reading = new RelicReading(Opening.ToHashSet(), new Dictionary<uint, uint>(), held,
            [new(38756, 900, 2), new(38756, 539)], true, new Dictionary<uint, int> { [33913] = 200, [33914] = 4000 });
        var result = RelicProgress.Reconcile(Carpenter, 38809, reading);
        Assert.Empty(result.Missing.OfType<RelicReason.StoryQuest>());
        Assert.Equal(1, result.Next!.Stage.Number);
        Assert.Equal(saw == 0, result.Next.MissingTool);
        var scrips = Assert.Single(result.Missing.OfType<RelicReason.Scrips>());
        Assert.Equal(33913u, scrips.Currency);
        Assert.Equal(shortBy, scrips.Short);
        Assert.Equal(125, scrips.SuppliesShort);
        var component = Assert.Single(result.Missing.OfType<RelicReason.Component>()).Need;
        Assert.Equal(55, component.ToHandIn);
        Assert.Equal(49, component.ToProduce);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)] // In the journal but the class could not be read.
    [InlineData(9)]
    [InlineData(8)]
    public void OnlyTheQuestTakenOnThisClassCountsEvenAfterAnotherClassHasFinishedIt(int? takenBy)
    {
        var accepted = new Dictionary<uint, uint>();
        if (takenBy.HasValue) accepted.Add(70267, (uint)takenBy.Value);
        var reading = new RelicReading(Opening.Append(70267u).ToHashSet(), accepted,
            new Dictionary<uint, int> { [38715] = 1, [38772] = 60 }, [], true, new Dictionary<uint, int>());
        var status = RelicProgress.Reconcile(Carpenter, 38809, reading);
        Assert.Equal(1, status.Next!.Stage.Number);
        if (takenBy == 8) Assert.Empty(status.Missing);
        else Assert.Equal(new RelicReason.StageQuest(70267, (uint?)takenBy), Assert.Single(status.Missing));

        // Having everything or finishing the story doesn't advance the tool. Only the exchange does.
        var after = reading with { Held = new Dictionary<uint, int> { [38726] = 1 } };
        Assert.True(RelicProgress.Reconcile(Carpenter, 38809, after).Complete);
    }

    [Fact]
    public void AnUnloadedContainerCouldHoldALaterToolAndDoesNotMeanAnythingIsMissing()
    {
        var reading = new RelicReading(Opening.ToHashSet(), new Dictionary<uint, uint>(),
            new Dictionary<uint, int>(), [], false, new Dictionary<uint, int> { [33913] = 0 });
        var result = RelicProgress.Reconcile(Carpenter, 38809, reading);
        Assert.False(result.Complete);
        Assert.Null(result.Next);
        Assert.IsType<RelicReason.InventoryUnknown>(Assert.Single(result.Missing));
    }

    [Fact]
    public void AnUnreadableBalanceIsNotZeroAndDoesNotHideKnownStock()
    {
        var reading = new RelicReading(Opening.ToHashSet(), new Dictionary<uint, uint> { [70267] = 8 },
            new Dictionary<uint, int> { [38715] = 1, [38772] = 59 }, [], true, new Dictionary<uint, int>());
        var result = RelicProgress.Reconcile(Carpenter, 38809, reading);
        Assert.Contains(new RelicReason.CurrencyUnknown(33913), result.Missing);
        Assert.Empty(result.Missing.OfType<RelicReason.Scrips>());
        Assert.Equal(1, Assert.Single(result.Next!.Components).ToProduce);
    }

    [Fact]
    public void TheFirstToolWaitsAfterStagesTwoAndFourButLaterToolsReuseTheStory()
    {
        var line = Carpenter with
        {
            Stages =
            [
                .. CarpenterThroughStageThree.Stages,
                new(4, 70305, 1045068, 39732, 39743, 630, [.. Opening, 70303], []),
                new(5, 70339, 1045068, 39743, 41180, 635, [.. Opening, 70303, 70306, 70338], []),
            ],
        };
        var done = Opening.ToHashSet();
        var held = new Dictionary<uint, int> { [38737] = 1 };
        var reading = new RelicReading(done, new Dictionary<uint, uint> { [70306] = 10 }, held, [], true, new Dictionary<uint, int>());
        var third = RelicProgress.Reconcile(line, 38809, reading);
        Assert.Equal(3, third.Next!.Stage.Number);
        Assert.Equal(new RelicReason.StoryQuest(70303, false), Assert.Single(third.Missing.OfType<RelicReason.StoryQuest>()));

        done.Add(70303);
        held[39743] = 1;
        var fifth = RelicProgress.Reconcile(line, 38809, reading);
        Assert.Equal(5, fifth.Next!.Stage.Number);
        Assert.Equal([new RelicReason.StoryQuest(70306, true), new RelicReason.StoryQuest(70338, false)],
            fifth.Missing.OfType<RelicReason.StoryQuest>());
        done.UnionWith([70306, 70338]);
        Assert.Empty(RelicProgress.Reconcile(line, 38809, reading).Missing.OfType<RelicReason.StoryQuest>());
    }

    [Fact]
    public void TheBaitEstimateUsesTheBestFishInTheRemainingPoolOnly()
    {
        var pool = new RelicComponent(41304, 170,
            [new(41300, new(9, 21, 0, 1, 2, 0)), new(41301, new(384, 902, 0, 3, 4, 0))]);
        var fisher = new RelicLine(18, new(38725, 1770638, 33914, 750, 0),
            [new(6, 70340, 1045068, 41190, 41201, 640, Opening, [pool])], new(38808, 1770638, 33914, 2, 0));
        var held = new Dictionary<uint, int> { [41190] = 1, [41304] = 151, [38808] = 1 };
        var reading = new RelicReading(Opening.ToHashSet(), new Dictionary<uint, uint> { [70340] = 18 }, held,
            [new(41300, 21), new(41301, 902, 2)], true, new Dictionary<uint, int> { [33914] = 1 });
        var result = RelicProgress.Reconcile(fisher, 38809, reading);
        // Nine still to produce. Three top catches, one bait already in the bags.
        Assert.Contains(new RelicReason.Bait(38808, 2), result.Missing);
        Assert.Contains(new RelicReason.Scrips(33914, 3), result.Missing);

        held[41304] = 160;
        var exchange = RelicProgress.Reconcile(fisher, 38809, reading);
        var remaining = Assert.IsType<RelicReason.Component>(Assert.Single(exchange.Missing));
        Assert.Equal(0, remaining.Need.ToProduce);
        Assert.Equal(10, remaining.Need.ToHandIn);
    }

    [Fact]
    public void MissingOrLowerToolsPromptAStorageCheckWithoutAdvancingTheClass()
    {
        var done = Opening.ToHashSet();
        var held = new Dictionary<uint, int>();
        var accepted = new Dictionary<uint, uint>();
        var reading = new RelicReading(done, accepted, held, [], true, new Dictionary<uint, int>());
        RelicStatus Status() => RelicProgress.Reconcile(CarpenterThroughStageThree, 38809, reading);
        var hint = new RelicReason.CheckStorage();

        Assert.Contains(hint, Status().Missing);
        done.Remove(70266);
        Assert.DoesNotContain(hint, Status().Missing);
        done.Add(70266);
        held[38715] = 1;
        accepted[70268] = 9;
        Assert.DoesNotContain(hint, Status().Missing); // Another class took the quest.
        accepted[70268] = 8;
        Assert.Contains(hint, Status().Missing);

        accepted.Clear();
        done.Add(70303); // The story reached stage three, but only the base is visible.
        Assert.Equal(1, Status().Next!.Stage.Number);
        Assert.Contains(hint, Status().Missing);
        held[38737] = 1;
        Assert.DoesNotContain(hint, Status().Missing);
    }

    [Fact]
    public void ASharedStoryGateDoesNotSuggestStorageForAReadyHandIn()
    {
        var held = new Dictionary<uint, int> { [38715] = 1, [38772] = 60 };
        var reading = new RelicReading(Opening.Append(70303u).ToHashSet(), new Dictionary<uint, uint> { [70267] = 8 },
            held, [], true, new Dictionary<uint, int>());
        var ready = RelicProgress.Reconcile(CarpenterThroughStageThree, 38809, reading);
        Assert.Empty(ready.Missing);
        Assert.True(ready.ReadyToHandIn);
        held.Remove(38715);
        Assert.False(RelicProgress.Reconcile(CarpenterThroughStageThree, 38809, reading).ReadyToHandIn);
    }

    [Fact]
    public void TheFirstClassNeedingABaseGetsTheCofferEvenAfterACompletedOrEquippedClass()
    {
        var next = Carpenter with { ClassJob = 9, Base = Carpenter.Base with { Item = 38716 },
            Stages = [Carpenter.Stages[0] with { Previous = 38716, Tool = 38727 }] };
        var held = new Dictionary<uint, int> { [38715] = 1, [38809] = 1 };
        var reading = new RelicReading(Opening.ToHashSet(), new Dictionary<uint, uint>(), held, [], true,
            new Dictionary<uint, int> { [33913] = 500 });
        RelicStatus Second() => RelicProgress.Snapshot([Carpenter, next], 38809, reading).Classes[9];
        Assert.Contains(new RelicReason.BaseTool(38716, true), Second().Missing);
        held[38726] = 1;
        Assert.Contains(new RelicReason.BaseTool(38716, true), Second().Missing);
        held.Remove(38809);
        Assert.Equal(0, Assert.Single(Second().Missing.OfType<RelicReason.Scrips>()).SuppliesShort);
        Assert.Contains(new RelicReason.BaseTool(38716, false), Second().Missing);
    }

    [Fact]
    public void TheAcceptedUpgradeIdentifiesTheMissingPredecessorEvenIfItIsInStorage()
    {
        var line = Carpenter with
        {
            Stages = [.. Carpenter.Stages, new(2, 70268, 1045068, 38726, 38737, 620, Opening, [new(38780, 90, [])])],
        };
        var reading = new RelicReading(Opening.ToHashSet(), new Dictionary<uint, uint> { [70268] = 8 },
            new Dictionary<uint, int> { [38780] = 90 }, [], true, new Dictionary<uint, int> { [33913] = 0 });
        var result = RelicProgress.Reconcile(line, 38809, reading);
        Assert.Equal(2, result.Next!.Stage.Number);
        Assert.Equal([new RelicReason.PreviousTool(38726), new RelicReason.CheckStorage()], result.Missing);

        // A different class's later acceptance is no evidence about this tool.
        var other = reading with { Accepted = new Dictionary<uint, uint> { [70268] = 9, [70306] = 8 } };
        var snapshot = RelicProgress.Snapshot([line], 38809, other);
        Assert.Equal(1, snapshot.Classes[8].Next!.Stage.Number);
        Assert.Equal(new KeyValuePair<uint, uint>(70268, 9), Assert.Single(snapshot.AcceptedUpgrades));
        var loading = RelicProgress.Snapshot([line], 38809, other with { InventoryLoaded = false });
        Assert.Equal(9u, loading.AcceptedUpgrades[70268]);
    }

    [Fact]
    public void TwentyCarpenterChairsAtNineHundredPaySixtyComponents()
    {
        Assert.Equal(0, Chair.Rating.Payout(539));
        Assert.Equal(1, Chair.Rating.Payout(540));
        Assert.Equal(1, Chair.Rating.Payout(899));
        Assert.Equal(60, 20 * Chair.Rating.Payout(900));
        Assert.Equal(3, Chair.Rating.Payout(901));
    }

    [Theory]
    [InlineData(569, 0)]
    [InlineData(570, 1)]
    [InlineData(571, 1)]
    [InlineData(999, 1)]
    [InlineData(1000, 2)]
    [InlineData(1001, 2)]
    public void BotanistStageFiveGianthiveChip(int rating, int expected)
    {
        // Group 69.4, refine 176 / reward 118.
        var chip = new RelicCollectable(41288, new(570, 1000, 0, 1, 2, 0));
        Assert.Equal(expected, chip.Rating.Payout(rating));
    }

    [Fact]
    public void OnlyActiveBandsPay()
    {
        var platinumSeahorse = new RelicRating(47, 110, 0, 1, 2, 3);
        Assert.Equal(2, platinumSeahorse.Payout(500));
        var shishiOdoshi = new RelicRating(800, 1200, 1600, 1, 2, 3);
        Assert.Equal(1, shishiOdoshi.Payout(1199));
        Assert.Equal(2, shishiOdoshi.Payout(1200));
        Assert.Equal(2, shishiOdoshi.Payout(1599));
        Assert.Equal(3, shishiOdoshi.Payout(1600));
    }

    [Fact]
    public void FisherStageSixBothFishPayIntoOnePoolOf170()
    {
        // QuestClassJobReward 33/10. Groups 70.10 and 70.11 share component 41304.
        var pool = new RelicComponent(41304, 170,
        [
            new(41300, new(9, 21, 0, 1, 2, 0)),     // Little Bounty
            new(41301, new(384, 902, 0, 3, 4, 0)), // Saint Fathric's Face
        ]);
        var ready = pool.Missing(0, [new(41300, 21, 25), new(41301, 902, 30)]);
        Assert.Equal(0, ready.ToProduce);
        Assert.Equal(170, ready.ToHandIn);
        var partial = pool.Missing(10, [new(41300, 8, 25), new(41301, 901, 30), new(41299, 1177, 40)]);
        Assert.Equal(70, partial.ToProduce);
        Assert.Equal(160, partial.ToHandIn);
        Assert.Equal(0, pool.Missing(175, []).ToHandIn);
    }

    [Fact]
    public void TheNextStageFollowsTheHighestGenuineToolAndCountsTheHiddenGatherSeparately()
    {
        var chip = new RelicCollectable(41288, new(570, 1000, 0, 1, 2, 0));
        var fifth = new RelicStage(5, 70339, 1045068, 39752, 41189, 635, [70306, 70338],
            [new(41295, 220, [chip]), new(41289, 220, [])]);
        var sixth = new RelicStage(6, 70340, 1045068, 41189, 41200, 640, [70306, 70338],
            [new(41297, 220, [new(41292, new(580, 1000, 0, 1, 2, 0))]), new(41293, 220, [])]);
        var stages = new[] { sixth, fifth };
        var held = new Dictionary<uint, int> { [39752] = 1, [41295] = 10, [41289] = 219 };
        var needs = RelicProgress.Next(stages, held, [new(41288, 1000, 100)])!;
        Assert.Equal(5, needs.Stage.Number);
        Assert.False(needs.MissingTool);
        Assert.Equal(10, needs.Components[0].ToProduce);
        Assert.Equal(1, needs.Components[1].ToProduce);
        held[41189] = 1;
        Assert.Equal(6, RelicProgress.Next(stages, held, [])!.Stage.Number);
        held[41200] = 1;
        Assert.Null(RelicProgress.Next(stages, held, []));
    }

    [Fact]
    public void SplendorousEstimatesEachComponentAgainstTheSameStockAndShowsOnlyTheScripShortfall()
    {
        var stage = Carpenter.Stages[0];
        var first = stage.Components[0];
        // Two independent estimates of four and five crafts. Each sees the same three pieces of lumber.
        var second = new RelicCollectable(38764, new(660, 1100, 0, 1, 3, 0),
            Recipe: new(35409, false, [new(38748, 1)], first.CraftingRecipe!.SelectMaterial));
        stage = stage with { Components = [first with { Quantity = 12 }, new(38780, 15, [second])] };
        var reading = new RelicReading(Opening.ToHashSet(), new Dictionary<uint, uint>(),
            new Dictionary<uint, int> { [38715] = 1, [38748] = 3 }, [], true, new Dictionary<uint, int> { [33913] = 20 });
        var status = RelicProgress.Reconcile(Carpenter with { Stages = [stage] }, 38809, reading);
        Assert.Equal(9, status.Next!.CraftsAtBestRating);
        Assert.Equal(75, status.Next.MaterialScrips);
        Assert.Equal(new RelicReason.Scrips(33913, 55), Assert.Single(status.Missing.OfType<RelicReason.Scrips>()));
        Assert.Empty(status.Next.Materials);
    }

    [Fact]
    public void MissingBaseAndSelectMaterialAreSeparateAndOnlyNewCraftsCostScrips()
    {
        var lumber = new RelicPurchase(38748, 1770637, 33913, 25, 70266);
        var recipe = new RelicRecipe(35401, false, [new(38748, 1), new(36193, 2), new(16, 4), new(15, 2)], lumber);
        var first = new RelicStage(1, 70267, 1045068, 38715, 38726, 590, [70000, 69139, 69191, 70266],
            [new(38772, 60, [Chair with { Recipe = recipe }])]);
        var held = new Dictionary<uint, int> { [38748] = 4, [38772] = 5 };
        var missing = RelicProgress.Next([first], held, [new(38756, 900, 2)])!;
        Assert.True(missing.MissingTool);
        Assert.Equal(49, Assert.Single(missing.Components).ToProduce);
        Assert.Equal(17, missing.CraftsAtBestRating);
        Assert.Equal(325, missing.MaterialScrips);
        held[38715] = 1;
        var ready = RelicProgress.Next([first], held, [new(38756, 900, 20)])!;
        Assert.False(ready.MissingTool);
        Assert.Equal(0, ready.CraftsAtBestRating);
        Assert.Equal(0, ready.MaterialScrips);
        Assert.Equal(55, Assert.Single(ready.Components).ToHandIn);
    }
}
