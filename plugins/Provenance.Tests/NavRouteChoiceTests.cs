using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// Choosing among a trip's candidate ways by score: the best, or a draw among those within 10 % or 5 seconds of it
/// (whichever is more), the best the likeliest; never a fallback, a dropped search or a way outside the leeway.
/// </summary>
public class NavRouteChoiceTests
{
    private static RouteCandidate Way(RouteKind kind, float seconds, bool fallback = false, bool dropped = false)
        => new(kind, seconds, default, fallback, dropped);

    [Fact]
    public void TheLeewayIsTenPerCentOrFiveSecondsWhicheverIsMore()
    {
        Assert.Equal(5f, RouteChoice.Leeway(20f));
        Assert.Equal(5f, RouteChoice.Leeway(50f));
        Assert.Equal(12f, RouteChoice.Leeway(120f), 3);
    }

    [Fact]
    public void OverManySeedsOnlyWaysInsideTheLeewayAreDrawnAndTheBestMostOften()
    {
        // Best 100 s: the leeway is 10 s, so 104 and 109 may be drawn, 111 never.
        var ways = new[] { Way(RouteKind.Ground, 104), Way(RouteKind.Links, 100), Way(RouteKind.Flight, 111), Way(RouteKind.Ground, 109) };
        var counts = new int[ways.Length];
        for (var seed = 0; seed < 4000; seed++) counts[RouteChoice.Choose(ways, new TripVariation(seed))]++;
        Assert.Equal(0, counts[2]);
        Assert.True(counts[1] > counts[0] && counts[0] > counts[3], string.Join(", ", counts));
        // The weights fall in a straight line from 1 at the best to 0.25 at the edge: 1, 0.7, 0.325 of 2.025.
        Assert.InRange(counts[1] / 4000.0, 0.44, 0.55);
        Assert.InRange(counts[3] / 4000.0, 0.12, 0.20);
    }

    [Fact]
    public void TheSameSeedChoosesTheSameAndOtherSeedsVary()
    {
        var ways = new[] { Way(RouteKind.Ground, 30), Way(RouteKind.Links, 31) };
        var picks = new HashSet<int>();
        for (var seed = 0; seed < 50; seed++)
        {
            var pick = RouteChoice.Choose(ways, new TripVariation(seed));
            Assert.Equal(pick, RouteChoice.Choose(ways, new TripVariation(seed)));
            picks.Add(pick);
        }
        Assert.Equal(2, picks.Count);
    }

    [Fact]
    public void ExactModeAlwaysTakesTheBest()
    {
        var ways = new[] { Way(RouteKind.Ground, 30), Way(RouteKind.Links, 29.5f), Way(RouteKind.Ground, 31) };
        for (var seed = 0; seed < 200; seed++) Assert.Equal(1, RouteChoice.Choose(ways, new TripVariation(seed, Exact: true)));
    }

    [Fact]
    public void FallbacksAndDroppedSearchesAreNeverTakenWhileAnotherWayIsThere()
    {
        var ways = new[] { Way(RouteKind.Ground, 10, fallback: true), Way(RouteKind.Flight, 40), Way(RouteKind.Links, 0, dropped: true) };
        for (var seed = 0; seed < 200; seed++) Assert.Equal(1, RouteChoice.Choose(ways, new TripVariation(seed)));
    }

    [Fact]
    public void AKeptKindWinsInsideTheLeewayAndTheBestOtherwise()
    {
        var ways = new[] { Way(RouteKind.Ground, 30), Way(RouteKind.Links, 27) };
        Assert.Equal(0, RouteChoice.Choose(ways, new TripVariation(1) { Keep = RouteKind.Ground }));
        var far = new[] { Way(RouteKind.Ground, 40), Way(RouteKind.Links, 27) };
        Assert.Equal(1, RouteChoice.Choose(far, new TripVariation(1) { Keep = RouteKind.Ground }));
    }

    [Fact]
    public void RisksAddToTheScoreAndStayingMountedTakesTwoSecondsOff()
    {
        var risk = new RouteRisk(Jumps: RouteRisk.JumpSeconds, Drops: 2 * RouteRisk.DropSeconds, Mounted: -RouteRisk.StaysMountedSeconds);
        var way = new RouteCandidate(RouteKind.Ground, 20, risk);
        Assert.Equal(20 + 2.5f + 1.6f - 2f, way.Score, 3);
        Assert.Equal("jumps 2.5, drops 1.6, stays mounted -2.0", risk.ToString());
        Assert.True(float.IsPositiveInfinity(Way(RouteKind.Links, 3, dropped: true).Score));
    }

    [Fact]
    public void TheRiskValuesAreTheAgreedStartingValues()
    {
        Assert.Equal(2.5f, RouteRisk.JumpSeconds);
        Assert.Equal(0.8f, RouteRisk.DropSeconds);
        Assert.Equal((1f, 20f, 1.5f), (RouteRisk.NarrowSeconds, RouteRisk.NarrowStretch, RouteRisk.NarrowWidth));
        Assert.Equal(5f, RouteRisk.UnbuiltSeconds);
        Assert.Equal(1f, RouteRisk.TakeOffSeconds);
        Assert.Equal(2f, RouteRisk.StaysMountedSeconds);
        // Replay names: the second ways came after the first three, which keep their values.
        Assert.Equal(new[] { RouteKind.Ground, RouteKind.Flight, RouteKind.Links, RouteKind.SecondGround, RouteKind.SecondFlight },
            System.Enum.GetValues<RouteKind>().ToArray());
    }
}
