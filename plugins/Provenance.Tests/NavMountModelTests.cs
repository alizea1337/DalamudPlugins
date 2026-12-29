using System;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// The mount as the take-off traces of real flights show it: it travels along the order's heading and pitch at once, a few degrees off at
/// most, while its model comes round behind the order, and only while movement is ordered. No order: it stands. From standing it takes
/// about 0.7 s to its full speed; up or down alone (a lift) it does 9 yalms a second.
/// </summary>
internal sealed class MountModel
{
    /// <summary>The model turned at 230 to 310 degrees a second in the traces.</summary>
    private const float TurnRate = 270 * MathF.PI / 180;
    private const float LiftSpeed = 9;
    private const double SpeedUp = 0.7, LiftSpeedUp = 0.35;
    private double flownFor, liftedFor;

    /// <summary>The way a mount goes that is carried along its nose while it comes round, instead of along the order (null: as measured). No mount seen does; the flights must stand it.</summary>
    public float? Nose;

    /// <summary>The way the mount faces after a frame in which it was told to move along <paramref name="heading"/>.</summary>
    public static float Turn(float facing, float heading, double frame)
        => Heading.Wrap(facing + Math.Clamp(Heading.Wrap(heading - facing), -TurnRate * (float)frame, TurnRate * (float)frame));

    /// <summary>How far a frame of flight carries it. Asked every frame in the air, so standing starts its run-up afresh.</summary>
    public Vector3 Fly(TripOrder order, float pitch, float speed, double frame)
    {
        if (!order.Move)
        {
            flownFor = liftedFor = 0;
            return Vector3.Zero;
        }
        if (order.Lift)
        {
            flownFor = 0;
            return Vector3.UnitY * (MathF.Sign(pitch) * LiftSpeed * Eased(ref liftedFor, LiftSpeedUp, frame));
        }
        liftedFor = 0;
        var way = Heading.Direction(Nose ?? order.Heading) * MathF.Cos(pitch) + Vector3.UnitY * MathF.Sin(pitch);
        return way * (speed * Eased(ref flownFor, SpeedUp, frame));
    }

    /// <summary>The frame's length at full speed, less what the run-up from standing leaves of it.</summary>
    private static float Eased(ref double since, double over, double frame)
    {
        var share = Math.Min(1, (since + frame / 2) / over);
        since += frame;
        return (float)(share * frame);
    }
}

public class NavMountModelTests
{
    /// <summary>One sample of a take-off trace: the time, the order given and, relative to the start, where the mount was and how it faced.</summary>
    private readonly record struct Sample(double T, float Heading, float Pitch, Vector3 At, float Facing, bool Lift = false);

    // A real start, facing 137 degrees off its way: how the mount answered the orders it was given.
    private static readonly Sample[] FacingAway =
    [
        new(0.00, -2.15f, 0.50f, new(0, 0, 0), 0f),
        new(0.03, -2.18f, 0.50f, new(0, 0, 0), -0.24f),
        new(0.29, -2.32f, 0.50f, new(-0.9f, 0.6f, -0.7f), -1.52f),
        new(0.54, -2.39f, 0.50f, new(-2.8f, 2.1f, -2.8f), -2.17f),
        new(0.80, -2.39f, 0.50f, new(-5.6f, 4.4f, -6.0f), -2.42f),
        new(1.05, -2.39f, 0.50f, new(-8.5f, 6.8f, -9.3f), -2.42f),
        new(1.30, -2.40f, 0.50f, new(-11.5f, 9.2f, -12.7f), -2.42f),
        new(1.56, -2.40f, 0.50f, new(-14.4f, 11.6f, -16.1f), -2.43f),
    ];

    // Another: straight up from standing.
    private static readonly Sample[] StraightUp =
    [
        new(0.00, -3.13f, 1.57f, new(0, 0, 0), -3.13f, Lift: true),
        new(0.26, -3.13f, 1.57f, new(0, 0.8f, 0), -3.13f, Lift: true),
        new(0.56, -3.13f, 1.57f, new(0, 3.0f, 0), -3.13f, Lift: true),
        new(0.81, -3.13f, 1.57f, new(0, 5.6f, 0), -3.13f, Lift: true),
        new(1.06, -3.13f, 1.57f, new(0, 7.9f, 0), -3.13f, Lift: true),
        new(1.57, -3.13f, 1.57f, new(0, 12.5f, 0), -3.13f, Lift: true),
        new(2.08, -3.13f, 1.57f, new(0, 17.1f, 0), -3.13f, Lift: true),
    ];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARecordedStartIsFlownAgainWithinAYalm(bool lift)
    {
        var trace = lift ? StraightUp : FacingAway;
        var mount = new MountModel();
        var (at, facing) = (Vector3.Zero, trace[0].Facing);
        const double frame = 0.01;
        var next = 1;
        for (var i = 0; next < trace.Length; i++)
        {
            var t = i * frame;
            if (t >= trace[next].T - 1e-9)
            {
                var seen = trace[next++];
                Assert.True(Vector3.Distance(at, seen.At) < 1f, $"at {seen.T:0.00} s the mount was at {seen.At}, the model at {at}");
                Assert.True(MathF.Abs(Heading.Wrap(facing - seen.Facing)) < 25 * MathF.PI / 180, $"at {seen.T:0.00} s it faced {seen.Facing:0.00}, the model {facing:0.00}");
                if (next == trace.Length) break;
            }
            var told = trace[next - 1];
            var order = new TripOrder(true, told.Heading, told.Pitch, TripPress.None, false, Lift: told.Lift);
            at += mount.Fly(order, told.Pitch, speed: 20, frame);
            facing = MountModel.Turn(facing, told.Heading, frame);
        }
    }

    [Fact]
    public void WithoutAnOrderTheMountStandsAndSetsOffFromStandingAgain()
    {
        var mount = new MountModel();
        var go = new TripOrder(true, 0, 0, TripPress.None, false);
        var first = mount.Fly(go, 0, 20, 0.1);
        for (var i = 0; i < 9; i++) mount.Fly(go, 0, 20, 0.1);
        Assert.Equal(2f, mount.Fly(go, 0, 20, 0.1).Z, 3);
        Assert.Equal(Vector3.Zero, mount.Fly(TripOrder.Still(), 0, 20, 0.1));
        Assert.Equal(first, mount.Fly(go, 0, 20, 0.1));
    }
}
