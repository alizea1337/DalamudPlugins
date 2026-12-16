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
    public void DirectGatheringNeedsNoCounterButAnyActualExchangeStillNeedsItsHost()
    {
        var direct = RelicTrack.Splendorous.Stage(16, 1, 38723, 38734, 590, [new(38791, 180, [])], 1045068, []);
        var stock = new RelicStock(true, [new(2500, 1, RelicPlace.Equipped, 0, 0, Job: 16),
            new(38723, 1, RelicPlace.Chest, 1, 0, Job: 16)], new ItemReservations([]));
        var checkedStage = direct.AtCounters([]);
        Assert.Equal(RelicTrack.Quinnana, checkedStage.Trader);
        var plan = RelicPlan.From(16, checkedStage, stock, produce: true);
        Assert.True(plan.Ready, plan.Problem);
        Assert.Equal(38791u, Assert.Single(plan.Production).ItemId);

        var unknown = direct with { Components = [new(38801, 180, [new(38790, new(570, 1000, 0, 1, 3, 0))])] };
        Assert.NotNull(unknown.AtCounters([]).ExchangeProblem);
        var barter = RelicTrack.Skysteel.Stage(16, 3, 29643, 30291, 485,
            [new(30335, 50, [], Barter: new(1770303, 2, 31127, 10)), new(31128, 180, [])]);
        Assert.NotNull(barter.AtCounters([]).ExchangeProblem);
        Assert.Null(barter.AtCounters(Counters).ExchangeProblem);
        var augmentation = RelicTrack.Skysteel.Stage(16, 1, 29621, 29632, 455, [new(29671, 340, []), new(29672, 120, [])]);
        Assert.NotNull(augmentation.AtCounters([]).ExchangeProblem);
        Assert.Null(augmentation.AtCounters(Counters).ExchangeProblem);
    }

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

    // quests.csv and the QuestClassJobReward groups in tool-upgrades.csv.
    private static Dictionary<uint, RelicQuestRow> SplendorousQuests() => new()
    {
        [70266] = new(70266, [70000, 69139, 69191], false, 1, 38809),
        [70267] = new(70267, [70266], true, 6, 25, 1045068),
        [70268] = new(70268, [70267], true, 6, 26, 1045068),
        [70303] = new(70303, [70268]),
        [70304] = new(70304, [70303], true, 6, 29, 1045068),
        [70305] = new(70305, [70304], true, 6, 30, 1045068),
        [70306] = new(70306, [70305]),
        [70338] = new(70338, [70306]),
        [70339] = new(70339, [70338], true, 6, 32, 1045068),
        [70340] = new(70340, [70339], true, 6, 33, 1045068),
    };

    [Fact]
    public void SplendorousKeepsAllIntroRequirementsThenFollowsOnlyTheFirstPreviousQuest()
    {
        var quests = SplendorousQuests();
        quests[70339] = quests[70339] with { Previous = [70338, 70305] };
        quests[70338] = quests[70338] with { Previous = [70306, 70266] };
        var story = RelicRows.Story(RelicTrack.Splendorous, quests.GetValueOrDefault);
        Assert.Equal(38809u, story.Coffer);
        uint[] opening = [70000, 69139, 69191, 70266];
        Assert.Equal(opening, story.Gates[70267]);
        Assert.Equal(opening, story.Gates[70268]);
        Assert.Equal([.. opening, 70303u], story.Gates[70304]);
        Assert.Equal(story.Gates[70304], story.Gates[70305]);
        Assert.Equal([.. opening, 70303u, 70306u, 70338u], story.Gates[70339]);
        Assert.Equal(story.Gates[70339], story.Gates[70340]);
        quests[70339] = quests[70339] with { Previous = [0, 70338] };
        Assert.Throws<InvalidDataException>(() => RelicRows.Story(RelicTrack.Splendorous, quests.GetValueOrDefault));
    }

    [Fact]
    public void SplendorousSawUpgradesKeepTheirComponentAndScripCostsDespiteUnusedSlots()
    {
        // CRP rows from tool-upgrades.csv, tool-materials.csv, recipes.csv and tool-shops.csv.
        // Include an unused cost with a non-zero amount to exercise the sheet's empty item rule.
        var rewards = new Dictionary<uint, RelicRewardRow>
        {
            [25] = new(9, new(38715, 9, 570), new(38726, 9, 590), [new(38772, 60), new(0, 1)]),
            [26] = new(9, new(38726, 9, 590), new(38737, 9, 620), [new(38780, 90)]),
            [29] = new(9, new(38737, 9, 620), new(39732, 9, 625), [new(39789, 90)]),
            [30] = new(9, new(39732, 9, 625), new(39743, 9, 630), [new(39797, 90)]),
            [32] = new(9, new(39743, 9, 630), new(41180, 9, 635), [new(41270, 60)]),
            [33] = new(9, new(41180, 9, 635), new(41191, 9, 640), [new(41278, 60)]),
        };
        (uint Part, RelicCollectable Source)[] sources =
        [
            (38772, new(38756, new(540, 900, 0, 1, 3, 0), Shop: 3866631)),
            (38780, new(38764, new(660, 1100, 0, 1, 3, 0), Shop: 3866631)),
            (39789, new(39773, new(720, 1200, 0, 1, 3, 0), 70303, Shop: 3866631)),
            (39797, new(39781, new(780, 1300, 0, 1, 3, 0), 70303, Shop: 3866631)),
            (41270, new(41254, new(750, 1125, 1500, 1, 2, 3), 70338, Shop: 3866631)),
            (41278, new(41262, new(800, 1200, 1600, 1, 2, 3), 70338, Shop: 3866631)),
        ];
        var recipes = new Dictionary<uint, RelicRecipeRow>
        {
            [38756] = new(35401, 38715, 0, 1, false, [new(38748, 1)]),
            [38764] = new(35409, 38726, 0, 1, false, [new(38748, 1)]),
            [39773] = new(35600, 38737, 0, 1, false, [new(39765, 1)]),
            [39781] = new(35608, 39732, 0, 1, false, [new(39765, 1)]),
            [41254] = new(35683, 39743, 0, 1, true, [new(41246, 1)]),
            [41262] = new(35691, 41180, 0, 1, true, [new(41246, 1)]),
        };
        var prices = new Dictionary<uint, RelicPurchase>();
        foreach (var (index, item, cost, gate) in new[] { (8, 38748u, 25u, 70266u), (16, 39765u, 30u, 70303u), (24, 41246u, 35u, 70338u) })
        {
            var price = new RelicScripRow(1770637, index, 4, item, 0, 1, 0, 0, new(2, cost, 3), gate);
            Assert.True(price.Valid(null));
            prices.Add(item, price.Purchase(33913));
        }
        var rows = new RelicStageRows(RelicTrack.Splendorous, prices, recipes,
            sources.ToLookup(s => s.Part, s => s.Source), new Dictionary<uint, RelicBarter>());
        var story = RelicRows.Story(RelicTrack.Splendorous, SplendorousQuests().GetValueOrDefault);
        var stages = new List<RelicStage>();
        foreach (var id in RelicTrack.Splendorous.Upgrades)
        {
            var quest = story.Upgrades[id];
            stages.Add(rows.Upgrade(quest, story.Gates[id], rewards[quest.Reward], stages.LastOrDefault()));
        }
        Assert.Equal(new uint[] { 38726, 38737, 39732, 39743, 41180, 41191 }, stages.Select(s => s.Tool));
        Assert.Equal(new[] { 60, 90, 90, 90, 60, 60 }, stages.Select(s => Assert.Single(s.Components).Quantity));
        Assert.Equal(new[] { 500, 750, 900, 900, 700, 700 },
            stages.Select(s => RelicProgress.Next([s], new Dictionary<uint, int>(), [])!.MaterialScrips));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void SkippingAnEmptySplendorousCostPreservesTheDirectGatheringSlotButRequiresAComponent(uint amount)
    {
        var rows = new RelicStageRows(RelicTrack.Splendorous, new Dictionary<uint, RelicPurchase>(),
            new Dictionary<uint, RelicRecipeRow>(), Array.Empty<RelicCollectable>().ToLookup(s => s.Item),
            new Dictionary<uint, RelicBarter>());
        var quest = SplendorousQuests()[70267];
        var reward = new RelicRewardRow(17, new(38723, 17, 570), new(38734, 17, 590), [new(0, amount), new(38791, 180)]);
        var component = Assert.Single(rows.Upgrade(quest, [], reward, null).Components);
        Assert.Equal(38791u, component.Item);
        Assert.Empty(component.Sources);
        Assert.Throws<InvalidDataException>(() => rows.Upgrade(quest, [], reward with { Costs = [new(0, amount)] }, null));
    }

    [Fact]
    public void SplendorousPickaxesKeepTheDirectGatherAlongsideTheMinersCollectable()
    {
        // MIN, QuestClassJobReward subrow 8 in tool-upgrades.csv and tab 8 in tool-materials.csv.
        var rewards = new Dictionary<uint, RelicRewardRow>
        {
            [25] = new(17, new(38723, 17, 570), new(38734, 17, 590), [new(38801, 180), new(38791, 180)]),
            [26] = new(17, new(38734, 17, 590), new(38745, 17, 620), [new(38805, 210), new(38797, 210)]),
            [29] = new(17, new(38745, 17, 620), new(39740, 17, 625), [new(39817, 210), new(39806, 210)]),
            [30] = new(17, new(39740, 17, 625), new(39751, 17, 630), [new(39821, 210), new(39812, 210)]),
            [32] = new(17, new(39751, 17, 630), new(41188, 17, 635), [new(41294, 220), new(41287, 220)]),
            [33] = new(17, new(41188, 17, 635), new(41199, 17, 640), [new(41296, 220), new(41291, 220)]),
        };
        (uint Part, RelicCollectable Source)[] sources =
        [
            (38801, new(38790, new(570, 1000, 0, 1, 3, 0), 0, Tab: 8, Shop: 3866631)),
            (38805, new(38796, new(570, 1000, 0, 1, 3, 0), 0, Tab: 8, Shop: 3866631)),
            (39817, new(39805, new(570, 1000, 0, 1, 3, 0), 70303, Tab: 8, Shop: 3866631)),
            (39821, new(39811, new(580, 1000, 0, 1, 3, 0), 70303, Tab: 8, Shop: 3866631)),
            (41294, new(41286, new(570, 1000, 0, 1, 2, 0), 70338, Tab: 8, Shop: 3866631)),
            (41296, new(41290, new(580, 1000, 0, 1, 2, 0), 70338, Tab: 8, Shop: 3866631)),
        ];
        var rows = new RelicStageRows(RelicTrack.Splendorous, new Dictionary<uint, RelicPurchase>(),
            new Dictionary<uint, RelicRecipeRow>(), sources.ToLookup(s => s.Part, s => s.Source), new Dictionary<uint, RelicBarter>());
        var story = RelicRows.Story(RelicTrack.Splendorous, SplendorousQuests().GetValueOrDefault);
        var plans = new List<RelicPlan>();
        RelicStage? stage = null;
        foreach (var id in RelicTrack.Splendorous.Upgrades)
        {
            var quest = story.Upgrades[id];
            stage = rows.Upgrade(quest, story.Gates[id], rewards[quest.Reward], stage);
            var stock = new RelicStock(true, [new(2500, 1, RelicPlace.Equipped, 0, 0, Job: 16),
                new(stage.Previous, 1, RelicPlace.Chest, 1, 0, Job: 16)], new ItemReservations([]));
            var plan = RelicPlan.From(16, stage, stock, produce: true);
            Assert.True(plan.Ready, plan.Problem);
            Assert.Empty(stage.Components[1].Sources);
            plans.Add(plan);
        }
        Assert.Equal(new[] { (38790u, 60), (38796u, 70), (39805u, 70), (39811u, 70), (41286u, 110), (41290u, 110) },
            plans.Select(p => Assert.Single(p.Production, item => item.Collectability == 1000)).Select(i => (i.ItemId, i.Count)));
        Assert.Equal(new[] { (38791u, 180), (38797u, 210), (39806u, 210), (39812u, 210), (41287u, 220), (41291u, 220) },
            plans.Select(p => Assert.Single(p.Production, item => item.Collectability == 0)).Select(i => (i.ItemId, i.Count)));
    }

    [Fact]
    public void SkysteelCountsOnlyPopulatedCostsAndRejectsAnAmountWithoutAnItem()
    {
        var rows = StageRows();
        var quest = Quests()[69429];
        var prior = new RelicStage(2, 0, 1032900, 29632, 29643, 475, [], []);
        var reward = new RelicRewardRow(17, new(29643, 17, 475), new(30291, 17, 485),
            [new(30335, 50), new(0, 0), new(31128, 180)]);
        var components = rows.Upgrade(quest, [], reward, prior).Components;
        Assert.Equal(new uint[] { 30335, 31128 }, components.Select(c => c.Item));
        Assert.Throws<InvalidDataException>(() => rows.Upgrade(quest, [], reward with
            { Costs = [new(30335, 50), new(0, 1), new(31128, 180)] }, prior));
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

    [Theory]
    [InlineData(RelicSeries.Splendorous)]
    [InlineData(RelicSeries.Skysteel)]
    public void LeavingTheBaseShopClosesMenusAndStopsForEitherConfirmedOrder(RelicSeries series)
    {
        var state = new RelicRunState { Series = series };
        var shop = series == RelicSeries.Splendorous ? "ShopExchangeCurrency" : "Shop";
        Assert.Equal([shop, "Talk", "SelectString", "SelectIconString"], RelicGuard.ExitWindows(shop));
        Assert.Equal((true, false), state.CounterExit(RelicPhase.LeaveBaseShop));
        state.PendingVendor = new(500, 2, 45, 7, 123, 42, 110) { ConfirmationAttempted = true };
        Assert.Equal((true, true), state.CounterExit(RelicPhase.LeaveBaseShop));
        state.PendingVendor = null;
        state.Pending = new() { Decision = RelicDecision.BuyBase, Button = "confirm" };
        Assert.Equal((true, true), state.CounterExit(RelicPhase.LeaveBaseShop));
    }

    [Theory]
    [InlineData(RelicSeries.Splendorous)]
    [InlineData(RelicSeries.Skysteel)]
    public void LeavingCollectablesRefusesMenusAndReturnsToCheckEvenWithAVendorOrder(RelicSeries series)
    {
        var state = new RelicRunState { Series = series,
            PendingVendor = new(500, 2, 45, 7, 123, 42, 110) { ConfirmationAttempted = true } };
        Assert.Equal((false, false), state.CounterExit(RelicPhase.CloseShop));
    }

    [Fact]
    public void TheShopTalkAndMenusLeaveInOrderBeforeStoppingForAConfirmedPurchase()
    {
        var state = new RelicRunState { Pending = new() { Decision = RelicDecision.BuyBase, Button = "confirm" } };
        const RelicPhase phase = RelicPhase.LeaveBaseShop;
        Assert.Equal(RelicExit.CloseShop, state.LeaveCounter(phase, shop: true, talk: true, menu: true, occupied: true));
        Assert.Equal(RelicExit.Talk, state.LeaveCounter(phase, shop: false, talk: true, menu: true, occupied: true));
        Assert.Equal(RelicExit.CloseMenu, state.LeaveCounter(phase, shop: false, talk: false, menu: true, occupied: true));
        Assert.Equal(RelicExit.Wait, state.LeaveCounter(phase, shop: false, talk: false, menu: false, occupied: true));
        Assert.Equal(RelicExit.Stop, state.LeaveCounter(phase, shop: false, talk: false, menu: false, occupied: false));
    }

    [Fact]
    public void ADeliveredToolNeverStartsAGearsetChangeOnLeavingCollectables()
    {
        var state = new RelicRunState { Delivered = true };
        const RelicPhase phase = RelicPhase.CloseShop;
        Assert.Equal(RelicExit.Wait, state.LeaveCounter(phase, shop: true, talk: true, menu: true, occupied: false));
        Assert.Equal(RelicExit.Talk, state.LeaveCounter(phase, shop: false, talk: true, menu: true, occupied: false));
        Assert.Equal(RelicExit.RefuseMenu, state.LeaveCounter(phase, shop: false, talk: false, menu: true, occupied: false));
        Assert.Equal(RelicExit.Check, state.LeaveCounter(phase, shop: false, talk: false, menu: false, occupied: false));
        Assert.Equal(RelicExit.EquipSet, state.LeaveCounter(RelicPhase.LeaveSwap, shop: false, talk: false, menu: false, occupied: false));
    }

    [Fact]
    public void LeavingASkysteelBarterClosesTheVendorsMenu()
    {
        var state = new RelicRunState { Series = RelicSeries.Skysteel };
        Assert.Equal((true, false), state.CounterExit(RelicPhase.LeaveSwap));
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
            Assert.False((row with { ExtraReward = true }).Valid(tools));
            Assert.False((row with { ExtraCost = true }).Valid(tools));
            Assert.Equal(750, row.Purchase(33913).Cost);
        }
    }
}
