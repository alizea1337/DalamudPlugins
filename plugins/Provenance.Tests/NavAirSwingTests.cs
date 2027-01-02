using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

/// <summary>Which corners of a flight the mount still stands at to turn: those where one that swings wide would leave the free air.</summary>
public class NavAirSwingTests
{
    // Along +Z, a right angle to +X at 40, then on.
    private static readonly Vector3[] RightAngle = [new(0, 50, 0), new(0, 50, 40), new(60, 50, 40)];

    [Fact]
    public void ACornerInOpenAirIsFlownAtSpeed()
        => Assert.Empty(AirSwing.Stands(RightAngle, (_, _) => true));

    [Fact]
    public void ACornerWithAWallCloseBehindItIsStoodAt()
    {
        // A cliff two yalms beyond the corner: at full speed the mount would swing four yalms out towards it.
        Assert.Equal([1], AirSwing.Stands(RightAngle, (_, b) => b.Z < 42));
        Assert.Empty(AirSwing.Stands(RightAngle, (_, b) => b.Z < 46));
    }

    [Fact]
    public void AWallOnTheInsideOfTheTurnDoesNotMatter()
        => Assert.Empty(AirSwing.Stands(RightAngle, (_, b) => b.X < 1 || b.Z > 39));

    [Fact]
    public void ACornerIsCutAsEarlyAsElsewhereWhereTheInsideIsFree()
        => Assert.Empty(AirSwing.Close(RightAngle, (_, _) => true));

    [Theory]
    [InlineData(0.5f, 0.4f)]
    [InlineData(0.3f, 0.2f)]
    [InlineData(0.05f, 0.2f)] // no cut at all is free: right up to it
    public void ACornerRoundAWallIsLeftOnlyAsEarlyAsTheCutIsFree(float room, float near)
    {
        // Free air is the line itself and this much on its inside.
        var close = AirSwing.Close(RightAngle, (a, b) => a.X < 0.01f && b.X < 0.01f || MathF.Min(a.Z, b.Z) > 40 - room);
        Assert.Equal(near, Assert.Single(close).Value);
    }

    [Fact]
    public void AGentleTurnRoundAWallIsLeftNearerToo()
    {
        // Ten degrees, passed 1.5 yalms early in open air.
        Vector3[] points = [new(0, 50, 0), new(0, 50, 40), new(7, 50, 80)];
        Assert.Equal(1f, AirSwing.Close(points, (a, b) => a.X < 0.01f && b.X < 0.01f || a.Z > 38.9f)[1]);
    }

    [Fact]
    public void TheFirstFreePointBesideTheCharacterIsReachedBeforeTheWayOnWhereAWallStandsBetween()
    {
        // Up from the ground (no free air there) to a point 0.7 to the side, then past a wall on the near side.
        Vector3[] points = [new(0, 8, 0), new(0.7f, 9.5f, 0), new(1.5f, 11, -40)];
        Assert.Equal(0.2f, AirSwing.Close(points, (a, b) => a.Y > 9 && a.X > 0.45f)[1]);
    }

    [Fact]
    public void ACornerLeftLaterSwingsWiderAndIsStoodAtWhereThatLeavesTheFreeAir()
    {
        // A cliff 3.7 yalms beyond the corner: left at 0.6 the mount swings 3.4 out, left at 0.2 it swings 3.9.
        Vector3[] points = [new(0, 50, 0), new(0, 50, 40.5f), new(60, 50, 40.5f)];
        bool Clear(Vector3 a, Vector3 b) => b.Z < 44.2f;
        Assert.Empty(AirSwing.Stands(points, Clear));
        Assert.Equal([1], AirSwing.Stands(points, Clear, new Dictionary<int, float> { [1] = 0.2f }));
    }

    [Fact]
    public void ASmoothArcIsFlownAtSpeedEvenBetweenWalls()
    {
        var arc = Enumerable.Range(0, 10).Select(i => new Vector3(25 - 25 * MathF.Cos(i * MathF.PI / 18), 50, 25 * MathF.Sin(i * MathF.PI / 18))).ToArray();
        Assert.Empty(AirSwing.Stands([new(0, 50, -40), .. arc, new(80, 50, 25)], (a, b) => Vector3.Distance(a, b) < 1));
    }

    [Fact]
    public void OnlyTheTightOneOfTwoCornersIsStoodAt()
    {
        Vector3[] points = [new(0, 50, 0), new(0, 50, 40), new(60, 50, 40), new(60, 50, 100)];
        Assert.Equal([2], AirSwing.Stands(points, (_, b) => b.X < 62));
    }

    [Fact]
    public void AStraightClimbSwingsNowhere()
        => Assert.Empty(AirSwing.Stands([new(0, 0, 0), new(0, 1, 0), new(0, 30, 0), new(0, 30.5f, 60)], (_, _) => false));

    [Theory]
    [InlineData(-4f, true)] // back under where it came from, and it stops there
    [InlineData(4f, false)] // on the same way
    [InlineData(-40f, false)] // room to come round on the way
    public void StraightDownAndBackOverAShortWayAMountIsTurnedStanding(float back, bool stands)
        => Assert.Equal(stands ? [2] : [], AirSwing.Stands([new(0, 10, -30), new(0, 10, 0), new(0, 5, 0), new(0, 5, back)], (_, _) => true));

    [Theory]
    [InlineData(-3f, true)] // back over less way than it takes to come round
    [InlineData(-0.4f, false)] // passed where it is
    [InlineData(3f, false)] // on the same way
    [InlineData(-40f, false)] // room to come round on the way
    public void BackOverAShortWayAMountIsTurnedStandingHoweverSteepItCameDown(float back, bool stands)
        => Assert.Equal(stands ? [2] : [], AirSwing.Stands([new(0, 14, -30), new(0, 8.6f, 0), new(0, 5, 2.4f), new(0, 3, 2.4f + back)], (_, _) => true));

    [Theory]
    [InlineData(12f, true)]
    [InlineData(3f, false)] // carried along the way it happens to face, it would come round into this
    public void AMountSetsOffStandingOnlyWhereItCanComeRoundWhicheverWayItFaces(float wall, bool clear)
        => Assert.Equal(clear, AirSwing.SetsOffClear(new(0, 10, 0), new(0, 12, 60), (a, b) => MathF.Max(a.X, b.X) < wall));
}
