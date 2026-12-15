using System.Collections.Generic;
using System.Linq;
using Provenance.Modules.Levequests.Logic;
using Xunit;

namespace Provenance.Tests;

public sealed class LevequestLogicTests
{
    private const uint Cul = 15, Crp = 8, Fsh = 18;

    private static LeveInfo Leve(uint id, uint job, int level, int sets, int cost, params LeveSlot[] slots)
        => new(id, job, level, slots, sets, cost, Exp: 1000, Gil: 100);

    [Theory]
    [InlineData(1, 1)]
    [InlineData(9, 1)]
    [InlineData(49, 40)]
    [InlineData(59, 50)]
    [InlineData(10, 10)]
    [InlineData(45, 40)]
    [InlineData(50, 50)]
    [InlineData(58, 50)]
    [InlineData(60, 60)]
    [InlineData(90, 90)]
    [InlineData(98, 90)]
    public void Each_leve_level_lands_in_one_ten_level_band(int level, int band)
        => Assert.Equal(band, LeveBands.BandOf(level));

    [Theory]
    [InlineData(1, "1–10")]
    [InlineData(50, "50–60")]
    [InlineData(90, "90–100")]
    public void A_band_is_shown_as_the_owner_named_it(int band, string label)
        => Assert.Equal(label, LeveBands.Label(band));

    [Theory]
    [InlineData(20, 0, 23, 0, 20)]   // limit binds
    [InlineData(20, 15, 23, 0, 5)]   // already spent in this run
    [InlineData(20, 0, 23, 5, 18)]   // reserve binds
    [InlineData(20, 0, 3, 5, 0)]     // reserve above balance: nothing, never negative
    [InlineData(20, 25, 50, 0, 0)]   // spent past the limit (an earlier large-scale): nothing
    public void Spendable_allowances_are_the_lesser_of_the_run_limit_and_the_balance_above_the_reserve(int limit, int spent, int balance, int reserve, int expected)
        => Assert.Equal(expected, LeveBudget.Spendable(limit, spent, balance, reserve));

    [Fact]
    public void A_refresh_at_the_moment_of_acceptance_still_counts_the_spend()
    {
        var run = new LeveRunSpend(limit: 1);
        // 98 allowances, accept a 1-cost leve, the 12-hour refresh adds 3 in the same moment: the balance reads 100.
        run.Confirm(cost: 1);

        Assert.Equal(1, run.Spent);
        Assert.Equal(0, LeveBudget.Spendable(run.Limit, run.Spent, balance: 100, reserve: 0));
    }

    [Fact]
    public void Large_scale_leves_are_left_out_unless_switched_on_and_never_past_the_budget()
    {
        var ordinary = Leve(918, Crp, 50, 1, 1, new LeveSlot(5000, 1, false));
        var large = Leve(919, Crp, 50, 1, 10, new LeveSlot(5000, 1, false), new LeveSlot(5000, 1, false), new LeveSlot(5000, 1, false));

        Assert.Equal(LeveRefusal.None, LeveBudget.Refusal(ordinary, spendable: 1, largeScale: false));
        Assert.Equal(LeveRefusal.LargeScaleOff, LeveBudget.Refusal(large, spendable: 20, largeScale: false));
        Assert.Equal(LeveRefusal.Budget, LeveBudget.Refusal(large, spendable: 9, largeScale: true));
        Assert.Equal(LeveRefusal.None, LeveBudget.Refusal(large, spendable: 10, largeScale: true));
    }

    [Fact]
    public void Coffee_biscuit_with_two_in_the_bags_needs_seven_more_and_three_crafts()
    {
        // CUL 1477: three per set, three sets; the recipe yields three.
        var leve = Leve(1477, Cul, 40, 3, 1, new LeveSlot(4000, 3, false));
        var need = DeliveryPlan.Shortfall(leve, setsLeft: 3, free: new Dictionary<uint, int> { [4000] = 2 });

        Assert.Equal(7, need[4000]);
        Assert.Equal(3, DeliveryPlan.Crafts(need[4000], yield: 3));
    }

    [Fact]
    public void Three_identical_slots_ask_for_three_items_per_set()
    {
        var leve = Leve(918, Crp, 50, 1, 10, new LeveSlot(5000, 1, false), new LeveSlot(5000, 1, false), new LeveSlot(5000, 1, false));

        Assert.Equal(3, DeliveryPlan.Shortfall(leve, setsLeft: 1, free: new Dictionary<uint, int>())[5000]);
    }

    [Fact]
    public void Nine_units_in_one_set_are_three_crafts_from_nothing_and_nothing_when_held()
    {
        var leve = Leve(1758, Cul, 80, 1, 1, new LeveSlot(6000, 9, false));

        Assert.Equal(3, DeliveryPlan.Crafts(DeliveryPlan.Shortfall(leve, 1, new Dictionary<uint, int>())[6000], yield: 3));
        Assert.Empty(DeliveryPlan.Shortfall(leve, 1, new Dictionary<uint, int> { [6000] = 12 }));
    }

    [Fact]
    public void Only_journal_leves_of_the_runs_class_are_adopted_the_rest_say_why()
    {
        var journal = new[] { new JournalLeve(1477, Cul), new JournalLeve(918, Crp), new JournalLeve(1213, Fsh) };

        var sorted = LeveAdoption.Sort(journal, runJob: Cul);

        Assert.Equal([1477u], sorted.Adopted.Select(l => l.Id));
        Assert.Equal([918u, 1213u], sorted.Left.Select(l => l.Leve.Id));
        Assert.All(sorted.Left, l => Assert.Equal(LeftReason.OtherClass, l.Reason));
    }

    [Fact]
    public void Band_mode_takes_the_best_experience_per_allowance_first()
    {
        var cheap = Leve(1, Cul, 50, 1, 1, new LeveSlot(1, 1, false)) with { Exp = 5000 };
        var rich = Leve(2, Cul, 52, 1, 1, new LeveSlot(2, 1, false)) with { Exp = 9000 };
        var large = Leve(3, Cul, 54, 1, 10, new LeveSlot(3, 3, false)) with { Exp = 40000 };

        Assert.Equal([2u, 1u, 3u], LeveChoice.ByExperience([cheap, rich, large]).Select(l => l.Id));
    }
}

public sealed class LeveHandInTests
{
    private static BagStack Stack(int key, uint item, int count, bool hq = false, bool locked = false) => new(key, item, hq, count, locked);

    [Fact]
    public void Three_identical_slots_take_three_distinct_items_and_skip_a_protected_copy()
    {
        var slots = new[] { new LeveSlot(5000, 1, false), new LeveSlot(5000, 1, false), new LeveSlot(5000, 1, false) };
        var bags = new[] { Stack(1, 5000, 1, locked: true), Stack(2, 5000, 1), Stack(3, 5000, 1), Stack(4, 5000, 1) };

        var picks = SlotPicks.ForSet(slots, bags, new Dictionary<(uint, bool), int>());

        Assert.NotNull(picks);
        Assert.Equal([2, 3, 4], picks!.Select(p => p.StackKey));
    }

    [Fact]
    public void Too_few_unprotected_items_give_no_picks()
    {
        var slots = new[] { new LeveSlot(5000, 1, false), new LeveSlot(5000, 1, false) };
        var bags = new[] { Stack(1, 5000, 1, locked: true), Stack(2, 5000, 1) };

        Assert.Null(SlotPicks.ForSet(slots, bags, new Dictionary<(uint, bool), int>()));
    }

    [Fact]
    public void A_high_quality_slot_takes_only_high_quality_and_a_normal_slot_prefers_normal()
    {
        var bags = new[] { Stack(1, 7000, 2, hq: true), Stack(2, 7000, 3) };

        var normal = SlotPicks.ForSet([new LeveSlot(7000, 3, false)], bags, new Dictionary<(uint, bool), int>());
        var high = SlotPicks.ForSet([new LeveSlot(7000, 3, true)], bags, new Dictionary<(uint, bool), int>());

        Assert.Equal([(2, 3)], normal!.Select(p => (p.StackKey, p.Count)));
        Assert.Null(high);
    }

    [Fact]
    public void Items_another_activity_reserved_are_not_handed_in()
    {
        var bags = new[] { Stack(1, 7000, 3) };
        var reserved = new Dictionary<(uint, bool), int> { [(7000, false)] = 2 };

        Assert.Null(SlotPicks.ForSet([new LeveSlot(7000, 3, false)], bags, reserved));
        Assert.NotNull(SlotPicks.ForSet([new LeveSlot(7000, 1, false)], bags, reserved));
    }

    [Theory]
    [InlineData(9, 6, 3, SetReceipt.HandedIn)]
    [InlineData(9, 9, 3, SetReceipt.NotYet)]
    [InlineData(9, 7, 3, SetReceipt.Unexpected)]
    [InlineData(9, 3, 3, SetReceipt.Unexpected)]
    public void A_set_counts_as_handed_in_only_when_exactly_its_items_went(int before, int after, int set, SetReceipt expected)
        => Assert.Equal(expected, SetReceipts.Check(new Dictionary<uint, int> { [4000] = before }, new Dictionary<uint, int> { [4000] = after }, new Dictionary<uint, int> { [4000] = set }));
}
