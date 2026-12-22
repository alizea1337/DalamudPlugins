using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

public class LandingTests
{
    [Fact]
    public void AnIdleHoverCanUseOnlyAnOpenFloorJoinedToTheTarget()
    {
        var stand = Vector3.Zero;
        var high = new Vector3(4, 6, 0);
        var close = new Vector3(2, 0, 0);
        var open = new Vector3(6, 0, 0);
        var covered = new Vector3(0, 0, 4);
        var disconnected = new Vector3(4, 0, 0);
        Vector3? Find(params Vector3[] candidates) => Landing.OpenApproach(stand, candidates,
            p => p == covered, (a, b) => a != disconnected);
        Assert.Null(Find(high));
        Assert.Null(Find(close));
        Assert.Null(Find(covered));
        Assert.Null(Find(disconnected));
        Assert.Equal(open, Find(high, close, covered, disconnected, open));
    }

    [Fact]
    public void ALaunchFromUnderARoofWalksAroundToTheNearestOpenSpot()
    {
        // Camp Riversmeet: every spot a straight walk reaches is under the tents; open ground lies round a corner.
        var stand = Vector3.Zero;
        var covered = new Vector3(9, 0, 0);
        var open = new Vector3(0, 0, 12);
        var farther = new Vector3(0, 0, -16);
        var high = new Vector3(-9, 6, 0);
        var asked = new List<Vector3>();
        IReadOnlyList<Vector3>? Way(Vector3 from, Vector3 to)
        {
            asked.Add(to);
            return [from, new Vector3(5, 0, 5), to];
        }
        var way = Landing.LaunchPath(stand, [farther, high, covered, open], p => p == covered, Way);
        Assert.Equal([stand, new Vector3(5, 0, 5), open], way);
        Assert.Equal([open], asked);
    }

    [Fact]
    public void ALaunchWalkIsntTakenWhenTheWayIsMissingOrALongDetour()
    {
        var stand = Vector3.Zero;
        var open = new Vector3(0, 0, 10);
        Assert.Null(Landing.LaunchPath(stand, [open], _ => false, (_, _) => null));
        Assert.Null(Landing.LaunchPath(stand, [open], _ => false, (a, b) => [a, new Vector3(40, 0, 0), b]));
        Assert.Null(Landing.LaunchPath(stand, [open], _ => false, (a, b) => [a, new Vector3(0, 0, 4)]));
    }

    [Fact]
    public void ALaunchSearchAsksForAFewWaysAtMost()
    {
        var stand = Vector3.Zero;
        var spots = Enumerable.Range(0, 30).Select(i => new Vector3(10 + i, 0, 0)).ToArray();
        var asked = 0;
        Assert.Null(Landing.LaunchPath(stand, spots, _ => false, (_, _) => { asked++; return null; }));
        Assert.Equal(Landing.LaunchWays, asked);
    }

    [Fact]
    public void ALaunchSearchCountsSpotsSnappedTogetherOnceAndLooksForRoofsAFewTimesAtMost()
    {
        var stand = Vector3.Zero;
        var edge = new Vector3(10, 0, 0);
        var asked = new List<Vector3>();
        Landing.LaunchPath(stand, [edge, edge + new Vector3(0.5f, 0, 0), new Vector3(0, 0, 12)], _ => false, (_, b) => { asked.Add(b); return null; });
        Assert.Equal([edge, new Vector3(0, 0, 12)], asked);
        var looks = 0;
        var covered = Enumerable.Range(0, 40).Select(i => new Vector3(10 + 2 * i, 0, 0)).ToArray();
        Assert.Null(Landing.LaunchPath(stand, covered, _ => { looks++; return true; }, (_, _) => throw new InvalidOperationException()));
        Assert.Equal(Landing.LaunchLooks, looks);
    }

    [Fact]
    public void WalkToResearchingwayUsesTheIndoorRouteOnlyWhenItReachesHisStand()
    {
        var from = new Vector3(-11, 1.9f, 12);
        var stand = new Vector3(-16, 1.7f, 16.1f);
        Assert.True(Landing.IndoorWalk([from, stand], stand, 1.5f, _ => true, out _));
        Assert.False(Landing.IndoorWalk([from, new(-12.2f, 1.6f, 12.2f)], stand, 1.5f, _ => true, out _));
        Assert.False(Landing.IndoorWalk([from, stand + new Vector3(0, 6, 0)], stand, 1.5f, _ => true, out _));
        Assert.False(Landing.IndoorWalk([], stand, 1.5f, _ => true, out _));
    }

    [Fact]
    public void CoveredStairsAreAWalkButSeparateBuildingsKeepTheOutdoorApproach()
    {
        var stairs = new Vector3(20, 4, 0);
        var goal = new Vector3(56, 8, 0);
        Vector3[] path = [Vector3.Zero, stairs, goal];
        Assert.True(Landing.IndoorWalk(path, goal, 1.5f, _ => true, out _));
        Assert.False(Landing.IndoorWalk(path, goal, 1.5f, p => p.X < 24 || p.X > 40, out _));
    }

    [Fact]
    public void TheFirstOpenPointFollowsTheWalkThroughTheDoorEvenForAnUnreachableGoal()
    {
        // The target is east across a chasm. The building opens to the west.
        var target = new Vector3(300, 0, 0);
        Vector3[] path = [Vector3.Zero, new(-18, 0, 0), new(-18, 0, 20), new(80, 0, 20)];
        var covered = Landing.IndoorWalk(path, target, 1, p => p.X > -10, out var exit);
        Assert.False(covered);
        Assert.Equal(new Vector3(-12, 0, 0), exit);
    }

    [Fact]
    public void APartialCoveredWalkDoesNotInventAnExitAndTheRoofChecksStayBounded()
    {
        var checks = 0;
        Assert.False(Landing.IndoorWalk([Vector3.Zero, new(600, 0, 0)], new(900, 0, 0), 1, _ => { checks++; return true; }, out var exit));
        Assert.Null(exit);
        Assert.Equal(32, checks);
    }

    // Templeton in the Observatorium (Coerthas Central Highlands): the ground floor of a building.
    private static readonly Vector3 Target = new(-240, 280, 330);

    /// <summary>A building reaching 12 yalms each way from the target (its roof covers everything inside), open ground around it.</summary>
    private static bool UnderTheRoof(Vector3 p) => MathF.Abs(p.X - Target.X) < 12 && MathF.Abs(p.Z - Target.Z) < 12;

    [Fact]
    public void ARingIsTwelvePointsAtItsRadiusAndTheTargetsHeight()
    {
        var ring = Landing.Ring(Target, 10).ToList();
        Assert.Equal(Landing.Directions, ring.Count);
        Assert.All(ring, p =>
        {
            Assert.Equal(Target.Y, p.Y);
            Assert.Equal(10f, Landing.Flat(p, Target), 3);
        });
        Assert.Equal(12, ring.Select(p => (MathF.Round(p.X, 2), MathF.Round(p.Z, 2))).Distinct().Count());
    }

    [Fact]
    public void TheNearestOpenSpotOnTheFirstRingThatHasOneIsTaken()
    {
        var search = new LandingSearch(Target);
        var steps = 0;
        while (!search.Done)
        {
            search.Step(p => p, UnderTheRoof);
            steps++;
        }
        // The 6- and 10-yalm rings are under the roof; the 15-yalm ring is outside the walls.
        Assert.NotNull(search.Found);
        Assert.False(UnderTheRoof(search.Found!.Value));
        Assert.Equal(3, steps);
        Assert.InRange(Vector3.Distance(search.Found.Value, Target), 14.9f, 15.1f);
    }

    [Fact]
    public void ASpotFoundOnTheMeshNearASampleCounts()
    {
        // The mesh only outside the building's east door: every sample within reach of it snaps to it.
        var door = Target + new Vector3(13, 0.4f, 0);
        var search = new LandingSearch(Target);
        while (!search.Done) search.Step(p => Vector3.Distance(p, door) < 9 ? door : null, UnderTheRoof);
        Assert.Equal(door, search.Found);
        Assert.Equal(1, search.Rings);
        // Three samples of the first ring snap to it; it's checked for a roof once.
        Assert.Equal(Landing.Directions, search.Lookups);
        Assert.Equal(1, search.RoofChecks);
    }

    [Fact]
    public void SpotsFarAboveOrBelowTheTargetAreLeftOut()
    {
        // Only the roof (12 up) and the cellar (11 down) are open: another floor, not a way in.
        var search = new LandingSearch(Target);
        var flip = false;
        while (!search.Done)
            search.Step(p => (flip = !flip) ? p + new Vector3(0, 12, 0) : p - new Vector3(0, 11, 0), _ => false);
        Assert.Null(search.Found);
        Assert.True(search.OffLevel > 0);
        Assert.Equal(0, search.RoofChecks);
    }

    [Fact]
    public void NothingOpenWithinFortyYalmsFindsNothing()
    {
        var search = new LandingSearch(Target);
        var lookups = new List<int>();
        while (!search.Done)
        {
            var before = search.Lookups;
            search.Step(p => p, _ => true);
            lookups.Add(search.Lookups - before);
        }
        Assert.Null(search.Found);
        Assert.Equal(Landing.Radii.Length, search.Rings);
        // One ring per step: twelve lookups at most.
        Assert.All(lookups, n => Assert.Equal(Landing.Directions, n));
        Assert.Equal(Landing.Radii.Length * Landing.Directions, search.Covered);
    }

    [Fact]
    public void ADoneSearchAsksNothingMore()
    {
        var search = new LandingSearch(Target);
        search.Step(p => p, _ => false);
        Assert.True(search.Done);
        var asked = 0;
        search.Step(p => { asked++; return p; }, _ => false);
        Assert.Equal(0, asked);
    }

    [Theory]
    [InlineData(0f, 0f, true)]
    [InlineData(1.9f, 0f, true)]
    [InlineData(1.5f, 1.5f, false)]
    [InlineData(3f, 0f, false)]
    public void GettingOffInTheAirOnlyRightAboveTheSpot(float dx, float dz, bool safe)
        // Height doesn't matter: the mount comes straight down.
        => Assert.Equal(safe, Landing.RightAboveIt(Target + new Vector3(dx, 25, dz), Target));

    [Theory]
    // Coming down on a floor point: twelve seconds, then the trip goes on as before.
    [InlineData(12, false, false)]
    [InlineData(12.1, false, true)]
    // The navigation's own landing under way isn't cut into at twelve; one that hangs is still over after thirty-six.
    [InlineData(12.1, true, false)]
    [InlineData(36, true, false)]
    [InlineData(36.1, true, true)]
    public void Coming_down_is_given_up_after_twelve_seconds_and_a_landing_under_way_after_thirty_six(double seconds, bool ownLanding, bool over)
        => Assert.Equal(over, Landing.DescentOver(TimeSpan.FromSeconds(seconds), ownLanding));
}
