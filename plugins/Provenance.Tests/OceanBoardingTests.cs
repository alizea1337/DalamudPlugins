using System;
using System.Collections.Generic;
using Provenance.Modules.Ocean.Logic;
using Xunit;

namespace Provenance.Tests;

public class OceanBoardingTests
{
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
        Assert.False(registration.TryConfirm("Embark to the One River?", () => true));
        Assert.True(registration.TrySelect(["View sailing schedule.", "Register to board."], choices.Add));
        Assert.False(registration.TrySelect(["Embark to the Rhotano Sea."], choices.Add));
        Assert.True(registration.TrySelect(["Embark to the Rhotano Sea.", "Embark to the One River."], choices.Add));
        Assert.Equal([1, 1], choices);
        Assert.False(registration.TryConfirm("Embark to the Rhotano Sea?", () => true));
        Assert.False(registration.TryConfirm("Embark to the One River? Cancel registration?", () => true));
        Assert.False(registration.TryConfirm("Embark to the One River?", () => false));
        Assert.False(registration.MatchesDuty(952));
        Assert.True(registration.TryConfirm("Embark to the One River? A party restriction.", () => true));
        Assert.False(registration.MatchesDuty(721));
        Assert.True(registration.MatchesDuty(952));
    }

    [Fact]
    public void TheSingleDestinationQuestionStillHasToNameTheSelectedRoute()
    {
        var registration = new OceanRegistration("Register", "Rothlyt Sound", "Sail to Rothlyt Sound?", "", 773);
        Assert.False(registration.TrySelect(["Register", "Register"], _ => throw new Exception()));
        Assert.True(registration.TrySelect(["Register"], _ => { }));
        Assert.False(registration.TryConfirm("", () => throw new Exception()));
        Assert.True(registration.TryConfirm("Sail to Rothlyt Sound?", () => true));
        Assert.True(registration.MatchesDuty(773));
        Assert.False(registration.TryConfirm("Sail to Rothlyt Sound?", () => throw new Exception()));
    }

    [Fact]
    public void WithdrawalRequiresTheSameRegistrationTimeAndTheOnlyQueuedDuty()
    {
        var reg = new OceanRegistration("Register", "Ruby", "Sail to Ruby?", "", 952);
        Assert.False(reg.OwnsQueuedDuty(952, 100, 100));
        reg.TrySelect(["Register"], _ => { });
        reg.TryConfirm("Sail to Ruby?", () => true);
        Assert.False(reg.OwnsQueuedDuty(721, 100, 100));
        Assert.False(reg.OwnsQueuedDuty(952, 100, 120));
        Assert.True(reg.OwnsQueuedDuty(952, 100, 103));
        Assert.False(reg.OwnsQueuedDuty(952, 100, 108));
        Assert.True(reg.OwnsQueuedDuty(952, 100, 103));
    }

    [Fact]
    public void CommenceRetriesOnlyWhileTheSameConfirmedOfferIsStillReady()
    {
        var reg = new OceanRegistration("Register", "Ruby", "Sail to Ruby?", "", 952);
        reg.TrySelect(["Register"], _ => { });
        reg.TryConfirm("Sail to Ruby?", () => true);
        Assert.False(reg.ClaimClick(952, 90, 0, 92, 100));
        Assert.False(reg.ClaimClick(952, 90, 40, 92, 100));
        Assert.False(reg.ClaimClick(952, 90, 98, 99, 100)); // First seen ready, registered well after our click.
        Assert.True(reg.ClaimClick(952, 90, 91, 92, 100));
        Assert.False(reg.ClaimClick(952, 90, 91, 92, 101));
        Assert.False(reg.ClaimClick(721, 90, 91, 92, 105));
        Assert.True(reg.ClaimClick(952, 90, 91, 92, 105));
        Assert.False(reg.ClaimClick(952, 90, 91, 92, 110));
        Assert.False(reg.ClaimClick(952, 90, 94, 112, 115));
        Assert.True(reg.ClaimClick(952, 90, 91, 112, 115));
    }

    [Theory]
    [InlineData(3, true)]
    [InlineData(4, false)]
    public void First_seen_ready_allows_three_seconds_and_reports_an_unverified_offer_left_to_the_player(int delay, bool accepted)
    {
        var reg = new OceanRegistration("Register", "Ruby", "Sail to Ruby?", "", 952);
        reg.TrySelect(["Register"], _ => { });
        reg.TryConfirm("Sail to Ruby?", () => true);

        Assert.Equal(accepted, reg.ClaimClick(952, 100, 100 + delay, 110, 110));
        Assert.Equal(accepted ? "The game has no active registration for this sailing."
            : "The unverified voyage offer was left to you in the Duty Finder.", reg.QueueEndedReason);
    }

    [Fact]
    public void An_unverified_offer_after_commence_reports_the_handoff_immediately()
    {
        var reg = new OceanRegistration("Register", "Ruby", "Sail to Ruby?", "", 952);
        reg.TrySelect(["Register"], _ => { });
        reg.TryConfirm("Sail to Ruby?", () => true);
        Assert.True(reg.ClaimClick(952, 100, 101, 105, 106));

        // The very next Ready frame has a different registration timestamp, still for Ruby.
        Assert.Equal("The unverified voyage offer was left to you in the Duty Finder.",
            reg.OfferProblem(952, 100, 104));
        Assert.False(reg.ClaimClick(952, 100, 104, 107, 107));
    }
}
