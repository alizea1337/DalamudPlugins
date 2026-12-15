using System.Collections.Generic;
using Provenance.Modules.Relics.Logic;
using Xunit;

namespace Provenance.Tests;

public class RelicTests
{
    // Quinnana, CollectablesShop 3866631. Refine 158 / reward 53, group 60, slot 0.
    private static readonly RelicCollectable Chair = new(38756, new(540, 900, 0, 1, 3, 0));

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
