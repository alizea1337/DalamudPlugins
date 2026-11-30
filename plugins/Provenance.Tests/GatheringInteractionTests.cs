using System;
using Provenance.Core.Logic.Gathering;
using Xunit;

namespace Provenance.Tests;

public sealed class GatheringInteractionTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch;

    [Fact]
    public void A_manual_window_during_travel_or_a_future_window_wait_has_no_owner()
    {
        var untouched = new GatheringInteraction();
        Assert.Equal(NodeAccess.Foreign, untouched.Observe(Start, true, 31));
        var manualStop = new GatheringDeparture(Start, untouched);
        Assert.Equal(LeaveGathering.NeedsReview, manualStop.Next(Start, true, true, true, false, 31));
    }

    [Fact]
    public void Only_the_accepted_node_can_claim_a_delayed_open_and_keep_it_when_the_target_disappears()
    {
        var click = new GatheringInteraction(31, Start);
        Assert.Equal(NodeAccess.Closed, click.Observe(Start, false, 31));
        Assert.Equal(NodeAccess.Pending, click.Observe(Start.AddMilliseconds(200), true, null));
        Assert.Equal(NodeAccess.Owned, click.Observe(Start.AddMilliseconds(500), true, 31));
        Assert.Equal(NodeAccess.Owned, click.Observe(Start.AddSeconds(5), true, null));
        Assert.Equal(NodeAccess.Foreign, click.Observe(Start.AddSeconds(6), true, 88));
        Assert.Equal(NodeAccess.Foreign, click.Observe(Start.AddSeconds(7), true, 31));
        var expired = new GatheringInteraction(31, Start);
        Assert.Equal(NodeAccess.Foreign, expired.Observe(Start.AddSeconds(3), true, 31));
    }

    [Fact]
    public void Cleanup_rechecks_the_target_before_every_close_and_does_not_reclaim_another_window()
    {
        var click = new GatheringInteraction(31, Start);
        var departure = new GatheringDeparture(Start, click);
        Assert.Equal(LeaveGathering.Wait, departure.Next(Start, true, false, false, false, 31));
        Assert.Equal(LeaveGathering.CloseCollectable, departure.Next(Start.AddMilliseconds(400), true, true, true, true, 31));
        Assert.Equal(LeaveGathering.NeedsReview, departure.Next(Start.AddSeconds(1), true, true, true, false, 88));
        var another = new GatheringInteraction(31, Start);
        Assert.Equal(NodeAccess.Owned, another.Observe(Start, true, 31));
        Assert.Equal(NodeAccess.Closed, another.Observe(Start.AddMilliseconds(200), false, 31));
        Assert.Equal(NodeAccess.Foreign, another.Observe(Start.AddMilliseconds(300), true, 31));
    }

    [Fact]
    public void A_hosted_fishing_handoff_ignores_the_spear_stance_but_never_closes_a_manual_land_window()
    {
        var spear = new GatheringDeparture(Start, new GatheringInteraction(), landWorker: false);
        Assert.Equal(LeaveGathering.Done, spear.Next(Start, true, true, false, false, 88));
        var manual = new GatheringDeparture(Start, new GatheringInteraction(), landWorker: false);
        Assert.Equal(LeaveGathering.NeedsReview, manual.Next(Start, true, true, true, false, 88));
        var clicked = new GatheringDeparture(Start, new GatheringInteraction(31, Start), landWorker: false);
        Assert.Equal(LeaveGathering.Wait, clicked.Next(Start, true, true, false, false, 31));
        Assert.Equal(LeaveGathering.CloseGathering, clicked.Next(Start.AddMilliseconds(500), true, true, true, false, 31));
    }
}
