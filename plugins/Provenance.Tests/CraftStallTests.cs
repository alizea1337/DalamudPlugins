using System;
using Provenance.Core.Logic.Crafting;
using Xunit;

namespace Provenance.Tests;

public class CraftStallTests
{
    private static readonly DateTime T0 = new(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc);
    private static DateTime At(double s) => T0.AddSeconds(s);

    [Fact]
    public void A_craft_that_takes_no_action_for_half_a_minute_is_given_up_on()
    {
        var stall = new CraftStall();
        for (var s = 0; s < 30; s += 2) Assert.False(stall.NotTaken(At(s), 5));
        Assert.True(stall.NotTaken(At(30), 5));
    }

    [Fact]
    public void Each_step_the_craft_moves_on_starts_the_clock_again()
    {
        var stall = new CraftStall();
        Assert.False(stall.NotTaken(At(0), 5));
        // The action went through on a later try, and a much later step has trouble of its own.
        Assert.False(stall.NotTaken(At(40), 9));
        Assert.False(stall.NotTaken(At(69), 9));
        Assert.True(stall.NotTaken(At(70), 9));
    }

    [Fact]
    public void A_step_number_that_cant_be_read_for_a_moment_isnt_progress()
    {
        var stall = new CraftStall();
        Assert.False(stall.NotTaken(At(0), 5));
        Assert.False(stall.NotTaken(At(10), -1));
        Assert.False(stall.NotTaken(At(20), 5));
        Assert.True(stall.NotTaken(At(30), 5));
    }

    [Fact]
    public void A_new_synthesis_starts_afresh()
    {
        var stall = new CraftStall();
        Assert.False(stall.NotTaken(At(0), 5));
        Assert.True(stall.Running);
        stall.Reset();
        Assert.False(stall.Running);
        // The next craft's first refusal, at a lower step than the last one stood still at.
        Assert.False(stall.NotTaken(At(60), 1));
        Assert.False(stall.NotTaken(At(80), 1));
        Assert.True(stall.NotTaken(At(90), 1));
    }
}
