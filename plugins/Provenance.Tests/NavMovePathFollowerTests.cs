using System;
using System.Collections.Generic;
using System.Numerics;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

/// <summary>Following a path's corners: passed corners are left behind whatever the frame rate, the end is arrived at within its range.</summary>
public class NavMovePathFollowerTests
{
    private static readonly Vector3[] LShape = { new(0, 0, 0), new(0, 0, 10), new(10, 0, 10) };

    [Fact]
    public void HeadsForTheFirstCornerAfterTheStart()
    {
        var f = new PathFollower(LShape, flying: false, arrive: 1f);
        Assert.Equal(1, f.Next);
        Assert.Equal(new Vector3(0, 0, 10), f.Target);
        Assert.False(f.Arrived);
    }

    [Fact]
    public void AStraightClimbUnderWayHoldsWhileTheMountDriftsJustPastReach()
    {
        // Take-off straight up from beside a node: the corner sits just above, the hovering mount at the edge of reach. A climb that
        // let go a tenth of a yalm past reach reset the steering to the facing each time it came back, so it never lined up.
        var f = new PathFollower(new[] { new Vector3(-2, -3, 0), new Vector3(0, 0.3f, 0), new Vector3(0, 40, 0) }, flying: true, arrive: 1f);
        // One frame each, as the trip follows: the follower is moved on, then asked.
        bool Frame(Vector3 at)
        {
            f.Advance(at, at);
            return f.CanPassVertically(at, lift: true);
        }
        Assert.False(Frame(new Vector3(0.1f, 0, 0.62f)));
        Assert.True(Frame(new Vector3(0.1f, 0, 0.58f)));
        Assert.True(Frame(new Vector3(0.1f, 0, 0.62f)));
        Assert.True(Frame(new Vector3(0, 0, 1.4f)));
        Assert.False(Frame(new Vector3(0, 0, 1.6f)));
        Assert.False(Frame(new Vector3(0.1f, 0, 0.62f)));
    }

    [Fact]
    public void AStraightClimbHoldsOnlyWhileTheFollowerIsAskedEveryFrame()
    {
        // A frame steered some other way (a ramp's climb close under its end) ends the hold: a climb begun afterwards starts within
        // reach again, not at the held 1.5 yalms.
        var f = new PathFollower(new[] { new Vector3(-2, -3, 0), new Vector3(0, 0.3f, 0), new Vector3(0, 40, 0) }, flying: true, arrive: 1f);
        var near = new Vector3(0.1f, 0, 0.58f);
        var off = new Vector3(0, 0, 1.2f);
        f.Advance(near, near);
        Assert.True(f.CanPassVertically(near, lift: true));
        f.Advance(off, off);
        f.Advance(off, off);
        Assert.False(f.CanPassVertically(off, lift: true));
    }

    [Fact]
    public void AHeldClimbPassesItsCornerOnceItCrossesTheCornersHeight()
    {
        // A steep leg that isn't straight up (60 degrees), the mount pushed back 1.2 yalms off its corner towards the leg's start (by a
        // cliff face): climbing past the corner's height it passes the corner, rather than turning to dive back down to it.
        var f = new PathFollower(new[] { new Vector3(-10, -17, 0), new Vector3(0, 0, 0), new Vector3(30, 5, 0) }, flying: true, arrive: 1f);
        var below = new Vector3(-0.5f, -0.5f, 0);
        f.Advance(below, below);
        Assert.True(f.CanPassVertically(below, lift: true));
        var held = new Vector3(-1.2f, -0.2f, 0);
        f.Advance(below, held);
        Assert.True(f.CanPassVertically(held, lift: true));
        Assert.Equal(1, f.Next);
        f.Advance(held, new Vector3(-1.2f, 0.2f, 0));
        Assert.Equal(2, f.Next);
    }

    [Fact]
    public void AClimbOrDiveWithPushNeverHolds()
    {
        // Under water the dive pushes along the facing, which carries the diver off the corner: it is steered back from past reach.
        var f = new PathFollower(new[] { new Vector3(-2, 3, 0), new Vector3(0, -0.3f, 0), new Vector3(0, -40, 0) }, flying: true, arrive: 1f);
        var near = new Vector3(0.1f, 0, 0.58f);
        var past = new Vector3(0.1f, 0, 0.62f);
        f.Advance(near, near);
        Assert.True(f.CanPassVertically(near));
        f.Advance(near, past);
        Assert.False(f.CanPassVertically(past));
    }

    [Fact]
    public void AFinalLiftThatDriftedOutsideTheArrivalRangeMustSteerBack()
    {
        var f = new PathFollower([Vector3.Zero, 10 * Vector3.UnitY], flying: true, arrive: 0.5f);
        f.Advance(Vector3.Zero, Vector3.Zero);
        Assert.True(f.CanPassVertically(Vector3.Zero, lift: true));
        var beside = new Vector3(1.2f, 9.5f, 0);
        f.Advance(Vector3.Zero, beside);
        Assert.True(f.CanPassVertically(beside, lift: true));
        var above = beside + Vector3.UnitY;
        f.Advance(beside, above);
        Assert.False(f.Arrived);
        Assert.False(f.CanPassVertically(above, lift: true));
    }

    [Fact]
    public void AHeldClimbEndsTheLegOnlyWithinItsArrivalRange()
    {
        // The leg's last corner just above, the mount held 1.2 yalms off it: climbing past its height doesn't end the leg there.
        var f = new PathFollower(new[] { new Vector3(-10, -17, 0), new Vector3(0, 0, 0) }, flying: true, arrive: 0.8f);
        var below = new Vector3(-0.5f, -1.5f, 0);
        f.Advance(below, below);
        Assert.True(f.CanPassVertically(below, lift: true));
        var held = new Vector3(-1.2f, -0.2f, 0);
        f.Advance(below, held);
        Assert.True(f.CanPassVertically(held, lift: true));
        f.Advance(held, new Vector3(-1.2f, 0.2f, 0));
        Assert.False(f.Arrived);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PassingBesideTheFinalPointDoesNotFinishTheLeg(bool flying)
    {
        var direction = flying ? Vector3.UnitY : Vector3.UnitZ;
        var end = 10 * direction;
        var f = new PathFollower([Vector3.Zero, end], flying, arrive: 0.5f);
        var beside = end + 1.2f * Vector3.UnitX;
        f.Advance(beside - 0.2f * direction, beside + 0.2f * direction);
        Assert.False(f.Arrived);
        // A long frame through the arrival range still counts.
        f.Advance(end - direction, end + direction);
        Assert.True(f.Arrived);
    }

    [Fact]
    public void ACornerPassedBetweenTwoFramesIsLeftBehindEvenAtSpeed()
    {
        var f = new PathFollower(LShape, flying: false, arrive: 1f);
        // One long frame from 9 short of the corner to 0.3 beside it, past it: the corner lies on that segment.
        f.Advance(new Vector3(0, 0, 1), new Vector3(0.3f, 0, 10.4f));
        Assert.Equal(2, f.Next);
    }

    [Fact]
    public void ACornerOvershotOnAWideArcIsLeftBehind()
    {
        var f = new PathFollower(LShape, flying: false, arrive: 1f);
        // Ran on past the corner (the turn came late) and is a yalm out beside the next leg.
        f.Advance(new Vector3(-1f, 0, 10.5f), new Vector3(-1f, 0, 11.2f));
        Assert.Equal(2, f.Next);
    }

    [Fact]
    public void OnTheGroundACornerOnAnotherFloorIsNotPassed()
    {
        var path = new[] { new Vector3(0, 0, 0), new Vector3(0, 6, 10), new Vector3(10, 6, 10) };
        var f = new PathFollower(path, flying: false, arrive: 1f);
        // Under the corner, a storey lower (walking under a bridge the path climbs onto later).
        f.Advance(new Vector3(0, 0, 9.5f), new Vector3(0, 0, 10.2f));
        Assert.Equal(1, f.Next);
    }

    [Fact]
    public void InTheAirAGentleCornerIsPassedALittleEarlyAndASharpOneOnlyWithinReach()
    {
        // An arc's chord turning 8 degrees, then a 90-degree corner, then the end.
        var gentle = new Vector3(0, 20, 20);
        var turned = gentle + 10 * new Vector3(MathF.Sin(8 * MathF.PI / 180), 0, MathF.Cos(8 * MathF.PI / 180));
        var path = new[] { new Vector3(0, 20, 0), gentle, turned, turned + new Vector3(10, 0, 0) };
        var f = new PathFollower(path, flying: true, arrive: 0.5f);
        // A yalm beside and short of it: aiming on at the next corner from here stays on the way.
        f.Advance(new Vector3(-1, 20, 18.5f), new Vector3(-1, 20, 19.3f));
        Assert.Equal(2, f.Next);
        // The sharp corner isn't passed a yalm early, nor is the end.
        f.Advance(turned - new Vector3(1, 0, 0.8f), turned - new Vector3(1, 0, 0.2f));
        Assert.Equal(2, f.Next);
        f.Advance(turned, turned + new Vector3(8.8f, 0, 1));
        Assert.Equal(3, f.Next);
        Assert.False(f.Arrived);
        // On the ground the reach stays as it was.
        var walk = new PathFollower(path, flying: false, arrive: 0.5f);
        walk.Advance(new Vector3(-1, 20, 18.5f), new Vector3(-1, 20, 19.3f));
        Assert.Equal(1, walk.Next);
    }

    [Fact]
    public void InTheAirHeightCounts()
    {
        var path = new[] { new Vector3(0, 0, 0), new Vector3(0, 20, 10), new Vector3(10, 20, 10) };
        var f = new PathFollower(path, flying: true, arrive: 1f);
        f.Advance(new Vector3(0, 0, 9.5f), new Vector3(0, 0, 10.2f));
        Assert.Equal(1, f.Next);
        f.Advance(new Vector3(0, 19.5f, 9.5f), new Vector3(0, 20, 10.2f));
        Assert.Equal(2, f.Next);
    }

    [Theory]
    [InlineData(false, 9.5f, true)] // half a yalm before the corner: early, as in open air
    [InlineData(true, 9.5f, false)]
    [InlineData(true, 9.9f, true)]
    public void ACornerMarkedCloseIsLeftOnlyRightAtIt(bool marked, float at, bool passed)
    {
        var f = new PathFollower(LShape, flying: true, arrive: 1f) { Close = marked ? new Dictionary<int, float> { [1] = 0.2f } : TripLeg.NoneClose };
        f.Advance(new Vector3(0, 0, at - 0.3f), new Vector3(0, 0, at));
        Assert.Equal(passed ? 2 : 1, f.Next);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)] // the mount flies the last of the slope instead of hanging in the air for a lift
    public void TheLastOfASlopeToACornerMarkedCloseIsNoLift(bool marked, bool lift)
    {
        var path = new[] { new Vector3(0, 0, 0), new Vector3(0, 2, 10), new Vector3(10, 2, 10) };
        var f = new PathFollower(path, flying: true, arrive: 1f) { Close = marked ? new Dictionary<int, float> { [1] = 0.2f } : TripLeg.NoneClose };
        Assert.Equal(lift, f.CanPassVertically(new Vector3(0, 1.9f, 9.5f), lift: true));
    }

    [Theory]
    [InlineData(0.8f, 1)]
    [InlineData(0.5f, 2)]
    public void ACornerMarkedCloseIsNeverLeftSoonerThanAnUnmarkedOne(float before, int next)
    {
        // Thirty degrees: left at 0.6 in open air. The mark was worked out for a gentler way in, which a new start has replaced.
        var path = new[] { new Vector3(0, 0, 0), new Vector3(0, 0, 10), new Vector3(10, 0, 27.3f) };
        var f = new PathFollower(path, flying: true, arrive: 1f) { Close = new Dictionary<int, float> { [1] = 1f } };
        f.Advance(new Vector3(0, 0, 9 - before), new Vector3(0, 0, 10 - before));
        Assert.Equal(next, f.Next);
    }

    [Fact]
    public void AMarkMakesNoLiftOfTheLastOfASlopeTheMountWouldFly()
    {
        // Up at 45 degrees to a corner that bends ten: 0.9 across of it the mount still flies, marked or not.
        var path = new[] { new Vector3(0, 0, 0), new Vector3(0, 20, 20), new Vector3(3.5f, 40, 39.7f) };
        foreach (var close in new[] { TripLeg.NoneClose, new Dictionary<int, float> { [1] = 1f } })
            Assert.False(new PathFollower(path, flying: true, arrive: 1f) { Close = close }.CanPassVertically(new Vector3(0, 19.1f, 19.1f), lift: true));
    }

    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 1)]
    public void HangingHigherThanTheFirstCornerIsNotPastItWhereItIsMarkedClose(bool marked, int next)
    {
        // The take-off left the mount two yalms up; the first free point is 1.5 up and 0.7 to the side, a rock between it and the way on.
        var path = new[] { new Vector3(0, 8, 0), new Vector3(0.7f, 9.5f, 0), new Vector3(1.5f, 11, -40) };
        var f = new PathFollower(path, flying: true, arrive: 1f) { Close = marked ? new Dictionary<int, float> { [1] = 0.2f } : TripLeg.NoneClose };
        f.Advance(new Vector3(0, 9.9f, 0), new Vector3(0, 10, 0));
        Assert.Equal(next, f.Next);
        f.Advance(new Vector3(0, 10, 0), new Vector3(0.65f, 9.55f, 0));
        Assert.Equal(2, f.Next);
    }

    [Fact]
    public void AMarkedFirstCornerStraightAboveIsPassedOnceTheMountIsAboveIt()
    {
        var path = new[] { new Vector3(0, 0, 0), new Vector3(0.1f, 5, 0), new Vector3(0.1f, 5, 40) };
        var f = new PathFollower(path, flying: true, arrive: 1f) { Close = new Dictionary<int, float> { [1] = 0.2f } };
        // A third of a yalm off on the far side: never within the mark, and never "across" to a corner that lies hardly to any side.
        f.Advance(new Vector3(-0.25f, 4, 0), new Vector3(-0.25f, 4.4f, 0));
        Assert.Equal(1, f.Next);
        f.Advance(new Vector3(-0.25f, 4.4f, 0), new Vector3(-0.25f, 5.6f, 0));
        Assert.Equal(2, f.Next);
    }

    [Fact]
    public void ArrivesWithinTheRangeOfTheEnd()
    {
        var f = new PathFollower(LShape, flying: false, arrive: 2f);
        f.Advance(new Vector3(0, 0, 9), new Vector3(0, 0, 10));
        Assert.False(f.Arrived);
        f.Advance(new Vector3(0, 0, 10), new Vector3(8.5f, 0, 10));
        Assert.True(f.Arrived);
    }

    [Fact]
    public void WhatIsLeftShrinksAlongTheWay()
    {
        var f = new PathFollower(LShape, flying: false, arrive: 1f);
        Assert.Equal(20f, f.Remaining(new Vector3(0, 0, 0)), 3);
        Assert.Equal(15f, f.Remaining(new Vector3(0, 0, 5)), 3);
        f.Advance(new Vector3(0, 0, 9.8f), new Vector3(0.2f, 0, 10f));
        Assert.Equal(5f, f.Remaining(new Vector3(5, 0, 10)), 2);
    }

    [Fact]
    public void KnowsHowSharpTheNextCornerIs()
    {
        var f = new PathFollower(LShape, flying: false, arrive: 1f);
        Assert.Equal(System.MathF.PI / 2, f.TurnAt(f.Next), 3);
        var straight = new PathFollower(new[] { new Vector3(0, 0, 0), new Vector3(0, 0, 5), new Vector3(0, 0, 10) }, flying: false, arrive: 1f);
        Assert.Equal(0f, straight.TurnAt(straight.Next), 3);
    }
}
