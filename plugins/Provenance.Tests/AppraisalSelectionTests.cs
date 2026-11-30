using Provenance.Core.Logic.Scrips;
using Xunit;

namespace Provenance.Tests;

public class AppraisalSelectionTests
{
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
