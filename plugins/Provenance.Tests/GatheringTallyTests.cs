using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Gathering;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Maps;
using Provenance.Core.Logic.Orders;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Run;
using Provenance.Core.Logic.SavedPlaces;
using Provenance.Core.Logic.Timing;
using Provenance.Modules.Orders.Logic;
using Xunit;
using static Provenance.Tests.FakeCatalog;

namespace Provenance.Tests;

public class GatheringTallyTests
{
    private static (Plan Plan, List<GatherTarget> Targets) PlanOrder(Order order, int bags, ulong character = 1, bool countOwned = false, uint item = TimedLog)
    {
        var stock = new Dictionary<uint, int> { [item] = bags };
        var plan = Planner.Build(order, new FakeCatalog(), stock, new PlannerOptions { CountOwnedTargets = countOwned, TimedGatheringCharacter = character });
        return (plan, GatherTargets.Build(plan, id => stock.GetValueOrDefault(id)));
    }

    private static GatherTarget Start(Order order, int bags, ulong character = 1, bool countOwned = false, uint item = TimedLog)
        => PlanOrder(order, bags, character, countOwned, item).Targets.Single(t => t.ItemId == item);

    private static GatheringTally Gather(Order order, int start, int end, ulong character = 1)
    {
        var run = new GatheringTally(order, character, PlanOrder(order, start, character).Targets);
        run.ObserveSlot(TimedLog, _ => start);
        run.ObserveSlot(0, _ => end);
        return run;
    }

    [Fact]
    public void Restarting_after_seven_of_232_keeps_225_to_gather_and_ignores_earlier_stock()
    {
        var order = new Order();
        order.Add(TimedLog, 232);
        Assert.Equal(272u, Start(order, 40).Target);
        Gather(order, 40, 47);
        var restored = JsonSerializer.Deserialize<Order>(JsonSerializer.Serialize(order))!;
        var resumed = Start(restored, 47);
        var line = PlanOrder(restored, 47).Plan[TimedLog]!;
        Assert.Equal(7, line.Covered);
        Assert.Equal(0, line.FromStock);
        Assert.Equal(232, resumed.Remaining);
        Assert.Equal(225, GatherTargets.Left(resumed, _ => 47));
        Gather(restored, 47, 52);
        Assert.Equal(220, GatherTargets.Left(Start(restored, 52), _ => 52));
    }

    [Theory]
    [InlineData(19u, 16u)]
    [InlineData(8u, 17u)]
    [InlineData(16u, 17u)]
    public void Departure_requires_the_node_job_and_then_the_available_sneak_status(uint fromJob, uint requiredJob)
    {
        var prep = new TimedNodePreparation();
        var now = DateTime.UtcNow;
        Assert.Equal(TimedNodeStep.Equip, prep.Next(now, requiredJob, fromJob, false, false, false));
        Assert.Equal(TimedNodeStep.Wait, prep.Next(now.AddSeconds(0.5), requiredJob, fromJob, false, false, false));
        Assert.Equal(TimedNodeStep.Sneak, prep.Next(now.AddSeconds(2), requiredJob, requiredJob, false, false, true));
        Assert.Equal(TimedNodeStep.Ready, prep.Next(now.AddSeconds(2.5), requiredJob, requiredJob, false, false, false));
    }

    [Fact]
    public void Completing_the_order_starts_the_next_batch_fresh_for_that_character_only()
    {
        var order = new Order();
        order.Add(TimedLog, 232);
        var first = Gather(order, 40, 47);
        Assert.Equal(332u, Start(order, 100, character: 2).Target);
        Gather(order, 100, 107, character: 2);
        Assert.True(first.Complete());
        Assert.Equal(504u, Start(order, 272).Target);
        Assert.Equal(332u, Start(order, 107, character: 2).Target);
        var copy = FavouriteOrder.From(order, "Timed nodes", DateTime.UtcNow).ToOrder();
        Assert.Equal(339u, Start(copy, 107, character: 2).Target);
    }

    [Fact]
    public void Counting_existing_stock_and_restarting_ordinary_nodes_keep_their_own_rules()
    {
        var order = new Order();
        order.Add(TimedLog, 232);
        Gather(order, 40, 47);
        Assert.Equal(232u, Start(order, 47, countOwned: true).Target);
        var logs = new Order();
        logs.Add(Log, 232);
        Assert.Equal(272u, Start(logs, 40, item: Log).Target);
        Assert.Equal(279u, Start(logs, 47, item: Log).Target);
        Assert.Null(logs.Lines.Single().TimedGathered);
    }

    [Fact]
    public void Moving_old_stock_out_and_back_while_stopped_does_not_count_it_twice()
    {
        var order = new Order();
        order.Add(TimedLog, 232);
        Gather(order, 40, 40);
        Assert.Equal(242u, Start(order, 10).Target);
        Gather(order, 10, 10);
        Assert.Equal(232, GatherTargets.Left(Start(order, 40), _ => 40));
        Gather(order, 10, 17);
        Assert.Equal(225, GatherTargets.Left(Start(order, 17), _ => 17));
        Assert.Equal(625u, Start(order, 400).Target);
    }

    [Fact]
    public void Moving_stock_while_paused_changes_neither_progress_nor_the_number_of_items_to_discard()
    {
        var order = new Order();
        order.Add(TimedLog, 232);
        var target = Start(order, 40);
        var run = Gather(order, 40, 47);
        Assert.Equal(225, run.Left(target, _ => 40));
        Assert.False(run.ObserveSlot(0, _ => 540));
        Assert.Equal(225, run.Left(target, _ => 540));
        run.ObserveSlot(TimedLog, _ => 540);
        run.ObserveSlot(0, _ => 768); // 225 for the order and three extra
        Assert.Equal(0, run.Left(target, _ => 768));
        Assert.Equal(3, run.ExtraGathered(target));
    }

    /// <summary>An ordinary node's item: <paramref name="owned"/> in the bags at the start, 20 still needed.</summary>
    private static (GatheringTally Run, GatherStock Stock, GatherTarget Target, Dictionary<uint, int> Bags) Ordinary(int owned, Supply supply = Supply.Gather)
    {
        var bags = new Dictionary<uint, int> { [Log] = owned };
        var stock = new GatherStock(id => bags.GetValueOrDefault(id));
        var target = new GatherTarget(Log, supply, 20, (uint)(stock.AtDispatch(Log) + 20));
        var order = new Order();
        order.Add(Log, 20);
        return (new GatheringTally(order, 1, [target]), stock, target, bags);
    }

    private static void Swing(GatheringTally run, Dictionary<uint, int> bags, int amount)
    {
        run.ObserveSlot(Log, id => bags.GetValueOrDefault(id));
        bags[Log] += amount;
        run.ObserveSlot(0, id => bags.GetValueOrDefault(id));
    }

    private static int Discarded(GatheringTally run, GatherStock stock, GatherTarget target, Dictionary<uint, int> bags, int caught = 0)
        => Math.Max(0, bags[Log] - run.Keep(target, stock, bags[Log], caught));

    [Fact]
    public void An_ordinary_nodes_overshoot_is_the_only_thing_thrown_away()
    {
        var (run, stock, target, bags) = Ordinary(owned: 7);
        Swing(run, bags, 12);
        Swing(run, bags, 11);
        Assert.Equal(3, Discarded(run, stock, target, bags));
    }

    [Fact]
    public void A_stack_bought_or_taken_from_a_retainer_during_the_stage_is_never_thrown_away()
    {
        var (run, stock, target, bags) = Ordinary(owned: 7);
        Swing(run, bags, 12);
        bags[Log] += 99; // between two nodes, or while the run was paused
        Assert.Equal(0, Discarded(run, stock, target, bags));
        Swing(run, bags, 11);
        Assert.Equal(3, Discarded(run, stock, target, bags)); // the run's own overshoot, not the 20 the order needs
    }

    [Fact]
    public void Nothing_is_thrown_away_without_a_tally_of_what_the_run_brought_in()
    {
        var (run, stock, target, bags) = Ordinary(owned: 7);
        bags[Log] += 99;
        Assert.Equal(0, Discarded(run, stock, target, bags));
    }

    [Fact]
    public void A_slot_let_go_of_while_the_bags_cannot_be_read_counts_nothing()
    {
        var (run, stock, target, bags) = Ordinary(owned: 7);
        run.ObserveSlot(Log, _ => 0);
        run.ForgetSlot();
        bags[Log] += 99;
        run.ObserveSlot(null, id => bags.GetValueOrDefault(id));
        run.ObserveSlot(0, id => bags.GetValueOrDefault(id));
        Assert.Equal(0, Discarded(run, stock, target, bags));
    }

    [Fact]
    public void Materials_crafted_between_windows_leave_the_run_only_its_own_overshoot_to_throw_away()
    {
        var recipe = new FakeCatalog().RecipesFor(Lumber).Single(); // three logs
        var (run, stock, target, bags) = Ordinary(owned: 0);
        Swing(run, bags, 24);
        stock.Crafted(recipe, [target]);
        bags[Log] -= 3;
        Assert.Equal(4, Discarded(run, stock, target, bags));
        bags[Log] += 99;
        Assert.Equal(4, Discarded(run, stock, target, bags));
    }

    [Fact]
    public void Fish_over_the_amount_go_only_as_far_as_the_fisher_caught_them()
    {
        var (run, stock, target, bags) = Ordinary(owned: 5, Supply.Fish);
        bags[Log] += 22;
        Assert.Equal(2, Discarded(run, stock, target, bags, caught: 22));
        bags[Log] += 99;
        Assert.Equal(2, Discarded(run, stock, target, bags, caught: 22));
        Assert.Equal(0, Discarded(run, stock, target, bags, caught: 15));
    }

    [Fact]
    public void The_second_swing_can_choose_another_wanted_item_at_the_same_node()
    {
        var order = new Order();
        order.Add(TimedLog, 1);
        order.Add(Log, 1);
        var targets = new[] { new GatherTarget(TimedLog, Supply.GatherTimed, 1, 1), new GatherTarget(Log, Supply.GatherTimed, 1, 1) };
        var run = new GatheringTally(order, 1, targets);
        var bags = new Dictionary<uint, int>();
        int Count(uint id) => bags.GetValueOrDefault(id);
        run.ObserveSlot(TimedLog, Count);
        bags[TimedLog] = 1;
        run.ObserveSlot(null, Count);
        Assert.Equal(Log, targets.First(t => run.Left(t, Count) > 0).ItemId);
        run.ObserveSlot(Log, Count);
        bags[Log] = 1;
        run.ObserveSlot(0, Count);
        Assert.All(targets, t => Assert.Equal(0, run.Left(t, Count)));
    }

    [Fact]
    public void Cleanup_waits_for_each_discard_and_leaves_stock_moved_during_a_split_alone()
    {
        var budget = new SurplusDiscard(103, 100);
        Assert.Equal(3, budget.Remaining(103));
        Assert.Null(budget.Remaining(203));
        budget.Sent(2);
        Assert.True(budget.AwaitingDiscard);
        Assert.Equal(3, budget.Remaining(103));
        Assert.True(budget.AwaitingDiscard);
        Assert.Equal(1, budget.Remaining(101));
        Assert.False(budget.AwaitingDiscard);
        budget.Sent(1);
        Assert.Equal(0, budget.Remaining(100));
        Assert.Equal(3, budget.Discarded);
    }

    [Fact]
    public void Travel_ahead_starts_only_inside_the_configured_lead()
    {
        var lead = TimeSpan.FromMinutes(2);
        Assert.False(TimedNodePreparation.WithinLead(TimeSpan.FromMinutes(21), lead));
        Assert.True(TimedNodePreparation.WithinLead(lead, lead));
        Assert.True(TimedNodePreparation.WithinLead(TimeSpan.FromSeconds(15), lead));
        Assert.False(TimedNodePreparation.WithinLead(TimeSpan.Zero, lead));
    }

    [Fact]
    public void A_depleted_rare_node_waits_for_its_next_spawn_and_another_open_node_is_available()
    {
        var windows = new TimedNodeWindows();
        var mask = Eorzea.Window(2300, 200) | Eorzea.Window(1100, 200);
        var opened = DateTimeOffset.UnixEpoch.AddSeconds(23.5 * Eorzea.RealSecondsPerHour);
        var next = DateTimeOffset.UnixEpoch.AddSeconds(35 * Eorzea.RealSecondsPerHour);
        windows.Harvested(2, 10, mask, opened);
        Assert.Equal(next - opened, windows.Wait(2, 10, mask, opened));
        Assert.Equal(TimeSpan.Zero, windows.Wait(2, 11, mask, opened));
        Assert.Equal(TimeSpan.Zero, windows.Wait(3, 10, mask, opened));
        Assert.Equal(TimeSpan.Zero, windows.Wait(2, 10, mask, next));
        windows.Harvested(2, 10, mask, next);
        windows.SetCharacter(2, 10);
        Assert.Equal(TimeSpan.Zero, windows.Wait(2, 10, mask, next));
    }

    [Fact]
    public void Two_empty_sweeps_leave_only_the_other_site_available_until_the_next_opening()
    {
        var windows = new TimedNodeWindows();
        var mask = Eorzea.Window(0, 200);
        var now = DateTimeOffset.UnixEpoch;
        var site = new GatherPoint(1, 10, 2, 16, 1, true, mask, 0, 0, false, true);
        GatheringSpot[] spots = [new(1, Vector3.Zero), new(2, Vector3.One)];
        var confirmation = now.AddSeconds(30);
        foreach (var time in new[] { now, confirmation })
        {
            Assert.Equal(spots, windows.Remaining(site, spots, null, time));
            foreach (var spot in spots) Assert.True(windows.ObserveEmpty(site, spot, time, reached: true, nodeVisible: false));
            Assert.Empty(windows.Remaining(site, spots, null, time));
            windows.RetryAfterSweep(2, 10, mask, time);
        }
        var next = now.AddMinutes(70);
        Assert.Equal(next - confirmation, windows.Wait(2, 10, mask, confirmation));
        Assert.Equal(TimeSpan.Zero, windows.Wait(2, 11, mask, confirmation));
        Assert.Equal(TimeSpan.Zero, windows.Wait(2, 10, mask, next));
    }

    [Fact]
    public void Failed_approaches_and_a_closed_window_cannot_complete_an_empty_sweep()
    {
        var windows = new TimedNodeWindows();
        var now = DateTimeOffset.UnixEpoch;
        var site = new GatherPoint(1, 10, 2, 16, 1, true, Eorzea.Window(0, 100), 0, 0, false, true);
        var first = new GatheringSpot(1, Vector3.Zero);
        // One point row can have recorded spawns above each other.
        var second = new GatheringSpot(1, new Vector3(0, 40, 0));
        Assert.True(windows.ObserveEmpty(site, first, now, reached: true, nodeVisible: false));
        Assert.False(windows.ObserveEmpty(site, second, now, reached: false, nodeVisible: false));
        Assert.False(windows.ObserveEmpty(site, second, now, reached: true, nodeVisible: true));
        Assert.False(windows.WasEmpty(site, second, now));
        Assert.False(windows.WasEmpty(site with { TerritoryId = 3 }, first, now));
        Assert.False(windows.ObserveEmpty(site, second, now.AddMinutes(4), reached: true, nodeVisible: false));
        var reopened = now.AddMinutes(70);
        Assert.False(windows.WasEmpty(site, first, reopened));
        Assert.True(windows.ObserveEmpty(site, second, reopened, reached: true, nodeVisible: false));
        Assert.False(windows.WasEmpty(site, first, reopened));
    }

    [Fact]
    public void Interrupted_node_can_be_approached_after_its_skip_expires_in_the_same_window()
    {
        var windows = new TimedNodeWindows();
        var now = DateTimeOffset.UnixEpoch;
        var site = new GatherPoint(1, 10, 2, 16, 1, true, Eorzea.Window(0, 100), 0, 0, false, true);
        var spot = new GatheringSpot(1, Vector3.Zero);
        var until = now.AddSeconds(20);
        Assert.Equal(SpotArrival.WaitForNode, windows.Arrival(site, spot, now, true, 2f, until));
        Assert.False(windows.WasEmpty(site, spot, now));
        Assert.Null(windows.DeferFailedSweep(site, now));
        Assert.Equal([spot], windows.Remaining(site, [spot], null, now));
        Assert.Equal(SpotArrival.Approach, windows.Arrival(site, spot, until, true, 2f, until));
        Assert.Null(windows.DeferFailedSweep(site, until));
        Assert.Equal(TimeSpan.Zero, windows.Wait(2, 10, site.Mask, until));
    }

    [Fact]
    public void Failed_spot_leaves_a_reachable_live_spawn_in_the_same_sweep()
    {
        var windows = new TimedNodeWindows();
        var now = DateTimeOffset.UnixEpoch;
        var site = new GatherPoint(1, 10, 2, 16, 1, true, Eorzea.Window(0, 100), 0, 0, false, true);
        var cliff = new GatheringSpot(1, Vector3.Zero);
        var bank = new GatheringSpot(1, new Vector3(0, 40, 0));
        GatheringSpot[] spots = [cliff, bank];
        windows.FailedApproach(site, cliff, now, "Could not reach the cliff.");
        Assert.Equal([bank], windows.Remaining(site, spots, null, now));
        Assert.False(windows.WasEmpty(site, cliff, now));
        Assert.Equal(SpotArrival.Approach, windows.Arrival(site, bank, now, true, 1f, null));
        Assert.Equal(TimeSpan.Zero, windows.Wait(2, 10, site.Mask, now));
        Assert.True(windows.ObserveEmpty(site, bank, now, true, false));
        Assert.Empty(windows.Remaining(site, spots, null, now));
        Assert.False(windows.RetryAfterSweep(2, 10, site.Mask, now));
        Assert.Equal(TimeSpan.Zero, windows.Wait(2, 10, site.Mask, now));
        Assert.Equal("Could not reach the cliff.", windows.DeferFailedSweep(site, now));
        Assert.Equal(spots, windows.Remaining(site, spots, null, now.AddMinutes(70)));
    }

    [Theory]
    [InlineData(4190000)]
    [InlineData(4180137)]
    [InlineData(4199999)]
    public void A_failed_approach_before_opening_is_not_sent_again_on_the_next_frame(int milliseconds)
    {
        var windows = new TimedNodeWindows();
        var now = DateTimeOffset.UnixEpoch.AddMilliseconds(milliseconds);
        var site = new GatherPoint(1, 10, 2, 16, 1, true, 1, 0, 0, false, true);
        var spot = new GatheringSpot(1, Vector3.Zero);
        var other = new GatheringSpot(2, Vector3.UnitX);
        Assert.Equal(spot, Assert.Single(windows.Remaining(site, [spot], null, now)));
        windows.FailedApproach(site, spot, now, "Could not reach this point.");
        Assert.Empty(windows.Remaining(site, [spot], null, now));
        Assert.Equal(other, Assert.Single(windows.Remaining(site, [spot, other], null, now.AddMilliseconds(10))));
        Assert.Empty(windows.Remaining(site, [spot], null, now.AddSeconds(20)));
        Assert.Equal((true, "Could not reach this point."), windows.FinishSweep(site, now.AddMilliseconds(10)));
        Assert.Equal(DateTimeOffset.UnixEpoch.AddSeconds(4375), windows.DeferredUntil(2, 10, 1));
        Assert.Equal(spot, Assert.Single(windows.Remaining(site, [spot], null, now.AddMinutes(70))));
    }

    [Fact]
    public void An_exhausted_failed_sweep_stays_closed_after_the_group_cooldown_expires()
    {
        var windows = new TimedNodeWindows();
        var now = DateTimeOffset.UnixEpoch;
        var site = new GatherPoint(1, 10, 2, 16, 1, true, Eorzea.Window(0, 400), 0, 0, false, true);
        var spot = new GatheringSpot(1, Vector3.Zero);
        windows.FailedApproach(site, spot, now, "Could not reach the spawn.");
        Assert.Empty(windows.Remaining(site, [spot], null, now));
        Assert.Equal("Could not reach the spawn.", windows.DeferFailedSweep(site, now));
        Assert.False(windows.WasEmpty(site, spot, now));
        var afterCooldown = now.AddMinutes(10);
        Assert.True(windows.Wait(2, 10, site.Mask, afterCooldown) > TimeSpan.Zero);
        var next = now.AddMinutes(70);
        Assert.Equal(TimeSpan.Zero, windows.Wait(2, 10, site.Mask, next));
        Assert.Equal([spot], windows.Remaining(site, [spot], null, next));
    }

    [Fact]
    public void Restarting_a_two_line_order_retains_credit_for_the_finished_line()
    {
        var order = new Order();
        order.Add(TimedLog, 232);
        order.Add(Log, 4);
        Gather(order, 40, 272);
        var restored = JsonSerializer.Deserialize<Order>(JsonSerializer.Serialize(order))!;
        var (_, targets) = PlanOrder(restored, 272);
        Assert.Equal(0, GatherTargets.Left(targets.Single(t => t.ItemId == TimedLog), _ => 272));
        Assert.Equal(4, GatherTargets.Left(targets.Single(t => t.ItemId == Log), _ => 0));
    }

    [Fact]
    public void An_empty_sweep_yields_temporarily_without_consuming_the_window()
    {
        var windows = new TimedNodeWindows();
        var now = DateTimeOffset.UnixEpoch;
        var mask = Eorzea.Window(0, 200);
        windows.RetryAfterSweep(2, 10, mask, now);
        Assert.Equal(TimeSpan.FromSeconds(30), windows.Wait(2, 10, mask, now));
        Assert.Equal(TimeSpan.Zero, windows.Wait(2, 11, mask, now));
        Assert.Equal(TimeSpan.Zero, windows.Wait(2, 10, mask, now.AddSeconds(30)));
        windows.Harvested(2, 10, Eorzea.AllHours, now);
        Assert.Equal(TimeSpan.Zero, windows.Wait(2, 10, Eorzea.AllHours, now));
    }

    [Fact]
    public void Increasing_the_order_during_a_run_preserves_the_credit_when_its_original_target_finishes()
    {
        var order = new Order();
        order.Add(TimedLog, 10);
        var run = Gather(order, 40, 50);
        order.Lines[0].Quantity = 20;
        Assert.False(run.Complete());
        Assert.Equal(10, PlanOrder(order, 50).Plan[TimedLog]!.Remaining);
    }

    [Fact]
    public void Shared_timed_ingredients_resume_and_must_be_present_for_the_recipe()
    {
        var order = new Order();
        order.Add(TimedLog, 2);
        order.Add(RareLumber, 3);
        Gather(order, 40, 47);
        var material = PlanOrder(order, 47).Plan[TimedLog]!;
        Assert.Equal(4, material.Remaining);
        Assert.Equal(5, material.FromStock);
        var run = new GatheringTally(order, 1, new[] { Start(order, 47) });
        Assert.Equal(9, run.Left(Start(order, 47), _ => 0));
        Assert.Equal(9, PlanOrder(order, 0).Plan[TimedLog]!.Remaining);
        var materialOnly = new Order();
        materialOnly.Add(RareLumber, 3);
        Assert.Equal(2, PlanOrder(materialOnly, 7).Plan[TimedLog]!.Remaining);
    }

    [Fact]
    public void Completed_timed_line_can_finish_after_a_stop_and_records_only_this_runs_work()
    {
        var order = new Order();
        order.Add(TimedLog, 232);
        Gather(order, 40, 262);
        var tenLeft = Start(order, 262);
        Assert.Equal(10, tenLeft.Remaining - tenLeft.PreviouslyGathered);
        var lastRun = Gather(order, 262, 272);
        Assert.False(lastRun.ObserveSlot(0, _ => 275));
        var completed = Start(order, 272);
        Assert.Equal(0, GatherTargets.Left(completed, _ => 272));
        Assert.Equal(232, completed.PreviouslyGathered);
        Assert.Null(StartRules.NothingToDo(PlanOrder(order, 272).Plan, gather: false, craft: false));
    }

    [Theory]
    [InlineData(21, true, false, false)]
    [InlineData(1, false, false, false)]
    [InlineData(1, true, true, false)]
    [InlineData(1, true, false, true)]
    public void A_closed_node_only_needs_preparation_when_departing(int minutes, bool travelAhead, bool near, bool depart)
        => Assert.Equal(depart, TimedNodePreparation.ShouldSetOut(TimeSpan.FromMinutes(minutes), TimeSpan.FromMinutes(2), travelAhead, near));

    [Theory]
    [InlineData(false, GatherMode.Wait)]
    [InlineData(true, GatherMode.CraftMeanwhile)]
    public void Unsafe_wait_travels_through_successive_ticks_and_hands_back_at_the_lead(bool recipeReady, GatherMode mode)
    {
        var wait = new GatheringWait();
        var now = DateTimeOffset.UnixEpoch;
        var lead = TimeSpan.FromMinutes(2);
        // LandWait still reports this opening even when the advance trip has excluded its destination.
        GatherDecision Schedule(int seconds) => Interleave.Decide(
            [new ScheduledTarget(123, Supply.GatherTimed, 1, 0, TimeSpan.FromSeconds(seconds))], now, lead, recipeReady);
        Assert.Equal(mode, Schedule(400).Mode);
        Assert.Equal(WaitAction.LocalCrystal, wait.Next(Schedule(400), false, false, now, lead, hosted: false));
        var local = new SavedPlace { Territory = 20, Zone = "Local aetheryte" };
        Assert.Same(local, GatheringWait.Destination(WaitAction.LocalCrystal, false, () => null, () => local, () => null).Place);
        Assert.Equal(WaitAction.ContinueTrip, wait.Next(Schedule(399), false, true, now.AddSeconds(1), lead, hosted: false));
        Assert.Equal(WaitAction.ContinueTrip, wait.Next(Schedule(121), false, true, now.AddSeconds(279), lead, hosted: false));
        Assert.Equal(WaitAction.Gather, wait.Next(Schedule(120), false, true, now.AddSeconds(280), lead, hosted: false));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Wait_just_over_the_lead_stands_with_a_reason(bool recipeReady)
    {
        var wait = new GatheringWait();
        var now = DateTimeOffset.UnixEpoch;
        var lead = TimeSpan.FromMinutes(2);
        var decision = Interleave.Decide([new(123, Supply.GatherTimed, 1, 0, lead.Add(TimeSpan.FromSeconds(20)))],
            now, lead, recipeReady);
        Assert.Equal(WaitAction.Stand, wait.Next(decision, false, false, now, lead, hosted: false));
        Assert.Contains("too short", wait.Status);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(10)]
    public void Trip_choices_use_the_time_left_before_departure(int leadMinutes)
    {
        var wait = new GatheringWait();
        var now = DateTimeOffset.UnixEpoch;
        var lead = TimeSpan.FromMinutes(leadMinutes);
        WaitAction WithSecondsLeft(int seconds) => wait.Next(new(GatherMode.Wait, lead.Add(TimeSpan.FromSeconds(seconds))),
            false, false, now, lead, hosted: false);
        Assert.Equal(WaitAction.Stand, WithSecondsLeft(239));
        Assert.Equal(WaitAction.LocalCrystal, WithSecondsLeft(240));
        Assert.Equal(WaitAction.LocalCrystal, WithSecondsLeft(599));
        Assert.Equal(WaitAction.ChoosePlace, WithSecondsLeft(600));
    }

    [Fact]
    public void Hosted_wait_stays_with_the_expedition()
    {
        var wait = new GatheringWait();
        var now = DateTimeOffset.UnixEpoch;
        var lead = TimeSpan.FromMinutes(2);
        var decision = Interleave.Decide([new(123, Supply.GatherTimed, 1, 0, TimeSpan.FromMinutes(20))], now, lead, false);
        Assert.Equal(GatherMode.Wait, decision.Mode);
        Assert.Equal(WaitAction.Stand, wait.Next(decision, false, false, now, lead, hosted: true));
    }

    [Fact]
    public void The_first_synthesis_waits_for_a_known_safe_place_even_if_an_earlier_check_passed()
    {
        var yard = new SavedPlace { Id = 1, CraftHere = true };
        var place = LogCraftPlace.ForBatch(true, [yard], () => yard)!;
        var now = DateTime.UnixEpoch;
        Assert.Equal(CraftPlaceAction.Wait, place.Check(null, now, starting: true));
        Assert.Equal(CraftPlaceAction.Craft, place.Check(true, now.AddSeconds(1), starting: true));
        Assert.Equal(CraftPlaceAction.Wait, place.Check(null, now.AddSeconds(2), starting: true));
        Assert.Equal(CraftPlaceAction.Hold, place.Check(null, now.AddSeconds(12), starting: true));
        place.Reset();
        Assert.Equal(CraftPlaceAction.Wait, place.Check(null, now.AddSeconds(13)));
        Assert.Equal(CraftPlaceAction.Craft, place.Check(true, now.AddSeconds(14)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Back_to_back_syntheses_cannot_renew_an_unresolved_floor_check(bool searching)
    {
        var yard = new SavedPlace { Id = 1, CraftHere = true };
        var place = LogCraftPlace.ForBatch(true, [yard], () => yard)!;
        var now = DateTime.UnixEpoch;
        Assert.Equal(CraftPlaceAction.Craft, place.Check(true, now));
        for (var i = 0; i < 10; i += 2)
        {
            Assert.Equal(CraftPlaceAction.Craft, place.Check(null, now.AddSeconds(i), searching ? now.AddSeconds(i + 10) : null));
            place.SkipReading(); // synthesis in progress
        }
        Assert.Equal(CraftPlaceAction.Hold, place.Check(null, now.AddSeconds(10), searching ? now.AddSeconds(20) : null));
        Assert.Contains("Couldn't check", place.HoldReason(false, false, null));
    }

    [Fact]
    public void Missing_ward_identity_is_unknown_but_a_different_ward_is_a_miss()
    {
        var yard = new SavedPlace { Id = 1, CraftHere = true, Ward = 3 };
        var place = LogCraftPlace.ForBatch(true, [yard], () => yard)!;
        var now = DateTime.UnixEpoch;
        Assert.Equal(CraftPlaceAction.Wait, place.Check(YardSpot.InWard(yard.Ward, null), now));
        Assert.Equal(CraftPlaceAction.Wait, place.Check(YardSpot.InWard(yard.Ward, new(340, -1, 1)), now.AddSeconds(1)));
        Assert.True(YardSpot.InWard(yard.Ward, new(340, 3, 1)));
        Assert.Equal(CraftPlaceAction.Hold, place.Check(YardSpot.InWard(yard.Ward, null), now.AddSeconds(10)));
        Assert.Equal(CraftPlaceAction.Hold, place.Check(YardSpot.InWard(yard.Ward, new(340, 4, 1)), now.AddSeconds(11)));
        Assert.Contains("left", place.HoldReason(false, false, null));
    }

    [Fact]
    public void An_unavailable_yard_can_recover_but_cannot_extend_a_pending_search()
    {
        var yard = new SavedPlace { Id = 1, CraftHere = true };
        var place = LogCraftPlace.ForBatch(true, [yard], () => yard)!;
        var now = DateTime.UnixEpoch;
        var unavailable = new NavAnswer<Vector3?>(NavStatus.WardUnavailable, null);
        var here = new NavAnswer<Vector3?>(NavStatus.Ready, Vector3.Zero);
        bool? At(NavAnswer<Vector3?> answer) => YardSpot.At(answer, Vector3.Zero);
        Assert.Equal(CraftPlaceAction.Wait, place.Check(At(unavailable), now));
        Assert.Equal(CraftPlaceAction.Craft, place.Check(At(here), now.AddSeconds(1)));
        Assert.Equal(CraftPlaceAction.Craft, place.Check(At(unavailable), now.AddSeconds(2)));
        Assert.Equal(CraftPlaceAction.Craft, place.Check(At(here), now.AddSeconds(3)));
        Assert.Equal(CraftPlaceAction.Craft, place.Check(null, now.AddSeconds(4), now.AddSeconds(8)));
        Assert.Equal(CraftPlaceAction.Wait, place.Check(At(unavailable), now.AddSeconds(7)));
        Assert.Equal(CraftPlaceAction.Hold, place.Check(At(unavailable), now.AddSeconds(8)));
        Assert.Contains("Couldn't check", place.HoldReason(false, false, null));
        Assert.False(At(new(NavStatus.Ready, null)));
    }

    [Fact]
    public void A_loading_map_has_ten_seconds_even_without_a_search_deadline()
    {
        var yard = new SavedPlace { Id = 1, CraftHere = true };
        var place = LogCraftPlace.ForBatch(true, [yard], () => yard)!;
        var now = DateTime.UnixEpoch;
        for (var i = 0; i < 10; i++)
            Assert.Equal(CraftPlaceAction.Wait, place.Check(null, now.AddSeconds(i)));
        Assert.Equal(CraftPlaceAction.Hold, place.Check(null, now.AddSeconds(10)));
        Assert.Contains("Couldn't check", place.HoldReason(false, false, null));
    }

    [Fact]
    public void A_running_yard_search_has_its_own_deadline_but_restarts_cannot_extend_it()
    {
        var yard = new SavedPlace { Id = 1, CraftHere = true };
        var place = LogCraftPlace.ForBatch(true, [yard], () => yard)!;
        var now = DateTime.UnixEpoch;
        Assert.Equal(CraftPlaceAction.Wait, place.Check(null, now));
        for (var i = 0; i < 10; i++)
            Assert.Equal(CraftPlaceAction.Wait, place.Check(null, now.AddSeconds(i), now.AddSeconds(10)));
        Assert.Equal(CraftPlaceAction.Hold, place.Check(null, now.AddSeconds(10), now.AddSeconds(18)));
        Assert.Contains("house", place.HoldReason(false, false, null));
        Assert.Contains("house", place.HoldReason(false, false, null, arrived: true));
        Assert.Contains("open floor", place.HoldReason(false, true, null));
        Assert.Contains("open floor", place.HoldReason(false, true, YardSpot.CouldNotCheck, arrived: true));
        Assert.Equal("Route failed", place.HoldReason(false, false, "Route failed"));
        place.SkipReading();
        Assert.Equal(CraftPlaceAction.Hold, place.Check(null, now.AddSeconds(10), now.AddSeconds(10)));
        Assert.Equal(CraftPlaceAction.Craft, place.Check(true, now.AddSeconds(11)));
    }

    [Fact]
    public void Only_a_blocked_pin_or_a_missed_arrival_recommends_moving_the_pin()
    {
        var yard = new SavedPlace { Id = 1, CraftHere = true };
        var place = LogCraftPlace.ForBatch(true, [yard], () => yard)!;
        Assert.Equal(CraftPlaceAction.Hold, place.Check(false, DateTime.UnixEpoch));
        Assert.Contains("left", place.HoldReason(false, false, null));
        Assert.Contains("open floor", place.HoldReason(false, false, null, arrived: true));
        Assert.Equal("Route failed", place.HoldReason(false, false, "Route failed", arrived: true));
        Assert.Contains("open floor", place.HoldReason(false, true, null));
        Assert.Contains("no longer", place.HoldReason(true, false, null));
        Assert.Contains("Route failed", place.HoldReason(false, false, "Route failed"));
    }

    [Fact]
    public void Isolated_unknown_frames_and_resume_start_a_fresh_floor_check()
    {
        var yard = new SavedPlace { Id = 1, CraftHere = true };
        var place = LogCraftPlace.ForBatch(true, [yard], () => yard)!;
        var now = DateTime.UnixEpoch;
        Assert.Equal(CraftPlaceAction.Wait, place.Check(null, now));
        Assert.Equal(CraftPlaceAction.Craft, place.Check(true, now.AddSeconds(1)));
        Assert.Equal(CraftPlaceAction.Craft, place.Check(null, now.AddSeconds(20)));
        place.SkipReading();
        Assert.Equal(CraftPlaceAction.Craft, place.Check(null, now.AddSeconds(20)));
        Assert.Equal(CraftPlaceAction.Craft, place.Check(null, now.AddSeconds(22)));
        var resumed = LogCraftPlace.ForBatch(true, [yard], () => yard, place)!;
        Assert.Equal(CraftPlaceAction.Wait, resumed.Check(null, now.AddSeconds(23)));
        Assert.Equal(CraftPlaceAction.Wait, resumed.Check(null, now.AddSeconds(32)));
        Assert.Equal(CraftPlaceAction.Hold, resumed.Check(null, now.AddSeconds(33)));
    }

    [Fact]
    public void Transient_frames_between_known_readings_never_hold_but_a_definite_miss_does()
    {
        var yard = new SavedPlace { Id = 1, CraftHere = true };
        var place = LogCraftPlace.ForBatch(true, [yard], () => yard)!;
        var now = DateTime.UtcNow;
        Assert.Equal(CraftPlaceAction.Craft, place.Check(true, now));
        Assert.Equal(CraftPlaceAction.Craft, place.Check(null, now));
        Assert.Equal(CraftPlaceAction.Craft, place.Check(true, now.AddSeconds(1)));
        Assert.Equal(CraftPlaceAction.Craft, place.Check(null, now.AddSeconds(4)));
        Assert.Equal(CraftPlaceAction.Wait, place.Check(null, now.AddSeconds(7)));
        Assert.Equal(CraftPlaceAction.Craft, place.Check(true, now.AddSeconds(8)));
        Assert.Equal(CraftPlaceAction.Craft, place.Check(null, now.AddSeconds(9)));
        Assert.Equal(CraftPlaceAction.Hold, place.Check(false, now.AddSeconds(9)));
    }

    [Fact]
    public void Only_the_crafting_log_with_a_crafting_place_pins_a_destination()
    {
        var house = new SavedPlace { Id = 2, Kind = PlaceKind.House, CraftHere = true, HasPoint = true, X = 30 };
        var inn = new SavedPlace { Id = 3, Kind = PlaceKind.InnRoom, AfterRun = true };
        Assert.Null(LogCraftPlace.ForBatch(false, [house], () => throw new InvalidOperationException()));
        Assert.Null(LogCraftPlace.ForBatch(true, [inn], () => throw new InvalidOperationException()));
        var unavailable = LogCraftPlace.ForBatch(true, [house], () => null);
        Assert.NotNull(unavailable);
        Assert.Null(unavailable.Current([house]));

        var required = LogCraftPlace.ForBatch(true, [house, inn], () => house);
        Assert.NotNull(required);
        Assert.Same(house, required.Current([house, inn]));
        inn.CraftHere = true;
        Assert.Null(required.Current([inn]));
        house.CraftHere = false;
        Assert.Null(required.Current([house, inn]));
        house.CraftHere = true;
        house.X += 20;
        Assert.Null(required.Current([house, inn]));
    }

    [Fact]
    public void Resuming_a_log_batch_never_drops_its_place_requirement_or_accepts_the_floor_below()
    {
        var house = new SavedPlace { Id = 2, Kind = PlaceKind.House, CraftHere = true, HasPoint = true, Y = 6, Radius = 1 };
        var batch = LogCraftPlace.ForBatch(true, [house], () => house);
        Assert.False(house.OnSavedFloor(0));
        Assert.True(house.OnSavedFloor(6));
        house.CraftHere = false;
        var resumed = LogCraftPlace.ForBatch(true, [house], () => null, batch);
        Assert.NotNull(resumed);
        Assert.Null(resumed.Current([house]));
        var newPlace = new SavedPlace { Id = 3, CraftHere = true };
        var corrected = LogCraftPlace.ForBatch(true, [newPlace], () => newPlace, resumed);
        Assert.Same(newPlace, corrected!.Current([newPlace]));
        Assert.Null(LogCraftPlace.ForBatch(true, [house], () => null));
    }

    [Fact]
    public void Only_a_direct_single_recipe_without_a_pin_uses_single_production()
    {
        Assert.True(LogCraftPlace.UseSingle(batchRequested: false, null));
        Assert.False(LogCraftPlace.UseSingle(batchRequested: true, null));
        var place = new SavedPlace { Id = 1, CraftHere = true };
        Assert.False(LogCraftPlace.UseSingle(batchRequested: false, LogCraftPlace.ForBatch(true, [place], () => place)));
    }

    [Fact]
    public void The_logbook_only_leaves_for_the_saved_place_when_the_round_trip_fits()
    {
        var lead = TimeSpan.FromMinutes(2);
        var wait = new GatheringWait();
        WaitAction Plan(int minutes, bool hosted = true, double? requiredTripSeconds = null, bool busy = false)
            => wait.Next(new(GatherMode.CraftMeanwhile, TimeSpan.FromMinutes(minutes)), busy, false,
                DateTimeOffset.UnixEpoch, lead, hosted, requiredTripSeconds is { } s ? new(TimeSpan.FromSeconds(s), TimeSpan.FromSeconds(s)) : null);

        foreach (var hosted in new[] { false, true })
        {
            Assert.Equal(WaitAction.Stand, Plan(5, hosted));
            Assert.Equal(WaitAction.LocalCrystal, Plan(9, hosted));
            Assert.Equal(WaitAction.ChoosePlace, Plan(12, hosted));
        }
        Assert.Equal(WaitAction.Stand, Plan(5, requiredTripSeconds: 30));
        Assert.Equal(WaitAction.Stand, Plan(9, requiredTripSeconds: 30));
        Assert.Equal(WaitAction.ChoosePlace, Plan(12, requiredTripSeconds: 30));
        Assert.Equal(WaitAction.Stand, Plan(12, requiredTripSeconds: 310));
        Assert.Equal(WaitAction.Gather, Plan(12, requiredTripSeconds: 30, busy: true));
    }

    [Fact]
    public void A_pending_yard_check_never_substitutes_a_crystal_for_the_required_place()
    {
        var yard = new SavedPlace { Id = 1, CraftHere = true };
        var crystal = new SavedPlace { Id = 2 };
        SavedPlace? Destination(bool alreadyThere) => GatheringWait.Destination(WaitAction.ChoosePlace, alreadyThere,
            () => null, () => crystal, () => crystal, requiredPlace: yard).Place;
        Assert.Same(yard, Destination(false));
        Assert.Null(Destination(true));
    }

    [Fact]
    public void Already_at_the_pin_requires_two_minutes_to_craft_before_returning()
    {
        var wait = new GatheringWait();
        var now = DateTimeOffset.UnixEpoch;
        var lead = TimeSpan.FromMinutes(2);
        var decision = new GatherDecision(GatherMode.CraftMeanwhile, TimeSpan.FromMinutes(5));
        var trip = new LogWindowTrip(TimeSpan.Zero, TimeSpan.FromMinutes(1));
        Assert.Equal(WaitAction.Stand, wait.Next(decision, false, false, now, lead, true, trip));
        Assert.Contains("get to the saved crafting place and back", wait.Status);
        Assert.Equal(WaitAction.Stand, wait.Next(decision, false, false, now, lead, true,
            trip with { Return = TimeSpan.FromMinutes(3) }, atPlace: true));
        Assert.Contains("craft before heading back", wait.Status);
        Assert.DoesNotContain("get to the saved crafting place", wait.Status);
        Assert.Equal(WaitAction.ChoosePlace, wait.Next(decision, false, false, now, lead, true, trip, atPlace: true));
        Assert.Equal(WaitAction.Stand, new GatheringWait().Next(decision, false, false, now, lead, true,
            trip with { Return = TimeSpan.FromSeconds(179) }, atPlace: true));
        Assert.True(wait.ReturnDue(now.AddMinutes(2), lead));
    }

    [Fact]
    public void The_logbook_keeps_time_for_the_return_after_arrival_and_while_handing_back_to_gathering()
    {
        var wait = new GatheringWait();
        var now = DateTimeOffset.UnixEpoch;
        var lead = TimeSpan.FromMinutes(2);
        var opens = TimeSpan.FromMinutes(12);
        var window = new GatherDecision(GatherMode.CraftMeanwhile, opens);
        Assert.Equal(WaitAction.Stand, wait.Next(window, false, false, now, lead, true, new(TimeSpan.FromMinutes(1), null)));
        Assert.Equal(lead, wait.Lead(now, lead));
        Assert.Equal(WaitAction.Stand, wait.Next(window, false, false, now, lead, true, new(TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(9))));
        Assert.Equal(WaitAction.ChoosePlace, wait.Next(window, false, false, now, lead, true, new(TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(3))));
        wait.Reset(); // Reached the house and started crafting.
        var departure = now.AddMinutes(7);
        Assert.False(wait.ReturnDue(departure.AddSeconds(-1), lead));
        Assert.True(wait.ReturnDue(departure, lead));
        var left = TimeSpan.FromMinutes(5);
        var decision = Interleave.Decide([new(123, Supply.GatherTimed, 1, 0, left)], departure, wait.Lead(departure, lead), true);
        Assert.True(decision.YieldCrafting(3, true, false, false, true));
        Assert.Equal(WaitAction.Gather, wait.Next(decision, false, false, departure, lead, true));
        Assert.True(TimedNodePreparation.ShouldSetOut(left, wait.Lead(departure, lead), true, false));
        Assert.Equal(lead, wait.Lead(now + opens, lead));
    }

    [Fact]
    public void The_logbook_does_not_leave_a_timed_node_if_early_travel_is_off()
    {
        var lead = TimeSpan.FromMinutes(2);
        var wait = new GatheringWait();
        var decision = new GatherDecision(GatherMode.CraftMeanwhile, TimeSpan.FromMinutes(12));
        var trip = new LogWindowTrip(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30), TravelAhead: false);
        Assert.Equal(WaitAction.Stand, wait.Next(decision, false, false, DateTimeOffset.UnixEpoch, lead, true, trip));
        Assert.Equal(lead, wait.Lead(DateTimeOffset.UnixEpoch, lead));
        Assert.Equal(WaitAction.ChoosePlace, wait.Next(decision, false, false, DateTimeOffset.UnixEpoch, lead, true));
    }

    [Fact]
    public void A_house_trip_needs_a_route_back_even_when_we_are_in_the_gathering_zone_now()
    {
        var house = new SavedPlace { Kind = PlaceKind.House, Territory = 2 };
        var node = new Vector2(0, 800);
        Assert.Null(LogWindowTrip.BackFrom(house, 2, node, () => null));
        Assert.Equal(TimeSpan.FromSeconds(114), LogWindowTrip.BackFrom(house, 2, node, () => new Trip(Teleport: true, WalkYalms: 800)));
        var field = new SavedPlace { Kind = PlaceKind.Spot, Territory = 2, HasPoint = true };
        Assert.Equal(TimeSpan.FromSeconds(100), LogWindowTrip.BackFrom(field, 2, node, () => throw new InvalidOperationException()));
        Assert.Null(LogWindowTrip.BackFrom(field, 3, node, () => null));
    }

    [Fact]
    public void The_way_back_to_a_fish_is_counted_once()
    {
        var prep = TimeSpan.FromMinutes(3);
        var lead = TimeSpan.FromMinutes(2);
        // The fisher allows two and a half minutes for any trip: a shorter one changes nothing, a longer one takes its place.
        Assert.Equal(TimeSpan.FromMinutes(3.5), LogWindowTrip.FishReturn(TimeSpan.FromMinutes(1.5), prep, lead));
        Assert.Equal(TimeSpan.FromMinutes(5), LogWindowTrip.FishReturn(TimeSpan.FromMinutes(4), prep, lead));
        Assert.Equal(TimeSpan.Zero, LogWindowTrip.FishReturn(TimeSpan.Zero, TimeSpan.Zero, TimeSpan.FromMinutes(5)));
        Assert.Null(LogWindowTrip.FishReturn(null, prep, lead));
    }

    [Fact]
    public void Hosted_run_can_travel_to_craft_until_the_recipe_or_the_wait_ends()
    {
        var wait = new GatheringWait();
        var now = DateTimeOffset.UnixEpoch;
        var lead = TimeSpan.FromMinutes(2);
        GatherDecision Schedule(int minutes, bool ready) => Interleave.Decide(
            [new(123, Supply.GatherTimed, 1, 0, TimeSpan.FromMinutes(minutes))], now, lead, ready);
        Assert.Equal(GatherMode.CraftMeanwhile, Schedule(20, true).Mode);
        Assert.Equal(WaitAction.ChoosePlace, wait.Next(Schedule(20, true), false, false, now, lead, hosted: true));
        Assert.Equal(WaitAction.ContinueTrip, wait.Next(Schedule(19, true), false, true, now.AddMinutes(1), lead, hosted: true));
        Assert.Equal(WaitAction.Stand, wait.Next(Schedule(18, false), false, true, now.AddMinutes(2), lead, hosted: true));
        Assert.Equal(WaitAction.Gather, wait.Next(Schedule(2, true), false, false, now.AddMinutes(18), lead, hosted: true));
    }

    [Fact]
    public void With_every_node_closed_the_gatherer_names_the_one_that_opens_first_and_when()
    {
        static string Name(uint item) => item == 1 ? "Levin Quartz" : "Birch Log";
        Assert.Equal("Waiting for Birch Log: its node opens in 7 min", TimedNodeWindows.WaitingText(
            [(1, TimeSpan.FromMinutes(12)), (2, TimeSpan.FromMinutes(7)), (1, null)], Name, gaveUp: false));
        Assert.Equal("Waiting for Birch Log: its node opens in under a minute",
            TimedNodeWindows.WaitingText([(2, TimeSpan.FromSeconds(20))], Name, gaveUp: false));
        // No window ahead for anything left: nothing to count down to.
        Assert.Equal("No node is up right now", TimedNodeWindows.WaitingText([(1, null)], Name, gaveUp: false));
        Assert.Equal("No node is up right now", TimedNodeWindows.WaitingText([], Name, gaveUp: false));
    }

    [Fact]
    public void A_node_given_up_for_a_while_does_not_hide_when_the_next_one_opens()
    {
        static string Name(uint item) => "Birch Log";
        Assert.Equal("Waiting for Birch Log: its node opens in 7 min. Gave up on a node for a while; trying it again soon",
            TimedNodeWindows.WaitingText([(2, TimeSpan.FromMinutes(7))], Name, gaveUp: true));
        Assert.Equal("Gave up on a node for a while; trying it again soon", TimedNodeWindows.WaitingText([], Name, gaveUp: true));
    }

    /// <summary>A plain wait has no reason to add to the headline, which says what it waits for and how long.</summary>
    [Fact]
    public void A_hosted_wait_leaves_the_countdown_in_the_headline_to_be_read()
    {
        var wait = new GatheringWait();
        var now = DateTimeOffset.UnixEpoch;
        var lead = TimeSpan.FromMinutes(2);
        var closed = new GatherDecision(GatherMode.Wait, TimeSpan.FromMinutes(12));
        Assert.Equal(WaitAction.Stand, wait.Next(closed, false, false, now, lead, hosted: true));
        Assert.Equal("", wait.Status);

        // A trip that failed keeps its reason until the next try, and the wait after it is a plain one again.
        wait.Failed(now, "The path is blocked.");
        Assert.Equal(WaitAction.Stand, wait.Next(closed, false, false, now.AddSeconds(59), lead, hosted: true));
        Assert.Contains("The path is blocked.", wait.Status);
        Assert.Equal(WaitAction.Stand, wait.Next(closed, false, false, now.AddSeconds(60), lead, hosted: true));
        Assert.Equal("", wait.Status);
    }

    [Fact]
    public void Missing_local_aetheryte_explains_the_wait_until_there_is_time_for_another_place()
    {
        var wait = new GatheringWait();
        var now = DateTimeOffset.UnixEpoch;
        var lead = TimeSpan.FromMinutes(2);
        var saved = new SavedPlace { Id = 123, Zone = "A saved crafting place" };
        WaitAction Schedule(int seconds) => wait.Next(new(GatherMode.Wait, lead.Add(TimeSpan.FromSeconds(seconds))),
            false, false, now, lead, hosted: false);
        var shortWait = GatheringWait.Destination(Schedule(599), false, () => null, () => null, () => saved);
        Assert.Null(shortWait.Place);
        Assert.Equal("No aetheryte in this zone to wait at.", shortWait.StandReason);

        var longWait = GatheringWait.Destination(Schedule(600), false, () => null, () => null, () => saved);
        Assert.Same(saved, longWait.Place);
        Assert.Null(longWait.StandReason);
    }

    [Fact]
    public void Failed_aetheryte_trip_backs_off_once_then_stands_until_work_resumes()
    {
        var wait = new GatheringWait();
        var now = DateTimeOffset.UnixEpoch;
        var craft = new GatherDecision(GatherMode.CraftMeanwhile, TimeSpan.FromMinutes(20));
        var closed = craft with { Mode = GatherMode.Wait };
        Assert.Equal(WaitAction.ChoosePlace, wait.Next(craft, false, false, now, TimeSpan.FromMinutes(2), hosted: false));
        Assert.Equal(WaitAction.ContinueTrip, wait.Next(craft, false, true, now, TimeSpan.FromMinutes(2), hosted: false));
        wait.Failed(now, "Could not reach the aetheryte.");
        Assert.Equal(WaitAction.Stand, wait.Next(closed, false, false, now.AddSeconds(59), TimeSpan.FromMinutes(2), hosted: false));
        Assert.Equal(WaitAction.ChoosePlace, wait.Next(closed, false, false, now.AddSeconds(60), TimeSpan.FromMinutes(2), hosted: false));
        wait.Failed(now.AddSeconds(61), "The path is blocked.");
        Assert.Equal(WaitAction.Stand, wait.Next(craft, false, false, now.AddMinutes(10), TimeSpan.FromMinutes(2), hosted: false));
        Assert.Contains("The path is blocked.", wait.Status);
        Assert.Equal(WaitAction.Gather, wait.Next(new(GatherMode.Gather, TimeSpan.Zero), true, false, now, TimeSpan.FromMinutes(2), hosted: false));
        Assert.Equal(WaitAction.ChoosePlace, wait.Next(closed, false, false, now.AddHours(1), TimeSpan.FromMinutes(2), hosted: false));
    }

    [Fact]
    public void A_mounted_gatherer_lands_before_activating_missing_sneak()
    {
        var prep = new TimedNodePreparation();
        var now = DateTime.UtcNow;
        Assert.Equal(TimedNodeStep.Dismount, prep.Next(now, 16, 16, false, true, true));
        Assert.Equal(TimedNodeStep.Sneak, prep.Next(now.AddSeconds(2), 16, 16, false, false, true));
        Assert.Equal(TimedNodeStep.Ready, prep.Next(now.AddSeconds(3), 16, 16, false, true, false));
    }

    [Fact]
    public void Resuming_a_cancelled_preparation_starts_a_fresh_gear_change_timeout()
    {
        var prep = new TimedNodePreparation();
        var now = DateTime.UtcNow;
        Assert.Equal(TimedNodeStep.Dismount, prep.Next(now, 16, 19, false, true, false));
        prep.Reset();
        Assert.Equal(TimedNodeStep.Equip, prep.Next(now.AddMinutes(21), 16, 19, false, false, false));
    }

    [Fact]
    public void Every_wanted_slot_gets_a_turn_on_a_rare_node_and_a_short_line_can_finish()
    {
        var tried = new HashSet<uint>();
        var wanted = new[] { (TimedLog, 232, 2), (Log, 1, 1), (RareLumber, 200, 1) };
        Assert.Equal(Log, TimedNodeWindows.PickItem(wanted, tried, TimedLog));
        tried.Add(Log);
        Assert.Equal(TimedLog, TimedNodeWindows.PickItem(wanted, tried, TimedLog));
        tried.Add(TimedLog);
        Assert.Equal(RareLumber, TimedNodeWindows.PickItem(wanted, tried, TimedLog));
        Assert.Equal(0u, TimedNodeWindows.PickItem([], tried, TimedLog));
    }

    [Theory]
    [InlineData(GatherAction.Collect, true)]
    [InlineData(GatherAction.Scour, true)]
    [InlineData(GatherAction.Brazen, true)]
    [InlineData(GatherAction.Meticulous, true)]
    [InlineData(GatherAction.Scrutiny, false)]
    [InlineData(GatherAction.SolidAge, false)]
    public void Only_a_final_integrity_spending_action_can_exhaust_a_collectable_site(GatherAction action, bool canExhaust)
    {
        Assert.Equal(canExhaust, CollectableRotation.CanExhaust(1, action));
        Assert.False(CollectableRotation.CanExhaust(2, action));
    }

    [Theory]
    [InlineData(true, false, false)] // ephemeral
    [InlineData(true, true, false)]  // legendary or unspoiled
    [InlineData(false, false, true)] // regular
    public void Site_eligibility_uses_the_home_world_for_every_timed_node(bool timed, bool once, bool visiting)
    {
        var site = new GatherPoint(1, 2, 3, 16, 1, timed, 0, 0, 0, false, once);
        Assert.True(site.CanVisit(10, 10));
        Assert.Equal(visiting, site.CanVisit(10, 20));
        Assert.Equal(visiting, site.CanVisit(0, 0));
    }

    [Fact]
    public void Already_open_remote_node_equips_before_departure_and_sneaks_after_arrival()
    {
        var now = DateTime.UnixEpoch;
        var prep = new TimedNodePreparation();
        TimedNodeStep At(int seconds, uint job, uint zone) => prep.Next(now.AddSeconds(seconds), 16, job, false, false,
            TimedNodePreparation.CanSneak(31, zone, 8));
        Assert.Equal(TimedNodeStep.Equip, At(0, 8, 30));
        Assert.Equal(TimedNodeStep.Ready, At(2, 16, 30));
        Assert.Equal(TimedNodeStep.Sneak, At(5, 16, 31));
    }

    [Fact]
    public void A_blocked_job_change_cannot_release_travel_or_retry_forever()
    {
        var prep = new TimedNodePreparation();
        var now = DateTime.UtcNow;
        Assert.Equal(TimedNodeStep.Wait, prep.Next(now, 17, 8, true, true, false));
        Assert.Equal(TimedNodeStep.Dismount, prep.Next(now.AddSeconds(1), 17, 8, false, true, false));
        Assert.Equal(TimedNodeStep.Equip, prep.Next(now.AddSeconds(3), 17, 8, false, false, false));
        Assert.Equal(TimedNodeStep.TimedOut, prep.Next(now.AddSeconds(16), 17, 8, true, false, false));
    }
}
