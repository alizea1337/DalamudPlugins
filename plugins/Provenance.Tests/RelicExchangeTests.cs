using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Inventory;
using Provenance.Core.Logic.Text;
using Provenance.Modules.Relics.Logic;
using Xunit;

namespace Provenance.Tests;

public class RelicExchangeTests
{
    private static readonly RelicStage Stage = new(1, 70267, 1045068, 38715, 38726, 590, [],
        [new(38772, 60, [new(38756, new(540, 900, 0, 1, 3, 0))])]);
    private static readonly RelicSlot Old = new(38715, 1, RelicPlace.Equipped, 0, 0, Job: 8);
    private static readonly RelicSlot Spare = new(2500, 1, RelicPlace.Chest, 3, 0, Job: 8);
    private static readonly RelicSlot Parts = new(38772, 60, RelicPlace.Bag, 1, 3);
    private static RelicStock Stock(params RelicSlot[] slots) => new(true, slots, new ItemReservations([]));

    [Fact]
    public void SpareMovesTheOldToolToTheChestAndTheRequestMustUseItsNewSlot()
    {
        var before = Stock(Old, Spare, Parts);
        Assert.Equal(2500u, before.Spare(8, Stage));
        Assert.False(before.CanDeliver(8, Stage, 2500));
        var chest = Old with { Place = RelicPlace.Chest, Slot = 3 };
        var after = Stock(Spare with { Place = RelicPlace.Equipped }, chest, Parts);
        Assert.True(after.CanDeliver(8, Stage, 2500));
        Assert.Equal(chest, after.Source(Stage.Previous, 1));
        Assert.True(Stock(Spare with { Place = RelicPlace.Equipped }, chest with { Place = RelicPlace.Bag }, Parts)
            .CanDeliver(8, Stage, 2500));
        var loading = after with { Loaded = false };
        Assert.Null(loading.Count(Stage.Previous));
        Assert.False(loading.CanDeliver(8, Stage, 2500));
    }

    [Fact]
    public void AmbiguousProtectedOrWrongToolsAndOtherClassesCannotPay()
    {
        var worn = Spare with { Place = RelicPlace.Equipped };
        var tool = Old with { Place = RelicPlace.Bag };
        Assert.False(Stock(worn, tool, tool with { Slot = 1 }, Parts).CanDeliver(8, Stage, 2500));
        Assert.False(Stock(worn, tool with { Protected = true }, Parts).CanDeliver(8, Stage, 2500));
        Assert.False(Stock(worn, tool with { Item = 99999 }, Parts).CanDeliver(8, Stage, 2500));
        Assert.False(Stock(worn with { Job = 9 }, tool, Parts).CanDeliver(8, Stage, 2500));
        Assert.Equal(0u, Stock(Old, Spare with { Job = 9 }).Spare(8, Stage));
        Assert.Equal(0u, Stock(Old, Spare with { Usable = false }).Spare(8, Stage));
        Assert.Null(Stock(Parts, Parts with { Slot = 4 }).Source(38772, 60));
    }

    [Fact]
    public void TheClassMustMatchWhereTheClientRendersItAndTheOtherChoiceMustBeLeave()
    {
        var en = new RelicClassChoice(QuestionShape.Of("What will you do?"),
            QuestionShape.Of("Undertake this quest as another class."), QuestionShape.Of("Undertake this quest as ", null, "."));
        string[] entries = ["Undertake this quest as another class.", "Undertake this quest as a carpenter."];
        Assert.Equal(1, en.Find("What will you do?", entries, "Carpenter"));
        Assert.Equal(-1, en.Find("What will you do?", entries, "Miner"));
        Assert.Equal(-1, en.Find("What will you do?", [entries[0], "Undertake this quest as a carpenter or miner."], "Carpenter"));
        var de = new RelicClassChoice(QuestionShape.Of("Den Auftrag als ", null, " annehmen?"),
            QuestionShape.Of("Ich überleg's mir noch einmal."), QuestionShape.Of("Ja, los geht's!"));
        string[] answers = ["Ja, los geht's!", "Ich überleg's mir noch einmal."];
        Assert.Equal(0, de.Find("Den Auftrag als Zimmerer annehmen?", answers, "Zimmerer"));
        Assert.Equal(-1, de.Find("Den Auftrag als Gärtner annehmen?", answers, "Zimmerer"));
        Assert.Equal(-1, de.Find("Den Auftrag als Zimmerer annehmen?", [answers[0], answers[0]], "Zimmerer"));
    }

    [Fact]
    public void OwnClassGearsetsAllowThePredecessorButNeverRemoveOtherProtection()
    {
        var tool = Old with { Place = RelicPlace.Chest, Registered = true };
        var stock = Stock(tool, Spare with { Place = RelicPlace.Equipped }, Parts);
        Assert.False(RelicPlan.From(8, Stage, stock).Ready); // Unknown registration.
        stock = stock with { Gearsets = [new(4, 8, Stage.Previous)] };
        Assert.True(stock.CanDeliver(8, Stage, Spare.Item));
        Assert.True(RelicPlan.From(8, Stage, stock with { GearsetUpdatesAvailable = true }).Ready);
        Assert.Null((stock with { Slots = [tool with { Protected = true }, Spare, Parts] }).Source(Stage.Previous, 1));
        Assert.Null((stock with { Slots = [Parts with { Registered = true }] }).Source(Parts.Item, 60));
    }

    [Fact]
    public void AnotherClassRegistrationNamesTheConflictAndBlocksHandIn()
    {
        var stock = Stock(Old with { Place = RelicPlace.Bag }, Spare with { Place = RelicPlace.Equipped }, Parts)
            with { Gearsets = [new(0, 8, Stage.Previous), new(99, 9, Stage.Previous)] };
        Assert.Contains("another class", RelicPlan.From(8, Stage, stock).Problem);
        Assert.False(stock.CanDeliver(8, Stage, Spare.Item));
    }

    [Fact]
    public void AnotherClassRegistrationBlocksTravelBeforePlanningAnyConversion()
    {
        var chair = new RelicSlot(38756, 1, RelicPlace.Bag, 2, 4, Rating: 900);
        var stock = Stock(Old with { Registered = true }, Spare, Parts with { Count = 57 }, chair)
            with { GearsetUpdatesAvailable = true, Gearsets = [new(0, 8, Stage.Previous)] };
        Assert.NotNull(RelicPlan.From(8, Stage, stock).Trade);
        var conflict = stock with { Gearsets = [.. stock.Gearsets, new(1, 9, Stage.Previous)] };
        var plan = RelicPlan.From(8, Stage, conflict);
        var status = new RelicStatus(new(Stage, false, [], 0, 0), []) { Plan = plan };
        Assert.False(status.CanStart);
        Assert.Contains("another class", plan.Problem);
        Assert.Null(plan.Trade);
        Assert.Empty(plan.Items);
    }

    [Fact]
    public void AResumedConversionRequiresTheSameConsentedGearsets()
    {
        var chair = new RelicSlot(38756, 1, RelicPlace.Bag, 2, 4, Rating: 900);
        var stock = Stock(Old with { Registered = true }, Spare, Parts with { Count = 57 }, chair)
            with { GearsetUpdatesAvailable = true, Gearsets = [new(4, 8, Stage.Previous)] };
        var run = new RelicRunState { Job = 8, Previous = Stage.Previous, Tool = Stage.Tool };
        run.CaptureGearsets(stock);
        var saved = RelicPlan.From(8, Stage, stock, run);
        Assert.Null(saved.Trade);
        Assert.Contains("Forget", saved.Problem);
        run.GearsetConsent = true;
        Assert.NotNull(RelicPlan.From(8, Stage, stock, run).Trade);
        var changed = stock with { Gearsets = [new(6, 8, Stage.Previous)] };
        Assert.Null(RelicPlan.From(8, Stage, changed, run).Trade);
    }

    [Fact]
    public void AnUnavailableUpdateOnlyBlocksStartWhenThePredecessorNeedsGearsetConsent()
    {
        var stock = Stock(Old, Spare, Parts) with { GearsetUpdatesAvailable = false };
        Assert.True(RelicPlan.From(8, Stage, stock).Ready);
        var registered = stock with { Gearsets = [new(4, 8, Stage.Previous)] };
        var plan = RelicPlan.From(8, Stage, registered);
        Assert.False(plan.Ready);
        Assert.False(plan.UpdatesGearset);
        Assert.Equal("Take the tool out of your gearsets first.", plan.Problem);
    }

    [Fact]
    public void GearsetUpdatesIncludeEveryMatchingMainHandAndNoOtherSavedTool()
    {
        var stock = Stock(Old, Spare, Parts) with
        {
            Gearsets = [new(0, 8, Stage.Previous), new(3, 8, Spare.Item), new(7, 9, 123), new(99, 8, Stage.Previous)],
        };
        Assert.Equal([0, 99], stock.GearsetsToUpdate(8, Stage.Previous));
    }

    [Fact]
    public void TheGearsetNoticeNeedsAnAvailableUpdateAndAMatchingOldTool()
    {
        var stock = Stock(Old, Spare, Parts) with { GearsetUpdatesAvailable = true, Gearsets = [new(4, 8, Spare.Item)] };
        Assert.False(RelicPlan.From(8, Stage, stock).UpdatesGearset);
        var matching = stock with { Gearsets = [new(4, 8, Stage.Previous)] };
        Assert.True(RelicPlan.From(8, Stage, matching).UpdatesGearset);
        Assert.False(RelicPlan.From(8, Stage, matching with { GearsetUpdatesAvailable = false }).UpdatesGearset);
        Assert.False(RelicPlan.From(8, Stage, matching with { Loaded = false }).UpdatesGearset);
        Assert.Equal("Update your Carpenter gearset to the new tool.", RelicExchange.ManualUpdate("Carpenter"));
    }

    [Theory]
    [InlineData("Character")]
    [InlineData("GearSetList")]
    [InlineData("GearSetView")]
    [InlineData("_GearsetPreview")]
    [InlineData("BannerEditor")]
    [InlineData("BannerPreview")]
    [InlineData("ArmouryBoard")]
    [InlineData("RecommendEquip")]
    [InlineData("MiragePrismPrismBox")]
    [InlineData("MiragePrismPrismBoxCrystallize")]
    [InlineData("MiragePrismMiragePlate")]
    [InlineData("MiragePrismPlate")]
    public void VisibleGearsetWindowsBlockUpdatesEvenWithoutFocus(string name)
    {
        Assert.True(RelicExchange.GearsetWindow(name));
        Assert.False(RelicExchange.GearsetWindow("ChatLog"));
    }

    [Fact]
    public void GearsetTargetsSurviveDeliveryWithoutIncludingTheSetUsedForTheSpare()
    {
        var state = new RelicRunState { Job = 8, Previous = Stage.Previous, Tool = Stage.Tool, Gearset = 3, GearsetTool = Spare.Item };
        var before = Stock(Old, Spare, Parts) with
        {
            Gearsets = [new(0, 8, Stage.Previous), new(3, 8, Spare.Item), new(7, 8, 123), new(99, 8, Stage.Previous)],
        };
        state.CaptureGearsets(before);
        var run = Newtonsoft.Json.JsonConvert.DeserializeObject<RelicRunState>(Newtonsoft.Json.JsonConvert.SerializeObject(state))!;
        Assert.Equal([0, 99], run.GearsetHands!.Keys.Order());
        Assert.True(run.Unchanged(before));
        Assert.False(run.Unchanged(before with { Gearsets = [new(0, 8, Stage.Previous), new(3, 8, 999), new(99, 8, Stage.Previous)] }));
        Assert.False(run.Unchanged(before with { Gearsets = [.. before.Gearsets, new(44, 8, Stage.Previous)] }));
        Assert.False(run.Unchanged(before with { Gearsets = [new(0, 8, Stage.Previous), new(3, 8, Spare.Item), new(99, 9, Stage.Previous)] }));
        var after = Stock(Old with { Item = Stage.Tool }) with
        {
            Gearsets = [new(0, 8, Stage.Tool), new(3, 8, Spare.Item), new(7, 8, 123), new(99, 8, Stage.Tool)],
        };
        Assert.True(run.Updated(after));
        Assert.False(run.Updated(after with { Gearsets = [.. after.Gearsets, new(5, 8, Stage.Previous)] }));
        Assert.False(run.Updated(after with { Gearsets = [.. after.Gearsets.Take(3), new(99, 8, Stage.Previous)] }));
        Assert.False(run.Updated(after with { Gearsets = after.Gearsets.Take(3).ToArray() }));
        run.Delivered = true;
        run.Pending = new RelicPending { Decision = RelicDecision.UpdateGearset, Incoming = Stage.Tool };
        Assert.False(run.ConfirmGearset((index, job) => index == 99 ? 0 : Stage.Tool));
        Assert.True(run.ConfirmGearset((index, job) => Hand(after, index, job)));
    }

    private static uint Hand(RelicStock stock, int index, uint job)
        => stock.Gearsets.SingleOrDefault(s => s.Index == index && s.Job == job).Tool;

    [Fact]
    public void ResumingCannotAddAnUpdateThatWasUnavailableAtConsent()
    {
        var before = Stock(Old, Spare, Parts) with { Gearsets = [new(0, 8, Stage.Previous)] };
        var run = new RelicRunState { Job = 8, Previous = Stage.Previous, Tool = Stage.Tool };
        run.CaptureGearsets(before);
        run.Delivered = true;
        var saved = Newtonsoft.Json.JsonConvert.DeserializeObject<RelicRunState>(Newtonsoft.Json.JsonConvert.SerializeObject(run))!;
        Assert.False(saved.Updated(before));
        Assert.Equal(-1, saved.NextGearset(before with { GearsetUpdatesAvailable = true }));
    }

    [Fact]
    public void EarlierSavedTargetsDropTheSpareAndNeverRepeatAConfirmedBatch()
    {
        var before = Stock(Old, Spare, Parts) with
        {
            GearsetUpdatesAvailable = true, Gearsets = [new(0, 8, Stage.Previous), new(3, 8, Spare.Item)],
        };
        var run = new RelicRunState
        {
            Job = 8, Previous = Stage.Previous, Tool = Stage.Tool, Gearset = 3, GearsetTool = Spare.Item,
            GearsetHands = new() { [0] = Stage.Previous, [3] = Spare.Item },
        };
        run.RestoreGearsets();
        Assert.True(run.Unchanged(before));
        run.Delivered = true;
        var after = before with { Gearsets = [new(0, 8, Stage.Tool), new(3, 8, Spare.Item)] };
        Assert.True(run.Updated(after));
        run.Pending = new RelicPending { Decision = RelicDecision.UpdateGearset, Incoming = Stage.Tool };
        Assert.True(run.ConfirmGearset((index, job) => Hand(after, index, job)));
        Assert.Null(run.Pending);
        Assert.Equal(-1, run.NextGearset(before));
        Assert.False(run.Updated(before));
    }

    [Fact]
    public void OnlyTheCapturedOldHandCanBeUpdatedAndItsOwnReceiptUnlocksTheNextSet()
    {
        var run = new RelicRunState { Job = 8, Previous = Stage.Previous, Tool = Stage.Tool };
        var stock = Stock(Old, Spare, Parts) with
        {
            GearsetUpdatesAvailable = true, Gearsets = [new(0, 8, Stage.Previous), new(6, 8, Stage.Previous)],
        };
        run.CaptureGearsets(stock);
        Assert.Equal(-1, run.NextGearset(stock));
        run.Delivered = true;
        // A run saved by the previous version could also include the set used to switch class.
        run.GearsetHands![3] = Spare.Item;
        Assert.Equal(-1, run.NextGearset(stock with
        {
            Gearsets = [new(0, 8, Spare.Item), new(3, 8, Stage.Previous), new(6, 9, Stage.Previous), new(7, 8, Stage.Previous)],
        }));
        run.GearsetHands.Remove(3);
        var first = stock;
        Assert.Equal(0, run.NextGearset(first));
        Assert.Equal(6, run.NextGearset(first, current: 6));
        Assert.Equal(0, run.NextGearset(first, current: 3));
        Assert.Equal(-1, run.NextGearset(first with { GearsetUpdatesAvailable = false }));
        run.Pending = new RelicPending
        {
            Decision = RelicDecision.UpdateGearset, Gearset = 0, Outgoing = Stage.Previous, Incoming = Stage.Tool,
        };
        var second = first with { Gearsets = [new(0, 8, Stage.Tool), new(6, 8, Stage.Previous)] };
        Assert.Equal(-1, run.NextGearset(second));
        Assert.False(run.ConfirmGearset((index, job) => Hand(first, index, job)));
        Assert.False(run.ConfirmGearset((index, job) => Hand(second with { Gearsets = [new(0, 9, Stage.Tool)] }, index, job)));
        Assert.NotNull(run.Pending);
        Assert.True(run.ConfirmGearset((index, job) => Hand(second, index, job)));
        Assert.Null(run.Pending);
        Assert.Equal(6, run.NextGearset(second));
        Assert.Equal(6, run.NextGearset(first)); // Never repeat an update if its result is later undone.
        Assert.False(run.Updated(second));
    }

    [Theory]
    [InlineData(RelicDecision.Deliver)]
    [InlineData(RelicDecision.UpdateGearset)]
    public void ARefusedPressClearsOnlyAnUnfiredDecision(RelicDecision kind)
    {
        var run = new RelicRunState();
        var pending = new RelicPending { Decision = kind };
        var saved = false;
        Assert.False(run.Press(pending, "first", () => saved = run.Pending == pending, () => { Assert.True(saved); return false; }));
        Assert.Null(run.Pending);
        Assert.True(run.Press(pending, "first", () => { }, () => true));
        Assert.False(run.Press(pending, "second", () => { }, () => false));
        Assert.Equal("first", run.Pending!.Button);
        Assert.Throws<InvalidOperationException>(() => run.Press(pending, "second", () => { }, () => throw new InvalidOperationException()));
        Assert.Equal("second", run.Pending!.Button);
    }

    [Fact]
    public void ConsentNamesBothToolsAndWarnsAboutLinkedGlamourPlates()
    {
        var text = RelicExchange.Consent("Splendorous Saw", "Augmented Splendorous Saw");
        Assert.Contains("Splendorous Saw", text.Split("Augmented")[0]);
        Assert.Contains("Augmented Splendorous Saw", text);
        Assert.EndsWith("\nEquipping a gearset may apply its linked glamour plate.", text);
        Assert.Equal("Your Carpenter gearset will be updated to the new tool.", RelicExchange.GearsetNotice("Carpenter"));
    }

    [Fact]
    public void RestartOnlyReconcilesAndNeverIssuesAnotherHandIn()
    {
        var before = Stock(Old with { Place = RelicPlace.Chest }, Parts);
        var decision = RelicPending.Delivery(Stage, before);
        var saved = Newtonsoft.Json.JsonConvert.SerializeObject(decision);
        var pending = Newtonsoft.Json.JsonConvert.DeserializeObject<RelicPending>(saved)!;
        var incoming = Old with { Item = Stage.Tool };
        Assert.Equal(Receipt.Wait, pending.Check(Stage, before, 8, 8));
        Assert.Equal(Receipt.Wait, pending.Check(Stage, Stock(), 8, null));
        Assert.Equal(Receipt.Wait, pending.Check(Stage, Stock(Old, incoming), 8, null));
        Assert.Equal(Receipt.Wait, pending.Check(Stage, Stock(incoming) with { Loaded = false }, 8, null));
        Assert.Equal(Receipt.Pause, pending.Check(Stage, before, 8, 8, resume: true));
        Assert.Equal(Receipt.Pause, pending.Check(Stage, Stock(), 8, null, resume: true));
        foreach (var place in Enum.GetValues<RelicPlace>())
            Assert.Equal(Receipt.Confirmed, pending.Check(Stage, Stock(incoming with { Place = place }), 8, null, resume: true));
    }

    [Fact]
    public void AcceptNeedsTheChosenJobAndConversionNeedsBothBagChangesAtTheActualRating()
    {
        var chair = new RelicSlot(38756, 1, RelicPlace.Bag, 2, 4, Rating: 900);
        var low = chair with { Rating = 540, Slot = 5 };
        var parts = Parts with { Count = 56 };
        var before = Stock(chair, low, parts);
        var quest = RelicPending.Accept(Stage);
        Assert.Equal(Receipt.Pause, quest.Check(Stage, before, 8, 9));
        Assert.Equal(Receipt.Pause, quest.Check(Stage, before, 8, null, resume: true));
        Assert.Equal(Receipt.Confirmed, quest.Check(Stage, before, 8, 8, resume: true));
        var pending = RelicPending.Conversion(before, 38756, 38772);
        Assert.Equal(Receipt.Wait, pending.Check(Stage, Stock(chair, parts), 8, 8));
        Assert.Equal(Receipt.Wait, pending.Check(Stage, Stock(chair, low, Parts), 8, 8));
        Assert.Equal(Receipt.Pause, pending.Check(Stage, Stock(low, parts with { Count = 57 }), 8, 8, resume: true));
        Assert.Equal(Receipt.Confirmed, pending.Check(Stage, Stock(low, parts with { Count = 59 }), 8, 8, resume: true));
        Assert.Equal(Receipt.Confirmed, pending.Check(Stage, Stock(chair, parts with { Count = 57 }), 8, 8));
    }

    [Fact]
    public void TheFinalReadCanConfirmOnlyThePendingSetFromTheCapture()
    {
        var run = new RelicRunState { Job = 8, Previous = Stage.Previous, Tool = Stage.Tool, Delivered = true,
            GearsetHands = new() { [1] = Stage.Previous, [2] = Stage.Tool } };
        var pending = run.Pending = new RelicPending
        {
            Decision = RelicDecision.UpdateGearset, Gearset = 1, Outgoing = Stage.Previous, Incoming = Stage.Tool,
        };
        var last = Stock(Old with { Item = Stage.Tool }) with
        {
            Gearsets = [new(1, 8, Stage.Tool), new(2, 8, Stage.Tool), new(3, 8, Stage.Tool)],
        };
        bool Read(RelicStock frame) => run.ConfirmGearset((index, job) => Hand(frame, index, job));
        Assert.False(Read(last with { Gearsets = [new(1, 8, Stage.Previous)] }));
        pending.Gearset = 2; // Already confirmed.
        Assert.False(Read(last));
        pending.Gearset = 3; // Never in the capture.
        Assert.False(Read(last));
        pending.Gearset = 1;
        Assert.True(Read(last with { Loaded = false, Slots = [] }));
        Assert.False(Read(last));
    }

    [Fact]
    public void ASetSwitchAndItsUpdateEachGetOnePressAndTenSeconds()
    {
        var guard = new RelicGuard();
        guard.Enter(50, RelicGuard.GearsetWait);
        Assert.False(guard.SetRequested);
        guard.Pressed("set", 200);
        Assert.True(guard.SetRequested);
        Assert.False(guard.CanPress("set", 2000));
        Assert.False(guard.Expired(10049));
        Assert.True(guard.Expired(10050));
        guard.Enter(11000, RelicGuard.GearsetWait);
        Assert.False(guard.SetRequested);
        guard.Pressed("update", 11200);
        Assert.False(guard.CanPress("update", 12900));
        Assert.False(guard.Expired(20999));
        Assert.True(guard.Expired(21000));
    }

    [Fact]
    public void VisitDeadlinesAreSetOnEntryAndShareOneNinetySecondCap()
    {
        var guard = new RelicGuard();
        guard.BeginVisit(0);
        Assert.True(guard.Expired(10000));
        guard.Step(RelicStep.Talk, 9000);
        guard.Step(RelicStep.Talk, 38000);
        Assert.False(guard.Expired(38999));
        Assert.True(guard.Expired(39000));
        guard.Step(RelicStep.Menu, 38999);
        Assert.True(guard.Expired(48999));
        guard.Step(RelicStep.ClassChoice, 48000);
        Assert.True(guard.Expired(58000));
        guard.Step(RelicStep.Confirm, 57000);
        Assert.True(guard.Expired(67000));
        guard.Step(RelicStep.Result, 66000);
        Assert.True(guard.Expired(76000));
        guard.Step(RelicStep.ItemArrival, 75000);
        Assert.False(guard.Expired(89999));
        Assert.True(guard.Expired(90000));
        guard.BeginVisit(92000);
        guard.Step(RelicStep.ItemArrival, 95000);
        guard.Step(RelicStep.ItemArrival, 111000);
        Assert.False(guard.Expired(114999));
        Assert.True(guard.Expired(115000));
    }

    [Fact]
    public void ACompletedResultCannotRestartOrShortenTheItemWait()
    {
        var guard = new RelicGuard();
        guard.BeginVisit(0);
        guard.Step(RelicStep.Result, 1000);
        guard.Completed(2500);
        guard.Step(RelicStep.Result, 3000);
        Assert.False(guard.CanPress("complete", 3000));
        Assert.False(guard.Expired(13000));
        guard.Step(RelicStep.Talk, 15000);
        Assert.True(guard.Expired(22500));
    }

    [Fact]
    public void FortyTalkPressesCountOnlyWhenFiredAndDoNotResetAtMenus()
    {
        var guard = new RelicGuard();
        guard.BeginVisit(0);
        guard.Step(RelicStep.Talk, 10);
        for (var i = 0; i < 80; ++i) Assert.True(guard.CanPress("talk", 100));
        for (var i = 1; i <= 40; ++i)
        {
            Assert.True(guard.CanPress("talk", i * 500));
            guard.Pressed("talk", i * 500);
        }
        guard.Step(RelicStep.Menu, 21000);
        guard.Step(RelicStep.Talk, 22000);
        Assert.False(guard.CanPress("talk", 22500));
        Assert.True(guard.CanPress("menu", 22500));
    }

    [Fact]
    public void AQualityTimeoutNamesTheMissedChoiceAndAnOpenShopResumesConversion()
    {
        var guard = new RelicGuard();
        guard.Enter(0, 300000);
        Assert.Null(guard.Timeout(299999, choosing: true));
        Assert.Equal("No choice was made in time.", guard.Timeout(300000, choosing: true));
        Assert.Contains("game", guard.Timeout(300000, choosing: false));
        Assert.Equal(RelicPhase.Shop, RelicGuard.AfterChoice(shopOpen: true));
        Assert.Equal(RelicPhase.Check, RelicGuard.AfterChoice(shopOpen: false));
    }

    [Fact]
    public void PressesOnlyCountWhenSentAndNeverExtendAReceiptDeadline()
    {
        var guard = new RelicGuard();
        guard.Enter(0, 10000);
        for (var i = 0; i < 10; i++) Assert.True(guard.CanPress("submit", i));
        guard.Pressed("submit", 50);
        Assert.False(guard.CanPress("submit", 9000));
        Assert.False(guard.Expired(9999));
        Assert.True(guard.Expired(10000));
    }

    // Every distinct active threshold/reward combination at Quinnana (CollectablesShop 3866631).
    [Theory]
    [InlineData(540, 900, 0, 1, 3)]
    [InlineData(660, 1100, 0, 1, 3)]
    [InlineData(720, 1200, 0, 1, 3)]
    [InlineData(780, 1300, 0, 1, 3)]
    [InlineData(750, 1125, 1500, 1, 2)]
    [InlineData(800, 1200, 1600, 1, 2)]
    [InlineData(570, 1000, 0, 1, 3)]
    [InlineData(580, 1000, 0, 1, 3)]
    [InlineData(570, 1000, 0, 1, 2)]
    [InlineData(580, 1000, 0, 1, 2)]
    [InlineData(47, 110, 0, 1, 2)]
    [InlineData(283, 665, 0, 1, 2)]
    [InlineData(9, 21, 0, 1, 2)]
    [InlineData(425, 998, 0, 1, 2)]
    [InlineData(82, 193, 0, 1, 2)]
    [InlineData(322, 758, 0, 1, 2)]
    [InlineData(94, 220, 0, 1, 2)]
    [InlineData(501, 1177, 0, 1, 2)]
    [InlineData(501, 1177, 0, 3, 4)]
    [InlineData(384, 902, 0, 3, 4)]
    public void LowerPayoutIsOnlyAChoiceAtPayingRatings(int low, int mid, int high, int first, int second)
    {
        var bands = new RelicRating(low, mid, high, first, second, 3);
        Check(low - 1, 0, true);
        Check(low, first, true);
        Check(low + 1, first, true);
        Check(mid - 1, first, true);
        Check(mid, second, high > 0);
        Check(mid + 1, second, high > 0);
        if (high == 0) return;
        Check(high - 1, second, true);
        Check(high, 3, false);
        Check(high + 1, 3, false);

        void Check(int rating, int payout, bool ask)
        {
            var choice = RelicQuality.Review(38756, rating, bands);
            Assert.Equal(payout, bands.Payout(rating));
            Assert.Equal(ask, choice != null);
            if (choice != null) Assert.Equal(payout > 0, choice.CanAccept);
        }
    }

    [Fact]
    public void ReservationFollowsItsOwnCharacterEvenWithIdenticalItemsOnAnother()
    {
        var first = new ItemReservation { Owner = RelicExchange.Owner, ItemId = 38772 };
        var second = new ItemReservation { Owner = RelicExchange.Owner, ItemId = 38772 };
        var books = new Dictionary<ulong, List<ItemReservation>> { [11] = [first], [22] = [second] };
        var saved = new RelicRunState { Items = [new(38772, 60, false)] };
        var runs = new Dictionary<ulong, RelicRunState> { [22] = saved };
        Assert.Null(RelicRunState.ForReservation(books, runs, first));
        Assert.Same(saved, RelicRunState.ForReservation(books, runs, second));
        saved.Delivered = true;
        Assert.Null(RelicRunState.ForReservation(books, runs, second));
    }

    [Fact]
    public void ExactStockIncludesPayableCollectablesAndExcludesOtherReservations()
    {
        var chair = new RelicSlot(38756, 1, RelicPlace.Bag, 2, 4, Rating: 540);
        var stock = Stock(Old, Spare, Parts with { Count = 59 }, chair);
        var plan = RelicPlan.From(8, Stage, stock);
        Assert.True(plan.Ready);
        Assert.Equal(1, plan.Low!.Payout);
        var saved = new RelicRunState { Items = plan.Items };
        Assert.True(saved.StillNeeds(new ItemReservation { ItemId = 38756, Collectable = true }));
        Assert.False(saved.StillNeeds(new ItemReservation { ItemId = 38756 }));
        Assert.False(saved.StillNeeds(new ItemReservation { ItemId = 38780 }));
        Assert.False(saved.StillNeeds(new ItemReservation { ItemId = 38772, Hq = true }));
        saved.Delivered = true;
        Assert.False(saved.StillNeeds(new ItemReservation { ItemId = 38756, Collectable = true }));
        stock.Reservations.Reserve("other", 38756, false, 1, DateTime.UnixEpoch, true);
        Assert.False(RelicPlan.From(8, Stage, stock).Ready);
        Assert.False(RelicPlan.From(8, Stage, Stock(Old, Spare, Parts with { Hq = true })).Ready);
        Assert.False(RelicPlan.From(8, Stage, Stock(Old, Spare, Parts with { Place = RelicPlace.Chest })).Ready);
        var unpaid = RelicPlan.From(8, Stage, Stock(Old, Spare, chair with { Rating = 539 }));
        Assert.False(unpaid.Ready);
        Assert.False(unpaid.Low!.CanAccept);
    }

    [Fact]
    public void RetryBudgetCannotBeRefilledAndAcceptOnlyCoversTheLowerRatingReviewed()
    {
        var run = new RelicRunState();
        var low = RelicQuality.Review(38756, 540, Stage.Components[0].Sources[0].Rating)!;
        Assert.True(run.Retry(2));
        Assert.True(run.Retry(99));
        Assert.False(run.Retry(99));
        Assert.True(run.Accept(low));
        Assert.False(run.Accept(low with { Payout = 0 }));
        Assert.True(run.Approved(low));
        Assert.False(run.Approved(low with { Rating = 541 }));
    }

    private const string Exchange17862 = "Dieser Gegenstand ist Teil eines Ausrüstungssets. Trotzdem eintauschen?";
    private const string HandIn4649 = "Der Gegenstand gehört zu mindestens einem Ausrüstungsset.\nWirklich abliefern?";
    private const string Proceed8895 = "Dieser Gegenstand ist als Teil eines Ausrüstungssets registriert. Trotzdem fortfahren?";

    [Fact]
    public void Only17862CanConfirmTheConsentedOwnClassDeliveryOnce()
    {
        var tool = Old with { Place = RelicPlace.Chest, Registered = true };
        var stock = Stock(tool, Spare with { Place = RelicPlace.Equipped }, Parts) with
        {
            GearsetUpdatesAvailable = true, Gearsets = [new(4, 8, Stage.Previous)],
        };
        var run = new RelicRunState { Job = 8, Previous = Stage.Previous, Tool = Stage.Tool };
        run.CaptureGearsets(stock);
        var exchange = QuestionShape.Exact(Exchange17862);
        bool Allowed(RelicPhase phase = RelicPhase.Deliver, bool busy = false, string? prompt = Exchange17862,
            RelicStock? live = null) => exchange.Fits(prompt)
                && run.CanAnswerDelivery(phase, Stage, live ?? stock, Spare.Item, busy, gearset: true);

        run.GearsetConsent = true;
        Assert.False(Allowed());
        run.Pending = RelicPending.Delivery(Stage, stock);
        Assert.True(Allowed());
        foreach (var phase in Enum.GetValues<RelicPhase>().Where(p => p != RelicPhase.Deliver))
            Assert.False(Allowed(phase));
        Assert.False(Allowed(busy: true));
        foreach (var text in new[] { HandIn4649, Proceed8895, Exchange17862 + "?", Exchange17862.ToUpperInvariant(), "Continue?", null })
            Assert.False(Allowed(prompt: text));
        Assert.False(QuestionShape.Exact("").Fits(Exchange17862));
        Assert.False(Allowed(live: stock with { Gearsets = [] }));
        Assert.False(Allowed(live: stock with { Gearsets = [.. stock.Gearsets, new(5, 9, Stage.Previous)] }));
        Assert.False(Allowed(live: stock with { Slots = [tool with { Registered = false }, stock.Slots[1], Parts] }));
        Assert.False(Allowed(live: stock with { Slots = [tool with { Item = 9999 }, stock.Slots[1], Parts] }));
        run.Pending.Outgoing = 9999;
        Assert.False(Allowed());
        run.Pending.Outgoing = Stage.Previous;
        run.GearsetConsent = false;
        Assert.False(Allowed());
        run.GearsetConsent = true;

        string? saved = null;
        void Save() => saved = Newtonsoft.Json.JsonConvert.SerializeObject(run);
        Assert.False(run.Press(run.Pending, RelicPending.GearsetYes, Save, () => false));
        Assert.True(Allowed());
        Assert.True(run.Press(run.Pending, RelicPending.GearsetYes, Save, () =>
        {
            Assert.True(Newtonsoft.Json.JsonConvert.DeserializeObject<RelicRunState>(saved!)!.Pending!.GearsetAnswered);
            return true;
        }));
        Assert.False(Allowed());
        Assert.True(run.CanAnswerDelivery(RelicPhase.Deliver, Stage, stock, Spare.Item, busy: false, gearset: false));
        Assert.True(run.Press(run.Pending, "yes", Save, () => true));
        run = Newtonsoft.Json.JsonConvert.DeserializeObject<RelicRunState>(saved!)!;
        Assert.True(run.GearsetConsent);
        Assert.False(Allowed());
        Assert.False(run.Press(run.Pending!, RelicPending.GearsetYes, Save, () => throw new InvalidOperationException()));
    }

    [Fact]
    public void AnAnsweredPromptMayLingerOnlyForTheSameWindowAndButton()
    {
        var pending = RelicPending.Delivery(Stage, Stock(Old, Parts));
        pending.Button = RelicPending.GearsetYes;
        Assert.False(pending.WaitingForClose(5, RelicPending.GearsetYes));
        pending.AnsweredWindow = 5;
        Assert.True(pending.WaitingForClose(5, RelicPending.GearsetYes));
        Assert.False(pending.WaitingForClose(6, RelicPending.GearsetYes));
        Assert.False(pending.WaitingForClose(5, "yes"));
        var guard = new RelicGuard();
        guard.BeginVisit(0);
        guard.Step(RelicStep.Confirm, 1000);
        guard.Pressed(pending.Button, 1100);
        guard.Step(RelicStep.Confirm, 1600);
        Assert.False(guard.CanPress(pending.Button, 1600));
        Assert.True(guard.CanPress("yes", 1600));
        Assert.True(guard.Expired(11000));
    }

    [Fact]
    public void GenericGearsetWarnings4649And8895AlwaysStopHandIn()
    {
        QuestionShape[] warnings = [QuestionShape.FromMacro(HandIn4649.Replace("\n", "<br>")), QuestionShape.FromMacro(Proceed8895)];
        foreach (var prompt in new[] { HandIn4649, Proceed8895 })
        {
            Assert.Equal("Take the tool out of your gearsets first.", RelicExchange.GearsetWarning(prompt, warnings));
            Assert.Null(RelicExchange.DeliveryQuestion(null, prompt));
        }
        Assert.Null(RelicExchange.GearsetWarning(null, warnings));
        Assert.Null(RelicExchange.GearsetWarning("Wirklich abliefern?", warnings));
        Assert.Null(RelicExchange.GearsetWarning(Exchange17862, warnings));
        Assert.Null(RelicExchange.DeliveryQuestion(null, Exchange17862));
    }

    private const string Brief = @"Exchange <kilo(lnum2,\,)> <ennoun(Item,3,lnum1,lnum2,1)> for the following item?";
    private const string Detailed = @"Exchange <kilo(lnum4,\,)> <ennoun(Item,3,lnum3,2,1)> for the following item?<br><br><headall(<sheet(Item,lnum1,0)>)> x <kilo(lnum2,\,)>";
    private const string GermanBrief = "Den folgenden Gegenstand gegen <kilo(lnum2,.)> <denoun(Item,5,lnum1,lnum2,4,1)> tauschen?";
    private const string GermanDetailed = @"Den folgenden Gegenstand gegen <kilo(lnum4,\,)> <denoun(Item,5,lnum3,lnum4,4,1)> tauschen?<br><br><head(<kilo(lnum2,\,)> <denoun(Item,5,lnum1,lnum2,4,1)>)>";

    [Theory]
    [InlineData(38716, 38727, "Den folgenden Gegenstand gegen 1 Mowen-Kreuzschlaghammer tauschen?1 modifizierten Mowen-Kreuzschlaghammer")]
    [InlineData(38727, 38738, "Den folgenden Gegenstand gegen 1 modifizierten Mowen-Kreuzschlaghammer tauschen?1 Kristallin-Kreuzschlaghammer")]
    public void GermanExchangeRequiresTheRenderedAccusativeOnEitherSide(uint previous, uint tool, string rendered)
    {
        var question = RelicExchange.DeliveryQuestion(GermanBrief, GermanDetailed)!;
        var stage = Stage with { Previous = previous, Tool = tool };
        var bound = RelicExchange.BindDelivery(question, stage, (reward, amount, cost, count) =>
        {
            Assert.Equal((tool, 1u, previous, 1u), (reward, amount, cost, count));
            return rendered;
        })!;
        Assert.True(bound.Fits(rendered));
        Assert.False(bound.Fits(rendered.Replace("modifizierten", "Modifizierter")));
        Assert.False(bound.Fits(rendered.Replace("modifizierten", "einen modifizierten")));
        Assert.False(bound.Fits(rendered + "?"));
        Assert.Null(RelicExchange.BindDelivery(question, stage, (_, _, _, _) => ""));
        Assert.Null(RelicExchange.DeliveryQuestion(GermanBrief, GermanDetailed.Replace(",4,1)", ",1,1)")));
    }

    [Theory]
    [InlineData(Brief, Detailed, "Exchange 1 {0} for the following item?\n\n{1} x 1", "splendorous saws", "Augmented Splendorous Saw")]
    [InlineData(GermanBrief, GermanDetailed, "Den folgenden Gegenstand gegen 1 {0} tauschen?\n\n1 {1}", "Mowen-Säge", "modifizierte Mowen-Säge")]
    [InlineData("Échanger l'objet ci-dessous<br>contre <kilo(lnum2,<nbsp>)> <frnoun(Item,12,lnum1,lnum2,1)><nbsp>?",
        "Échanger<br><br><kilo(lnum4,<nbsp>)> <frnoun(Item,12,lnum3,lnum4,1)><br><br>contre<br><br><kilo(lnum2,<nbsp>)> <frnoun(Item,12,lnum1,lnum2,1)><nbsp>?",
        "Échanger\n\n1 {0}\n\ncontre\n\n1 {1}\u00a0?", "scie des merveilles", "scie des merveilles améliorée")]
    [InlineData(@"以下のアイテムを<br><sheet(Item,lnum1,0)>×<kilo(lnum2,\,)>と交換します。",
        @"以下のアイテムを<br><sheet(Item,lnum3,0)>×<kilo(lnum4,\,)>と交換します。<br><br><sheet(Item,lnum1,0)>×<kilo(lnum2,\,)>",
        "以下のアイテムを\n{0}×1と交換します。\n\n{1}×1", "モーエン・ソー", "モーエン・ソーRE")]
    public void Addon11195BindsTheRequiredToolToParameterThreeAndTheRewardToOne(
        string brief, string full, string prompt, string required, string reward)
    {
        var question = RelicExchange.DeliveryQuestion(brief, full)!;
        var bound = RelicExchange.BindDelivery(question, Stage, (one, two, three, four) =>
        {
            Assert.Equal((38726u, 1u, 38715u, 1u), (one, two, three, four));
            return string.Format(prompt, required, reward);
        })!;
        Assert.True(bound.Fits(string.Format(prompt, required, reward)));
        Assert.False(bound.Fits(string.Format(prompt, reward, required)));
        Assert.False(bound.Fits(string.Format(prompt, required, reward).Replace("1", "2")));
        Assert.Null(RelicExchange.DeliveryQuestion(brief, full.Replace("lnum3", "lnumX").Replace("lnum1", "lnum3").Replace("lnumX", "lnum1")));
    }

    [Fact]
    public void AddonRowsMustDescribeTheVerifiedExchangeAndOnlyTheDetailedQuestionCanPass()
    {
        const string brief = Brief, full = Detailed;
        var shape = RelicExchange.DeliveryQuestion(brief, full);
        Assert.NotNull(shape);
        Assert.Null(RelicExchange.DeliveryQuestion(null, full));
        Assert.Null(RelicExchange.DeliveryQuestion(brief, brief));
        Assert.Null(RelicExchange.DeliveryQuestion(brief.Replace("Exchange", "Discard"), full));
        Assert.Null(RelicExchange.DeliveryQuestion(brief, full.Replace("lnum3", "lnum1")));
        Assert.Null(RelicExchange.DeliveryQuestion(brief, full.Replace("Item", "Action")));
        Assert.Null(RelicExchange.DeliveryQuestion(brief, full.Replace("lnum4", "lnum43").Replace("lnum3", "2")));
        Assert.Null(RelicExchange.DeliveryQuestion(brief, full.Replace("Exchange", "Discard")));
        const string outgoing = "Splendorous Saw", incoming = "Augmented Splendorous Saw";
        var bound = RelicExchange.BindDelivery(shape, Stage, (_, _, _, _) =>
            "Exchange 1 Splendorous Saw for the following item?\n\nAugmented Splendorous Saw x 1");
        Assert.NotNull(bound);
        Assert.Single(bound.Parts);
        bool Fits(string text) => bound.Fits(text);
        Assert.True(Fits($"Exchange 1 {outgoing} for the following item?\n\n{incoming} x 1"));
        Assert.False(Fits($"Exchange 1 {outgoing} for the following item?"));
        Assert.False(Fits($"Exchange 2 {outgoing} for the following item? {incoming} x 1"));
        Assert.False(Fits($"Exchange 1 {outgoing} for the following item? {incoming} x 2"));
        Assert.False(Fits($"Exchange 1 {incoming} for the following item? {outgoing} x 1"));
    }

    [Fact]
    public void WholeToolNamesMustOccupySeparateGapsOfTheExchangeQuestionInOrder()
    {
        const string previous = "Splendorous Saw", incoming = "Augmented Splendorous Saw";
        var question = RelicExchange.DeliveryQuestion(Brief, Detailed)!;
        var bound = RelicExchange.BindDelivery(question, Stage, (_, _, _, _) =>
            "Exchange 1 Splendorous Saw for the following item? Augmented Splendorous Saw x1")!;
        Assert.True(bound.Fits($"Exchange 1 {previous} for the following item? {incoming} x1"));
        Assert.False(bound.Fits($"Exchange 1 another tool for the following item? {incoming} x1"));
        Assert.False(bound.Fits($"Exchange 1 {incoming} for the following item? {previous} x1"));
        Assert.False(bound.Fits($"Exchange 1 Replica {previous} for the following item? {incoming} x1"));
        Assert.False(bound.Fits($"Exchange 1 {previous} for the following item? {incoming} x2"));
        Assert.Equal(-1, RelicExchange.MenuEntry(["Other", "Other"], "Other"));
        Assert.Equal(1, RelicExchange.MenuEntry(["Other", "Trade Goods Exchange"], "Trade Goods Exchange"));
    }

    [Fact]
    public void AReservationMayShareAStackButCannotBeSpentOrHideAShortfall()
    {
        var stock = Stock(Old, Spare, Parts with { Count = 61 });
        stock.Reservations.Reserve("another", 38772, false, 1, DateTime.UnixEpoch);
        Assert.True(RelicPlan.From(8, Stage, stock).Ready);
        stock.Reservations.Reserve("another", 38772, false, 1, DateTime.UnixEpoch);
        Assert.False(RelicPlan.From(8, Stage, stock).Ready);
        Assert.Equal(59, stock.FreeInBags(38772));
    }

    [Fact]
    public void MixedRatingsWithoutRowEvidenceNeverTradeEvenWhenTheBagIndexPays()
    {
        var trade = new RelicTrade(Stage.Components[0].Sources[0], Parts.Item);
        foreach (var ratings in new[] { new[] { 539, 900 }, new[] { 900, 539 } })
        {
            var unknown = trade.Choose(ratings, Array.IndexOf(ratings, 900));
            Assert.False(unknown.CanTrade);
            Assert.Equal(-1, unknown.Index);
            Assert.Equal(539, unknown.Low!.Rating);
            Assert.False(unknown.Low.CanAccept);
        }
        Assert.True(trade.Choose([540, 900], selected: 1).CanTrade);
    }

    [Fact]
    public void OfferedCopySelectionPreservesIndicesAndRequiresAFreshPayingSelection()
    {
        var trade = new RelicTrade(Stage.Components[0].Sources[0], Parts.Item);
        var choice = trade.Choose([540, 539, 100], selected: 0, rendered: [539, 540, 100]);
        Assert.Equal(1, choice.Index);
        Assert.False(choice.CanTrade);
        Assert.True(trade.Choose([540, 539, 100], selected: 1, rendered: [539, 540, 100]).CanTrade);
        Assert.False(trade.Choose([539, 540, 100], selected: 1, rendered: [540, 539, 100]).CanTrade);
        Assert.True(trade.Choose([539, 900], selected: 0, rendered: [900, 539]).CanTrade);
        Assert.Equal(2, trade.Choose([540, 900, 539], 0, [false, true, false], [539, 540, 900]).Index);
        Assert.False(trade.Choose([540, 900, 539], 1, [false, true, false], [539, 540, 900]).CanTrade);
        Assert.NotNull(trade.Choose([900, 539], 0, rendered: [900]).Low);
        Assert.NotNull(trade.Choose([900, 539], 0, rendered: [900, 900]).Low);
        Assert.NotNull(trade.Choose([900, 539, 539], 0, rendered: [900, 900, 539]).Low);
        var unpaid = trade.Choose([539, 100], selected: 1);
        Assert.False(unpaid.CanTrade);
        Assert.Equal(-1, unpaid.Index);
        Assert.False(unpaid.Low!.CanAccept);
    }

    [Fact]
    public void DisabledPayingCopiesStopImmediatelyWithoutASelectionOrAQualityChoice()
    {
        var trade = new RelicTrade(Stage.Components[0].Sources[0], Parts.Item);
        var all = trade.Choose([540, 900], 0, [true, true]);
        var mixed = trade.Choose([900, 539], 1, [false, true], [539, 900]);
        var noRowsEnabled = trade.Choose([900, 539], 1, [true, true]);
        foreach (var offer in new[] { all, mixed, noRowsEnabled })
        {
            Assert.False(offer.CanTrade);
            Assert.Equal(-1, offer.Index);
            Assert.Null(offer.Low);
            Assert.Equal("The shop won't take the paying copy right now.", offer.StopReason);
        }
        Assert.Null(trade.Choose([539], 0, [true]).StopReason);
        Assert.NotNull(trade.Choose([900, 539], 0, [true, false]).Low);
        Assert.Null(trade.Choose([540, 900], 0, [true, false]).StopReason);
    }

    [Fact]
    public void NoPayingCopyDuringConversionReturnsToQualityEvenAfterRetry()
    {
        var chair = new RelicSlot(38756, 1, RelicPlace.Bag, 2, 4, Rating: 539);
        var stock = Stock(Old, Spare, Parts with { Count = 57 }, chair);
        var run = new RelicRunState();
        var first = RelicPlan.From(8, Stage, stock, run);
        Assert.False(first.Ready);
        Assert.True(run.Retry(1, first.Low));
        var again = RelicPlan.From(8, Stage, stock, run);
        Assert.Equal(first.Low, again.Unpaid);
        Assert.Null(again.Trade);
        Assert.False(again.Ready);
        Assert.Null(RelicPlan.From(8, Stage, Stock(Old, Spare, Parts, chair), run).Unpaid);
    }

    [Fact]
    public void ARecheckCanKeepAnUnpaidChairAndUseAPayingOneWithoutFurtherPrompts()
    {
        var chair = new RelicSlot(38756, 1, RelicPlace.Bag, 2, 4, Rating: 539);
        var stock = Stock(Old, Spare, Parts with { Count = 57 }, chair, chair with { Rating = 900, Slot = 5 });
        var run = new RelicRunState();
        var first = RelicPlan.From(8, Stage, stock, run);
        Assert.True(first.Ready);
        Assert.False(first.Low!.CanAccept);
        Assert.True(run.Retry(1, first.Low));
        var after = RelicPlan.From(8, Stage, stock, run);
        Assert.Null(after.Low);
        Assert.Equal(38756u, after.Trade!.Source.Item);
        Assert.False(run.Approved(first.Low));
        Assert.False(run.Retry(1, first.Low));
    }

    [Fact]
    public void GearsetUpdateRequiresTheSameSetAndAllOtherSlotsIncludingQuality()
    {
        uint[] saved = [2500, 1003000, 0, 450, 0, 0, 0, 0, 1000, 0, 0, 0, 0, 0];
        uint[] worn = [38726, .. saved.Skip(1)];
        Assert.True(RelicExchange.CanUpdate(4, 4, 2500, 38726, saved, worn));
        Assert.False(RelicExchange.CanUpdate(4, 2, 2500, 38726, saved, worn));
        Assert.False(RelicExchange.CanUpdate(4, 4, 2500, 38726, saved, worn[..13]));
        Assert.False(RelicExchange.CanUpdate(4, 4, 2400, 38726, saved, worn));
        worn[1] = 3000;
        Assert.False(RelicExchange.CanUpdate(4, 4, 2500, 38726, saved, worn));
    }

    [Fact]
    public void OnlyTheFirstReadyJobIsOfferedAndAnUnacceptedStageCanBeTaken()
    {
        var stock = Stock(Old, Spare, Parts);
        var plan = RelicPlan.From(8, Stage, stock);
        var needs = new RelicNeeds(Stage, false, [], 0, 0);
        var ready = new RelicStatus(needs, [new RelicReason.StageQuest(Stage.Quest, null)]) { Plan = plan };
        var wrong = ready with { Missing = [new RelicReason.StageQuest(Stage.Quest, 9)] };
        var shortByOne = ready with { Plan = RelicPlan.From(8, Stage, Stock(Old, Spare, Parts with { Count = 59 })) };
        var snapshot = new RelicSnapshot(new Dictionary<uint, RelicStatus>
        {
            [9] = wrong, [11] = shortByOne, [10] = ready, [8] = ready,
        }, new Dictionary<uint, uint>());
        Assert.False(wrong.CanStart);
        Assert.False(shortByOne.CanStart);
        Assert.True(ready.CanStart);
        Assert.Equal(10u, snapshot.FirstReady);
        Assert.Equal(8u, (snapshot with { LastFinished = 10 }).FirstReady);
        Assert.Equal(10u, (snapshot with { LastFinished = 8 }).FirstReady);
        Assert.Equal(10u, (snapshot with { LastFinished = 16 }).FirstReady);
    }

    [Fact]
    public void NoQualityDecisionCanReopenAnUnresolvedAcceptance()
    {
        var saved = new RelicRunState { Pending = RelicPending.Accept(Stage) };
        var low = RelicQuality.Review(38756, 540, Stage.Components[0].Sources[0].Rating)!;
        Assert.False(saved.Accept(low));
        Assert.False(saved.Retry(2, low));
        Assert.Null(saved.RetriesLeft);
        Assert.NotNull(saved.Pending);
    }

    [Fact]
    public void AReceiptNeedsTheComponentsTooAndCannotBeClaimedWithASecondIncomingCopy()
    {
        var before = Stock(Old with { Place = RelicPlace.Chest }, Parts with { Count = 61 });
        var pending = RelicPending.Delivery(Stage, before);
        var incoming = Old with { Item = Stage.Tool };
        Assert.Equal(Receipt.Wait, pending.Check(Stage, Stock(incoming, Parts with { Count = 61 }), 8, 8));
        Assert.Equal(Receipt.Pause, pending.Check(Stage, Stock(incoming, incoming, Parts with { Count = 1 }), 8, null, true));
        Assert.Equal(Receipt.Confirmed, pending.Check(Stage, Stock(incoming, Parts with { Count = 1 }), 8, null, true));
    }
}
