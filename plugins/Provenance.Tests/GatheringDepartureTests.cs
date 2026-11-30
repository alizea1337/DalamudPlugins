using System;
using Provenance.Core.Logic.Gathering;
using Xunit;

namespace Provenance.Tests;

public sealed class GatheringDepartureTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch;

    [Fact]
    public void A_pending_interaction_may_open_after_stop_and_both_windows_must_close()
    {
        var departure = new GatheringDeparture(Start, new GatheringInteraction(31, Start));
        Assert.Equal(LeaveGathering.Wait, departure.Next(Start, safe: true, onNode: false, gathering: false, collectable: false, 31));
        Assert.Equal(LeaveGathering.Wait, departure.Next(Start.AddMilliseconds(450), false, true, true, true, 31));
        Assert.Equal(LeaveGathering.CloseCollectable, departure.Next(Start.AddMilliseconds(500), true, true, true, true, 31));
        Assert.Equal(LeaveGathering.Wait, departure.Next(Start.AddMilliseconds(900), true, true, true, false, 31));
        Assert.Equal(LeaveGathering.CloseGathering, departure.Next(Start.AddSeconds(2), true, true, true, false, 31));
        Assert.Equal(LeaveGathering.Wait, departure.Next(Start.AddSeconds(3), true, true, false, false, 31));
        Assert.Equal(LeaveGathering.Done, departure.Next(Start.AddSeconds(4), true, false, false, false, 31));
    }

    [Fact]
    public void A_window_that_never_opens_settles_and_an_unsafe_or_stuck_node_requires_review()
    {
        var pending = new GatheringDeparture(Start, new GatheringInteraction(31, Start));
        Assert.Equal(LeaveGathering.Done, pending.Next(Start.AddSeconds(2), true, false, false, false, 31));
        var open = new GatheringDeparture(Start, new GatheringInteraction());
        Assert.Equal(LeaveGathering.NeedsReview, open.Next(Start.AddSeconds(12), false, true, true, false, 31));
    }
}
