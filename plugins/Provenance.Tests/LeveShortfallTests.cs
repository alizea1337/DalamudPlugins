using System.Collections.Generic;
using System.Linq;
using Provenance.Modules.Levequests.Logic;
using Xunit;

namespace Provenance.Tests;

public sealed class LeveShortfallTests
{
    private const uint Cul = 15, Crp = 8;
    private static readonly Dictionary<(uint, bool), int> NoneReserved = new();

    private static LeveInfo Leve(uint id, uint job, int sets, params LeveSlot[] slots) => new(id, job, 50, slots, sets, 1, 1000, 100);
    private static BagStack Stack(int key, uint item, int count, bool hq = false, bool locked = false) => new(key, item, hq, count, locked);

    [Fact]
    public void Coffee_biscuits_with_two_free_need_seven_normal_ones()
    {
        var leve = Leve(1477, Cul, 3, new LeveSlot(4000, 3, false));

        var need = DeliveryPlan.Missing(leve, sets: 3, [Stack(1, 4000, 2)], NoneReserved);

        Assert.Equal([new ShortItem(4000, false, 7)], need);
    }

    [Fact]
    public void High_quality_copies_count_for_a_normal_slot_only_with_the_setting_on()
    {
        var leve = Leve(1477, Cul, 1, new LeveSlot(4000, 3, false));
        IReadOnlyList<BagStack> bags = [Stack(1, 4000, 1), Stack(2, 4000, 5, hq: true)];

        Assert.Equal([new ShortItem(4000, false, 2)], DeliveryPlan.Missing(leve, 1, bags, NoneReserved));
        Assert.Empty(DeliveryPlan.Missing(leve, 1, bags, NoneReserved, hqForNormal: true));
    }

    [Fact]
    public void A_high_quality_slot_needs_high_quality_and_normal_copies_never_cover_it()
    {
        var leve = Leve(1, Crp, 1, new LeveSlot(5000, 2, true), new LeveSlot(5000, 1, false));

        var need = DeliveryPlan.Missing(leve, 1, [Stack(1, 5000, 9)], NoneReserved);

        Assert.Equal([new ShortItem(5000, true, 2)], need);
    }

    [Fact]
    public void Protected_and_reserved_copies_are_not_free()
    {
        var leve = Leve(918, Crp, 1, new LeveSlot(5000, 1, false), new LeveSlot(5000, 1, false), new LeveSlot(5000, 1, false));
        var reserved = new Dictionary<(uint, bool), int> { [(5000, false)] = 1 };

        var need = DeliveryPlan.Missing(leve, 1, [Stack(1, 5000, 2), Stack(2, 5000, 1, locked: true)], reserved);

        Assert.Equal([new ShortItem(5000, false, 2)], need);
    }

    [Fact]
    public void The_start_gate_names_the_same_shortfall_as_the_plan()
    {
        var leve = Leve(1477, Cul, 3, new LeveSlot(4000, 3, false));
        IReadOnlyList<BagStack> bags = [Stack(1, 4000, 2), Stack(2, 4000, 4, hq: true)];

        var start = LeveStart.Check(leve, 3, bags, NoneReserved);
        var plan = DeliveryPlan.Missing(leve, 3, bags, NoneReserved);

        Assert.Equal(plan.Sum(p => p.Count), start.Missing[4000]);
        Assert.True(start.Producible);
    }

    [Fact]
    public void Enough_copies_in_too_many_stacks_are_merged_by_the_player_not_produced()
    {
        var leve = Leve(1, Cul, 1, new LeveSlot(4000, 9, false));
        var start = LeveStart.Check(leve, 1, [Stack(1, 4000, 5), Stack(2, 4000, 4)], NoneReserved);

        Assert.False(start.CanStart);
        Assert.False(start.Producible);
        Assert.Empty(DeliveryPlan.Missing(leve, 1, [Stack(1, 4000, 5), Stack(2, 4000, 4)], NoneReserved));
    }

    [Theory]
    [InlineData(1, 10, 4, LeveProduce.Again)]     // progress: one more pass
    [InlineData(1, 10, 0, LeveProduce.Done)]      // nothing missing
    [InlineData(1, 10, 10, LeveProduce.NoProgress)] // a pass that made nothing
    [InlineData(1, 10, 12, LeveProduce.NoProgress)]
    [InlineData(3, 10, 2, LeveProduce.TooManyPasses)] // the third pass still short: stop
    public void Production_passes_are_bounded_and_end_without_progress(int pass, int before, int after, LeveProduce expected)
        => Assert.Equal(expected, DeliveryPlan.AfterPass(pass, before, after));

    [Fact]
    public void High_quality_the_run_made_fills_a_normal_slot_but_the_players_own_copies_stay_out()
    {
        // A round shield came out high quality: the run made 1, the player already had 2 of their own.
        var leve = Leve(1, Crp, 1, new LeveSlot(5000, 2, false));
        IReadOnlyList<BagStack> bags = [Stack(1, 5000, 3, hq: true)];
        var made = HqAllowance.Made(new Dictionary<uint, int> { [5000] = 1 });

        Assert.Equal([new ShortItem(5000, false, 1)], DeliveryPlan.Missing(leve, 1, bags, NoneReserved, made));
        Assert.Empty(DeliveryPlan.Missing(leve, 1, [Stack(1, 5000, 1), Stack(2, 5000, 3, hq: true)], NoneReserved, made));
    }

    [Fact]
    public void The_hand_in_picks_no_more_high_quality_for_normal_slots_than_the_run_made()
    {
        LeveSlot[] slots = [new(5000, 1, false), new(5000, 1, false)];
        var made = HqAllowance.Made(new Dictionary<uint, int> { [5000] = 1 });

        Assert.Null(SlotPicks.ForSetWhole(slots, [Stack(1, 5000, 1, hq: true), Stack(2, 5000, 1, hq: true)], NoneReserved, made));
        Assert.Null(SlotPicks.ForSet(slots, [Stack(1, 5000, 2, hq: true)], NoneReserved, made));
        var mixed = SlotPicks.ForSetWhole(slots, [Stack(1, 5000, 1), Stack(2, 5000, 1, hq: true)], NoneReserved, made);
        Assert.Equal([1, 2], mixed!.Select(p => p.StackKey).Order());
        Assert.NotNull(SlotPicks.ForSet(slots, [Stack(1, 5000, 1), Stack(2, 5000, 4, hq: true)], NoneReserved, made));
        Assert.NotNull(SlotPicks.ForSetWhole(slots, [Stack(1, 5000, 1, hq: true), Stack(2, 5000, 1, hq: true)], NoneReserved, true));
    }

    [Fact]
    public void The_run_counts_as_its_own_only_the_high_quality_a_pass_made_beyond_what_high_quality_slots_asked_for()
    {
        var run = new LeveRunState();
        run.RecordMadeHq(5000, gained: 3, askedHq: 2); // two were ordered high quality for a high-quality slot
        run.RecordMadeHq(6000, gained: 0, askedHq: 0);
        run.RecordMadeHq(5000, gained: 1, askedHq: 0); // a later pass
        var made = HqAllowance.Made(run.MadeHq);
        Assert.Equal(2, made.For(5000));
        Assert.Equal(0, made.For(6000));
        Assert.Equal(0, made.For(7000));

        run.UseMadeHq(5000, 1);
        Assert.Equal(1, HqAllowance.Made(run.MadeHq).For(5000));
        run.UseMadeHq(5000, 5);
        Assert.Equal(0, HqAllowance.Made(run.MadeHq).For(5000));

        Assert.True(made.Covers([(5000u, 2)]));
        Assert.False(made.Covers([(5000u, 1), (5000u, 2)]));

        // A band run's next leve: copies made for the last one weren't made for it.
        run.RecordMadeHq(5000, gained: 2, askedHq: 0);
        run.NextLeve(Leve(2, Crp, 1, new LeveSlot(5000, 1, false)));
        Assert.Empty(run.MadeHq);
        Assert.True(((HqAllowance)true).Covers([(5000u, 50)]));
    }

    [Fact]
    public void A_high_quality_slot_still_takes_its_high_quality_and_the_normal_slot_only_the_runs_own_extra()
    {
        // The player has 3 high-quality copies, the run made 1 more by accident; the leve wants 2 HQ and 2 normal.
        var leve = Leve(1, Crp, 1, new LeveSlot(5000, 2, true), new LeveSlot(5000, 1, false), new LeveSlot(5000, 1, false));
        IReadOnlyList<BagStack> bags = [Stack(1, 5000, 4, hq: true)];
        var made = HqAllowance.Made(new Dictionary<uint, int> { [5000] = 1 });

        Assert.Equal([new ShortItem(5000, false, 1)], DeliveryPlan.Missing(leve, 1, bags, NoneReserved, made));
        Assert.False(LeveStart.Check(leve, 1, [Stack(1, 5000, 2, hq: true), Stack(2, 5000, 1, hq: true), Stack(3, 5000, 1, hq: true)],
            NoneReserved, made).CanStart);
        var withNormal = LeveStart.Check(leve, 1, [Stack(1, 5000, 2, hq: true), Stack(2, 5000, 1, hq: true), Stack(3, 5000, 1)], NoneReserved, made);
        Assert.True(withNormal.CanStart);
        Assert.Equal(0, withNormal.HighQualityUsed);
    }

    [Fact]
    public void Crafts_round_up_at_the_recipe_yield_and_keep_the_surplus()
    {
        Assert.Equal(3, DeliveryPlan.Crafts(7, 3));
        Assert.Equal(2, DeliveryPlan.Surplus(7, 3));
        Assert.Equal(0, DeliveryPlan.Surplus(6, 3));
    }
}
