using System;
using Provenance.Core.Logic.Scrips;
using Provenance.Modules.Orders.Logic;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// A scrip round with only closed timed nodes left (the normal-node kinds are in, or can't be reached) used to stand
/// beside the node until it opened. When the scrips already gathered would buy something now, it turns them in early
/// instead: buying moves the order on, and the next round earns the rest.
/// </summary>
public class ScripWaitTests
{
    [Fact]
    public void An_exchange_receipt_keeps_its_own_deadline_then_the_bag_wait_starts_at_handover()
    {
        var (step, _) = ScripRoundEnd.After(true, false, true, 1, buysNow: true);
        Assert.Equal(ScripRoundStep.BookStop, step);
        var wait = new ScripBagWait();
        var now = DateTime.UnixEpoch;
        int Unavailable() => throw new InvalidOperationException("The bags are still loading");
        foreach (var seconds in new[] { 0, 7, 11 })
            Assert.Equal(ScripBagStep.InProgress, wait.Read(now.AddSeconds(seconds), false, Unavailable, handingOver: false).Step);
        Assert.Equal(ScripBagStep.Wait, wait.Read(now.AddSeconds(11), false, Unavailable, handingOver: true).Step);
        Assert.Equal(ScripBagStep.Wait, wait.Read(now.AddSeconds(20), false, Unavailable, handingOver: true).Step);
        Assert.Equal((ScripBagStep.Ready, 3), wait.Read(now.AddSeconds(21), true, () => 3, handingOver: true));
    }

    [Fact]
    public void Pausing_or_failing_during_handover_releases_the_wait_but_readable_bags_still_report_free_slots()
    {
        var wait = new ScripBagWait();
        var now = DateTime.UnixEpoch;
        Assert.Equal(ScripBagStep.Wait, wait.Read(now, false, () => 0).Step);
        Assert.Equal(ScripBagStep.InProgress, wait.Read(now.AddSeconds(11), false, () => 0, handingOver: false).Step);
        Assert.Equal(ScripBagStep.Wait, wait.Read(now.AddSeconds(12), false, () => 0).Step);
        Assert.Equal((ScripBagStep.Ready, 2), wait.Read(now.AddSeconds(13), true, () => 2, handingOver: false));
    }

    [Fact]
    public void The_handover_wait_starts_before_free_slots_are_read_and_resets_after_a_pause()
    {
        var wait = new ScripBagWait();
        var now = DateTime.UnixEpoch;
        var reads = 0;
        int FreeSlots() { reads++; return 0; }
        Assert.Equal((ScripBagStep.Wait, 0), wait.Read(now, false, FreeSlots));
        Assert.Equal((ScripBagStep.Stop, 0), wait.Read(now.AddSeconds(10), false, FreeSlots));
        wait.Reset();
        Assert.Equal((ScripBagStep.Wait, 0), wait.Read(now.AddMinutes(2), false, FreeSlots));
        Assert.Equal(0, reads);
        Assert.Equal((ScripBagStep.Ready, 0), wait.Read(now.AddMinutes(2).AddSeconds(2), true, FreeSlots));
        Assert.Equal(1, reads);
        Assert.Equal((ScripBagStep.Wait, 0), wait.Read(now.AddMinutes(3), false, FreeSlots));
        Assert.Equal(1, reads);
    }

    [Fact]
    public void The_first_stock_read_waits_for_the_bags_and_never_uses_an_unloaded_zero()
    {
        var wait = new ScripBagWait();
        var start = DateTime.UnixEpoch;
        Assert.Equal(ScripBagStep.Wait, wait.Check(start, false));
        Assert.Equal(ScripBagStep.Wait, wait.Check(start.AddSeconds(9.9), false));
        Assert.Equal(ScripBagStep.Stop, wait.Check(start.AddSeconds(10), false));
        Assert.Equal(ScripBagStep.Ready, wait.Check(start.AddSeconds(10), true));
    }

    [Theory]
    [InlineData(2, (int)ScripBagStep.Ready)]
    [InlineData(9.9, (int)ScripBagStep.Ready)]
    [InlineData(10, (int)ScripBagStep.Stop)]
    public void Every_stage_waits_a_moment_for_the_bags_before_the_next_one_counts_them(double unreadable, int after)
    {
        var wait = new ScripBagWait();
        var start = DateTime.UnixEpoch;
        // The saddlebag is half loaded: the main bags can be read, but the plan must not go on from them.
        (ScripBagStep Step, int Free) At(double seconds, bool stock)
            => wait.AtStage(start.AddSeconds(seconds), counting: false, handingOver: true, bagsReady: () => true, stockReady: () => stock, freeSlots: () => 4);
        Assert.Equal((ScripBagStep.Wait, 0), At(0, false));
        Assert.Equal((ScripBagStep.Wait, 0), At(unreadable - 0.5, false));
        Assert.Equal((ScripBagStep)after, At(unreadable, stock: after == (int)ScripBagStep.Ready).Step);
    }

    [Fact]
    public void A_stage_at_work_asks_for_the_bags_only_when_it_counts_collectables()
    {
        var wait = new ScripBagWait();
        var now = DateTime.UnixEpoch;
        bool Never() => throw new InvalidOperationException("nothing is handed over yet");
        Assert.Equal((ScripBagStep.Ready, 4), wait.AtStage(now, counting: false, handingOver: false, Never, Never, () => 4));
        Assert.Equal((ScripBagStep.Ready, 4), wait.AtStage(now, counting: true, handingOver: false, () => true, Never, () => 4));
        Assert.Equal((ScripBagStep.InProgress, 0), wait.AtStage(now, counting: true, handingOver: false, () => false, Never, () => 4));
    }

    private static readonly TimeSpan Lead = TimeSpan.FromMinutes(3);
    private static GatherDecision Waiting(int minutes) => new(GatherMode.Wait, TimeSpan.FromMinutes(minutes));

    [Fact]
    public void With_every_node_closed_for_long_it_turns_in_early_when_that_buys_something()
        // 40 minutes to wait; 300 scrips at hand and 400 in the bags buy a book costing 600.
        => Assert.True(ScripWait.TurnInEarly(Waiting(40), workNow: false, Lead, earned: 400, have: 300, cheapestUnbought: 600));

    [Fact]
    public void It_keeps_waiting_when_the_early_scrips_would_buy_nothing()
    {
        Assert.False(ScripWait.TurnInEarly(Waiting(40), false, Lead, earned: 200, have: 300, cheapestUnbought: 600));
        Assert.False(ScripWait.TurnInEarly(Waiting(40), false, Lead, earned: 0, have: 900, cheapestUnbought: 600));
        Assert.False(ScripWait.TurnInEarly(Waiting(40), false, Lead, earned: 400, have: 300, cheapestUnbought: 0));
    }

    [Fact]
    public void It_never_turns_in_early_while_a_node_is_open_or_within_the_lead()
    {
        Assert.False(ScripWait.TurnInEarly(new GatherDecision(GatherMode.Gather, null), false, Lead, 400, 300, 600));
        Assert.False(ScripWait.TurnInEarly(new GatherDecision(GatherMode.CraftMeanwhile, TimeSpan.FromMinutes(40)), false, Lead, 400, 300, 600));
        Assert.False(ScripWait.TurnInEarly(Waiting(40), workNow: true, Lead, 400, 300, 600));
        // Opening within the lead plus a few minutes: the trip to the appraiser and back would miss the window.
        Assert.False(ScripWait.TurnInEarly(Waiting(8), false, Lead, 400, 300, 600));
        Assert.False(ScripWait.TurnInEarly(new GatherDecision(GatherMode.Wait, TimeSpan.MaxValue), false, Lead, 400, 300, 600));
    }
}
