using Provenance.Core.Logic.Scrips;
using Provenance.Core.Logic.Text;
using Xunit;

namespace Provenance.Tests;

public class AppraisalSelectionTests
{
    [Theory]
    [InlineData(" 800 ", 800)]
    [InlineData("1,000", 1000)]
    [InlineData("1.234", 1234)]
    [InlineData("1\u202f234", 1234)]
    [InlineData("1\u00a0234", 1234)]
    [InlineData("1 234", 1234)]
    [InlineData("1,23", null)]
    [InlineData("1.2.3", null)]
    [InlineData("1,234 / 1,500", null)]
    [InlineData("-500", null)]
    public void Read_only_a_single_localised_collectability_value_from_a_shop_row(string text, int? expected)
        => Assert.Equal(expected, GameText.Collectability(text));

    [Theory]
    [InlineData(32995u, 32992u)] // Rarefied Dark Chestnut and Rarefied Dark Chestnut Sap
    [InlineData(31074u, 31064u)] // Potion collectionnable and Maxi potion collectionnable
    public void TheExactItemSurvivesSimilarNamesAndReorderedRows(uint wanted, uint other)
    {
        var sibling = new AppraisalRow(0, 12, 500_000 + other);
        var target = new AppraisalRow(4, 9, 500_000 + wanted);
        Assert.Equal(target, AppraisalSelection.Find(wanted, [sibling, target]));
        Assert.Null(AppraisalSelection.Find(wanted, [sibling]));
        Assert.Null(AppraisalSelection.Find(wanted, [target, new(7, 18, wanted)]));
        Assert.Null(AppraisalSelection.Find(wanted, [target, new(7, 9, other)]));
    }

    [Fact]
    public void The_appraiser_must_choose_a_paying_copy_left_by_the_plan_even_if_the_rows_are_reordered()
    {
        var option = new CollectableOption(2, 18, 90, 33913, 16, 20, 24, 500, 650, 800, 0, false);
        var stock = new ScripStock();
        stock.Begin([new ScripTask(option, 1, 16)], false, _ => [800]);
        var available = stock.Available(2, false, _ => [800, 500, 450]);
        Assert.Equal([500, 450], available);

        int? Choice(int selected, int[]? rows, bool disabled = false) => AppraisalSelection.SelectCopy(
            [500, 800, 450], rows, [false, false, disabled], selected, available, option.LowCollectability);
        Assert.Equal(2, Choice(0, [800, 450, 500])); // High copy reserved, low copy below the minimum.
        Assert.Equal(2, Choice(2, [800, 450, 500]));
        Assert.Null(Choice(0, [800, 450, 500], disabled: true));
        Assert.Null(Choice(0, null));
        Assert.Null(Choice(0, [800, 500, 500]));
        Assert.Null(Choice(0, [500]));
        Assert.Null(AppraisalSelection.SelectCopy([800], [800], [false], 0, available, option.LowCollectability));
        Assert.Equal(1, AppraisalSelection.SelectCopy([500, 500], null, [false, false], 1, [500], 500));
    }

    [Fact]
    public void TradeWaitsForTheRequestedItemInBothTheTreeAndTheOfferedBagSlots()
    {
        const uint chestnut = 32995, sap = 32992;
        var target = new AppraisalRow(4, 9, 500_000 + chestnut);
        Assert.False(AppraisalSelection.CanTrade(chestnut, target, -1, []));
        Assert.False(AppraisalSelection.CanTrade(chestnut, target, 4, [sap]));
        Assert.True(AppraisalSelection.CanTrade(chestnut, target, 4, [chestnut, chestnut]));
        // The player selects a sibling while the old inventory details are still on screen.
        Assert.False(AppraisalSelection.CanTrade(chestnut, target, 0, [chestnut, chestnut]));
        // A bag slot changed after the tree selection, or the tree was rebuilt.
        Assert.False(AppraisalSelection.CanTrade(chestnut, target, 4, [chestnut, sap]));
        Assert.False(AppraisalSelection.CanTrade(chestnut, null, 4, [chestnut]));
    }
}
