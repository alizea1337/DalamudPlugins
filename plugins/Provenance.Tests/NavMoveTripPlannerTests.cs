using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Logic.Nav.Air;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Nav.Maps;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// Planning a trip: on foot (riding when it is far), or flying where that is allowed and worth it, landing on ground
/// below the end of the flight and walking the rest; plain reasons where it can't be done.
/// </summary>
public class NavMoveTripPlannerTests
{
    /// <summary>Maps as plain answers: a straight walk unless told otherwise, flight everywhere above y = 0.</summary>
    private sealed class FakeMaps : ITripMaps
    {
        public Func<Vector3, Vector3, NavAnswer<GroundPath?>> WalkAnswer = (a, b) => Ready(Straight(a, b));
        public NavStatus Flight = NavStatus.Ready;
        public Func<Vector3, Vector3?> AirNearAnswer = p => new Vector3(p.X, Math.Max(p.Y, 2f), p.Z);
        public Func<Vector3, Vector3, AirPath> FlyAnswer = (a, b) => AirPaths.Straight(a, b);
        public Func<Vector3, float?> GroundUnderAnswer = _ => 0f;
        public readonly List<(Vector3, Vector3)> Walks = new();

        public Task<NavAnswer<GroundPath?>> Walk(Vector3 from, Vector3 to, CancellationToken cancel)
        {
            Walks.Add((from, to));
            return Task.FromResult(WalkAnswer(from, to));
        }

        public Task<NavStatus> FlightReady(CancellationToken cancel) => Task.FromResult(Flight);
        public Vector3? Lift(Vector3 point, AirMode mode) => new Vector3(point.X, Math.Max(point.Y, 2f), point.Z);
        public Vector3? AirNear(Vector3 point, AirMode mode, Vector3 from) => AirNearAnswer(point);
        public AirPath Fly(Vector3 from, Vector3 to, AirMode mode) => FlyAnswer(from, to);
        public float? GroundUnder(Vector3 point, float depth) => GroundUnderAnswer(point);
    }

    private static NavAnswer<GroundPath?> Ready(GroundPath p) => new(NavStatus.Ready, p);

    private static GroundPath Straight(Vector3 a, Vector3 b) => new(PathEnd.Complete, new[] { a, b }, polygons: 2);

    private static TripRequest Request(Vector3 to, bool mayFly = false, bool mounted = false, float range = 1f, bool mayMount = true)
        => new(Vector3.Zero, to, range, mayFly, mayMount, mounted, Flying: false, Diving: false);

    private static TripPlan Plan(FakeMaps maps, TripRequest r, params NavLink[] links)
        => TripPlanner.Plan(maps, r, CancellationToken.None, links).GetAwaiter().GetResult();

    private static NavLink Lift(Vector3 from, Vector3 to, uint id = 131092)
        => new(id, 128, LinkTableKind.Lift, new LinkHolder(LinkTrigger.Npc, 1003597), from, to, id, 0, 0, 0, Array.Empty<uint>(), false, 0, false, 0, "");

    /// <summary>Two floors, joined on foot only far round: a walk between them takes this long, and none at all when 0.</summary>
    private static FakeMaps TwoFloors(float round)
        => new()
        {
            WalkAnswer = (a, b) => (a.Y > 50) == (b.Y > 50) ? Ready(Straight(a, b))
                : round > 0 ? Ready(new GroundPath(PathEnd.Complete, new[] { a, new Vector3(a.X + round / 2, a.Y, a.Z), b }, polygons: 3))
                : Ready(new GroundPath(PathEnd.Unreachable, new[] { a, a + new Vector3(1, 0, 0) }, polygons: 1)),
        };

    [Fact]
    public void ALiftOnTheWayIsWalkedToTakenAndTheRestWalked()
    {
        var plan = Plan(TwoFloors(600), Request(new Vector3(20, 90, 0)), Lift(new(5, 0, 0), new(5, 90, 5)));

        Assert.Null(plan.Failure);
        Assert.Equal(new[] { LegKind.Walk, LegKind.Link, LegKind.Walk }, plan.Legs.Select(l => l.Kind));
        Assert.Equal(131092u, plan.Legs[1].Link!.Id);
        Assert.Equal(new Vector3(5, 90, 5), plan.Legs[2].Points[0]);
        Assert.Equal(new Vector3(20, 90, 0), plan.Legs[2].Points[^1]);
        // A short walk to the lift isn't ridden.
        Assert.False(plan.MountFirst);
    }

    [Fact]
    public void AGoalNoWalkReachesIsReachedOverALink()
    {
        var plan = Plan(TwoFloors(0), Request(new Vector3(20, 90, 0)), Lift(new(5, 0, 0), new(5, 90, 5)));
        Assert.Null(plan.Failure);
        Assert.Contains(plan.Legs, l => l.Kind == LegKind.Link);
    }

    [Fact]
    public void AQuickWalkIsNotTradedForALinkAndNeedsNoMoreSearches()
    {
        var maps = TwoFloors(600);
        var plan = Plan(maps, Request(new Vector3(20, 0, 0)), Lift(new(5, 0, 0), new(5, 90, 5)));
        Assert.Equal(LegKind.Walk, Assert.Single(plan.Legs).Kind);
        Assert.Single(maps.Walks);
    }

    [Fact]
    public void AStandingAtTheLiftNeedsNoWalkFirst()
    {
        var plan = Plan(TwoFloors(0), Request(new Vector3(20, 90, 0)), Lift(new(0.5f, 0, 0), new(5, 90, 5)));
        Assert.Equal(new[] { LegKind.Link, LegKind.Walk }, plan.Legs.Select(l => l.Kind));
    }

    [Fact]
    public void AShortTripIsWalked()
    {
        var plan = Plan(new FakeMaps(), Request(new Vector3(0, 0, 20)));
        Assert.Null(plan.Failure);
        var leg = Assert.Single(plan.Legs);
        Assert.Equal(LegKind.Walk, leg.Kind);
        Assert.False(plan.MountFirst);
    }

    [Fact]
    public void AFarTripOnTheGroundIsRiddenWhenMountingIsAllowed()
    {
        Assert.True(Plan(new FakeMaps(), Request(new Vector3(0, 0, 200))).MountFirst);
        Assert.False(Plan(new FakeMaps(), Request(new Vector3(0, 0, 200), mayMount: false)).MountFirst);
        Assert.False(Plan(new FakeMaps(), Request(new Vector3(0, 0, 200), mounted: true)).MountFirst);
    }

    [Fact]
    public void AFarTripIsFlownLandingOnTheGroundBelowTheEnd()
    {
        var maps = new FakeMaps();
        var plan = Plan(maps, Request(new Vector3(0, 0, 300), mayFly: true));
        Assert.Null(plan.Failure);
        Assert.True(plan.MountFirst);
        var leg = Assert.Single(plan.Legs);
        Assert.Equal(LegKind.Fly, leg.Kind);
        Assert.True(leg.Land);
        // It ends just over the ground at the goal.
        Assert.Equal(300f, leg.Points[^1].Z, 3);
        Assert.InRange(leg.Points[^1].Y, 0.4f, 1.6f);
    }

    [Fact]
    public void AShortTripIsWalkedEvenWhereFlyingIsAllowed()
    {
        var plan = Plan(new FakeMaps(), Request(new Vector3(0, 0, 25), mayFly: true));
        Assert.Equal(LegKind.Walk, Assert.Single(plan.Legs).Kind);
    }

    [Fact]
    public void NoWayOnFootAndNoFlyingHereFailsWithAReason()
    {
        var maps = new FakeMaps
        {
            WalkAnswer = (a, b) => Ready(new GroundPath(PathEnd.Unreachable, new[] { a, new Vector3(0, 0, 120) }, polygons: 5)),
            Flight = NavStatus.NoFlightHere,
        };
        var plan = Plan(maps, Request(new Vector3(0, 0, 300), mayFly: true));
        Assert.NotNull(plan.Failure);
        Assert.Contains("on foot", plan.Failure);
        Assert.Contains("180", plan.Failure);
    }

    [Fact]
    public void AFailedFlightMapMeansTheGroundWithAPlainWord()
    {
        var maps = new FakeMaps { Flight = NavStatus.NoFlightMap };
        var plan = Plan(maps, Request(new Vector3(0, 0, 300), mayFly: true));
        Assert.Null(plan.Failure);
        Assert.Equal(LegKind.Walk, Assert.Single(plan.Legs).Kind);
        Assert.Contains("flight map", plan.Note);
    }

    [Fact]
    public void AWayThatEndsRightBesideTheGoalCountsAsThere()
    {
        // The goal's nearest floor is the hollow inside of a rock: the way ends on the ground joined to the character, beside it.
        var maps = new FakeMaps
        {
            WalkAnswer = (a, b) => Ready(new GroundPath(PathEnd.Unreachable, new[] { a, new Vector3(0, 1.2f, 49.2f) }, polygons: 5)),
        };
        var plan = Plan(maps, Request(new Vector3(0, 0, 50), range: 2f));
        Assert.Null(plan.Failure);
        Assert.Equal(LegKind.Walk, Assert.Single(plan.Legs).Kind);
    }

    [Fact]
    public void AGoalInATunnelIsFlownToItsMouthAndWalkedTheRest()
    {
        var goal = new Vector3(0, 0, 300);
        var maps = new FakeMaps
        {
            // Inside the tunnel (z beyond 270) there's no open air within reach.
            AirNearAnswer = p => p.Z > 270 ? null : new Vector3(p.X, Math.Max(p.Y, 2f), p.Z),
            WalkAnswer = (a, b) => Ready(new GroundPath(PathEnd.Complete, new[] { a, new Vector3(0, 0, 150), b }, polygons: 9)),
        };
        var plan = Plan(maps, Request(goal, mayFly: true));
        Assert.Null(plan.Failure);
        Assert.Equal(2, plan.Legs.Count);
        Assert.Equal(LegKind.Fly, plan.Legs[0].Kind);
        Assert.True(plan.Legs[0].Land);
        Assert.InRange(plan.Legs[0].Points[^1].Z, 240f, 270f);
        Assert.Equal(LegKind.Walk, plan.Legs[1].Kind);
        Assert.Equal(goal, plan.Legs[1].Points[^1]);
    }

    [Fact]
    public void AWayOverADropOrJumpOfTheMapIsNotWalkedYet()
    {
        var maps = new FakeMaps
        {
            WalkAnswer = (a, b) => Ready(new GroundPath(PathEnd.Complete, new[] { a, new Vector3(0, 0, 10), new Vector3(0, 0, 80), b }, polygons: 9,
                links: new[] { (1, 7u) })),
        };
        var plan = Plan(maps, Request(new Vector3(0, 0, 100)));
        Assert.NotNull(plan.Failure);
        Assert.Contains("jump", plan.Failure);
        Assert.False(plan.Retryable);
    }

    [Fact]
    public void TheMapStillBuildingIsSaidPlainly()
    {
        var maps = new FakeMaps { WalkAnswer = (_, _) => new NavAnswer<GroundPath?>(NavStatus.NotReady, null) };
        var plan = Plan(maps, Request(new Vector3(0, 0, 100)));
        Assert.Contains("still being built", plan.Failure);
        Assert.True(plan.Retryable);
    }

    [Fact]
    public void StandingOffTheMapIsSaidPlainly()
    {
        var maps = new FakeMaps { WalkAnswer = (_, _) => Ready(new GroundPath(PathEnd.StartOffMesh)) };
        Assert.Contains("where you stand", Plan(maps, Request(new Vector3(0, 0, 100))).Failure);
    }

    [Fact]
    public void InTheAirWithNoFlightMapTheCharacterLandsFirst()
    {
        var maps = new FakeMaps { Flight = NavStatus.NoFlightMap };
        var r = new TripRequest(new Vector3(0, 30, 0), new Vector3(0, 0, 100), 1f, MayFly: true, MayMount: true, Mounted: true, Flying: true, Diving: false);
        var plan = Plan(maps, r);
        Assert.Null(plan.Failure);
        Assert.Equal(LegKind.Fly, plan.Legs[0].Kind);
        Assert.True(plan.Legs[0].Land);
        Assert.Equal(LegKind.Walk, plan.Legs[^1].Kind);
    }

    [Fact]
    public void FromTheAirAGoalInATunnelIsFlownToTheGroundJoinedToItThenWalked()
    {
        var goal = new Vector3(0, 0, 300);
        var maps = new FakeMaps
        {
            AirNearAnswer = p => p.Z > 270 ? null : new Vector3(p.X, Math.Max(p.Y, 2f), p.Z),
            WalkAnswer = (a, b) => Ready(new GroundPath(PathEnd.Complete, new[] { a, new Vector3(0, 0, 150), b }, polygons: 9)),
        };
        var r = new TripRequest(new Vector3(0, 30, 0), goal, 1f, MayFly: true, MayMount: true, Mounted: true, Flying: true, Diving: false);
        var plan = Plan(maps, r);
        Assert.Null(plan.Failure);
        Assert.Equal(2, plan.Legs.Count);
        Assert.Equal(LegKind.Fly, plan.Legs[0].Kind);
        Assert.True(plan.Legs[0].Land);
        Assert.InRange(plan.Legs[0].Points[^1].Z, 240f, 270f);
        Assert.Equal(goal, plan.Legs[1].Points[^1]);
        // The way to the mouth was asked from the goal: its ground is the goal's own.
        Assert.Contains(maps.Walks, w => w.Item1 == goal);
    }

    [Fact]
    public void AWalkGetsThereOnlyAsTheTripJudgesIt()
    {
        var goal = new Vector3(0, 0, 100);
        Assert.True(TripPlanner.WalkGetsThere(Straight(Vector3.Zero, goal), goal, 1f));
        // Ending right beside it counts; a way over a drop or a jump of the map doesn't (the mover doesn't take them yet).
        Assert.True(TripPlanner.WalkGetsThere(new GroundPath(PathEnd.Unreachable, new[] { Vector3.Zero, new Vector3(0, 0, 99) }), goal, 1f));
        Assert.False(TripPlanner.WalkGetsThere(new GroundPath(PathEnd.Complete, new[] { Vector3.Zero, new Vector3(0, -3, 50), goal }, links: new[] { (1, 7u) }), goal, 1f));
        Assert.False(TripPlanner.WalkGetsThere(new GroundPath(PathEnd.Unreachable, new[] { Vector3.Zero, new Vector3(0, 0, 80) }), goal, 1f));
        Assert.False(TripPlanner.WalkGetsThere(new GroundPath(PathEnd.GoalOffMesh, new[] { Vector3.Zero, goal }), goal, 1f));
    }
}

/// <summary>Flight paths for the fake maps.</summary>
internal static class AirPaths
{
    public static AirPath Straight(Vector3 a, Vector3 b)
        => new(AirEnd.Complete, AirReason.None, new[] { new AirPoint(a, AirMedium.Air), new AirPoint(b, AirMedium.Air) }, Vector3.Distance(a, b), 1);
}
