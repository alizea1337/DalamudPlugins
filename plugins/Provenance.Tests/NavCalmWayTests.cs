using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Air;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Nav.Maps;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// The way taken on the ground: of the finished ways about as quick as the quickest the one with the fewest stops, then the one that turns
/// least; chance only decides between ways just as calm.
/// </summary>
public class NavCalmWayTests
{
    private static RouteCandidate Way(RouteKind kind, float seconds, int stops, int corners, float turning, RouteRisk risk = default)
        => new(kind, seconds, risk) { Shape = new WayShape(stops, corners, turning) };

    private static HashSet<int> Taken(params RouteCandidate[] ways)
        => Enumerable.Range(0, 200).Select(seed => RouteChoice.ChooseFinished(ways, new TripVariation(seed))).ToHashSet();

    [Fact]
    public void TheLimitIsTenPerCentOrThreeSecondsWhicheverIsLess()
    {
        Assert.Equal(22f, RouteChoice.CalmLimit(20), 3);
        Assert.Equal(33f, RouteChoice.CalmLimit(30), 3);
        Assert.Equal(103f, RouteChoice.CalmLimit(100), 3);
    }

    [Fact]
    public void TheFewestStopsComeFirstThenTheLeastTurning()
    {
        Assert.Equal([1], Taken(Way(RouteKind.Ground, 60, 2, 1, 40), Way(RouteKind.SecondGround, 62, 1, 6, 300)));
        Assert.Equal([1], Taken(Way(RouteKind.Ground, 60, 1, 4, 200), Way(RouteKind.SecondGround, 62, 1, 2, 90)));
    }

    [Fact]
    public void AWayThatCostsGilIsNotTakenForBeingCalmer()
    {
        var walk = Way(RouteKind.Ground, 40, 2, 3, 200);
        var ferry = Way(RouteKind.Links, 42.9f, 1, 1, 60) with { Paid = true };
        Assert.Equal([0], Taken(walk, ferry));
        Assert.Equal([1], Taken(walk, ferry with { Paid = false }));
        // The quickest of all: taken as any other way is.
        Assert.Equal([1], Taken(walk, ferry with { Seconds = 39 }));
        // Nor by the draw where ways are chosen by score alone.
        Assert.DoesNotContain(1, Enumerable.Range(0, 200).Select(seed => RouteChoice.Choose([walk, ferry], new TripVariation(seed))));
        Assert.Contains(1, Enumerable.Range(0, 200).Select(seed => RouteChoice.Choose([walk, ferry with { Paid = false }], new TripVariation(seed))));
        // A trip already on its way to the ferry doesn't turn round for a second or two.
        Assert.Equal(1, RouteChoice.Choose([walk, ferry], new TripVariation(1) { Keep = RouteKind.Links }));
    }

    [Fact]
    public void ASecondWayIsNeverSlowerThanTheLimitHoweverCalm()
    {
        Assert.Equal([0], Taken(Way(RouteKind.Ground, 20, 2, 8, 500), Way(RouteKind.SecondGround, 22.5f, 0, 0, 0)));
        Assert.Equal([0], Taken(Way(RouteKind.Ground, 60, 2, 8, 500), Way(RouteKind.SecondGround, 63.5f, 0, 0, 0)));
    }

    [Theory]
    [InlineData(22.5f, 0, 100, true)] // A stop less.
    [InlineData(22.5f, 1, 80, true)] // 20 degrees less.
    [InlineData(22.5f, 1, 85, false)] // Hardly calmer.
    [InlineData(23.5f, 0, 0, false)] // More than three seconds.
    public void AnotherWayMayPassTheShareButNotTheSecondsWhereItIsClearlyCalmer(float seconds, int stops, float turning, bool taken)
        => Assert.Equal([taken ? 1 : 0], Taken(Way(RouteKind.Links, 20, 1, 3, 100), Way(RouteKind.Ground, seconds, stops, 3, turning)));

    [Fact]
    public void ChanceDecidesOnlyBetweenWaysJustAsCalm()
    {
        Assert.Equal([0, 1], Taken(Way(RouteKind.Ground, 60, 0, 2, 100), Way(RouteKind.SecondGround, 61, 0, 2, 109)).Order());
        Assert.Equal([0], Taken(Way(RouteKind.Ground, 60, 0, 2, 100), Way(RouteKind.SecondGround, 61, 0, 2, 111)));
        Assert.Equal([0], Taken(Way(RouteKind.Ground, 60, 0, 2, 100), Way(RouteKind.SecondGround, 61, 0, 3, 105)));
        Assert.Equal([0], Taken(Way(RouteKind.Ground, 60, 0, 2, 100), Way(RouteKind.SecondGround, 61, 1, 2, 100)));
    }

    [Fact]
    public void ExactModeTakesTheCalmest()
    {
        var ways = new[] { Way(RouteKind.Ground, 60, 0, 2, 105), Way(RouteKind.SecondGround, 61, 0, 2, 100) };
        for (var seed = 0; seed < 50; seed++) Assert.Equal(1, RouteChoice.ChooseFinished(ways, new TripVariation(seed, Exact: true)));
    }

    [Fact]
    public void AWayOverGroundThatFailedBeforeIsNotTakenForItsCalm()
    {
        Assert.Equal([0], Taken(Way(RouteKind.Links, 20, 1, 3, 100), Way(RouteKind.Ground, 16, 0, 0, 0, new RouteRisk(Stuck: 5))));
        Assert.Equal([0], Taken(Way(RouteKind.Links, 20, 1, 3, 100), Way(RouteKind.Ground, 16, 0, 0, 0, new RouteRisk(Unbuilt: 5))));
        // The quickest although it failed there once: a way round it may still be calmer.
        Assert.Equal([1], Taken(Way(RouteKind.Ground, 14, 0, 0, 50, new RouteRisk(Stuck: 5)), Way(RouteKind.SecondGround, 20, 0, 0, 0)));
    }

    [Fact]
    public void AWayThatWasNotFinishedIsNotTaken()
        => Assert.Equal([1], Taken(new RouteCandidate(RouteKind.Ground, 10, default), Way(RouteKind.Links, 60, 2, 5, 300)));

    private static WayShape Shape(bool mounted, params TripLeg[] legs) => Ridden(mounted, TripTimeModel.StartingRideSpeed, legs);

    private static WayShape Ridden(bool mounted, float speed, params TripLeg[] legs)
        => WayShape.Of(new TripPlan(legs, false, "", null) { Times = new TripTimeModel { RideSpeed = speed } },
            new TripRequest(legs[0].Points[0], legs[^1].Points[^1], 1f, MayFly: false, MayMount: mounted, Mounted: mounted, Flying: false, Diving: false));

    private static TripLeg Walk(params Vector3[] points) => new(LegKind.Walk, points);

    [Fact]
    public void AStraightWayHasNoShapeAtAll()
        => Assert.Equal(default, Shape(false, Walk(new(0, 0, 0), new(0, 3, 20), new(0, -2, 50))));

    [Fact]
    public void ASharpCornerCountsInFullAndAWideBowForAboutAQuarter()
    {
        var sharp = Shape(false, Walk(new(0, 0, 0), new(0, 0, 20), new(20, 0, 20)));
        Assert.Equal((0, 1), (sharp.Stops, sharp.Corners));
        Assert.InRange(sharp.Weighted, 85, 91);
        // The same 90 degrees on a radius of 30 yalms.
        var bow = Shape(false, Walk([.. Enumerable.Range(0, 31).Select(i => new Vector3(30 - 30 * MathF.Cos(i * MathF.PI / 60), 0, 30 * MathF.Sin(i * MathF.PI / 60)))]));
        Assert.Equal((0, 0), (bow.Stops, bow.Corners));
        Assert.InRange(bow.Weighted, 20, 35);
    }

    [Fact]
    public void ARunnerPausesOnlyWhereItTurnsBack()
    {
        Assert.Equal(0, Shape(false, Walk(new(0, 0, 0), new(0, 0, 20), new(20, 0, 20))).Stops);
        Assert.Equal(1, Shape(false, Walk(new(0, 0, 0), new(0, 0, 20), new(10, 0, 5))).Stops);
    }

    /// <summary>The same corner and speeds as NavRiddenTurnTests.ACornerWithNoRoomInsideOrOut...: what counts as a stop is where the trip stands.</summary>
    [Fact]
    public void AMountStandsOnlyWhereTheTripFindsNoCurveForACornerOrMustPassItExactly()
    {
        var corner = Walk(new(0, 0, 0), new(0, 0, 40), new(40, 0, 40));
        // No room found inside or out: at 12 yalms a second the safe cut is ridden at the faster rate, at 16 the mount stands.
        Assert.Equal(0, Ridden(true, 12, corner).Stops);
        Assert.Equal(1, Ridden(true, 16, corner).Stops);
        // Room inside, or to swing out.
        Assert.Equal(0, Ridden(true, 16, corner with { TurnRoom = new Dictionary<int, float> { [1] = 2f } }).Stops);
        Assert.Equal(0, Ridden(true, 16, corner with { TurnOut = new Dictionary<int, float> { [1] = RiddenTurn.SwingTries[^1] } }).Stops);
        // That room is no use without the way to turn in over.
        var tight = Walk(new(0, 0, 38.5f), new(0, 0, 40), new(40, 0, 40)) with { TurnRoom = new Dictionary<int, float> { [1] = 2f } };
        Assert.Equal(1, Ridden(true, 16, tight).Stops);
        Assert.Equal(1, Ridden(true, 12, corner with { Pinned = new HashSet<int> { 1 } }).Stops);
        // Back the way it came: too sharp for any curve.
        Assert.Equal(1, Ridden(true, 6, Walk(new(0, 0, 0), new(0, 0, 40), new(2, 0, 5))).Stops);
    }

    [Fact]
    public void ALinkIsAStopAndNoTurn()
    {
        var link = new TripLeg(LegKind.Link, [new(0, 0, 20), new(50, 10, 20)]);
        var shape = Shape(false, Walk(new(0, 0, 0), new(0, 0, 20)), link, Walk(new(50, 10, 20), new(50, 10, 0)));
        Assert.Equal(new WayShape(1, 0, 0), shape);
    }

    [Theory]
    [InlineData(LinkKind.Jump, 1)]
    [InlineData(LinkKind.Drop, 0)]
    public void AJumpIsLinedUpForStandingADropIsWalkedOff(LinkKind kind, int stops)
    {
        Vector3 from = new(0, 0, 20), to = new(0, 0, 23);
        var crossing = new TripLeg(LegKind.Crossing, [from, to], Crossing: new GroundLink(from, to, kind, false, 1));
        Assert.Equal(new WayShape(stops, 0, 0), Shape(false, Walk(new(0, 0, 0), from), crossing, Walk(to, new(0, 0, 40))));
    }
}
