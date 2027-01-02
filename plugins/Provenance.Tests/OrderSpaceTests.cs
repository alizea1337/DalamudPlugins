using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Crafting;
using Provenance.Core.Logic.Inventory;
using Provenance.Core.Logic.Orders;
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
        var crafts = InventorySpace.Batch(Water, 67, 5, 2, id => new(bags.GetValueOrDefault(id), 0, 999));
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
    public void The_order_finishes_600_grade_four_draughts_with_one_water_left_over()
    {
        var catalog = new FakeCatalog();
        foreach (var id in new uint[] { 44034, 44071, 44040, 13 })
            catalog.SetSources(id, new ItemSources(Obtain.Gather, 0));
        var water = catalog.AddRecipe(44051, Job.Alchemist, 98, 3, (44034, 2), (44071, 2), (13, 8));
        var draught = catalog.AddRecipe(49235, Job.Alchemist, 100, 3, (49228, 1), (44051, 1), (44040, 1),
            (46246, 1), (19, 3), (18, 3));
        var bags = new Dictionary<uint, int> { [49228] = 200, [46246] = 200, [19] = 600, [18] = 600 };
        var order = new Order();
        order.Add(draught.ItemId, 600);
        var plan = Planner.Build(order, catalog, bags, new PlannerOptions());
        var stock = new GatherStock(id => bags.GetValueOrDefault(id));
        var targets = GatherTargets.Build(plan, stock.Counted);
        int Left(GatherTarget t) => GatherTargets.Left(t, stock.Counted);
        void Craft(RecipeInfo recipe)
        {
            foreach (var ingredient in recipe.Ingredients)
            {
                Assert.True(bags[ingredient.ItemId] >= ingredient.Amount);
                bags[ingredient.ItemId] -= ingredient.Amount;
            }
            bags[recipe.ItemId] = bags.GetValueOrDefault(recipe.ItemId) + recipe.Yield;
            stock.Crafted(recipe, targets);
        }

        Assert.True(plan.CanStart);
        Assert.Equal(67, plan[water.ItemId]!.Crafts);
        Assert.Equal(200, plan[draught.ItemId]!.Crafts);
        foreach (var t in targets.Where(t => t.ItemId != 44040)) bags[t.ItemId] = Left(t);
        var space = new OrderSpace();
        Assert.True(space.TryStart(plan.CraftSteps.Select(l => (l.Recipe!, l.Crafts)), 5, 2,
            GatherTargets.Progress(targets, Left).Got, id => new(bags.GetValueOrDefault(id), 0, 999)));
        for (var i = 1; i <= 67; i++)
        {
            Assert.True(space.Allows(water));
            Assert.False(space.Allows(draught));
            Craft(water);
            Assert.Equal(i == 67, space.Confirmed(water));
        }
        space.End();
        var last = Assert.Single(targets, t => Left(t) > 0);
        Assert.Equal(44040u, last.ItemId);
        bags[last.ItemId] = Left(last);
        Assert.True(GatherTargets.AllDone(targets, stock.Counted));
        for (var i = 0; i < plan[draught.ItemId]!.Crafts; i++) Craft(draught);
        Assert.Equal(600, bags[draught.ItemId]);
        Assert.Equal(1, bags[water.ItemId]);
    }

    [Fact]
    public void Using_owned_hq_does_not_replace_missing_gathering_or_mark_needed_nq_as_surplus()
    {
        var nq = 0;
        var hq = 2;
        var stock = new GatherStock(_ => nq, _ => hq);
        var target = new GatherTarget(44034, Supply.Gather, 4, (uint)(stock.AtDispatch(44034) + 4));
        Assert.Equal(4, stock.KeepNormal(target));
        hq = 5;
        Assert.Equal(4, stock.KeepNormal(target));
        hq = 0;
        stock.Crafted(Water, [target]);
        Assert.Equal(4, GatherTargets.Left(target, stock.Counted));
        nq = 5;
        Assert.Equal(4, stock.KeepNormal(target));
        Assert.Equal(0, GatherTargets.Left(target, stock.Counted));
    }

    [Fact]
    public void A_busy_scene_or_interrupted_trip_can_retry_without_another_gather()
    {
        var space = new OrderSpace();
        bool Start() => space.TryStart([(Water, 67)], 5, 2, 8,
            id => id == 13 ? new(16, 0, 9999) : new(id == Water.ItemId ? 0 : 4, 0, 999));
        Assert.True(Start());
        space.End(interrupted: true);
        Assert.True(Start());
        space.End();
        Assert.False(Start());
    }

    [Fact]
    public void One_owned_ingredient_does_not_put_the_rest_of_a_job_ahead_of_its_prerequisite()
    {
        var draught = Water with { RecipeId = 37820, ItemId = 49235, Ingredients = [new(44051, 1), new(44040, 1)] };
        MaterialStack Stock(uint id) => new(id is 44051 or 44040 ? 1 : 0, 0, 999);
        var space = new OrderSpace();
        Assert.False(space.TryStart([(Water, 1), (draught, 2)], 5, 2, 0, Stock));
        Assert.False(space.TryStart([(draught, 2), (Water, 1)], 5, 2, 0, Stock));
        Assert.True(space.TryStart([(draught, 2)], 5, 2, 0, Stock));
    }

    [Fact]
    public void A_timed_window_must_fit_the_whole_target_above_the_stop()
    {
        Assert.False(InventorySpace.WindowFits(2, new(0, 0, 1), 4, 2));
        Assert.False(InventorySpace.WindowFits(2, new(0, 0, 0), 4, 2));
        Assert.True(InventorySpace.WindowFits(1, new(0, 0, 1), 4, 2));
        Assert.False(InventorySpace.WindowFits(1, new(0, 0, 1), 3, 2));
        Assert.True(InventorySpace.WindowFits(99, new(900, 0, 999), 3, 2));
        Assert.False(InventorySpace.WindowFits(100, new(900, 0, 999), 3, 2));
        Assert.False(InventorySpace.WindowFits(1000, new(0, 0, 999), 4, 2));
    }

    [Fact]
    public void A_timed_target_with_room_can_interrupt_a_batch_even_with_ordinary_gathering_left()
    {
        var lead = TimeSpan.FromMinutes(2);
        var waiting = new ScheduledTarget(44040, Supply.Gather, 200, 0);
        GatherDecision Pick(TimeSpan wait, bool fits) => Interleave.Decide(
            [waiting, new(7, Supply.GatherTimed, 1, 0, wait, Fits: fits)],
            DateTimeOffset.UnixEpoch, lead, canCraft: false, makeRoom: true);
        var due = Pick(lead, true);
        Assert.Equal(GatherMode.Gather, due.Mode);
        Assert.True(due.YieldCrafting(4, true, false, false, false));
        Assert.Equal(GatherMode.CraftForSpace, Pick(TimeSpan.Zero, false).Mode);
        Assert.Equal(GatherMode.CraftForSpace, Pick(lead + TimeSpan.FromMinutes(1), true).Mode);
    }

    [Fact]
    public void An_open_timed_node_with_room_beats_an_early_trip_listed_first()
    {
        var lead = TimeSpan.FromMinutes(2);
        var now = DateTimeOffset.UnixEpoch;
        var later = new ScheduledTarget(7595, Supply.GatherTimed, 1, 0, lead, Fits: true);
        var sooner = new ScheduledTarget(7593, Supply.GatherTimed, 1, 0, TimeSpan.FromSeconds(30), Fits: true);
        var open = new ScheduledTarget(7591, Supply.GatherTimed, 1, 0, TimeSpan.Zero, Fits: true);
        GatherDecision Pick(params ScheduledTarget[] choices) =>
            Interleave.Decide(choices, now, lead, canCraft: false, makeRoom: true);

        Assert.Equal(TimeSpan.Zero, Pick(later, sooner, open).NextWindow);
        Assert.Equal(TimeSpan.Zero, Pick(open, later).NextWindow);
        Assert.Equal(sooner.Wait, Pick(later, sooner, open with { Fits = false }).NextWindow);
        Assert.Equal(GatherMode.CraftForSpace, Pick(open with { Fits = false }).Mode);
    }

    [Fact]
    public void Do_not_reopen_the_same_stack_after_each_node()
    {
        MaterialStack Stock(uint id) => id switch
        {
            44034 => new(134, 0, 999),
            44071 => new(4, 0, 999, GatheringMore: true),
            13 => new(536, 0, 9999),
            _ => new(30, 20, 999)
        };
        Assert.Equal(0, InventorySpace.Batch(Water, 67, 5, 2, Stock));
    }

    [Fact]
    public void No_batch_spends_reserved_materials_counts_crystals_as_slots_or_risks_the_last_empty_slot()
    {
        var stock = new Dictionary<uint, MaterialStack>
        {
            [44034] = new(134, 0, 999), [44071] = new(134, 0, 999),
            [13] = new(536, 0, 9999), [44051] = new(0, 0, 999)
        };
        int Count(int free) => InventorySpace.Batch(Water, 67, free, 2, id => stock[id]);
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
        Assert.True(InventorySpace.OutputFits(Water, stock[44051], 3, 2));
        Assert.False(InventorySpace.OutputFits(Water, new(999, 0, 999), 3, 2));
        Assert.True(InventorySpace.OutputFits(Water, new(999, 0, 999), 4, 2));
    }

    [Fact]
    public void Only_the_selected_batch_runs_and_a_failed_trip_waits_for_more_gathering()
    {
        var space = new OrderSpace();
        MaterialStack Stock(uint id) => id switch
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
    public void Repeated_ingredient_rows_are_one_physical_stack_and_must_all_be_available()
    {
        var paired = Water with { Ingredients = [new(44034, 2), new(44034, 2)] };
        MaterialStack Stock(uint id) => new(id == 44034 ? 2 : 0, 0, 999);
        Assert.Equal(0, InventorySpace.Batch(paired, 1, 5, 2, Stock));
    }

    [Fact]
    public void Partly_spending_two_split_stacks_does_not_guarantee_a_free_slot()
    {
        Assert.Equal(0, new MaterialStack(1000, 0, 999).ReleasedAtExtremeSplits(2));
        Assert.Equal(2, new MaterialStack(1000, 0, 999).ReleasedAtExtremeSplits(1000));
    }

    [Fact]
    public void A_smaller_batch_can_fit_both_qualities_in_existing_stacks()
    {
        MaterialStack Stock(uint id) => id switch
        {
            44034 => new(4, 2, 999),
            44071 => new(4, 0, 999),
            44040 => new(2, 1, 999),
            13 => new(16, 0, 9999),
            _ => new(1992, 996, 999)
        };
        // There is room for one synthesis of either quality, not two. A one-copy ingredient
        // with one of each quality in the bags always empties a stack, whichever the game picks.
        var withHerb = Water with { Ingredients = [.. Water.Ingredients, new(44040, 1)] };
        Assert.Equal(1, InventorySpace.Batch(withHerb, 2, 3, 2, Stock));

        // Two NQ plus two HQ can look like the same opportunity. The game also accepts one of each,
        // leaving both stacks occupied. The original ingredients alone can't promise a free slot.
        Assert.Equal(IngredientPick.Ready, CraftStartCheck.Pick(2, (1, 1), (2, 2), hqFirst: false));
        Assert.Equal(0, InventorySpace.Batch(Water, 2, 3, 2, Stock));
    }

    [Fact]
    public void No_detour_for_items_that_stack_or_go_in_the_crystal_pouch()
    {
        var target = new GatherTarget(44040, Supply.Gather, 200, 200);
        Assert.False(InventorySpace.NeedsSlot(target, 199, new(1, 0, 999)));
        Assert.True(InventorySpace.NeedsSlot(target, 200, new(800, 0, 999)));
        Assert.True(InventorySpace.NeedsSlot(target, 1, new(0, 0, 999)));
        Assert.False(InventorySpace.NeedsSlot(target with { ItemId = 13 }, 536, new(0, 0, 9999)));
        Assert.True(InventorySpace.NeedsSlot(target with { Supply = Supply.Reduce }, 10, new(100, 0, 999)));
        Assert.False(InventorySpace.NeedsSlot(target, 0, new(0, 0, 999)));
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
            makeRoom: InventorySpace.NearLimit(free, reserve));
        Assert.Equal(GatherMode.CraftForSpace, decision.Mode);
        Assert.Null(decision.NextWindow);
        var waiting = new GatheringWait();
        Assert.Equal(WaitAction.ChoosePlace, waiting.Next(decision, true, false, now, TimeSpan.FromMinutes(2), false));
        Assert.Equal(WaitAction.ContinueTrip, waiting.Next(decision, true, true, now, TimeSpan.FromMinutes(2), false));
        Assert.False(decision.YieldCrafting(67, false, false, false, false));
        Assert.True(decision.YieldCrafting(1, false, false, true, false));
        Assert.True(FullBags.SlotStop(reserve, reserve, false));
        Assert.False(InventorySpace.NearLimit(reserve, reserve));
        Assert.False(InventorySpace.NearLimit(6, reserve));
        Assert.True(InventorySpace.NearLimit(13, 10));
    }

    [Fact]
    public void Two_failed_trips_in_a_row_end_the_detours_until_a_batch_is_made()
    {
        var space = new OrderSpace();
        MaterialStack Stock(uint id) => id == 13 ? new(16, 0, 9999) : new(id == Water.ItemId ? 0 : 4, 0, 999);
        Assert.True(space.TryStart([(Water, 67)], 5, 2, 8, Stock));
        space.End();
        Assert.True(space.TryStart([(Water, 67)], 5, 2, 9, Stock));
        space.End();
        Assert.False(space.TryStart([(Water, 67)], 5, 2, 10, Stock));
        Assert.False(space.TryStart([(Water, 67)], 5, 2, 100, Stock));
    }

    [Fact]
    public void A_made_batch_clears_an_earlier_failed_trip()
    {
        var space = new OrderSpace();
        MaterialStack Stock(uint id) => id == 13 ? new(16, 0, 9999) : new(id == Water.ItemId ? 0 : 4, 0, 999);
        Assert.True(space.TryStart([(Water, 67)], 5, 2, 8, Stock));
        space.End();
        Assert.True(space.TryStart([(Water, 67)], 5, 2, 9, Stock));
        space.Confirmed(Water);
        space.End();
        Assert.True(space.TryStart([(Water, 67)], 5, 2, 10, Stock));
        space.End();
        Assert.True(space.TryStart([(Water, 67)], 5, 2, 11, Stock));
    }

    [Fact]
    public void A_window_leaves_a_slot_for_high_quality_results_and_by_catch()
    {
        Assert.True(InventorySpace.WindowFits(99, new(900, 0, 999), 3, 2));
        Assert.False(InventorySpace.WindowFits(99, new(900, 0, 999), 3, 2, extraSlots: 1));
        Assert.True(InventorySpace.WindowFits(99, new(900, 0, 999), 4, 2, extraSlots: 1));
        Assert.False(InventorySpace.WindowFits(99, new(900, 0, 999), 4, 2, extraSlots: 2));
        Assert.False(InventorySpace.WindowFits(1, new(0, 0, 1), 4, 2, extraSlots: 1));
    }

    [Fact]
    public void A_batch_cut_short_by_a_window_still_counts_as_made()
    {
        var space = new OrderSpace();
        MaterialStack Stock(uint id) => id == 13 ? new(16, 0, 9999) : new(id == Water.ItemId ? 0 : 4, 0, 999);
        Assert.True(space.TryStart([(Water, 67)], 5, 2, 8, Stock));
        space.End();
        Assert.True(space.TryStart([(Water, 67)], 5, 2, 9, Stock));
        space.Confirmed(Water);
        space.End(interrupted: true);
        Assert.True(space.TryStart([(Water, 67)], 5, 2, 9, Stock));
        space.End();
        Assert.False(space.GaveUp);
        Assert.True(space.TryStart([(Water, 67)], 5, 2, 10, Stock));
        space.End();
        Assert.True(space.GaveUp);
    }
}
