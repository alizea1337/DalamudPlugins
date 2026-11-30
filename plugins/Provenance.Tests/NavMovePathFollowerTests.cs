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
    public void InTheAirHeightCounts()
    {
        var path = new[] { new Vector3(0, 0, 0), new Vector3(0, 20, 10), new Vector3(10, 20, 10) };
        var f = new PathFollower(path, flying: true, arrive: 1f);
        f.Advance(new Vector3(0, 0, 9.5f), new Vector3(0, 0, 10.2f));
        Assert.Equal(1, f.Next);
        f.Advance(new Vector3(0, 19.5f, 9.5f), new Vector3(0, 20, 10.2f));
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
    public void SaysHowFarTheCharacterIsOffTheWay()
    {
        var f = new PathFollower(LShape, flying: false, arrive: 1f);
        Assert.Equal(3f, f.OffPath(new Vector3(3, 0, 5)), 3);
    }

    [Fact]
    public void KnowsHowSharpTheNextCornerIs()
    {
        var f = new PathFollower(LShape, flying: false, arrive: 1f);
        Assert.Equal(System.MathF.PI / 2, f.TurnAtTarget, 3);
        var straight = new PathFollower(new[] { new Vector3(0, 0, 0), new Vector3(0, 0, 5), new Vector3(0, 0, 10) }, flying: false, arrive: 1f);
        Assert.Equal(0f, straight.TurnAtTarget, 3);
    }
}
