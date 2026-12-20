using Provenance.Core.Logic.Scrips;
using Provenance.Core.Logic.Text;
using System.Linq;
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
            [500, 800, 450], rows, [false, false, disabled], selected, available, option.LowCollectability).Index;
        Assert.Equal(2, Choice(0, [800, 450, 500])); // High copy reserved, low copy below the minimum.
        Assert.Equal(2, Choice(2, [800, 450, 500]));
        Assert.Null(Choice(0, [800, 450, 500], disabled: true));
        Assert.Null(Choice(0, null));
        Assert.Null(Choice(0, [800, 500, 500]));
        Assert.Null(Choice(0, [500]));
        Assert.Null(AppraisalSelection.SelectCopy([800], [800], [false], 0, available, option.LowCollectability).Index);
        Assert.Equal(1, AppraisalSelection.SelectCopy([500, 500], null, [false, false], 1, [500], 500).Index);
    }

    [Fact]
    public void Only_a_readable_page_without_a_paying_copy_can_request_a_scroll()
    {
        var off = AppraisalSelection.OffScreen;
        var empty = AppraisalSelection.SelectCopy([800, 410], [410, off], [false, false], 0, [800], 500);
        Assert.True(empty.Readable);
        Assert.Null(empty.Index);
        var stale = AppraisalSelection.SelectCopy([800, 410], [410, 410], [false, false], 0, [800], 500);
        Assert.False(stale.Readable);
        Assert.Null(stale.Index);
        Assert.False(AppraisalSelection.SelectCopy([800, 410], [off, off], [false, false], 0, [800], 500).Readable);
    }

    [Fact]
    public void The_only_paying_copy_can_be_on_the_last_of_many_reordered_pages()
    {
        var picker = new AppraisalCopies();
        int[] slots = [850, .. Enumerable.Repeat(410, 99)];
        var disabled = new bool[100];
        var first = 0;
        var selected = 0;
        var clicks = 0;
        for (var tick = 0; tick < 12; ++tick)
        {
            var screen = Enumerable.Repeat(AppraisalSelection.OffScreen, 100).ToArray();
            for (var i = first; i < first + 12 && i < 100; ++i) screen[i] = i == 99 ? 850 : 410;
            var decision = picker.Read(slots, screen, disabled, selected, slots, [850], 500);
            if (decision.Step == AppraisalCopyStep.Scroll)
            {
                Assert.InRange(decision.Index, first + 1, 99);
                first = decision.Index;
            }
            else if (decision.Step == AppraisalCopyStep.Select)
            {
                Assert.Equal(99, decision.Index);
                selected = decision.Index;
                clicks++;
            }
            else
            {
                Assert.Equal(AppraisalCopyStep.Trade, decision.Step);
                Assert.Equal(1, clicks);
                Assert.Equal(99, selected);
                return;
            }
        }
        Assert.Fail("Did not reach the paying copy in a 100-row offer.");
    }

    [Fact]
    public void A_selected_row_alone_cannot_authorise_a_trade_with_a_protected_paying_copy()
    {
        var copies = new AppraisalCopies();
        var disabled = new bool[2];
        // Even a visible, selected spare cannot establish what the shop will submit.
        Assert.Equal(AppraisalCopyStep.Review, copies.Read([800, 500], [500, 800], disabled, 0,
            [800, 500], [500], 500).Step);
        Assert.Equal(AppraisalCopyStep.Review, copies.Read([500], null, [false], 0,
            [800, 500], [500], 500).Step);
        // Either of these physical slots would leave a matching original.
        Assert.Equal(AppraisalCopyStep.Trade, copies.Read([500, 500], null, disabled, 0,
            [500, 500], [500], 500).Step);
    }

    [Fact]
    public void A_failed_click_a_changed_bag_or_a_recycled_renderer_never_grants_permission()
    {
        var copies = new AppraisalCopies();
        var disabled = new bool[2];
        var hidden = AppraisalSelection.OffScreen;
        Assert.Equal(AppraisalCopyStep.Wait, copies.Read([800, 410], [900, hidden], disabled, 0,
            [800, 410], [800], 500).Step);
        Assert.Equal(AppraisalCopyStep.Select, copies.Read([800, 410], [410, 800], disabled, 0,
            [800, 410], [800], 500).Step);
        Assert.Equal(AppraisalCopyStep.Wait, copies.Read([800, 410], [410, 800], disabled, 0,
            [800, 410], [800], 500).Step);
        Assert.Equal(AppraisalCopyStep.Wait, copies.Read([800, 410], [410, 800], disabled, 1,
            [500, 410], [500], 500).Step);
        Assert.Equal(AppraisalCopyStep.Wait, copies.Read([800, 410], [410, 800], [false, true], 1,
            [800, 410], [800], 500).Step);
        Assert.Equal(AppraisalCopyStep.Review, copies.Read([800, 500], [800, 500], disabled, 1,
            [800, 500], [500], 500).Step);
        copies.Reset();
        Assert.Equal(AppraisalCopyStep.Select, copies.Read([800, 410], [410, 800], disabled, 0,
            [800, 410], [800], 500).Step);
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
    [Fact]
    public void A_saved_copy_no_new_copy_matches_keeps_the_item_out_of_the_visit()
    {
        Assert.True(AppraisalCopies.SavedCopyAtRisk([800, 510, 560], [510, 560], 500));
        Assert.False(AppraisalCopies.SavedCopyAtRisk([800, 800, 510], [800, 510], 500)); // Equal ratings are interchangeable.
        Assert.False(AppraisalCopies.SavedCopyAtRisk([420, 510], [510], 500)); // The shop never takes the low saved copy.
        Assert.False(AppraisalCopies.SavedCopyAtRisk([800, 450], [450], 500)); // Nothing pays: no trade to protect against.
        Assert.False(AppraisalCopies.SavedCopyAtRisk([510, 560], [510, 560], 500));
    }

    [Fact]
    public void A_trade_that_takes_the_only_matching_new_copy_leaves_the_rest_of_the_item_at_risk()
    {
        var stock = new ScripStock();
        var option = new CollectableOption(2, 18, 90, 33913, 16, 20, 24, 500, 650, 800, 0, false);
        stock.Begin([new ScripTask(option, 1, 16)], false, _ => [800]);
        int[] before = [800, 800, 510];
        Assert.False(AppraisalCopies.SavedCopyAtRisk(before, stock.Available(2, false, before), 500));
        int[] after = [800, 510];
        Assert.True(AppraisalCopies.SavedCopyAtRisk(after, stock.Available(2, false, after), 500));
    }
}
