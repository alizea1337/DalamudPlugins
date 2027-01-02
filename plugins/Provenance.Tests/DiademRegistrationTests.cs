using Provenance.Core.Logic.Duties;
using Provenance.Modules.Diadem.Logic;
using Xunit;

namespace Provenance.Tests;

// The Diadem's registration with Aurvael, as Ocean's with Dryskthota (0.52.2): the Duty Finder's entries, class job and
// entry time don't prove an NPC registration, so only the first queue after the Yes and the duty's own pop decide.
public class DiademRegistrationTests
{
    private const uint Duty = 753;
    private const string Handoff = "The unverified Diadem offer was left to you in the Duty Finder.";
    private const string Ended = "The game has no active Diadem registration.";
    private const string Different = "A different duty is ready. Check the Duty Finder window.";

    private static DiademRegistration Registered() => new(Duty, 100);

    [Theory]
    [InlineData(0L)]    // no entry time written
    [InlineData(-650L)] // an entry time from before the Yes
    [InlineData(750L)]  // an entry time long after it
    [InlineData(101L)]
    public void The_first_queue_after_the_yes_is_ours_whatever_entry_time_the_game_wrote(long entered)
    {
        var reg = Registered();
        Assert.Null(reg.Problem(DutyQueueState.Queued, 101, entered));
        Assert.Null(reg.Problem(DutyQueueState.Queued, 130, entered));
        Assert.Null(reg.Problem(DutyQueueState.Ready, 131, entered, 0));
        Assert.Null(reg.Problem(DutyQueueState.Ready, 132, entered, Duty, 131));
        Assert.False(reg.ClaimClick(Duty, 131, 132)); // first reading of the offer
        Assert.True(reg.ClaimClick(Duty, 131, 132));
    }

    [Theory]
    [InlineData(DutyQueueState.Queued)]
    [InlineData(DutyQueueState.Ready)]
    public void A_queue_first_seen_twelve_seconds_after_the_yes_is_left_to_the_player(DutyQueueState first)
    {
        var reg = Registered();
        Assert.Null(reg.Problem(DutyQueueState.Other, 111));
        Assert.Equal(Handoff, reg.Problem(first, 112, 105, Duty, 112));
        Assert.True(reg.HandedOff); // Stop adds no "check the Duty Finder" line and withdraws nothing
        Assert.False(reg.ClaimClick(Duty, 112, 113));
        Assert.False(reg.ClaimClick(Duty, 112, 114));
        Assert.False(reg.OwnsQueuedDuty(Duty, 105));
    }

    [Fact]
    public void An_unreadable_duty_finder_hands_off_at_fifteen_seconds()
    {
        var reg = Registered();
        Assert.Null(reg.Problem(DutyQueueState.Other, 103));
        Assert.Null(reg.Problem(DutyQueueState.Other, 114));
        Assert.Equal(Handoff, reg.Problem(DutyQueueState.Other, 115));
    }

    [Fact]
    public void A_queue_that_ends_after_it_was_seen_ends_the_wait()
    {
        var reg = Registered();
        Assert.Null(reg.Problem(DutyQueueState.Queued, 101));
        Assert.Equal(Ended, reg.Problem(DutyQueueState.None, 102));
    }

    [Fact]
    public void No_queue_within_twelve_seconds_ends_the_wait()
    {
        var reg = Registered();
        Assert.Null(reg.Problem(DutyQueueState.None, 105));
        Assert.True(reg.AwaitingQueue(111));
        Assert.Equal(Ended, reg.Problem(DutyQueueState.None, 112));
    }

    [Theory]
    [InlineData(721u)]
    [InlineData(null)] // a roulette
    public void Another_duty_ready_stops_the_entry(uint? popped)
    {
        var reg = Registered();
        Assert.Null(reg.Problem(DutyQueueState.Queued, 101));
        Assert.Equal(Different, reg.Problem(DutyQueueState.Ready, 103, 0, popped, 103));
    }

    // A pop left over from an earlier duty can show before the game rewrites it: neither "another duty" nor ours.
    [Fact]
    public void A_pop_ready_before_the_yes_is_an_old_reading()
    {
        var reg = Registered();
        Assert.Null(reg.Problem(DutyQueueState.Queued, 101));
        Assert.Null(reg.Problem(DutyQueueState.Ready, 103, 0, 721, 97));
        Assert.False(reg.ClaimClick(Duty, 97, 104));
        Assert.False(reg.ClaimClick(Duty, 97, 105));
        Assert.Equal(Different, reg.Problem(DutyQueueState.Ready, 104, 0, 721, 98));
    }

    [Fact]
    public void Commence_is_clicked_at_most_twice_four_seconds_apart()
    {
        var reg = Registered();
        Assert.Null(reg.Problem(DutyQueueState.Ready, 102, 101, Duty, 102));
        Assert.False(reg.ClaimClick(Duty, 102, 102));
        Assert.True(reg.ClaimClick(Duty, 102, 102));
        Assert.False(reg.ClaimClick(Duty, 102, 105));
        Assert.True(reg.ClaimClick(Duty, 102, 106));
        Assert.False(reg.ClaimClick(Duty, 102, 200));
    }

    // After Commence the duty loads and the queue reads None: that isn't a registration that ended.
    [Fact]
    public void None_after_the_commence_click_is_the_duty_loading()
    {
        var reg = Registered();
        Assert.Null(reg.Problem(DutyQueueState.Ready, 102, 101, Duty, 102));
        Assert.False(reg.ClaimClick(Duty, 102, 102));
        Assert.True(reg.ClaimClick(Duty, 102, 103));
        Assert.Null(reg.Problem(DutyQueueState.Other, 104));
        Assert.Null(reg.Problem(DutyQueueState.None, 105));
        Assert.Null(reg.Problem(DutyQueueState.None, 170));
    }

    // The run holds its own click back during a scene, so the player can be first.
    [Theory]
    [InlineData(true, null)]
    [InlineData(false, Ended)]
    public void None_after_the_player_accepted_our_offer_is_the_duty_loading(bool accepted, string? problem)
    {
        var reg = Registered();
        Assert.Null(reg.Problem(DutyQueueState.Queued, 101, 101));
        Assert.Null(reg.Problem(DutyQueueState.Ready, 131, 101, Duty, 131));
        if (accepted) Assert.Null(reg.Problem(DutyQueueState.Accepted, 132));
        Assert.Equal(accepted, reg.Commenced);
        Assert.Equal(problem, reg.Problem(DutyQueueState.None, 133));
    }

    [Fact]
    public void Withdrawal_needs_the_duty_in_the_queue_and_the_entry_time_written_for_the_yes()
    {
        var reg = Registered();
        Assert.False(reg.OwnsQueuedDuty(Duty, 101)); // no queue seen yet
        Assert.Null(reg.Problem(DutyQueueState.Queued, 101, 101));
        Assert.True(reg.OwnsQueuedDuty(Duty, 101));
        Assert.False(reg.OwnsQueuedDuty(null, 101)); // the entries, class job or roulette don't name the Diadem
        Assert.False(reg.OwnsQueuedDuty(721, 101));
        Assert.False(reg.OwnsQueuedDuty(Duty, 113)); // a later entry time than the one kept
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(98L)]
    [InlineData(113L)]
    public void An_entry_time_outside_the_window_after_the_yes_gives_no_withdrawal_proof(long entered)
    {
        var reg = Registered();
        Assert.Null(reg.Problem(DutyQueueState.Queued, 101, entered));
        Assert.False(reg.OwnsQueuedDuty(Duty, entered));
        Assert.Equal("queue seen True, kept entry time 0", reg.Evidence);
    }

    // The ready time can be written a frame after the pop shows: still the same offer, still two clicks at most.
    [Fact]
    public void A_ready_time_written_late_is_the_same_offer()
    {
        var reg = Registered();
        Assert.Null(reg.Problem(DutyQueueState.Ready, 102, 101, Duty, 0));
        Assert.False(reg.ClaimClick(Duty, 0, 102));
        Assert.True(reg.ClaimClick(Duty, 0, 102));
        Assert.True(reg.ClaimClick(Duty, 102, 106));
        Assert.False(reg.ClaimClick(Duty, 102, 110));
    }

    [Fact]
    public void Withdrawal_needs_an_entry_time_no_earlier_than_a_second_before_the_yes()
    {
        var reg = Registered();
        Assert.Null(reg.Problem(DutyQueueState.Queued, 101, 101));
        Assert.True(reg.OwnsQueuedDuty(Duty, 99));
        Assert.False(reg.OwnsQueuedDuty(Duty, 98));
        Assert.False(reg.OwnsQueuedDuty(Duty, 0));
    }

    // Back in the queue after Commence (another player missed the confirmation): an ended queue then ends the wait again.
    [Fact]
    public void A_requeue_after_commence_makes_an_ended_queue_count_again()
    {
        var reg = Registered();
        Assert.Null(reg.Problem(DutyQueueState.Ready, 102, 101, Duty, 102));
        Assert.False(reg.ClaimClick(Duty, 102, 102));
        Assert.True(reg.ClaimClick(Duty, 102, 103));
        Assert.Null(reg.Problem(DutyQueueState.Queued, 110, 101));
        Assert.Equal(Ended, reg.Problem(DutyQueueState.None, 111));
    }
}
