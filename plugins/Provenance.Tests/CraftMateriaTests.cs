using System;
using Provenance.Core.Logic.Crafting;
using Xunit;

namespace Provenance.Tests;

public sealed class CraftMateriaTests
{
    private static readonly DateTime Now = new(2026, 12, 12, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Only_a_confirmed_non_mission_craft_can_leave_an_extraction_for_after_gathering()
    {
        var gear = new CraftMateria();
        gear.HandBack();
        Assert.False(gear.AfterGathering);
        Assert.Null(gear.EligibleLast(Now, 8, null));
        gear.Confirmed(12, 8, cosmic: true);
        gear.HandBack();
        Assert.False(gear.AfterGathering);
        Assert.Null(gear.EligibleLast(Now, 8, 8));
    }

    [Fact]
    public void A_job_change_during_extraction_keeps_the_pending_check_for_the_intended_gear()
    {
        var gear = new CraftMateria();
        gear.Confirmed(12, 8, cosmic: false);
        gear.HandBack();
        // Another job with no full pieces was equipped just as the windows closed.
        gear.End(Now, piecesLeft: null, handedOff: true);
        Assert.Null(gear.EligibleLast(Now, 16, 8));
        Assert.Equal((12u, false), gear.EligibleLast(Now, 8, 8));
    }

    [Fact]
    public void Unfinished_gear_is_remembered_but_the_same_failure_cannot_loop()
    {
        var gear = new CraftMateria();
        gear.Confirmed(12, 8, cosmic: false);
        gear.End(Now, piecesLeft: true);
        gear.HandBack();
        Assert.Null(gear.EligibleLast(Now.AddMinutes(4), 8, 8));
        Assert.Null(gear.EligibleLast(Now.AddMinutes(4), 8, null));
        Assert.Equal((12u, false), gear.EligibleLast(Now.AddMinutes(5), 8, null));
        gear.End(Now.AddMinutes(5), piecesLeft: false);
        Assert.Null(gear.EligibleLast(Now.AddMinutes(10), 8, null));
    }

    [Fact]
    public void An_interrupted_attempt_can_resume_immediately_before_the_next_craft()
    {
        var gear = new CraftMateria();
        gear.Confirmed(12, 8, cosmic: false);
        gear.End(Now, piecesLeft: true, handedOff: true);
        gear.HandBack();
        Assert.Equal((12u, false), gear.EligibleLast(Now.AddSeconds(3), 8, 8));
        gear.End(Now.AddSeconds(5), piecesLeft: false);
        gear.HandBack();
        Assert.False(gear.AfterGathering);
    }

    [Fact]
    public void A_handoff_can_check_the_restored_crafter_but_a_manual_resume_cannot()
    {
        var gear = new CraftMateria();
        gear.Confirmed(12, 8, cosmic: false);
        Assert.Equal((12u, false), gear.EligibleLast(Now, 8, null));
        Assert.Null(gear.EligibleLast(Now, 8, 8));
        gear.HandBack();
        Assert.True(gear.AfterGathering);
        Assert.Null(gear.EligibleLast(Now, 16, null));
        Assert.Null(gear.EligibleLast(Now, 16, 8));
        Assert.Equal((12u, false), gear.EligibleLast(Now, 8, 8));
        Assert.Equal((12u, false), gear.EligibleLast(Now, 10, 10));
        gear.Confirmed(12, 8, cosmic: false);
        Assert.False(gear.AfterGathering);
        Assert.Null(gear.EligibleLast(Now, 8, 8));
    }
}
