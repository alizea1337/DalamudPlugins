using System;
using System.Collections.Generic;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Run;
using Provenance.Core.Logic.Scrips;
using Provenance.Modules.Orders.Logic;
using Xunit;

namespace Provenance.Tests;

public class OrderSpaceTests
{
    private static readonly RecipeInfo Water = new(5661, 44051, Job.Alchemist, 98, 0, 3, false,
        [new(44034, 2), new(44071, 2), new(13, 8)]);

    [Fact]
    public void Six_hundred_draughts_can_use_the_water_batch_without_gathering_the_same_materials_twice()
    {
        var bags = new Dictionary<uint, int> { [44034] = 134, [44071] = 134, [13] = 536 };
        var stock = new GatherStock(id => bags.GetValueOrDefault(id));
        GatherTarget[] targets = [new(44034, Supply.Gather, 134, 134), new(44071, Supply.Gather, 134, 134),
            new(13, Supply.Gather, 536, 536), new(44040, Supply.Gather, 200, 200)];
        var crafts = OrderSpace.Batch(Water, 67, 5, 2, id => new(bags.GetValueOrDefault(id), 0, 999));
        Assert.Equal(67, crafts);
        for (var i = 0; i < crafts; ++i)
        {
            bags[44034] -= 2;
            bags[44071] -= 2;
            bags[13] -= 8;
            bags[44051] = bags.GetValueOrDefault(44051u) + 3;
            stock.Crafted(Water, targets);
        }
        Assert.Equal(201, bags[44051]);
        Assert.Equal(0, GatherTargets.Left(targets[0], stock.Counted));
        Assert.Equal(0, GatherTargets.Left(targets[1], stock.Counted));
        Assert.Equal(0, GatherTargets.Left(targets[2], stock.Counted));
        Assert.Equal(200, GatherTargets.Left(targets[3], stock.Counted));
    }

    [Fact]
    public void No_batch_spends_reserved_materials_counts_crystals_as_slots_or_risks_the_last_empty_slot()
    {
        var stock = new Dictionary<uint, OrderStack>
        {
            [44034] = new(134, 0, 999), [44071] = new(134, 0, 999),
            [13] = new(536, 0, 9999), [44051] = new(0, 0, 999)
        };
        int Count(int free) => OrderSpace.Batch(Water, 67, free, 2, id => stock[id]);
        Assert.Equal(0, Count(4)); // Leaving room for two possible qualities would hit the two-slot stop.
        Assert.Equal(0, Count(2));
        stock[44071] = new(134, 2, 999, 2);
        Assert.Equal(0, Count(5));
        stock[44071] = new(135, 0, 999);
        Assert.Equal(0, Count(5)); // One stack emptied, one needed for output. Crystals don't count.
        stock[44071] = new(134, 0, 999);
        stock[44051] = new(0, 0, 1);
        Assert.Equal(0, Count(5));
        stock[44051] = new(30, 20, 999);
        Assert.Equal(67, Count(3)); // Both qualities fit in existing stacks.
        Assert.True(OrderSpace.OutputFits(Water, stock[44051], 3, 2));
        Assert.False(OrderSpace.OutputFits(Water, new(999, 0, 999), 3, 2));
        Assert.True(OrderSpace.OutputFits(Water, new(999, 0, 999), 4, 2));
    }

    [Fact]
    public void Only_the_selected_batch_runs_and_a_failed_trip_waits_for_more_gathering()
    {
        var space = new OrderSpace();
        OrderStack Stock(uint id) => id switch
        {
            44034 or 44071 => new(4, 0, 999),
            13 => new(16, 0, 9999),
            _ => new(0, 0, 999)
        };
        var other = Water with { RecipeId = 99, ItemId = 500, Ingredients = [new(44034, 1)] };
        Assert.True(space.TryStart([(other, 2), (Water, 67)], 5, 2, 8, Stock));
        Assert.False(space.Allows(other));
        Assert.True(space.Allows(Water));
        Assert.False(space.Confirmed(Water));
        Assert.True(space.Confirmed(Water));
        Assert.False(space.Allows(Water));
        space.End();
        Assert.True(space.Allows(other));
        Assert.False(space.TryStart([(Water, 67)], 5, 2, 8, Stock));
        Assert.True(space.TryStart([(Water, 67)], 5, 2, 9, Stock));
        space.End();
        Assert.False(space.TryStart([(Water, 67)], 5, 2, 9, Stock));
        Assert.False(space.TryStart([(Water, 67)], 5, 2, 7, Stock));
    }

    [Fact]
    public void Partly_spending_two_split_stacks_does_not_guarantee_a_free_slot()
    {
        Assert.Equal(0, new OrderStack(1000, 0, 999).Released(2));
        Assert.Equal(2, new OrderStack(1000, 0, 999).Released(1000));
    }

    [Fact]
    public void A_smaller_batch_can_fit_both_qualities_in_existing_stacks()
    {
        OrderStack Stock(uint id) => id switch
        {
            44034 => new(4, 2, 999),
            44071 => new(4, 0, 999),
            13 => new(16, 0, 9999),
            _ => new(1992, 996, 999)
        };
        Assert.Equal(1, OrderSpace.Batch(Water, 2, 3, 2, Stock));
    }

    [Fact]
    public void No_detour_for_items_that_stack_or_go_in_the_crystal_pouch()
    {
        var target = new GatherTarget(44040, Supply.Gather, 200, 200);
        Assert.False(OrderSpace.NeedsSlot(target, 199, new(1, 0, 999)));
        Assert.True(OrderSpace.NeedsSlot(target, 200, new(800, 0, 999)));
        Assert.True(OrderSpace.NeedsSlot(target, 1, new(0, 0, 999)));
        Assert.False(OrderSpace.NeedsSlot(target with { ItemId = 13 }, 536, new(0, 0, 9999)));
        Assert.True(OrderSpace.NeedsSlot(target with { Supply = Supply.Reduce }, 10, new(100, 0, 999)));
        Assert.False(OrderSpace.NeedsSlot(target, 0, new(0, 0, 999)));
    }

    [Fact]
    public void Ready_water_can_interrupt_ordinary_gathering_before_the_two_slot_stop()
    {
        // 600 Grade 4 Gemdraughts. The ingredients for 67 waters are ready, chamomile is still outstanding.
        const int free = 5, reserve = 2;
        var targets = new[] { new ScheduledTarget(44040, Supply.Gather, 200, 0) };
        var now = DateTimeOffset.UnixEpoch;
        Assert.False(FullBags.SlotStop(free, reserve, false));
        var decision = Interleave.Decide(targets, now, TimeSpan.FromMinutes(2), canCraft: false,
            makeRoom: OrderSpace.NearLimit(free, reserve));
        Assert.Equal(GatherMode.CraftForSpace, decision.Mode);
        Assert.Null(decision.NextWindow);
        var waiting = new GatheringWait();
        Assert.Equal(WaitAction.ChoosePlace, waiting.Next(decision, true, false, now, TimeSpan.FromMinutes(2), false));
        Assert.Equal(WaitAction.ContinueTrip, waiting.Next(decision, true, true, now, TimeSpan.FromMinutes(2), false));
        Assert.False(decision.YieldCrafting(67, false, false, false, false));
        Assert.True(decision.YieldCrafting(1, false, false, true, false));
        Assert.True(FullBags.SlotStop(reserve, reserve, false));
        Assert.False(OrderSpace.NearLimit(reserve, reserve));
        Assert.False(OrderSpace.NearLimit(6, reserve));
        Assert.True(OrderSpace.NearLimit(13, 10));
    }
}
