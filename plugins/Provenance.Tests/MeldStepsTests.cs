using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Character;
using Xunit;

namespace Provenance.Tests;

public class MeldStepsTests
{
    // Overmeld rates as the game lists them: HQ then NQ, by depth past the guaranteed slots.
    private static MeldMateria Materia(uint id, int stat, int value, int returnRate = 100)
        => new(id, stat, value, 1, [20, 10, 5, 4], [10, 5, 4, 2], returnRate);

    private static readonly MeldMateria[] Choices = [Materia(1, 0, 20), Materia(2, 1, 20), Materia(3, 2, 10, returnRate: 40)];

    private static MeldPiece Piece(uint[] current, int guaranteed = 2, bool advanced = true, bool hq = true)
        => new(0, 100, 0, hq, 700, guaranteed, advanced, new(200, 200, 200), current);

    [Fact]
    public void Steps_keep_the_prefix_remove_from_the_last_slot_back_then_meld_in_order()
    {
        var piece = Piece([1, 3, 3]);
        var item = new ItemMeldPlan(piece, [1, 2, 2, 2], default, 1);

        var steps = MeldSteps.Of(item, Choices);

        Assert.Equal([
            new MeldStep(MeldStepKind.Keep, 0, 1, 100, false),
            new MeldStep(MeldStepKind.Remove, 2, 3, 40, true),
            new MeldStep(MeldStepKind.Remove, 1, 3, 40, false),
            new MeldStep(MeldStepKind.Meld, 1, 2, 100, false),
            new MeldStep(MeldStepKind.Meld, 2, 2, 20, true),
            new MeldStep(MeldStepKind.Meld, 3, 2, 10, true),
        ], steps);
    }

    [Fact]
    public void Advanced_chances_follow_the_pieces_quality()
    {
        var item = new ItemMeldPlan(Piece([], guaranteed: 1, hq: false), [1, 1], default, 0);

        var steps = MeldSteps.Of(item, Choices);

        Assert.Equal([100, 10], steps.Select(s => s.Chance));
    }

    [Fact]
    public void Counts_add_melds_removals_and_advanced_melds_across_pieces()
    {
        var a = new ItemMeldPlan(Piece([1, 3, 3]), [1, 2, 2, 2], default, 1);
        var b = new ItemMeldPlan(Piece([]), [1, 1, 1], default, 0);
        var kept = new ItemMeldPlan(Piece([1, 1]), [1, 1], default, 2);

        Assert.Equal(new MeldCount(3, 2, 2), MeldSteps.Count(a));
        Assert.Equal(new MeldCount(3, 0, 1), MeldSteps.Count(b));
        Assert.Equal(new MeldCount(0, 0, 0), MeldSteps.Count(kept));
        Assert.Equal(new MeldCount(6, 2, 3), MeldSteps.Count(a) + MeldSteps.Count(b) + MeldSteps.Count(kept));
    }

    [Fact]
    public void Shopping_counts_each_materia_once_per_new_meld_and_the_expected_failures_of_advanced_ones()
    {
        // Slot 2 (20%) and slot 3 (10%) are advanced: 100/20 - 1 = 4 and 100/10 - 1 = 9 expected failures.
        var a = new ItemMeldPlan(Piece([]), [1, 2, 2, 2], default, 0);
        var b = new ItemMeldPlan(Piece([1]), [1, 1], default, 1);

        var list = MeldSteps.Shopping([a, b], Choices);

        var craft = list.Single(n => n.ItemId == 1);
        var control = list.Single(n => n.ItemId == 2);
        Assert.Equal(2, craft.Count);
        Assert.Equal(0, craft.Extra);
        Assert.Equal(3, control.Count);
        Assert.Equal(13, control.Extra);
        Assert.Equal(control, list[0]);
    }

    [Fact]
    public void To_get_takes_off_what_you_have_and_what_removal_surely_returns()
    {
        // Two grade-X Craftsmanship come back for certain; the grade-XII CP comes back only 40% of the time.
        var item = new ItemMeldPlan(Piece([1, 1, 3]), [2, 1, 1, 3], default, 0);

        var list = MeldSteps.Shopping([item], Choices);

        var craft = list.Single(n => n.ItemId == 1);
        // Two needed plus 4 expected failures in the 20% slot, less the two that come back.
        Assert.Equal(2, craft.Returned);
        Assert.Equal(4, craft.ToGet(0));
        var cp = list.Single(n => n.ItemId == 3);
        Assert.Equal(0, cp.Returned);
        Assert.Equal(1 + cp.Extra, cp.ToGet(0));
        Assert.Equal(0, cp.ToGet(50));
        Assert.Equal(1, list.Single(n => n.ItemId == 2).ToGet(0));
    }

    [Fact]
    public void A_plan_that_keeps_every_meld_needs_nothing()
    {
        var item = new ItemMeldPlan(Piece([1, 2]), [1, 2], default, 2);

        Assert.Empty(MeldSteps.Shopping([item], Choices));
    }

    [Fact]
    public void The_order_gets_what_is_still_missing_and_a_line_too_small_is_raised()
    {
        MateriaNeed[] needs = [new(1, 5, 0, 0), new(2, 3, 0, 0), new(3, 2, 0, 0), new(4, 4, 0, 0)];
        var have = new Dictionary<uint, int> { [1] = 1, [3] = 2 };
        var onOrder = new Dictionary<uint, int> { [2] = 1, [4] = 6 };

        var changes = MeldSteps.ForOrder(needs, have, onOrder);

        // 1: 4 missing, none ordered. 2: 3 missing, 1 ordered, so 2 more. 3: enough in the bags. 4: enough on the order.
        Assert.Equal([(1u, 4), (2u, 2)], changes);
    }

    [Fact]
    public void Bag_counts_that_moved_since_the_check_make_the_list_stale()
    {
        MateriaNeed[] needs = [new(1, 5, 0, 0), new(2, 3, 0, 0)];
        var atCheck = new Dictionary<uint, int> { [1] = 2 };

        Assert.False(MeldSteps.Changed(needs, atCheck, new Dictionary<uint, int> { [1] = 2, [9] = 40 }));
        Assert.True(MeldSteps.Changed(needs, atCheck, new Dictionary<uint, int> { [1] = 1 }));
        Assert.True(MeldSteps.Changed(needs, atCheck, new Dictionary<uint, int> { [1] = 2, [2] = 1 }));
        Assert.True(MeldSteps.Changed(needs, null, new Dictionary<uint, int>()));
    }
}
