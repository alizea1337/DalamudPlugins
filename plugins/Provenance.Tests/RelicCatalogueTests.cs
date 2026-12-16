using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Provenance.Core.Logic.Inventory;
using Provenance.Modules.Relics.Logic;
using Xunit;

namespace Provenance.Tests;

public class RelicCatalogueTests
{
    // shop-dialogues.csv. Spanner's barter counter is reached through PreHandler 3539057.
    private static readonly RelicCounter[] Counters =
    [
        new(1032900, 1770066), new(1032900, 1770067), new(1032900, 3866625), new(1032900, 1770303),
        new(1035014, 3866628), new(1035014, 3539057, 1770332),
    ];

    [Fact]
    public void AStageCannotPlanATripIfAnySourceShopIsMissingAmbiguousOrAtAnotherVendor()
    {
        var stage = RelicTrack.Skysteel.Stage(16, 5, 30302, 31723, 510,
            [new(31746, 250, [new(31768, new(400, 700, 1000, 1, 3, 7), Shop: 3866628)]),
             new(31747, 25, [], Barter: new(1770332, 1, 31769, 30, true))]);
        var stock = new RelicStock(true, [new(2500, 1, RelicPlace.Equipped, 0, 0, Job: 16),
            new(30302, 1, RelicPlace.Chest, 1, 0, Job: 16)], new ItemReservations([]));
        RelicPlan Plan(params RelicCounter[] counters) => RelicPlan.From(16, stage.AtCounters(counters), stock, produce: true);
        Assert.True(Plan(Counters).Ready);
        foreach (var plan in new[] { Plan(Counters[..^1]), Plan([.. Counters, new(1032900, 1770332)]),
            Plan([.. Counters[..^1], new(1032900, 1770332)]) })
        {
            Assert.False(plan.Ready);
            Assert.Contains("1770332", plan.Problem);
            Assert.Empty(plan.Production);
        }
        var moved = stage.AtCounters([new(1032900, 3866628), new(1032900, 1770332)]);
        Assert.NotNull(moved.ExchangeProblem);
        var splendorous = RelicTrack.Splendorous.Stage(8, 1, 38715, 38726, 590,
            [new(38772, 60, [new(38756, new(540, 900, 0, 1, 3, 0), Shop: 3866631)])], 1045068, []);
        Assert.Equal(1045069u, splendorous.AtCounters([new(1045069, 3866631)]).Trader);
        Assert.NotNull(splendorous.AtCounters([new(1032900, 3866631)]).ExchangeProblem);
    }

    // GilShopItem 263022 and 263021 in tool-shops.csv. Category and level come from the linked Item.
    private static readonly RelicGilRow[] Gil =
    [
        new(263022, 0, 69384, new(29612, 9, 440), 80000),
        new(263022, 9, 69384, new(29621, 17, 440), 80000),
        new(263022, 10, 69384, new(29622, 19, 440), 80000),
        new(263021, 0, 0, new(4868, 0, 20), 36),
        new(263021, 2, 0, new(30136, 19, 430), 100),
    ];

    [Fact]
    public void GilOffersUseTheClassAndTheBaitSubrowAndRejectReplacements()
    {
        var offers = RelicRows.GilPrices(Gil, out var bait);
        Assert.Equal(30136u, bait);
        Assert.Equal(100, offers[bait].Cost);
        Assert.Equal(4, offers.Count);
        Assert.Equal(9, offers[29621].Row);
        Assert.Equal(69384u, offers[29621].RequiredQuest);
        Assert.Equal(80000, offers[29622].Cost);
        Assert.Throws<InvalidDataException>(() => RelicRows.GilPrices(Gil[..^1], out _));
        Assert.Throws<InvalidDataException>(() => RelicRows.GilPrices([.. Gil[..^1], Gil[^1] with { Tool = new(4868, 0, 20) }], out _));
        Assert.Throws<InvalidDataException>(() => RelicRows.GilPrices([Gil[0] with { Price = 0 }, Gil[^1]], out _));
        Assert.Throws<InvalidDataException>(() => RelicRows.GilPrices([Gil[0] with { Hq = true }, Gil[^1]], out _));
        Assert.Throws<InvalidDataException>(() => RelicRows.GilPrices([Gil[0] with { Tool = new(39754, 9, 1) }, Gil[^1]], out _));
    }

    [Fact]
    public void OnlyMinerAndBotanistInspectionRowsProvideApprovedIngredients()
    {
        var inspected = RelicRows.Inspected([new(1, 31996, 5), new(2, 31991, 5), new(2, 31995, 5),
            new(3, 30000, 1), new(1, 0, 0)]);
        Assert.True(inspected.SetEquals([31996, 31991, 31995]));
        Assert.Throws<InvalidDataException>(() => RelicRows.Inspected([new(2, 31991, 5)]));
        Assert.Throws<InvalidDataException>(() => RelicRows.Inspected([new(1, 31996, 5), new(2, 31991, 0)]));
    }

    // quests.csv. The repeatable quests point at reward groups 14, 15 and 19.
    private static Dictionary<uint, RelicQuestRow> Quests() => new()
    {
        [69208] = new(69208, [67783]),
        [69384] = new(69384, [69208], false, 1, 29679),
        [69385] = new(69385, [69384]),
        [69428] = new(69428, [69385]),
        [69429] = new(69429, [69428], true, 6, 14, 1032899),
        [69430] = new(69430, [69429], true, 6, 15, 1032899),
        [69518] = new(69518, [69430]),
        [69519] = new(69519, [69518], true, 6, 19, 1035012),
    };

    [Fact]
    public void CofferAndGatesRequireOneUnbrokenChainOfStoryQuests()
    {
        var quests = Quests();
        var story = RelicRows.Story(RelicTrack.Skysteel, id => quests.GetValueOrDefault(id));
        Assert.Equal(29679u, story.Coffer);
        Assert.Equal(new uint[] { 67783, 69208, 69384, 69385, 69428 }, story.Gates[69429]);
        Assert.Equal(story.Gates[69429], story.Gates[69430]);
        Assert.Equal(new uint[] { 67783, 69208, 69384, 69385, 69428, 69518 }, story.Gates[69519]);
        void Broken(uint id, RelicQuestRow row)
        {
            var changed = Quests();
            changed[id] = row;
            var error = Assert.Throws<InvalidDataException>(() => RelicRows.Story(RelicTrack.Skysteel, q => changed.GetValueOrDefault(q)));
            Assert.Contains(id.ToString(), error.Message);
        }
        Broken(69384, quests[69384] with { Previous = [] });
        Broken(69384, quests[69384] with { Previous = [69208, 67783] });
        Broken(69384, quests[69384] with { Reward = 29612 });
        Broken(69385, quests[69385] with { Repeatable = true });
        Broken(69518, quests[69518] with { Previous = [69518] });
        Broken(69430, quests[69430] with { RewardType = 1 });
    }

    [Fact]
    public void BartersRequireOneNormalCostAndOneNormalReward()
    {
        var row = new RelicShopRow(1770332, 1, 2, 31747, [new(31769, 30)]);
        Assert.Equal(new RelicBarter(1770332, 1, 31769, 30, true), RelicRows.Barter(row));
        Assert.Throws<InvalidDataException>(() => RelicRows.Barter(row with { Mode = 4 }));
        Assert.Throws<InvalidDataException>(() => RelicRows.Barter(row with { Count = 2 }));
        Assert.Throws<InvalidDataException>(() => RelicRows.Barter(row with { Hq = true }));
        Assert.Throws<InvalidDataException>(() => RelicRows.Barter(row with { ExtraReward = true }));
        Assert.Throws<InvalidDataException>(() => RelicRows.Barter(row with { Costs = [new(31769, 30, 1)] }));
        Assert.Throws<InvalidDataException>(() => RelicRows.Barter(row with { Costs = [new(31769, 30, 0, 10)] }));
        Assert.Throws<InvalidDataException>(() => RelicRows.Barter(row with { Costs = [new(31769, 30), new(1, 1)] }));
    }

    [Fact]
    public void AChangedQualityClassOrPredecessorCannotCreateAnAugmentation()
    {
        var previous = new RelicToolRow(29612, 9, 440);
        var tool = new RelicToolRow(29623, 9, 455);
        var row = new RelicShopRow(1770066, 0, 2, 29623, [new(29612, 1), new(29645, 20, 1)]);
        var rows = StageRows();
        var stage = rows.Augment(1, row, previous, tool, null);
        var material = Assert.Single(stage.Components);
        Assert.True(material.Hq);
        Assert.Equal(33761u, material.Recipe!.Id);
        Assert.Null(stage.MaterialProblem);
        var noPrice = stage with { Components = [material with { Recipe = material.Recipe with { SelectMaterial = null } }] };
        Assert.Contains("33761", noPrice.MaterialProblem);
        Assert.Null(noPrice.ExchangeProblem);
        Assert.Throws<InvalidDataException>(() => rows.Augment(1, row with { Costs = [new(29612, 1), new(29645, 20)] }, previous, tool, null));
        Assert.Throws<InvalidDataException>(() => rows.Augment(1, row, previous, tool with { Category = 17 }, null));
        Assert.Throws<InvalidDataException>(() => rows.Augment(1, row, previous with { Item = 29621 }, tool, null));
        Assert.Throws<InvalidDataException>(() => rows.Augment(1, row, previous, tool with { Level = 1 }, null));
        Assert.Equal(0u, RelicRows.Job(0));
        Assert.Equal(0u, RelicRows.Job(35));
    }

    // tool-shops.csv, recipes.csv and collectability.csv, with the three class reward groups from tool-upgrades.csv.
    private static RelicStageRows StageRows()
    {
        RelicShopRow[] trades =
        [
            new(1770303, 2, 2, 30335, [new(31127, 10)]), new(1770303, 3, 2, 30337, [new(31132, 10)]),
            new(1770303, 4, 2, 30339, [new(31129, 10)]), new(1770303, 5, 2, 30340, [new(31134, 10)]),
            new(1770332, 1, 2, 31747, [new(31769, 30)]),
        ];
        (uint Part, RelicCollectable Source)[] sources =
        [
            (30315, new(31101, new(360, 540, 720, 2, 3, 5), Shop: 3866625)),
            (30316, new(31109, new(400, 600, 800, 2, 3, 5), Shop: 3866625)),
            (31736, new(31750, new(470, 850, 1230, 1, 2, 3), Shop: 3866628)),
            (31746, new(31768, new(400, 700, 1000, 1, 3, 7), Shop: 3866628)),
            (31748, new(31770, new(126, 296, 305, 1, 2, 4), Shop: 3866628)),
            (31749, new(31771, new(62, 147, 152, 1, 2, 4), Shop: 3866628)),
        ];
        var recipes = new Dictionary<uint, RelicRecipeRow>
        {
            [29645] = new(33761, 29612, 0, 1, false, [new(29661, 1)]),
            [29653] = new(33769, 29623, 0, 1, false, [new(29661, 1)]),
            [31101] = new(34359, 29634, 0, 1, false, [new(31117, 1)]),
            [31109] = new(34367, 30282, 0, 1, false, [new(31117, 1)]),
            [31750] = new(34587, 30293, 0, 1, true, [new(31758, 1), new(31991, 5), new(31995, 5)]),
        };
        var prices = RelicRows.GilPrices(Gil, out _);
        foreach (var (item, index, quest) in new[] { (29661u, 0, 0u), (31117u, 8, 69428u), (31758u, 16, 69518u) })
        {
            var row = new RelicScripRow(1770907, index, 16, item, 0, 1, 0, 1, new(2, 20, 3), quest);
            Assert.True(row.Valid(null));
            Assert.False((row with { Mode = 4 }).Valid(null));
            Assert.False((row with { Cost = new(2, 20, 0) }).Valid(null));
            prices.Add(item, row.Purchase(33913));
        }
        return new(RelicTrack.Skysteel, prices, recipes,
            sources.ToLookup(s => s.Part, s => s.Source), trades.ToDictionary(t => t.Item, RelicRows.Barter));
    }

    [Theory]
    [InlineData(9, 0, 29612, 29623, 29634, 30282, 30293, 31714)]
    [InlineData(17, 8, 29621, 29632, 29643, 30291, 30302, 31723)]
    [InlineData(19, 10, 29622, 29633, 29644, 30292, 30303, 31724)]
    public void TheSixToolsJoinThroughTwoAugmentationsAndThreeClassRewards(uint category, int index,
        uint start, uint plus, uint dragon, uint augmented, uint sung, uint last)
    {
        var rows = StageRows();
        var quests = Quests();
        var gates = RelicRows.Story(RelicTrack.Skysteel, id => quests.GetValueOrDefault(id)).Gates;
        var prices = RelicRows.GilPrices(Gil, out _);
        var first = Gil.First(r => r.Tool.Category == category).Tool;
        Assert.Equal(start, prices[first.Item].Item);
        var second = new RelicToolRow(plus, category, 455);
        var third = new RelicToolRow(dragon, category, 475);
        RelicCostRow[][] costs = category switch
        {
            9 => [[new(29612, 1), new(29645, 20, 1)], [new(29623, 1), new(29653, 30, 1)],
                  [new(30315, 90)], [new(30316, 105)], [new(31736, 60)]],
            17 => [[new(29621, 1), new(29671, 340), new(29672, 120)], [new(29632, 1), new(29676, 510), new(29677, 180)],
                   [new(30335, 50), new(31128, 180)], [new(30337, 60), new(31133, 200)], [new(31746, 250), new(31747, 25)]],
            _ => [[new(29622, 1), new(29673, 40)], [new(29633, 1), new(29678, 60)],
                  [new(30339, 6)], [new(30340, 7)], [new(31748, 200), new(31749, 200)]],
        };
        var a = rows.Augment(1, new(1770066, index, 2, plus, costs[0]), first, second, null);
        var b = rows.Augment(2, new(1770067, index, 2, dragon, costs[1]), second, third, a);
        var fourth = new RelicToolRow(augmented, category, 485);
        var fifth = new RelicToolRow(sung, category, 500);
        var c = rows.Upgrade(quests[69429], gates[69429], new(category, third, fourth, costs[2]), b);
        var d = rows.Upgrade(quests[69430], gates[69430], new(category, fourth, fifth, costs[3]), c);
        var e = rows.Upgrade(quests[69519], gates[69519], new(category, fifth, new(last, category, 510), costs[4]), d);
        RelicStage[] stages = [a, b, c, d, e];
        Assert.Equal(new[] { start, plus, dragon, augmented, sung }, stages.Select(s => s.Previous));
        Assert.Equal(new[] { plus, dragon, augmented, sung, last }, stages.Select(s => s.Tool));
        Assert.Equal(new uint[] { 455, 475, 485, 500, 510 }, stages.Select(s => s.ItemLevel));
        Assert.Equal(new uint[] { 0, 0, 69429, 69430, 69519 }, stages.Select(s => s.Quest));
        Assert.Equal(category switch { 9 => 8u, 17 => 16u, _ => 18u }, RelicRows.Job(category));
        Assert.Equal(new uint[] { 1032900, 1032900, 1032900, 1032900, 1035014 },
            stages.Select(s => s.AtCounters(Counters).Trader));
        Assert.All(stages, s => Assert.Null(s.AtCounters(Counters).ExchangeProblem));
        if (category == 9)
        {
            Assert.Equal(new uint[] { 33761, 33769 }, new[] { a, b }.Select(s => s.Components[0].Recipe!.Id));
            Assert.Equal(new uint[] { 34359, 34367, 34587 }, new[] { c, d, e }.Select(s => s.Components[0].Sources[0].Recipe!.Id));
            Assert.True(e.Components[0].Sources[0].Recipe!.Expert);
            var materials = stages.Select(s => (s.Components[0].Recipe ?? s.Components[0].Sources[0].Recipe)!.SelectMaterial!).ToArray();
            Assert.Equal(new uint[] { 29661, 29661, 31117, 31117, 31758 }, materials.Select(m => m.Item));
            Assert.All(materials, m => Assert.Equal(20, m.Cost));
        }
        else
        {
            Assert.Equal(category == 17 ? 31127u : 31129u, c.Components[0].Barter!.Item);
            Assert.Equal(category == 17 ? 31132u : 31134u, d.Components[0].Barter!.Item);
            Assert.Equal(category == 17 ? 31768u : 31770u, e.Components[0].Sources[0].Item);
            if (category == 17) Assert.True(e.Components[1].Barter!.Diadem);
            else Assert.Equal(31771u, e.Components[1].Sources[0].Item);
        }
    }

    [Fact]
    public void ContinueOnlyAdoptsTheChosenClassAtQuinnanasCollectablesShop()
    {
        var state = new RelicRunState { Job = 8 };
        Assert.True(state.CanResumeShop(8, RelicTrack.Quinnana));
        Assert.False(state.CanResumeShop(16, RelicTrack.Quinnana));
        Assert.False(state.CanResumeShop(8, RelicTrack.Denys));
        state.Pending = new() { Decision = RelicDecision.Deliver };
        Assert.False(state.CanResumeShop(8, RelicTrack.Quinnana));
        state.Pending = new() { Decision = RelicDecision.Convert };
        Assert.True(state.CanResumeShop(8, RelicTrack.Quinnana));
        state.Series = RelicSeries.Skysteel;
        Assert.False(state.CanResumeShop(8, RelicTrack.Quinnana));
    }

    [Fact]
    public void OnlySkysteelMayCloseMenusOrWaitForAVendorReceiptWhenLeaving()
    {
        var state = new RelicRunState { PendingVendor = new(500, 2, 45, 7, 123, 42, 110) { ConfirmationAttempted = true } };
        Assert.False(state.CanCloseMenu);
        Assert.False(state.AwaitReceiptOnExit);
        state.Series = RelicSeries.Skysteel;
        Assert.True(state.CanCloseMenu);
        Assert.True(state.AwaitReceiptOnExit);
        state.PendingVendor = null;
        Assert.False(state.AwaitReceiptOnExit);
        state.Series = RelicSeries.Splendorous;
        state.Pending = new() { Decision = RelicDecision.BuyBase, Button = "confirm" };
        Assert.True(state.AwaitReceiptOnExit);
    }

    [Fact]
    public void QuinnanasMenuCanRepeatOnceWithoutExtendingTheListDeadline()
    {
        var guard = new RelicGuard();
        guard.BeginVisit(0);
        guard.Step(RelicStep.Menu, 100);
        guard.Pressed("section", 100);
        guard.Step(RelicStep.BaseList, 100);
        var limit = RelicGuard.SectionAttempts(RelicSeries.Splendorous);
        Assert.True(guard.CanPress("section", 600, limit));
        guard.Pressed("section", 600);
        Assert.False(guard.CanPress("section", 1100, limit));
        guard.Step(RelicStep.Menu, 5000);
        Assert.True(guard.Expired(5100));
        Assert.Equal(1, RelicGuard.SectionAttempts(RelicSeries.Skysteel));
    }

    // tool-shops.csv omits replicas. shop-dialogues.csv identifies the counter. GilShopItem 263160/0
    // and its linked Item give the Replica Crystalline Saw, also tested below with a valid scrip price.
    [Fact]
    public void QuinnanasGilReplicaIsNotAPrototype()
    {
        var replica = new RelicGilRow(263160, 0, 70303, new(39754, 9, 1), 1000);
        Assert.Throws<InvalidDataException>(() => RelicRows.GilPrices([replica, Gil[^1]], out _));
    }

    // tool-shops.csv 1770637/0, 1770638/0 and 1770638/2.
    [Theory]
    [InlineData(1770637, 0, 38715, 9, 2, true)]
    [InlineData(1770638, 0, 38723, 17, 4, true)]
    [InlineData(1770638, 2, 38725, 19, 4, true)]
    [InlineData(1770637, 0, 39754, 9, 2, false)]
    [InlineData(1770637, 0, 38715, 10, 2, false)]
    [InlineData(1770638, 0, 38715, 9, 4, false)]
    [InlineData(1770637, 0, 38726, 9, 2, false)]
    [InlineData(1770637, 8, 38748, 0, 2, false)]
    public void OnlyTheExpectedStartingToolAllowsTheDefaultCountInAnEmptySlot(uint shop, int index, uint first,
        uint category, uint currency, bool accepted)
    {
        var tools = new Dictionary<uint, uint> { [8] = 38715, [9] = 38716, [16] = 38723, [18] = 38725 };
        var row = new RelicScripRow(shop, index, 4, first, category, 1, 0, 1,
            new(currency, index == 8 ? 25u : 750u, 3), index == 8 ? 70266u : 0);
        Assert.Equal(accepted, row.Valid(tools));
        Assert.False(row.Valid(null));
        Assert.False((row with { SecondCount = 2 }).Valid(tools));
        Assert.False((row with { SecondItem = 39754 }).Valid(tools));
        if (accepted)
        {
            Assert.True((row with { SecondCount = 0 }).Valid(tools));
            Assert.False((row with { ExtraCost = true }).Valid(tools));
            Assert.Equal(750, row.Purchase(33913).Cost);
        }
    }
}
