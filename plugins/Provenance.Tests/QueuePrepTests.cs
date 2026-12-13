using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Orders;
using Provenance.Core.Logic.Planning;
using Provenance.Modules.Orders.Logic;
using Xunit;
using static Provenance.Tests.FakeCatalog;

namespace Provenance.Tests;

public sealed class QueuePrepTests
{
    private static Order Want(string name, uint item, int amount)
        => new() { Name = name, Lines = [new OrderLine(item, amount)] };

    private static Plan Build(Order order) => Planner.Build(order, new FakeCatalog(), new Dictionary<uint, int>(), new PlannerOptions());

    [Fact]
    public void One_plan_for_both_orders_preserves_ownership_of_the_five_lumber()
    {
        var current = Want("A", Lumber, 2);
        var queue = new OrderQueue { Pending = [Want("B", Lumber, 3), Want("C", Ore, 4)] };
        var preview = QueuePrep.Preview(current, queue, false, Build)!;
        Assert.Equal(15, preview.Shared.Single(s => s.Item == Log).Remaining);
        Assert.Equal(2, current.Lines.Single().Quantity);
        Assert.Equal(2, queue.Pending.Count);
        var combined = preview.Apply(current, queue)!;
        Assert.Equal(5, combined.Lines.Single().Quantity);
        Assert.Equal("C", queue.Pending.Single().Name);
        var progress = queue.Prepared!.Progress((_, hq) => hq ? 3 : 5);
        Assert.Equal([(2L, 2L), (1L, 3L)], progress);
        var restored = queue.Prepared.Undo(combined, queue);
        Assert.Equal(2, restored!.Lines.Single().Quantity);
        Assert.Equal(new[] { "B", "C" }, queue.Pending.Select(o => o.Name));
        Assert.Null(queue.Prepared);
    }

    [Fact]
    public void Different_products_share_materials_and_credit_stock_once()
    {
        var queue = new OrderQueue { Pending = [Want("B", Shield, 1)] };
        var stock = new Dictionary<uint, int> { [Log] = 4 };
        var preview = QueuePrep.Preview(Want("A", Bow, 1), queue, false,
            order => Planner.Build(order, new FakeCatalog(), stock, new PlannerOptions()))!;
        Assert.Equal(5, preview.Shared.Single(s => s.Item == Log).Remaining);
    }

    [Fact]
    public void Already_gathered_items_and_quantities_the_editor_cannot_hold_are_boundaries()
    {
        var current = Want("A", TimedLog, 5);
        var queue = new OrderQueue { Pending = [Want("B", TimedLog, 6)] };
        current.Lines[0].TimedGathered = new() { [123] = 2 };
        Assert.Null(QueuePrep.Preview(current, queue, false, Build));
        current.Lines[0].TimedGathered = null;
        current.Lines[0].Quantity = 9999;
        Assert.Null(QueuePrep.Preview(current, queue, false, Build));
    }

    [Fact]
    public void Three_requests_survive_reload_and_split_in_original_order()
    {
        var current = Want("A", Lumber, 3);
        var queue = new OrderQueue { Pending = [Want("B", Lumber, 2), Want("C", Lumber, 1)] };
        for (var i = 0; i < 2; i++) current = QueuePrep.Preview(current, queue, false, Build)!.Apply(current, queue)!;
        var loaded = DalamudConfigJson.Reload(queue);
        var originals = loaded.Prepared!;
        Assert.Equal([(3L, 3L), (1L, 2L), (0L, 1L)], originals.Progress((_, _) => 4));
        Assert.Equal("A", originals.Undo(current, loaded)!.Name);
        Assert.Equal(new[] { "B", "C" }, loaded.Pending.Select(o => o.Name));
    }

    [Fact]
    public void Never_skip_a_boundary_or_add_restock_quantities()
    {
        var current = Want("A", Lumber, 2);
        foreach (var other in new OrderLine[]
        {
            new(Lumber, 10, mode: OrderMode.RestockTo), new(Lumber, 1, hq: false), new(Lumber, 1, recipeId: 7),
            new(Lumber, 1, source: SourcePreference.Buy), new(Bow, 1), new(Lumber, int.MaxValue), new(Mystery, 1),
        })
        {
            var queue = new OrderQueue { Pending = [new() { Lines = [other] }, Want("B", Lumber, 3)] };
            Assert.Null(QueuePrep.Preview(current, queue, false, Build));
            Assert.Equal(2, queue.Pending.Count);
        }
        Assert.Null(QueuePrep.Preview(current, new OrderQueue { Pending = [Want("B", Lumber, 3)] }, true, Build));
    }

    [Fact]
    public void Renaming_keeps_ownership_and_replans_always_ignore_old_stock_for_combined_orders()
    {
        var current = Want("A", Lumber, 3);
        var queue = new OrderQueue { Pending = [Want("B", Lumber, 2)] };
        var combined = QueuePrep.Preview(current, queue, false, Build)!.Apply(current, queue)!;
        combined.Name = "Next delivery";
        Assert.True(queue.Prepared!.Matches(combined));
        Assert.False(queue.CountFinished(combined, true));
        Assert.True(queue.CountFinished(Want("Next delivery", Lumber, 5), true));
        var reloaded = DalamudConfigJson.Reload(combined);
        Assert.True(queue.Prepared.Matches(reloaded));
        Assert.Equal("A", queue.Prepared.Undo(reloaded, queue)!.Name);
    }

    [Fact]
    public void An_edited_batch_still_counts_owned_targets_after_another_character_moves_the_queue_on()
    {
        var first = Want("A", Lumber, 3);
        var queue = new OrderQueue { Pending = [Want("B", Lumber, 2), Want("C", Lumber, 1)] };
        var edited = QueuePrep.Preview(first, queue, false, Build)!.Apply(first, queue)!;
        edited.Lines[0].Quantity = 8;
        Assert.True(queue.CountFinished(edited, true));

        var empty = new Dictionary<uint, int>();
        var saved = DalamudConfigJson.Reload(OrderCheckpoint.Capture(edited, empty, empty, empty, false, 8,
            DateTime.UnixEpoch, queue.Prepared));
        Assert.Equal("C", queue.TakeNext()!.Name);
        var restored = saved.LoadOrder(queue)!;
        Assert.True(saved.Matches(restored));
        Assert.Null(queue.Prepared);
        Assert.True(queue.CountFinished(restored, true, saved));
        Assert.False(queue.CountFinished(restored, false, saved));
        var options = new PlannerOptions { CountOwnedTargets = queue.CountFinished(restored, true, saved),
            HqOwned = id => id == Lumber ? 5 : 0 };
        var plan = Planner.Build(restored, new FakeCatalog(), new Dictionary<uint, int> { [Lumber] = 5 }, options);
        Assert.Equal(3, plan[Lumber]!.Remaining);
    }

    [Fact]
    public void Replacing_another_characters_order_restores_the_breakdown_without_changing_the_queue()
    {
        var first = Want("A", Lumber, 3);
        var queue = new OrderQueue { Pending = [Want("B", Lumber, 2), Want("C", Ore, 4)] };
        var combined = QueuePrep.Preview(first, queue, false, Build)!.Apply(first, queue)!;
        var empty = new Dictionary<uint, int>();
        var saved = OrderCheckpoint.Capture(combined, empty, empty, empty, false, 8, DateTime.UnixEpoch, queue.Prepared);
        // Another character splits and edits the shared plan while the owner is away.
        queue.Prepared!.Undo(combined, queue)!.Lines[0].Quantity = 99;
        Assert.Equal("B", queue.TakeNext()!.Name);
        var reload = DalamudConfigJson.Reload(saved);
        var restored = reload.LoadOrder(queue)!;
        Assert.True(reload.Matches(restored));
        Assert.True(queue.Prepared!.Matches(restored));
        Assert.False(queue.CountFinished(restored, true));
        Assert.Equal("C", Assert.Single(queue.Pending).Name);
        Assert.Equal([(3L, 3L), (1L, 2L)], queue.Prepared.Progress((_, hq) => hq ? 4 : 5));
        var back = queue.Prepared.Undo(restored, queue)!;
        Assert.Equal(3, Assert.Single(back.Lines).Quantity);
        Assert.Equal(new[] { "B", "C" }, queue.Pending.Select(o => o.Name));
        back.Lines[0].Quantity++;
        Assert.Equal(3, reload.Prepared!.Originals[0].Lines[0].Quantity);
    }

    [Fact]
    public void A_restarted_timed_goal_credits_previous_slots_for_the_same_character_only()
    {
        var current = Want("A", TimedLog, 2);
        var queue = new OrderQueue { Pending = [Want("B", TimedLog, 3)] };
        var combined = QueuePrep.Preview(current, queue, false, Build)!.Apply(current, queue)!;
        combined.Lines[0].TimedGathered = new() { [123] = 5, [987] = 1 };
        Assert.Equal([(2L, 2L), (3L, 3L)], queue.Prepared!.Progress((_, _) => 3, combined, 123));
        Assert.Equal([(1L, 2L), (0L, 3L)], queue.Prepared.Progress((_, _) => 1, combined, 987));
        Assert.Null(queue.Prepared.Undo(combined, queue));
        var timed = OrderCheckpoint.TimedFor(combined, 123, id => !queue.CountFinished(combined, true) && id == TimedLog);
        Assert.Equal(5, timed[TimedLog]);
    }

    [Fact]
    public void Recovery_cannot_mix_identical_requests_with_different_owners()
    {
        var current = Want("A", Lumber, 3);
        var queue = new OrderQueue { Pending = [Want("B", Lumber, 2)] };
        var combined = QueuePrep.Preview(current, queue, false, Build)!.Apply(current, queue)!;
        var empty = new Dictionary<uint, int>();
        var saved = OrderCheckpoint.Capture(combined, empty, empty, empty, false, 8, DateTime.UnixEpoch);
        Assert.True(saved.Matches(combined));
        Assert.False(saved.Matches(Want(combined.Name, Lumber, 5)));
        combined.Name = "A renamed";
        Assert.True(saved.Matches(combined));
        combined.Lines[0].Quantity++;
        Assert.False(saved.Matches(combined));
    }

    [Fact]
    public void Stale_preview_and_edited_combined_order_cannot_replace_the_queue()
    {
        var current = Want("A", Lumber, 2);
        var queue = new OrderQueue { Pending = [Want("B", Lumber, 3)] };
        var preview = QueuePrep.Preview(current, queue, false, Build)!;
        queue.Pending[0].Lines[0].Quantity++;
        Assert.Null(preview.Apply(current, queue));
        Assert.Null(queue.Prepared);
        var combined = QueuePrep.Preview(current, queue, false, Build)!.Apply(current, queue)!;
        combined.Lines[0].Quantity++;
        Assert.Null(queue.Prepared!.Undo(combined, queue));
        Assert.Empty(queue.Pending);
    }
}
