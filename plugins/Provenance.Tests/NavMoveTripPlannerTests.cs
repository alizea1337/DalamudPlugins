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
using Provenance.Core.Logic.Run;
using Provenance.Modules.Ocean.Logic;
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
        public Task<NavAnswer<GroundPath?>>? PendingWalk;
        public NavStatus Flight = NavStatus.Ready;
        public Func<Vector3, Vector3?> AirNearAnswer = p => new Vector3(p.X, Math.Max(p.Y, 2f), p.Z);
        /// <summary>The free water near a point, for a way that may dive: none of its own unless told.</summary>
        public Func<Vector3, Vector3?>? WaterNearAnswer;
        public Func<Vector3, Vector3?> DiveSurfaceAnswer = _ => null;
        public Func<Vector3, Vector3, AirPath> FlyAnswer = (a, b) => AirPaths.Straight(a, b);
        public Func<Vector3, float?> GroundUnderAnswer = _ => 0f;
        public Func<Vector3, NavStatus> GroundStatus = _ => NavStatus.Ready;
        /// <summary>Ground that is a small island of its own (a roof, a ledge): none unless told.</summary>
        public Func<Vector3, bool?> SmallIslandAnswer = _ => false;
        public Func<Vector3, Vector3, bool> ClosedGate = (_, _) => false;
        public Func<Vector3, Vector3, bool> ClearGround = (_, _) => false;
        public Func<Vector3, Vector3, bool> ClearAir = (_, _) => false;
        /// <summary>The room to either side of a stretch, and room to take off forward: unknown unless told.</summary>
        public Func<Vector3, Vector3, SideRoom?> WidthAnswer = (_, _) => null;
        /// <summary>How far the nearest wall is from a point: unknown unless told.</summary>
        public Func<Vector3, float, WallRoom?> WallAnswer = (_, _) => null;
        /// <summary>A drawn spot round a point: none unless told.</summary>
        public Func<Vector3, float, ulong, Vector3?> SpotAnswer = (_, _, _) => null;
        public Func<Vector3, Vector3, bool?> TakeOffRoom = (_, _) => null;
        public TimeSpan TimeLeft = Timeout.InfiniteTimeSpan;
        /// <summary>Walks after this many are never answered (a search the map hasn't finished).</summary>
        public int AnswerOnly = int.MaxValue;
        public readonly List<(Vector3, Vector3)> Walks = new();
        /// <summary>The walks asked for while the planner said it is checking a landing.</summary>
        public readonly List<(Vector3, Vector3)> LandingWalks = new();
        public bool Landing { get; private set; }

        public IDisposable? CheckingLanding()
        {
            Landing = true;
            return new LandingChecked(this);
        }

        private sealed class LandingChecked(FakeMaps maps) : IDisposable
        {
            public void Dispose() => maps.Landing = false;
        }

        public Task<NavAnswer<GroundPath?>> Walk(Vector3 from, Vector3 to, CancellationToken cancel)
        {
            Walks.Add((from, to));
            if (Landing) LandingWalks.Add((from, to));
            if (Walks.Count > AnswerOnly) return new TaskCompletionSource<NavAnswer<GroundPath?>>().Task;
            return PendingWalk ?? Task.FromResult(WalkAnswer(from, to));
        }

        public SideRoom? FreeWidth(Vector3 from, Vector3 to, float reach) => WidthAnswer(from, to);
        public WallRoom? WallDistance(Vector3 point, float reach) => WallAnswer(point, reach);
        public Vector3? RandomPointWithin(Vector3 center, float radius, float rise, ulong bits) => SpotAnswer(center, radius, bits);
        public bool? ForwardTakeOffRoom(Vector3 from, Vector3 toward) => TakeOffRoom(from, toward);
        public TimeSpan SearchTime => TimeLeft;

        public Task<NavStatus> FlightReady(CancellationToken cancel) => Task.FromResult(Flight);
        public Vector3? Lift(Vector3 point, AirMode mode) => new Vector3(point.X, Math.Max(point.Y, 2f), point.Z);
        public Vector3? AirNear(Vector3 point, AirMode mode, Vector3 from)
            => mode != AirMode.Fly && WaterNearAnswer != null ? WaterNearAnswer(point) : AirNearAnswer(point);
        public Vector3? DiveSurface(Vector3 free) => DiveSurfaceAnswer(free);
        public AirPath Fly(Vector3 from, Vector3 to, AirMode mode) => FlyAnswer(from, to);
        public NavAnswer<float?> GroundUnder(Vector3 point, float depth) => new(GroundStatus(point), GroundUnderAnswer(point));
        public bool? SmallIsland(Vector3 point) => SmallIslandAnswer(point);
        public bool QuestGateAhead(Vector3 from, Vector3 to) => ClosedGate(from, to);
        public bool GroundTurnClear(Vector3 from, Vector3 to) => ClearGround(from, to);
        public bool AirTurnClear(Vector3 from, Vector3 to) => ClearAir(from, to);
    }

    private static NavAnswer<GroundPath?> Ready(GroundPath p) => new(NavStatus.Ready, p);

    private static GroundPath Straight(Vector3 a, Vector3 b) => new(PathEnd.Complete, new[] { a, b }, polygons: 2);

    private static TripRequest Request(Vector3 to, bool mayFly = false, bool mounted = false, float range = 1f, bool mayMount = true)
        => new(Vector3.Zero, to, range, mayFly, mayMount, mounted, Flying: false, Diving: false);

    private static TripPlan Plan(FakeMaps maps, TripRequest r, params NavLink[] links)
        => TripPlanner.Plan(maps, r, CancellationToken.None, links).GetAwaiter().GetResult();

    [Theory]
    [InlineData(3f, true, false, false, true)]
    [InlineData(3.6f, true, false, false, false)]
    [InlineData(3f, false, false, false, false)]
    [InlineData(3f, true, true, false, false)]
    [InlineData(3f, true, false, true, false)]
    public void AnExchangeCanWalkToTheEdgeWithinInteractionsRange(float shortBy, bool varied, bool precise, bool gate, bool succeeds)
    {
        var request = Request(new Vector3(0, 0, 30), range: 2.5f, mayMount: false)
            with { VariedEnd = varied, EndRange = 3.5f, PreciseEnd = precise };
        var edge = request.To - Vector3.UnitZ * shortBy;
        var maps = new FakeMaps
        {
            WalkAnswer = (_, _) => Ready(new GroundPath(PathEnd.Unreachable, [request.From, edge], polygons: 2)),
            ClosedGate = (from, to) => gate && from == edge && to == request.To,
        };
        var plan = Plan(maps, request);
        if (!succeeds)
        {
            Assert.NotNull(plan.Failure);
            return;
        }
        Assert.Null(plan.Failure);
        Assert.Null(plan.EndSpot);
        Assert.Equal(edge, Assert.Single(plan.Legs).Points[^1]);
        var trip = new Trip(request, 0, openAhead: null);
        trip.Planned(plan, 0);
        Assert.Equal(shortBy, trip.ShortBy);
    }

    [Fact]
    public void OnlyTheWalksFromALandingAreTimedAsItsCheck()
    {
        var maps = new FakeMaps();
        var goal = new Vector3(0, 0, 200);
        var plan = Plan(maps, Request(goal, mayFly: true, mounted: true));
        Assert.Equal(LegKind.Fly, plan.Legs[0].Kind);
        // The whole way on the ground is no landing check; the walks from where the flight comes down are.
        Assert.Contains((Vector3.Zero, goal), maps.Walks);
        Assert.NotEmpty(maps.LandingWalks);
        Assert.All(maps.LandingWalks, w => Assert.True(w.Item1.Z > 150 || w.Item2.Z > 150 && w.Item1 != Vector3.Zero, $"{w}"));
        Assert.False(maps.Landing);
    }

    private static NavFailure FinishPendingTileQuery(TripDriver driver, double now)
    {
        var trip = driver.Trip!;
        var maps = new FakeMaps { WalkAnswer = (_, _) => new(NavStatus.NotReady, null), Flight = NavStatus.NotReady };
        var plan = Plan(maps, trip.Request);
        Assert.True(driver.PlannedFor(trip.Request, plan, trip.InitialPlanWindow, now, out _, inAir: false));
        driver.Tick(new NavWorld(new TripSense { Time = now }, 132));
        return Assert.IsType<NavFailure>(driver.Failure);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MovingEverySecondLetsTheReleasedQueryFinishAndReaimAtTheLatestGoal(bool needsMount)
    {
        var driver = new TripDriver();
        var first = Request(200 * Vector3.UnitZ, mayMount: needsMount);
        driver.Go(first, 132, 0);
        var trip = driver.Trip!;
        var window = trip.InitialPlanWindow;
        Assert.Equal(RoutePlanStep.Plan, window.Decide(RouteCoverage.MissingTiles, 20));
        var owner = trip.ReleaseQuery(20);
        var answer = new TaskCompletionSource<NavAnswer<GroundPath?>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var maps = new FakeMaps { PendingWalk = answer.Task };
        var worker = TripPlanner.Plan(maps, first, CancellationToken.None);
        var latest = first;
        for (var second = 21; second <= 25; second++)
        {
            latest = latest with { To = latest.To + 4 * Vector3.UnitX };
            var update = driver.Go(latest, 132, second);
            Assert.Equal(GoResult.Retargeted, update.Result);
            Assert.Null(update.Plan);
            Assert.Same(latest, trip.Request);
            Assert.False(worker.IsCompleted);
        }
        answer.SetResult(Ready(Straight(first.From, first.To)));
        Assert.True(driver.PlannedFor(owner, await worker, window, 26, out var reaim, inAir: false));
        Assert.Same(latest, reaim);
        Assert.Equal(first.To, trip.WayEnd);
        Assert.False(driver.Pathfinding);
        Assert.Equal(needsMount ? TripPhase.Mount : TripPhase.Walk, trip.Phase);
        Assert.False(driver.PlannedFor(owner, await worker, window, 27, out _, inAir: false));
        var background = RoutePlanWindow.ForTrip(trip, 26);
        var pendingTiles = TripPlan.Fail("Still building the map.", retryable: true) with { NeedsTiles = true };
        Assert.True(driver.PlannedFor(trip.Request, pendingTiles, background, 27, out _, inAir: false));
        Assert.Same(trip, driver.Trip);
        Assert.False(trip.Over);
        maps.PendingWalk = null;
        Assert.True(driver.PlannedFor(trip.Request, Plan(maps, reaim!), background, 28, out _, inAir: false));
        Assert.Equal(latest.To, trip.WayEnd);
        Assert.Equal(2, maps.Walks.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TravelRetriesPendingTilesAfterTheCorridorAndQueryBudgetWithoutAStuckAttempt(bool diving)
    {
        var driver = new TripDriver();
        var leg = new TravelLeg();
        var request = Request(30 * Vector3.UnitZ) with { Diving = diving };
        driver.Go(request, 132, 0);
        var window = driver.Trip!.InitialPlanWindow;
        var start = DateTime.UnixEpoch;
        leg.Issued(driver.ActiveRequest, request.To, RouteFloor.Exact);
        Assert.Equal(RoutePlanStep.Wait, window.Decide(RouteCoverage.MissingTiles, 19));
        leg.ObserveRoute(driver.ActiveRequest, true, true, request.From, start.AddSeconds(19));
        Assert.Equal(RoutePlanStep.Plan, window.Decide(RouteCoverage.MissingTiles, 20));
        Assert.Equal(TimeSpan.FromSeconds(11.5), window.QueryTime(20, retry: false));
        leg.ObserveRoute(driver.ActiveRequest, false, true, request.From, start.AddSeconds(20));
        var failure = FinishPendingTileQuery(driver, 31.5);
        Assert.Equal(TravelMapStep.Retry, leg.MapStep(driver.ActiveRequest, false, driver.Pathfinding,
            failure.MapRequest, request.To, RouteFloor.Exact, TravelLeg.ReissueEvery));
        Assert.False(leg.Stalled(request.From, start.AddSeconds(31.5), TimeSpan.FromSeconds(8), out _));
    }

    [Fact]
    public void AFlightQueryStillWaitingForTilesCanRetryWhenLandingOffersNoWalk()
    {
        var driver = new TripDriver();
        var request = Request(30 * Vector3.UnitZ, mayFly: true, mounted: true) with { Flying = true };
        driver.Go(request, 132, 0);
        var id = driver.ActiveRequest;
        var trip = driver.Trip!;
        var maps = new FakeMaps { Flight = NavStatus.NotReady, WalkAnswer = (_, _) => Ready(new GroundPath(PathEnd.GoalOffMesh)) };
        Assert.True(driver.PlannedFor(trip.Request, Plan(maps, request), trip.InitialPlanWindow, 31.5, out _, inAir: false));
        driver.Tick(new NavWorld(new TripSense { Time = 31.5 }, 132));
        Assert.True(driver.Failure?.MapExpiredFor(id));
    }

    [Fact]
    public void AnAirborneDepartureFromAPlannedWalkIsStillAnOrdinaryRetry()
    {
        var driver = new TripDriver();
        var request = Request(30 * Vector3.UnitZ);
        driver.Go(request, 132, 0);
        var trip = driver.Trip!;
        var plan = Plan(new FakeMaps(), request).CheckDeparture(request with { Flying = true }, (_, _) => false, out _);
        Assert.True(driver.PlannedFor(trip.Request, plan, trip.InitialPlanWindow, 2, out _, inAir: false));
        driver.Tick(new NavWorld(new TripSense { Time = 2 }, 132));
        var failure = Assert.IsType<NavFailure>(driver.Failure);
        Assert.True(failure.Retryable);
        Assert.Null(failure.MapRequest);
    }

    [Fact]
    public void PendingTilesRefundTheOwnedInteractionStep()
    {
        var guard = new TalkTries();
        var start = DateTime.UnixEpoch;
        var request = Request(4 * Vector3.UnitZ);
        guard.Clicked(start, 7, request.From);
        guard.Seen(start.AddSeconds(0.1), TalkTries.UnableFromHere);
        Assert.Equal(TalkMove.Step, guard.Next(start.AddSeconds(1), 7, request.From, false).Move);
        var driver = new TripDriver();
        driver.Go(request, 132, 1);
        var id = driver.ActiveRequest;
        var failure = FinishPendingTileQuery(driver, 32.5);
        Assert.Equal(TalkMove.Click, guard.Next(start.AddSeconds(32.5), 7, request.From, false, failure.Text,
            stepMapExpired: failure.MapExpiredFor(id)).Move);
    }

    [Theory]
    [InlineData(6, true)]
    [InlineData(13, false)]
    public void PendingTilesPreserveTheRailStandWithinItsSetupBudget(int seconds, bool canRetry)
    {
        var driver = new TripDriver();
        var request = Request(10 * Vector3.UnitZ) with { MapWaitSeconds = 1 };
        driver.Go(request, 132, 0);
        var id = driver.ActiveRequest;
        var failure = FinishPendingTileQuery(driver, seconds);
        Assert.Equal(canRetry ? RailWalkEnd.RetryStand : RailWalkEnd.WaitUntilSetupEnds,
            OceanAngling.AfterRailWalk(id, failure, 2, OceanAngling.RailMapWait(TimeSpan.FromSeconds(seconds), 200)));
    }

    [Fact]
    public void ALateRetargetOnAPartialMapKeepsWalkingTheAcceptedRoute()
    {
        var goal = 300 * Vector3.UnitZ;
        var maps = new FakeMaps();
        var driver = new TripDriver();
        var request = Request(goal, mayMount: false);
        driver.Go(request, 132, 0);
        driver.Planned(Plan(maps, request), 0);
        var trip = driver.Trip!;
        RoutePlanWindow? pending = null;
        for (var second = 1; second <= 33; second++)
        {
            var from = 5 * second * Vector3.UnitZ;
            var moved = request with { From = from, To = goal + 4 * second * Vector3.UnitX };
            Assert.Equal(GoResult.Retargeted, driver.Go(moved, 132, second).Result);
            pending = RoutePlanWindow.ForTrip(trip, second, pending);
            var walking = new TripSense(second, from, 0, false, false, false, false);
            Assert.True(driver.Tick(new NavWorld(walking, 132)).Move);
        }

        var window = pending!.Value;
        Assert.Equal(TimeSpan.FromSeconds(3), window.Remaining(33));
        Assert.Equal(TimeSpan.Zero, window.QueryTime(33, retry: false));
        maps.WalkAnswer = (_, _) => new(NavStatus.NotReady, null);
        var partial = Plan(maps, trip.Request);
        Assert.True(partial.Retryable);
        driver.PlannedFor(trip.Request, partial, window, 33, out _, inAir: false);
        var next = new TripSense(34, 170 * Vector3.UnitZ, 0, false, false, false, false);
        Assert.True(driver.Tick(new NavWorld(next, 132)).Move);
        Assert.Equal(goal, trip.WayEnd);
        Assert.Null(driver.Failure);
        Assert.Equal(TripPhase.Walk, trip.Phase);
    }

    [Fact]
    public void AnOpenWalkingBendTurnsInStagesAndKeepsItsDestination()
    {
        var bend = new Vector3(0, 0, 25);
        var goal = new Vector3(25, 0, 25);
        var maps = new FakeMaps
        {
            WalkAnswer = (from, to) => Ready(new GroundPath(PathEnd.Complete, [from, bend, to])),
            ClearGround = (_, _) => true,
        };
        var walk = Assert.Single(Plan(maps, Request(goal)).Legs);
        Assert.Equal(Vector3.Zero, walk.Points[0]);
        Assert.Equal(goal, walk.Points[^1]);
        var follower = new PathFollower(walk.Points, false, 1f);
        Assert.All(Enumerable.Range(1, walk.Points.Count - 2),
            corner => Assert.InRange(follower.TurnAt(corner), 0f, MathF.PI / 3));
    }

    [Fact]
    public void ACornerBesideAWallCanTurnThroughTheWaypointOnTheOpenSide()
    {
        var bend = new Vector3(0, 0, 25);
        var goal = new Vector3(25, 0, 25);
        var wall = new Box3(new(0.001f, -1, 0), new(30, 1, 24.999f));
        var maps = new FakeMaps
        {
            WalkAnswer = (from, to) => Ready(new GroundPath(PathEnd.Complete, [from, bend, to])),
            ClearGround = (a, b) => !wall.IntersectsSegment(a, b),
        };
        // On foot: the curve through the corner is gentle enough for running (riding, it would be too tight to follow).
        var points = Assert.Single(Plan(maps, Request(goal, mayMount: false)).Legs).Points;
        Assert.Contains(bend, points);
        Assert.Contains(points, p => p.X < -0.02f && p.Z < bend.Z);
        Assert.All(points.Zip(points.Skip(1)), edge => Assert.False(wall.IntersectsSegment(edge.First, edge.Second)));
    }

    [Fact]
    public void AFlightBendsGraduallyAfterItsTakeOffColumnAndKeepsItsLanding()
    {
        var goal = new Vector3(50, 0, 60);
        var lift = new Vector3(0, 12, 0);
        var bend = new Vector3(0, 12, 60);
        var maps = new FakeMaps
        {
            FlyAnswer = (a, b) => new AirPath(AirEnd.Complete, AirReason.None,
                [new(a, AirMedium.Air), new(lift, AirMedium.Air), new(bend, AirMedium.Air), new(b, AirMedium.Air)], 120, 4),
            ClearAir = (_, _) => true,
        };
        var flight = Assert.Single(Plan(maps, Request(goal, mayFly: true)).Legs);
        Assert.Equal(LegKind.Fly, flight.Kind);
        Assert.True(flight.Land);
        Assert.Equal(lift, flight.Points[2]);
        Assert.Equal(goal + Vector3.UnitY * TripPlanner.Hover, flight.Points[^1]);
        Assert.Contains(flight.Points.Zip(flight.Points.Skip(1)), edge =>
            edge.First.Z > 20 && edge.First.Z < bend.Z && edge.Second.X > edge.First.X + 1 && edge.Second.Z > edge.First.Z + 1);
        var follower = new PathFollower(flight.Points, true, 1f);
        Assert.All(Enumerable.Range(3, flight.Points.Count - 5),
            corner => Assert.InRange(follower.TurnAt(corner), 0f, MathF.PI / 3));
    }

    [Fact]
    public void AShortJogInFlightKeepsItsTwoCorners()
    {
        var goal = new Vector3(65, 0, 60);
        var lift = new Vector3(0, 12, 0);
        var first = new Vector3(0, 12, 60);
        var second = new Vector3(5, 14, 62);
        var maps = new FakeMaps
        {
            FlyAnswer = (a, b) => new AirPath(AirEnd.Complete, AirReason.None,
                [new(a, AirMedium.Air), new(lift, AirMedium.Air), new(first, AirMedium.Air),
                    new(second, AirMedium.Air), new(b, AirMedium.Air)], 140, 5),
            ClearAir = (_, _) => true,
        };
        var flight = Assert.Single(Plan(maps, Request(goal, mayFly: true)).Legs);
        Assert.Equal(new[] { lift, first, second }, flight.Points.Skip(2).Take(3));
        Assert.Equal(7, flight.Points.Count);
    }

    [Fact]
    public void AdjacentFlightTurnsNeverSendTheMountBackAlongTheirSharedEdge()
    {
        var goal = new Vector3(12, 0, 85);
        var lift = new Vector3(0, 12, 0);
        var first = new Vector3(0, 12, 30);
        var second = new Vector3(12, 12, 30);
        var maps = new FakeMaps
        {
            FlyAnswer = (a, b) => new AirPath(AirEnd.Complete, AirReason.None,
                [new(a, AirMedium.Air), new(lift, AirMedium.Air), new(first, AirMedium.Air),
                    new(second, AirMedium.Air), new(b, AirMedium.Air)], 100, 5),
            ClearAir = (_, _) => true,
        };
        var points = Assert.Single(Plan(maps, Request(goal, mayFly: true)).Legs).Points;
        // Each arc could take at most half the 12-yalm shared edge: a radius of 6, far too tight for gentle flight chords, so
        // both corners stay corners (changed on purpose with the arcs' review; before, two tight arcs met in its middle).
        Assert.Contains(first, points);
        Assert.Contains(second, points);
        Assert.All(points.Zip(points.Skip(1)), edge => Assert.True(edge.Second.X >= edge.First.X));
    }

    [Fact]
    public void AnAscendingSwitchbackDoesNotBecomeANearlyVerticalFlight()
    {
        var pitch = 50 * MathF.PI / 180;
        var turn = 168 * MathF.PI / 180;
        var start = new Vector3(0, 10, 0);
        var corner = start + 40 * new Vector3(MathF.Cos(pitch), MathF.Sin(pitch), 0);
        var goal = corner + 40 * new Vector3(MathF.Cos(pitch) * MathF.Cos(turn), MathF.Sin(pitch), MathF.Cos(pitch) * MathF.Sin(turn));
        var maps = new FakeMaps
        {
            AirNearAnswer = _ => goal,
            GroundUnderAnswer = _ => null,
            FlyAnswer = (a, b) => new AirPath(AirEnd.Complete, AirReason.None,
                [new(a, AirMedium.Air), new(start, AirMedium.Air), new(corner, AirMedium.Air), new(b, AirMedium.Air)], 88, 4),
            ClearAir = (_, _) => true,
        };
        var request = Request(goal, mounted: true) with { From = new(0, 10, -8), Flying = true };
        var flight = Assert.Single(Plan(maps, request).Legs);
        Assert.Equal(new[] { start, corner, goal }, flight.Points.Skip(2));
    }

    [Fact]
    public void TheCornersOnEitherSideOfTheWaterSurfaceStayInPlace()
    {
        var goal = new Vector3(80, 0, 60);
        var lift = new Vector3(0, 12, 0);
        var surface = new Vector3(0, 12, 60);
        var aboveWater = new Vector3(35, 16, 60);
        var maps = new FakeMaps
        {
            FlyAnswer = (a, b) => new AirPath(AirEnd.Complete, AirReason.None,
                [new(a, AirMedium.Water), new(lift, AirMedium.Water), new(surface, AirMedium.Water),
                    new(aboveWater, AirMedium.Air), new(b, AirMedium.Air)], 140, 5),
            ClearAir = (_, _) => true,
        };
        var request = Request(goal, mounted: true) with { From = new(0, 6, 0), Diving = true };
        var flight = Assert.Single(Plan(maps, request).Legs);
        Assert.Equal(AirMode.Either, flight.Mode);
        Assert.Equal(new[] { lift, surface, aboveWater }, flight.Points.Skip(2).Take(3));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void AnExactApproachAWalkOverOrAnUnverifiedBendKeepsItsOriginalPoints(bool precise, bool walkOver)
    {
        Vector3[] points = [Vector3.Zero, new(0, 0, 25), new(25, 0, 25), new(25, 0, 32)];
        var maps = new FakeMaps
        {
            WalkAnswer = (_, _) => Ready(new GroundPath(PathEnd.Complete, points,
                links: walkOver ? [new(1, 21, LinkKind.WalkOver)] : [])),
            ClearGround = (a, b) => precise || walkOver || a.Z < 24 && b.Z < 24,
        };
        var walk = Assert.Single(Plan(maps, Request(points[^1]) with { PreciseEnd = precise }).Legs);
        Assert.Equal(points, walk.Points);
    }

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
    public async Task ALiftMeasuredSlowIsPricedSoByTheSearchAndAnotherLinkIsFound()
    {
        // Two ways up besides the long walk round: a lift beside the start, measured on this PC at a minute (its scene is
        // slow), and a teleporter a little further away at its starting 15 s.
        var lift = Lift(new(5, 0, 0), new(5, 90, 5));
        var pad = new NavLink(131093, 128, LinkTableKind.Teleporter, new LinkHolder(LinkTrigger.Npc, 1003598), new(-40, 0, 0), new(-40, 90, 0),
            131093, 0, 0, 0, Array.Empty<uint>(), false, 0, false, 0, "");
        var times = new TripTimeModel { LinkSeconds = new Dictionary<LinkKind, float> { [LinkKind.Lift] = 60f } };

        var plan = await TripPlanner.Plan(TwoFloors(400), Request(new Vector3(20, 90, 0)), CancellationToken.None, new[] { lift, pad },
            TripVariation.ExactMode, times);

        Assert.Null(plan.Failure);
        Assert.Equal(131093u, plan.Legs.Single(l => l.Kind == LegKind.Link).Link!.Id);
    }

    /// <summary>
    /// Requests as the debug log writes them, each with a part the lab tool couldn't ask before (links, an exact end, a
    /// floor rule, an unmounted start, a kind of way a re-plan keeps), one whose end is drawn from its seed, and one whose
    /// way is chosen by times measured on the tester's PC.
    /// </summary>
    public static TheoryData<string> LoggedTrips => new() { "lift", "flight", "precise", "air", "keep", "draw", "measured", "best", "spot" };

    [Theory]
    [MemberData(nameof(LoggedTrips))]
    public async Task ALoggedRequestAndSeedPlanTheSameTripAgain(string which)
    {
        var lift = Lift(new(5.25f, 0, 0.1f), new(5, 90, 5));
        var otherLift = Lift(new(-40, 0, 0), new(-40, 90, 0), id: 131093);
        var zoneLinks = new[] { otherLift, lift };
        var (maps, request, usable) = which switch
        {
            "lift" => (TwoFloors(600), Request(new Vector3(20.3f, 90, -0.7f)) with { Floor = RouteFloor.Nearby, WalkOff = false }, new[] { lift }),
            "flight" => (new FakeMaps(), new TripRequest(new(0.1f, 0.2f, -3.3333f), new(12.75f, 0, 301.0625f), 2.8f, MayFly: true, MayMount: true,
                Mounted: false, Flying: false, Diving: false) { Floor = RouteFloor.Flag }, Array.Empty<NavLink>()),
            "precise" => (new FakeMaps(), Request(new Vector3(7.123f, 0, 9.87f), range: 0.1f, mayMount: false) with { PreciseEnd = true }, zoneLinks),
            "keep" or "best" => (TwoFloors(20), Request(new Vector3(20, 90, 0), mayMount: false), new[] { lift }),
            "measured" => (TwoFloors(60), Request(new Vector3(20, 90, 0), mayMount: false), new[] { lift }),
            "spot" or "draw" => (new FakeMaps { SpotAnswer = (center, radius, bits) => center + new Vector3(bits % 1000 / 1000f * 0.7f * radius, 0, -0.6f * radius) }, Request(new Vector3(0.5f, 0, 30), range: 2.5f, mayMount: false) with { VariedEnd = true }, Array.Empty<NavLink>()),
            _ => (new FakeMaps(), new TripRequest(new(0, 30.5f, 0), new(0, 0, 250), 1.5f, MayFly: true, MayMount: true, Mounted: true, Flying: true,
                Diving: false), Array.Empty<NavLink>()),
        };
        var variation = new TripVariation(-1897345612, Exact: which is "precise" or "measured")
        {
            Keep = which == "keep" ? RouteKind.Ground : null, TakeBest = which == "best",
            // A re-plan of a trip whose way ends at a varied spot: a replay that lost it would end at the goal.
            EndSpot = which == "spot" ? new Vector3(-0.375f, 0, 29.125f) : null,
        };
        // A slow lift on the tester's PC: walking round is quicker there, where the starting values take the lift.
        var times = which == "measured" ? new TripTimeModel { MountSeconds = 1.2345f, LinkSeconds = new Dictionary<LinkKind, float> { [LinkKind.Lift] = 20.5f } } : null;
        if (which == "draw")
        {
            // A seed that draws another end than seed 0 does: a replay that lost the seed would plan seed 0's way.
            var zero = Describe(await TripPlanner.Plan(maps, request, CancellationToken.None, usable, new TripVariation(0)));
            for (var seed = 1; seed < 200; seed++)
                if (Describe(await TripPlanner.Plan(maps, request, CancellationToken.None, usable, new TripVariation(seed))) != zero)
                {
                    variation = new TripVariation(seed);
                    break;
                }
            Assert.NotEqual(-1897345612, variation.Seed);
        }
        var planned = await TripPlanner.Plan(maps, request, CancellationToken.None, usable, variation, times);

        var logged = TripReplay.Arguments(128, request, variation, usable, times);
        var replay = TripReplay.Read(logged.Split(' '));
        Assert.Equal("128", replay.Zone);
        Assert.Equal(request, replay.Request);
        Assert.Equal(variation, replay.Variation);
        Assert.Equal(usable, replay.Pick(zoneLinks));
        var again = await TripPlanner.Plan(maps, replay.Request, CancellationToken.None, replay.Pick(zoneLinks), replay.Variation, replay.Times);

        Assert.Null(planned.Failure);
        Assert.Equal(Describe(planned), Describe(again));
        Assert.Equal(planned.Kind, again.Kind);
        Assert.Equal(planned.Seconds, again.Seconds);
        if (which == "keep") Assert.Equal(RouteKind.Ground, again.Kind);
        if (which == "best") Assert.Equal(RouteKind.Links, again.Kind);
        if (which == "spot") Assert.Equal(new Vector3(-0.375f, 0, 29.125f), again.Legs[^1].Points[^1]);
        if (which == "measured")
        {
            Assert.Contains("--times mount=1.2345,link.lift=20.5", logged);
            Assert.Equal(RouteKind.Ground, again.Kind);
            // A replay that lost the measured times would take the lift.
            Assert.Equal(RouteKind.Links, (await TripPlanner.Plan(maps, replay.Request, CancellationToken.None, replay.Pick(zoneLinks), replay.Variation)).Kind);
        }
        else Assert.DoesNotContain("--times", logged);
    }

    [Fact]
    public void AReplayOfAPlanThatDroppedExtraSearchesNamesWhichOnes()
    {
        var r = Request(new Vector3(20, 90, 0), mayMount: false);
        Assert.Empty(TripReplay.Read(TripReplay.Arguments(128, r, new TripVariation(3), null).Split(' ')).Dropped);
        var logged = TripReplay.Arguments(128, r, new TripVariation(3), null, dropped: [RouteKind.Links, RouteKind.SecondGround]);
        Assert.EndsWith("--drop-extra links,second-ground", logged);
        Assert.Equal([RouteKind.Links, RouteKind.SecondGround], TripReplay.Read(logged.Split(' ')).Dropped);
        // A line from before the list (a bare --drop-extra, here before another option) dropped every extra search.
        var old = TripReplay.Arguments(128, r, new TripVariation(3), null).Replace("--links", "--drop-extra --links");
        Assert.Equal([RouteKind.Links, RouteKind.SecondGround, RouteKind.SecondFlight], TripReplay.Read(old.Split(' ')).Dropped);
        Assert.Equal([RouteKind.SecondFlight], TripReplay.Read((TripReplay.Arguments(128, r, new TripVariation(3), null) + " --drop-extra second-flight").Split(' ')).Dropped);
        Assert.EndsWith("--drop-extra ride-out", TripReplay.Arguments(128, r, new TripVariation(3), null, dropped: [RouteKind.Flight]));
        Assert.Throws<FormatException>(() => TripReplay.Read((TripReplay.Arguments(128, r, new TripVariation(3), null) + " --drop-extra ground").Split(' ')));
    }

    /// <summary>
    /// The lab tool plans a logged trip on its own maps with all the time it wants, dropping only the extra searches the game dropped: a
    /// straight 50-yalm walk with a lift beside it (dearer than the walk, inside the leeway) still finds the way over the lift when the
    /// game dropped another kind of search.
    /// </summary>
    [Fact]
    public void TheLabDropsOnlyTheExtraSearchesTheLogNames()
    {
        var settings = GroundSettings.Game with { TileCells = 200, MaxEdgeLength = 0 };
        var scene = new ZoneScene.Builder().Floor(0, 0, 60, 8, 0).Build();
        using var ground = new GroundMap(settings);
        var builder = new GroundTileBuilder(settings);
        foreach (var tile in GroundTileBuilder.TilesToBuild(scene, settings)) ground.Add(builder.Build(scene, tile));
        var r = Request(new Vector3(52, 0, 4), mayMount: false) with { From = new Vector3(2, 0, 4) };
        var lift = Lift(new(4, 0, 4), new(50, 0, 4));
        TripPlan Replayed(params RouteKind[] dropped)
        {
            var replay = TripReplay.Read(TripReplay.Arguments(128, r, new TripVariation(3), [lift], dropped: dropped).Split(' '));
            var maps = new LoadedTripMaps(ground, null, ZoneFixes.Empty) { Dropped = replay.Dropped };
            return TripPlanner.Plan(maps, replay.Request, CancellationToken.None, replay.Pick([lift]), replay.Variation).GetAwaiter().GetResult();
        }

        var all = Replayed();
        Assert.Contains(all.Candidates, c => c is { Kind: RouteKind.Links, Dropped: false });
        Assert.Contains(Replayed(RouteKind.SecondGround, RouteKind.SecondFlight).Candidates, c => c is { Kind: RouteKind.Links, Dropped: false });
        var linksDropped = Replayed(RouteKind.Links);
        Assert.Equal(RouteKind.Ground, linksDropped.Kind);
        Assert.Contains(linksDropped.Candidates, c => c is { Kind: RouteKind.Links, Dropped: true });
    }

    [Fact]
    public void TheLabToolsOwnOptionsAndDefaultsStillRead()
    {
        // Lab options the request knows nothing of are passed over; with no request options it plans as it always has.
        var plain = TripReplay.Read("132 1 2 3 4 5 6 --around 200 --whole".Split(' '));
        Assert.Equal(new TripRequest(new(1, 2, 3), new(4, 5, 6), 1.5f, MayFly: true, MayMount: true, Mounted: true, Flying: false, Diving: false), plain.Request);
        Assert.Equal(new TripVariation(0), plain.Variation);
        Assert.Empty(plain.Pick(new[] { Lift(Vector3.Zero, Vector3.One) }));

        var walk = TripReplay.Read("132 1 2 3 4 5 6 --walk --air --links all".Split(' '));
        Assert.Equal(new TripRequest(new(1, 2, 3), new(4, 5, 6), 1.5f, MayFly: false, MayMount: false, Mounted: false, Flying: false, Diving: false), walk.Request);
        Assert.Single(walk.Pick(new[] { Lift(Vector3.Zero, Vector3.One) }));
    }

    [Fact]
    public void ALoggedRequestReadsBackTheSameOnAGermanWindows()
    {
        var request = new TripRequest(new(-123.456f, 7.5f, 0.1f), new(1234.5f, -0.25f, 98.765f), 2.8f, MayFly: true, MayMount: true,
            Mounted: false, Flying: false, Diving: false) { PreciseEnd = true, VariedEnd = true, EndRange = 3.8f, RideFollows = true, Floor = RouteFloor.Nearby };
        var variation = new TripVariation(-42, Exact: true)
            { EndSpot = new Vector3(1233.875f, -0.5f, 97.25f), BlockedEnd = new Vector3(1232.5f, -0.75f, 96.125f),
              Keep = RouteKind.SecondGround, Through = new Vector3(600.125f, 3.5f, -48.75f) };
        var before = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
        try
        {
            var logged = TripReplay.Arguments(132, request, variation, null);
            Assert.DoesNotContain(",", logged.Replace("--links none", ""));
            var replay = TripReplay.Read(logged.Split(' '));
            Assert.Equal(request, replay.Request);
            Assert.Equal(variation, replay.Variation);
            var times = new TripTimeModel
            {
                TeleportSeconds = 9.25f, InZoneTeleportSeconds = 7.75f, RideSpeed = 10.5f, SprintSeconds = 20f,
                LinkSeconds = new Dictionary<LinkKind, float> { [LinkKind.Lift] = 13.5f, [LinkKind.WardSubdivision] = 21.25f },
            };
            var measured = TripReplay.Read(TripReplay.Arguments(132, request, variation, null, times).Split(' ')).Times;
            Assert.Equal(times with { LinkSeconds = null }, measured with { LinkSeconds = null });
            Assert.Equal(13.5f, measured.Link(LinkKind.Lift));
            Assert.Equal(21.25f, measured.Link(LinkKind.WardSubdivision));
            Assert.Equal(2, measured.LinkSeconds!.Count);
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = before; }
    }

    [Fact]
    public void TheLoggedReplayBuildsEnoughGroundForALongTrip()
    {
        var shortTrip = TripReplay.Arguments(132, Request(new Vector3(0, 0, 50)), new TripVariation(1), null).Split(' ');
        Assert.Equal("160", shortTrip[Array.IndexOf(shortTrip, "--around") + 1]);
        var longTrip = TripReplay.Arguments(132, Request(new Vector3(900, 0, 0)), new TripVariation(1), null).Split(' ');
        Assert.Equal("460", longTrip[Array.IndexOf(longTrip, "--around") + 1]);
        Assert.Equal(TripReplay.MostAround, TripReplay.Around(Vector3.Zero, new Vector3(5000, 0, 0)));
    }

    [Fact]
    public void TheLabToolNamesAnOptionNeitherItNorTheReplayKnows()
    {
        var args = "132 1 2 3 4 5 6 --seed 4 --excat --around 200 --whole --range 2".Split(' ');
        Assert.Equal(new[] { "--excat" }, TripReplay.Unknown(args, new HashSet<string> { "--whole" }));
    }

    private static string Describe(TripPlan plan)
        => $"{plan.Failure}|{plan.Note}|{plan.MountFirst}|" + string.Join(" / ", plan.Legs.Select(l =>
            $"{l.Kind} {l.Mode} land {l.Land} drop {l.Drop} link {l.Link?.Id} crossing {l.Crossing?.Id}: {string.Join(" ", l.Points)}"));

    [Fact]
    public void TurningOnTheWayToALiftKeepsTheOriginalDecisionToMount()
    {
        var lift = Lift(new(20.25f, 0, 20.25f), new(5, 90, 5));
        var maps = TwoFloors(0);
        var otherWalks = maps.WalkAnswer;
        // The corner before the lift's holder is its run-up and stays; the bend before it is rounded.
        maps.WalkAnswer = (a, b) => a == Vector3.Zero && b == lift.From
            ? Ready(new GroundPath(PathEnd.Complete, [a, new(0, 0, b.Z), new(10, 0, b.Z), b])) : otherWalks(a, b);
        maps.ClearGround = (_, _) => true;
        var plan = Plan(maps, Request(new(20, 90, 0)), lift);
        Assert.Equal(new[] { LegKind.Walk, LegKind.Link, LegKind.Walk }, plan.Legs.Select(l => l.Kind));
        Assert.True(plan.Legs[0].Length < TripPlanner.RideFrom);
        Assert.True(plan.MountFirst);
    }

    [Fact]
    public void AGoalNoWalkReachesIsReachedOverALink()
    {
        var plan = Plan(TwoFloors(0), Request(new Vector3(20, 90, 0)), Lift(new(5, 0, 0), new(5, 90, 5)));
        Assert.Null(plan.Failure);
        Assert.Contains(plan.Legs, l => l.Kind == LegKind.Link);
    }

    [Fact]
    public void TheWalkToATransportAndItsOnwardWalkCanEachNeedTheirOwnCrossing()
    {
        var maps = TwoFloors(0);
        var direct = maps.WalkAnswer;
        maps.WalkAnswer = (a, b) =>
        {
            if (a.Y != b.Y) return direct(a, b);
            var kind = a.Y == 0 ? LinkKind.Jump : LinkKind.Drop;
            return Ready(new GroundPath(PathEnd.Complete, [a, Vector3.Lerp(a, b, 0.3f), Vector3.Lerp(a, b, 0.6f), b],
                links: [new(1, a.Y == 0 ? 17u : 29u, kind)]));
        };
        var lift = Lift(new(12, 0, 0), new(7, 90, 5));
        var plan = Plan(maps, Request(new Vector3(30, 90, 5)), lift);
        Assert.Null(plan.Failure);
        Assert.Equal(new[] { LegKind.Walk, LegKind.Crossing, LegKind.Walk, LegKind.Link, LegKind.Walk, LegKind.Crossing, LegKind.Walk },
            plan.Legs.Select(l => l.Kind));
        Assert.Equal(17u, plan.Legs[1].Crossing?.Id);
        Assert.Equal(29u, plan.Legs[5].Crossing?.Id);
    }

    [Fact]
    public void AQuickWalkIsNotTradedForALinkAndNeedsNoMoreSearches()
    {
        var maps = TwoFloors(600);
        var plan = Plan(maps, Request(new Vector3(20, 0, 0)), Lift(new(5, 0, 0), new(5, 90, 5)));
        Assert.Equal(LegKind.Walk, Assert.Single(plan.Legs).Kind);
        Assert.Single(maps.Walks);
    }

    [Theory]
    [InlineData(1, 23, true, false, false)]
    [InlineData(3, 23, true, true, false)]
    [InlineData(3, 23, false, false, false)]
    [InlineData(1, 72, true, true, false)]
    // Riding round the spot is quicker than the lift's twelve seconds: by time the ride wins (it went by yalms on foot before).
    [InlineData(1, 72, true, false, true)]
    public void TransportIsComparedWithTheFailuresOnItsApproachAndTheDirectWalk(int failures, float goalX, bool bypassesSpot, bool takeLift, bool mayMount)
    {
        var settings = GroundSettings.Game with { TileCells = 200, MaxEdgeLength = 0 };
        var scene = new ZoneScene.Builder().Floor(0, 4, goalX + 5, 8, 0).Build();
        using var ground = new GroundMap(settings);
        var builder = new GroundTileBuilder(settings);
        foreach (var tile in GroundTileBuilder.TilesToBuild(scene, settings)) ground.Add(builder.Build(scene, tile));
        var store = new LearnedStuck();
        for (var time = 1; time <= failures; time++)
            store.Fail(128, new(12, 0, 6), MathF.PI / 2, StuckCause.NoHeadway, time);
        var rules = new NavRules { Learned = new StuckRouteCosts(store.For(128, failures), failures) };
        var maps = new FakeMaps { WalkAnswer = (from, to) => Ready(ground.FindPath(from, to, rules: rules)) };
        var start = new Vector3(2, 0, 6);
        var goal = new Vector3(goalX, 0, 6);
        var lift = Lift(new(bypassesSpot ? 4 : goalX - 5, 0, 6), new(goalX - 3, 0, 6));
        var plan = Plan(maps, Request(goal, mayMount: mayMount) with { From = start }, lift);

        Assert.Null(plan.Failure);
        Assert.Equal(mayMount && !takeLift && goalX - 2 >= TripPlanner.RideFrom, plan.MountFirst);
        Assert.Equal(takeLift, plan.Legs.Any(l => l.Link?.Id == lift.Id));
        var reverse = Plan(maps, Request(start) with { From = goal }, lift with { From = lift.To, To = lift.From });
        Assert.Equal(LegKind.Walk, Assert.Single(reverse.Legs).Kind);
    }

    /// <summary>
    /// A walk across a spot it failed at again and again is only the fallback to a way round it over links, so the link
    /// search is never the droppable extra: it runs even when the plan's time is gone (a fresh zone, a retry near its end).
    /// </summary>
    [Theory]
    [InlineData(0.0)]
    [InlineData(0.5)]
    public void AWalkAcrossARepeatedStuckSpotStillSearchesTheLinksWhenTheTimeIsGone(double secondsLeft)
    {
        var settings = GroundSettings.Game with { TileCells = 200, MaxEdgeLength = 0 };
        var scene = new ZoneScene.Builder().Floor(0, 4, 28, 8, 0).Build();
        using var ground = new GroundMap(settings);
        var builder = new GroundTileBuilder(settings);
        foreach (var tile in GroundTileBuilder.TilesToBuild(scene, settings)) ground.Add(builder.Build(scene, tile));
        var store = new LearnedStuck();
        for (var time = 1; time <= 3; time++)
            store.Fail(128, new(12, 0, 6), MathF.PI / 2, StuckCause.NoHeadway, time);
        var rules = new NavRules { Learned = new StuckRouteCosts(store.For(128, 3), 3) };
        var maps = new FakeMaps { WalkAnswer = (from, to) => Ready(ground.FindPath(from, to, rules: rules)), TimeLeft = TimeSpan.FromSeconds(secondsLeft) };
        var lift = Lift(new(4, 0, 6), new(20, 0, 6));
        var plan = Plan(maps, Request(new Vector3(23, 0, 6), mayMount: false) with { From = new Vector3(2, 0, 6) }, lift);

        Assert.Null(plan.Failure);
        Assert.Equal(RouteKind.Links, plan.Kind);
        Assert.DoesNotContain(plan.Candidates, c => c.Dropped);
        Assert.Contains(plan.Candidates, c => c is { Kind: RouteKind.Ground, Fallback: true });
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

    [Theory]
    [InlineData(NavStatus.Ready, RouteKind.Flight, 0)]
    [InlineData(NavStatus.NoFlightMap, RouteKind.Ground, 1)]
    public void ALongTripChecksWalkingShortcutsOnlyWhenFlightFails(NavStatus flight, RouteKind expected, int checks)
    {
        var goal = new Vector3(0, 0, 60);
        var rejoin = new Vector3(0, 0, 15);
        var probes = 0;
        var maps = new FakeMaps
        {
            Flight = flight,
            WalkAnswer = (a, b) => a == Vector3.Zero && b == goal
                ? Ready(new GroundPath(PathEnd.Complete, [a, new(5, 0, 5), new(5, 0, 10), rejoin, b])) : Ready(Straight(a, b)),
            ClearGround = (a, b) =>
            {
                if (a == Vector3.Zero && b == rejoin) probes++;
                return true;
            },
            WallAnswer = (p, reach) => new WallRoom(p, reach),
            WidthAnswer = (_, _) => new SideRoom(10, 10),
        };
        var plan = Plan(maps, Request(goal, mayFly: true));

        Assert.Equal(expected, plan.Kind);
        Assert.Equal(checks, probes);
        if (expected == RouteKind.Flight) Assert.Contains(plan.Candidates, c => c is { Kind: RouteKind.Ground, Fallback: true });
        else Assert.Equal([Vector3.Zero, rejoin, goal], Assert.Single(plan.Legs).Points);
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
    public void ACompleteWalkIsUsedWhenTheFlightApproachStillNeedsTiles()
    {
        var goal = new Vector3(0, 0, 80);
        var maps = new FakeMaps
        {
            AirNearAnswer = _ => null,
            WalkAnswer = (a, b) => Ready(a == goal ? new GroundPath(PathEnd.NeedsTiles) : Straight(a, b)),
        };

        var plan = Plan(maps, Request(goal, mayFly: true));

        Assert.Null(plan.Failure);
        var walk = Assert.Single(plan.Legs);
        Assert.Equal(LegKind.Walk, walk.Kind);
        Assert.Equal(goal, walk.Points[^1]);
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
    public void ADropBecomesItsOwnLegBetweenTheApproachAndTheOnwardWalk()
    {
        var maps = new FakeMaps
        {
            WalkAnswer = (a, b) => Ready(new GroundPath(PathEnd.Complete, new[] { a, new Vector3(0, 2, 10), new Vector3(0, 0, 12), b }, polygons: 9,
                links: [new(1, 7u, LinkKind.Drop)])),
        };
        var plan = Plan(maps, Request(new Vector3(0, 0, 100)));
        Assert.Null(plan.Failure);
        Assert.Equal(3, plan.Legs.Count);
        Assert.Equal(new Vector3(0, 2, 10), plan.Legs[0].Points[^1]);
        Assert.Equal(new[] { new Vector3(0, 2, 10), new Vector3(0, 0, 12) }, plan.Legs[1].Points);
        Assert.Equal(new Vector3(0, 0, 12), plan.Legs[2].Points[0]);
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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LandingBesideAClosedQuestGateDoesNotCountAsReachingTheGoal(bool flightMap)
    {
        var goal = new Vector3(20, 0, 0);
        var maps = new FakeMaps
        {
            Flight = flightMap ? NavStatus.Ready : NavStatus.NoFlightMap,
            WalkAnswer = (a, b) => Ready(new GroundPath(PathEnd.Unreachable, [a, goal - Vector3.UnitX])),
            AirNearAnswer = _ => new Vector3(18, 2, 0),
            ClosedGate = (_, b) => b == goal,
        };
        var plan = Plan(maps, Request(goal, mayFly: true, mounted: true) with { From = new(0, 8, 0), Flying = true });
        Assert.Contains("closed by a gate a quest opens", plan.Failure);
    }

    [Fact]
    public void ARefusedFlightDoesNotRuleOutTheDestinationUnlessTheGroundPlanAlsoRefusedIt()
    {
        var goal = new Vector3(100, 0, 0);
        var maps = new FakeMaps
        {
            WalkAnswer = (a, _) => Ready(new GroundPath(PathEnd.Unreachable, [a, goal - Vector3.UnitX])),
            AirNearAnswer = _ => new Vector3(98, 2, 0),
            ClosedGate = (_, b) => b == goal,
        };
        var request = Request(goal, mayFly: true, mounted: true);
        NavFailure? Refusal(TripRequest trip)
        {
            var driver = new TripDriver();
            var leg = new TravelLeg();
            driver.Go(trip, 138, 0);
            leg.Issued(driver.ActiveRequest, goal, RouteFloor.Exact);
            driver.Planned(Plan(maps, trip), 0);
            driver.Tick(new NavWorld(new TripSense { Time = 1, Position = trip.From, Mounted = true, Flying = trip.Flying }, 138));
            Assert.True(driver.Failure?.MapAnswer, driver.Failure?.Text);
            return leg.DestinationRefusal(driver.Failure!, exactLanding: false);
        }

        Assert.Null(Refusal(request with { From = new(0, 8, 0), Flying = true }));
        Assert.NotNull(Refusal(request));
        Assert.NotNull(Refusal(request with { MayFly = false }));
    }

    [Theory]
    [InlineData(PathEnd.NeedsTiles)]
    [InlineData(PathEnd.StartOffMesh)]
    public void AFlightRefusalAloneCannotRuleOutAWalkFromThePlayer(PathEnd start)
    {
        // AfterLanding already marks this failure as flight-only. Setting the flag from the ground
        // answer in fix 2 preserves that behaviour for both an unfinished map and a blocked start.
        var goal = new Vector3(100, 0, 0);
        var maps = new FakeMaps
        {
            WalkAnswer = (from, _) => Ready(from == Vector3.Zero
                ? new GroundPath(start)
                : new GroundPath(PathEnd.GoalOffMesh)),
            AirNearAnswer = _ => new Vector3(98, 2, 0),
        };
        var plan = Plan(maps, Request(goal, mayFly: true, mounted: true));
        Assert.NotNull(plan.Failure);
        Assert.True(plan.MapAnswer);
        Assert.True(plan.FlightOnlyRefusal);
    }

    [Fact]
    public void AGoalSnappedToFloorAcrossAClosedGateIsNotReached()
    {
        var goal = new Vector3(20, 0, 0);
        var maps = new FakeMaps
        {
            WalkAnswer = (a, b) => Ready(Straight(a, b - Vector3.UnitX)),
            ClosedGate = (a, b) => a == goal - Vector3.UnitX && b == goal,
        };
        Assert.Contains("closed by a gate a quest opens", Plan(maps, Request(goal)).Failure);
    }

    [Fact]
    public void ATransportCannotFinishAnUnreachableWalkOnTheWrongSideOfAQuestGate()
    {
        var goal = new Vector3(20, 90, 0);
        var maps = TwoFloors(0);
        var walking = maps.WalkAnswer;
        maps.WalkAnswer = (a, b) => a.Y == 90 && b == goal
            ? Ready(new GroundPath(PathEnd.Unreachable, [a, goal - Vector3.UnitX])) : walking(a, b);
        maps.ClosedGate = (a, b) => a.X > 15 && b == goal;
        Assert.Contains("closed by a gate a quest opens", Plan(maps, Request(goal), Lift(new(5, 0, 0), new(18, 90, 0))).Failure);
    }

    [Fact]
    public void AFlightCanLandBeyondAClosedQuestGateAndFinishOnTheGoalsFloor()
    {
        var goal = new Vector3(20, 0, 0);
        var maps = new FakeMaps
        {
            WalkAnswer = (a, b) => a.X < 10
                ? Ready(new GroundPath(PathEnd.Unreachable, [a, new Vector3(9, 0, 0)])) : Ready(Straight(a, b)),
            ClosedGate = (a, b) => a.X < 10 && b == goal,
        };
        var plan = Plan(maps, Request(goal, mayFly: true));
        Assert.Null(plan.Failure);
        Assert.Contains(plan.Legs, l => l.Kind == LegKind.Fly && l.Land);
    }

    [Theory]
    [InlineData(NavStatus.NotReady, "This zone's flight map isn't ready yet; going on the ground.")]
    [InlineData(NavStatus.NoFlightMap, "This zone's flight map couldn't be made; going on the ground.")]
    [InlineData(NavStatus.NoFlightHere, "")]
    public void AWalkTakenForWantOfAFlightMapSaysWhy(NavStatus flight, string note)
    {
        var maps = new FakeMaps { Flight = flight };
        var plan = Plan(maps, Request(new Vector3(0, 0, 300), mayFly: true));
        Assert.Null(plan.Failure);
        Assert.Equal(note, plan.Note);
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

    [Theory]
    [InlineData(true, 0f)]
    [InlineData(false, 0f)]
    [InlineData(true, 2f)]
    public void LandingBesideTheGiverChecksTheWalkEvenWhenThereIsNoFloorUnderTheRider(bool joined, float walkAboveLanding)
    {
        var goal = new Vector3(787, -45.9f, -218.6f);
        var from = new Vector3(781, -7.8f, -159.2f);
        var apron = goal + new Vector3(6, 0, 0);
        var free = apron + Vector3.UnitY;
        var shortEnd = goal + new Vector3(0, 4.7f, 0);
        var maps = new FakeMaps
        {
            AirNearAnswer = p => Vector3.Distance(p, free) < 0.1f ? free : shortEnd,
            GroundUnderAnswer = p => p == free ? apron.Y : null,
            WalkAnswer = (a, b) => Ready(a == apron && b == goal && joined
                ? Straight(apron + Vector3.UnitY * walkAboveLanding, goal)
                : new GroundPath(PathEnd.GoalOffMesh)),
        };

        var plan = Plan(maps, Request(goal, mayFly: true, mounted: true, range: 2f) with { From = from, Flying = true });

        if (!joined || walkAboveLanding > 0)
        {
            Assert.NotNull(plan.Failure);
            Assert.Empty(plan.Legs);
            return;
        }
        Assert.Null(plan.Failure);
        Assert.Collection(plan.Legs,
            flight =>
            {
                Assert.True(flight.Land);
                Assert.Equal(apron + Vector3.UnitY * TripPlanner.Hover, flight.Points[^1]);
            },
            walk =>
            {
                Assert.Equal(LegKind.Walk, walk.Kind);
                Assert.Equal(apron, walk.Points[0]);
                Assert.Equal(goal, walk.Points[^1]);
            });
    }

    [Fact]
    public void AFlightToAPlatformLandsOnItsApproachWhenTheNearestAirEndsOutOfReach()
    {
        var goal = new Vector3(-1.20885f, 33.3884f, -244.181f);
        var from = new Vector3(25, 21, -185);
        var approach = goal + new Vector3(0, 0, 6);
        var shortEnd = new Vector3(-8.02f, 30.425f, -246.02f);
        var maps = new FakeMaps
        {
            // The flight map ends 7.65 yalms from Ba Go without a landing. The approach has a walk to his platform.
            AirNearAnswer = p => p.Z < approach.Z - 1 ? shortEnd : p,
            GroundUnderAnswer = p => p == shortEnd || p == from ? null : goal.Y,
            WalkAnswer = (a, b) => Ready(a == goal
                ? new GroundPath(PathEnd.Complete, new[] { goal, approach, b }, polygons: 3)
                : Straight(a, b)),
        };

        var plan = Plan(maps, Request(goal, mayFly: true, mounted: true, range: 1.5f) with { From = from, Flying = true });

        Assert.Null(plan.Failure);
        Assert.Collection(plan.Legs,
            flight =>
            {
                Assert.True(flight.Land);
                Assert.DoesNotContain(shortEnd, flight.Points);
                Assert.Equal(goal.Y + TripPlanner.Hover, flight.Points[^1].Y, 3);
            },
            walk =>
            {
                Assert.Equal(LegKind.Walk, walk.Kind);
                Assert.Equal(goal, walk.Points[^1]);
            });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AFlightWaitsWhenTheGoalsGroundIsStillBeingBuilt(bool hasAirNearGoal)
    {
        var goal = new Vector3(0, 30, 60);
        var maps = new FakeMaps
        {
            AirNearAnswer = p => hasAirNearGoal ? p - new Vector3(0, 9, 0) : null,
            GroundUnderAnswer = _ => null,
            WalkAnswer = (_, _) => new NavAnswer<GroundPath?>(NavStatus.NotReady, null),
        };
        var plan = Plan(maps, Request(goal, range: 1.5f) with { From = new Vector3(0, 20, 0), Flying = true, Mounted = true });
        Assert.Empty(plan.Legs);
        Assert.True(plan.Retryable);
    }

    [Fact]
    public void AFlightWaitsForTheTileUnderItsLanding()
    {
        var goal = new Vector3(0, 12, 60);
        var maps = new FakeMaps
        {
            AirNearAnswer = _ => goal + new Vector3(3, 2, 0),
            GroundUnderAnswer = _ => null,
            GroundStatus = p => p.X == 3 ? NavStatus.NotReady : NavStatus.Ready,
            WalkAnswer = (_, _) => Ready(new GroundPath(PathEnd.StartOffMesh)),
        };
        var plan = Plan(maps, Request(goal, range: 1.5f) with { From = new Vector3(0, 22, 0), Flying = true, Mounted = true });
        Assert.Empty(plan.Legs);
        Assert.True(plan.Retryable);
    }

    [Fact]
    public void AFlightCannotReachAPlatformByWalkingToTheFloorBelowIt()
    {
        var goal = new Vector3(0, 12, 60);
        var below = goal - new Vector3(0, 4, 0);
        var maps = new FakeMaps
        {
            GroundUnderAnswer = p => p.Y < 25 ? below.Y : null,
            WalkAnswer = (a, b) => Ready(Straight(a with { Y = below.Y }, b with { Y = below.Y })),
        };
        var plan = Plan(maps, Request(goal, mayFly: true, mounted: true) with { From = new Vector3(0, 30, 0), Flying = true });
        Assert.NotNull(plan.Failure);
        Assert.Empty(plan.Legs);
    }

    [Fact]
    public void AFlightCannotFinishBehindAClosedQuestGateOnTheSameFloor()
    {
        var goal = new Vector3(0, 12, 60);
        var gate = goal - new Vector3(0, 0, 1);
        var maps = new FakeMaps
        {
            GroundUnderAnswer = _ => goal.Y,
            AirNearAnswer = _ => new Vector3(0, 15, 50),
            WalkAnswer = (from, to) => Ready(Straight(from, to == goal ? gate : to)),
            ClosedGate = (from, to) => from == gate && to == goal,
        };
        var request = Request(goal, range: 1.5f) with { From = new Vector3(0, 22, 0), Flying = true, Mounted = true };

        var plan = Plan(maps, request);

        Assert.Contains("gate", plan.Failure);
        Assert.Empty(plan.Legs);
    }

    [Fact]
    public void AFlightCanStillLandAndWalkAsCloseAsTheFloorReachesToACounter()
    {
        var goal = new Vector3(0, 12, 60);
        var counter = new Vector3(0, 12, 57.5f);
        var maps = new FakeMaps
        {
            GroundUnderAnswer = _ => 12,
            AirNearAnswer = _ => new Vector3(0, 15, 50),
            WalkAnswer = (a, b) => Ready(Straight(a, b == goal ? counter : b)),
        };
        var plan = Plan(maps, Request(goal, range: 1.5f) with { From = new Vector3(0, 22, 0), Flying = true, Mounted = true });
        Assert.Null(plan.Failure);
        Assert.True(plan.Legs[0].Land);
        Assert.Equal(counter, plan.Legs[^1].Points[^1]);
    }

    [Theory]
    [InlineData(AirMedium.Air)]
    [InlineData(AirMedium.Water)]
    public void AGoalInReachInOpenAirOrWaterNeedsNoLanding(AirMedium medium)
    {
        var goal = new Vector3(0, 30, 60);
        var maps = new FakeMaps
        {
            GroundUnderAnswer = _ => null,
            FlyAnswer = (a, b) => new AirPath(AirEnd.Complete, AirReason.None,
                new[] { new AirPoint(a, medium), new AirPoint(b, medium) }, Vector3.Distance(a, b), 1),
        };
        var request = Request(goal, range: 1.5f) with { From = new Vector3(0, 20, 0), Mounted = true,
            Flying = medium == AirMedium.Air, Diving = medium == AirMedium.Water };
        var plan = Plan(maps, request);
        Assert.Null(plan.Failure);
        var flight = Assert.Single(plan.Legs);
        Assert.False(flight.Land);
        Assert.InRange(Vector3.Distance(flight.Points[^1], goal), 0, request.Range);
    }

    [Fact]
    public void AFlightStopsBeforeMovingWhenThereIsNoLandingAndTheClosestAirIsOutOfReach()
    {
        var goal = new Vector3(0, 30, 60);
        var maps = new FakeMaps
        {
            AirNearAnswer = _ => goal - new Vector3(0, 7.6f, 0),
            GroundUnderAnswer = _ => null,
            WalkAnswer = (_, _) => Ready(new GroundPath(PathEnd.StartOffMesh)),
        };
        var plan = Plan(maps, Request(goal, range: 1.5f) with { From = new Vector3(0, 20, 0), Flying = true, Mounted = true });
        Assert.Empty(plan.Legs);
        Assert.Contains("no landing", plan.Failure);
        Assert.False(plan.Retryable);
    }

    [Fact]
    public void AFlightReachesAnAirborneGoalAboveAWalkablePlatform()
    {
        var goal = new Vector3(0, 41, 60);
        var maps = new FakeMaps
        {
            GroundUnderAnswer = _ => 33,
            WalkAnswer = (a, b) => Ready(new GroundPath(b == goal ? PathEnd.GoalOffMesh : PathEnd.StartOffMesh)),
        };
        var plan = Plan(maps, Request(goal, range: 1.5f) with { From = new Vector3(0, 45, 0), Flying = true, Mounted = true });

        Assert.Null(plan.Failure);
        var flight = Assert.Single(plan.Legs);
        Assert.False(flight.Land);
        Assert.InRange(Vector3.Distance(flight.Points[^1], goal), 0, 1.5f);
    }

    [Fact]
    public void BlockedTakeoffGetsOneGroundPlanToTheSameObjective()
    {
        var here = new Vector3(45, 6, 255);
        var goal = new Vector3(182, 9, 200);
        var request = new TripRequest(here, goal, 5, true, true, true, false, false) { PreciseEnd = true };
        var flight = new TripPlan([new(LegKind.Fly, [here, new(44, 7, 260), goal])], false, "", null);
        var blocked = flight.CheckDeparture(request, (_, _) => true, out var retry);

        Assert.NotNull(blocked.Failure);
        Assert.Equal(request with { MayFly = false }, retry);
        var walk = Plan(new FakeMaps(), retry!);
        Assert.Null(walk.CheckDeparture(retry!, (_, _) => true, out var second).Failure);
        Assert.All(walk.Legs, leg => Assert.Equal(LegKind.Walk, leg.Kind));
        Assert.Equal(goal, walk.Legs[^1].Points[^1]);
        Assert.Null(second);
        foreach (var airborne in new[] { retry! with { Flying = true }, retry! with { Diving = true } })
        {
            var stale = walk.CheckDeparture(airborne, (_, _) => false, out var another);
            Assert.NotNull(stale.Failure);
            Assert.True(stale.Retryable);
            Assert.Null(another);
        }
        foreach (var other in new[] { request with { Flying = true }, request with { Diving = true }, retry! })
        {
            Assert.NotNull(flight.CheckDeparture(other, (_, _) => true, out var invalid).Failure);
            Assert.Null(invalid);
        }
        Assert.Same(flight, flight.CheckDeparture(request, (_, _) => false, out var clear));
        Assert.Null(clear);
    }

    [Fact]
    public void AFlightCannotEnterItsFirstWaypointThroughADeck()
    {
        var underDeck = new Vector3(25, 14.4f, -184);
        var goal = new Vector3(0, 10, -245);
        var flight = new TripLeg(LegKind.Fly, new[] { underDeck, underDeck, goal });
        var plan = new TripPlan(new[] { flight }, false, "", null);
        // The character moved onto the deck while this route was being planned.
        var here = new Vector3(25, 21, -185);
        static bool CrossesDeck(Vector3 a, Vector3 b) => (a.Y - 16.24f) * (b.Y - 16.24f) < 0;

        var blocked = plan.CheckFlightStart(here, CrossesDeck);
        Assert.NotNull(blocked.Failure);
        Assert.Empty(blocked.Legs);
        Assert.Same(plan, plan.CheckFlightStart(underDeck, CrossesDeck));
        var moved = underDeck + new Vector3(6, 0, 0);
        var clear = plan.CheckFlightStart(moved, CrossesDeck);
        Assert.Null(clear.Failure);
        Assert.Equal(moved, clear.Legs[0].Points[0]);
        Assert.Equal(underDeck, clear.Legs[0].Points[1]);
    }

    [Theory]
    [InlineData(6f, 15f)]
    [InlineData(17f, 40f)]
    public void ADriftingFlightRejoinsAheadOnlyOnACheckedAirSegment(float moved, float expectedZ)
    {
        var start = new Vector3(0, 20, 0);
        var here = new Vector3(0.7f, 20, moved);
        var first = new Vector3(0, 20, 15);
        var goal = new Vector3(0, 20, 40);
        var flight = new TripLeg(LegKind.Fly, [start, start, first, goal])
            { Pinned = new HashSet<int> { 1, 2 }, FirstDirection = first };
        var plan = new TripPlan([flight], false, "", null);
        var request = Request(goal, mayFly: true, mounted: true) with { From = here, Flying = true };
        var clear = plan.CheckDeparture(request, (_, _) => false, out _, (_, _) => true);
        var leg = Assert.Single(clear.Legs);
        Assert.Equal(here, leg.Points[0]);
        Assert.Equal(expectedZ, leg.Points[1].Z);
        Assert.Equal(moved < 15 ? new[] { 1 } : [], leg.Pinned);
        Assert.Null(leg.FirstDirection);
        Assert.NotNull(plan.CheckDeparture(request, (_, _) => true, out _, (_, _) => true).Failure);
        Assert.Equal(start, plan.CheckDeparture(request, (_, _) => false, out _, (_, _) => false).Legs[0].Points[1]);
        var crossing = plan with { Legs = [flight with { Mode = AirMode.Either }] };
        Assert.Equal(start, crossing.CheckDeparture(request, (_, _) => false, out _, (_, _) => true).Legs[0].Points[1]);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void AFlightOnlySkipsAnUnpinnedCornerOnACheckedApproach(bool pinned, bool turns)
    {
        var start = new Vector3(0, 20, 0);
        var bend = new Vector3(0, 20, 15);
        var next = turns ? new Vector3(20, 20, 15) : new Vector3(0, 20, 35);
        var goal = new Vector3(20, 18, 30);
        var here = turns ? new Vector3(3, 20, 15.7f) : new Vector3(0.7f, 20, 18);
        var flight = new TripLeg(LegKind.Fly, [start, start, bend, next, goal])
            { Pinned = pinned ? new HashSet<int> { 1, 2, 3 } : new HashSet<int> { 1, 3 } };
        var plan = new TripPlan([flight], false, "", null);
        var target = pinned ? bend : next;
        var clear = plan.CheckFlightStart(here, (_, _) => false, (a, b) => a == here && b == target);
        var leg = Assert.Single(clear.Legs);
        Assert.Equal(pinned ? new[] { here, bend, next, goal } : [here, next, goal], leg.Points);
        Assert.Equal(pinned ? new[] { 1, 2 } : [1], leg.Pinned);
        Assert.NotNull(plan.CheckFlightStart(here, (_, b) => b == target, (_, _) => true).Failure);
        Assert.Equal(start, plan.CheckFlightStart(here, (_, _) => false, (_, _) => false).Legs[0].Points[1]);
    }

    [Fact]
    public void TheFirstDirectionPinnedByThePlannerDoesNotForceAFlightBackAroundABend()
    {
        var start = new Vector3(0, 20, 0);
        var bend = new Vector3(0, 20, 15);
        var goal = new Vector3(20, 20, 15);
        var maps = new FakeMaps
        {
            GroundUnderAnswer = _ => null,
            FlyAnswer = (a, b) => new AirPath(AirEnd.Complete, AirReason.None,
                [new(a, AirMedium.Air), new(bend, AirMedium.Air), new(b, AirMedium.Air)], 35, 1),
        };
        var plan = Plan(maps, Request(goal, mayFly: true, mounted: true) with { From = start, Flying = true });
        var flight = Assert.Single(plan.Legs);
        Assert.Contains(2, flight.Pinned);
        Assert.Equal(bend, flight.Points[2]);
        var here = new Vector3(3, 20, 15.7f);
        var clear = plan.CheckFlightStart(here, (_, _) => false, (a, b) => a == here && b == flight.Points[3]);
        Assert.Equal(new[] { here, flight.Points[3] }, Assert.Single(clear.Legs).Points);
    }

    [Fact]
    public void AReplannedFlightContinuesAheadWhenTheCharacterIsAlreadyOnItsFirstSegment()
    {
        var start = new Vector3(0, 20, 0);
        var corner = new Vector3(0, 20, 15);
        var goal = new Vector3(0, 25, 40);
        var flight = new TripLeg(LegKind.Fly, new[] { start, start, corner, goal });
        var plan = new TripPlan(new[] { flight }, false, "", null);
        var here = start + new Vector3(0, 0, 6);
        var probes = new List<(Vector3, Vector3)>();

        var clear = plan.CheckFlightStart(here, (a, b) => { probes.Add((a, b)); return false; });

        Assert.Equal((here, corner), Assert.Single(probes));
        Assert.Equal(new[] { here, corner, goal }, Assert.Single(clear.Legs).Points);
        Assert.NotNull(plan.CheckFlightStart(here, (_, b) => b == corner).Failure);
    }

    [Fact]
    public void TheCornerAMountIsTurnedAtStandingStaysThatCornerWhenTheFlightsStartIsLeftBehind()
    {
        var start = new Vector3(0, 20, 0);
        Vector3 corner = new(0, 20, 15), back = new(0, 25, 40), goal = new(0, 25, 34);
        var plan = new TripPlan([new TripLeg(LegKind.Fly, [start, start, corner, back, goal]) { Stands = new HashSet<int> { 3 }, Close = new Dictionary<int, float> { [3] = 0.4f } }], false, "", null);

        var leg = plan.CheckFlightStart(start + new Vector3(0, 0, 6), (_, _) => false).Legs[0];

        Assert.Equal(back, leg.Points[Assert.Single(leg.Stands)]);
        var (close, near) = Assert.Single(leg.Close);
        Assert.Equal((back, 0.4f), (leg.Points[close], near));
    }

    /// <summary>
    /// A street at y 0 with the goal on it at z 300, and beside the goal a roof 2 yalms up from z 301 to 306 that is
    /// not joined on foot to the street (an island). The free air nearest the goal that a flight reaches is over the
    /// roof's edge (an awning over the goal). <paramref name="roofHeight"/> sets how far the roof stands above the street.
    /// </summary>
    private static FakeMaps StreetBesideARoof(float roofHeight = 2f)
    {
        static bool OnRoof(Vector3 p) => p.Z >= 301 && p.Z <= 306;
        return new FakeMaps
        {
            AirNearAnswer = p => Vector2.Distance(new(p.X, p.Z), new(0, 300)) < 0.5f
                ? new Vector3(0, roofHeight + 1.5f, 301.5f)
                : new Vector3(p.X, Math.Max(p.Y, OnRoof(p) ? roofHeight + 1 : 1), p.Z),
            GroundUnderAnswer = p => OnRoof(p) ? roofHeight : 0f,
            SmallIslandAnswer = p => p.Y > 0.5f && OnRoof(p),
            WalkAnswer = (a, b) =>
            {
                var aRoof = a.Y > 0.5f && OnRoof(a);
                var bRoof = b.Y > 0.5f && OnRoof(b);
                if (aRoof == bRoof) return Ready(Straight(a, b));
                // Not joined: the walk ends on the start's own ground, at its point nearest the goal.
                var end = aRoof ? new Vector3(b.X, roofHeight, Math.Clamp(b.Z, 301, 306)) : new Vector3(b.X, 0, b.Z - 300.9f < 306.1f - b.Z ? 300.9f : 306.1f);
                return Ready(new GroundPath(PathEnd.Unreachable, new[] { a, end }, polygons: 3));
            },
        };
    }

    [Fact]
    public void AFlightToAGoalBesideARoofLandsOnTheGoalsOwnStreetNotOnTheRoof()
    {
        var goal = new Vector3(0, 0, 300);
        var maps = StreetBesideARoof();
        var plan = Plan(maps, Request(goal, mayFly: true, range: 1.5f));

        Assert.Null(plan.Failure);
        var flight = plan.Legs[0];
        Assert.Equal(LegKind.Fly, flight.Kind);
        Assert.True(flight.Land);
        var landing = flight.Points[^1] - new Vector3(0, TripPlanner.Hover, 0);
        Assert.True(MathF.Abs(landing.Y) < 0.1f, $"lands at {landing}, on the roof");
        // Whatever is walked after it ends at the goal itself.
        if (plan.Legs.Count > 1) Assert.Equal(goal, plan.Legs[^1].Points[^1]);
    }

    private static TripRequest FromTheRoof(bool mayFly = false, bool mounted = false, bool mayMount = false)
        => new(new Vector3(0, 0, 303), new Vector3(0, 0, 300), 1.5f, mayFly, mayMount, mounted, Flying: false, Diving: false);

    [Fact]
    public void OnARoofBesideTheGoalASmallDropIsWalkedOffOntoTheGoalsStreet()
    {
        var maps = StreetBesideARoof(roofHeight: 2f);
        var r = FromTheRoof() with { From = new Vector3(0, 2, 303) };
        var plan = Plan(maps, r);

        Assert.Null(plan.Failure);
        var walk = Assert.Single(plan.Legs);
        Assert.Equal(LegKind.Walk, walk.Kind);
        Assert.Equal(r.To, walk.Points[^1]);
        // Off the roof's edge and down onto the street beside it.
        Assert.Contains(walk.Points, p => MathF.Abs(p.Y - 2) < 0.1f && MathF.Abs(p.Z - 301) < 0.1f);
        Assert.Contains(walk.Points, p => MathF.Abs(p.Y) < 0.1f && p.Z > 300.5f && p.Z < 301);
    }

    [Fact]
    public void OnARoofTheMapHasNoGroundForTheSmallDropFromWhereTheCharacterStandsIsWalkedOff()
    {
        // As at Regitt's: the roof is too small and steep for the map, so the walk from it starts on a closed pocket of
        // street under its eaves, which doesn't join the street the goal stands on.
        var goal = new Vector3(0, 0, 300);
        var maps = new FakeMaps
        {
            WalkAnswer = (a, b) => a.Y > 0.5f
                ? Ready(new GroundPath(PathEnd.Unreachable, new[] { new Vector3(a.X, 0, 303), new Vector3(0, 0, 302.5f) }, polygons: 1))
                : a == goal ? Ready(new GroundPath(PathEnd.Complete, new[] { a, new Vector3(0, 0, 301.2f) }, polygons: 2))
                : Ready(Straight(a, b)),
        };
        var r = FromTheRoof() with { From = new Vector3(0, 2.2f, 302) };
        var plan = Plan(maps, r);

        Assert.Null(plan.Failure);
        var walk = Assert.Single(plan.Legs);
        Assert.Equal(r.From, walk.Points[0]);
        Assert.Equal(new Vector3(0, 0, 301.2f), walk.Points[1]);
        Assert.Equal(goal, walk.Points[^1]);
        // The step off the edge is named, for the game's collision to say whether it is open.
        Assert.Equal(0, walk.Drop);
    }

    [Fact]
    public void TheWalkAfterADropIsSearchedInItsActualDirection()
    {
        var maps = StreetBesideARoof();
        var ordinary = maps.WalkAnswer;
        var trip = FromTheRoof() with { From = new Vector3(0, 2, 303) };
        var via = new Vector3(3, 0, 300.5f);
        maps.WalkAnswer = (a, b) => a.Y == 0 && a != trip.To && b == trip.To
            ? Ready(new GroundPath(PathEnd.Complete, [a, via, b])) : ordinary(a, b);
        var walk = Assert.Single(Plan(maps, trip).Legs);
        Assert.Contains(via, walk.Points);
        Assert.Equal(trip.To, walk.Points[^1]);
    }

    [Fact]
    public async Task AWalkOffALedgeKeepsItsEdgeItsWalkOversAndItsExactEndAsFound()
    {
        // Off the roof, then a winding walk on the street with a walk-over at its second corner, to an exact end. A wall stands
        // at every corner of the street, so every corner free to move is moved off it.
        var maps = StreetBesideARoof();
        var ordinary = maps.WalkAnswer;
        var trip = FromTheRoof() with { From = new Vector3(0, 2, 303), PreciseEnd = true, Range = 0.3f };
        Vector3[] street = [new(0, 0, 300.9f), new(20, 0, 290), new(20, 0, 270), new(-20, 0, 270), new(-20, 0, 290), new(-5, 0, 299), trip.To];
        maps.WalkAnswer = (a, b) => a.Y == 0 && a != trip.To && b == trip.To
            ? Ready(new GroundPath(PathEnd.Complete, [a, .. street.Skip(1)], links: [new(2, 5u, LinkKind.WalkOver)])) : ordinary(a, b);
        maps.WallAnswer = (p, reach) => new WallRoom(p, MathF.Min(reach, street.Min(c => Vector3.Distance(c with { Y = p.Y }, p))));
        maps.WidthAnswer = (_, _) => new SideRoom(10, 10);
        maps.ClearGround = (_, _) => true;
        var plan = await TripPlanner.Plan(maps, trip, CancellationToken.None, variation: new TripVariation(4));
        var walk = Assert.Single(plan.Legs);
        Assert.True(walk.Drop >= 0);
        var at = walk.Drop + 1;
        // The street's corners in the walk: its walk-over (corners 2 and 3) and the corner leading up to it (1) as found, the
        // corner starting the last stretch to the exact end (5) as found, the one between (4) moved off its wall.
        Assert.Equal(street[1], walk.Points[at + 1]);
        Assert.Equal(street[2], walk.Points[at + 2]);
        Assert.Equal(street[3], walk.Points[at + 3]);
        Assert.NotEqual(street[4], walk.Points[at + 4]);
        Assert.Equal(street[5], walk.Points[^2]);
        Assert.Equal(trip.To, walk.Points[^1]);
    }

    [Fact]
    public void AnEdgeTheGameSaysIsntOpenIsNotWalkedOffButFlownOffOrSaid()
    {
        var maps = StreetBesideARoof(roofHeight: 2f);
        var shut = FromTheRoof() with { From = new Vector3(0, 2, 303), WalkOff = false };
        var plan = Plan(maps, shut);
        Assert.NotNull(plan.Failure);
        Assert.Contains("isn't open", plan.Failure);

        // Left out because it was missed before, the edge is open as far as anyone knows: no railing or wall is blamed.
        var missed = Plan(maps, shut with { WalkOffMissed = true });
        Assert.EndsWith("with no way down", missed.Failure!.TrimEnd('.'));

        var flown = Plan(maps, shut with { MayFly = true, Mounted = true });
        Assert.Null(flown.Failure);
        Assert.Equal(LegKind.Fly, flown.Legs[0].Kind);
        Assert.True(MathF.Abs(flown.Legs[0].Points[^1].Y - TripPlanner.Hover) < 0.1f, $"lands at {flown.Legs[0].Points[^1]}");
    }

    [Fact]
    public void AFarWalkOffARoofIsTakenWhenNoFlightFinishesAtTheGoal()
    {
        // Far along a roof beside the goal: the walk off its edge gets there, but every landing's walk misses the goal.
        var maps = StreetBesideARoof(roofHeight: 2f);
        var ordinary = maps.WalkAnswer;
        var trip = FromTheRoof(mayFly: true, mounted: true) with { From = new Vector3(-60, 2, 303) };
        var below = new Vector3(0, 0, 300.9f);
        maps.WalkAnswer = (a, b) => a.Y < 0.5f && a != below && b == trip.To ? Ready(new GroundPath(PathEnd.GoalOffMesh)) : ordinary(a, b);

        var plan = Plan(maps, trip);

        Assert.Null(plan.Failure);
        var walk = Assert.Single(plan.Legs);
        Assert.True(walk.Drop >= 0);
        Assert.Equal(trip.To, walk.Points[^1]);
        Assert.Contains("walking route", plan.Note);
    }

    /// <summary>Far along a roof beside the goal, flying allowed; the ground where the flight lands isn't built yet.</summary>
    private static (FakeMaps Maps, TripRequest Trip) FarOnARoofWithTheLandingUnbuilt()
    {
        var maps = StreetBesideARoof(roofHeight: 2f);
        var ordinary = maps.WalkAnswer;
        var trip = FromTheRoof(mayFly: true, mounted: true) with { From = new Vector3(-60, 2, 303) };
        var below = new Vector3(0, 0, 300.9f);
        maps.WalkAnswer = (a, b) => a.Y < 0.5f && a != below && b == trip.To ? new(NavStatus.NotReady, null) : ordinary(a, b);
        return (maps, trip);
    }

    [Fact]
    public void AFarWalkOffARoofThatReachesTheGoalIsTakenWhileTheFlightsLandingIsStillBeingBuilt()
    {
        // The walk off the roof gets right to the goal: no need to wait for the flight's landing to be built.
        var (maps, trip) = FarOnARoofWithTheLandingUnbuilt();

        var plan = Plan(maps, trip);

        Assert.Null(plan.Failure);
        var walk = Assert.Single(plan.Legs);
        Assert.True(walk.Drop >= 0);
        Assert.Equal(trip.To, walk.Points[^1]);
    }

    [Fact]
    public void AFarWalkOffARoofEndingShortWaitsForTheMapWhenTheFlightsLandingIsStillBeingBuilt()
    {
        // The walk off the roof ends a yalm short of the goal (within its range, but not on its floor): the flight may still work,
        // so it is asked again once its landing is built.
        var (maps, trip) = FarOnARoofWithTheLandingUnbuilt();
        var below = new Vector3(0, 0, 300.9f);
        var landingUnbuilt = maps.WalkAnswer;
        maps.WalkAnswer = (a, b) => a == below && b == trip.To
            ? Ready(new GroundPath(PathEnd.Unreachable, [below, new Vector3(1, 0, 300)], polygons: 3)) : landingUnbuilt(a, b);
        // On foot alone that walk is taken.
        Assert.Null(Plan(maps, trip with { MayFly = false }).Failure);

        var plan = Plan(maps, trip);

        Assert.NotNull(plan.Failure);
        Assert.True(plan.Retryable);
        Assert.DoesNotContain("walking route", plan.Note);
    }

    [Fact]
    public void OnARoofBesideTheGoalWithAHigherDropTheCharacterTakesOffAndLandsOnTheGoalsStreet()
    {
        var maps = StreetBesideARoof(roofHeight: 4f);
        var r = FromTheRoof(mayFly: true, mounted: true) with { From = new Vector3(0, 4, 303) };
        var plan = Plan(maps, r);

        Assert.Null(plan.Failure);
        var flight = plan.Legs[0];
        Assert.Equal(LegKind.Fly, flight.Kind);
        Assert.True(flight.Land);
        Assert.True(MathF.Abs(flight.Points[^1].Y - TripPlanner.Hover) < 0.1f, $"lands at {flight.Points[^1]}");
    }

    [Fact]
    public void OnARoofBesideTheGoalWithNoWayDownTheReasonSaysSo()
    {
        var maps = StreetBesideARoof(roofHeight: 4f);
        var plan = Plan(maps, FromTheRoof() with { From = new Vector3(0, 4, 303) });

        Assert.NotNull(plan.Failure);
        Assert.Contains("roof or ledge", plan.Failure);
        Assert.Contains("no way down", plan.Failure);
    }

    [Fact]
    public void AWayEndingOnTheWideGroundAboveAGoalInAHollowCountsAsThere()
    {
        // A gathering point down in a hollow whose floor the map can't join: the way ends on the rim, 2 yalms above it.
        var maps = new FakeMaps
        {
            WalkAnswer = (a, b) => Ready(new GroundPath(PathEnd.Unreachable, new[] { a, new Vector3(0, 2, 49) }, polygons: 40)),
        };
        var plan = Plan(maps, Request(new Vector3(0, 0, 50), range: 1.5f));
        Assert.Null(plan.Failure);
        Assert.Equal(LegKind.Walk, Assert.Single(plan.Legs).Kind);
    }

    [Fact]
    public void AWayEndingOnASmallIslandHighAboveTheGoalIsNotThere()
    {
        // The same rim, but a roof of its own beside the goal: from up there the game refuses the talk.
        var maps = new FakeMaps
        {
            WalkAnswer = (a, b) => Ready(new GroundPath(PathEnd.Unreachable, new[] { a, new Vector3(0, 2, 49) }, polygons: 40)),
            SmallIslandAnswer = p => p.Y > 1,
        };
        var plan = Plan(maps, Request(new Vector3(0, 0, 50), range: 1.5f));
        Assert.NotNull(plan.Failure);
        Assert.Contains("roof or ledge", plan.Failure);
    }

    [Fact]
    public void AWalkGetsThereOnlyAsTheTripJudgesIt()
    {
        var goal = new Vector3(0, 0, 100);
        Assert.True(TripPlanner.WalkGetsThere(Straight(Vector3.Zero, goal), goal, 1f));
        // Ending right beside it and taking a known drop both count.
        Assert.True(TripPlanner.WalkGetsThere(new GroundPath(PathEnd.Unreachable, new[] { Vector3.Zero, new Vector3(0, 0, 99) }), goal, 1f));
        Assert.True(TripPlanner.WalkGetsThere(new GroundPath(PathEnd.Complete, new[] { Vector3.Zero, new Vector3(0, -3, 50), goal }, links: [new(1, 7u, LinkKind.Drop)]), goal, 1f));
        Assert.False(TripPlanner.WalkGetsThere(new GroundPath(PathEnd.Complete, [Vector3.Zero, goal], links: [new(0, 7u, LinkKind.Lift)]), goal, 1f));
        Assert.False(TripPlanner.WalkGetsThere(new GroundPath(PathEnd.Unreachable, new[] { Vector3.Zero, new Vector3(0, 0, 80) }), goal, 1f));
        Assert.False(TripPlanner.WalkGetsThere(new GroundPath(PathEnd.GoalOffMesh, new[] { Vector3.Zero, goal }), goal, 1f));
    }

    // How long a planned way takes, by the time model's starting values (run 6, ride 12, fly 20 y/s; mounting 1.7 s,
    // take-off 0.75 s, landing 1.0 s; a link its interaction time).

    [Fact]
    public void AShortWalkIsEstimatedAtRunningSpeed()
    {
        var plan = Plan(new FakeMaps(), Request(new Vector3(0, 0, 30)));

        var leg = Assert.Single(plan.Legs);
        Assert.False(plan.MountFirst);
        Assert.Equal(5f, leg.Seconds, 3);
        Assert.Equal(5f, plan.Seconds, 3);
        Assert.Equal(5.0, plan.Estimate![TripTimeKind.Walk], 3);
        Assert.Equal(0.0, plan.Estimate[TripTimeKind.Mount]);
    }

    [Fact]
    public void AFarWalkIsEstimatedAsARideWithMountingFirst()
    {
        var plan = Plan(new FakeMaps(), Request(new Vector3(0, 0, 120)));

        var leg = Assert.Single(plan.Legs);
        Assert.True(plan.MountFirst);
        Assert.Equal(10f, leg.Seconds, 3);
        Assert.Equal(1.7f + 10f, plan.Seconds, 3);
        Assert.Equal(1.7, plan.Estimate![TripTimeKind.Mount], 3);
        Assert.Equal(10.0, plan.Estimate[TripTimeKind.Ride], 3);
        Assert.Equal(0.0, plan.Estimate[TripTimeKind.Walk]);
    }

    [Fact]
    public void AlreadyMountedARideNeedsNoMounting()
    {
        var plan = Plan(new FakeMaps(), Request(new Vector3(0, 0, 120), mounted: true));

        Assert.Equal(10f, plan.Seconds, 3);
        Assert.Equal(0.0, plan.Estimate![TripTimeKind.Mount]);
    }

    [Fact]
    public void AFlightIsEstimatedWithMountingTakeOffCruiseAndLanding()
    {
        var plan = Plan(new FakeMaps(), Request(new Vector3(0, 0, 300), mayFly: true));

        var leg = Assert.Single(plan.Legs);
        Assert.Equal(LegKind.Fly, leg.Kind);
        // Up 2 yalms into the free air, 300 across, down to hover a yalm over the landing.
        Assert.Equal(303f, leg.Length, 3);
        Assert.Equal(303f / 20f, leg.Seconds, 3);
        Assert.Equal(1.7f + 0.75f + 303f / 20f + 1.0f, plan.Seconds, 3);
        Assert.Equal(1.7, plan.Estimate![TripTimeKind.Mount], 3);
        Assert.Equal(0.75, plan.Estimate[TripTimeKind.TakeOff], 3);
        Assert.Equal(1.0, plan.Estimate[TripTimeKind.Land], 3);
    }

    [Fact]
    public void FromTheAirAFlightNeedsNoMountingOrTakeOff()
    {
        var r = new TripRequest(new Vector3(0, 30, 0), new Vector3(0, 0, 300), 1f, MayFly: true, MayMount: true, Mounted: true, Flying: true, Diving: false);
        var plan = Plan(new FakeMaps(), r);

        var leg = Assert.Single(plan.Legs);
        Assert.Equal(LegKind.Fly, leg.Kind);
        Assert.Equal(leg.Length / 20f + 1.0f, plan.Seconds, 3);
        Assert.Equal(0.0, plan.Estimate![TripTimeKind.TakeOff]);
        Assert.Equal(0.0, plan.Estimate[TripTimeKind.Mount]);
    }

    [Fact]
    public void ALinkIsEstimatedAtItsInteractionTimeAndTheWalksAtRunningSpeed()
    {
        var plan = Plan(TwoFloors(600), Request(new Vector3(20, 90, 0)), Lift(new(5, 0, 0), new(5, 90, 5)));

        Assert.Equal(new[] { LegKind.Walk, LegKind.Link, LegKind.Walk }, plan.Legs.Select(l => l.Kind));
        Assert.Equal(5f / 6f, plan.Legs[0].Seconds, 3);
        Assert.Equal(12f, plan.Legs[1].Seconds, 3);
        Assert.Equal(MathF.Sqrt(15 * 15 + 5 * 5) / 6f, plan.Legs[2].Seconds, 3);
        Assert.Equal(plan.Legs.Sum(l => l.Seconds), plan.Seconds, 3);
        Assert.Equal(12.0, plan.Estimate![TripTimeKind.Link], 3);
    }

    [Fact]
    public void ADropIsEstimatedAsItsTimeInTheAirAndItsRiskCountsOnlyInTheScore()
    {
        var maps = new FakeMaps
        {
            WalkAnswer = (a, b) => Ready(new GroundPath(PathEnd.Complete, new[] { a, new Vector3(0, 2, 10), new Vector3(0, 0, 12), b }, polygons: 9,
                links: [new(1, 7u, LinkKind.Drop)])),
        };
        var plan = Plan(maps, Request(new Vector3(0, 0, 100), mayMount: false));

        Assert.Equal(new[] { LegKind.Walk, LegKind.Crossing, LegKind.Walk }, plan.Legs.Select(l => l.Kind));
        // The drop takes its time in the air (longer than its 2.8 yalms at running speed); what it risks is in the score only.
        Assert.Equal(MathF.Max(plan.Legs[1].Length / 6f, TripTimeModel.StartingDropSeconds), plan.Legs[1].Seconds, 3);
        Assert.Equal((plan.Legs[0].Length + plan.Legs[2].Length) / 6f + plan.Legs[1].Seconds, plan.Seconds, 3);
        Assert.Equal(plan.Legs[1].Seconds, plan.Estimate![TripTimeKind.Crossing], 3);
        Assert.Equal(RouteRisk.DropSeconds, plan.Risk.Drops, 3);
        Assert.Equal(plan.Seconds + RouteRisk.DropSeconds, plan.Score, 3);
    }

    [Fact]
    public void ARiderGetsOffForADropNotSafeMountedAndWalksTheRest()
    {
        var maps = new FakeMaps
        {
            WalkAnswer = (a, b) => Ready(new GroundPath(PathEnd.Complete, new[] { a, new Vector3(0, 2, 10), new Vector3(0, 0, 12), b }, polygons: 9,
                links: [new(1, 7u, LinkKind.Drop)])),
        };
        var plan = Plan(maps, Request(new Vector3(0, 0, 100)));

        Assert.True(plan.MountFirst);
        Assert.Equal(plan.Legs[0].Length / 12f, plan.Estimate![TripTimeKind.Ride], 3);
        Assert.Equal(plan.Legs[2].Length / 6f, plan.Estimate[TripTimeKind.Walk], 3);
    }

    [Fact]
    public async Task APlotGateIsRiddenThroughAfterTheWaitForItToOpen()
    {
        var maps = new FakeMaps
        {
            WalkAnswer = (a, b) => Ready(new GroundPath(PathEnd.Complete, new[] { a, new Vector3(0, 0, 40), new Vector3(0, 0, 43), b }, polygons: 9,
                links: [new(1, 7u, LinkKind.Door)])),
        };
        var riding = Plan(maps, Request(new Vector3(0, 0, 100), mounted: true));
        var walking = Plan(maps, Request(new Vector3(0, 0, 100), mayMount: false));

        Assert.Equal(new[] { LegKind.Walk, LegKind.Crossing, LegKind.Walk }, riding.Legs.Select(l => l.Kind));
        // The trip stays on the mount through the gate: the gate's 3 yalms at riding speed, after the wait for it.
        Assert.Equal(TripTimeModel.StartingGateSeconds + 3f / 12f, riding.Legs[1].Seconds, 3);
        Assert.Equal(riding.Legs[2].Length / 12f, riding.Legs[2].Seconds, 3);
        Assert.Equal(TripTimeModel.StartingGateSeconds + 3f / 6f, walking.Legs[1].Seconds, 3);
        // A measured wait replaces the starting one.
        var measured = await TripPlanner.Plan(maps, Request(new Vector3(0, 0, 100), mounted: true), CancellationToken.None,
            times: new TripTimeModel { GateSeconds = 2.5f });
        Assert.Equal(2.5f + 3f / 12f, measured.Legs[1].Seconds, 3);
    }

    [Fact]
    public async Task TheTimeModelIsHandedInSoMeasuredSpeedsReplaceTheStartingValues()
    {
        var measured = new TripTimeModel { RideSpeed = 9f, MountSeconds = 2f };
        var plan = await TripPlanner.Plan(new FakeMaps(), Request(new Vector3(0, 0, 120)), CancellationToken.None, times: measured);

        Assert.Equal(2f + 120f / 9f, plan.Seconds, 3);
    }

    [Fact]
    public async Task AMeasuredLinkTimeReplacesItsStartingValue()
    {
        var measured = new TripTimeModel { LinkSeconds = new Dictionary<LinkKind, float> { [LinkKind.Lift] = 20f } };
        var plan = await TripPlanner.Plan(TwoFloors(600), Request(new Vector3(20, 90, 0)), CancellationToken.None,
            new[] { Lift(new(5, 0, 0), new(5, 90, 5)) }, times: measured);

        Assert.Equal(20f, plan.Legs[1].Seconds, 3);
        Assert.Equal(NavFilter.InteractionSeconds(LinkKind.Shard), measured.Link(LinkKind.Shard));
    }

    // Candidates, their scores and the choice.

    /// <summary>
    /// A lift beside the start of <see cref="TwoFloors"/>(20): walking round (about 100 yalms, 16.8 s on foot) and the lift
    /// (12 s and two short walks, 15.5 s) are nearly as good as each other.
    /// </summary>
    private static readonly NavLink CloseLift = Lift(new(5, 0, 0), new(5, 90, 5));

    private static TripPlan PlanWith(FakeMaps maps, TripRequest r, TripVariation variation, params NavLink[] links)
        => TripPlanner.Plan(maps, r, CancellationToken.None, links, variation).GetAwaiter().GetResult();

    [Fact]
    public void WhereFlyingIsAllowedATripOf40YalmsIsFlownAndTheGroundIsOnlyTheFallback()
    {
        var plan = Plan(new FakeMaps(), Request(new Vector3(0, 0, 45), mayFly: true));
        Assert.Equal(LegKind.Fly, Assert.Single(plan.Legs).Kind);
        Assert.Equal(RouteKind.Flight, plan.Kind);
        Assert.True(Assert.Single(plan.Candidates, c => c.Kind == RouteKind.Ground).Fallback);
        // The ground's score doesn't matter: whatever the seed, the flight is taken.
        for (var seed = 0; seed < 50; seed++)
            Assert.Equal(RouteKind.Flight, PlanWith(new FakeMaps(), Request(new Vector3(0, 0, 45), mayFly: true), new TripVariation(seed)).Kind);
    }

    [Fact]
    public void UnderFortyYalmsTheTripIsWalkedWithoutMountingEvenWhereFlyingIsAllowed()
    {
        var plan = Plan(new FakeMaps(), Request(new Vector3(0, 0, 38), mayFly: true));
        Assert.Equal(LegKind.Walk, Assert.Single(plan.Legs).Kind);
        Assert.False(plan.MountFirst);
        Assert.Equal(RouteKind.Ground, plan.Kind);
    }

    [Fact]
    public void AWalkHardlySlowerThanALiftIsTakenSinceItNeedsNoStop()
    {
        var r = Request(new Vector3(20, 90, 0), mayMount: false);
        var plan = Plan(TwoFloors(20), r, CloseLift);
        Assert.Equal(RouteKind.Ground, plan.Kind);
        Assert.Equal(2, plan.Candidates.Count);
        var walk = Assert.Single(plan.Candidates, c => c.Kind == RouteKind.Ground);
        var lift = Assert.Single(plan.Candidates, c => c.Kind == RouteKind.Links);
        Assert.True(lift.Score < walk.Score);
        Assert.True(walk.Score - lift.Score <= RouteChoice.CalmSeconds);
        Assert.Equal(walk.Score, plan.Score, 3);
        Assert.True(walk.Shape!.Value.Stops < lift.Shape!.Value.Stops);
        // No seed changes it: the lift isn't as calm, so there is nothing to draw.
        for (var seed = 0; seed < 50; seed++)
        {
            Assert.Equal(RouteKind.Ground, PlanWith(TwoFloors(20), r, new TripVariation(seed, Exact: true), CloseLift).Kind);
            Assert.Equal(RouteKind.Ground, PlanWith(TwoFloors(20), r, new TripVariation(seed), CloseLift).Kind);
        }
    }

    [Fact]
    public void AWayWithAFareIsMarkedAndStillTakenWhereItIsFarQuicker()
    {
        var r = Request(new Vector3(20, 90, 0), mayMount: false);
        var ferry = CloseLift with { Gil = 40 };
        var plan = Plan(TwoFloors(20), r, ferry);
        Assert.True(Assert.Single(plan.Candidates, c => c.Kind == RouteKind.Links).Paid);
        Assert.False(Assert.Single(plan.Candidates, c => c.Kind == RouteKind.Ground).Paid);
        // Far quicker than the walk, it is still taken.
        Assert.Equal(RouteKind.Links, Plan(TwoFloors(600), r, ferry).Kind);
        Assert.Contains("costs a fare", RouteChoice.Line(plan));
    }

    [Fact]
    public void AClearlySlowerWayIsNeverDrawn()
    {
        // Round the far side is 600 yalms on foot: far outside the leeway of the lift.
        var r = Request(new Vector3(20, 90, 0), mayMount: false);
        for (var seed = 0; seed < 200; seed++)
        {
            var plan = PlanWith(TwoFloors(600), r, new TripVariation(seed), CloseLift);
            Assert.Equal(RouteKind.Links, plan.Kind);
            Assert.Contains(plan.Candidates, c => c.Kind == RouteKind.Ground);
        }
    }

    [Fact]
    public void AReplanKeepsTheKindChosenWhileItIsInsideTheLeewayOtherwiseTheBest()
    {
        var r = Request(new Vector3(20, 90, 0), mayMount: false);
        Assert.Equal(RouteKind.Ground, PlanWith(TwoFloors(20), r, new TripVariation(5) { Keep = RouteKind.Ground }, CloseLift).Kind);
        // Exact mode keeps it as well, or its second plan would turn the character round. Only a re-plan after getting stuck takes the best.
        Assert.Equal(RouteKind.Ground, PlanWith(TwoFloors(20), r, new TripVariation(5, Exact: true) { Keep = RouteKind.Ground }, CloseLift).Kind);
        Assert.Equal(RouteKind.Links, PlanWith(TwoFloors(20), r, new TripVariation(5) { TakeBest = true }, CloseLift).Kind);
        Assert.Equal(RouteKind.Links, PlanWith(TwoFloors(600), r, new TripVariation(5) { Keep = RouteKind.Ground }, CloseLift).Kind);
        // A kind that no longer exists: the best of those that do.
        Assert.Equal(RouteKind.Links, PlanWith(TwoFloors(20), r, new TripVariation(5) { Keep = RouteKind.Flight }, CloseLift).Kind);
    }

    [Fact]
    public void ATripRemembersTheKindItsFirstPlanChoseAndItsReplansAskForIt()
    {
        var r = Request(new Vector3(20, 90, 0), mayMount: false);
        var trip = new Trip(r, seed: 11, openAhead: null);
        Assert.Null(trip.Variation.Keep);
        var first = PlanWith(TwoFloors(20), r, trip.Variation, CloseLift);
        trip.Planned(first, 0);
        Assert.NotNull(first.Kind);
        Assert.Equal(first.Kind, trip.Variation.Keep);
        Assert.Equal(11, trip.Variation.Seed);
        // A later plan of another kind (a re-plan for a map change, say) doesn't change what the trip chose.
        var other = PlanWith(TwoFloors(20), r, new TripVariation(0) { Keep = first.Kind == RouteKind.Links ? RouteKind.Ground : RouteKind.Links }, CloseLift);
        Assert.NotEqual(first.Kind, other.Kind);
        trip.Planned(other, 1);
        Assert.Equal(first.Kind, trip.Variation.Keep);
    }

    /// <summary>
    /// Round the river on foot is 64 yalms (10.7 s); <see cref="Ferry"/> takes 12 s plus its two short walks (14.7 s): a little
    /// slower, inside the leeway, so the way over it is only there for variety (the droppable extra search).
    /// </summary>
    private static FakeMaps River() => new()
    {
        WalkAnswer = (a, b) => a == Vector3.Zero && b == RiverGoal
            ? Ready(new GroundPath(PathEnd.Complete, new[] { a, new Vector3(25, 0, 20), b }, polygons: 3)) : Ready(Straight(a, b)),
    };

    private static readonly Vector3 RiverGoal = new(0, 0, 40);
    private static readonly NavLink Ferry = Lift(new(5, 0, 0), new(5, 0, 30));

    private static FakeMaps OpenDetour(Vector3 goal, float offset = 18) => new()
    {
        WalkAnswer = (a, b) => a == Vector3.Zero && b == goal
            ? Ready(new GroundPath(PathEnd.Complete, [a, new(offset, 0, 0), new(offset, 0, goal.Z), b])) : Ready(Straight(a, b)),
        ClearGround = (_, _) => true,
        WallAnswer = (p, reach) => new WallRoom(p, reach),
        WidthAnswer = (_, _) => new SideRoom(10, 10),
        TimeLeft = Timeout.InfiniteTimeSpan,
    };

    [Theory]
    [InlineData(8f, false)]
    [InlineData(4f, true)]
    public async Task TheShorterWalkDecidesWhetherToSearchForALink(float liftSeconds, bool withinLeeway)
    {
        // The detour takes seven seconds, the shortcut one. Only the four-second lift is within five seconds of the walk.
        var goal = new Vector3(0, 0, 6);
        var maps = OpenDetour(goal);
        maps.TimeLeft = TimeSpan.Zero;
        var lift = Lift(new(0, 0, 1), new(0, 0, 5));
        var times = new TripTimeModel { LinkSeconds = new Dictionary<LinkKind, float> { [LinkKind.Lift] = liftSeconds } };
        var plan = await TripPlanner.Plan(maps, Request(goal, mayMount: false), CancellationToken.None, [lift], new TripVariation(1), times);

        Assert.Equal(RouteKind.Ground, plan.Kind);
        Assert.Equal([Vector3.Zero, goal], Assert.Single(plan.Legs).Points);
        Assert.Single(maps.Walks);
        if (withinLeeway) Assert.Contains(plan.Candidates, c => c is { Kind: RouteKind.Links, Dropped: true });
        else Assert.DoesNotContain(plan.Candidates, c => c.Kind == RouteKind.Links);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlyAShortcutKeepsALiftExactlyAtTheEdgeOfTheLeeway(bool shortcut)
    {
        // The 6-yalm walk plus 30 yalms of leeway ties the 6-second lift at 36 standard yalms.
        var plan = await PlanAtLiftBoundary(shortcut, 6f);
        Assert.Equal(shortcut ? RouteKind.Links : RouteKind.Ground, plan.Kind);
        Assert.Equal(shortcut ? 6f : 1f, plan.Seconds);
        if (!shortcut) Assert.DoesNotContain(plan.Candidates, c => c.Kind == RouteKind.Links);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task TheLiftBoundaryKeepsOnlyTheCloserNeighbour(bool shortcut, bool below)
    {
        var seconds = below ? MathF.BitDecrement(6f) : MathF.BitIncrement(6f);
        var plan = await PlanAtLiftBoundary(shortcut, seconds);
        Assert.Equal(below ? RouteKind.Links : RouteKind.Ground, plan.Kind);
        if (!below) Assert.DoesNotContain(plan.Candidates, c => c.Kind == RouteKind.Links);
    }

    private static Task<TripPlan> PlanAtLiftBoundary(bool shortcut, float seconds)
    {
        var goal = new Vector3(0, 0, 6);
        var maps = shortcut ? OpenDetour(goal) : new FakeMaps();
        var times = new TripTimeModel { LinkSeconds = new Dictionary<LinkKind, float> { [LinkKind.Lift] = seconds } };
        return TripPlanner.Plan(maps, Request(goal, mayMount: false), CancellationToken.None,
            [Lift(Vector3.Zero, goal)], new TripVariation(1) { Keep = RouteKind.Links }, times);
    }

    [Theory]
    [InlineData(0f, false)]
    [InlineData(0.125f, false)] // The detour saves too little for a shortcut.
    [InlineData(0.25f, true)] // The lift's 24.6 standard yalms cost more than even the original 24.5-yalm walk.
    [InlineData(10f, true)]
    public async Task ASlowRunOnlyExpandsTheLiftSearchAfterAShortcutWhenThePlanHasNoTimeLeft(float offset, bool shortcut)
    {
        var goal = new Vector3(0, 0, 24);
        var maps = offset == 0 ? new FakeMaps() : OpenDetour(goal, offset);
        maps.TimeLeft = TimeSpan.Zero;
        var lift = Lift(new(0, 0, 1), new(0, 0, 23));
        var times = new TripTimeModel { RunSpeed = 5, LinkSeconds = new Dictionary<LinkKind, float> { [LinkKind.Lift] = 4.1f } };
        var plan = await TripPlanner.Plan(maps, Request(goal, mayMount: false), CancellationToken.None, [lift], new TripVariation(1), times);
        var walkSeconds = shortcut ? 4.8f : (24 + 2 * offset) / times.RunSpeed;
        Assert.Contains(plan.Candidates, c => c.Kind == RouteKind.Ground && MathF.Abs(c.Seconds - walkSeconds) < 0.001f);
        if (shortcut) Assert.Contains(plan.Candidates, c => c is { Kind: RouteKind.Links, Dropped: false } && c.Seconds < walkSeconds);
        else Assert.Contains(plan.Candidates, c => c is { Kind: RouteKind.Links, Dropped: true });
    }

    [Theory]
    [InlineData(5f, false)]
    [InlineData(2f, true)]
    public async Task ASlowRunCanGoBeyondTheOriginalLimitOnlyForAFasterLiftAfterAShortcut(float runSpeed, bool faster)
    {
        // A 57-yalm lift is outside the original 24.5 + 30 yalms. Only the 12 s run needs it.
        // For the 4.8 s run it would fit 28.8 + 30 standard yalms, but only as an optional extra.
        var goal = new Vector3(0, 0, 24);
        var maps = OpenDetour(goal, offset: 0.25f);
        var times = new TripTimeModel { RunSpeed = runSpeed, LinkSeconds = new Dictionary<LinkKind, float> { [LinkKind.Lift] = 9.5f } };
        var plan = await TripPlanner.Plan(maps, Request(goal, mayMount: false), CancellationToken.None, [Lift(Vector3.Zero, goal)], new TripVariation(1), times);

        Assert.Contains(plan.Candidates, c => c.Kind == RouteKind.Ground && MathF.Abs(c.Seconds - 24 / runSpeed) < 0.001f);
        if (faster) Assert.Contains(plan.Candidates, c => c is { Kind: RouteKind.Links, Dropped: false, Seconds: 9.5f });
        else Assert.DoesNotContain(plan.Candidates, c => c.Kind == RouteKind.Links);
    }

    [Fact]
    public async Task AShorterRideDoesNotHideAFasterLiftFollowedBySprint()
    {
        // Cutting a 41-yalm detour to 10 leaves a 249-yalm ride. The lift and the last 218 yalms
        // cost 290 on the map, just above the ride's limit, but Sprint and Jog beat the ride. Already mounted, and not to mount
        // again after the lift.
        var goal = new Vector3(0, 0, 249);
        var maps = OpenDetour(goal);
        maps.WalkAnswer = (a, b) => a == Vector3.Zero && b == goal
            ? Ready(new GroundPath(PathEnd.Complete, [a, new(15.5f, 0, 0), new(15.5f, 0, 10), new(0, 0, 10), b]))
            : Ready(Straight(a, b));
        var times = new TripTimeModel { RideSpeed = 6f, SprintSpeed = 9f, SprintSeconds = 20f };
        var lift = Lift(Vector3.Zero, new(0, 0, 31));
        var plan = await TripPlanner.Plan(maps, Request(goal, mayMount: false) with { Mounted = true }, CancellationToken.None, [lift], TripVariation.ExactMode, times);

        var found = Assert.Single(plan.Candidates, c => c.Kind == RouteKind.Links);
        Assert.Equal(37.28f, found.Seconds, 2);
        Assert.True(found.Score < plan.Score);
        // The ride needs no stop and keeps the mount, which counts for two of the 4.2 seconds it is slower: it is taken.
        Assert.Equal(RouteKind.Ground, plan.Kind);
        Assert.Equal(41.5f, plan.Seconds, 2);
    }

    [Fact]
    public void WithNoTimeLeftALinksWayOnlyNearlyAsQuickIsNotSearchedAndTheWalkIsTaken()
    {
        var maps = River();
        maps.TimeLeft = TimeSpan.Zero;
        var plan = PlanWith(maps, Request(RiverGoal, mayMount: false), new TripVariation(1), Ferry);
        Assert.Null(plan.Failure);
        Assert.Equal(RouteKind.Ground, plan.Kind);
        Assert.Single(maps.Walks);
        Assert.Contains(plan.Candidates, c => c.Kind == RouteKind.Links && c.Dropped);
        Assert.Contains("links: dropped", RouteChoice.Line(plan));
    }

    /// <summary>
    /// A lift that beats the walk is searched for whatever the time left, as before route choice: on the first trip in a zone with
    /// cosmoliners or a town's aethernet the plan's time may be nearly gone, and the character would walk the long way.
    /// </summary>
    [Theory]
    [InlineData(0.0)]
    [InlineData(0.5)]
    public void ALinksWayThatBeatsTheWalkIsFoundEvenWithNoPlanTimeLeft(double secondsLeft)
    {
        var maps = TwoFloors(600);
        maps.TimeLeft = TimeSpan.FromSeconds(secondsLeft);
        var plan = PlanWith(maps, Request(new Vector3(20, 90, 0), mayMount: false), new TripVariation(1), CloseLift);
        Assert.Null(plan.Failure);
        Assert.Equal(RouteKind.Links, plan.Kind);
        Assert.Contains(plan.Candidates, c => c is { Kind: RouteKind.Links, Dropped: false });
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.5)]
    [InlineData(30.0)]
    public void InExactModeNoLinkSearchIsDroppedSoTheChoiceDoesntDependOnTheTimeLeft(double secondsLeft)
    {
        var r = Request(RiverGoal, mayMount: false);
        var unhurried = PlanWith(River(), r, TripVariation.ExactMode, Ferry);
        var maps = River();
        maps.TimeLeft = TimeSpan.FromSeconds(secondsLeft);
        var hurried = PlanWith(maps, r, TripVariation.ExactMode, Ferry);
        Assert.DoesNotContain(hurried.Candidates, c => c.Dropped);
        Assert.Single(hurried.Candidates, c => c.Kind == RouteKind.Links);
        Assert.Equal(unhurried.Kind, hurried.Kind);
        Assert.Equal(unhurried.Legs.SelectMany(l => l.Points), hurried.Legs.SelectMany(l => l.Points));
    }

    [Fact]
    public async Task AnExtraCandidateStillSearchingWhenTheTimeRunsOutIsDroppedNotWaitedFor()
    {
        var maps = River();
        maps.TimeLeft = TimeSpan.FromSeconds(1.2);
        // The walk works; the link search's walks are never answered.
        maps.AnswerOnly = 1;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var plan = await TripPlanner.Plan(maps, Request(RiverGoal, mayMount: false), CancellationToken.None, new[] { Ferry }, new TripVariation(1))
            .WaitAsync(TimeSpan.FromSeconds(10));
        Assert.InRange(clock.Elapsed.TotalSeconds, 1.0, 5.0);
        Assert.Equal(RouteKind.Ground, plan.Kind);
        Assert.Contains(plan.Candidates, c => c.Kind == RouteKind.Links && c.Dropped);
    }

    [Fact]
    public async Task AnExtraCandidateGetsAFewSecondsAtMostWhateverTimeIsLeft()
    {
        var maps = River();
        maps.TimeLeft = TimeSpan.FromSeconds(30);
        maps.AnswerOnly = 1;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var plan = await TripPlanner.Plan(maps, Request(RiverGoal, mayMount: false), CancellationToken.None, new[] { Ferry }, new TripVariation(1))
            .WaitAsync(TimeSpan.FromSeconds(20));
        Assert.InRange(clock.Elapsed.TotalSeconds, TripPlanner.ExtraMost.TotalSeconds - 0.2, TripPlanner.ExtraMost.TotalSeconds + 2.5);
        Assert.Contains(plan.Candidates, c => c.Kind == RouteKind.Links && c.Dropped);
    }

    [Fact]
    public void AWayOverLinksNearlyAsQuickAsTheWalkIsACandidateButTheWalkIsTaken()
    {
        // Round the river on foot is 64 yalms (10.7 s); the ferry takes 12 s plus its two short walks (14.7 s): a little
        // slower, inside the leeway, so it is a candidate; the walk has no stop and is taken.
        var r = Request(RiverGoal, mayMount: false);
        var plan = PlanWith(River(), r, TripVariation.ExactMode, Ferry);
        Assert.Equal(RouteKind.Ground, plan.Kind);
        var links = Assert.Single(plan.Candidates, c => c.Kind == RouteKind.Links);
        Assert.False(links.Dropped);
        Assert.True(links.Score > plan.Score && links.Score <= plan.Score + RouteChoice.Leeway(plan.Score), $"{plan.Score} against {links.Score}");
        Assert.DoesNotContain(Enumerable.Range(0, 200), seed => PlanWith(River(), r, new TripVariation(seed), Ferry).Kind == RouteKind.Links);
    }

    /// <summary>
    /// A short walk in a town full of shards: no way over a shard can come inside the walk's leeway (a shard alone costs
    /// 10 s), so the extra search stops at once instead of asking the ground for walks to every shard and on from each.
    /// </summary>
    [Fact]
    public void AShortWalkInATownWithShardsAsksTheGroundForAlmostNothingMore()
    {
        var goal = new Vector3(0, 0, 35);
        var shards = new List<NavLink>();
        for (var i = 0; i < 8; i++)
        {
            var angle = i * MathF.Tau / 8;
            var at = new Vector3(MathF.Cos(angle) * 20, 0, MathF.Sin(angle) * 20);
            for (var j = 0; j < 8; j++)
                if (j != i)
                    shards.Add(new NavLink((uint)(100 + i * 8 + j), 128, LinkTableKind.Shard, new LinkHolder(LinkTrigger.Npc, 1003597), at,
                        new Vector3(MathF.Cos(j * MathF.Tau / 8) * 300, 0, MathF.Sin(j * MathF.Tau / 8) * 300), (uint)(j + 1), 0, 0, 0,
                        Array.Empty<uint>(), false, 0, false, 0, ""));
        }
        var maps = new FakeMaps();
        var plan = Plan(maps, Request(goal, mayMount: false), shards.ToArray());
        Assert.Equal(RouteKind.Ground, plan.Kind);
        Assert.Single(maps.Walks);
    }

    [Fact]
    public void WhenTheOnlyWayIsOverLinksItIsSearchedWhateverTheTimeLeft()
    {
        var maps = TwoFloors(0);
        maps.TimeLeft = TimeSpan.Zero;
        var plan = Plan(maps, Request(new Vector3(20, 90, 0)), CloseLift);
        Assert.Equal(RouteKind.Links, plan.Kind);
    }

    [Fact]
    public void AFailedFlightSearchNeverFailsATripThatCanBeWalked()
    {
        var maps = new FakeMaps { FlyAnswer = (_, _) => AirPath.None(AirReason.SearchLimit) };
        var plan = Plan(maps, Request(new Vector3(0, 0, 300), mayFly: true));
        Assert.Null(plan.Failure);
        Assert.Equal(RouteKind.Ground, plan.Kind);
        Assert.Contains("air", plan.Note);
    }

    [Fact]
    public void EachRiskIsANamedPenaltyInTheScore()
    {
        // Narrow passages (as the map measures them: 0.2 yalms between the map's edges is 1.2 between the real walls, under
        // 1.5) and no room to take off forward.
        var narrow = Plan(new FakeMaps { WidthAnswer = (_, _) => new SideRoom(0.1f, 0.1f) }, Request(new Vector3(0, 0, 30), mayMount: false));
        Assert.Equal(30 / RouteRisk.NarrowStretch * RouteRisk.NarrowSeconds, narrow.Risk.Narrow, 3);
        Assert.Equal(narrow.Seconds + narrow.Risk.Narrow, narrow.Score, 3);
        // Only the narrow part counts: the first 12 yalms of 32 between walls 1.2 apart, the rest 2 yalms wide.
        var partly = Plan(new FakeMaps { WidthAnswer = (a, b) => (a.Z + b.Z) / 2 < 12 ? new SideRoom(0.1f, 0.1f) : new SideRoom(0.5f, 0.5f) },
            Request(new Vector3(0, 0, 32), mayMount: false));
        Assert.Equal(12 / RouteRisk.NarrowStretch * RouteRisk.NarrowSeconds, partly.Risk.Narrow, 3);
        var boxedIn = Plan(new FakeMaps { TakeOffRoom = (_, _) => false }, Request(new Vector3(0, 0, 300), mayFly: true));
        Assert.Equal(RouteRisk.TakeOffSeconds, boxedIn.Risk.TakeOff);
        // Unknown answers cost nothing.
        var plain = Plan(new FakeMaps(), Request(new Vector3(0, 0, 30), mayMount: false));
        Assert.Equal(0f, plain.Risk.Seconds);
        Assert.Equal("none", plain.Risk.ToString());
        // A ride stays mounted to the end; a flight from the ground too.
        Assert.Equal(-RouteRisk.StaysMountedSeconds, Plan(new FakeMaps(), Request(new Vector3(0, 0, 120))).Risk.Mounted);
        Assert.Equal(-RouteRisk.StaysMountedSeconds, boxedIn.Risk.Mounted);
        // A known stuck spot: its routing cost beyond the length, at running speed.
        var stuck = new GroundPath(PathEnd.Complete, new[] { Vector3.Zero, new Vector3(0, 0, 30) }, polygons: 2) { RoutingCost = 30 + 18 };
        var past = Plan(new FakeMaps { WalkAnswer = (_, _) => Ready(stuck) }, Request(new Vector3(0, 0, 30), mayMount: false));
        Assert.Equal(18 / NavFilter.RunSpeed, past.Risk.Stuck, 3);
    }

    [Fact]
    public void AJumpsCostToTheSearchIsItsRiskNotAStuckSpot()
    {
        var maps = new FakeMaps
        {
            WalkAnswer = (a, b) => Ready(new GroundPath(PathEnd.Complete, new[] { a, new Vector3(0, 2, 10), new Vector3(0, 0, 13), b }, polygons: 9,
                links: [new(1, 7u, LinkKind.Jump)])),
        };
        var plan = Plan(maps, Request(new Vector3(0, 0, 30), mayMount: false));
        Assert.Equal(RouteRisk.JumpSeconds, plan.Risk.Jumps, 3);
        Assert.Equal(0f, plan.Risk.Stuck, 3);
        Assert.Equal(MathF.Max(plan.Legs[1].Length / 6f, TripTimeModel.StartingJumpSeconds), plan.Legs[1].Seconds, 3);
    }

    [Fact]
    public void TheLogLineListsEveryCandidateItsScoreAndTheOneTaken()
    {
        var plan = Plan(TwoFloors(20), Request(new Vector3(20, 90, 0), mayMount: false), CloseLift);
        var line = RouteChoice.Line(plan);
        Assert.StartsWith("candidates: ", line);
        Assert.Contains("ground ", line);
        Assert.Contains("score ", line);
        Assert.Contains("finished with 1 stops, ", line);
        var taken = line["candidates: ".Length..].Split("; ").Single(p => p.StartsWith("ground"));
        Assert.StartsWith("ground " + plan.Seconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " s", taken);
        Assert.EndsWith("<- taken", taken);
        Assert.Equal("", RouteChoice.Line(TripPlan.Fail("no")));
    }

    [Fact]
    public void APlanAskedWithoutAVariationIsExact()
    {
        var r = Request(new Vector3(20, 90, 0), mayMount: false);
        Assert.Equal(Describe(PlanWith(TwoFloors(20), r, TripVariation.ExactMode, CloseLift)), Describe(Plan(TwoFloors(20), r, CloseLift)));
    }

    [Fact]
    public async Task ABrokenMeasuredSpeedNeverMakesALegLastForever()
    {
        foreach (var broken in new[] { 0f, -3f, float.NaN, float.PositiveInfinity })
        {
            var times = new TripTimeModel { RideSpeed = broken, RunSpeed = broken, FlySpeed = broken, MountSeconds = broken };
            foreach (var r in new[] { Request(new Vector3(0, 0, 120)), Request(new Vector3(0, 0, 30)), Request(new Vector3(0, 0, 300), mayFly: true) })
            {
                var plan = await TripPlanner.Plan(new FakeMaps(), r, CancellationToken.None, times: times);
                Assert.True(float.IsFinite(plan.Seconds) && plan.Seconds > 0, $"{broken}: {plan.Seconds}");
                Assert.True(float.IsFinite(plan.Score));
                Assert.All(plan.Legs, l => Assert.True(float.IsFinite(l.Seconds)));
            }
        }
        // Not a number: the starting value; too slow: the floor.
        var missing = await TripPlanner.Plan(new FakeMaps(), Request(new Vector3(0, 0, 120)), CancellationToken.None,
            times: new TripTimeModel { RideSpeed = float.NaN });
        Assert.Equal(1.7f + 120f / 12f, missing.Seconds, 3);
        var slow = await TripPlanner.Plan(new FakeMaps(), Request(new Vector3(0, 0, 120)), CancellationToken.None,
            times: new TripTimeModel { RideSpeed = 0.01f });
        Assert.Equal(1.7f + 120f / TripTimeModel.SlowestSpeed, slow.Seconds, 3);
    }

    [Fact]
    public void AFlightWhoseStartMovesIsEstimatedAgain()
    {
        var plan = Plan(new FakeMaps(), Request(new Vector3(0, 0, 300), mayFly: true));
        var moved = plan.CheckFlightStart(new Vector3(0, 0, -60), (_, _) => false);
        Assert.Null(moved.Failure);
        Assert.Equal(moved.Legs[0].Length / 20f, moved.Legs[0].Seconds, 3);
        Assert.True(moved.Seconds > plan.Seconds + 2.5f, $"{plan.Seconds} -> {moved.Seconds}");
        Assert.Equal(moved.Seconds + moved.Risk.Seconds, moved.Score, 3);
        // The log's candidates line shows the way as it is now.
        Assert.Equal(moved.Seconds, moved.Candidates[moved.Chosen].Seconds, 3);
    }

    [Fact]
    public void AFailedPlanTakesNoTime()
    {
        var maps = new FakeMaps { WalkAnswer = (_, _) => new NavAnswer<GroundPath?>(NavStatus.NotReady, null) };
        Assert.Equal(0f, Plan(maps, Request(new Vector3(0, 0, 100))).Seconds);
    }

    // The map's answer (no way to the goal, asked again from a few yalms away it says the same) makes Travel give up or start
    // over from the zone's aetheryte instead of unsticking. Only a goal-side answer on a trip's first plan is one: standing off
    // the map is fixed by a step aside, and a re-plan after getting stuck is part of the unsticking.

    [Fact]
    public void Standing_off_the_map_is_no_map_answer_a_step_aside_can_fix_it()
    {
        var maps = new FakeMaps { WalkAnswer = (_, _) => Ready(new GroundPath(PathEnd.StartOffMesh)) };

        var plan = Plan(maps, Request(new Vector3(0, 0, 100)));

        Assert.Contains("where you stand", plan.Failure);
        Assert.False(plan.MapAnswer);
    }

    [Fact]
    public void A_goal_with_no_ground_near_it_and_a_way_that_ends_short_are_map_answers()
    {
        var offMap = Plan(new FakeMaps { Flight = NavStatus.NoFlightMap, WalkAnswer = (_, _) => Ready(new GroundPath(PathEnd.GoalOffMesh)) },
            Request(new Vector3(0, 0, 100)));
        var goal = new Vector3(0, 0, 100);
        var short_ = Plan(new FakeMaps { Flight = NavStatus.NoFlightMap, WalkAnswer = (a, _) => Ready(new GroundPath(PathEnd.Unreachable, [a, new Vector3(0, 0, 80)])) },
            Request(goal));

        Assert.True(offMap.MapAnswer, offMap.Failure);
        Assert.False(offMap.StartBlocked);
        Assert.Contains("short of it", short_.Failure);
        Assert.True(short_.MapAnswer);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Only_a_goal_with_no_ground_near_it_is_said_to_be_off_the_ground(bool mayFly)
    {
        // The flight, where the trip may fly, finds no ground to come down on either.
        TripPlan To(GroundPath walk) => Plan(new FakeMaps { WalkAnswer = (_, _) => Ready(walk), AirNearAnswer = _ => new Vector3(0, 2, 90) },
            Request(new Vector3(0, 0, 100), mayFly: mayFly, mounted: mayFly));

        var off = To(new GroundPath(PathEnd.GoalOffMesh));
        Assert.True(off.MapAnswer, off.Failure);
        Assert.True(off.GoalOffGround);
        // Ground of its own that nothing joins to the way (an island, a ledge): a start somewhere else may still get there.
        var island = To(new GroundPath(PathEnd.Unreachable, [Vector3.Zero, new Vector3(0, 0, 80)]));
        Assert.True(island.MapAnswer, island.Failure);
        Assert.False(island.GoalOffGround);
    }

    [Fact]
    public void A_way_ending_right_over_a_goal_on_a_floor_under_the_ground_gets_there_with_the_callers_height_allowance()
    {
        // Rubbish for Refuse (zone 180, the marker at Iron Lake): the marker's floor is a sheet under the ground (44.5), the way
        // stays on the ground and ends right over it (48.3). Within the usual height it ends short; a quest spot's walk is allowed
        // the height its arrival allows (Travel's spot rule, 10 yalms), and gets there.
        var goal = new Vector3(0, 44.5f, 100);
        var maps = new FakeMaps
        {
            Flight = NavStatus.NoFlightMap,
            WalkAnswer = (a, _) => Ready(new GroundPath(PathEnd.Unreachable, [a, new Vector3(0, 48.3f, 99.8f)])),
        };

        var usual = Plan(maps, Request(goal, range: 9f) with { From = new Vector3(0, 48.3f, 0) });
        var allowed = Plan(maps, Request(goal, range: 9f) with { From = new Vector3(0, 48.3f, 0), Rise = TravelLeg.SpotRise });

        // Right over the goal across, the way is out by height: the text says so, not "0 yalms short".
        Assert.Contains("on foot the map's way ends 4 yalms above it", usual.Failure);
        Assert.Null(allowed.Failure);
    }

    [Fact]
    public void A_flight_landing_over_a_goal_on_a_floor_under_the_ground_gets_there_with_the_callers_height_allowance()
    {
        // The report's own case: flying in, the flight lands on the ground over the goal (48.3, the goal's floor a sheet at 44.5 under
        // it), and the walk from there never leaves the ground: "the flight lands 4 yalms from it, and from there on foot the map's way
        // ends 0 yalms short of it" (now "4 yalms above it"). With a quest spot's height allowance the landing gets there.
        var goal = new Vector3(0, 44.5f, 100);
        var maps = new FakeMaps
        {
            AirNearAnswer = p => p with { Y = MathF.Max(p.Y, 50f) },
            GroundUnderAnswer = _ => 48.3f,
            WalkAnswer = (a, _) => Ready(new GroundPath(PathEnd.Unreachable, [a, new Vector3(0, 48.3f, 100)])),
        };
        var flying = new TripRequest(new Vector3(0, 60f, 0), goal, 9f, MayFly: true, MayMount: true, Mounted: true, Flying: true, Diving: false);

        var usual = Plan(maps, flying);
        var allowed = Plan(maps, flying with { Rise = TravelLeg.SpotRise });

        Assert.Contains("from there on foot the map's way ends 4 yalms above it", usual.Failure);
        Assert.Null(allowed.Failure);
        Assert.Equal(LegKind.Fly, allowed.Legs[0].Kind);
    }

    [Theory]
    [InlineData(72, 2, true)]
    [InlineData(72, 70, true)]
    [InlineData(6, 2, false)]
    public async Task A_long_island_allows_rescue_even_at_the_shore_but_a_prop_keeps_recovery(int width, int x, bool rescue)
    {
        // Moonshade Isle has only 244 polygons. At its shore the partial path is just one yalm.
        var scene = new ZoneScene.Builder().Floor(0, 0, width, 8, 0).Floor(200, 0, 220, 8, 0).Build();
        using var ground = new GroundMap(GroundSettings.Game);
        var builder = new GroundTileBuilder(GroundSettings.Game);
        foreach (var tile in GroundTileBuilder.TilesToBuild(scene, GroundSettings.Game)) ground.Add(builder.Build(scene, tile));
        var start = new Vector3(x, 0, 4);
        Assert.True(ground.SmallIsland(start));
        var maps = new LoadedTripMaps(ground, null, ZoneFixes.Empty);
        var plan = await TripPlanner.Plan(maps, Request(new Vector3(210, 0, 4)) with { From = start }, CancellationToken.None);

        Assert.Contains("short of it", plan.Failure);
        Assert.Equal(rescue, plan.MapAnswer);
        Assert.Equal(!rescue, plan.StartBlocked);
    }

    [Fact]
    public void Standing_on_a_small_island_of_its_own_is_no_map_answer_even_when_the_way_ends_short()
    {
        // A crate, a prop or a doorway sliver under the character: the way never leaves it and ends short of the goal, far from
        // any edge the walk-off rule looks at. A step aside fixes it, as for standing off the map.
        var start = Vector3.Zero;
        var maps = new FakeMaps
        {
            Flight = NavStatus.NoFlightMap,
            WalkAnswer = (a, _) => Ready(new GroundPath(PathEnd.Unreachable, [a, new Vector3(0.5f, 0, 0.5f)])),
            SmallIslandAnswer = p => Vector3.Distance(p, start) < 1f,
        };

        var plan = Plan(maps, Request(new Vector3(0, 0, 100)));

        Assert.Contains("short of it", plan.Failure);
        Assert.False(plan.MapAnswer);
        Assert.True(plan.StartBlocked);
    }

    [Fact]
    public void An_unanswered_start_island_check_does_not_make_an_incomplete_way_a_map_answer()
    {
        var maps = new FakeMaps
        {
            Flight = NavStatus.NoFlightMap,
            WalkAnswer = (from, _) => Ready(new GroundPath(PathEnd.Unreachable, [from, from + Vector3.UnitZ])),
            SmallIslandAnswer = _ => null,
        };

        var plan = Plan(maps, Request(new Vector3(0, 0, 100)));

        Assert.Contains("short of it", plan.Failure);
        Assert.False(plan.MapAnswer);
        Assert.True(plan.StartBlocked);
    }

    [Fact]
    public void On_a_roof_beside_the_goal_with_no_way_down_is_no_map_answer()
    {
        var maps = StreetBesideARoof(roofHeight: 4f);

        var plan = Plan(maps, FromTheRoof() with { From = new Vector3(0, 4, 303) });

        Assert.Contains("no way down", plan.Failure);
        Assert.False(plan.MapAnswer);
    }

    private static readonly Vector3 LakeBed = new(0, -57f, 300);

    /// <summary>A gathering point on a lake bed the map can walk on: the way from the shore ends on the lake's surface beside it.</summary>
    private static FakeMaps OverALake() => new()
    {
        AirNearAnswer = _ => null,
        WalkAnswer = (from, to) => from.Y > -10
            ? Ready(new GroundPath(PathEnd.Unreachable, [from, new Vector3(4, 0, 300)], polygons: 40))
            : Ready(new GroundPath(PathEnd.Unreachable, [from, from + new Vector3(0.5f, 0, 0)], polygons: 40)),
    };

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // planned again after the game said the edge is shut
    public void A_way_that_ends_on_an_edge_over_the_goal_is_a_map_answer_and_does_not_blame_the_character(bool walkOff)
    {
        // Yak T'el and the Ruby Sea (reports of 18 and 23 December 2026): the character stood 1,100 yalms away and was said to be on a
        // roof; taken for a blocked start, every spot cost the whole unsticking and a teleport.
        var plan = Plan(OverALake(), Request(LakeBed, mayFly: true, range: 1.8f) with { VariedEnd = true, EndRange = 2.8f, WalkOff = walkOff });

        Assert.DoesNotContain("the character", plan.Failure);
        Assert.Contains("the way ends on a roof or ledge 4 yalms beside it", plan.Failure);
        Assert.True(plan.MapAnswer);
        Assert.False(plan.StartBlocked);
    }

    [Theory]
    [InlineData(2.6f, true, false, true)]
    [InlineData(6.5f, true, false, false)] // further than a dive is led on without the map
    [InlineData(2.6f, false, false, false)] // the caller wants the spot itself
    [InlineData(2.6f, true, true, false)]
    public void A_dive_ends_over_a_goal_only_near_enough_and_for_a_caller_that_lets_it(float over, bool varied, bool precise, bool succeeds)
    {
        var free = LakeBed + new Vector3(0, over, 0);
        var maps = new FakeMaps
        {
            AirNearAnswer = _ => free,
            WalkAnswer = (from, to) => Ready(new GroundPath(from.Y < -10 ? PathEnd.StartOffMesh : PathEnd.GoalOffMesh)),
            FlyAnswer = (a, b) => new AirPath(AirEnd.Complete, AirReason.None,
                [new AirPoint(a, AirMedium.Air), new AirPoint(b with { Y = 0 }, AirMedium.Air), new AirPoint(b, AirMedium.Water)], Vector3.Distance(a, b), 1),
        };
        var plan = Plan(maps, Request(LakeBed, mayFly: true, range: 1.8f) with { VariedEnd = varied, PreciseEnd = precise, EndRange = 2.8f });

        Assert.Equal(succeeds, plan.Failure == null);
        if (!succeeds) return;
        // The trip is over half a yalm short of its last point: aimed that much lower, it stops at the free water and not above it,
        // where the gathering point would be out of reach.
        var last = Assert.Single(plan.Legs).Points[^1];
        Assert.Equal(over, last.Y - LakeBed.Y + Trip.EndArrive, 3);
    }

    [Theory]
    [InlineData(0, 3.0f)]
    [InlineData(0, 3.6f)] // the furthest of the replayed points in Yak T'el
    [InlineData(0, 5.9f)] // a steep bed
    [InlineData(3f, 3f)]
    public void A_dive_whose_free_water_ends_too_high_is_led_on_into_the_callers_range(float aside, float over)
    {
        var free = LakeBed + new Vector3(aside, over, 0);
        var maps = new FakeMaps
        {
            AirNearAnswer = _ => null,
            WaterNearAnswer = _ => free,
            WalkAnswer = (from, to) => Ready(new GroundPath(from.Y < -10 ? PathEnd.StartOffMesh : PathEnd.GoalOffMesh)),
            FlyAnswer = (a, b) => new AirPath(AirEnd.Complete, AirReason.None,
                [new AirPoint(a, AirMedium.Air), new AirPoint(b with { Y = 0 }, AirMedium.Air), new AirPoint(b, AirMedium.Water)], Vector3.Distance(a, b), 1),
        };
        var plan = Plan(maps, Request(LakeBed, mayFly: true, range: 1.8f) with { VariedEnd = true, EndRange = 2.8f });

        Assert.Null(plan.Failure);
        var points = Assert.Single(plan.Legs).Points;
        Assert.Contains(free, points);
        // The trip stops half a yalm short of its last point: well inside the 2.8 yalms, and still clear of the bed.
        Assert.InRange(Vector3.Distance(points[^1], LakeBed) + Trip.EndArrive, 2f, 2.4f);
        Assert.True(points[^1].Y > LakeBed.Y);
    }

    /// <summary>A goal with free water four yalms over it and nothing nearer; the ground map walks right to it.</summary>
    private static FakeMaps WaterOverAWalk(bool goalInWater) => new()
    {
        AirNearAnswer = _ => null,
        WaterNearAnswer = _ => LakeBed + new Vector3(0, 4, 0),
        DiveSurfaceAnswer = p => goalInWater ? p with { Y = 0 } : null,
        FlyAnswer = (a, b) => new AirPath(AirEnd.Complete, AirReason.None,
            [new AirPoint(a, AirMedium.Air), new AirPoint(b with { Y = 0 }, AirMedium.Air), new AirPoint(b, AirMedium.Water)], Vector3.Distance(a, b), 1),
    };

    [Theory]
    [InlineData(true, false, LegKind.Fly)]
    [InlineData(false, false, LegKind.Walk)] // a cave beside a lake: rock between the water and the goal
    [InlineData(true, true, LegKind.Fly)]
    [InlineData(false, true, LegKind.Walk)] // the same from the air: down here, and on foot
    public void A_walk_beats_a_dive_led_on_unless_the_goal_itself_lies_in_the_water(bool goalInWater, bool inTheAir, LegKind kind)
    {
        var request = Request(LakeBed, mayFly: true, range: 1.8f) with { VariedEnd = true, EndRange = 2.8f };
        if (inTheAir) request = request with { From = new(0, 20, 0), Mounted = true, Flying = true };
        var plan = Plan(WaterOverAWalk(goalInWater), request);

        Assert.Null(plan.Failure);
        Assert.Equal(kind, plan.Legs[^1].Kind);
    }

    [Fact]
    public void From_the_air_a_dive_led_on_is_taken_where_no_landing_here_walks_there()
    {
        var maps = WaterOverAWalk(goalInWater: false);
        maps.WalkAnswer = (_, _) => Ready(new GroundPath(PathEnd.GoalOffMesh));
        var plan = Plan(maps, Request(LakeBed, mayFly: true, mounted: true, range: 1.8f)
            with { VariedEnd = true, EndRange = 2.8f, From = new(0, 20, 0), Flying = true });

        Assert.Null(plan.Failure);
        Assert.False(Assert.Single(plan.Legs).Land);
    }

    [Fact]
    public void A_landing_on_the_bed_through_a_lakes_surface_is_none_the_dive_is_taken()
    {
        var maps = new FakeMaps
        {
            AirNearAnswer = _ => LakeBed + new Vector3(0, 11.5f, 0),
            WaterNearAnswer = _ => LakeBed + new Vector3(0, 1.5f, 0),
            DiveSurfaceAnswer = p => p with { Y = LakeBed.Y + 10 },
            GroundUnderAnswer = _ => LakeBed.Y,
            WalkAnswer = (from, to) => from.Y > -10 ? Ready(new GroundPath(PathEnd.GoalOffMesh)) : Ready(Straight(from, to)),
            FlyAnswer = (a, b) => new AirPath(AirEnd.Complete, AirReason.None,
                [new AirPoint(a, AirMedium.Air), new AirPoint(b, b.Y > LakeBed.Y + 10 ? AirMedium.Air : AirMedium.Water)], Vector3.Distance(a, b), 1),
        };
        var plan = Plan(maps, Request(LakeBed, mayFly: true, range: 1.8f) with { VariedEnd = true, EndRange = 2.8f });

        Assert.Null(plan.Failure);
        var leg = Assert.Single(plan.Legs);
        Assert.False(leg.Land);
        Assert.InRange(Vector3.Distance(leg.Points[^1], LakeBed), 0, 1.8f);
    }

    [Fact]
    public void A_dive_under_a_goal_on_a_dock_is_not_there()
    {
        var maps = new FakeMaps
        {
            AirNearAnswer = _ => LakeBed - new Vector3(0, 2.5f, 0),
            WalkAnswer = (from, to) => Ready(new GroundPath(from.Y < -10 ? PathEnd.StartOffMesh : PathEnd.GoalOffMesh)),
            FlyAnswer = (a, b) => new AirPath(AirEnd.Complete, AirReason.None,
                [new AirPoint(a, AirMedium.Water), new AirPoint(b, AirMedium.Water)], Vector3.Distance(a, b), 1),
        };

        Assert.NotNull(Plan(maps, Request(LakeBed, mayFly: true, range: 1.8f) with { VariedEnd = true, EndRange = 2.8f }).Failure);
    }

    [Fact]
    public void A_flight_through_the_air_still_has_to_get_right_to_its_goal()
    {
        var maps = new FakeMaps
        {
            AirNearAnswer = _ => LakeBed + new Vector3(0, 2.6f, 0),
            GroundUnderAnswer = _ => null,
            WalkAnswer = (from, to) => Ready(new GroundPath(from.Y < -10 ? PathEnd.StartOffMesh : PathEnd.GoalOffMesh)),
        };

        Assert.NotNull(Plan(maps, Request(LakeBed, mayFly: true, range: 1.8f) with { VariedEnd = true, EndRange = 2.8f }).Failure);
    }

    [Fact]
    public void Only_a_trips_first_plan_ends_it_on_a_map_answer_a_re_plan_on_the_way_does_not()
    {
        var request = Request(new Vector3(0, 0, 100));
        var answer = TripPlan.Fail("No way there: the map has no ground near it.") with { MapAnswer = true };

        var first = new Trip(request, 1, openAhead: null);
        first.Planned(answer, 0);
        Assert.True(first.FailureMapAnswer);

        var later = new Trip(request, 1, openAhead: null);
        later.Planned(Plan(new FakeMaps(), request), 0);
        later.Planned(answer, 1);
        Assert.Equal(TripPhase.Failed, later.Phase);
        Assert.False(later.FailureMapAnswer);
    }
}

/// <summary>Flight paths for the fake maps.</summary>
internal static class AirPaths
{
    public static AirPath Straight(Vector3 a, Vector3 b)
        => new(AirEnd.Complete, AirReason.None, new[] { new AirPoint(a, AirMedium.Air), new AirPoint(b, AirMedium.Air) }, Vector3.Distance(a, b), 1);
}
