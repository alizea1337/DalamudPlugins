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
