using System;
using Provenance.Core.Logic.Gathering;
using Xunit;

namespace Provenance.Tests;

public sealed class GatheringDepartureTests
{
    [Fact]
    public void A_window_that_opens_while_the_game_is_busy_is_still_the_workers_to_close()
    {
        var departure = new GatheringDeparture(Start, new GatheringInteraction(31, Start));
        Assert.Equal(LeaveGathering.Wait, departure.Next(Start.AddSeconds(1), safe: false, onNode: true, gathering: true, collectable: false, 31));
        // Past the time a click has to open the node: the window was seen before that.
        Assert.Equal(LeaveGathering.CloseGathering, departure.Next(Start.AddSeconds(4), safe: true, true, true, false, 31));
    }

    [Fact]
    public void A_window_that_closed_while_the_game_was_busy_lends_nothing_to_the_next_one()
    {
        var departure = new GatheringDeparture(Start, new GatheringInteraction(31, Start));
        departure.Next(Start.AddSeconds(1), safe: false, onNode: true, gathering: true, collectable: false, 31);
        Assert.Equal(LeaveGathering.Wait, departure.Next(Start.AddSeconds(2), safe: false, onNode: false, gathering: false, collectable: false, 31));

        // The player opened the same node again.
        Assert.Equal(LeaveGathering.NeedsReview, departure.Next(Start.AddSeconds(3), safe: true, onNode: true, gathering: true, collectable: false, 31));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(31UL)]
    public void Finishing_the_quota_transfers_only_the_original_confirmed_window(ulong? target)
    {
        var click = new GatheringInteraction(31, Start);
        Assert.Equal(NodeAccess.Owned, click.Observe(Start.AddSeconds(1), true, 31));
        var departure = new GatheringDeparture(Start.AddSeconds(3), click);
        Assert.Equal(LeaveGathering.Wait, departure.Next(Start.AddSeconds(4), false, false, false, false, target));
        Assert.Equal(LeaveGathering.NeedsReview, departure.Next(Start.AddSeconds(5), true, true, true, false, target));
    }

    [Fact]
    public void A_moment_in_which_nothing_can_be_read_says_nothing_about_the_window()
    {
        var departure = new GatheringDeparture(Start, new GatheringInteraction(31, Start));
        departure.Next(Start.AddSeconds(1), safe: false, onNode: true, gathering: true, collectable: false, 31);
        departure.Next(Start.AddSeconds(2), safe: false, onNode: false, gathering: false, collectable: false, null, readable: false);

        Assert.Equal(LeaveGathering.CloseGathering, departure.Next(Start.AddSeconds(3), safe: true, onNode: true, gathering: true, collectable: false, 31));
    }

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
