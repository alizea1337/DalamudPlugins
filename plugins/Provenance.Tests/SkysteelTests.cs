using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Provenance.Core.Logic.Inventory;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Relics.Logic;
using Xunit;

namespace Provenance.Tests;

public class SkysteelTests
{
    // tool-upgrades.csv, tool-shops.csv and quests.csv. MIN is not the ninth prototype in the gil shop.
    [Theory]
    [InlineData(8, 29612, 29623, 29634, 30282, 30293, 31714)]
    [InlineData(16, 29621, 29632, 29643, 30291, 30302, 31723)]
    [InlineData(18, 29622, 29633, 29644, 30292, 30303, 31724)]
    public void ShopAndQuestRowsFormOneChain(uint job, uint start, uint plus, uint dragon, uint augmented, uint sung, uint last)
    {
        var tools = new[] { start, plus, dragon, augmented, sung, last };
        uint[] levels = [455, 475, 485, 500, 510];
        var track = RelicTrack.Skysteel;
        var stages = levels.Select((level, i) => track.Stage(job, i + 1, tools[i], tools[i + 1], level, [])).ToArray();
        Assert.Equal(new uint[] { 0, 0, 69429, 69430, 69519 }, stages.Select(s => s.Quest));
        Assert.Equal(new uint[] { 1032900, 1032900, 1032899, 1032899, 1035012 }, stages.Select(s => s.Npc));
        Assert.Equal(new uint[] { 1770066, 1770067, 0, 0, 0 }, stages.Select(s => s.Shop));
        Assert.Equal(new uint[] { 67783, 69208, 69384, 69385, 69428, 69518 }, stages[^1].StoryGates);
        Assert.Equal(tools.Take(5).Select((id, i) => job >= 16 && i < 2 ? 0u : id), stages.Select(s => s.RequiredTool));
        var held = new Dictionary<uint, int>();
        for (var i = 0; i < tools.Length; i++)
        {
            held[tools[i]] = 1;
            var next = RelicProgress.Next(stages, held, []);
            if (i == 5) Assert.Null(next);
            else Assert.Equal(tools[i + 1], next!.Stage.Tool);
        }
    }

    [Fact]
    public void SwitchingLinesPreservesOldSavesAndKeepsClassAndCharacterProgressSeparate()
    {
        var settings = JsonConvert.DeserializeObject<RelicProgressSettings>(
            """{"CompletedStages":{"42":{"8":4}},"LastFinished":{"42":8}}""")!;
        Assert.Equal(RelicSeries.Splendorous, settings.Series);
        settings.Series = RelicSeries.Skysteel;
        Assert.Empty(settings.Earned(settings.Series));
        settings.Earned(settings.Series)[42] = new() { [8] = 2 };
        settings.Last(settings.Series)[42] = 16;
        var saved = JsonConvert.DeserializeObject<RelicProgressSettings>(JsonConvert.SerializeObject(settings))!;
        Assert.Equal(2, saved.Earned(saved.Series)[42][8]);
        Assert.Equal(16u, saved.Last(saved.Series)[42]);
        Assert.False(saved.Earned(saved.Series).ContainsKey(43));
        saved.Series = RelicSeries.Splendorous;
        Assert.Equal(4, saved.Earned(saved.Series)[42][8]);
        Assert.Equal(8u, saved.Last(saved.Series)[42]);
    }

    private static RelicLine Carpenter()
    {
        uint[] tools = [29612, 29623, 29634, 30282, 30293, 31714];
        uint[] levels = [455, 475, 485, 500, 510];
        return new(8, new(tools[0], 263022, 1, 80000, 69384) { Row = 0 },
            levels.Select((level, i) => RelicTrack.Skysteel.Stage(8, i + 1, tools[i], tools[i + 1], level, [])).ToArray(), null);
    }

    [Fact]
    public void InspectionMustBeTakenForDenysThenFinishedBeforeNimie()
    {
        var line = Carpenter();
        var story = new HashSet<uint> { 67783, 69208, 69384 };
        var accepted = new Dictionary<uint, uint>();
        var held = new Dictionary<uint, int> { [29679] = 1 };
        var reading = new RelicReading(story, accepted, held, [], true, new Dictionary<uint, int>());
        RelicStatus Next() => RelicProgress.Reconcile(line, 29679, reading);
        Assert.IsType<RelicReason.StoryQuest>(Next().QuestBlocker);
        accepted[69385] = 8;
        Assert.True(Next().FromCoffer);
        Assert.Null(Next().QuestBlocker);
        Assert.Empty(Next().Missing.OfType<RelicReason.StageQuest>());
        held[29623] = 1;
        Assert.True(Next().ReadyToHandIn);
        held[29634] = 1;
        Assert.Equal(69385u, Assert.IsType<RelicReason.StoryQuest>(Next().QuestBlocker).Quest);
        story.UnionWith([69385, 69428]);
        Assert.Null(Next().QuestBlocker);
        accepted[69429] = 16;
        Assert.Equal(16u, Assert.IsType<RelicReason.StageQuest>(Next().QuestBlocker).AcceptedAs);
        accepted[69429] = 8;
        Assert.True(Next().ReadyToHandIn);
        Assert.Null(Next().WithClass(80, true).ClassProblem);
        Assert.NotNull(Next().WithClass(79, true).ClassProblem);
    }

    private static RelicStock Stock(params RelicSlot[] slots) => new(true, slots, new ItemReservations([]));
    private static RelicSlot Bag(uint item, int count, uint job = 0, bool hq = false) =>
        new(item, count, RelicPlace.Bag, 1, (int)item, Job: job, Hq: hq);
    private static RelicSlot Spare(uint job) => new(2500, 1, RelicPlace.Equipped, 0, 0, Job: job);

    [Fact]
    public void DenysTakesOnlyHighQualityCraftsAndRequiresAllThreeChanges()
    {
        var stage = Carpenter().Stages[0] with { Row = 0, Components = [new(29645, 20, [], Hq: true)] };
        RelicStock Bags(int hq) => Stock(Spare(8), Bag(29612, 1, 8), Bag(29645, 50), Bag(29645, hq, hq: true));
        Assert.False(Bags(19).CanDeliver(8, stage, 2500));
        var plan = RelicPlan.From(8, stage, Bags(19), produce: true);
        Assert.True(plan.Ready, plan.Problem);
        var craft = Assert.Single(plan.Production);
        Assert.True(craft.Hq);
        Assert.Equal(1, craft.Count);
        Assert.Equal(new RelicHold(29645, 19, false, true), Assert.Single(plan.Items));
        Assert.True(Bags(21).CanDeliver(8, stage, 2500));
        var pending = RelicPending.Delivery(stage, Bags(21));
        var after = Stock(Spare(8), Bag(29623, 1, 8), Bag(29645, 50), Bag(29645, 1, hq: true));
        Assert.Equal(Receipt.Confirmed, pending.Check(stage, after, 8, null));
        foreach (var bad in new[]
        {
            after with { Loaded = false },
            after with { Slots = [.. after.Slots, Bag(29612, 1, 8)] },
            after with { Slots = [Spare(8), Bag(29645, 1, hq: true)] },
            Stock(Spare(8), Bag(29623, 1, 8), Bag(29645, 30), Bag(29645, 21, hq: true)),
        }) Assert.Equal(Receipt.Pause, pending.Check(stage, bad, 8, null, resume: true));
    }

    [Fact]
    public void EverSkywardConvertsOnlyTheMissingPotsAndDeliversBothStacks()
    {
        var barter = new RelicBarter(1770303, 2, 31127, 10);
        var stage = RelicTrack.Skysteel.Stage(16, 3, 29643, 30291, 485,
            [new(30335, 50, [], Barter: barter), new(31128, 180, [])]);
        RelicStock Bags(int pots, int ore) => Stock(Spare(16), Bag(29643, 1, 16), Bag(30335, pots), Bag(31128, 180), Bag(31127, ore));
        var before = Bags(48, 14);
        Assert.Equal(Receipt.Pause, RelicPending.Accept(stage).Check(stage, before, 16, 8));
        Assert.Equal(Receipt.Confirmed, RelicPending.Accept(stage).Check(stage, before, 16, 16));
        var work = RelicPlan.From(16, stage, before, produce: true);
        Assert.Equal(6, Assert.Single(work.Production).Count);
        Assert.Contains(new RelicHold(31127, 14, false), work.Items);
        var ready = Bags(48, 20);
        var trade = RelicPlan.From(16, stage, ready).Barter!;
        Assert.Equal(2, trade.Count);
        var exchange = RelicPending.Barter(ready, trade);
        Assert.Equal(Receipt.Wait, exchange.Check(stage, Bags(50, 10), 16, 16));
        Assert.Equal(Receipt.Wait, exchange.Check(stage, Bags(49, 0), 16, 16));
        var paid = Bags(50, 0);
        Assert.Equal(Receipt.Confirmed, exchange.Check(stage, paid, 16, 16));
        Assert.True(paid.CanDeliver(16, stage, 2500));
        var pending = RelicPending.Delivery(stage, paid);
        var after = Stock(Spare(16), Bag(30291, 1, 16));
        Assert.Equal(Receipt.Wait, pending.Check(stage, after with { Slots = [.. after.Slots, Bag(31128, 1)] }, 16, null));
        Assert.Equal(Receipt.Confirmed, pending.Check(stage, after, 16, null));
    }


    [Fact]
    public void PrototypeUsesTheRemainingGilAllowanceAndAChestAndBalanceReceipt()
    {
        var line = Carpenter();
        var bags = Stock(Spare(8));
        var reading = new RelicReading(new HashSet<uint>(line.Stages[0].StoryGates),
            new Dictionary<uint, uint>(), new Dictionary<uint, int>(), [], true, new Dictionary<uint, int> { [1] = 90000 });
        RelicRoute Forecast(int limit) => RelicRoute.Plan([line], 29679, reading, bags, 1, false,
            (_, status, _, _) => status, 5000, gilLimit: new(limit));
        Assert.Empty(Forecast(84999).Stages);
        var route = Forecast(85000);
        var consent = route.Consent(_ => "CRP", id => id == 29612 ? "Saw" : "Saw +1", "Denys", _ => "gil");
        Assert.Contains("Saw", consent);
        Assert.Contains("Denys", consent);
        Assert.Equal(2, new string(consent.Where(char.IsDigit).ToArray()).Split("80000").Length - 1);
        Assert.Equal(line.Base, Assert.Single(route.Stages).Purchase);
        var status = RelicProgress.Reconcile(line, 29679, reading).WithPlan(8, bags, 29679, gilLimit: new(85000), gilSpent: 5000);
        var run = route.Start().BeginStage(status, bags);
        run.GilSpent = 5000;
        Assert.False(run.BuyBase(status, 8, 85000, () => { }, () => true, security: 84999));
        Assert.False(run.BuyBase(status, 8, 85000, () => { }, () => true, unitCap: 79999));
        Assert.Null(run.Pending);
        Assert.False(run.BuyBase(status, 8, 84999, () => { }, () => true));
        Assert.True(run.BuyBase(status, 8, 85000, () => { }, () => true));
        Assert.False(run.CanConfirmBase(status, 8, 85000, security: 84999));
        Assert.False(run.CanConfirmBase(status, 8, 85000, unitCap: 79999));
        Assert.True(run.CanConfirmBase(status, 8, 85000, security: 85000, unitCap: 80000));
        Assert.False(run.CanConfirmBase(status, 8, 84999));
        Assert.True(run.CanConfirmBase(status, 8, 85000));
        var after = Stock(Spare(8), Bag(29612, 1, 8) with { Place = RelicPlace.Chest });
        Assert.False(run.ReceiveBase(bags, 10000));
        Assert.False(run.ReceiveBase(after, 10001));
        Assert.True(run.ReceiveBase(after, 10000));
        Assert.False(run.ReceiveBase(after, 10000));
        Assert.Equal(85000, run.GilSpent);
        Assert.Equal(0, run.ScripSpent);
        var coffer = reading with { Held = new Dictionary<uint, int> { [29679] = 1 } };
        Assert.Null(RelicProgress.Reconcile(line, 29679, coffer).BaseOffer);
    }


    [Fact]
    public void PrototypeFollowsTheUniqueLiveItemAndPriceEvenWhenRowsMove()
    {
        var price = Carpenter().Base;
        (uint Item, long Cost)[] rows = [(29621, 80000), (29612, 80000)];
        Assert.Equal(1, price.PrototypeIndex(rows.Length, i => rows[i]));
        rows[0] = rows[1];
        Assert.Equal(-1, price.PrototypeIndex(rows.Length, i => rows[i]));
        rows[0] = (29612, 80001);
        rows[1] = (29621, 80000);
        Assert.Equal(-1, price.PrototypeIndex(rows.Length, i => rows[i]));
    }

    [Fact]
    public void EmptySecondRewardHasTheSheetDefaultCountOfOne()
    {
        Assert.True(RelicPurchase.EmptyReward(0, 1));
        Assert.True(RelicPurchase.EmptyReward(0, 0));
        Assert.False(RelicPurchase.EmptyReward(29612, 1));
        Assert.False(RelicPurchase.EmptyReward(0, 2));
    }

    private sealed class Expedition : IActivity
    {
        public string Name => "relics";
        public string BusyMessage => "";
        public bool Active => true;
        public bool Working => true;
        public bool Paused => false;
        public void Tick() { }
        public void Unload() { }
        public void Note(string text) { }
        public void Stop(string? reason = null, bool problem = false, bool now = false) { }
    }

    private sealed class Supply : IDiademSupply, IDiademTrip
    {
        public string? Refusal(DiademRequest request) => request.Inspected ? null : "Unconfirmed points in territory 901.";
        public List<DiademRequest> Requests { get; } = [];
        public bool Active { get; private set; } = true;
        public string Status => "";
        public string? Failure => null;
        public int Received { get; private set; }
        public DiademOrder GatherFor(IActivity owner, DiademRequest request)
        {
            Assert.Equal("relics", owner.Name);
            Requests.Add(request);
            Active = true;
            Received = 0;
            return request.Inspected ? new(request, this) : new("Unconfirmed points in territory 901.");
        }
        public void Tick() { Received = Requests.Last().Count; Active = false; }
        public void Stop(bool now) => Active = false;
        public bool Problem { get; private set; }
        public void Stop(bool now, bool problem) { Active = !now; Problem = problem; }
    }

    [Fact]
    public void RequestOnlyMissingRawOrApprovedUnitsAndPassTheReasonToThePlayer()
    {
        var stage = RelicTrack.Skysteel.Stage(16, 5, 30302, 31723, 510,
            [new(31747, 25, [], Barter: new(1770332, 1, 31769, 30, true))]);
        var plan = RelicPlan.From(16, stage, Stock(Spare(16), Bag(30302, 1, 16), Bag(31747, 5), Bag(31769, 17)), produce: true);
        var raw = Assert.Single(plan.Production);
        var source = new Supply();
        var owner = new Expedition();
        var inspected = new HashSet<uint> { 31991, 31995 };
        var order = RelicSupply.Need(stage, new() { ItemId = raw.ItemId, Needed = raw.Count }, inspected);
        var reason = RelicSupply.Preflight(source, order!.Value, "Raw Jade");
        Assert.Contains("territory 901", reason);
        Assert.Contains("583", reason);
        Assert.Empty(source.Requests);
        var trip = new RelicSupply(source, owner, order.Value, 0);
        Assert.Equal(new DiademRequest(31769, 583, MainHand: 30302), Assert.Single(source.Requests));
        Assert.Contains("territory 901", trip.Status);
        Assert.DoesNotContain(trip.Status, trip.PlayerStep("Raw Jade"));
        Assert.Contains("Raw Jade", trip.PlayerStep("Raw Jade"));
        var craft = Carpenter().Stages[4];
        var logs = RelicSupply.Need(craft, new() { ItemId = 31991, Needed = 100, FromStock = 12 }, inspected);
        var state = new RelicRunState();
        Assert.Equal(30302u, state.ProductionTool(stage, order));
        Assert.Equal(0u, state.ProductionTool(craft, null));
        Assert.True(state.BeginSupply(logs!.Value));
        Assert.Equal(0u, state.ProductionTool(craft, logs));
        Assert.Equal(craft.Previous, state.ProductionTool(craft, null));
        Assert.Null(RelicSupply.Need(craft, new() { ItemId = 31995, Needed = 100, FromStock = 100 }, inspected));
        Assert.Null(RelicSupply.Need(craft, new() { ItemId = 31758, Needed = 20 }, inspected));
        trip = new RelicSupply(source, owner, logs!.Value, 1);
        Assert.Equal(new DiademRequest(31991, 88, true), source.Requests.Last());
        Assert.Equal(DiademResult.Working, trip.Order.Result);
        trip.Tick(50, waiting: true);
        Assert.Equal(DiademResult.Working, trip.Order.Result);
        trip.Tick(51, waiting: false);
        Assert.Equal(DiademResult.Done, trip.Order.Result);
        Assert.Null(trip.PlayerStep("Log"));
        var stuck = new RelicSupply(new Supply(), owner, logs.Value, 0);
        stuck.Tick(86400000, waiting: true);
        Assert.Equal(DiademResult.Interrupted, stuck.Order.Result);
        Assert.Contains("too long", stuck.Status);
    }

    [Fact]
    public void A_delegated_trip_survives_a_temporary_missing_character_without_acting_or_restarting()
    {
        var source = new Supply();
        var trip = new RelicSupply(source, new Expedition(), new(31991, 88, true), 0);
        Assert.Equal(RelicSupply.Traveller.Waiting, trip.CheckCharacter(50, 42, 0, true, true));
        trip.Tick(50, waiting: true);
        Assert.Equal(RelicSupply.Traveller.Waiting, trip.CheckCharacter(76000, 42, 0, true, false));
        trip.Tick(76000, waiting: true);
        Assert.Equal(DiademResult.Working, trip.Order.Result);
        Assert.Equal(0, source.Received);
        Assert.Equal(RelicSupply.Traveller.Waiting, trip.CheckCharacter(77000, 42, 42, true, true));
        Assert.Equal(RelicSupply.Traveller.Ready, trip.CheckCharacter(78000, 42, 42, true, false));
        trip.Tick(78000, waiting: false);
        Assert.Single(source.Requests);
        Assert.Equal(DiademResult.Done, trip.Order.Result);
    }

    [Fact]
    public void A_missing_character_is_bounded_and_never_excuses_a_logout_or_a_different_character()
    {
        var trip = new RelicSupply(new Supply(), new Expedition(), new(31991, 88, true), 0);
        Assert.Equal(RelicSupply.Traveller.Waiting, trip.CheckCharacter(100, 42, 0, true, false));
        Assert.Equal(RelicSupply.Traveller.Changed, trip.CheckCharacter(200, 42, 99, true, true));
        Assert.Equal(RelicSupply.Traveller.Changed, trip.CheckCharacter(200, 42, 0, false, true));
        Assert.Equal(RelicSupply.Traveller.Changed, trip.CheckCharacter(200, 42, 42, false, true));
        Assert.Equal(RelicSupply.Traveller.TimedOut, trip.CheckCharacter(120100, 42, 0, true, true));
    }

    [Fact]
    public void A_knock_out_a_logout_and_a_loading_screen_each_mean_something_else_to_a_trip()
    {
        var standing = new RelicSupply.Frame(LoggedIn: true, LoggingOut: false, Alive: true,
            ChangingArea: false, Territory: 939, Job: 16, BagsReady: true);
        (string Frame, ulong Who, RelicSupply.Frame Seen, RelicSupply.Traveller Expected)[] table =
        [
            ("on the way", 42, standing, RelicSupply.Traveller.Ready),
            ("loading screen", 42, standing with { ChangingArea = true }, RelicSupply.Traveller.Waiting),
            ("no character object yet", 42, standing with { Alive = null }, RelicSupply.Traveller.Waiting),
            ("between two zones", 42, standing with { Territory = 0 }, RelicSupply.Traveller.Waiting),
            ("class not loaded", 42, standing with { Job = 0 }, RelicSupply.Traveller.Waiting),
            ("bags not loaded", 42, standing with { BagsReady = false }, RelicSupply.Traveller.Waiting),
            ("character id not loaded", 0, standing, RelicSupply.Traveller.Waiting),
            ("knocked out", 42, standing with { Alive = false }, RelicSupply.Traveller.Fallen),
            ("knocked out, bags not loaded", 42, standing with { Alive = false, BagsReady = false }, RelicSupply.Traveller.Fallen),
            ("knocked out, character id not loaded", 0, standing with { Alive = false }, RelicSupply.Traveller.Waiting),
            ("logged out", 42, standing with { LoggedIn = false }, RelicSupply.Traveller.Changed),
            ("logging out", 42, standing with { LoggingOut = true }, RelicSupply.Traveller.Changed),
            ("logging out while knocked out", 42, standing with { LoggingOut = true, Alive = false }, RelicSupply.Traveller.Changed),
            ("another character", 99, standing, RelicSupply.Traveller.Changed),
            ("another character, knocked out", 99, standing with { Alive = false }, RelicSupply.Traveller.Changed),
        ];
        foreach (var (frame, who, seen, expected) in table)
        {
            var trip = new RelicSupply(new Supply(), new Expedition(), new(31769, 750, MainHand: 30302), 0);
            Assert.Equal((frame, expected), (frame, trip.CheckCharacter(100, 42, who, seen)));
        }
    }

    [Fact]
    public void StoppingASupplyTripForcesAnImmediateStopAndKeepsTheProblemFlag()
    {
        var source = new Supply();
        var trip = new RelicSupply(source, new Expedition(), new(31991, 88, true), 0);
        trip.Stop(problem: true);
        Assert.False(source.Active);
        Assert.True(source.Problem);
        Assert.Equal(DiademResult.Interrupted, trip.Order.Result);
    }


    [Fact]
    public void OneToolAndTwoMaterialsMustMatchTheSelectedRowAndItsConfirmation()
    {
        var stage = RelicTrack.Skysteel.Stage(16, 1, 29621, 29632, 455,
            [new(29671, 340, []), new(29672, 120, [])]) with { Row = 8 };
        var order = RelicSwap.Upgrade(stage);
        RelicCost[] costs = [new(29621, 1), new(29671, 340), new(29672, 120)];
        Assert.True(order.Matches(8, 29632, 1, costs));
        Assert.False(order.Matches(9, 29632, 1, costs));
        Assert.False(order.Matches(8, 29631, 1, costs));
        Assert.False(order.Matches(8, 29632, 1, [costs[0], costs[1], new(29672, 119)]));
        var dialog = new DialogValue[35];
        dialog[8] = DialogValue.Of(29632);
        dialog[18] = DialogValue.Of(0);
        for (var i = 0; i < costs.Length; i++)
        {
            dialog[23 + i] = DialogValue.Of(costs[i].Item);
            dialog[29 + i] = DialogValue.Of(costs[i].Count);
        }
        Assert.True(order.Confirms(dialog));
        dialog[9] = DialogValue.Of(29633);
        Assert.False(order.Confirms(dialog));
        dialog[9] = DialogValue.Unset;
        dialog[31] = DialogValue.Of(119);
        Assert.False(order.Confirms(dialog));
        var pots = RelicSwap.Components(new(new(1770303, 2, 31127, 10), 30335, 50));
        Assert.True(pots.Matches(2, 30335, 1, [new(31127, 10)]));
        dialog = new DialogValue[35];
        dialog[8] = DialogValue.Of(30335);
        dialog[18] = DialogValue.Of(50);
        dialog[23] = DialogValue.Of(31127);
        dialog[29] = DialogValue.Of(10);
        Assert.False(pots.Confirms(dialog));
        dialog[29] = DialogValue.Of(500);
        Assert.True(pots.Confirms(dialog));
    }


    [Fact]
    public void BarterChecksThePhysicalDeltaWhenAnotherRunHoldsOnePot()
    {
        var stage = RelicTrack.Skysteel.Stage(16, 3, 29643, 30291, 485,
            [new(30335, 50, [], Barter: new(1770303, 2, 31127, 10))]);
        var before = Stock(Spare(16), Bag(29643, 1, 16), Bag(30335, 48), Bag(31127, 30));
        before.Reservations.Reserve("levequests", 30335, false, 1, DateTime.UtcNow);
        var batch = RelicPlan.From(16, stage, before).Barter!;
        Assert.Equal(3, batch.Count);
        var receipt = RelicPending.Barter(before, batch);
        Assert.Equal(Receipt.Wait, receipt.Check(stage, Stock(Bag(30335, 50)), 16, 16));
        Assert.Equal(Receipt.Confirmed, receipt.Check(stage, Stock(Bag(30335, 51)), 16, 16));
    }

    [Fact]
    public void AnActiveInspectionDoesNotInvalidateTheSavedFirstExchange()
    {
        var reading = new RelicReading(new HashSet<uint> { 67783, 69208, 69384 },
            new Dictionary<uint, uint> { [69385] = 8 }, new Dictionary<uint, int>(), [], true,
            new Dictionary<uint, int> { [1] = 80000 }, CompletedStages: new Dictionary<uint, int> { [8] = 1 });
        var next = RelicProgress.Reconcile(Carpenter(), 29679, reading);
        Assert.Equal(2, next.Next!.Stage.Number);
        Assert.Null(next.BaseOffer);
        Assert.Contains(new RelicReason.PreviousTool(29623), next.Missing);
    }


    [Fact]
    public void PrototypeChecksTheUnitCapAndNamesTheLowerSecurityLimit()
    {
        var line = Carpenter();
        var reading = new RelicReading(new HashSet<uint>(line.Stages[0].StoryGates),
            new Dictionary<uint, uint>(), new Dictionary<uint, int>(), [], true, new Dictionary<uint, int> { [1] = 90000 });
        var next = RelicProgress.Reconcile(line, 29679, reading);
        RelicStatus Preview(int security, uint cap) =>
            next.WithPlan(8, Stock(Spare(8)), 29679, gilLimit: new(100000, security, cap));
        Assert.Contains("cap", Preview(0, 79999).BaseProblem);
        Assert.Contains("Security", Preview(50000, 80000).BaseProblem);
        Assert.True(Preview(80000, 80000).CanStart);
        Assert.True(Preview(0, 0).CanStart);
    }

    [Fact]
    public void ARegisteredToolPromptMustBelongToTheSelectedExchange()
    {
        var swap = RelicSwap.Upgrade(Carpenter().Stages[0] with { Row = 2 });
        Assert.True(swap.OwnsPrompt(2, 20, 21, 20, 21, 21, 0));
        Assert.True(swap.OwnsPrompt(2, 20, 21, 20, 0, 0, 20));
        Assert.False(swap.OwnsPrompt(3, 20, 21, 20, 21, 21, 0));
        Assert.False(swap.OwnsPrompt(2, 20, 21, 40, 21, 21, 0));
        Assert.False(swap.OwnsPrompt(2, 20, 21, 20, 42, 42, 0));
        Assert.False(swap.OwnsPrompt(2, 20, 21, 20, 21, 0, 0));
    }


    [Fact]
    public void The_final_crafter_stage_shows_both_approved_materials_even_with_production_off()
    {
        var line = Carpenter();
        var recipe = new RelicRecipe(34587, true,
            [new(31758, 1), new(31991, 5), new(31995, 5), new(14, 3), new(15, 3)], new(31758, 1770907, 33913, 20, 0));
        var stage = line.Stages[4] with
        {
            Components = [new(31736, 60, [new(31750, new(470, 850, 1230, 1, 2, 3), Recipe: recipe)])],
        };
        var held = new Dictionary<uint, int> { [30293] = 1, [31991] = 12 };
        var reading = new RelicReading(new HashSet<uint>(), new Dictionary<uint, uint>(), held, [], true, new Dictionary<uint, int>())
            { Inspected = new HashSet<uint> { 31991, 31995 } };
        RelicStatus Preview(RelicReading state) => RelicProgress.Reconcile(line with { Stages = [stage] }, 29679, state);

        var status = Preview(reading);
        Assert.NotNull(status.QuestBlocker);
        Assert.Null(status.Trip);
        Assert.Equal(20, status.Next!.CraftsAtBestRating);
        Assert.Equal(400, status.Next.MaterialScrips);
        Assert.Equal(new DiademRequest[] { new(31991, 88, true), new(31995, 100, true) }, status.Diadem);

        held[31991] = 100;
        var withCredit = Preview(reading with { Collectables = [new(31750, 1230, 2)] });
        Assert.Equal(new DiademRequest(31995, 90, true), Assert.Single(withCredit.Diadem));
        held[31995] = 100;
        Assert.Empty(Preview(reading).Diadem);
    }

    [Fact]
    public void The_active_trip_keeps_the_stage_list_for_the_Plan_page_but_only_orders_one_item()
    {
        var source = new Supply();
        var first = new DiademRequest(31991, 88, Inspected: true);
        var second = new DiademRequest(31995, 100, Inspected: true);
        var stage = new List<DiademRequest> { first, second };
        var trip = new RelicSupply(source, new Expedition(), first, 0, stage);
        stage.Clear();
        Assert.Equal(new[] { first, second }, trip.Plan);
        Assert.Equal(first, Assert.Single(source.Requests));
        trip.Tick(1, waiting: true);
        Assert.Equal(2, trip.Plan.Count);
        trip.Tick(2, waiting: false);
        Assert.Empty(trip.Plan);
        var next = new RelicSupply(source, new Expedition(), second, 3);
        Assert.Equal(second, Assert.Single(next.Plan));
        next.Stop(problem: false);
        Assert.Empty(next.Plan);
        Assert.Equal(new[] { first, second }, source.Requests);
    }

    [Fact]
    public void The_preview_and_consent_list_all_shortfalls_but_only_one_trip_starts_at_a_time()
    {
        var stage = Carpenter().Stages[4];
        var stock = Stock(Spare(8), Bag(30293, 1, 8));
        var first = new DiademRequest(31991, 88, true);
        var second = new DiademRequest(31995, 100, true);
        var status = new RelicStatus(new(stage, false, [], 20, 400), [])
        {
            Plan = RelicPlan.From(8, stage, stock, produce: true),
            ProductionTrips = [first, second],
        };
        Assert.Equal(first, status.Trip);
        Assert.Null((status with { ProductionProblems = ["Missing an ingredient."] }).Trip);
        Assert.Equal(second, (status with { ProductionTrips = [second] }).Trip);
        var route = new RelicRoute([8], [RelicApproval.From(8, status)]);
        var message = route.Consent(_ => "Carpenter", i => i.ToString(), "Spanner", i => i.ToString());
        Assert.Contains("88 more × 31991", message);
        Assert.Contains("100 more × 31995", message);
        Assert.DoesNotContain("× 31758", message);
        Assert.False(route.Matches(new([8], [RelicApproval.From(8, status with { ProductionTrips = [second] })])));
    }

    [Theory]
    [InlineData(16, 30302, 31723, 31747, 31769)]
    [InlineData(17, 30301, 31722, 31745, 31767)]
    public void A_direct_Diadem_barter_needs_only_missing_raw_units_and_no_inspection(uint job, uint tool, uint result, uint part, uint raw)
    {
        var stage = RelicTrack.Skysteel.Stage(job, 5, tool, result, 510,
            [new(part, 25, [], Barter: new(1770332, 1, raw, 30, true))]);
        var held = new Dictionary<uint, int> { [tool] = 1, [part] = 5, [raw] = 17 };
        Assert.Equal(new DiademRequest(raw, 583, MainHand: tool), Assert.Single(RelicProgress.Next([stage], held, [])!.Diadem));
        held[raw] = 600;
        Assert.Empty(RelicProgress.Next([stage], held, [])!.Diadem);
    }

    [Fact]
    public void MaterialsAreQuotedForTheRemainingCraftsWithoutSpendingScripsOnTheBase()
    {
        var line = Carpenter();
        var recipe = new RelicRecipe(33761, false, [new(29661, 1)], new(29661, 1770907, 33913, 20, 0));
        var stage = line.Stages[0] with { Components = [new(29645, 20, [], true, recipe)] };
        var reading = new RelicReading(new HashSet<uint>(stage.StoryGates), new Dictionary<uint, uint>(),
            new Dictionary<uint, int> { [29645] = 2, [29661] = 3 }, [], true, new Dictionary<uint, int> { [1] = 80000, [33913] = 300 });
        var next = RelicProgress.Reconcile(line with { Stages = [stage] }, 29679, reading);
        Assert.Equal(18, next.Next!.CraftsAtBestRating);
        Assert.Equal(300, next.Next.MaterialScrips);
        Assert.Equal((recipe.SelectMaterial!, 15), Assert.Single(next.Next.Materials));
        Assert.Equal(80000, next.BaseOffer!.Cost);
        Assert.DoesNotContain(next.Missing, m => m is RelicReason.Scrips or RelicReason.CurrencyUnknown);
    }

    [Fact]
    public void APrototypePaidInGilDoesNotCoverTheCraftingScripShortfall()
    {
        var line = Carpenter();
        var recipe = new RelicRecipe(33761, false, [new(29661, 1)], new(29661, 1770907, 33913, 20, 0));
        var stage = line.Stages[0] with { Components = [new(29645, 20, [], true, recipe)] };
        var balances = new Dictionary<uint, int> { [1] = 90000, [33913] = 125 };
        var reading = new RelicReading(new HashSet<uint>(stage.StoryGates), new Dictionary<uint, uint>(),
            new Dictionary<uint, int> { [29661] = 5 }, [], true, balances);
        RelicStatus Preview() => RelicProgress.Reconcile(line with { Stages = [stage] }, 29679, reading);

        var status = Preview();
        Assert.Equal(90000, status.Balance);
        Assert.Equal(80000, status.BaseOffer!.Cost);
        Assert.Equal(300, status.Next!.MaterialScrips);
        Assert.Equal(new RelicReason.Scrips(33913, 175), Assert.Single(status.Steps(8, null).OfType<RelicReason.Scrips>()));

        balances.Remove(33913);
        Assert.Contains(new RelicReason.CurrencyUnknown(33913), Preview().Missing);
    }

    [Fact]
    public void AllComponentShortfallsUseTheirOwnPriceAndSpendSharedStockOnlyOnce()
    {
        var first = new RelicPurchase(29661, 1770907, 33913, 20, 0);
        var second = new RelicPurchase(31117, 1770907, 33913, 30, 0);
        var a = new RelicRecipe(1, false, [new(first.Item, 2)], first);
        var b = new RelicRecipe(2, false, [new(second.Item, 1)], second);
        var stage = Carpenter().Stages[0] with
        {
            Components = [new(10, 4, [], Recipe: a), new(11, 5, [], Recipe: b), new(12, 2, [], Recipe: a)],
        };
        var next = RelicProgress.Next([stage], new Dictionary<uint, int> { [29661] = 3, [31117] = 1 }, [])!;
        Assert.Equal(new[] { (first, 5), (second, 4), (first, 4) }, next.Materials);
        Assert.Equal(300, next.MaterialScrips);
    }

    [Theory]
    [InlineData(1, 29622, 29633, 29673, 40, 0)]
    [InlineData(2, 29633, 29644, 29678, 60, 0)]
    [InlineData(3, 29644, 30292, 31129, 60, 30339)]
    [InlineData(4, 30292, 30303, 31134, 70, 30340)]
    public void OrdinaryFishRequireTheirOwnBaitAndOnlyTheRemainingCatches(int number, uint previous,
        uint next, uint fish, int catches, uint component)
    {
        RelicComponent need = component == 0 ? new(fish, catches, [])
            : new(component, catches / 10, [], Barter: new(1770303, number + 1, fish, 10));
        var stage = RelicTrack.Skysteel.Stage(18, number, previous, next, 0, [need]);
        var line = new RelicLine(18, new(29622, 263022, 1, 80000, 69384), [stage], new(30136, 263021, 1, 100, 0));
        var reading = new RelicReading(new HashSet<uint>(stage.StoryGates), new Dictionary<uint, uint>(),
            new Dictionary<uint, int> { [previous] = 1, [fish] = 5, [30136] = 9 }, [], true, new Dictionary<uint, int>());
        var status = RelicProgress.Reconcile(line, 29679, reading);
        Assert.Equal(new RelicReason.Bait(30136, catches - 14), status.GilBait);
        var plan = RelicPlan.From(18, stage, Stock(Spare(18), Bag(previous, 1, 18), Bag(fish, 5)), produce: true);
        var order = Assert.Single(plan.Production);
        Assert.Equal(fish, order.ItemId);
        Assert.Equal(catches - 5, order.Count);
    }

    [Fact]
    public void TheTwoSkybuildersFishingQuotasAndRatingBandsAreIndependent()
    {
        var stage = RelicTrack.Skysteel.Stage(18, 5, 30303, 31724, 510,
            [new(31748, 200, [new(31770, new(126, 296, 305, 1, 2, 4))]),
             new(31749, 200, [new(31771, new(62, 147, 152, 1, 2, 4))])]);
        var stock = Stock(Spare(18), Bag(30303, 1, 18), Bag(31748, 12), Bag(31749, 4),
            Bag(31770, 1) with { Rating = 305 }, Bag(31771, 2) with { Rating = 147 });
        var orders = RelicPlan.From(18, stage, stock, produce: true).Production;
        Assert.Collection(orders, a => Assert.Equal((31770u, 46, 305), (a.ItemId, a.Count, a.Collectability)),
            b => Assert.Equal((31771u, 48, 152), (b.ItemId, b.Count, b.Collectability)));
        Assert.Equal(200, stage.Components[0].Missing(0, [new(31771, 152, 50)]).ToProduce);
        Assert.Equal(199, stage.Components[1].Missing(0, [new(31771, 62)]).ToProduce);
    }

    [Theory]
    [InlineData(8, 30293, 31714, 31736, 60, 31750, 470, 850, 1230, 2, 3, 20)]
    [InlineData(16, 30302, 31723, 31746, 250, 31768, 400, 700, 1000, 3, 7, 36)]
    public void SpannerUsesTheBestBandAndRoundsUpTheLastPart(uint job, uint previous, uint tool, uint part,
        int total, uint item, int low, int mid, int high, int middle, int best, int count)
    {
        var rate = new RelicRating(low, mid, high, 1, middle, best);
        var stage = RelicTrack.Skysteel.Stage(job, 5, previous, tool, 510, [new(part, total, [new(item, rate)])]);
        var plan = RelicPlan.From(job, stage, Stock(Spare(job), Bag(previous, 1, job)), produce: true);
        Assert.Equal(count, Assert.Single(plan.Production).Count);
        Assert.Equal(0, rate.Payout(low - 1));
        Assert.Equal(middle, rate.Payout(high - 1));
        Assert.Equal(best, rate.Payout(high));
    }


    [Fact]
    public void FullFishingQuotasFitAcrossSeveralTripsOnlyAfterVerifiedPayments()
    {
        var stage = RelicTrack.Skysteel.Stage(18, 5, 30303, 31724, 510,
            [new(31748, 200, [new(31770, new(126, 296, 305, 1, 2, 4))]),
             new(31749, 200, [new(31771, new(62, 147, 152, 1, 2, 4))])]);
        var run = new RelicRunState { Series = stage.Series, Quest = stage.Quest, Job = 18 };
        RelicPlan Plan(params RelicSlot[] fish) => RelicPlan.From(18, stage,
            Stock([Spare(18), Bag(30303, 1, 18), .. fish]), run, produce: true);
        var all = Plan();
        Assert.False(all.TradeFirst);
        Assert.Empty(all.Batch(0));
        Assert.Equal(100, all.Production.Sum(i => i.Count));
        Assert.Equal(new[] { 50, 7 }, all.Batch(57).Select(i => i.Count));
        var inBags = Plan(Bag(31770, 32) with { Rating = 305 });
        Assert.True(inBags.TradeFirst);
        Assert.False(Plan(Bag(31770, 32) with { Rating = 296 }).TradeFirst);
        var batch = all.Batch(32);
        Assert.True(run.TryPass(batch, stage.SplitQuotas));
        Assert.True(run.TryPass(batch, stage.SplitQuotas));
        Assert.False(run.TryPass(batch, stage.SplitQuotas));
        run.Converted = 32;
        var remaining = Plan(Bag(31748, 128));
        Assert.Equal(new[] { 18, 14 }, remaining.Batch(32).Select(i => i.Count));
        Assert.True(run.TryPass(remaining.Batch(32), stage.SplitQuotas));
    }

    [Fact]
    public void EachItemGetsJustOneTripPerRunEvenAfterProduction()
    {
        var source = new Supply();
        var owner = new Expedition();
        var run = new RelicRunState { Job = 8, Quest = 69519 };
        void Gather(uint id, int count)
        {
            var request = new DiademRequest(id, count, true);
            Assert.True(run.BeginSupply(request));
            var trip = new RelicSupply(source, owner, request, 0);
            trip.Tick(1, false);
            Assert.Equal(DiademResult.Done, trip.Order.Result);
            Assert.False(run.BeginSupply(request));
        }
        Gather(31991, 100);
        Gather(31995, 100);
        Assert.True(run.TryPass([new(31750, false, 20, 1230)]));
        Assert.False(run.BeginSupply(new(31991, 5, true)));
        // A reload ends the run. Only the player's Continue takes the saved stage up again.
        run = JsonConvert.DeserializeObject<RelicRunState>(JsonConvert.SerializeObject(run))!;
        Assert.True(run.BeginSupply(new(31995, 5, true)));
        Assert.False(run.BeginSupply(new(31995, 5, true)));
        Assert.Equal(new[] { 100, 100 }, source.Requests.Select(r => r.Count));
        var stage = Carpenter().Stages[0];
        var stock = Stock(Spare(8), Bag(stage.Previous, 1, 8));
        var status = new RelicStatus(new(stage, false, [], 0, 0), []).WithPlan(8, stock, 29679);
        run = new RelicJourney { Jobs = [8] }.BeginStage(status, stock, run);
        Gather(31991, 5);
    }

    [Fact]
    public void A_further_trip_counts_the_raw_items_an_unfinished_one_left_uninspected()
    {
        var logs = new DiademRequest(31991, 100, Inspected: true);
        var jade = new DiademRequest(31769, 750, MainHand: 30302);
        var run = new RelicRunState { Job = 8, Quest = 69519 };
        // Raw items the player had before the first trip are theirs.
        Assert.Equal(logs, run.NextTrip(logs));
        Assert.True(run.BeginSupply(logs));
        Assert.True(run.BeginSupply(jade));
        run = JsonConvert.DeserializeObject<RelicRunState>(JsonConvert.SerializeObject(run))!;
        Assert.Equal(logs with { Held = int.MaxValue }, run.NextTrip(logs));
        // Jade needs no inspection: what is in the bags is already off the count.
        Assert.Equal(jade, run.NextTrip(jade));
        Assert.Equal(0, run.NextTrip(new(31995, 100, Inspected: true)).Held);
    }

    [Fact]
    public void Each_Continue_allows_one_more_trip_for_what_the_bags_still_lack()
    {
        var stage = RelicTrack.Skysteel.Stage(16, 5, 30302, 31723, 510,
            [new(31747, 25, [], Barter: new(1770332, 1, 31769, 30, true))]);
        DiademRequest Missing(params RelicSlot[] jade)
        {
            var raw = Assert.Single(RelicPlan.From(16, stage, Stock([Spare(16), Bag(30302, 1, 16), .. jade]), produce: true).Production);
            return RelicSupply.Need(stage, new() { ItemId = raw.ItemId, Needed = raw.Count }, new HashSet<uint>())!.Value;
        }
        var run = new RelicRunState { Job = 16, Quest = 69519 };
        Assert.Equal(new DiademRequest(31769, 750, MainHand: 30302), Missing());
        Assert.True(run.BeginSupply(Missing()));
        // Cut short with 400 in the bags: this run stops, the next one fetches the other 350.
        var rest = Missing(Bag(31769, 400));
        Assert.Equal(350, rest.Count);
        Assert.False(run.MayTrip(rest));
        Assert.False(run.BeginSupply(rest));
        run.AllowTrips();
        Assert.True(run.MayTrip(rest));
        Assert.True(run.BeginSupply(rest));
        Assert.False(run.BeginSupply(rest));

        run.AllowTrips();
        run.Pending = new() { Decision = RelicDecision.Barter };
        Assert.False(run.BeginSupply(rest));
        run.Pending = null;
        Assert.True(run.BeginSupply(rest));
        Assert.False(run.BeginSupply(rest));
    }

    [Theory]
    [InlineData(0, true, true)]
    [InlineData(1, false, false)]
    public void OnlyTheFirstShopCanClaimTheCoffer(int index, bool acquired, bool starting)
    {
        var stage = Carpenter().Stages[index];
        var stock = Stock(Spare(8), Bag(stage.Previous, 1, 8));
        var status = new RelicStatus(new(stage, false, [], 0, 0), []).WithPlan(8, stock, 29679);
        var run = new RelicJourney { Jobs = [8] }.BeginStage(status, stock);
        run.BaseAcquired = acquired;
        var saved = JsonConvert.DeserializeObject<RelicRunState>(JsonConvert.SerializeObject(run))!;
        Assert.Equal(starting, saved.StartingStage);
    }


    [Fact]
    public void TheFirstTwoShopsHaveDistinctApprovalsAndShareOneCoffer()
    {
        var line = Carpenter();
        var bags = Stock(Spare(8), Bag(29679, 1));
        var story = new HashSet<uint> { 67783, 69208, 69384 };
        var reading = new RelicReading(story, new Dictionary<uint, uint> { [69385] = 8 },
            new Dictionary<uint, int> { [29679] = 1 }, [], true, new Dictionary<uint, int>());
        RelicRoute Forecast(int limit) => RelicRoute.Plan([line], 29679, reading, bags, limit, false,
            (_, status, _, _) => status, 0);
        Assert.Single(Forecast(1).Stages);
        var route = Forecast(5);
        Assert.Equal(new uint[] { 29623, 29634 }, route.Stages.Select(s => s.Tool));
        Assert.Equal(new uint[] { 29679, 0 }, route.Stages.Select(s => s.Coffer));
        Assert.All(route.Stages, s => Assert.Null(s.Purchase));
        var status = RelicProgress.Reconcile(line, 29679, reading).WithPlan(8, bags, 29679);
        var run = route.Start().BeginStage(status, bags);
        Assert.False(run.OpenCoffer(status, 16, true, () => { }, _ => true));
        Assert.True(run.OpenCoffer(status, 8, true, () => { }, id => id == 29679));
        Assert.Equal(Receipt.Confirmed, run.Pending!.Check(line.Stages[0], Stock(Bag(29612, 1, 8)), 8, null, coffer: 29679));
        story.UnionWith([69385, 69428]);
        Assert.Equal(69429u, Forecast(3).Stages.Last().Quest);
    }

    [Fact]
    public void BothTracksBuildStagesFromTheSameSheetInputs()
    {
        var stage = RelicTrack.Splendorous.Stage(8, 1, 38715, 38726, 590, [],
            questNpc: 1045068, story: [70000, 69139, 69191, 70266]);
        Assert.Equal(70267u, stage.Quest);
        Assert.Equal(0u, stage.Shop);
        Assert.Equal(0u, stage.StartGate);
        Assert.Equal(1045068u, stage.Npc);
        Assert.Equal(1045069u, stage.Trader);
        Assert.Equal(38715u, stage.RequiredTool);
        Assert.Equal(70266u, stage.StoryGates.Last());
    }


    [Fact]
    public void TheRecruitmentNoticeDoesNotShowUnresolvedGermanInflections()
    {
        var step = new RelicReason.StoryQuest(69208, false);
        var instruction = step.Instruction("Dem Himmel entgegen", "offiziell[a] Ausschreibung");
        Assert.Contains("Dem Himmel entgegen", instruction);
        Assert.DoesNotContain("[a]", instruction);
        Assert.Contains("recruitment notice", step.Instruction("Towards the Firmament", "recruitment notice"));
    }

}
