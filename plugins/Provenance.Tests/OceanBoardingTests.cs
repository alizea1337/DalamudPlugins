using System;
using System.Collections.Generic;
using Provenance.Core.Logic.Duties;
using Provenance.Modules.Ocean.Logic;
using Xunit;

namespace Provenance.Tests;

public class OceanBoardingTests
{
    private const string Handoff = "The unverified voyage offer was left to you in the Duty Finder.";

    private static OceanRegistration ConfirmRuby()
    {
        var reg = new OceanRegistration("Register", "Ruby", "Sail to Ruby?", "", 952);
        Assert.True(reg.TrySelect(["Register"], _ => { }));
        Assert.True(reg.TryConfirm("Sail to Ruby?", () => true, 100));
        return reg;
    }

    // Report 2026-12-20: the queue started 0.1 s after the click, but its entries, class job and entry time never
    // proved the voyage, so the run left a good registration 15 s in. It waits for the voyage's own offer instead.
    [Theory]
    [InlineData(0L)]    // no entry time written
    [InlineData(-650L)] // an entry time from before the click
    [InlineData(750L)]  // an entry time long after the click
    [InlineData(101L)]
    public void A_registration_queue_waits_for_the_voyage_offer_whatever_entry_time_the_game_wrote(long entered)
    {
        var reg = ConfirmRuby();
        Assert.Null(reg.QueueProblem(DutyQueueState.Queued, 100, entered));
        Assert.Null(reg.QueueProblem(DutyQueueState.Queued, 115, entered));
        Assert.Null(reg.QueueProblem(DutyQueueState.Queued, 1000, entered));
        Assert.False(reg.Verifying);
        Assert.Null(reg.QueueProblem(DutyQueueState.Ready, 1001, entered, 0));
        Assert.Null(reg.QueueProblem(DutyQueueState.Ready, 1002, entered, 952));
        Assert.True(reg.Confirmed);
        Assert.False(reg.ClaimClick(952, 1001, 1002)); // first reading of the offer
        Assert.True(reg.ClaimClick(952, 1001, 1002));
    }

    [Theory]
    [InlineData(DutyQueueState.Queued)]
    [InlineData(DutyQueueState.Ready)]
    public void A_queue_first_seen_twelve_seconds_after_the_click_is_left_to_the_player(DutyQueueState first)
    {
        var reg = ConfirmRuby();
        Assert.Null(reg.QueueProblem(DutyQueueState.Other, 111));
        Assert.Equal(Handoff, reg.QueueProblem(first, 112, 105, 952));
        Assert.False(reg.Confirmed); // Stop skips queue cancellation and its follow-up message.
        Assert.False(reg.ClaimClick(952, 112, 112));
    }

    [Fact]
    public void An_unreadable_duty_finder_hands_off_at_fifteen_seconds()
    {
        var reg = ConfirmRuby();
        Assert.Null(reg.QueueProblem(DutyQueueState.Other, 103));
        Assert.True(reg.Verifying);
        Assert.Null(reg.QueueProblem(DutyQueueState.Other, 114));
        Assert.Equal(Handoff, reg.QueueProblem(DutyQueueState.Other, 115));
        Assert.False(reg.Confirmed);
    }

    [Fact]
    public void A_queue_that_ends_after_it_was_seen_ends_the_registration()
    {
        var reg = ConfirmRuby();
        Assert.Null(reg.QueueProblem(DutyQueueState.Queued, 101));
        Assert.Equal("The game has no active registration for this sailing.", reg.QueueProblem(DutyQueueState.None, 102));
    }

    [Theory]
    [InlineData(721u)]
    [InlineData(null)] // a roulette or other non-regular pop
    public void Another_duty_popping_is_never_claimed(uint? popped)
    {
        var reg = ConfirmRuby();
        Assert.Null(reg.QueueProblem(DutyQueueState.Queued, 101));
        Assert.Equal("A different duty is ready. Check the Duty Finder window.", reg.QueueProblem(DutyQueueState.Ready, 900, 0, popped));
        Assert.False(reg.ClaimClick(721, 900, 900));
    }

    [Fact]
    public void A_pop_ready_before_the_click_is_an_old_reading_not_another_duty()
    {
        var reg = ConfirmRuby();
        Assert.Null(reg.QueueProblem(DutyQueueState.Queued, 101));
        Assert.Null(reg.QueueProblem(DutyQueueState.Ready, 900, 0, 721, 97));
        Assert.True(reg.Confirmed);
        Assert.Equal("A different duty is ready. Check the Duty Finder window.", reg.QueueProblem(DutyQueueState.Ready, 901, 0, 721, 98));
    }

    [Theory]
    [InlineData(101, true)]
    [InlineData(102, true)]  // Pending and Queued may write the time a second apart.
    [InlineData(0, true)]
    [InlineData(-650, true)] // an older value is no later queue
    [InlineData(113, false)]
    [InlineData(500, false)]
    public void A_late_requeue_keeps_waiting_and_keeps_only_an_entry_time_from_the_click(long entered, bool kept)
    {
        var reg = ConfirmRuby();
        Assert.Null(reg.QueueProblem(DutyQueueState.Queued, 102, 101));
        Assert.Null(reg.QueueProblem(DutyQueueState.Ready, 300, 101, 952));
        Assert.Null(reg.QueueProblem(DutyQueueState.Queued, 305));
        Assert.Null(reg.QueueProblem(DutyQueueState.Queued, 306, entered));
        Assert.True(reg.Confirmed);
        Assert.Equal(kept ? "queue seen True, kept entry time 101" : "queue seen True, kept entry time 0", reg.Evidence);
    }

    [Fact]
    public void An_entry_time_written_after_the_first_sample_is_kept_from_then_on()
    {
        var reg = ConfirmRuby();
        Assert.Null(reg.QueueProblem(DutyQueueState.Queued, 100, 0));
        Assert.Null(reg.QueueProblem(DutyQueueState.Queued, 101, 101));
        Assert.Null(reg.QueueProblem(DutyQueueState.Queued, 102, 102));
        Assert.Equal("queue seen True, kept entry time 101", reg.Evidence);
        Assert.True(reg.OwnsQueuedDuty(952, 102));
    }

    [Fact]
    public void An_entry_time_outside_the_click_window_is_never_kept()
    {
        var reg = ConfirmRuby();
        Assert.Null(reg.QueueProblem(DutyQueueState.Queued, 100, 3700)); // another clock or a stale value
        Assert.Null(reg.QueueProblem(DutyQueueState.Queued, 900, 3800));
        Assert.True(reg.OwnsOffer(952));
        Assert.False(reg.OwnsQueuedDuty(952, 3800)); // No withdrawal without an entry time from the click.
    }

    [Fact]
    public void An_explicitly_empty_queue_still_reports_that_registration_ended()
    {
        var reg = ConfirmRuby();
        Assert.Equal("The game has no active registration for this sailing.", reg.QueueProblem(DutyQueueState.None, 115));
    }

    private static OceanRegistration ReadyRuby()
    {
        var reg = ConfirmRuby();
        Assert.Null(reg.QueueProblem(DutyQueueState.Queued, 101, 101));
        Assert.Null(reg.QueueProblem(DutyQueueState.Ready, 105, 101, 952));
        return reg;
    }

    // A pop left over from an earlier voyage on the same route row can show before the game rewrites it.
    [Fact]
    public void Commence_never_clicks_an_offer_that_was_ready_before_the_click()
    {
        var reg = ReadyRuby();
        Assert.False(reg.ClaimClick(952, 95, 106));
        Assert.False(reg.ClaimClick(952, 95, 107));
        Assert.False(reg.ClaimClick(952, 95, 120));
    }

    [Theory]
    [InlineData(99L, true)] // the game's ready time a second before the click's server time
    [InlineData(98L, true)]
    [InlineData(97L, false)]
    public void Commence_allows_a_ready_time_just_before_the_click(long readyAt, bool clicks)
    {
        var reg = ReadyRuby();
        Assert.False(reg.ClaimClick(952, readyAt, 106));
        Assert.Equal(clicks, reg.ClaimClick(952, readyAt, 106));
    }

    [Fact]
    public void Commence_waits_until_the_same_offer_shows_on_two_readings()
    {
        var reg = ReadyRuby();
        Assert.False(reg.ClaimClick(952, 105, 105));
        Assert.True(reg.ClaimClick(952, 105, 105));
    }

    [Fact]
    public void An_entry_time_after_the_click_window_drops_the_kept_time_instead_of_ending_the_wait()
    {
        var reg = ReadyRuby();
        Assert.Null(reg.QueueProblem(DutyQueueState.Ready, 300, 500, 952));
        Assert.True(reg.Confirmed);
        Assert.False(reg.OwnsQueuedDuty(952, 500)); // Withdrawal lost its proof.
        Assert.True(reg.OwnsOffer(952));
        Assert.Equal("queue seen True, kept entry time 0", reg.Evidence);
    }

    [Fact]
    public void Commence_keeps_its_boarding_deadline_while_no_requeue_is_observed()
    {
        var reg = ReadyRuby();
        Assert.False(reg.ClaimClick(952, 105, 106));
        Assert.True(reg.ClaimClick(952, 105, 106));
        Assert.Null(reg.QueueProblem(DutyQueueState.None, 180));
        Assert.Equal("The duty did not begin before the boarding time limit.", reg.QueueProblem(DutyQueueState.None, 181));
    }

    // Before 2026-12-20 a requeue without proof in its entries, or with another entry time, was handed off after 15 s
    // or at once; it never passed through None, so it is the same queue.
    [Theory]
    [InlineData(101L)]
    [InlineData(0L)]
    [InlineData(104L)]
    [InlineData(130L)]
    public void A_requeue_retires_the_commence_deadline_and_keeps_waiting(long entered)
    {
        var reg = ReadyRuby();
        Assert.False(reg.ClaimClick(952, 105, 106));
        Assert.True(reg.ClaimClick(952, 105, 106));
        Assert.Null(reg.QueueProblem(DutyQueueState.Queued, 180, entered));
        Assert.Null(reg.QueueProblem(DutyQueueState.Queued, 900, entered));
        Assert.True(reg.Confirmed);
    }

    [Theory]
    [InlineData("2026-11-23T16:00:00Z", "2026-11-23T16:00:00Z")]
    [InlineData("2026-11-23T17:14:59+01:00", "2026-11-23T16:00:00Z")]
    [InlineData("2026-11-23T16:15:00Z", "2026-11-23T18:00:00Z")]
    [InlineData("2026-11-23T23:59:59Z", "2026-11-24T00:00:00Z")]
    public void RegistrationIncludesTheCurrentSailingForFifteenMinutes(string now, string expected)
        => Assert.Equal(DateTimeOffset.Parse(expected), OceanDepartures.NextRegistration(DateTimeOffset.Parse(now)));

    [Theory]
    [InlineData("2026-11-23T14:00:00Z", 143)]
    [InlineData("2026-11-23T16:00:00Z", 0)]
    [InlineData("2026-11-24T12:00:00Z", 10)]
    [InlineData("2026-12-05T16:00:00Z", 0)]
    public void TheTwoDestinationsShareOneSailingTableSlot(string opens, int expected)
        => Assert.Equal(expected, OceanDepartures.TableIndex(DateTimeOffset.Parse(opens), 144));

    [Fact]
    public void OnlyTheRequestedDestinationCanAuthoriseTheMatchingDuty()
    {
        var choices = new List<int>();
        var registration = new OceanRegistration("Register to board.", "Embark to the One River.",
            "Embark to the One River?", "Embark to the One River?\nA party restriction.", 952);
        Assert.False(registration.MatchesDuty(952));
        Assert.False(registration.TryConfirm("Embark to the One River?", () => true, 100));
        Assert.True(registration.TrySelect(["View sailing schedule.", "Register to board."], choices.Add));
        Assert.False(registration.TrySelect(["Embark to the Rhotano Sea."], choices.Add));
        Assert.True(registration.TrySelect(["Embark to the Rhotano Sea.", "Embark to the One River."], choices.Add));
        Assert.Equal([1, 1], choices);
        Assert.False(registration.TryConfirm("Embark to the Rhotano Sea?", () => true, 100));
        Assert.False(registration.TryConfirm("Embark to the One River? Cancel registration?", () => true, 100));
        Assert.False(registration.TryConfirm("Embark to the One River?", () => false, 100));
        Assert.False(registration.MatchesDuty(952));
        Assert.True(registration.TryConfirm("Embark to the One River? A party restriction.", () => true, 100));
        Assert.False(registration.MatchesDuty(721));
        Assert.True(registration.MatchesDuty(952));
    }

    [Fact]
    public void TheSingleDestinationQuestionStillHasToNameTheSelectedRoute()
    {
        var registration = new OceanRegistration("Register", "Rothlyt Sound", "Sail to Rothlyt Sound?", "", 773);
        Assert.False(registration.TrySelect(["Register", "Register"], _ => throw new Exception()));
        Assert.True(registration.TrySelect(["Register"], _ => { }));
        Assert.False(registration.TryConfirm("", () => throw new Exception(), 100));
        Assert.True(registration.TryConfirm("Sail to Rothlyt Sound?", () => true, 100));
        Assert.True(registration.MatchesDuty(773));
        Assert.False(registration.TryConfirm("Sail to Rothlyt Sound?", () => throw new Exception(), 100));
    }

    [Fact]
    public void WithdrawalRequiresTheSeenQueueItsVoyageAndTheSameEntryTime()
    {
        var reg = new OceanRegistration("Register", "Ruby", "Sail to Ruby?", "", 952);
        Assert.False(reg.OwnsQueuedDuty(952, 0));
        reg.TrySelect(["Register"], _ => { });
        reg.TryConfirm("Sail to Ruby?", () => true, 100);
        Assert.False(reg.OwnsQueuedDuty(952, 103)); // No queue seen yet.
        Assert.Null(reg.QueueProblem(DutyQueueState.Queued, 100, 0));
        Assert.False(reg.OwnsQueuedDuty(952, 0)); // No entry time from the click yet.
        Assert.Null(reg.QueueProblem(DutyQueueState.Queued, 101, 103));
        Assert.True(reg.OwnsQueuedDuty(952, 103));
        Assert.False(reg.OwnsQueuedDuty(0, 103)); // The entries have to name the voyage.
        Assert.False(reg.OwnsQueuedDuty(721, 103));
        Assert.False(reg.OwnsQueuedDuty(952, 113));
    }

    [Fact]
    public void CommenceRetriesOnlyWhileTheSameConfirmedOfferIsStillReady()
    {
        var reg = new OceanRegistration("Register", "Ruby", "Sail to Ruby?", "", 952);
        reg.TrySelect(["Register"], _ => { });
        reg.TryConfirm("Sail to Ruby?", () => true, 90);
        Assert.False(reg.ClaimClick(952, 92, 100)); // No queue seen since the click.
        Assert.False(reg.ClaimClick(952, 92, 100));
        Assert.Null(reg.QueueProblem(DutyQueueState.Ready, 92, 91, 952));
        Assert.False(reg.ClaimClick(952, 92, 100)); // first reading of this offer
        Assert.True(reg.ClaimClick(952, 92, 100));
        Assert.False(reg.ClaimClick(952, 92, 101));
        Assert.False(reg.ClaimClick(721, 92, 105));
        Assert.True(reg.ClaimClick(952, 92, 105));
        Assert.False(reg.ClaimClick(952, 92, 110)); // two clicks per offer
        Assert.False(reg.ClaimClick(952, 112, 115)); // a new offer: first reading
        Assert.True(reg.ClaimClick(952, 112, 115));
    }

    // In a real tick QueueProblem reads the sample before ClaimClick: a later entry time only costs withdrawal.
    [Fact]
    public void A_later_entry_time_on_the_voyage_pop_still_boards()
    {
        var reg = ReadyRuby();
        Assert.Null(reg.QueueProblem(DutyQueueState.Ready, 106, 140, 952));
        Assert.False(reg.ClaimClick(952, 105, 106));
        Assert.True(reg.ClaimClick(952, 105, 106));
        Assert.False(reg.OwnsQueuedDuty(952, 140));
    }

    // Before 2026-12-20 an immediate pop needed an entry time within 3 s of the click; the voyage's pop decides now.
    [Theory]
    [InlineData(0L)]
    [InlineData(104L)]
    public void First_seen_ready_is_the_registration_when_it_pops_the_voyage(long entered)
    {
        var reg = ConfirmRuby();
        Assert.Null(reg.QueueProblem(DutyQueueState.Ready, 110, entered, 952));
        Assert.False(reg.ClaimClick(952, 110, 110));
        Assert.True(reg.ClaimClick(952, 110, 110));
        Assert.Equal("The game has no active registration for this sailing.", reg.QueueEndedReason);
    }

    [Fact]
    public void A_later_entry_time_after_commence_keeps_the_offer_but_not_the_withdrawal_proof()
    {
        var reg = ReadyRuby();
        Assert.False(reg.ClaimClick(952, 105, 106));
        Assert.True(reg.ClaimClick(952, 105, 106));
        Assert.Null(reg.QueueProblem(DutyQueueState.Ready, 107, 113, 952));
        Assert.True(reg.Confirmed);
        Assert.False(reg.OwnsQueuedDuty(952, 113));
    }

    // As the Diadem's (owner, 2026-12-20): an entry time from before the click is no proof for withdrawal.
    [Fact]
    public void Withdrawal_needs_an_entry_time_from_the_click_window()
    {
        var reg = ConfirmRuby();
        Assert.Null(reg.QueueProblem(DutyQueueState.Queued, 101, 103));
        Assert.False(reg.OwnsQueuedDuty(952, 50));
        Assert.False(reg.OwnsQueuedDuty(952, 0));
        Assert.False(reg.OwnsQueuedDuty(952, 98));
        Assert.True(reg.OwnsQueuedDuty(952, 99));
        Assert.True(reg.OwnsQueuedDuty(952, 112));
    }

    // As the Diadem's (owner, 2026-12-20): the ready time written a frame after the pop is the same offer, so two clicks at most.
    [Fact]
    public void A_ready_time_written_late_is_the_same_offer()
    {
        var reg = ReadyRuby();
        Assert.False(reg.ClaimClick(952, 0, 106));
        Assert.True(reg.ClaimClick(952, 0, 106));
        Assert.True(reg.ClaimClick(952, 105, 110));
        Assert.False(reg.ClaimClick(952, 105, 114));
        Assert.False(reg.ClaimClick(952, 0, 118)); // an unwritten reading again changes nothing
    }

    [Fact]
    public void The_boarding_time_limit_comes_before_another_duty_ready()
    {
        var reg = ReadyRuby();
        Assert.False(reg.ClaimClick(952, 105, 106));
        Assert.True(reg.ClaimClick(952, 105, 106));
        Assert.Equal("The duty did not begin before the boarding time limit.", reg.QueueProblem(DutyQueueState.Ready, 181, 0, 721, 180));
    }

    [Fact]
    public void A_requeue_after_commence_makes_an_ended_queue_count_again()
    {
        var reg = ReadyRuby();
        Assert.False(reg.ClaimClick(952, 105, 106));
        Assert.True(reg.ClaimClick(952, 105, 106));
        Assert.Null(reg.QueueProblem(DutyQueueState.Queued, 110, 101));
        Assert.Equal("The game has no active registration for this sailing.", reg.QueueProblem(DutyQueueState.None, 111));
    }

    [Fact]
    public void A_talk_that_opened_nothing_is_tried_again_twice_after_five_quiet_seconds()
    {
        var reg = new OceanRegistration("Register", "Ruby", "Sail to Ruby?", "", 952);
        Assert.False(reg.TalkAgain(true, 100));
        Assert.False(reg.TalkAgain(true, 104));
        Assert.True(reg.TalkAgain(true, 105));
        Assert.False(reg.TalkAgain(true, 106)); // a new wait for the new talk
        Assert.False(reg.TalkAgain(false, 110)); // a window is up, or the game is busy
        Assert.False(reg.TalkAgain(true, 112));
        Assert.True(reg.TalkAgain(true, 117));
        Assert.False(reg.TalkAgain(true, 200));
        Assert.False(reg.TalkAgain(true, 300));
    }

    [Fact]
    public void Talking_again_starts_at_her_first_menu()
    {
        var reg = new OceanRegistration("Register", "Ruby", "Sail to Ruby?", "", 952);
        Assert.True(reg.TrySelect(["Register"], _ => { }));
        Assert.False(reg.TrySelect(["Register"], _ => { }));
        Assert.False(reg.TalkAgain(true, 100));
        Assert.True(reg.TalkAgain(true, 105));
        Assert.True(reg.TrySelect(["Register"], _ => { }));
        Assert.True(reg.TryConfirm("Sail to Ruby?", () => true, 110));
    }

    [Fact]
    public void She_is_never_talked_to_again_once_the_voyage_is_confirmed()
    {
        var reg = ConfirmRuby();
        Assert.False(reg.TalkAgain(true, 101));
        Assert.False(reg.TalkAgain(true, 200));
        Assert.True(reg.Confirmed);
    }
}
