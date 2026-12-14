using System.Numerics;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

/// <summary>The measured on-foot movement (.scratch/research/movement-model/findings.md, 2026-12-14).</summary>
public sealed class MovementModelTests
{
    private static readonly MovementModel M = MovementModel.Measured;

    [Fact]
    public void A_jump_tops_out_at_1_80_and_lands_back_at_take_off_height_after_0_69_s()
    {
        Assert.Equal(1.80f, M.Apex, 2);
        Assert.True(M.TryFlightSeconds(0f, out var flat));
        Assert.Equal(0.693f, flat, 2);
        Assert.False(M.TryFlightSeconds(1.9f, out _));
    }

    [Fact]
    public void A_running_jump_covers_4_15_across_at_take_off_height()
    {
        Assert.True(M.TryFlightSeconds(0f, out var t));
        Assert.Equal(4.15f, M.RunSpeed * t, 1);
        Assert.Equal(1.67f, M.WalkSpeed * t, 1);
    }

    [Fact]
    public void Feet_follow_the_parabola_from_lift_off_with_the_horizontal_speed_held()
    {
        var feet = M.Feet(Vector3.Zero, new Vector3(6, 0, 0), M.UpSpeed / M.Gravity);
        Assert.Equal(6 * 0.3467f, feet.X, 2);
        Assert.Equal(1.80f, feet.Y, 2);
    }

    [Fact]
    public void From_standing_the_speed_ramps_up_over_0_18_s()
    {
        Assert.Equal(0f, M.SpeedAfter(0.004f, M.RunSpeed), 3);
        Assert.Equal(M.RunSpeed, M.SpeedAfter(0.5f, M.RunSpeed), 3);
        // Distance lost against an instant start: 0.56 y running (run 3: 0.528 to 0.573), 0.094 s of travel.
        Assert.Equal(M.RunSpeed * (1f - 0.094f), M.DistanceAfter(1f, M.RunSpeed), 1);
    }

    [Theory]
    // Run 3 (2026-12-14, 5 repeats at 112 fps): forward held this long before Jump, the speed carried off the ground.
    [InlineData(0f, 2.19f)]
    [InlineData(0.013f, 2.70f)]
    [InlineData(0.026f, 2.96f)]
    [InlineData(0.040f, 3.53f)]
    [InlineData(0.060f, 4.13f)]
    [InlineData(0.100f, 5.20f)]
    [InlineData(0.5f, 6f)]
    public void The_speed_carried_off_the_ground_is_the_ramp_until_just_before_lift_off(float lead, float measured)
        => Assert.InRange(M.LiftOffSpeed(lead, M.RunSpeed), measured - 0.4f, measured + 0.4f);

    [Fact]
    public void A_jump_lands_lower_later_and_higher_sooner()
    {
        Assert.True(M.TryFlightSeconds(-2f, out var down));
        Assert.True(M.TryFlightSeconds(1.5f, out var up));
        Assert.True(down > 0.693f && up < 0.693f && up > M.UpSpeed / M.Gravity);
    }
}
