using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Orders;
using Provenance.Core.Logic.Planning;
using Provenance.Modules.Orders.Logic;
using Xunit;
using static Provenance.Tests.FakeCatalog;

namespace Provenance.Tests;

/// <summary>Finished items stay on the order marked as done: a second start doesn't make them again.</summary>
public sealed class OrderDoneTests
{
    private static Order Two(int bows = 2, int lumber = 3)
        => new() { Lines = [new OrderLine(Bow, bows), new OrderLine(Lumber, lumber)] };

    private static Plan Build(Order order) => Planner.Build(order, new FakeCatalog(), new Dictionary<uint, int>(), new PlannerOptions());

    [Fact]
    public void A_finished_order_keeps_its_items_and_plans_none_of_them_again()
    {
        var order = Two();
        Assert.True(order.MarkDone(complete: true));
        Assert.Equal(2, order.Lines.Count);
        Assert.True(order.AllDone);
        Assert.False(order.IsEmpty);
        Assert.Empty(Build(order).Lines);
        Assert.False(order.MarkDone(complete: true)); // nothing new to save
    }

    [Fact]
    public void After_a_stopped_run_only_what_was_made_in_full_is_done()
    {
        var order = Two();
        order.MarkDone(complete: false, gained: id => id == Bow ? 2 : 2);
        Assert.True(order.Lines[0].Done);
        Assert.False(order.Lines[1].Done);
        Assert.False(order.AllDone);
        Assert.Equal(3, Build(order)[Lumber]!.Remaining);
        Assert.Null(Build(order)[Bow]);
    }

    [Fact]
    public void Lines_of_one_item_are_done_together_or_not_at_all()
    {
        var order = new Order { Lines = [new OrderLine(Bow, 2, hq: true), new OrderLine(Bow, 3, hq: false)] };
        order.MarkDone(complete: false, gained: _ => 4);
        Assert.DoesNotContain(order.Lines, l => l.Done);
        order.MarkDone(complete: false, gained: _ => 5);
        Assert.True(order.AllDone);
    }

    [Fact]
    public void An_item_that_also_goes_into_another_one_is_done_only_with_enough_for_both()
    {
        // Three lumber ordered besides the bows made from some: the first three are the bows'.
        var order = new Order { Lines = [new OrderLine(Lumber, 3), new OrderLine(Bow, 2)] };
        var needed = Build(order)[Lumber]!.Needed;
        Assert.True(needed > 3);
        order.MarkDone(complete: false, gained: id => id == Lumber ? 3 : 0, needed: _ => needed);
        Assert.False(order.Lines[0].Done);
        order.MarkDone(complete: false, gained: id => id == Lumber ? needed : 0, needed: _ => needed);
        Assert.True(order.Lines[0].Done);
    }

    [Fact]
    public void What_a_finished_item_used_up_is_not_asked_for_again_of_the_other_one()
    {
        // The bows took six of the nine lumber made: the three left are the ones ordered.
        var order = new Order { Lines = [new OrderLine(Lumber, 3), new OrderLine(Bow, 2)] };
        var plan = Build(order);
        Assert.True(plan[Lumber]!.Needed > 3);
        Assert.True(order.MarkDone(complete: false, gained: id => id == Lumber ? 3 : 2, needed: id => plan[id]?.Needed ?? 0, replan: () => plan = Build(order)));
        Assert.True(order.AllDone);
        // With the bows still open the lumber stays open too.
        order = new Order { Lines = [new OrderLine(Lumber, 3), new OrderLine(Bow, 2)] };
        plan = Build(order);
        Assert.False(order.MarkDone(complete: false, gained: id => id == Lumber ? 3 : 1, needed: id => plan[id]?.Needed ?? 0, replan: () => plan = Build(order)));
    }

    [Fact]
    public void What_the_run_could_not_get_stays_open_though_the_rest_is_finished()
    {
        var order = new Order { Lines = [new OrderLine(Bow, 1), new OrderLine(Ore, 1)] };
        order.MarkDone(complete: true, gained: id => id == Bow ? 1 : 0, missed: id => id == Ore);
        Assert.Equal([true, false], order.Lines.Select(l => l.Done));
    }

    [Fact]
    public void Gear_that_is_worn_or_in_the_armoury_covers_what_is_ordered_and_no_recipe()
    {
        var order = new Order { Lines = [new OrderLine(Bow, 1, hq: true), new OrderLine(Bow, 1, hq: false), new OrderLine(Lumber, 3)] };
        Assert.Equal(2, order.CoveredByGear(Bow, 5));
        Assert.Equal(1, order.CoveredByGear(Bow, 5, hq: true));
        Assert.Equal(1, order.CoveredByGear(Bow, 1));
        order.Lines[1].Done = true;
        Assert.Equal(1, order.CoveredByGear(Bow, 5));
        Assert.Equal(0, order.CoveredByGear(Ore, 5));
    }

    [Fact]
    public void What_was_added_or_raised_while_the_run_worked_is_not_done_with_it()
    {
        var order = new Order { Lines = [new OrderLine(Bow, 1), new OrderLine(Lumber, 3)] };
        var planned = order.OpenAmounts();
        order.Add(Bow, 9);
        order.Add(Ore, 4);
        order.MarkDone(complete: true, gained: id => id == Bow ? 1 : 0, planned: planned);
        Assert.Equal([false, true, false], order.Lines.Select(l => l.Done));
        // Added early enough to be made with the rest: the gain says so.
        order.MarkDone(complete: true, gained: id => id == Ore ? 4 : 0, planned: planned);
        Assert.True(order.Lines[2].Done);
    }

    [Theory]
    [InlineData(0, 0, 0, 1, 1)] // made or bought: straight into the Armoury Chest
    [InlineData(1, 0, 0, 1, 0)] // the player's own, moved there from the bags
    [InlineData(0, 1, 1, 0, 0)] // and back
    [InlineData(0, 1, 1, 1, 1)] // one there before, a new one in the bags
    public void New_gear_in_the_armoury_chest_is_a_gain_and_moving_a_piece_is_not(int bagsBefore, int gearBefore, int bagsNow, int gearNow, int gained)
    {
        static Dictionary<uint, int> Bags(int n) => new() { [Bow] = n };
        static Dictionary<(uint, bool), int> Gear(int n) => new() { [(Bow, false)] = n, [(Bow, true)] = n };
        var gains = new StockGains(StockGains.WithGear(Bags(bagsBefore), Gear(gearBefore), false), StockGains.WithGear(Bags(bagsBefore), Gear(gearBefore), true),
            StockGains.WithGear(Bags(bagsNow), Gear(gearNow), false), StockGains.WithGear(Bags(bagsNow), Gear(gearNow), true));
        Assert.Equal(gained, gains.Of(Bow, hqOnly: false));
        Assert.Equal(gained, gains.Of(Bow, hqOnly: true));
    }

    [Fact]
    public void A_restock_line_goes_by_what_is_held_and_is_never_done()
    {
        var order = new Order { Lines = [new OrderLine(Bow, 2, mode: OrderMode.RestockTo)] };
        order.MarkDone(complete: true);
        Assert.False(order.Lines[0].Done);
    }

    [Fact]
    public void Timed_gathering_keeps_its_own_progress_after_a_stop()
    {
        var order = new Order { Lines = [new OrderLine(Ore, 2) { TimedGathered = new() { [7] = 2 } }] };
        order.MarkDone(complete: false, gained: _ => 2);
        Assert.False(order.Lines[0].Done);
    }

    [Fact]
    public void Adding_an_item_that_is_done_orders_just_the_new_amount()
    {
        var order = Two();
        order.MarkDone(complete: true);
        order.Add(Bow, 1);
        Assert.Equal(2, order.Lines.Count);
        Assert.Equal((1, false), (order.Lines[0].Quantity, order.Lines[0].Done));
    }

    [Fact]
    public void Making_it_again_starts_from_nothing()
    {
        var line = new OrderLine(Ore, 2) { Done = true, TimedGathered = new() { [7] = 2 } };
        line.MakeAgain();
        Assert.False(line.Done);
        Assert.Null(line.TimedGathered);
    }

    [Fact]
    public void A_favourite_starts_fresh_and_a_checkpoint_remembers()
    {
        var order = Two();
        order.Lines[0].Done = true;
        Assert.DoesNotContain(Favourites.CopyLines(order.Lines), l => l.Done);
        Assert.Equal([true, false], QueuePrep.Copy(order).Lines.Select(l => l.Done));
    }

    [Fact]
    public void An_interrupted_run_is_compared_without_what_was_done_before_it()
    {
        var order = Two();
        order.Lines[0].Done = true;
        var none = new Dictionary<uint, int>();
        var saved = OrderCheckpoint.Capture(order, none, none, none, false, 8, DateTime.UnixEpoch);
        Assert.Equal([Lumber], saved.Compare(none, none, none, none, none).Select(i => i.Item));
        // What the run finished before it stopped is marked meanwhile: still the same order.
        order.Lines[1].Done = true;
        Assert.True(saved.Matches(order));
    }

    [Fact]
    public void Orders_with_finished_items_are_neither_combined_nor_split()
    {
        var current = new Order { Name = "A", Lines = [new OrderLine(Lumber, 2)] };
        var queue = new OrderQueue { Pending = [new Order { Name = "B", Lines = [new OrderLine(Lumber, 3)] }] };
        var combined = QueuePrep.Preview(current, queue, false, Build)!.Apply(current, queue)!;
        combined.MarkDone(complete: true);
        Assert.Null(queue.Prepared!.Undo(combined, queue));
        current.MarkDone(complete: true);
        Assert.Null(QueuePrep.Preview(current, new OrderQueue { Pending = [new Order { Lines = [new OrderLine(Lumber, 3)] }] }, false, Build));
    }

    [Fact]
    public void Saved_orders_without_the_mark_stay_as_they_were()
    {
        Assert.DoesNotContain("Done", Newtonsoft.Json.JsonConvert.SerializeObject(new OrderLine(Bow, 1)));
        Assert.False(Newtonsoft.Json.JsonConvert.DeserializeObject<OrderLine>("{\"ItemId\":1,\"Quantity\":2}")!.Done);
        Assert.Contains("\"Done\":true", Newtonsoft.Json.JsonConvert.SerializeObject(new OrderLine(Bow, 1) { Done = true }));
    }

    [Fact]
    public void A_start_says_that_everything_is_done()
        => Assert.Equal("Everything on this order is done. Choose Make again on Plan for what you want more of.",
            StartRules.OrderBlocker(true, false, false, true, true, 0, allDone: true));
}
