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
        Assert.False(gear.CheckIncomingGear);
        Assert.Null(gear.EligibleLast(Now, 8, null));
        Assert.False(gear.Equipped(10));
        gear.Confirmed(12, 8, cosmic: true);
        Assert.False(gear.Equipped(10));
        gear.HandBack();
        Assert.False(gear.CheckIncomingGear);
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
        Assert.False(gear.CheckIncomingGear);
    }

    [Fact]
    public void A_job_left_for_gathering_is_checked_when_its_gear_is_equipped_again_after_another_recipe()
    {
        var gear = new CraftMateria();
        gear.Confirmed(12, 8, cosmic: false);
        gear.HandBack();
        Assert.Null(gear.EligibleLast(Now, 16, null)); // No crafting job equipped at the end of the queue.
        Assert.True(gear.Equipped(10));
        Assert.Equal((12u, false), gear.EligibleLast(Now, 10, 10));

        gear.Confirmed(34, 10, cosmic: false);
        gear.End(Now, piecesLeft: false); // The other job finished extracting before changing jobs.
        Assert.Null(gear.EligibleLast(Now, 10, null));
        Assert.Null(gear.EligibleLast(Now, 10, 10));
        Assert.False(gear.Equipped(10));
        Assert.True(gear.Equipped(8));
        gear.HandBack(); // A second window can open before the first extraction tick.
        Assert.True(gear.Equipped(8));
        Assert.Null(gear.EligibleLast(Now, 10, 8));
        Assert.Equal((34u, false), gear.EligibleLast(Now, 8, 8));
    }

    [Fact]
    public void Switching_back_still_checks_the_original_gear_if_the_other_recipe_was_deferred()
    {
        var gear = new CraftMateria();
        gear.Confirmed(12, 8, cosmic: false);
        gear.HandBack();
        Assert.True(gear.Equipped(10));
        gear.End(Now, piecesLeft: false);
        // No confirmation on job 10. Its materials ran out before the synthesis.
        Assert.True(gear.Equipped(8));
        Assert.Equal((12u, false), gear.EligibleLast(Now, 8, 8));
    }

    [Fact]
    public void A_handoff_can_check_the_restored_crafter_but_a_manual_resume_cannot()
    {
        var gear = new CraftMateria();
        gear.Confirmed(12, 8, cosmic: false);
        Assert.Equal((12u, false), gear.EligibleLast(Now, 8, null));
        Assert.False(gear.Equipped(8));
        Assert.Null(gear.EligibleLast(Now, 8, 8));
        gear.HandBack();
        Assert.True(gear.CheckIncomingGear);
        Assert.Null(gear.EligibleLast(Now, 16, null));
        Assert.Null(gear.EligibleLast(Now, 16, 8));
        Assert.Equal((12u, false), gear.EligibleLast(Now, 8, 8));
        Assert.Equal((12u, false), gear.EligibleLast(Now, 10, 10));
        gear.Confirmed(12, 8, cosmic: false);
        Assert.False(gear.CheckIncomingGear);
        Assert.Null(gear.EligibleLast(Now, 8, 8));
    }
}
