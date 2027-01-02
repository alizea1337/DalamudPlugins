using Provenance.Core.Logic.Duties;
using Xunit;

namespace Provenance.Tests;

// The shared rules behind Ocean's and the Diadem's NPC registrations: the first queue after the Yes is ours, the duty's
// own pop decides, and each module only picks its duty and its commence limit.
public class NpcDutyRegistrationTests
{
    private const uint Duty = 900;

    [Fact]
    public void The_first_queue_within_twelve_seconds_is_the_registration_and_its_pop_is_commenced_from_the_second_reading()
    {
        var reg = new NpcDutyRegistration(Duty, 100);
        Assert.True(reg.AwaitingQueue(111));
        Assert.Equal(RegistrationOutcome.Wait, reg.Read(DutyQueueState.Queued, 111));
        Assert.False(reg.AwaitingQueue(111));
        Assert.Equal(RegistrationOutcome.Wait, reg.Read(DutyQueueState.Ready, 140, 0, Duty, 140));
        Assert.False(reg.ClaimClick(Duty, 140, 140));
        Assert.True(reg.ClaimClick(Duty, 140, 140));
    }

    [Fact]
    public void A_queue_seen_only_at_twelve_seconds_is_handed_off_and_never_clicked()
    {
        var reg = new NpcDutyRegistration(Duty, 100);
        Assert.Equal(RegistrationOutcome.HandedOff, reg.Read(DutyQueueState.Ready, 112, 0, Duty, 112));
        Assert.True(reg.HandedOff);
        Assert.False(reg.OwnsOffer(Duty));
        Assert.False(reg.ClaimClick(Duty, 112, 113));
    }

    [Fact]
    public void Without_a_readable_queue_it_verifies_until_fifteen_seconds_then_hands_off()
    {
        var reg = new NpcDutyRegistration(Duty, 100);
        Assert.Equal(RegistrationOutcome.Wait, reg.Read(DutyQueueState.Other, 101));
        Assert.True(reg.Verifying);
        Assert.Equal(RegistrationOutcome.Wait, reg.Read(DutyQueueState.Other, 114));
        Assert.Equal(RegistrationOutcome.HandedOff, reg.Read(DutyQueueState.Other, 115));
    }

    [Fact]
    public void An_ended_queue_counts_only_before_the_commence_click()
    {
        var reg = new NpcDutyRegistration(Duty, 100);
        Assert.Equal(RegistrationOutcome.Wait, reg.Read(DutyQueueState.Ready, 101, 0, Duty, 101));
        Assert.False(reg.ClaimClick(Duty, 101, 101));
        Assert.True(reg.ClaimClick(Duty, 101, 101));
        Assert.Equal(RegistrationOutcome.Wait, reg.Read(DutyQueueState.None, 500));
        Assert.Equal(RegistrationOutcome.Wait, reg.Read(DutyQueueState.Queued, 501));
        Assert.Equal(RegistrationOutcome.QueueEnded, reg.Read(DutyQueueState.None, 502));
    }

    // The player can be faster than the run's own click: the duty loads then just the same.
    [Fact]
    public void Our_offer_accepted_by_the_player_counts_like_the_commence_click()
    {
        var reg = new NpcDutyRegistration(Duty, 100, commenceLimit: 75);
        Assert.Equal(RegistrationOutcome.Wait, reg.Read(DutyQueueState.Queued, 101));
        Assert.Equal(RegistrationOutcome.Wait, reg.Read(DutyQueueState.Ready, 140, 0, Duty, 140));
        Assert.False(reg.Commenced);
        Assert.Equal(RegistrationOutcome.Wait, reg.Read(DutyQueueState.Accepted, 142));
        Assert.True(reg.Commenced);
        Assert.Equal(RegistrationOutcome.Wait, reg.Read(DutyQueueState.None, 143));
        Assert.Equal(RegistrationOutcome.Wait, reg.Read(DutyQueueState.None, 216));
        Assert.Equal(RegistrationOutcome.CommenceTimedOut, reg.Read(DutyQueueState.None, 217));

        // Back in the queue: that offer is gone, and an ended queue ends the wait again.
        var requeued = new NpcDutyRegistration(Duty, 100);
        Assert.Equal(RegistrationOutcome.Wait, requeued.Read(DutyQueueState.Ready, 101, 0, Duty, 101));
        Assert.Equal(RegistrationOutcome.Wait, requeued.Read(DutyQueueState.Accepted, 102));
        Assert.Equal(RegistrationOutcome.Wait, requeued.Read(DutyQueueState.Queued, 103));
        Assert.False(requeued.Commenced);
        Assert.Equal(RegistrationOutcome.Wait, requeued.Read(DutyQueueState.Accepted, 104));
        Assert.Equal(RegistrationOutcome.QueueEnded, requeued.Read(DutyQueueState.None, 105));
    }

    [Theory]
    [InlineData(false, 0u, 0L)]     // no offer was read at all
    [InlineData(true, 0u, 0L)]      // the offer's duty was never written
    [InlineData(true, Duty, 97L)]   // an offer from before the Yes
    public void An_accepted_offer_that_was_never_read_as_ours_changes_nothing(bool offered, uint popped, long readyAt)
    {
        var reg = new NpcDutyRegistration(Duty, 100);
        Assert.Equal(RegistrationOutcome.Wait, reg.Read(DutyQueueState.Queued, 101));
        if (offered) Assert.Equal(RegistrationOutcome.Wait, reg.Read(DutyQueueState.Ready, 103, 0, popped, readyAt));
        Assert.Equal(RegistrationOutcome.Wait, reg.Read(DutyQueueState.Accepted, 104));
        Assert.False(reg.Commenced);
        Assert.Equal(RegistrationOutcome.QueueEnded, reg.Read(DutyQueueState.None, 113));
    }

    [Theory]
    [InlineData(97L, RegistrationOutcome.Wait)]            // an earlier pop not yet rewritten
    [InlineData(98L, RegistrationOutcome.OtherDutyReady)]
    public void Another_duty_ready_stops_it_unless_the_pop_is_dated_before_the_yes(long readyAt, RegistrationOutcome expected)
    {
        var reg = new NpcDutyRegistration(Duty, 100);
        Assert.Equal(RegistrationOutcome.Wait, reg.Read(DutyQueueState.Queued, 101));
        Assert.Equal(expected, reg.Read(DutyQueueState.Ready, 103, 0, 721, readyAt));
        Assert.Equal(RegistrationOutcome.OtherDutyReady, reg.Read(DutyQueueState.Ready, 104, 0, null, 103)); // a roulette
    }

    [Fact]
    public void A_commence_limit_ends_the_wait_after_the_first_click_until_a_requeue()
    {
        var reg = new NpcDutyRegistration(Duty, 100, commenceLimit: 75);
        Assert.Equal(RegistrationOutcome.Wait, reg.Read(DutyQueueState.Ready, 101, 0, Duty, 101));
        Assert.False(reg.ClaimClick(Duty, 101, 105));
        Assert.True(reg.ClaimClick(Duty, 101, 105));
        Assert.Equal(RegistrationOutcome.Wait, reg.Read(DutyQueueState.None, 179));
        Assert.Equal(RegistrationOutcome.CommenceTimedOut, reg.Read(DutyQueueState.Ready, 180, 0, 721, 179));

        var requeued = new NpcDutyRegistration(Duty, 100, commenceLimit: 75);
        Assert.Equal(RegistrationOutcome.Wait, requeued.Read(DutyQueueState.Ready, 101, 0, Duty, 101));
        Assert.False(requeued.ClaimClick(Duty, 101, 105));
        Assert.True(requeued.ClaimClick(Duty, 101, 105));
        Assert.Equal(RegistrationOutcome.Wait, requeued.Read(DutyQueueState.Queued, 170));
        Assert.Equal(RegistrationOutcome.Wait, requeued.Read(DutyQueueState.Queued, 900));
    }

    [Fact]
    public void Without_a_commence_limit_the_caller_bounds_the_wait()
    {
        var reg = new NpcDutyRegistration(Duty, 100);
        Assert.Equal(RegistrationOutcome.Wait, reg.Read(DutyQueueState.Ready, 101, 0, Duty, 101));
        Assert.False(reg.ClaimClick(Duty, 101, 105));
        Assert.True(reg.ClaimClick(Duty, 101, 105));
        Assert.Equal(RegistrationOutcome.Wait, reg.Read(DutyQueueState.None, 5000));
    }

    [Fact]
    public void A_ready_time_written_late_is_the_same_offer_and_another_written_time_a_new_one()
    {
        var reg = new NpcDutyRegistration(Duty, 100);
        Assert.Equal(RegistrationOutcome.Wait, reg.Read(DutyQueueState.Ready, 101, 0, Duty, 0));
        Assert.False(reg.ClaimClick(Duty, 0, 101));
        Assert.True(reg.ClaimClick(Duty, 0, 101));
        Assert.True(reg.ClaimClick(Duty, 102, 105));
        Assert.False(reg.ClaimClick(Duty, 102, 109)); // two clicks per offer
        Assert.False(reg.ClaimClick(Duty, 130, 120)); // a new offer: first reading
        Assert.True(reg.ClaimClick(Duty, 130, 120));
    }

    [Theory]
    [InlineData(0L, false)]
    [InlineData(98L, false)]
    [InlineData(99L, true)]
    [InlineData(112L, true)]
    [InlineData(113L, false)]
    public void Withdrawal_needs_the_duty_and_an_entry_time_from_the_window_after_the_yes(long entered, bool owned)
    {
        var reg = new NpcDutyRegistration(Duty, 100);
        Assert.False(reg.OwnsQueuedDuty(Duty, 101)); // no queue seen yet
        Assert.Equal(RegistrationOutcome.Wait, reg.Read(DutyQueueState.Queued, 101, 101));
        Assert.Equal(owned, reg.OwnsQueuedDuty(Duty, entered));
        Assert.False(reg.OwnsQueuedDuty(null, 101));
        Assert.False(reg.OwnsQueuedDuty(721, 101));
        Assert.Equal("queue seen True, kept entry time 101", reg.Evidence);
    }

    // An offer whose ready time stayed unwritten, then a requeue: the next pop is a new offer, not that one written late.
    [Fact]
    public void A_requeue_makes_the_next_pop_a_new_offer()
    {
        var reg = new NpcDutyRegistration(Duty, 100);
        Assert.Equal(RegistrationOutcome.Wait, reg.Read(DutyQueueState.Ready, 101, 0, Duty, 0));
        Assert.False(reg.ClaimClick(Duty, 0, 101));
        Assert.True(reg.ClaimClick(Duty, 0, 101));
        Assert.True(reg.ClaimClick(Duty, 0, 105));
        Assert.Equal(RegistrationOutcome.Wait, reg.Read(DutyQueueState.Queued, 110));
        Assert.Equal(RegistrationOutcome.Wait, reg.Read(DutyQueueState.Ready, 200, 0, Duty, 200));
        Assert.False(reg.ClaimClick(Duty, 200, 200));
        Assert.True(reg.ClaimClick(Duty, 200, 200));
    }
}
