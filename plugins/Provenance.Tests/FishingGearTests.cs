using System;
using Provenance.Core.Logic.Fishing;
using Xunit;
using static Provenance.Tests.FishCases;

namespace Provenance.Tests;

public class FishingGearTests
{
    private static readonly DateTime Now = new(2026, 11, 30, 20, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Stopping_during_preparation_or_travel_leaves_manually_opened_gear_alone(bool rod, bool spear)
    {
        var claim = new FishingGearOwnership();
        claim.Observe(Now, rod: false, spear: false, gathering: false);
        claim.Observe(Now.AddSeconds(1), rod, spear, gathering: true);
        Assert.True(claim.Foreign);
        Assert.Equal(FishingGear.None, claim.Owned);
        Assert.False(claim.MayRelease(FishingGear.Rod));
        Assert.False(claim.MayRelease(FishingGear.Spear));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Stopping_after_an_accepted_interaction_waits_for_the_gear_then_releases_it(bool rod)
    {
        var claim = new FishingGearOwnership();
        var gear = rod ? FishingGear.Rod : FishingGear.Spear;
        claim.Issued(gear, Now);
        claim.Observe(Now.AddSeconds(1), rod: false, spear: false, gathering: false);
        Assert.Equal(gear, claim.Owned); // The game has not opened it yet.
        Assert.False(claim.Foreign);
        claim.Observe(Now.AddSeconds(2), rod, spear: !rod, gathering: true);
        Assert.Equal(gear, claim.Owned);
        Assert.True(claim.MayRelease(gear));
        Assert.False(claim.MayRelease(rod ? FishingGear.Spear : FishingGear.Rod));
        claim.Observe(Now.AddSeconds(3), rod: false, spear: false, gathering: true);
        Assert.Equal(gear, claim.Owned); // Stowing the rod or leaving the node is still settling.
        claim.Observe(Now.AddSeconds(4), rod: false, spear: false, gathering: false);
        Assert.Equal(FishingGear.None, claim.Owned);
        claim.Observe(Now.AddSeconds(5), rod, spear: !rod, gathering: true);
        Assert.True(claim.Foreign); // Their next manual cast/node is a different interaction.
        Assert.Equal(FishingGear.None, claim.Owned);
    }

    [Fact]
    public void A_request_that_never_opens_expires_and_cannot_claim_the_players_later_gear()
    {
        var claim = new FishingGearOwnership();
        claim.Issued(FishingGear.Spear, Now);
        claim.Observe(Now.AddMinutes(1), rod: false, spear: true, gathering: true);
        Assert.True(claim.Foreign);
        Assert.Equal(FishingGear.None, claim.Owned);
    }

    [Fact]
    public void Departure_waits_for_the_spear_close_question_to_arrive_then_releases_the_window()
    {
        var claim = new FishingGearOwnership();
        claim.Issued(FishingGear.Spear, Now);
        claim.Observe(Now, rod: false, spear: true, gathering: true);
        claim.LeavingSpear(Now, confirmed: false);
        claim.Observe(Now.AddMilliseconds(120), rod: false, spear: false, gathering: false);
        Assert.Equal(FishingGear.Spear, claim.Owned);
        claim.Observe(Now.AddMilliseconds(250), rod: false, spear: true, gathering: false);
        Assert.Equal(FishingGear.Spear, claim.Owned);
        claim.LeavingSpear(Now.AddMilliseconds(260), confirmed: true);
        claim.Observe(Now.AddMilliseconds(400), rod: false, spear: false, gathering: false);
        Assert.Equal(FishingGear.None, claim.Owned);
    }

    [Fact]
    public void The_players_own_cast_releases_the_previous_workers_rod_before_the_stance_updates()
    {
        var claim = new FishingGearOwnership();
        claim.Issued(FishingGear.Rod, Now);
        claim.Observe(Now, rod: true, spear: false, gathering: true);
        claim.ManualCast(Now.AddSeconds(1));
        claim.Observe(Now.AddSeconds(1), rod: false, spear: false, gathering: false);
        Assert.True(claim.Foreign);
        Assert.Equal(FishingGear.None, claim.Owned);
        claim.Observe(Now.AddSeconds(2), rod: true, spear: false, gathering: true);
        Assert.True(claim.Foreign);
    }

    [Fact]
    public void Chum_before_the_first_cast_takes_out_the_sessions_own_rod()
    {
        var claim = new FishingGearOwnership();
        claim.Observe(Now, rod: false, spear: false, gathering: false);
        var move = CatchDecider.Next(Plan(Straight), Ready() with { Phase = RodPhase.Idle, RodOut = false, Gp = 1032 });
        Assert.Equal(FishingIds.Chum, move.Id);
        if (move.TakesRodOut) claim.Issued(FishingGear.Rod, Now);

        // The game counts the player as gathering from here on, though no line has gone out yet (bug report of 2026-12-26).
        claim.Observe(Now.AddSeconds(1), rod: false, spear: false, gathering: true);
        Assert.False(claim.Foreign);
        Assert.True(claim.MayRelease(FishingGear.Rod));
        claim.Observe(Now.AddMinutes(1), rod: false, spear: false, gathering: true);
        Assert.False(claim.Foreign);
    }
}
