using System.Collections.Generic;
using System.Linq;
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
                .. Carpenter.Stages,
                new(2, 70268, 1045068, 38726, 38737, 620, Opening, []),
                new(3, 70304, 1045068, 38737, 39732, 625, [.. Opening, 70303], []),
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
        Assert.Equal(new RelicReason.PreviousTool(38726), Assert.Single(result.Missing));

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
