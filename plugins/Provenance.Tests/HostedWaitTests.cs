using System;
using Provenance.Core.Logic.Planning;
using Provenance.Modules.Orders.Logic;
using Xunit;

namespace Provenance.Tests;

public sealed class HostedWaitTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Lead = TimeSpan.FromMinutes(2);

    private static GatherDecision Decide(TimeSpan untilOpen, bool canCraft = false, bool ordinaryLeft = false)
        => Interleave.Decide(
            [
                new ScheduledTarget(1, Supply.GatherTimed, 3, 0, untilOpen),
                new ScheduledTarget(2, Supply.Gather, ordinaryLeft ? 4 : 0, 0),
            ], Now, Lead, canCraft);

    /// <summary>An expedition has one line for both, and shows the headline only when there is no detail.</summary>
    [Fact]
    public void An_expedition_gets_the_countdown_before_the_reason_for_standing_there()
    {
        const string waiting = "Waiting for a timed node (opens in 12 min)", reason = "No aetheryte in this zone to wait at.";
        Assert.Equal("Waiting for a timed node (opens in 12 min). No aetheryte in this zone to wait at.", HostedWait.Detail(true, waiting, reason));
        Assert.Equal("", HostedWait.Detail(true, waiting, ""));
        // The Run page shows the headline above it.
        Assert.Equal(reason, HostedWait.Detail(false, waiting, reason));
    }

    /// <summary>The countdown comes before these (<see cref="HostedWait.Detail"/>): saying "waiting" again only pushes the reason off the line.</summary>
    [Theory]
    [InlineData(false, 1, false)] // travelling ahead is off
    [InlineData(true, null, false)] // no way back known
    [InlineData(true, 9, true)] // at the crafting place, no time to craft
    [InlineData(true, 9, false)] // no time to get there and back
    public void Why_the_Logbook_does_not_craft_meanwhile_starts_with_the_reason(bool travelAhead, int? back, bool atPlace)
    {
        var wait = new GatheringWait();
        var trip = new LogWindowTrip(TimeSpan.FromMinutes(9), back is { } b ? TimeSpan.FromMinutes(b) : null, travelAhead);
        Assert.Equal(WaitAction.Stand, wait.Next(new(GatherMode.CraftMeanwhile, TimeSpan.FromMinutes(12)), false, false, Now, Lead,
            hosted: true, trip, atPlace));
        Assert.NotEmpty(wait.Status);
        Assert.DoesNotContain("Waiting", wait.Status);
    }

    [Fact]
    public void An_expedition_run_hands_back_when_only_closed_timed_nodes_remain_for_long()
    {
        Assert.True(HostedWait.ShouldHandBack(Decide(TimeSpan.FromMinutes(69)), workNow: false, Lead));
    }

    [Theory]
    [InlineData(3)] // inside the lead plus the margin: going elsewhere and back isn't worth it
    [InlineData(7)] // exactly lead + margin
    public void It_keeps_waiting_when_the_window_is_within_the_lead_and_margin(int minutes)
    {
        Assert.False(HostedWait.ShouldHandBack(Decide(TimeSpan.FromMinutes(minutes)), workNow: false, Lead));
    }

    /// <summary>A fish that needs others caught first is set off for long before it bites, a node two minutes before it opens.</summary>
    [Fact]
    public void The_lead_is_the_time_between_the_first_departure_and_the_next_opening()
    {
        static TimeSpan Min(int minutes) => TimeSpan.FromMinutes(minutes);
        Assert.Equal(Lead, HostedWait.LeadBefore(Min(30), Lead, []));
        // The fish bites after 40 minutes and is left for 25 before: in 15, when the node still needs 15.
        Assert.Equal(Min(15), HostedWait.LeadBefore(Min(30), Lead, [(Min(40), Min(25))]));
        // It bites long after the node opens.
        Assert.Equal(Lead, HostedWait.LeadBefore(Min(30), Lead, [(Min(90), Min(25))]));
        // Due already: the run never hands back.
        Assert.False(HostedWait.ShouldHandBack(Decide(Min(30)), workNow: false, HostedWait.LeadBefore(Min(30), Lead, [(Min(30), Min(34))])));
    }

    [Fact]
    public void It_crafts_first_when_something_can_be_crafted_meanwhile()
    {
        Assert.False(HostedWait.ShouldHandBack(Decide(TimeSpan.FromMinutes(69), canCraft: true), workNow: false, Lead));
    }

    /// <summary>
    /// 0.60.0 report: parts could be crafted, but the trip to the saved house didn't fit before the node opened, so the run stood
    /// by the closed node for 8 minutes with hundreds of other entries to do.
    /// </summary>
    [Theory]
    [InlineData(10, true)]
    [InlineData(69, true)]
    [InlineData(7, false)] // within the lead and the margin
    public void It_hands_back_when_something_can_be_crafted_but_not_before_the_node_opens(int minutes, bool handsBack)
    {
        Assert.Equal(handsBack, HostedWait.ShouldHandBack(Decide(TimeSpan.FromMinutes(minutes), canCraft: true), workNow: false, Lead, standing: true));
    }

    [Fact]
    public void Standing_beside_ordinary_work_or_a_busy_worker_is_no_reason_to_hand_back()
    {
        Assert.False(HostedWait.ShouldHandBack(Decide(TimeSpan.FromMinutes(69), ordinaryLeft: true), workNow: false, Lead, standing: true));
        Assert.False(HostedWait.ShouldHandBack(Decide(TimeSpan.FromMinutes(69), canCraft: true), workNow: true, Lead, standing: true));
    }

    /// <summary>A group that goes back for its node may hand back again for a later one, but never on its way to the first.</summary>
    [Fact]
    public void The_way_back_to_a_node_is_within_the_wait_that_never_hands_back()
    {
        Assert.True(Provenance.Modules.Logbook.Logic.LogSession.DueAllowance < HostedWait.HandBackMargin);
        var atDue = Lead + Provenance.Modules.Logbook.Logic.LogSession.DueAllowance;
        Assert.False(HostedWait.ShouldHandBack(Decide(atDue), workNow: false, Lead));
        Assert.False(HostedWait.ShouldHandBack(Decide(atDue, canCraft: true), workNow: false, Lead, standing: true));
    }

    [Fact]
    public void It_keeps_going_while_ordinary_materials_or_a_worker_still_have_work()
    {
        Assert.False(HostedWait.ShouldHandBack(Decide(TimeSpan.FromMinutes(69), ordinaryLeft: true), workNow: false, Lead));
        Assert.False(HostedWait.ShouldHandBack(Decide(TimeSpan.FromMinutes(69)), workNow: true, Lead));
    }
}
