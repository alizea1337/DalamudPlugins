using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Nav.Air;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Nav.Maps;
using Provenance.Core.Logic.Nav.Move;
using Provenance.Core.Logic.Quests;
using Provenance.Core.Logic.Text;
using Provenance.Modules.Tribes.Logic;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// The navigator's frame by frame decisions: nothing is put into the game's input without a live trip; the player's own
/// input, another plugin, a zone change, a cutscene or a refusal end the trip with a reason that is kept until the next
/// trip; talking holds the trip; the idle timers start over only when the character really moved on our input.
/// </summary>
public class NavMoveDriverTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ChangingShardPermissionStartsAFreshTripToTheSameNpc(bool allowed)
    {
        var driver = new TripDriver();
        var original = Request(Vector3.Zero, 85 * Vector3.UnitZ) with { Links = new LinkRules(NoShards: !allowed) };
        driver.Go(original, Zone, 0);
        Assert.Equal(GoResult.Same, driver.Go(original, Zone, Frame).Result);
        var changed = original with { Links = new LinkRules(NoShards: allowed) };
        var (result, plan) = driver.Go(changed, Zone, 2 * Frame);

        Assert.Equal(GoResult.Started, result);
        Assert.Same(changed, plan);
        Assert.Equal(allowed, driver.Trip!.Request.Links.NoShards);
    }

    [Fact]
    public void AShortWalkDoesNotBlockAnotherAttemptWithShardsAllowed()
    {
        var world = new World { At = new Vector3(30, -8, 100) };
        var request = Request(world.At, new Vector3(22, -8, 100), 1f) with { Links = new LinkRules(NoShards: true) };
        var driver = new TripDriver(seed: 1);
        driver.Go(request, Zone, world.T);
        driver.Planned(Walk(world.At, new Vector3(26, -8, 100)), world.T);
        for (var i = 0; i < 150 && driver.Busy; i++) world.Step(driver);
        var retry = request with { From = world.At };
        Assert.Equal(GoResult.AsCloseAsItGets, driver.Go(retry, Zone, world.T).Result);
        Assert.Equal(GoResult.Started, driver.Go(retry with { Links = default }, Zone, world.T).Result);
    }

    [Fact]
    public void ATripThatMayTakeNoPaidLinkNeverCarriesOnAPlanThatMay()
    {
        var driver = new TripDriver();
        var own = Request(Vector3.Zero, 85 * Vector3.UnitZ);
        driver.Go(own, Zone, 0);
        var forPlugin = own with { Links = new LinkRules(NoPaid: true) };
        var (result, plan) = driver.Go(forPlugin, Zone, Frame);

        // The running plan may hold a ferry with a fare: the trip for another plugin plans afresh without it.
        Assert.Equal(GoResult.Started, result);
        Assert.Same(forPlugin, plan);
        Assert.True(driver.Trip!.Request.Links.NoPaid);
    }

    [Fact]
    public void AShortWalkWithoutPaidLinksDoesNotBlockAnotherAttemptThatMayTakeThem()
    {
        var world = new World { At = new Vector3(30, -8, 100) };
        var request = Request(world.At, new Vector3(22, -8, 100), 1f) with { Links = new LinkRules(NoPaid: true) };
        var driver = new TripDriver(seed: 1);
        driver.Go(request, Zone, world.T);
        driver.Planned(Walk(world.At, new Vector3(26, -8, 100)), world.T);
        for (var i = 0; i < 150 && driver.Busy; i++) world.Step(driver);
        var retry = request with { From = world.At };
        Assert.Equal(GoResult.AsCloseAsItGets, driver.Go(retry, Zone, world.T).Result);
        Assert.Equal(GoResult.Started, driver.Go(retry with { Links = default }, Zone, world.T).Result);
    }

    [Fact]
    public void SightingTheNpcDuringAnOrdinaryLandingPlansImmediately()
    {
        var hover = TripPlanner.Hover * Vector3.UnitY;
        var marker = Request(hover, Vector3.Zero) with
        {
            Floor = RouteFloor.Nearby, MayFly = true, MayMount = true, Flying = true, Mounted = true,
        };
        var driver = new TripDriver();
        driver.Go(marker, Zone, 0);
        driver.Planned(new TripPlan([new TripLeg(LegKind.Fly, [hover + Vector3.UnitZ, hover], Land: true)], false, "", null), 0);
        var flying = new TripSense(0, hover, 0, true, true, false, false);
        driver.Tick(new NavWorld(flying, Zone));
        driver.Tick(new NavWorld(flying with { Time = Frame }, Zone));
        Assert.Equal(TripPhase.Land, driver.Trip!.Phase);
        Assert.False(driver.HoldForTransfer(moved: false));
        Assert.True(driver.HoldForTransfer(moved: true));
        var npc = marker with { Floor = RouteFloor.Exact, To = 4 * Vector3.UnitX };
        Assert.Same(npc, driver.Go(npc, Zone, 2 * Frame, continuing: driver.ActiveRequest).Plan);
    }

    [Fact]
    public void AFirstSearchThatWaitedForTilesStillGivesAPlainTimeout()
    {
        var driver = new TripDriver();
        driver.Go(Request(Vector3.Zero, 30 * Vector3.UnitZ), Zone, 0);
        var window = RoutePlanWindow.ForTrip(driver.Trip!, 0);
        driver.Trip!.ReleaseQuery(1);
        driver.UpdateMapWait(ref window, "Still building the map.");
        driver.PlanningExpired(40, window);
        Assert.True(driver.Failure?.Retryable);
        Assert.Null(driver.Failure!.MapRequest);
        Assert.Equal("Working out the way there took too long.", driver.Failure.Text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlyATargetTravelSawMoveMakesAFirstSearchsTileWaitAMapFailure(bool targetMoved)
    {
        // A re-aim Travel sends for its own reasons (a walk-out spot, a new destination) is no pursuit.
        var driver = new TripDriver();
        driver.Go(Request(Vector3.Zero, 30 * Vector3.UnitZ), Zone, 0);
        var latest = Request(Vector3.Zero, 30 * Vector3.UnitZ + 4 * Vector3.UnitX);
        driver.Go(latest, Zone, 0.5, continuing: driver.ActiveRequest, targetMoved: targetMoved);
        var id = driver.ActiveRequest;
        var window = RoutePlanWindow.ForTrip(driver.Trip!, 0.5);
        driver.Trip!.ReleaseQuery(1);
        driver.UpdateMapWait(ref window, "Still building the map.");
        driver.PlanningExpired(40, window);
        Assert.True(driver.Failure?.Retryable);
        Assert.Equal(targetMoved ? id : null, driver.Failure!.MapRequest);
    }

    [Fact]
    public void AnOrdinaryReaimThatWaitedForTilesStillReportsTheMapWhenItsOldWalkEnds()
    {
        var world = new World();
        var end = 20 * Vector3.UnitZ;
        var driver = Walking(world, end);
        Assert.Equal(GoResult.Retargeted, driver.Go(Request(world.At, end + 10 * Vector3.UnitX), Zone, 0).Result);
        Assert.False(driver.Pathfinding);
        var window = RoutePlanWindow.ForTrip(driver.Trip!, 0);
        Assert.Equal(RoutePlanStep.Wait, driver.CheckPlanWindow(ref window, RouteCoverage.Unverified, 0, null, 0, out _));
        var id = driver.ActiveRequest;
        driver.PlanningExpired(40, window);
        world.T = 1;
        for (var i = 0; i < 200 && driver.Busy; i++) world.Step(driver);
        var failure = Assert.IsType<NavFailure>(Assert.IsType<NavEnd>(driver.TakeEnd()).Failure);
        Assert.True(failure.Retryable);
        Assert.Equal(id, failure.MapRequest);
    }

    private const double Frame = 1 / 30.0;
    private const uint Zone = 132;

    private sealed class World
    {
        public double T;
        public Vector3 At;
        public float Facing;
        public bool Injected;
        /// <summary>From this Z on something slanted slides the character along to the right, at a third of its speed.</summary>
        public float Slide = float.PositiveInfinity;
        public readonly List<DriverOrder> Orders = new();

        public NavWorld See(bool talking = false, bool casting = false, InputSeen input = InputSeen.None, bool cutscene = false, uint zone = Zone,
            NavFailure? refusal = null, bool loading = false, bool knockedOut = false)
            => new(new TripSense(T, At, Facing, false, false, false, false), zone, Talking: talking, Casting: casting, Input: input,
                Cutscene: cutscene, Refusal: refusal, InjectedLastFrame: Injected, Loading: loading, KnockedOut: knockedOut);

        public DriverOrder Step(TripDriver d, NavWorld? seen = null, bool moves = true)
        {
            var o = d.Tick(seen ?? See());
            Orders.Add(o);
            // The game moves the character when the hooks put input in.
            Injected = o.Hooks && o.Move;
            if (Injected && moves)
            {
                var step = Heading.Direction(o.Heading) * (6f * (float)Frame);
                At += At.Z >= Slide && step.Z > 0 ? Heading.Direction(Heading.Of(step) + MathF.PI / 4) * (step.Length() / 3) : step;
                Facing = o.Heading;
            }
            T += Frame;
            return o;
        }
    }

    private static TripRequest Request(Vector3 from, Vector3 to, float range = 1f)
        => new(from, to, range, MayFly: false, MayMount: false, Mounted: false, Flying: false, Diving: false);

    private static TripPlan Walk(Vector3 a, Vector3 b) => new(new[] { new TripLeg(LegKind.Walk, new[] { a, b }) }, false, "", null);

    [Fact]
    public void ATripFromWhereTheLastOneStoppedAtAnEdgeSeesThePushOffTheMapToo()
    {
        // The map's ground is 0.9 yalms wide, the ledge 2.5, and from 10 yalms on something slanted slides the character along to the right.
        const float edge = 1.25f;
        for (var seed = 1; seed <= 8; seed++)
        {
            var world = new World { Slide = 10 };
            var driver = new TripDriver(seed: seed, groundTo: (_, to) => MathF.Abs(to.X) <= 0.45f, solid: (from, way, _) => way.Y < 0 && MathF.Abs(from.X) <= edge);
            var goal = 60 * Vector3.UnitZ;
            for (var trips = 0; trips < 2; trips++)
            {
                driver.Go(Request(world.At, goal), Zone, world.T);
                driver.Planned(Walk(world.At, goal), world.T);
                while (driver.Busy)
                {
                    if (world.Step(driver).Plan != null) driver.Planned(Walk(world.At, goal), world.T);
                    Assert.True(world.At.X <= edge, $"seed {seed}, trip {trips}: over the edge at {world.At}");
                }
                Assert.True(driver.TakeEnd()?.Failure?.AtAnEdge, $"seed {seed}, trip {trips}: not stopped at the edge, at {world.At}");
                // It slid on a little beyond the map's border.
                world.At.X = 0.7f;
            }
        }
    }

    [Fact]
    public void AnEdgeStopCountsUntilATripEndsElsewhere()
    {
        // Set off from off the map's ground a trip isn't stopped for a push off it, unless the trip before stopped at an edge right there.
        var world = new World { Slide = 10 };
        var driver = new TripDriver(seed: 1, groundTo: (_, to) => MathF.Abs(to.X) <= 0.45f);
        bool? Run(Vector3 goal)
        {
            driver.Go(Request(world.At, goal), Zone, world.T);
            driver.Planned(Walk(world.At, goal), world.T);
            while (driver.Busy)
                if (world.Step(driver).Plan != null) driver.Planned(Walk(world.At, goal), world.T);
            return driver.TakeEnd()?.Failure?.AtAnEdge;
        }
        Assert.True(Run(60 * Vector3.UnitZ));
        var stopped = world.At = world.At with { X = 0.7f };
        // A trip that never left the place changes nothing.
        driver.Go(Request(world.At, 60 * Vector3.UnitZ), Zone, world.T);
        driver.Planned(new TripPlan([], false, "", "no way"), world.T);
        do world.Step(driver); while (driver.Busy);
        Assert.Equal(stopped, world.At);
        Assert.False(driver.TakeEnd()?.Failure?.AtAnEdge);
        Assert.True(Run(60 * Vector3.UnitZ));
        world.Slide = float.PositiveInfinity;
        Assert.Null(Run(Vector3.Zero));
        (world.At, world.Slide) = (stopped, 10);
        Assert.NotEqual(true, Run(60 * Vector3.UnitZ));
    }

    [Fact]
    public void FailedLaunchWalkKeepsTheOriginalRequestWhileAskingForGroundOnly()
    {
        var world = new World();
        var driver = new TripDriver();
        var request = Request(world.At, 200 * Vector3.UnitZ) with { MayMount = true, Mounted = true, MayFly = true };
        driver.Go(request, Zone, 0);
        var trip = driver.Trip!;
        driver.Planned(trip.LaunchApproach(request, _ => -6 * Vector3.UnitZ)!, 0);
        for (var i = 0; i < 220; i++)
        {
            var seen = world.See();
            var order = world.Step(driver, seen with { Character = seen.Character with { Mounted = true } }, moves: false);
            if (order.Move) Assert.True(Heading.Direction(order.Heading).Z < -0.99f);
            if (order.Plan == null) continue;
            Assert.False(order.Plan.MayFly);
            Assert.Equal(GoResult.Same, driver.Go(request, Zone, world.T).Result);
            return;
        }
        Assert.Fail("No ground plan was requested");
    }

    [Fact]
    public void MovingTargetsKeepTheFirstMapDeadlineAndOnlyTheLatestPlanCanSteer()
    {
        var driver = new TripDriver();
        var request = Request(Vector3.Zero, new Vector3(0, 0, 30));
        driver.Go(request, Zone, 10);
        var window = driver.Trip!.InitialPlanWindow;
        var old = driver.Trip.Request;
        foreach (var time in new[] { 15, 20, 25, 29 })
        {
            request = request with { From = Vector3.UnitZ, To = request.To + 4 * Vector3.UnitZ };
            Assert.Equal(GoResult.Retargeted, driver.Go(request, Zone, time, waitingForMap: true).Result);
            Assert.Equal(RoutePlanStep.Wait, driver.Trip.InitialPlanWindow.Decide(RouteCoverage.MissingTiles, time));
        }
        Assert.Equal(window, driver.Trip.InitialPlanWindow);
        Assert.Equal(RoutePlanStep.Plan, window.Decide(RouteCoverage.MissingTiles, 30));
        Assert.Equal(RoutePlanStep.MapExpired, window.Decide(RouteCoverage.Unverified, 30));
        Assert.Equal(RoutePlanStep.Plan, window.Decide(RouteCoverage.Covered, 11));
        Assert.False(driver.PlannedFor(old, Walk(old.From, old.To), window, 30, out _, inAir: false));
        Assert.Equal(TripPhase.Planning, driver.Trip.Phase);
        Assert.True(driver.PlannedFor(driver.Trip.Request, Walk(request.From, request.To), window, 31, out _, inAir: false));
        Assert.Equal(request.To, driver.Trip.WayEnd);
    }

    [Fact]
    public void ATripKeepsItsSeedForEveryPlanAndOnlyTheNextTripDrawsAnother()
    {
        var world = new World();
        var goal = 30 * Vector3.UnitZ;
        var driver = Walking(world, goal);
        var trip = driver.Trip!;
        var variation = trip.Variation;
        Assert.True(world.Step(driver).Move);

        // A new goal nearby: the same trip plans again with the same seed.
        var moved = driver.Go(Request(world.At, goal + 4 * Vector3.UnitX), Zone, world.T);
        Assert.Equal(GoResult.Retargeted, moved.Result);
        Assert.NotNull(moved.Plan);
        Assert.Same(trip, driver.Trip);
        Assert.Equal(variation, driver.Trip!.Variation);
        driver.Planned(Walk(world.At, goal + 4 * Vector3.UnitX), world.T);

        // The map changed under the way: planned again, still the same trip and seed.
        Assert.True(trip.MapChanged(world.T));
        Assert.Contains(Enumerable.Range(0, 5).Select(_ => world.Step(driver)), o => o.Plan != null);
        Assert.Same(trip, driver.Trip);
        Assert.Equal(variation, driver.Trip!.Variation);

        // The next trip draws afresh.
        Assert.Equal(GoResult.Started, driver.Go(Request(world.At, 300 * Vector3.UnitX), Zone, world.T).Result);
        Assert.NotEqual(variation.Seed, driver.Trip!.Variation.Seed);
    }

    [Fact]
    public void ExactModeAppliesFromTheNextTripAndIsKeptByTheTripItStarted()
    {
        var driver = new TripDriver(seed: 5);
        driver.Go(Request(Vector3.Zero, 30 * Vector3.UnitZ), Zone, 0);
        var varied = driver.Trip!;
        Assert.False(varied.Variation.Exact);

        driver.Exact = true;
        Assert.False(varied.Variation.Exact);
        driver.Go(Request(Vector3.Zero, 300 * Vector3.UnitX), Zone, 1);
        var exact = driver.Trip!;
        Assert.NotSame(varied, exact);
        Assert.True(exact.Variation.Exact);

        driver.Exact = false;
        driver.Go(Request(Vector3.Zero, 302 * Vector3.UnitX), Zone, 2);
        Assert.Same(exact, driver.Trip);
        Assert.True(driver.Trip!.Variation.Exact);
    }

    [Fact]
    public void AFarGoalDuringPlanningStartsWithItsOwnWaitAndQueryBudget()
    {
        var driver = new TripDriver();
        var first = Request(Vector3.Zero, 30 * Vector3.UnitZ);
        driver.Go(first, Zone, 0);
        var previous = driver.Trip!;
        var rail = first with { To = 90 * Vector3.UnitX, MapWaitSeconds = 4 };

        Assert.Equal(GoResult.Started, driver.Go(rail, Zone, 33).Result);
        Assert.NotSame(previous, driver.Trip);
        var window = driver.Trip!.InitialPlanWindow;
        Assert.Equal(RoutePlanStep.Wait, window.Decide(RouteCoverage.MissingTiles, 36));
        Assert.Equal(RoutePlanStep.Plan, window.Decide(RouteCoverage.MissingTiles, 37));
        Assert.Equal(TimeSpan.FromSeconds(31), window.Remaining(37));
        Assert.False(driver.PlannedFor(first, Walk(first.From, first.To), previous.InitialPlanWindow, 34, out _, inAir: false));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    public void ANearbyRequestCanShortenTheMapWaitWithoutRenewingThePlanBudget(int moved)
    {
        var driver = new TripDriver();
        var first = Request(Vector3.Zero, 30 * Vector3.UnitZ);
        driver.Go(first, Zone, 0);
        var trip = driver.Trip!;
        var nearby = first with { To = first.To + moved * Vector3.UnitX, MapWaitSeconds = 2 };
        driver.Go(nearby, Zone, 5, waitingForMap: true);
        driver.Go(nearby with { To = nearby.To + Vector3.UnitZ, MapWaitSeconds = 12 }, Zone, 6, waitingForMap: true);
        Assert.Same(trip, driver.Trip);
        Assert.Equal(RoutePlanStep.Wait, trip.InitialPlanWindow.Decide(RouteCoverage.MissingTiles, 6));
        Assert.Equal(RoutePlanStep.Plan, trip.InitialPlanWindow.Decide(RouteCoverage.MissingTiles, 7));
        Assert.Equal(TimeSpan.FromSeconds(28), trip.InitialPlanWindow.Remaining(7));
    }

    [Fact]
    public void RepeatedRetargetsDuringAWalkCannotRenewAPendingVerificationWait()
    {
        var world = new World();
        var goal = 30 * Vector3.UnitZ;
        var driver = Walking(world, goal);
        RoutePlanWindow? pending = null;
        foreach (var time in new[] { 10, 15, 20, 25 })
        {
            goal += 4 * Vector3.UnitX;
            Assert.Equal(GoResult.Retargeted, driver.Go(Request(world.At, goal), Zone, time).Result);
            var window = RoutePlanWindow.ForTrip(driver.Trip!, time, pending);
            Assert.Equal(RoutePlanStep.Wait, window.Decide(RouteCoverage.Unverified, time));
            pending = window;
        }
        Assert.Equal(RoutePlanStep.MapExpired, pending!.Value.Decide(RouteCoverage.Unverified, 30));
        Assert.Equal(TimeSpan.FromSeconds(15), pending.Value.Remaining(30));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(20)]
    public void SeeingTheExactTargetFiveYalmsAboveTheChosenFloorKeepsTheActiveWalk(float markerOffset)
    {
        var world = new World();
        var goal = 30 * Vector3.UnitZ;
        var driver = new TripDriver();
        var marker = Request(world.At, goal) with { Floor = RouteFloor.Nearby, FloorHint = goal + markerOffset * Vector3.UnitX };
        driver.Go(marker, Zone, 0);
        driver.Planned(Walk(world.At, goal), 0);
        var trip = driver.Trip!;
        Assert.True(world.Step(driver).Move);
        var exact = Request(world.At, goal + 5 * Vector3.UnitY);
        var next = driver.Go(exact, Zone, world.T);
        Assert.Equal(GoResult.Retargeted, next.Result);
        Assert.Same(trip, driver.Trip);
        Assert.Equal(exact, next.Plan);
        Assert.Equal(RouteFloor.Exact, trip.Request.Floor);
        Assert.Null(trip.Request.FloorHint);
        Assert.True(world.Step(driver).Move);
    }

    [Fact]
    public void ABackgroundRetargetCheckingTheMapKeepsSteeringWithoutAnnouncingAWait()
    {
        var world = new World();
        var goal = 30 * Vector3.UnitZ;
        var driver = Walking(world, goal);
        Assert.Equal(GoResult.Retargeted, driver.Go(Request(world.At, goal + 4 * Vector3.UnitX), Zone, 1).Result);
        var window = RoutePlanWindow.ForTrip(driver.Trip!, 1);
        Assert.Equal(RoutePlanStep.Wait, driver.CheckPlanWindow(ref window, RouteCoverage.Unverified, 1, null, 0, out var waiting));
        Assert.Null(waiting);
        Assert.True(world.Step(driver).Move);
    }

    [Fact]
    public void RepeatedRetargetsCanOutlastTheQueryWindowWhileTheWalkKeepsGoing()
    {
        var world = new World();
        var end = 300 * Vector3.UnitZ;
        var driver = Walking(world, end);
        var trip = driver.Trip!;
        RoutePlanWindow? pending = null;
        for (var second = 1; second <= 40; second++)
        {
            world.T = second;
            world.At = second * 5 * Vector3.UnitZ;
            var goal = end + second * 4 * Vector3.UnitX;
            Assert.Equal(GoResult.Retargeted, driver.Go(Request(world.At, goal), Zone, second).Result);
            var window = RoutePlanWindow.ForTrip(trip, second, pending);
            if (second == 36)
            {
                Assert.False(driver.PlannedFor(trip.Request, Walk(world.At, goal), window, second, out _, inAir: false));
                pending = null;
            }
            else
            {
                if (second == 37) Assert.Equal(NavTripMaps.Budget, window.Remaining(second));
                pending = window;
            }
            Assert.Same(trip, driver.Trip);
            Assert.True(world.Step(driver).Move);
            Assert.Equal(end, trip.WayEnd);
            Assert.Null(driver.Failure);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnExpiredRetargetKeepsWalkingThenRetriesForTheCurrentOwner(bool unverified)
    {
        var world = new World();
        var end = 300 * Vector3.UnitZ;
        var driver = Walking(world, end);
        driver.Go(Request(world.At, end + 4 * Vector3.UnitX), Zone, 1);
        var id = driver.ActiveRequest;
        var window = RoutePlanWindow.ForTrip(driver.Trip!, 1);
        Assert.Equal(RoutePlanStep.Wait, driver.CheckPlanWindow(ref window, RouteCoverage.Unverified, 1, null, 0, out _));
        var coverage = unverified ? RouteCoverage.Unverified : RouteCoverage.Covered;
        Assert.Equal(unverified ? RoutePlanStep.MapExpired : RoutePlanStep.TimedOut,
            driver.CheckPlanWindow(ref window, coverage, unverified ? 21 : 36, null, 0, out _));
        world.T = unverified ? 21 : 36;
        Assert.True(world.Step(driver).Move);
        Assert.Null(driver.Failure);
        world.At = end;
        world.Step(driver);
        var result = Assert.IsType<NavEnd>(driver.TakeEnd());
        Assert.False(result.Arrived);
        Assert.True(result.Failure?.MapExpiredFor(id));
        Assert.Null(driver.Short);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(false, true, true)]
    public void WaitingAtAnOldEntranceKeepsTheActualCauseOfTheSearchTimeout(bool missingTiles, bool waitBeforeSearch, bool workerWaited = false)
    {
        var world = new World();
        var end = 30 * Vector3.UnitZ;
        var driver = Walking(world, end);
        var trip = driver.Trip!;
        var lift = new NavLink(1, Zone, LinkTableKind.Teleporter, new LinkHolder(LinkTrigger.Object, 2),
            end, end + 50 * Vector3.UnitX, 1, 0, 0, 0, [], false, 0, false, 0, "");
        driver.Planned(new TripPlan([new TripLeg(LegKind.Walk, [world.At, end]), TripLeg.Taking(lift)], false, "", null), 1);
        // The target itself moved past the entrance (a pursuit).
        driver.Go(Request(world.At, end + 4 * Vector3.UnitX), Zone, 2, targetMoved: true);
        var id = driver.ActiveRequest;
        var window = RoutePlanWindow.ForTrip(trip, 2);
        var coverage = missingTiles ? RouteCoverage.MissingTiles : RouteCoverage.Covered;
        trip.QueueQuery();
        if (!waitBeforeSearch) StartSearch(2);
        world.T = 7;
        world.At = end;
        world.Step(driver);
        world.Step(driver);
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        if (waitBeforeSearch) StartSearch(8);
        if (workerWaited) driver.UpdateMapWait(ref window, "Still building the map.");
        driver.PlanningExpired(37, window);
        Assert.False(driver.Busy);
        Assert.True(driver.Failure?.Retryable);
        Assert.Equal(missingTiles || workerWaited ? id : null, driver.Failure!.MapRequest);

        void StartSearch(double now)
        {
            Assert.Equal(RoutePlanStep.Plan, driver.CheckPlanWindow(ref window, coverage, now, null, 50, out _));
            trip.ReleaseQuery(now);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARetryableRetargetFailureIsDeliveredWhenTheOldWalkEnds(bool needsTiles)
    {
        var world = new World();
        var end = 20 * Vector3.UnitZ;
        var driver = Walking(world, end);
        var goal = end + 10 * Vector3.UnitX;
        var trip = driver.Trip!;
        Assert.Equal(GoResult.Retargeted, driver.Go(Request(world.At, goal), Zone, 0).Result);
        var plan = TripPlan.Fail(needsTiles ? "Still building the map." : "The character left the ground.", retryable: true)
            with { NeedsTiles = needsTiles };
        Assert.True(driver.PlannedFor(trip.Request, plan, RoutePlanWindow.ForTrip(trip, 0), 1, out _, inAir: false));
        var id = driver.ActiveRequest;
        world.T = 1;
        for (var i = 0; i < 200 && driver.Busy; i++) world.Step(driver);
        var result = Assert.IsType<NavEnd>(driver.TakeEnd());
        Assert.False(result.Arrived);
        var failure = Assert.IsType<NavFailure>(result.Failure);
        Assert.True(failure.Retryable);
        Assert.Equal(needsTiles ? id : null, failure.MapRequest);
        Assert.Equal(plan.Failure, failure.Text);
        Assert.Null(driver.Short);
    }

    [Fact]
    public void AnAcceptedRetargetReportsOnlyItsOwnArrivalOrShortfall()
    {
        var goal = 20 * Vector3.UnitZ;
        foreach (var shortBy in new[] { 0f, 4f })
        {
            var world = new World();
            var driver = Walking(world, goal);
            var next = goal + 8 * Vector3.UnitX;
            Assert.Equal(GoResult.Retargeted, driver.Go(Request(world.At, next), Zone, 1).Result);
            var trip = driver.Trip!;
            var window = RoutePlanWindow.ForTrip(trip, 1);
            Assert.Equal(RoutePlanStep.Wait, driver.CheckPlanWindow(ref window, RouteCoverage.Unverified, 1, null, 0, out _));
            Assert.Equal(RoutePlanStep.Plan, driver.CheckPlanWindow(ref window, RouteCoverage.Covered, 2, null, 100, out _));
            var end = next - shortBy * Vector3.UnitX;
            Assert.True(driver.PlannedFor(trip.Request, Walk(world.At, end), window, 2, out _, inAir: false));
            world.T = 3;
            world.At = end;
            world.Step(driver);
            var result = Assert.IsType<NavEnd>(driver.TakeEnd());
            Assert.True(result.Arrived);
            Assert.Null(result.Failure);
            Assert.Equal(shortBy, result.ShortBy);
            if (shortBy > 0) Assert.Equal(next, driver.Short!.Goal);
            else Assert.Null(driver.Short);
        }
    }

    [Fact]
    public void AReleasedWalkThatAlreadyReachesTheLatestGoalCanFinishWithoutAnotherWorker()
    {
        var driver = new TripDriver();
        var target = 30 * Vector3.UnitZ;
        var first = Request(Vector3.Zero, target);
        driver.Go(first, Zone, 0);
        var trip = driver.Trip!;
        var owner = trip.ReleaseQuery(0);
        var latest = first with { To = target + 4 * Vector3.UnitX, Range = 5 };
        // A second update brings the moving target back into the original path's reach.
        Assert.Null(driver.Go(first with { To = target + 10 * Vector3.UnitX }, Zone, 1).Plan);
        Assert.Null(driver.Go(latest, Zone, 2).Plan);
        Assert.True(driver.PlannedFor(owner, Walk(Vector3.Zero, target), trip.InitialPlanWindow, 3, out var reaim, inAir: false));
        Assert.Null(reaim);
        Assert.Same(latest, trip.Request);
        Assert.Equal(0, trip.ShortBy);
        driver.Tick(new NavWorld(new TripSense { Time = 4, Position = target }, Zone));
        Assert.True(driver.TakeEnd()?.Arrived);
    }

    [Fact]
    public void AFailedQueryToTheEarlierGoalRetriesOnlyTheLatestGoalWithinTheOriginalWindow()
    {
        var driver = new TripDriver();
        var first = Request(Vector3.Zero, 30 * Vector3.UnitZ);
        driver.Go(first, Zone, 0);
        var trip = driver.Trip!;
        var owner = trip.ReleaseQuery(0);
        var latest = first with { To = first.To + 6 * Vector3.UnitX };
        Assert.Null(driver.Go(latest, Zone, 21).Plan);
        Assert.False(driver.PlannedFor(owner, TripPlan.Fail("No way to the old position."), trip.InitialPlanWindow, 30, out var next, inAir: false));
        Assert.Same(latest, next);
        Assert.Null(driver.Failure);
        Assert.Equal(TimeSpan.FromSeconds(5), trip.InitialPlanWindow.Remaining(30));
        var newOwner = trip.ReleaseQuery(30);
        var far = first with { To = 300 * Vector3.UnitX };
        Assert.Equal(GoResult.Started, driver.Go(far, Zone, 31).Result);
        Assert.False(driver.PlannedFor(newOwner, Walk(first.From, latest.To), trip.InitialPlanWindow, 32, out _, inAir: false));
        Assert.Same(far, driver.Trip!.Request);
    }

    [Fact]
    public void ALateRefreshOfARunningReplanUsesTheTimeRemainingBeforeItsDeadline()
    {
        var driver = Walking(new World(), 30 * Vector3.UnitZ);
        var window = RoutePlanWindow.ForTrip(driver.Trip!, 10);
        Assert.Equal(RoutePlanStep.Plan, window.Decide(RouteCoverage.Covered, 10));
        Assert.Equal(RoutePlanStep.Wait, window.Decide(RouteCoverage.Unverified, 34));
        Assert.Equal(RoutePlanStep.Wait, window.Decide(RouteCoverage.Unverified, 44));
        Assert.Equal(RoutePlanStep.MapExpired, window.Decide(RouteCoverage.Unverified, 45));
    }

    [Fact]
    public void AWorkerWhichFinishesAfterTheSharedDeadlineCannotStartSteering()
    {
        var driver = new TripDriver();
        var request = Request(Vector3.Zero, 30 * Vector3.UnitZ);
        driver.Go(request, Zone, 10);
        var window = driver.Trip!.InitialPlanWindow;
        Assert.True(window.QueryTime(30, retry: false) < window.QueryTime(30, retry: true));
        Assert.False(driver.PlannedFor(request, Walk(request.From, request.To), window, 45.1, out _, inAir: false));
        Assert.False(driver.Busy);
        Assert.True(driver.Failure?.Retryable);
    }

    [Fact]
    public void ReissuingAFlagKeepsItsResolvedFloorUntilTheMarkerMoves()
    {
        var driver = new TripDriver();
        var request = Request(Vector3.Zero, 30 * Vector3.UnitZ) with { Floor = RouteFloor.Flag };
        driver.Go(request, Zone, 0);
        var floor = request.To + 10 * Vector3.UnitY;
        driver.Trip!.UpdatePlanningRequest(request with { To = floor, FloorHint = request.To });
        driver.Planned(Walk(request.From, floor), 1);
        Assert.Equal(GoResult.Same, driver.Go(request, Zone, 2).Result);
        Assert.Equal(GoResult.Started, driver.Go(request with { To = request.To + 7 * Vector3.UnitX }, Zone, 3).Result);
        Assert.Equal(TripPhase.Planning, driver.Trip!.Phase);
    }

    [Fact]
    public void APlayerCanTakeOverWhileTheMountComesRoundOnItsFirstFlight()
    {
        var driver = new TripDriver(seed: 1);
        var goal = new Vector3(0, 0, -20);
        var request = Request(Vector3.Zero, goal) with { MayFly = true, Mounted = true, Flying = true };
        driver.Go(request, Zone, 0);
        driver.Planned(new TripPlan([new TripLeg(LegKind.Fly, [Vector3.Zero, goal])], false, "", null), 0);
        var character = new TripSense(0, Vector3.Zero, 0, Mounted: true, Flying: true, Diving: false, Busy: false);
        driver.Tick(new NavWorld(character, Zone));
        var turning = driver.Tick(new NavWorld(character with { Time = Frame }, Zone));
        Assert.True(turning.Move);
        Assert.True(turning.Hooks);
        Assert.False(turning.ResetIdle);

        var stop = driver.Tick(new NavWorld(character with { Time = 2 * Frame }, Zone, Input: InputSeen.Player));
        Assert.False(stop.Hooks);
        Assert.False(driver.Busy);
        Assert.True(driver.Failure?.ByPlayer);
    }

    [Theory]
    [InlineData(0)] // on the very first frame in the air
    [InlineData(1)] // while the mount is setting off
    public void APlayerCanTakeOverAsAFlightSetsOffFromItsJump(int framesFlown)
    {
        var driver = new TripDriver(seed: 1);
        var goal = new Vector3(0, 0, -20);
        driver.Go(Request(Vector3.Zero, goal) with { MayFly = true, Mounted = true }, Zone, 0);
        driver.Planned(new TripPlan([new TripLeg(LegKind.Fly, [Vector3.Zero, goal])], false, "", null), 0);
        // Facing the other way: the jump, then the mount is in the air.
        var character = new TripSense(0, Vector3.Zero, 0, Mounted: true, Flying: false, Diving: false, Busy: false);
        Assert.Equal(TripPress.Jump, driver.Tick(new NavWorld(character, Zone)).Press);
        character = character with { Flying = true, Time = 0.6 };
        for (var i = 0; i < framesFlown; i++)
        {
            var setsOff = driver.Tick(new NavWorld(character with { Time = character.Time + i * Frame }, Zone));
            Assert.True(setsOff.Move);
            Assert.True(setsOff.Hooks);
            Assert.InRange(MathF.Abs(Heading.Wrap(setsOff.Heading - MathF.PI)), 0, 5 * MathF.PI / 180);
        }

        var stop = driver.Tick(new NavWorld(character with { Time = character.Time + framesFlown * Frame }, Zone, Input: InputSeen.Player));
        Assert.False(stop.Move);
        Assert.False(stop.Hooks);
        Assert.False(driver.Busy);
        Assert.True(driver.Failure?.ByPlayer);
    }

    private static TripDriver Walking(World w, Vector3 to, LearnedStuck? store = null)
    {
        var d = new TripDriver(seed: 1, learning: store == null ? null : new TripLearning(store, () => 100));
        var (result, plan) = d.Go(Request(w.At, to), Zone, w.T);
        Assert.Equal(GoResult.Started, result);
        Assert.NotNull(plan);
        d.Planned(Walk(w.At, to), w.T);
        return d;
    }

    [Fact]
    public void The_precise_bank_walk_replaces_an_ordinary_request_to_the_same_position()
    {
        var w = new World();
        var bank = new Vector3(265f, -18.2f, 662.8f);
        var driver = Walking(w, bank);
        var precise = Request(w.At, bank) with { Range = 0.1f, MayMount = false, PreciseEnd = true };

        Assert.Equal(GoResult.Started, driver.Go(precise, Zone, w.T).Result);
        Assert.True(driver.Trip!.Request.PreciseEnd);
        driver.Planned(Walk(w.At, bank), w.T);
        Assert.Equal(GoResult.Same, driver.Go(precise, Zone, w.T).Result);
        var nearby = precise with { To = bank + 0.4f * Vector3.UnitZ };
        Assert.Equal(GoResult.Retargeted, driver.Go(nearby, Zone, w.T).Result);
        Assert.Equal(nearby.To, driver.Trip.Request.To);
    }

    // A quest's target coming into view on the way to its marker (bug report 2026-12-20: the mount stopped in the air each time).
    private static (TripDriver Driver, TripRequest Marker) CruisingToMarker(Vector3 marker)
    {
        var from = new Vector3(0, 20, 0);
        var request = Request(from, marker, 5f) with
        {
            MayFly = true, MayMount = true, Flying = true, Mounted = true, Floor = RouteFloor.Nearby, Rise = 10f,
        };
        var driver = new TripDriver();
        driver.Go(request, Zone, 0);
        driver.Planned(new TripPlan([new TripLeg(LegKind.Fly, [from, marker + 20 * Vector3.UnitY])], false, "", null), 0);
        driver.Tick(new NavWorld(new TripSense(0, from, 0, true, true, false, false), Zone));
        Assert.Equal(TripPhase.Cruise, driver.Trip!.Phase);
        return (driver, request);
    }

    // A gathering node coming into view on the way to its marker: the trip was stopped short for a new search that found the same way.
    private static (TripDriver Driver, TripRequest Marker) TowardsNode(TripPlan way, Vector3 marker, bool flying = false)
    {
        var from = way.Legs[0].Points[0];
        var request = Request(from, marker, 1.8f) with
        {
            MayFly = flying, MayMount = flying, Flying = flying, Mounted = flying, Floor = RouteFloor.Nearby, VariedEnd = true, EndRange = 2.8f,
        };
        var driver = new TripDriver();
        driver.Go(request, Zone, 0);
        driver.Planned(way, 0);
        driver.Tick(new NavWorld(new TripSense(0, from, 0, flying, flying, false, false), Zone));
        Assert.Equal(flying ? TripPhase.Cruise : TripPhase.Walk, driver.Trip!.Phase);
        return (driver, request);
    }

    private static readonly Vector3 NodeMarker = 60 * Vector3.UnitZ;

    private static TripPlan LandingAt(Vector3 spot)
        => new([new TripLeg(LegKind.Fly, [20 * Vector3.UnitY, spot + TripPlanner.Hover * Vector3.UnitY], Land: true)], false, "", null);

    private static TripRequest Seen(TripRequest marker, Vector3 at) => marker with { To = at, Floor = RouteFloor.Exact };

    [Fact]
    public void ANodeSeenWhereItsMarkerIsKeepsTheWayUnderWay()
    {
        var (driver, marker) = TowardsNode(Walk(Vector3.Zero, NodeMarker), NodeMarker);
        var node = Seen(marker, NodeMarker + new Vector3(0.1f, 0.1f, 0));
        var (result, plan) = driver.Go(node, Zone, Frame);
        Assert.Equal(GoResult.Same, result);
        Assert.Null(plan);
        Assert.False(driver.Trip!.FollowingPreviousRoute);
        // The goal is the node itself from then on, so asking again changes nothing either.
        Assert.Equal(node.To, driver.Trip.Request.To);
        Assert.Equal(RouteFloor.Exact, driver.Trip.Request.Floor);
        Assert.Equal(GoResult.Same, driver.Go(node, Zone, 2 * Frame).Result);
    }

    [Theory]
    [InlineData(0.15f, 4f)] // the floor above its marker
    [InlineData(2.5f, 0f)] // farther off than one goal's room
    public void ANodeSeenOnAnotherFloorOrFartherOffIsSearchedForAsBefore(float across, float up)
    {
        var (driver, marker) = TowardsNode(Walk(Vector3.Zero, NodeMarker), NodeMarker);
        var node = Seen(marker, NodeMarker + new Vector3(across, up, 0));
        var (result, plan) = driver.Go(node, Zone, Frame);
        Assert.Equal(GoResult.Retargeted, result);
        Assert.Equal(node.To, plan!.To);
    }

    [Fact]
    public void AFlightThatLandsInReachOfTheNodeSeenKeepsItsLanding()
    {
        var (driver, marker) = TowardsNode(LandingAt(NodeMarker + 1.5f * Vector3.UnitX), NodeMarker, flying: true);
        Assert.Equal(GoResult.Same, driver.Go(Seen(marker, NodeMarker + 0.15f * Vector3.UnitX), Zone, Frame).Result);
        Assert.False(driver.Trip!.FollowingPreviousRoute);
    }

    [Fact]
    public void AFlightThatLandsOutOfReachOfTheNodeSeenIsPlannedAgain()
    {
        var (driver, marker) = TowardsNode(LandingAt(NodeMarker + 6 * Vector3.UnitX), NodeMarker, flying: true);
        Assert.Equal(GoResult.Retargeted, driver.Go(Seen(marker, NodeMarker + 0.15f * Vector3.UnitX), Zone, Frame).Result);
    }

    [Fact]
    public void TheVariedEndOfAKeptWayIsStillWhereItStops()
    {
        // 2.2 yalms from the node: outside the trip's own range, inside the caller's.
        var spot = NodeMarker - 2.2f * Vector3.UnitZ;
        var (driver, marker) = TowardsNode(Walk(Vector3.Zero, spot) with { EndSpot = spot }, NodeMarker);
        Assert.True(driver.Trip!.ToEndSpot);
        Assert.Equal(GoResult.Same, driver.Go(Seen(marker, NodeMarker + 0.15f * Vector3.UnitX), Zone, Frame).Result);
        Assert.True(driver.Trip.ToEndSpot);
        Assert.Equal(0f, driver.Trip.ShortBy);
    }

    [Fact]
    public void AFlightGoesOnToALandingInReachWhenTheSearchForTheNodeSeenFindsNoWay()
    {
        var landing = NodeMarker + 1.5f * Vector3.UnitX;
        var (driver, marker) = TowardsNode(LandingAt(landing), NodeMarker, flying: true);
        Assert.Equal(GoResult.Retargeted, driver.Go(Seen(marker, NodeMarker + 2.5f * Vector3.UnitX), Zone, Frame).Result);
        driver.Planned(new TripPlan([], false, "", "no way there"), 2 * Frame);
        Assert.Equal(TripPhase.Cruise, driver.Trip!.Phase);
        Assert.False(driver.Trip.FollowingPreviousRoute);
        Assert.Equal(landing + TripPlanner.Hover * Vector3.UnitY, driver.Trip.WayEnd);
    }

    [Theory]
    [InlineData(4f, true)] // farther than one goal's room, so it is searched for, and still in reach
    [InlineData(8f, false)]
    public void ANewGoalWithNoWayToItKeepsTheWayThatEndsInReachOfIt(float off, bool goesOn)
    {
        var from = Vector3.Zero;
        var goal = 40 * Vector3.UnitZ;
        var driver = new TripDriver();
        var request = Request(from, goal, 5);
        driver.Go(request, Zone, 0);
        driver.Planned(Walk(from, goal), 0);
        driver.Tick(new NavWorld(new TripSense(0, from, 0, false, false, false, false), Zone));
        Assert.Equal(GoResult.Retargeted, driver.Go(request with { To = goal + off * Vector3.UnitX }, Zone, Frame).Result);
        driver.Planned(new TripPlan([], false, "", "no way there"), 2 * Frame);
        Assert.Equal(goesOn, driver.Trip is { Over: false });
        if (!goesOn) { Assert.Equal("no way there", driver.Trip?.Failure); return; }
        Assert.Equal(TripPhase.Walk, driver.Trip!.Phase);
        Assert.False(driver.Trip.FollowingPreviousRoute);
        var order = driver.Tick(new NavWorld(new TripSense(3 * Frame, from, 0, false, false, false, false), Zone));
        Assert.True(order.Move);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(25f)]
    public void ARedirectToANewTargetKeepsTheCruisingTripMovingWhileItsWayIsWorkedOut(float off)
    {
        var marker = 100 * Vector3.UnitZ;
        var (driver, request) = CruisingToMarker(marker);
        var trip = driver.Trip!;
        Assert.True(driver.CanRedirect(driver.ActiveRequest));
        Assert.False(driver.CanRedirect(driver.ActiveRequest + 1));
        var npc = request with { From = new Vector3(0, 20, 1), To = marker + off * Vector3.UnitX, Range = 1.5f, Rise = 0f, Floor = RouteFloor.Exact };
        var (result, plan) = driver.Go(npc, Zone, Frame, continuing: driver.ActiveRequest, redirect: true);
        Assert.Equal(GoResult.Retargeted, result);
        Assert.Same(trip, driver.Trip);
        Assert.NotNull(plan);
        Assert.Equal(npc.To, plan!.To);
        Assert.Equal(1.5f, plan.Range);
        Assert.Equal(TripPlanner.BesideRise, plan.Rise);
        Assert.Equal(RouteFloor.Exact, plan.Floor);
        Assert.Same(plan, trip.Request);
        var order = driver.Tick(new NavWorld(new TripSense(2 * Frame, npc.From, 0, true, true, false, false), Zone));
        Assert.Equal(TripPhase.Cruise, trip.Phase);
        Assert.True(order.Move);
    }

    [Fact]
    public void ARedirectToAnotherMarkerTakesWhetherItsHeightIsKnown()
    {
        var (driver, request) = CruisingToMarker(100 * Vector3.UnitZ);
        var next = request with { To = 150 * Vector3.UnitZ, KnownHeight = true };
        Assert.True(driver.Go(next, Zone, Frame, continuing: driver.ActiveRequest, redirect: true).Plan!.KnownHeight);
    }

    [Fact]
    public void AWalkToOpenGroundBeforeTakingOffCantBeRedirected()
    {
        // The walk to the take-off point was chosen for the old goal: a new goal starts a new trip rather than walking there first.
        var from = Vector3.Zero;
        var request = Request(from, 200 * Vector3.UnitZ) with { MayMount = true, Mounted = true, MayFly = true };
        var driver = new TripDriver();
        driver.Go(request, Zone, 0);
        var trip = driver.Trip!;
        driver.Planned(trip.LaunchApproach(request, _ => -6 * Vector3.UnitZ)!, 0);
        driver.Tick(new NavWorld(new TripSense(0, from, 0, true, false, false, false), Zone));
        Assert.Equal(TripPhase.Walk, trip.Phase);
        Assert.False(driver.CanRedirect(driver.ActiveRequest));
        var npc = request with { To = 150 * Vector3.UnitX, Range = 1.5f, Floor = RouteFloor.Exact };
        Assert.Equal(GoResult.Started, driver.Go(npc, Zone, Frame, continuing: driver.ActiveRequest, redirect: true).Result);
    }

    [Fact]
    public void ATripStillWorkingOutItsFirstWayCantBeRedirected()
    {
        var driver = new TripDriver();
        driver.Go(Request(Vector3.Zero, 30 * Vector3.UnitZ), Zone, 0);
        Assert.Equal(TripPhase.Planning, driver.Trip!.Phase);
        Assert.False(driver.CanRedirect(driver.ActiveRequest));
    }

    [Fact]
    public void WithoutRedirectAFarNewTargetOfAnotherRiseStartsANewTrip()
    {
        var marker = 100 * Vector3.UnitZ;
        var (driver, request) = CruisingToMarker(marker);
        var npc = request with { To = marker + 25 * Vector3.UnitX, Range = 1.5f, Rise = 0f, Floor = RouteFloor.Exact };
        Assert.Equal(GoResult.Started, driver.Go(npc, Zone, Frame, continuing: driver.ActiveRequest).Result);
    }

    [Fact]
    public void ARedirectThatChangesHowTheTripMayTravelStartsANewTrip()
    {
        var marker = 100 * Vector3.UnitZ;
        var (driver, request) = CruisingToMarker(marker);
        var onFoot = request with { To = marker + 25 * Vector3.UnitX, MayFly = false, MayMount = false, Floor = RouteFloor.Exact };
        Assert.Equal(GoResult.Started, driver.Go(onFoot, Zone, Frame, continuing: driver.ActiveRequest, redirect: true).Result);
    }

    [Fact]
    public void TheRetargetNoteUsesTheNewRequestEvenBeforeTheLandingFlagClears()
    {
        var driver = new TripDriver();
        var goal = 25 * Vector3.UnitZ;
        var air = Request(Vector3.Zero, goal) with { MayFly = true, MayMount = true, Flying = true, Mounted = true };
        driver.Go(air, Zone, 0);
        driver.Planned(new TripPlan([new TripLeg(LegKind.Fly, [air.From, goal], Land: true)], false, "", null), 0);
        driver.Tick(new NavWorld(new TripSense(0, air.From, 0, true, true, false, false), Zone));
        var trip = driver.Trip!;
        Assert.Equal(TripPhase.Cruise, trip.Phase);
        var precise = air with { PreciseEnd = true, To = goal + 4 * Vector3.UnitX };
        var wait = driver.Go(precise, Zone, Frame);
        Assert.Null(wait.Plan);
        Assert.Equal("new goal 4, 0, 25; working out the way after landing", trip.RetargetLine(precise.To, wait.Plan));
        var grounded = precise with { Flying = false, To = goal + 8 * Vector3.UnitX };
        var next = driver.Go(grounded, Zone, Frame * 2);
        Assert.NotNull(next.Plan);
        Assert.Equal("new goal 8, 0, 25; working out the way while moving", trip.RetargetLine(grounded.To, next.Plan));
    }

    [Fact]
    public void A_precise_bank_walk_requested_during_landing_starts_from_the_actual_grounded_feet()
    {
        var bank = new Vector3(265f, -18.2f, 662.8f);
        var floor = bank + 2f * Vector3.UnitZ;
        var hover = floor + TripPlanner.Hover * Vector3.UnitY;
        var driver = new TripDriver();
        var air = Request(hover, bank) with { MayFly = true, MayMount = true, Flying = true, Mounted = true };
        driver.Go(air, Zone, 0);
        driver.Planned(new TripPlan([new TripLeg(LegKind.Fly, [hover + Vector3.UnitZ, hover], Land: true),
            new TripLeg(LegKind.Walk, [floor, bank])], false, "", null), 0);
        var flying = new TripSense(0, hover, 0, true, true, false, false);
        driver.Tick(new NavWorld(flying, Zone));
        driver.Tick(new NavWorld(flying with { Time = Frame }, Zone));
        Assert.Equal(TripPhase.Land, driver.Trip!.Phase);

        var close = Request(hover, bank, 0.1f) with { PreciseEnd = true, Flying = true, Mounted = true };
        var next = driver.Go(close, Zone, 2 * Frame);
        Assert.Equal(GoResult.Retargeted, next.Result);
        Assert.Null(next.Plan);
        Assert.Equal(TripPhase.Land, driver.Trip.Phase);
        var landed = new TripSense(3 * Frame, floor, 0, false, false, false, false);
        driver.Tick(new NavWorld(landed, Zone));
        var fromFeet = driver.Tick(new NavWorld(landed with { Time = 4 * Frame }, Zone)).Plan;

        Assert.NotNull(fromFeet);
        Assert.True(fromFeet.PreciseEnd);
        Assert.Equal(floor, fromFeet.From);
        Assert.False(fromFeet.InAir);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void AStallOnlyCountsAfterBothRecoveryWindowsWereUnderOurControl(bool continuous, bool expected)
    {
        var w = new World();
        var store = new LearnedStuck();
        var goal = new Vector3(0, 0, 30);
        var driver = Walking(w, goal, store);
        for (var frame = 0; frame < 900 && driver.Busy; frame++)
        {
            var observed = w.See() with { InjectedLastFrame = continuous || frame % 8 != 0 };
            if (w.Step(driver, observed, moves: false).Plan != null) driver.Planned(Walk(w.At, goal), w.T);
        }
        Assert.False(driver.Busy);
        Assert.Equal(expected ? 1 : 0, store.For(Zone, 100).Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlyProgressAlongTheIssuedHeadingHealsASpot(bool walkingThrough)
    {
        var w = new World { At = new(0, 0, -2), Facing = walkingThrough ? 0 : MathF.PI };
        var store = new LearnedStuck();
        store.Fail(Zone, Vector3.Zero, 0, StuckCause.NoHeadway, 1);
        var driver = Walking(w, new Vector3(0, 0, walkingThrough ? 30 : -30), store);
        for (var frame = 0; frame < 23; frame++)
        {
            // Same actual displacement each time, including when an outside force pushes us against our steering.
            w.Step(driver, moves: false);
            w.At += new Vector3(0, 0, 0.2f);
        }
        Assert.Equal(walkingThrough ? 0 : 1, store.For(Zone, 100).Length);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARecoveryNeedsOwnedSideStepsAndContinuousWalkingSamples(bool missingSideStep)
    {
        var w = new World();
        var store = new LearnedStuck();
        var goal = new Vector3(0, 0, 30);
        var driver = Walking(w, goal, store);
        var resumed = double.PositiveInfinity;
        for (var frame = 0; frame < 900 && driver.Busy; frame++)
        {
            if (!missingSideStep && w.T - resumed > 1)
            {
                w.T += 4; // The game gave the driver no observations during this part of the window.
                resumed = double.PositiveInfinity;
            }
            var observed = w.See() with { InjectedLastFrame = !(missingSideStep && driver.Trip?.Phase == TripPhase.StepAside) };
            if (w.Step(driver, observed, moves: false).Plan != null)
            {
                driver.Planned(Walk(w.At, goal), w.T);
                resumed = w.T;
            }
        }
        Assert.False(driver.Busy);
        Assert.Empty(store.For(Zone, 100));
    }

    /// <summary>
    /// A walk that gets nowhere steps aside and plans again by itself before it stops: its failure says so, so Travel's unsticking
    /// doesn't start with the same "find another way" again. The next trips to the same goal carry the count of steps aside on (exact
    /// mode takes them left and right by turns), but one that stops without stepping aside itself (the map's answer, a knock-out) says
    /// it didn't.
    /// </summary>
    [Fact]
    public void OnlyATripThatSteppedAsideItselfSaysSo()
    {
        var w = new World();
        var goal = new Vector3(0, 0, 30);
        var driver = Walking(w, goal);
        for (var frame = 0; frame < 900 && driver.Busy; frame++)
            if (w.Step(driver, moves: false).Plan != null) driver.Planned(Walk(w.At, goal), w.T);
        Assert.False(driver.Busy);
        Assert.True(driver.Failure!.SteppedAside, driver.Failure.Text);
        Assert.True(driver.Failure.NoHeadway);
        Assert.False(driver.Failure.LandingRefused);
        Assert.False(driver.Failure.GoalOffGround);

        // The same goal again, and the map says there is no way: no step aside of its own.
        Assert.Equal(GoResult.Started, driver.Go(Request(w.At, goal), Zone, w.T).Result);
        driver.Planned(TripPlan.Fail("No way there: the map has no ground near it.") with { MapAnswer = true, GoalOffGround = true }, w.T);
        w.Step(driver);
        Assert.False(driver.Busy);
        Assert.False(driver.Failure!.SteppedAside, driver.Failure.Text);
        Assert.False(driver.Failure.NoHeadway);
        Assert.True(driver.Failure.GoalOffGround);

        // And again, knocked out on the way.
        Assert.Equal(GoResult.Started, driver.Go(Request(w.At, goal), Zone, w.T).Result);
        driver.Planned(Walk(w.At, goal), w.T);
        w.Step(driver);
        w.Step(driver, w.See(knockedOut: true));
        Assert.False(driver.Busy);
        Assert.False(driver.Failure!.SteppedAside, driver.Failure.Text);
        Assert.False(driver.Failure.NoHeadway);
    }

    [Fact]
    public void WithNoTripNothingIsPutIn()
    {
        var w = new World();
        var d = new TripDriver(seed: 1);
        var o = w.Step(d, w.See(input: InputSeen.None));
        Assert.False(o.Hooks);
        Assert.False(o.Move);
        Assert.False(o.ResetIdle);
    }

    [Fact]
    public void WhileTheWayIsWorkedOutNothingIsPutIn()
    {
        var w = new World();
        var d = new TripDriver(seed: 1);
        d.Go(Request(w.At, new Vector3(0, 0, 30)), Zone, w.T);
        Assert.True(d.Pathfinding);
        Assert.False(w.Step(d).Hooks);
    }

    [Fact]
    public void AWalkPutsInputInUntilItArrivesThenLetsGo()
    {
        var w = new World();
        var d = Walking(w, new Vector3(0, 0, 20));
        Assert.True(w.Step(d).Move);
        for (var i = 0; i < 30 * 10 && d.Busy; i++) w.Step(d);
        Assert.False(d.Busy);
        Assert.Null(d.Failure);
        var after = w.Step(d);
        Assert.False(after.Hooks);
        Assert.Equal(new NavEnd(true, null), d.TakeEnd());
    }

    [Fact]
    public void ThePlayersOwnInputStopsTheTripAsTheirs()
    {
        var w = new World();
        var d = Walking(w, new Vector3(0, 0, 30));
        w.Step(d);
        var o = w.Step(d, w.See(input: InputSeen.Player));
        Assert.False(o.Hooks);
        Assert.True(d.Failure!.ByPlayer);
        Assert.False(d.Failure.Retryable);
    }

    [Fact]
    public void InputWithNoKeyHeldIsAnotherPlugin()
    {
        var w = new World();
        var d = Walking(w, new Vector3(0, 0, 30));
        w.Step(d);
        var request = d.ActiveRequest;
        var travel = new Provenance.Core.Logic.Run.TravelLeg(request);
        w.Step(d, w.See(input: InputSeen.Other));
        Assert.Contains("another plugin", d.Failure!.Text);
        Assert.False(d.Failure.ByPlayer);
        Assert.NotNull(request);
        Assert.Null(d.ActiveRequest);
        Assert.True(travel.Owns(d.Failure.SteeringRequest));
        Assert.False(new Provenance.Core.Logic.Run.TravelLeg(request + 1).Owns(d.Failure.SteeringRequest));
    }

    [Fact]
    public void AZoneChangeOrACutsceneEndsTheTripAsOneToTryAgain()
    {
        var w = new World();
        var d = Walking(w, new Vector3(0, 0, 30));
        w.Step(d);
        w.Step(d, w.See(zone: Zone + 1));
        Assert.True(d.Failure!.Retryable);

        var d2 = Walking(w, new Vector3(0, 0, 30));
        w.Step(d2);
        Assert.False(w.Step(d2, w.See(cutscene: true)).Hooks);
        Assert.True(d2.Failure!.Retryable);
    }

    [Fact]
    public void ARefusalStopsATripAndRefusesTheNext()
    {
        var w = new World();
        var d = Walking(w, new Vector3(0, 0, 30));
        w.Step(d);
        var crafting = new NavFailure("Provenance's navigation doesn't move the character while crafting.", Retryable: true);
        Assert.False(w.Step(d, w.See(refusal: crafting)).Hooks);
        Assert.Equal(crafting, d.Failure);
        var (result, plan) = d.Go(Request(w.At, new Vector3(0, 0, 30)), Zone, w.T, crafting);
        Assert.Equal(GoResult.Refused, result);
        Assert.Null(plan);
        Assert.False(d.Busy);
    }

    [Fact]
    public void TalkingHoldsTheTripWithoutMovingOrCountingAsStuck()
    {
        var w = new World();
        var d = Walking(w, new Vector3(0, 0, 30));
        w.Step(d);
        for (var i = 0; i < 30 * 30; i++) Assert.False(w.Step(d, w.See(talking: true)).Move);
        Assert.True(d.Busy);
        for (var i = 0; i < 30 * 10 && d.Busy; i++) w.Step(d);
        Assert.Null(d.Failure);
        Assert.DoesNotContain(w.Orders, o => o.Plan != null);
    }

    [Fact]
    public void TalkingForMoreThanAMinuteEndsTheTripAsOneToTryAgain()
    {
        var w = new World();
        var d = Walking(w, new Vector3(0, 0, 30));
        w.Step(d);
        for (var i = 0; i < 30 * 70 && d.Busy; i++) w.Step(d, w.See(talking: true));
        Assert.False(d.Busy);
        Assert.True(d.Failure!.Retryable);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CastingCannotHoldTheTripIndefinitelyEvenIfTheBusyReasonChanges(bool talkingFirst)
    {
        var w = new World();
        var d = Walking(w, new Vector3(0, 0, 30));
        w.Step(d);
        for (var i = 0; i < 30 * 65 && d.Busy; i++)
        {
            var talk = talkingFirst && i < 30 * 30;
            Assert.False(w.Step(d, w.See(talking: talk, casting: !talk)).Move);
        }
        Assert.False(d.Busy);
        Assert.True(d.Failure!.Retryable);
    }

    [Fact]
    public void NothingMovesDuringACast()
    {
        var w = new World();
        var d = Walking(w, new Vector3(0, 0, 30));
        w.Step(d);
        for (var i = 0; i < 30; i++) Assert.False(w.Step(d, w.See(casting: true)).Move);
        Assert.True(w.Step(d).Move);
    }

    [Fact]
    public void AStopKeepsTheLastFailureUntilANewTripStarts()
    {
        var w = new World();
        var d = Walking(w, new Vector3(0, 0, 30));
        w.Step(d);
        w.Step(d, w.See(cutscene: true));
        var failure = d.Failure;
        Assert.NotNull(failure);
        d.Stop();
        Assert.Equal(failure, d.Failure);
        d.Go(Request(w.At, new Vector3(0, 0, 40)), Zone, w.T);
        Assert.Null(d.Failure);
    }

    [Fact]
    public void EveryTripHandsItsTimesOnceWhenItEndsArrivedFailedOrStopped()
    {
        // Arrived.
        var w = new World();
        var d = Walking(w, new Vector3(0, 0, 3));
        Assert.Null(d.TakeTimes());
        for (var i = 0; i < 90 && d.Busy; i++) w.Step(d);
        w.Step(d);
        Assert.Contains("walk", d.TakeTimes());
        Assert.Null(d.TakeTimes());

        // Failed (a cutscene).
        d = Walking(w, w.At + new Vector3(0, 0, 30));
        w.Step(d);
        w.Step(d, w.See(cutscene: true));
        Assert.StartsWith("times", d.TakeTimes());

        // Stopped, and replaced by a new trip.
        d = Walking(w, w.At + new Vector3(0, 0, 30));
        w.Step(d);
        d.Stop();
        Assert.NotNull(d.TakeTimes());
        d = Walking(w, w.At + new Vector3(0, 0, 30));
        w.Step(d);
        d.Go(Request(w.At, w.At + new Vector3(0, 0, -40)), Zone, w.T);
        Assert.NotNull(d.TakeTimes());
    }

    [Fact]
    public void EachTripsTimesSayHowItEnded()
    {
        var w = new World();
        var d = Walking(w, new Vector3(0, 0, 3));
        for (var i = 0; i < 90 && d.Busy; i++) w.Step(d);
        w.Step(d);
        Assert.EndsWith("; arrived", d.TakeTimes());

        d = Walking(w, w.At + new Vector3(0, 0, 30));
        w.Step(d);
        w.Step(d, w.See(cutscene: true));
        Assert.EndsWith("; stopped", d.TakeTimes());

        d = Walking(w, w.At + new Vector3(0, 0, 30));
        w.Step(d);
        d.Go(Request(w.At, w.At + new Vector3(0, 0, -40)), Zone, w.T);
        Assert.EndsWith("; replaced by a new trip", d.TakeTimes());
    }

    [Fact]
    public void AnEndedTripHandsItsSamplesToTheMeasuredValuesOnceAndSaysWhatTheyDid()
    {
        var w = new World();
        var measures = new MoveMeasures();
        var d = new TripDriver(seed: 1, measures: measures);
        var lift = new NavLink(131092, 128, LinkTableKind.Lift, new LinkHolder(LinkTrigger.Npc, 1003597), new Vector3(0, 0, 3), new Vector3(0, 90, 3),
            131092, 0, 0, 0, Array.Empty<uint>(), false, 0, false, 0, "");
        d.Go(Request(w.At, new Vector3(0, 90, 6)), Zone, w.T);
        d.Planned(new TripPlan(new[]
        {
            new TripLeg(LegKind.Walk, new[] { w.At, lift.From }),
            TripLeg.Taking(lift),
            new TripLeg(LegKind.Walk, new[] { lift.To, new Vector3(0, 90, 6) }),
        }, false, "", null), w.T);
        for (var i = 0; i < 90 && w.Orders.LastOrDefault().Take == null; i++) w.Step(d);
        Assert.NotNull(w.Orders[^1].Take);
        for (var i = 0; i < 300; i++) w.Step(d);
        w.At = lift.To;
        d.LinkTaken(w.T, w.At);
        for (var i = 0; i < 120 && d.Busy; i++) w.Step(d);
        w.Step(d);

        Assert.Equal(1, measures.Count(MoveMeasure.LinkLift));
        var said = d.TakeMeasured();
        Assert.StartsWith("measured values used: all at their expected values; this trip's samples: link lift 10.0", said);
        Assert.Null(d.TakeMeasured());
    }

    [Fact]
    public void RidesTeachTheSpeedBookTheCharactersSpeedInTheZoneAndTheTimeModelThenUsesIt()
    {
        const ulong character = 0x0040_0000_1234_5678;
        var book = new SpeedBook();
        var d = new TripDriver(seed: 1, speeds: book);
        var t = 0.0;
        var at = Vector3.Zero;
        var injected = false;
        string? said = null;
        // Two rides along a straight road at 10.5 y/s (no riding map here yet: neither the 12 assumed nor the plain 9).
        for (var ride = 0; ride < 2; ride++)
        {
            var goal = at + new Vector3(0, 0, 90);
            var r = new TripRequest(at, goal, 1f, MayFly: false, MayMount: true, Mounted: true, Flying: false, Diving: false);
            d.Go(r, Zone, t, character: character);
            d.Planned(new TripPlan(new[] { new TripLeg(LegKind.Walk, new[] { at, goal }) }, false, "", null), t);
            for (var i = 0; i < 30 * 15 && (d.Busy || i == 0); i++)
            {
                var o = d.Tick(new NavWorld(new TripSense(t, at, 0, Mounted: true, Flying: false, Diving: false, Busy: false), Zone, InjectedLastFrame: injected));
                injected = o.Hooks && o.Move;
                if (injected) at += Heading.Direction(o.Heading) * (10.5f * (float)Frame);
                t += Frame;
            }
            d.Tick(new NavWorld(new TripSense(t, at, 0, Mounted: true, Flying: false, Diving: false, Busy: false), Zone));
            said = d.TakeMeasured();
        }

        Assert.Equal(10.5f, book.Measured(character, Zone).Ride!.Value, 1);
        Assert.Equal(10.5f, book.Apply(TripTimeModel.Starting, character, Zone).RideSpeed, 1);
        Assert.Null(book.Measured(character, Zone).Fly);
        Assert.Contains("this trip's speed samples: ride 10.50 y/s over", said);
        Assert.Contains("speeds used: ride 11.", said);
        Assert.DoesNotContain(character.ToString(), said);
    }

    [Fact]
    public void TheIdleTimersStartOverOnlyWhenOurInputReallyMovedTheCharacter()
    {
        var w = new World();
        var d = Walking(w, new Vector3(0, 0, 30));
        w.Step(d);
        // Our input went in and the character moved: yes.
        Assert.True(w.Step(d).ResetIdle);
        // Our input went in, but the character stood (against a wall): no.
        w.Step(d, moves: false);
        Assert.False(w.Step(d, moves: false).ResetIdle);
        // The character moved, but not on our input (a pause, the game's own): no.
        w.Injected = false;
        w.At += new Vector3(0, 0, 0.5f);
        Assert.False(d.Tick(w.See()).ResetIdle);
    }

    [Fact]
    public void TheSamePlaceAgainCarriesOn()
    {
        var w = new World();
        var d = Walking(w, new Vector3(0, 0, 30));
        w.Step(d);
        var (result, plan) = d.Go(Request(w.At, new Vector3(0.3f, 0, 30)), Zone, w.T);
        Assert.Equal(GoResult.Same, result);
        Assert.Null(plan);
    }

    [Fact]
    public void ComingNearerToTheSameGoalIsTakenWhileTheWalkGoesOn()
    {
        // A quest item used from three yalms, on an enemy walked to from fifteen: the enemy hasn't moved, the reach has shrunk.
        var w = new World();
        var enemy = new Vector3(0, 0, 40);
        var d = new TripDriver(seed: 1);
        d.Go(Request(w.At, enemy, 15f), Zone, w.T);
        d.Planned(Walk(w.At, enemy), w.T);
        for (var i = 0; i < 10; i++) w.Step(d);

        var (result, plan) = d.Go(Request(w.At, enemy, 3f), Zone, w.T);
        Assert.Equal(GoResult.Retargeted, result);
        Assert.Equal(3f, plan!.Range);
        for (var i = 0; i < 5; i++) Assert.True(w.Step(d).Move, $"stood still while the way was worked out ({i})");
        d.Planned(Walk(w.At, enemy), w.T);
        // Asked again, or from further away once more: the walk that comes nearer carries on.
        Assert.Equal(GoResult.Same, d.Go(Request(w.At, enemy, 3f), Zone, w.T).Result);
        Assert.Equal(GoResult.Same, d.Go(Request(w.At, enemy, 15f), Zone, w.T).Result);

        for (var i = 0; i < 400 && d.Busy; i++) w.Step(d);
        Assert.True(d.TakeEnd()!.Arrived);
        Assert.InRange(Vector3.Distance(w.At, enemy), 0, 3);
    }

    [Fact]
    public void ANearerReachMetBeforeItsWayIsThereEndsInsideItAsOneToAskForAgain()
    {
        // As for a goal that moved: the old way leads on into the new reach, and the way asked for meanwhile comes too late.
        var w = new World();
        var enemy = new Vector3(0, 0, 40);
        var d = new TripDriver(seed: 1);
        d.Go(Request(w.At, enemy, 15f), Zone, w.T);
        d.Planned(Walk(w.At, enemy), w.T);
        for (var i = 0; i < 10; i++) w.Step(d);
        Assert.Equal(GoResult.Retargeted, d.Go(Request(w.At, enemy, 3f), Zone, w.T).Result);
        for (var i = 0; i < 400 && d.Busy; i++) w.Step(d);
        Assert.InRange(Vector3.Distance(w.At, enemy), 0, 3);
        Assert.True(d.Failure!.Retryable);
        Assert.False(d.Failure.NoHeadway);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFirstSearchStillGoingTakesANearerReachToTheSameGoal(bool searching)
    {
        var goal = new Vector3(0, 0, 40);
        var d = new TripDriver(seed: 1);
        d.Go(Request(Vector3.Zero, goal, 15f), Zone, 0);
        if (searching) d.Trip!.ReleaseQuery(0);
        var nearer = Request(Vector3.Zero, goal, 3f);
        var (result, plan) = d.Go(nearer, Zone, Frame);
        Assert.Equal(GoResult.Retargeted, result);
        // The search under way is judged by the new reach when it comes back; one not begun yet starts with it.
        Assert.Same(searching ? null : nearer, plan);
        Assert.Equal(3f, d.Trip!.Request.Range);
    }

    [Fact]
    public void ANearerReachDoesNotBreakOffMountingUp()
    {
        var goal = new Vector3(0, 0, 100);
        var far = Request(Vector3.Zero, goal, 15f) with { MayMount = true };
        var d = new TripDriver(seed: 1);
        d.Go(far, Zone, 0);
        d.Planned(Walk(Vector3.Zero, goal) with { MountFirst = true }, 0);
        var trip = d.Trip;
        Assert.Equal(TripPress.Mount, d.Tick(new NavWorld(new TripSense(Frame, Vector3.Zero, 0, false, false, false, false), Zone)).Press);
        Assert.Equal(GoResult.Same, d.Go(far with { Range = 3f }, Zone, 2 * Frame).Result);
        Assert.Same(trip, d.Trip);
        Assert.Equal(TripPhase.Mount, trip!.Phase);
    }

    [Theory]
    [InlineData(0, GoResult.Same)]
    [InlineData(4, GoResult.Retargeted)]
    [InlineData(40, GoResult.Started)]
    public void ANewMovementRequestTakesOwnershipEvenWhenItUsesTheRunningWalk(float offset, GoResult expected)
    {
        var w = new World();
        var npc = new Vector3(0, 0, 30);
        var d = Walking(w, npc);
        var approach = d.ActiveRequest;
        Assert.NotNull(approach);

        var flag = npc + new Vector3(offset, 0, 0);
        Assert.Equal(expected, d.Go(Request(w.At, flag), Zone, w.T).Result);
        Assert.NotNull(d.ActiveRequest);
        Assert.NotEqual(approach, d.ActiveRequest);
        d.Stop();
        Assert.Null(d.ActiveRequest);
    }

    [Fact]
    public void AMovingTargetIsFollowedWithoutStandingStill()
    {
        var w = new World();
        var d = Walking(w, new Vector3(0, 0, 30));
        for (var i = 0; i < 10; i++) w.Step(d);
        for (var k = 1; k <= 3; k++)
        {
            var to = new Vector3(2 * k, 0, 30 + 2 * k);
            var (result, plan) = d.Go(Request(w.At, to), Zone, w.T);
            Assert.Equal(GoResult.Retargeted, result);
            Assert.Equal(w.At, plan!.From);
            for (var i = 0; i < 10; i++) Assert.True(w.Step(d).Move, $"stood still re-aiming ({k}, {i})");
            d.Planned(Walk(w.At, to), w.T);
            for (var i = 0; i < 10; i++) Assert.True(w.Step(d).Move, $"stood still on the new way ({k}, {i})");
        }
    }

    [Fact]
    public void AFailedWayIsKeptWithItsKind()
    {
        var w = new World();
        var d = new TripDriver(seed: 1);
        d.Go(Request(w.At, new Vector3(0, 0, 30)), Zone, w.T);
        d.Planned(TripPlan.Fail("The map round there is still being built.", retryable: true), w.T);
        w.Step(d);
        Assert.False(d.Busy);
        Assert.True(d.Failure!.Retryable);
        Assert.Equal(new NavEnd(false, d.Failure), d.TakeEnd());
        Assert.Null(d.TakeEnd());
    }

    [Fact]
    public void AnErrorInTheHooksEndsTheTrip()
    {
        var w = new World();
        var d = Walking(w, new Vector3(0, 0, 30));
        w.Step(d);
        var o = d.Tick(w.See() with { HookFault = true });
        Assert.False(o.Hooks);
        Assert.False(d.Busy);
        Assert.NotNull(d.Failure);
    }

    /// <summary>
    /// The innkeeper loop (New Gridania, 2026-11-30): a caller that asks for the same unreachable goal every frame. The
    /// trip walks to the nearest floor and says how far short of the goal it ended; asked again from there straight
    /// away, no new trip is started (the answer would be the same) for a second, then one is.
    /// </summary>
    [Fact]
    public void AskingAgainForAGoalThatIsOutOfReachDoesNotStartATripEveryFrame()
    {
        var w = new World { At = new Vector3(30, -8, 100) };
        var goal = new Vector3(22, -8, 100);
        var end = new Vector3(26, -8, 100);
        var d = new TripDriver(seed: 1);
        Assert.Equal(GoResult.Started, d.Go(Request(w.At, goal, 1f), Zone, w.T).Result);
        d.Planned(Walk(w.At, end), w.T);
        for (var i = 0; i < 30 * 5 && d.Busy; i++) w.Step(d);
        Assert.False(d.Busy);
        var ended = d.TakeEnd()!;
        Assert.True(ended.Arrived);
        Assert.InRange(ended.ShortBy, 3.4f, 4.1f);
        Assert.Equal(goal, d.Short!.Goal);

        var held = 0;
        var started = 0;
        for (var i = 0; i < 25; i++)
        {
            var (result, _) = d.Go(Request(w.At, goal, 1f), Zone, w.T);
            if (result == GoResult.AsCloseAsItGets) held++;
            if (result == GoResult.Started)
            {
                started++;
                d.Planned(Walk(w.At, end), w.T);
            }
            w.Step(d);
        }
        Assert.Equal(25, held);
        Assert.Equal(0, started);

        // A second on, it is asked again for real.
        w.T += 1.0;
        Assert.Equal(GoResult.Started, d.Go(Request(w.At, goal, 1f), Zone, w.T).Result);
    }

    [Fact]
    public void AGoalOutOfReachIsAskedForAgainOnceTheCharacterHasMoved()
    {
        var w = new World { At = new Vector3(30, -8, 100) };
        var goal = new Vector3(22, -8, 100);
        var d = new TripDriver(seed: 1);
        d.Go(Request(w.At, goal, 1f), Zone, w.T);
        d.Planned(Walk(w.At, new Vector3(26, -8, 100)), w.T);
        for (var i = 0; i < 30 * 5 && d.Busy; i++) w.Step(d);
        Assert.NotNull(d.Short);
        w.At = new Vector3(35, -8, 100);
        Assert.Equal(GoResult.Started, d.Go(Request(w.At, goal, 1f), Zone, w.T).Result);
        Assert.Null(d.Short);
    }

    private static readonly NavLink Shard = new(0x8000_0001u, Zone, LinkTableKind.HousingShard, new LinkHolder(LinkTrigger.Object, 2000001), new Vector3(0, 0, 5),
        new Vector3(600, 0, 600), 0, 2, 102, 0, Array.Empty<uint>(), false, 0, NewInstance: true, 1, "");

    /// <summary>A trip that walks to a ward's shard and stands at it, asked to take it.</summary>
    private static TripDriver AtTheShard(World w)
    {
        var d = new TripDriver(seed: 1);
        d.Go(Request(w.At, new Vector3(600, 0, 610)), Zone, w.T);
        d.Planned(new TripPlan(new[]
        {
            new TripLeg(LegKind.Walk, new[] { w.At, Shard.From }),
            TripLeg.Taking(Shard),
            new TripLeg(LegKind.Walk, new[] { Shard.To, new Vector3(600, 0, 610) }),
        }, false, "", null), w.T);
        for (var i = 0; i < 300 && d.Trip!.Phase != TripPhase.Link; i++) w.Step(d);
        Assert.Equal(TripPhase.Link, d.Trip!.Phase);
        return d;
    }

    [Fact]
    public void ALinkIsHandedToTheGameSideWithNothingPutIn()
    {
        var w = new World();
        var d = AtTheShard(w);
        var o = w.Step(d);
        Assert.Same(Shard, o.Take);
        Assert.False(o.Move);
    }

    [Fact]
    public void TheTalkAndTheLoadingScreenOfALinkDontStopTheTrip()
    {
        var w = new World();
        var d = AtTheShard(w);
        for (var i = 0; i < 30; i++) w.Step(d, w.See(talking: true));
        for (var i = 0; i < 90; i++) w.Step(d, w.See(loading: true));
        for (var i = 0; i < 30; i++) w.Step(d, w.See(cutscene: true));
        Assert.True(d.Busy);
        w.At = Shard.To;
        d.LinkTaken(w.T);
        for (var i = 0; i < 400 && d.Busy; i++) w.Step(d);
        Assert.True(d.TakeEnd()!.Arrived);
    }

    [Fact]
    public void A_trip_at_a_link_says_so_before_the_holder_has_taken_the_talk()
    {
        // The travel layer's stuck watch is held off from the stop at the link on: getting off the mount and a refused
        // talk are the take's to bound, not a sign of being stuck (cosmoliner log, 2026-12-08).
        var holder = new Vector3(-172.84f, -47.62f, -297.97f);
        var arrival = new Vector3(-26.87f, -132.95f, -454.79f);
        var lift = new NavLink(131510, 959, LinkTableKind.Teleporter, new LinkHolder(LinkTrigger.Object, 2013248), holder, arrival,
            131510, 0, 0, 0, Array.Empty<uint>(), false, 0, false, 0, "");
        var d = new TripDriver();
        d.Go(Request(holder, new Vector3(-691, -153, -707)), 959, 0);
        var request = d.ActiveRequest;
        Assert.False(d.AtLinkFor(request));
        d.Planned(new TripPlan([TripLeg.Taking(lift), new TripLeg(LegKind.Walk, [arrival, new Vector3(-691, -153, -707)])], false, "", null), 0);
        Assert.True(d.HoldAtLinkFor(request, moved: false));
        Assert.False(d.HoldAtLinkFor(request, moved: true));
        d.Tick(new NavWorld(new TripSense(0, holder, 0, false, false, false, false), 959));
        Assert.True(d.AtLinkFor(request));
        Assert.False(d.AtLinkFor(request + 1));
        Assert.False(d.AtLinkFor(null));
        d.LinkTaken(2, arrival);
        Assert.False(d.AtLinkFor(request));
    }

    [Fact]
    public void TheBestwaysBurrowTransportOwnsTheQuestEventFromInteractionUntilArrival()
    {
        var holder = new Vector3(-172.84f, -47.62f, -297.97f);
        var arrival = new Vector3(-26.87f, -132.95f, -454.79f);
        var goal = new Vector3(-691, -153, -707);
        var burrow = new NavLink(131510, 959, LinkTableKind.Teleporter, new LinkHolder(LinkTrigger.Object, 2013248), holder, arrival,
            131510, 0, 0, 0, Array.Empty<uint>(), false, 0, false, 0, "");
        var d = new TripDriver();
        d.Go(Request(holder, goal), 959, 0);
        var request = d.ActiveRequest;
        d.Planned(new TripPlan([TripLeg.Taking(burrow), new TripLeg(LegKind.Walk, [arrival, goal])], false, "", null), 0);
        var character = new TripSense(0, holder, 0, false, false, false, false);
        var link = Assert.IsType<NavLink>(d.Tick(new NavWorld(character, 959)).Take);
        var take = new LinkTake(link, 0, holder);
        var frame = new LinkSense(0, holder, false, false, true, LinkWindow.None, false, false, false);
        Assert.Equal(LinkEventState.None, d.LinkEventFor(request, take.InteractedLink));
        Assert.Equal(LinkAct.Wait, take.Tick(frame with { Window = LinkWindow.YesNo, OurQuestion = true }).Act);
        Assert.Equal(LinkAct.Interact, take.Tick(frame).Act);
        take.InteractionResult(42, accepted: true);

        // The game raises OccupiedInQuestEvent before SelectYesno appears. The trip still owns that event.
        Assert.Equal(StepKind.Wait, StepRules.DuringTransport(d.LinkEventFor(request, take.InteractedLink), inCutscene: false));
        Assert.Null(StepRules.DuringTransport(d.LinkEventFor(request, take.InteractedLink), inCutscene: true));
        Assert.Equal(LinkEventState.None, d.LinkEventFor(null, link));
        Assert.Equal(LinkEventState.None, d.LinkEventFor(request + 1, link));
        Assert.Equal(LinkEventState.None, d.LinkEventFor(request, Shard));
        Assert.Same(link, d.Tick(new NavWorld(character with { Time = 0.1 }, 959, Talking: true)).Take);
        var prompt = QuestionShape.FromMacro("Proceed to the Bestways Burrow aetheryte?");
        var question = frame with { Time = 0.5, Window = LinkWindow.YesNo, Occupied = true };
        Assert.Equal(LinkAct.Wait, take.Tick(question with { OurQuestion = prompt.Fits("Open the FINAL FANTASY XIV Lodestone playguide in your default web browser?") }).Act);
        Assert.Equal(LinkAct.Wait, take.Tick(question with { OurQuestion = prompt.Fits("Proceed to Hoper's Hold?") }).Act);
        Assert.Equal(LinkAct.Wait, take.Tick(question with { OurQuestion = true, SceneBusy = true }).Act);
        Assert.Equal(LinkAct.Yes, take.Tick(question with { OurQuestion = prompt.Fits("Proceed to the Bestways Burrow aetheryte?") }).Act);
        Assert.True(take.Tick(frame with { Time = 2, Position = arrival }).Done);
        d.LinkTaken(2, arrival);
        Assert.Equal(LinkEventState.None, d.LinkEventFor(request, take.InteractedLink));
        Assert.Equal(TripPhase.Walk, d.Trip!.Phase);
    }

    [Theory]
    [InlineData(LinkWindow.Talk)]
    [InlineData(LinkWindow.Menu)]
    public void AForeignWindowThatOutlastsItsTripStaysWithThePlayerUntilANewRequest(LinkWindow window)
    {
        var w = new World();
        var d = AtTheShard(w);
        var request = d.ActiveRequest;
        var link = Assert.IsType<NavLink>(w.Step(d).Take);
        var take = new LinkTake(link, w.T, w.At);
        var atHolder = new LinkSense(w.T, w.At, false, false, true, LinkWindow.None, false, false, false);
        Assert.Equal(LinkAct.Interact, take.Tick(atHolder).Act);
        take.InteractionResult(42, true);
        var foreign = atHolder with { Window = window, SceneActor = 99, TargetActor = 42 };
        Assert.Equal(LinkAct.Wait, take.Tick(foreign).Act);
        var expired = take.Tick(foreign with { Time = w.T + LinkTake.ForeignWait + 1 });
        Assert.NotNull(expired.Failure);
        d.LinkFailed(expired.Failure!, w.T, expired.Bad, expired.Retryable, expired.LeftForPlayer);
        Assert.Equal(StepKind.AskUser, StepRules.DuringTransport(d.LinkEventFor(request, null), inCutscene: false));
        Assert.Equal(StepKind.AskUser, StepRules.DuringTransport(d.LinkEventFor(request, null), inCutscene: true));

        d.Go(Request(w.At, link.To), Zone, w.T);
        Assert.NotEqual(request, d.ActiveRequest);
        Assert.Null(StepRules.DuringTransport(d.LinkEventFor(request, null), inCutscene: false));
        Assert.Null(StepRules.DuringTransport(d.LinkEventFor(d.ActiveRequest, null), inCutscene: false));
    }

    [Fact]
    public void ALoadingScreenOutsideALinkStillEndsTheTrip()
    {
        var w = new World();
        var d = Walking(w, new Vector3(0, 0, 30));
        w.Step(d);
        w.Step(d, w.See(loading: true));
        Assert.False(d.Busy);
        Assert.True(d.Failure!.Retryable);
    }

    [Fact]
    public void DuringALinkAKnockOutARefusalOrAnotherPluginStillEndTheTrip()
    {
        foreach (var seen in new Func<World, NavWorld>[]
                 {
                     w => w.See(knockedOut: true),
                     w => w.See(refusal: new NavFailure("The character is crafting.", Retryable: true)),
                     w => w.See(input: InputSeen.Other),
                 })
        {
            var w = new World();
            var d = AtTheShard(w);
            w.Step(d, seen(w));
            Assert.False(d.Busy);
        }
    }

    [Fact]
    public void AnotherRiseIsANewTripNotTheSameOrAReaim()
    {
        // A main crystal's walk counts as there 5 yalms below it; a walk to the same spot with the usual 3 isn't that trip, either way.
        var world = new World();
        var goal = 30 * Vector3.UnitZ;
        var driver = new TripDriver(seed: 1);
        var crystal = Request(world.At, goal, 6) with { Rise = 5 };
        driver.Go(crystal, Zone, world.T);
        driver.Planned(Walk(world.At, goal), world.T);
        Assert.True(world.Step(driver).Move);
        var usual = crystal with { From = world.At, Rise = TripPlanner.BesideRise };
        Assert.Equal(GoResult.Started, driver.Go(usual, Zone, world.T).Result);
        Assert.Equal(TripPlanner.BesideRise, driver.Trip!.Request.Rise);
        driver.Planned(Walk(world.At, goal), world.T);
        Assert.True(world.Step(driver).Move);
        Assert.Equal(GoResult.Started, driver.Go(usual with { From = world.At, Rise = 5 }, Zone, world.T).Result);
        Assert.Equal(5f, driver.Trip!.Request.Rise);
    }

    [Fact]
    public void APlanForAnOlderGoalReachesTheLatestOnlyAsThePlannerJudgesArrival()
    {
        var goal = new Vector3(0, 0, 30);
        TripPlan WalkTo(Vector3 end) => Walk(Vector3.Zero, end);
        TripPlan FlyTo(Vector3 end) => new([new TripLeg(LegKind.Fly, [Vector3.Zero, end])], false, "", null);
        var latest = Request(Vector3.Zero, goal, 5);
        // A walk: within the range across and 3 yalms up or down (not a straight line of the two together).
        Assert.True(TripDriver.ReachesLatest(WalkTo(goal + new Vector3(4.8f, 2, 0)), latest));
        Assert.False(TripDriver.ReachesLatest(WalkTo(goal + new Vector3(5.8f, 0, 0)), latest));
        Assert.False(TripDriver.ReachesLatest(WalkTo(goal + new Vector3(0, 4, 0)), latest));
        // With the request's own allowance (a main crystal): 4 below counts.
        Assert.True(TripDriver.ReachesLatest(WalkTo(goal + new Vector3(4.8f, -4, 0)), latest with { Rise = 5 }));
        // A flight that doesn't land: within the range in a straight line, at least Beside.
        var near = Request(Vector3.Zero, goal, 1);
        Assert.True(TripDriver.ReachesLatest(FlyTo(goal + new Vector3(0, 1.2f, 0)), near));
        Assert.False(TripDriver.ReachesLatest(FlyTo(goal + new Vector3(0, 2.5f, 0)), near));
    }

    [Fact]
    public void TwoRefusedTakeOffsReachTravelAsALaunchFailureOnly()
    {
        var goal = new Vector3(0, 0, 100);
        var driver = new TripDriver();
        driver.Go(new TripRequest(Vector3.Zero, goal, 1, true, true, true, false, false), Zone, 0);
        driver.Planned(new TripPlan([new TripLeg(LegKind.Fly, [Vector3.Zero, goal])], false, "", null), 0);
        for (double t = 0; t < 30 && driver.Busy; t += Frame)
            driver.Tick(new NavWorld(new TripSense(t, Vector3.Zero, 0, Mounted: true, Flying: false, Diving: false, Busy: false), Zone));
        Assert.False(driver.Busy);
        Assert.True(driver.Failure!.TakeOffRefused, driver.Failure.Text);
        Assert.False(driver.Failure.LandingRefused);
        Assert.False(driver.Failure.NoHeadway);
        Assert.False(driver.Failure.Retryable);
    }

    [Fact]
    public void TwoRefusedLandingsAskForAirRecoveryOnly()
    {
        var spot = new Vector3(0, 0, 50);
        var hover = spot + new Vector3(0, TripPlanner.Hover, 0);
        var driver = new TripDriver();
        driver.Go(new TripRequest(hover, spot, 1, true, true, true, true, false), Zone, 0);
        var plan = new TripPlan([new TripLeg(LegKind.Fly, [hover, hover], AirMode.Fly, Land: true)], false, "", null);
        driver.Planned(plan, 0);
        for (double t = 0; t < 60 && driver.Busy; t += Frame)
        {
            var order = driver.Tick(new NavWorld(new TripSense(t, hover, 0, Mounted: true, Flying: true, Diving: false, Busy: false), Zone));
            if (order.Plan != null) driver.Planned(plan, t);
        }
        Assert.False(driver.Busy);
        Assert.True(driver.Failure!.LandingRefused, driver.Failure.Text);
        Assert.False(driver.Failure.NoHeadway);
        Assert.False(driver.Failure.Retryable);
    }

    [Fact]
    public void ALandingTheGameRefusedIsHandedToTheNextTripToTheSamePlaceOnly()
    {
        // The crafter's own way down after a trip that couldn't land asks for the ground under the mount: the same spot.
        var spot = new Vector3(0, 0, 50);
        var hover = spot + new Vector3(0, TripPlanner.Hover, 0);
        TripRequest Flying(Vector3 to) => new(hover, to, 1f, MayFly: true, MayMount: true, Mounted: true, Flying: true, Diving: false);
        var driver = new TripDriver();
        driver.Go(Flying(spot), Zone, 0);
        driver.Planned(new TripPlan(new[] { new TripLeg(LegKind.Fly, new[] { hover, hover }, AirMode.Fly, Land: true) }, false, "", null), 0);
        var t = 0.0;
        while (t < 30 && driver.Trip is { Phase: not TripPhase.Replanning })
        {
            driver.Tick(new NavWorld(new TripSense(t, hover, 0, Mounted: true, Flying: true, Diving: false, Busy: false), Zone));
            t += Frame;
        }
        Assert.Equal(TripPhase.Replanning, driver.Trip!.Phase);
        driver.Stop(now: t);

        driver.Go(Flying(spot + new Vector3(0.8f, 0, 0)), Zone, t);
        Assert.Equal(spot, driver.Trip!.Variation.RefusedBefore);
        driver.Stop(now: t);
        driver.Go(Flying(spot + new Vector3(40, 0, 0)), Zone, t);
        Assert.Null(driver.Trip!.Variation.RefusedBefore);
        driver.Stop(now: t);
        driver.Go(Flying(spot), Zone + 1, t);
        Assert.Null(driver.Trip!.Variation.RefusedBefore);
    }

    /// <summary>One trip to <paramref name="first"/> on which the game refuses the landing there and the one tried next at <paramref name="second"/>.</summary>
    private static double RefusedAtBoth(TripDriver driver, Vector3 first, Vector3 second, Vector3? goal = null)
    {
        var over = new Vector3(0, TripPlanner.Hover, 0);
        TripPlan DownAt(Vector3 spot) => new([new TripLeg(LegKind.Fly, [spot + over, spot + over], AirMode.Fly, Land: true)], false, "", null);
        var at = first + over;
        driver.Go(new TripRequest(at, goal ?? first, 1, true, true, true, true, false), Zone, 0);
        driver.Planned(DownAt(first), 0);
        var t = 0.0;
        for (; t < 60 && driver.Busy; t += Frame)
        {
            var order = driver.Tick(new NavWorld(new TripSense(t, at, 0, Mounted: true, Flying: true, Diving: false, Busy: false), Zone));
            if (order.Plan == null) continue;
            at = second + over;
            driver.Planned(DownAt(second), t);
        }
        Assert.True(driver.Failure!.LandingRefused, driver.Failure.Text);
        return t;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BothLandingsRefusedOnOneTripAreKeptAwayFromOnTheNext(bool kept)
    {
        var (first, second) = (new Vector3(0, 0, 50), new Vector3(6, 0, 50));
        var store = kept ? new RefusedLandings() : null;
        var driver = new TripDriver(refusals: store, unixSeconds: () => 1000);
        var t = RefusedAtBoth(driver, first, second);
        if (store != null) Assert.Equal(2, store.Count);

        TripRequest Again(Vector3 to) => new(first, to, 1, true, true, true, true, false);
        driver.Go(Again(first), Zone, t);
        Assert.Equal(first, driver.Trip!.Variation.RefusedBefore);
        Assert.Equal([second], driver.Trip.Variation.RefusedKnown);
        driver.Stop(now: t);
        // Another place, or another zone: neither says anything there.
        driver.Go(Again(first + new Vector3(40, 0, 0)), Zone, t);
        Assert.Null(driver.Trip!.Variation.RefusedKnown);
        driver.Stop(now: t);
        driver.Go(Again(first), Zone + 1, t);
        Assert.Null(driver.Trip!.Variation.RefusedKnown);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AStrictLandingTheGameRefusedIsKeptAwayFromByTheOrdinaryTripAfterIt(bool onTheGoal)
    {
        // A vista's flight into its area, or onto its point, refused twice: the ordinary trip that follows lands elsewhere at once.
        var (goal, spot) = (new Vector3(0, 0, 50), onTheGoal ? new Vector3(0, 0, 50) : new Vector3(3, 0, 50));
        var over = spot + new Vector3(0, TripPlanner.Hover, 0);
        var driver = new TripDriver();
        var strict = new TripRequest(over, goal, 1, true, true, true, true, false) { LandOnGoal = onTheGoal };
        if (!onTheGoal) strict = strict with { LandIn = new LandingArea(goal, new Vector3(6, 2, 6), 0, Cylinder: false) };
        driver.Go(strict, Zone, 0);
        driver.Planned(new TripPlan([new TripLeg(LegKind.Fly, [over, over], AirMode.Fly, Land: true)], false, "", null), 0);
        var t = 0.0;
        for (; t < 60 && driver.Busy; t += Frame)
            driver.Tick(new NavWorld(new TripSense(t, over, 0, Mounted: true, Flying: true, Diving: false, Busy: false), Zone));
        Assert.True(driver.Failure!.LandingRefused, driver.Failure.Text);

        driver.Go(new TripRequest(over, goal, 4, true, true, true, true, false), Zone, t);

        Assert.Equal(spot, driver.Trip!.Variation.RefusedBefore);
    }

    [Theory]
    [InlineData(6)]
    [InlineData(11)]
    [InlineData(25)]
    public void TheSecondLandingRefusedIsKeptAwayFromHoweverFarFromTheGoalItWas(float away)
    {
        var (first, second) = (new Vector3(0, 0, 50), new Vector3(away, 0, 50));
        var driver = new TripDriver();
        var t = RefusedAtBoth(driver, first, second);
        driver.Go(new TripRequest(first, first, 1, true, true, true, true, false), Zone, t);
        Assert.Equal(first, driver.Trip!.Variation.RefusedBefore);
        Assert.Equal([second], driver.Trip.Variation.RefusedKnown);
    }

    [Theory]
    [InlineData(12, 18)]
    [InlineData(20, 26)]
    [InlineData(15, 9)]
    [InlineData(60, 70)]
    public void LandingsRefusedFarFromTheGoalAreKeptAwayFromOnTheNextTripThere(float firstAway, float secondAway)
    {
        // A goal inside a building: the landings tried for it lie outside, further off than a spot asked for again by itself.
        var goal = new Vector3(0, 0, 50);
        var (first, second) = (goal + new Vector3(firstAway, 0, 0), goal + new Vector3(secondAway, 0, 0));
        var driver = new TripDriver();
        var t = RefusedAtBoth(driver, first, second, goal);
        driver.Go(new TripRequest(first, goal, 1, true, true, true, true, false), Zone, t);
        Assert.Equal(first, driver.Trip!.Variation.RefusedBefore);
        Assert.Equal([second], driver.Trip.Variation.RefusedKnown);
        driver.Stop(now: t);
        // Another place, far from both, isn't told.
        driver.Go(new TripRequest(first, goal - new Vector3(40, 0, 0), 1, true, true, true, true, false), Zone, t);
        Assert.Null(driver.Trip!.Variation.RefusedBefore);
        Assert.Null(driver.Trip.Variation.RefusedKnown);
    }

    [Fact]
    public void TheSameLandingRefusedTwiceOnOneTripCountsOnce()
    {
        // One bad moment (lag, a player standing there) refuses both tries: that alone doesn't rule the spot out for days.
        var spot = new Vector3(0, 0, 50);
        var store = new RefusedLandings();
        RefusedAtBoth(new TripDriver(refusals: store, unixSeconds: () => 1000), spot, spot + new Vector3(0.3f, 0, 0));
        Assert.Equal(1, store.Count);
        Assert.Empty(store.Near(Zone, spot, 40, 1000));
    }

    // The way kept for a node seen where its marker is: what still has to be worked out again.
    private static GoResult NodeSeen(Vector3 wayEnd, Vector3 node)
    {
        var (driver, marker) = TowardsNode(Walk(Vector3.Zero, wayEnd), NodeMarker);
        return driver.Go(Seen(marker, node), Zone, Frame).Result;
    }

    [Fact]
    public void ANodeSeenWellAboveItsMarkerOrTheEndOfTheWayIsSearchedFor()
    {
        Assert.Equal(GoResult.Same, NodeSeen(NodeMarker, NodeMarker + 1.5f * Vector3.UnitY));
        // Straight above the marker, within what a walk may end below its goal: still another place than the marker's.
        Assert.Equal(GoResult.Retargeted, NodeSeen(NodeMarker, NodeMarker + 2.5f * Vector3.UnitY));
        // Near the marker, but the way ends too far below the node.
        Assert.Equal(GoResult.Retargeted, NodeSeen(NodeMarker - 2 * Vector3.UnitY, NodeMarker + 1.5f * Vector3.UnitY));
    }

    [Fact]
    public void NoWayIsKeptWhileAnotherIsBeingWorkedOut()
    {
        var goal = 60 * Vector3.UnitZ;
        var asked = Request(Vector3.Zero, goal, 5);
        var trip = new Trip(asked, 7, null);
        trip.Planned(Walk(Vector3.Zero, goal), 0);
        trip.Tick(new TripSense(0, Vector3.Zero, 0, false, false, false, false));
        Assert.True(trip.KeepWayFor(asked with { To = goal + Vector3.UnitX }));
        Assert.True(trip.Retarget(goal + 4 * Vector3.UnitX, 5));
        Assert.False(trip.KeepWayFor(asked with { To = goal + 4 * Vector3.UnitX }));
    }

    [Fact]
    public void OnlyAWayThatEndsInReachSaysItWasKeptWhenTheNewSearchFails()
    {
        var goal = 40 * Vector3.UnitZ;
        TripSense Feet(double t, Vector3 at, byte state = 0) => new(t, at, 0, false, false, false, false, MoveState: state);
        var walk = new Trip(Request(Vector3.Zero, goal, 5), 7, null);
        walk.Planned(Walk(Vector3.Zero, goal), 0);
        walk.Tick(Feet(0, Vector3.Zero));
        Assert.False(walk.KeptItsWay);
        Assert.True(walk.Retarget(goal + 4 * Vector3.UnitX, 5));
        walk.Planned(TripPlan.Fail("no way there"), .1);
        Assert.True(walk.KeptItsWay);
        Assert.False(walk.Over);

        // The way kept earlier says nothing about the next answer: out of its reach, the trip ends.
        Assert.True(walk.Retarget(goal + 30 * Vector3.UnitX, 5));
        walk.Planned(TripPlan.Fail("no way there"), .2);
        Assert.True(walk.Over);
        Assert.False(walk.KeptItsWay);

        // Falling off a ledge the answer isn't looked at: the way is worked out again after the landing, whatever it was.
        Vector3 edge = new(0, 0, 10), below = new(0, -2, 11.5f);
        goal = new(0, -2, 40);
        var fall = new Trip(new TripRequest(Vector3.Zero, goal, 1, false, true, false, false, false), 7, null);
        fall.Planned(new TripPlan([new TripLeg(LegKind.Walk, [Vector3.Zero, edge, below, goal], Drop: 1)], false, "", null), 0);
        for (var i = 0; i <= 20; i++) fall.Tick(Feet(i / 12d, i * .5f * Vector3.UnitZ));
        fall.Tick(Feet(1.7, new Vector3(0, -.1f, 10.3f), 2));
        fall.Tick(Feet(1.75, new Vector3(0, -.5f, 10.5f), 4));
        Assert.True(fall.Retarget(goal + 300 * Vector3.UnitX, 1));
        fall.Planned(TripPlan.Fail("no way there"), 1.8);
        Assert.False(fall.Over);
        Assert.False(fall.KeptItsWay);
    }
}
