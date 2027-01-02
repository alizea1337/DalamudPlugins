using System;
using System.Numerics;
using Provenance.Core.Logic.Nav.Maps;
using Provenance.Core.Logic.Nav.Move;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

public class TravelLegTests
{
    [Fact]
    public void AScenePreservesTheRemainingTripTimeButDoesNotExtendATeleportAlreadySent()
    {
        var start = DateTime.UnixEpoch;
        var resume = start.AddMinutes(2);
        var step = start.AddSeconds(12);
        var walk = start.AddMinutes(1);
        Assert.Equal((resume.AddSeconds(12), resume.AddMinutes(1)), TravelLeg.ResumeDeadlines(step, walk, false, start, resume));
        Assert.Equal((step, resume.AddMinutes(1)), TravelLeg.ResumeDeadlines(step, walk, true, start, resume));
        Assert.Equal((start, start), TravelLeg.ResumeDeadlines(start, start, false, start, resume));
    }

    [Fact]
    public void FailingToWalkOutOfCoverOrReachASavedLandingDoesNotRuleOutTheTarget()
    {
        var leg = new TravelLeg();
        var failure = new NavFailure("No way there", MapAnswer: true);
        leg.Issued(1, Vector3.One, RouteFloor.Exact);
        Assert.Same(failure, leg.DestinationRefusal(failure, exactLanding: false));
        leg.Issued(2, null, RouteFloor.Exact);
        Assert.Null(leg.DestinationRefusal(failure, exactLanding: false));
        leg.Issued(3, Vector3.Zero, RouteFloor.Exact);
        Assert.Null(leg.DestinationRefusal(failure, exactLanding: true));
        leg.Issued(4, Vector3.One, RouteFloor.Exact);
        Assert.Same(failure, leg.DestinationRefusal(failure, exactLanding: false));
    }

    [Fact]
    public void ATripIntoAnAreaHasArrivedWhereverItIsDownInsideItHoweverFarFromTheGoal()
    {
        var area = new LandingArea(new Vector3(100, 20, 50), new Vector3(6, 2, 3), 0, Cylinder: false);
        var farEnd = new Vector3(105, 20, 50);
        var goal = new Vector3(95, 20, 50);
        Assert.False(TravelLeg.Arrives(farEnd, goal, 1f, 3f, toEndSpot: false));
        Assert.True(TravelLeg.ArrivesIn(area, farEnd, inFlight: false, ownLanding: false));

        // In the air inside it the landing is still to come, and a trip that is just setting down has its own say first.
        Assert.False(TravelLeg.ArrivesIn(area, farEnd, inFlight: true, ownLanding: false));
        Assert.False(TravelLeg.ArrivesIn(area, farEnd, inFlight: false, ownLanding: true));
        // Beside it, and on the ground under it.
        Assert.False(TravelLeg.ArrivesIn(area, new Vector3(107, 20, 50), inFlight: false, ownLanding: false));
        Assert.False(TravelLeg.ArrivesIn(area, new Vector3(105, 12, 50), inFlight: false, ownLanding: false));
    }

    [Fact]
    public void ATripThatHasToComeDownFirstIsNotThereWhileItHoversWithoutAWay()
    {
        // Over the landing the game refused, three yalms from the goal: for this trip the way down elsewhere comes first.
        Assert.False(TravelLeg.MayArrive(downFirst: true, inFlight: true, hasAWay: false));
        Assert.True(TravelLeg.MayArrive(downFirst: true, inFlight: true, hasAWay: true));
        Assert.True(TravelLeg.MayArrive(downFirst: true, inFlight: false, hasAWay: false));
        // Every other trip: as ever.
        Assert.True(TravelLeg.MayArrive(downFirst: false, inFlight: true, hasAWay: false));
    }

    [Fact]
    public void AlternateLaunchWalkAllowsSixSecondsButEndsAsSoonAsNavigationStops()
    {
        var start = DateTime.UnixEpoch;
        Assert.True(TravelLeg.WaitForLaunchWalk(true, start, start.AddSeconds(5.9)));
        Assert.False(TravelLeg.WaitForLaunchWalk(true, start, start.AddSeconds(6)));
        Assert.False(TravelLeg.WaitForLaunchWalk(false, start, start.AddSeconds(1)));
    }

    [Fact]
    public void OnlyANearbyRaisedTargetMayBeCheckedFromBelowAfterTheWalk()
    {
        static bool Check(float rise, NavFailure? failure = null) =>
            TravelLeg.CheckFromBelow(Vector3.Zero, new(3, rise, 0), 2, failure);
        Assert.True(Check(4));
        Assert.True(Check(4, new("no stairs", MapAnswer: true)));
        Assert.False(Check(4, new("stop", ByPlayer: true)));
        Assert.False(Check(4, new("wait", Retryable: true)));
        Assert.False(Check(-4));
        Assert.False(Check(2));
        Assert.False(Check(5));
    }

    [Fact]
    public void AnNpcWithNoGroundNearItIsAskedForOnceMoreFromTheReachOfATalk()
    {
        var off = new NavFailure("no ground near it", MapAnswer: true) { GoalOffGround = true };
        Assert.True(TravelLeg.AskWider(off, asked: 2, talkTarget: true));
        // The wider walk was the last word: not asked a second time.
        Assert.False(TravelLeg.AskWider(off, asked: 5.5f, talkTarget: true));
        // A bare spot, a crystal or a target not in view: nobody to talk to from there.
        Assert.False(TravelLeg.AskWider(off, asked: 2, talkTarget: false));
        // Ground of its own that isn't joined to the way: a start from the aetheryte may get right up to it.
        Assert.False(TravelLeg.AskWider(off with { GoalOffGround = false }, asked: 2, talkTarget: true));
        Assert.False(TravelLeg.AskWider(off with { ByPlayer = true }, asked: 2, talkTarget: true));
        Assert.False(TravelLeg.AskWider(off with { Retryable = true }, asked: 2, talkTarget: true));
    }

    [Theory]
    [InlineData(128, 129, 128, true)]  // Limsa: already on the Upper Decks
    [InlineData(129, 129, 128, false)] // still approaching the main crystal
    [InlineData(132, 129, 128, false)] // teleport to the crystal still needed
    [InlineData(128, 128, 128, false)] // shortcut inside the zone
    [InlineData(0, 129, 128, false)]
    public void SkipOnlyTheCrystalLeftBehindAfterCrossingZones(uint here, uint crystal, uint destination, bool skip)
        => Assert.Equal(skip, TravelLeg.SkipCrystal(here, crystal, destination));

    [Theory]
    [InlineData("worker", true)]
    [InlineData("completion", true)]
    [InlineData("coverage", true)]
    [InlineData("worker", false)]
    public void TravelRetriesAMapRevisionRetryThatReachesItsDeadline(string expiry, bool current)
    {
        var driver = new TripDriver();
        var leg = new TravelLeg();
        var request = new TripRequest(Vector3.Zero, 30 * Vector3.UnitZ, 1, false, false, false, false, false);
        driver.Go(request, 132, 0);
        var id = driver.ActiveRequest;
        var window = driver.Trip!.InitialPlanWindow;
        leg.Issued(id, request.To, request.Floor);
        Assert.Equal(RoutePlanStep.Wait, driver.CheckPlanWindow(ref window, RouteCoverage.MissingTiles, 19, null, 50, out _));
        Assert.Equal(RoutePlanStep.Plan, driver.CheckPlanWindow(ref window, RouteCoverage.MissingTiles, 20, null, 51, out _));
        leg.ObserveRoute(id, false, true, request.From, DateTime.UnixEpoch.AddSeconds(20));
        var pending = TripPlan.Fail("Still building the ground.", retryable: true) with { NeedsTiles = true };
        Assert.Equal(MapQueryAction.Retry, window.ReviewMap(current, true, current ? pending : null, 31.5));
        switch (expiry)
        {
            case "worker": driver.PlanningExpired(35, window); break;
            case "completion": Assert.False(driver.PlannedFor(request, pending, window, 35, out _, inAir: false)); break;
            case "coverage": Assert.Equal(RoutePlanStep.TimedOut, driver.CheckPlanWindow(ref window, RouteCoverage.Covered, 35, null, 99, out _)); break;
        }
        Assert.True(driver.Failure?.MapExpiredFor(id));
        Assert.Equal(TravelMapStep.Retry, leg.MapStep(driver.ActiveRequest, false, false, driver.Failure!.MapRequest,
            request.To, request.Floor, TravelLeg.ReissueEvery));
        Assert.False(leg.Stalled(request.From, DateTime.UnixEpoch.AddSeconds(35), TimeSpan.FromSeconds(8), out _));
    }

    [Fact]
    public void VerificationFinishingLateCannotReleaseAZeroBudgetRevisionRetry()
    {
        var driver = new TripDriver();
        var request = new TripRequest(Vector3.Zero, 30 * Vector3.UnitZ, 1, false, false, false, false, false);
        driver.Go(request, 132, 0);
        var id = driver.ActiveRequest;
        var window = driver.Trip!.InitialPlanWindow;
        Assert.Equal(MapQueryAction.Retry, window.ReviewMap(false, true, null, 31.5));
        Assert.Equal(RoutePlanStep.TimedOut, driver.CheckPlanWindow(ref window, RouteCoverage.Covered, 34.6, null, 100, out _));
        Assert.True(driver.Failure?.MapExpiredFor(id));
    }

    [Fact]
    public void ARevisionChangeWithLessThanASecondForTheRetryPublishesTheTileFailure()
    {
        var driver = new TripDriver();
        var request = new TripRequest(Vector3.Zero, 30 * Vector3.UnitZ, 1, false, false, false, false, false);
        driver.Go(request, 132, 0);
        var id = driver.ActiveRequest;
        var window = driver.Trip!.InitialPlanWindow;
        var pending = TripPlan.Fail("Still building the ground.", retryable: true) with { NeedsTiles = true };
        Assert.Equal(MapQueryAction.Publish, window.ReviewMap(true, true, pending, 34));
        Assert.True(driver.PlannedFor(request, pending, window, 34, out _, inAir: false));
        Assert.True(driver.Failure?.MapExpiredFor(id));
        Assert.Equal(MapQueryAction.Expire, window.ReviewMap(false, true, null, 34));
    }

    [Theory]
    [InlineData((int)RouteCoverage.Unverified, false)]
    [InlineData((int)RouteCoverage.Unverified, true)]
    [InlineData((int)RouteCoverage.MissingTiles, false)]
    [InlineData((int)RouteCoverage.Covered, false)]
    public void ReachingTheMarkerBeforeTheNewRouteLetsTravelAskAgainForTheSeenNpc(int coverageValue, bool expire)
    {
        var coverage = (RouteCoverage)coverageValue;
        var driver = new TripDriver();
        var leg = new TravelLeg();
        var marker = 30 * Vector3.UnitZ;
        var npc = marker + 8 * Vector3.UnitX;
        var request = new TripRequest(Vector3.Zero, marker, 1, false, false, false, false, false) { Floor = RouteFloor.Nearby };
        driver.Go(request, 132, 0);
        leg.Issued(driver.ActiveRequest, marker, request.Floor);
        driver.Planned(new TripPlan([new TripLeg(LegKind.Walk, [Vector3.Zero, marker])], false, "", null), 0);
        Assert.True(leg.FollowsMarker(driver.ActiveRequest));
        var seen = request with { From = marker - Vector3.UnitZ, To = npc, Floor = RouteFloor.Exact };
        Assert.Equal(GoResult.Retargeted, driver.Go(seen, 132, 1).Result);
        var trip = driver.Trip!;
        var owner = trip.Request;
        var id = driver.ActiveRequest;
        leg.Issued(id, npc, seen.Floor);
        var window = RoutePlanWindow.ForTrip(trip, 1);
        driver.CheckPlanWindow(ref window, coverage, 1, null, 50, out _);
        var now = expire ? 21 : 2;
        if (expire)
            Assert.Equal(RoutePlanStep.MapExpired, driver.CheckPlanWindow(ref window, coverage, now, null, 50, out _));
        driver.Tick(new NavWorld(new TripSense { Time = now, Position = marker }, 132));

        var failure = Assert.IsType<NavFailure>(driver.Failure);
        Assert.True(failure.Retryable);
        Assert.Null(driver.Short);
        var mapRetry = coverage != RouteCoverage.Covered;
        Assert.Equal(mapRetry ? id : null, failure.MapRequest);
        Assert.Equal(mapRetry ? TravelMapStep.Retry : TravelMapStep.Continue,
            leg.MapStep(driver.ActiveRequest, false, false, failure.MapRequest, npc, seen.Floor, TravelLeg.ReissueEvery));
        Assert.Equal(GoResult.Started, driver.Go(seen with { From = marker }, 132, now + 1).Result);
        Assert.Equal(npc, driver.Trip!.Request.To);
        Assert.NotEqual(id, driver.ActiveRequest);
        Assert.False(driver.PlannedFor(owner, new TripPlan([], false, "", null), window, now + 1, out _, inAir: false));
    }

    [Fact]
    public void ThePendingEnemyMovesMoreThanAYalmAndWaitsForTheReissueInterval()
    {
        var leg = new TravelLeg();
        var start = 30 * Vector3.UnitZ;
        leg.Issued(1, start, RouteFloor.Exact);
        TravelMapStep Observe(ulong id, float offset, int millisecondsSinceIssue) =>
            leg.MapStep(id, true, true, null, start + offset * Vector3.UnitX, RouteFloor.Exact,
                TimeSpan.FromMilliseconds(millisecondsSinceIssue));
        Assert.Equal(TravelMapStep.Wait, Observe(1, 0.3f, 260));
        Assert.Equal(TravelMapStep.Wait, Observe(1, 1, 300));
        Assert.Equal(TravelMapStep.UpdateGoal, Observe(1, 1.5f, 310));
        leg.Issued(2, start + 1.5f * Vector3.UnitX, RouteFloor.Exact);
        Assert.Equal(TravelMapStep.Wait, Observe(2, 3, 10));
        Assert.Equal(TravelMapStep.Wait, Observe(2, 4, 249));
        Assert.Equal(TravelMapStep.UpdateGoal, Observe(2, 5, 250));
    }

    [Fact]
    public void TravelUpdatesTheEnemyOnThePendingRequestUntilItsOriginalDeadline()
    {
        var leg = new TravelLeg();
        var driver = new TripDriver();
        var request = new TripRequest(Vector3.Zero, 30 * Vector3.UnitZ, 1, false, false, false, false, false);
        driver.Go(request, 132, 0);
        leg.Issued(driver.ActiveRequest, request.To, RouteFloor.Exact);
        foreach (var now in new[] { 4, 9, 14, 19 })
        {
            var live = request.To + 5 * Vector3.UnitX;
            Assert.Equal(TravelMapStep.UpdateGoal,
                leg.MapStep(driver.ActiveRequest, true, true, null, live, RouteFloor.Exact, TravelLeg.ReissueEvery));
            request = request with { To = live };
            driver.Go(request, 132, now, waitingForMap: true);
            leg.Issued(driver.ActiveRequest, live, RouteFloor.Exact);
        }
        Assert.Equal(RoutePlanStep.Plan, driver.Trip!.InitialPlanWindow.Decide(RouteCoverage.MissingTiles, 20));
        Assert.Equal(new Vector3(20, 0, 30), driver.Trip.Request.To);
        Assert.Equal(TravelMapStep.Continue, leg.MapStep(null, false, false, null, request.To, RouteFloor.Exact, TravelLeg.ReissueEvery));
    }

    [Fact]
    public void ThePartialMapQueryKeepsItsDeadlineWhenTheEnemyComesIntoView()
    {
        var leg = new TravelLeg();
        var driver = new TripDriver();
        var guess = new Vector3(15, 0, 40);
        var request = new TripRequest(Vector3.Zero, guess, 2, false, false, false, false, false) { Floor = RouteFloor.Nearby };
        driver.Go(request, 132, 0);
        var trip = driver.Trip!;
        leg.Issued(driver.ActiveRequest, guess, request.Floor);
        Assert.Equal(RoutePlanStep.Plan, trip.InitialPlanWindow.Decide(RouteCoverage.MissingTiles, 20));
        var floor = guess + 12 * Vector3.UnitY;
        trip.UpdatePlanningRequest(request with { To = floor });
        Assert.Equal(TravelMapStep.Continue, leg.MapStep(driver.ActiveRequest, false, true, null, guess, RouteFloor.Nearby, TravelLeg.ReissueEvery));
        var enemy = floor + Vector3.UnitX;
        Assert.Equal(TravelMapStep.UpdateGoal, leg.MapStep(driver.ActiveRequest, false, true, null, enemy, RouteFloor.Exact, TravelLeg.ReissueEvery));
        request = request with { To = enemy, Floor = RouteFloor.Exact };
        Assert.Equal(GoResult.Retargeted, driver.Go(request, 132, 21).Result);
        Assert.Same(trip, driver.Trip);
        Assert.Equal(RoutePlanStep.Plan, driver.Trip!.InitialPlanWindow.Decide(RouteCoverage.MissingTiles, 21));
        leg.Issued(driver.ActiveRequest, enemy, RouteFloor.Exact);
        Assert.Equal(TravelMapStep.Continue, leg.MapStep(driver.ActiveRequest, false, true, null, enemy + Vector3.UnitX, RouteFloor.Exact, TravelLeg.ReissueEvery));
        Assert.Equal(TravelMapStep.UpdateGoal, leg.MapStep(driver.ActiveRequest, false, true, null, enemy + 4 * Vector3.UnitX, RouteFloor.Exact, TravelLeg.ReissueEvery));
    }

    [Fact]
    public void ClimbingAboveAnUnresolvedMarkerDoesNotReplaceItsPendingRequest()
    {
        var leg = new TravelLeg();
        var issued = new Vector3(30, 2, 20);
        var higher = issued + 12 * Vector3.UnitY;
        leg.Issued(7, issued, RouteFloor.Nearby);
        Assert.Equal(TravelMapStep.Wait, leg.MapStep(7, true, true, null, higher, RouteFloor.Nearby, TravelLeg.ReissueEvery));
        Assert.Equal(TravelMapStep.Continue, leg.MapStep(7, false, true, null, higher, RouteFloor.Nearby, TravelLeg.ReissueEvery));
        Assert.Equal(TravelMapStep.UpdateGoal, leg.MapStep(7, true, true, null, higher + 2 * Vector3.UnitX, RouteFloor.Nearby, TravelLeg.ReissueEvery));
        leg.Issued(8, issued, RouteFloor.Exact);
        Assert.Equal(TravelMapStep.UpdateGoal, leg.MapStep(8, true, true, null, higher, RouteFloor.Exact, TravelLeg.ReissueEvery));
    }

    [Fact]
    public void AnUnresolvedLegKeepsItsIssuedHeightWhenTheCharacterTakesOff()
    {
        var leg = new TravelLeg();
        var issued = new Vector3(30, 2, 20);
        var atCruiseHeight = issued + 18 * Vector3.UnitY;
        leg.Issued(7, issued, RouteFloor.Nearby);
        Assert.False(leg.GoalMoved(issued, atCruiseHeight, RouteFloor.Nearby, 3));
        Assert.True(leg.GoalMoved(issued, atCruiseHeight + 4 * Vector3.UnitX, RouteFloor.Nearby, 3));
        Assert.Equal(issued, leg.MarkerHint(7, atCruiseHeight));
        Assert.Equal(atCruiseHeight, leg.MarkerHint(8, atCruiseHeight));
        Assert.Null(leg.GroundFor(7));
        Assert.Equal(issued, leg.MarkerArrival(7, false, false, atCruiseHeight, null));
        Assert.Equal(issued, leg.MarkerArrival(null, false, true, atCruiseHeight, null));
        Assert.Null(leg.MarkerArrival(8, false, false, atCruiseHeight, null));
        var resolved = issued + 10 * Vector3.UnitY;
        Assert.Equal(resolved, leg.GroundFor(7, resolved));
        Assert.Equal(resolved, leg.MarkerArrival(7, false, false, atCruiseHeight, null));
        Assert.Equal(issued, leg.MarkerHint(7, atCruiseHeight));
        Assert.True(leg.GoalMoved(resolved, atCruiseHeight, RouteFloor.Exact, 3));
    }

    [Fact]
    public void TheFloorOfANodeWithOnlyXZIsPinnedWhenTheDestinationTileArrives()
    {
        var leg = new TravelLeg();
        var guess = new Vector3(12, 0, 40);
        leg.Issued(1, guess, RouteFloor.Nearby);
        Assert.Null(leg.GroundFor(1));
        var higher = guess + 12 * Vector3.UnitY;
        Assert.Equal(higher, leg.GroundFor(1, higher));
        Assert.Equal(higher, leg.GroundFor(1, guess));
        Assert.Null(leg.GroundFor(2, guess));
        Assert.False(TravelLeg.InArrivalRange(guess, higher, 2, 10));
        Assert.True(TravelLeg.InArrivalRange(higher, higher, 2, 10));
    }

    [Fact]
    public void ANearbyMarkerArrivesAtItsVerifiedProjectionOrUsesTheGuessAfterAPartialRoute()
    {
        var leg = new TravelLeg();
        var me = Vector3.Zero;
        var guess = Vector3.UnitX;
        var floor = new Vector3(6, 0, 0);
        Assert.Null(leg.MarkerArrival(null, false, false, guess, null));
        Assert.Equal(floor, leg.MarkerArrival(null, false, false, guess, floor));
        Assert.False(TravelLeg.InArrivalRange(me, floor, 2, 10));
        Assert.True(TravelLeg.InArrivalRange(floor, floor, 2, 10));
        leg.Issued(7, guess, RouteFloor.Nearby);
        Assert.Null(leg.MarkerArrival(7, true, false, guess, null));
        Assert.Equal(guess, leg.MarkerArrival(7, false, false, guess, null));
        Assert.Equal(guess, leg.MarkerArrival(null, false, true, guess, null));
        Assert.Null(leg.MarkerArrival(8, false, false, guess, null));
    }

    [Fact]
    public void ANewlyAcceptedPartialRouteCanRetargetAfterALongQuery()
    {
        var leg = new TravelLeg();
        var driver = new TripDriver();
        var me = Vector3.Zero;
        var goal = 30 * Vector3.UnitZ;
        var start = DateTime.UnixEpoch;
        var request = new TripRequest(me, goal, 1, false, false, false, false, false);
        driver.Go(request, 132, 0);
        leg.Issued(driver.ActiveRequest, goal, RouteFloor.Exact);
        Assert.Equal(TravelMapStep.Wait, leg.MapStep(driver.ActiveRequest, true, true, null, goal, RouteFloor.Exact, TravelLeg.ReissueEvery));
        leg.ObserveRoute(driver.ActiveRequest, true, true, me, start.AddSeconds(19));
        leg.ObserveRoute(driver.ActiveRequest, false, driver.Pathfinding, me, start.AddSeconds(20));
        driver.Planned(new TripPlan([new TripLeg(LegKind.Walk, [me, goal])], false, "", null), 31);
        Assert.False(driver.Pathfinding);
        leg.ObserveRoute(driver.ActiveRequest, false, driver.Pathfinding, me, start.AddSeconds(31));
        var retarget = goal + 5 * Vector3.UnitX;
        Assert.True(leg.GoalMoved(goal, retarget, RouteFloor.Exact, 3));
        var allowance = TimeSpan.FromSeconds(8);
        Assert.False(leg.Stalled(me, start.AddSeconds(31.5), allowance, out var idle));
        Assert.Equal(TimeSpan.FromSeconds(0.5), idle);
        leg.ObserveRoute(driver.ActiveRequest, false, false, me, start.AddSeconds(40));
        Assert.True(leg.Stalled(me, start.AddSeconds(40), allowance, out _));
    }

    [Fact]
    public void ShortRetryablePlansWithNoMapExpiryEventuallyCountAsStuck()
    {
        var leg = new TravelLeg();
        var driver = new TripDriver();
        var me = Vector3.Zero;
        var goal = 30 * Vector3.UnitZ;
        var request = new TripRequest(me, goal, 1, false, false, false, false, false);
        var start = DateTime.UnixEpoch;
        var allowance = TimeSpan.FromSeconds(8);
        for (var second = 0; second <= 8; second += 2)
        {
            var now = start.AddSeconds(second);
            Assert.False(leg.Stalled(me, now, allowance, out _));
            driver.Go(request, 132, second);
            leg.Issued(driver.ActiveRequest, goal, RouteFloor.Exact);
            Assert.Equal(TravelMapStep.Continue, leg.MapStep(driver.ActiveRequest, false, driver.Pathfinding,
                null, goal, RouteFloor.Exact, TravelLeg.ReissueEvery));
            leg.ObserveRoute(driver.ActiveRequest, false, driver.Pathfinding, me, now.AddMilliseconds(50));
            driver.Stop(new NavFailure("The map is still being built.", Retryable: true), second + 0.1);
            Assert.Equal(TravelMapStep.Continue, leg.MapStep(driver.ActiveRequest, false, driver.Pathfinding,
                driver.Failure!.MapRequest, goal, RouteFloor.Exact, TravelLeg.ReissueEvery));
        }
        Assert.True(leg.Stalled(me, start.AddSeconds(8.1), allowance, out _));
    }

    [Fact]
    public void MapExpiriesRetryTwiceWithoutRunningMovementRecoveryAndThenFailWithTheMapReason()
    {
        var leg = new TravelLeg();
        var goal = 30 * Vector3.UnitZ;
        for (ulong id = 1; id <= 3; id++)
        {
            var now = DateTime.UnixEpoch.AddSeconds(25 * id);
            Assert.False(leg.Stalled(Vector3.Zero, now, TimeSpan.FromSeconds(8), out _));
            leg.Issued(id, goal, RouteFloor.Exact);
            Assert.Equal(TravelMapStep.Continue, leg.MapStep(id, false, true, null, goal, RouteFloor.Exact, TravelLeg.ReissueEvery));
            Assert.Equal(TravelMapStep.Wait, leg.MapStep(id, true, true, null, goal, RouteFloor.Exact, TravelLeg.ReissueEvery));
            Assert.Equal(TravelMapStep.Continue, leg.MapStep(null, false, false, id + 1, goal, RouteFloor.Exact, TravelLeg.ReissueEvery));
            var failure = new NavFailure("The changed map is still being checked.", Retryable: true, MapRequest: id);
            Assert.Equal(id < 3 ? TravelMapStep.Retry : TravelMapStep.Fail,
                leg.MapStep(null, false, false, failure.MapRequest, goal, RouteFloor.Exact, TravelLeg.ReissueEvery));
        }
    }

    [Fact]
    public void ASappyEndingKeepsTheGroundChosenBeforeTakeoffOnlyForThatRequest()
    {
        var ledge = new Vector3(-56, 8, 32);
        var lowerFloor = new Vector3(-61, 0, 36);
        var leg = new TravelLeg();
        leg.Issued(1, new Vector3(-56, 0, 32), RouteFloor.Nearby);
        Assert.Equal(ledge, leg.GroundFor(1, ledge));
        Assert.Equal(ledge, leg.GroundFor(1, lowerFloor));
        Assert.Null(leg.GroundFor(null));
        Assert.Null(leg.GroundFor(2));
    }

    [Fact]
    public void ATargetInViewOrASeparateLandingLegHasNoFixedFloor()
    {
        var inView = new TravelLeg();
        inView.Issued(1, Vector3.Zero, RouteFloor.Exact);
        Assert.Null(inView.GroundFor(1, Vector3.UnitY));
        Assert.Null(new TravelLeg().GroundFor(null, Vector3.UnitY));
    }

    /// <summary>
    /// Travel walking to a node it gathers from within 2.8 (the trip asked for 1.8) on foot, frame by frame, as it asks each frame
    /// whether it has arrived. Returns where Travel said it arrived and whether the trip was over then.
    /// </summary>
    private static (Vector3 At, bool TripOver) WalkUntilTravelArrives(TripPlan plan, TripRequest request, float travelRange)
    {
        var driver = new TripDriver();
        driver.Go(request, 132, 0);
        driver.Planned(plan, 0);
        var at = request.From;
        var facing = Heading.Of(plan.Legs[0].Points[1] - at);
        for (var t = 0.0; t < 30; t += 1 / 30.0)
        {
            if (TravelLeg.Arrives(at, request.To, travelRange, 10f, driver.Trip is { ToEndSpot: true })) return (at, !driver.Busy);
            var o = driver.Tick(new NavWorld(new TripSense(t, at, facing, Mounted: false, Flying: false, Diving: false, Busy: false), 132));
            if (o.Move)
            {
                var dir = Heading.Direction(o.Heading);
                at += new Vector3(dir.X, 0, dir.Z) * (6f / 30f);
                facing = o.Heading;
            }
        }
        throw new InvalidOperationException("Travel never arrived.");
    }

    [Fact]
    public void AVendorNotInViewYetIsArrivedAtOnItsOwnFloorNotTwentyYalmsBelow()
    {
        var vendor = new Vector3(0, 41, 0);
        static bool There(Vector3 me, Vector3 target, bool seen = false, bool keepMount = false, float range = 3.5f)
            => TravelLeg.InArrivalRange(me, target, range, TravelLeg.ArrivalRise(keepMount, seen, seenRise: 3, range));
        Assert.False(There(new Vector3(2, 21, 0), vendor));
        Assert.True(There(new Vector3(2, 41, 0), vendor));
        // Its height is the table's or the map's: within ten yalms, or the trip's own range where that is wider.
        Assert.True(There(new Vector3(2, 32, 0), vendor));
        Assert.False(There(new Vector3(2, 21, 0), vendor, range: 15));
        Assert.True(There(new Vector3(2, 21, 0), vendor, range: 25));
        // In view, the reach up and down of a talk decides; on a quest mount that is kept, nothing does.
        Assert.False(There(new Vector3(2, 32, 0), vendor, seen: true));
        Assert.True(There(new Vector3(2, 39, 0), vendor, seen: true));
        Assert.True(There(new Vector3(2, 21, 0), vendor, seen: true, keepMount: true));
    }

    [Fact]
    public void ATripToAVariedEndSpotIsNotCutShortAtTheEdgeOfTravelsRange()
    {
        // The spot lies 1.9 from the node (inside 2.8 less 0.6), on the side the walk comes from.
        var node = new Vector3(0, 0, 30);
        var spot = new Vector3(-1.1f, 0, 28.45f);
        var request = new TripRequest(Vector3.Zero, node, 1.8f, MayFly: false, MayMount: false, Mounted: false, Flying: false, Diving: false)
            { VariedEnd = true, EndRange = 2.8f };
        var plan = new TripPlan([new TripLeg(LegKind.Walk, [Vector3.Zero, spot])], false, "", null) { EndSpot = spot };

        var (at, over) = WalkUntilTravelArrives(plan, request, 2.8f);

        // Not at the edge of the 2.8 (where the game would already let it gather): only once the trip is over, at its spot.
        Assert.True(over, $"Travel arrived at {at} while the trip was still walking to its spot");
        Assert.True(Vector2.Distance(new(at.X, at.Z), new(spot.X, spot.Z)) <= 0.5f + 0.2f + 0.01f, $"arrived at {at}, not at the spot {spot}");
    }

    [Fact]
    public void OnlyAnUnfinishedAirArrivalNeedsADescent()
    {
        static bool NeedsDescent(bool inFlight = true, bool diving = false, bool ownLanding = false, bool approachingCover = false,
            float flat = 2, float rise = 5) => TravelLeg.NeedsDescent(inFlight, diving, ownLanding, approachingCover, flat, 3, rise, 2);

        Assert.True(NeedsDescent());
        Assert.False(NeedsDescent(inFlight: false)); // stairs
        Assert.False(NeedsDescent(diving: true));
        Assert.False(NeedsDescent(ownLanding: true));
        Assert.False(NeedsDescent(approachingCover: true));
        Assert.False(NeedsDescent(rise: 0)); // quest mount ignores height
        Assert.False(NeedsDescent(flat: 6));
    }

    [Fact]
    public void ATripWithoutAnEndSpotArrivesAtTheEdgeOfTravelsRangeAsBefore()
    {
        var node = new Vector3(0, 0, 30);
        var request = new TripRequest(Vector3.Zero, node, 1.8f, MayFly: false, MayMount: false, Mounted: false, Flying: false, Diving: false);
        var plan = new TripPlan([new TripLeg(LegKind.Walk, [Vector3.Zero, node])], false, "", null);

        var (at, over) = WalkUntilTravelArrives(plan, request, 2.8f);

        Assert.False(over);
        Assert.InRange(Vector3.Distance(at, node), 2.8f - 0.2f - 0.01f, 2.8f);
    }

    [Theory]
    // A landing the player saved, or the spot the caller lands at (a tribe's quest giver's saved landing, the Qitari table spot).
    [InlineData(true, false, true)]
    // The open spot beside a target under a roof, or the spot at its door, or the way out of a building.
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    // An ordinary trip (an NPC, a node): its landing may be drawn.
    [InlineData(false, false, false)]
    public void ATripToASpotToLandOnLandsOnItExactly(bool ownSpot, bool openSpot, bool exact)
        => Assert.Equal(exact, TravelLeg.LandsExactly(ownSpot, openSpot));

    [Theory]
    // The NPC is in view: plan to where it stands.
    [InlineData(true, false, RouteFloor.Exact)]
    [InlineData(true, true, RouteFloor.Exact)]
    // Walking out of a building to an open spot found on the map.
    [InlineData(false, true, RouteFloor.Exact)]
    // A table position with a guessed height, walking out with no open spot found (a vendor on a terrace): the floor near it.
    [InlineData(false, false, RouteFloor.Nearby)]
    public void AGuessedGoalIsPlannedToTheFloorNearIt(bool targetSeen, bool walkingOutToSpot, RouteFloor floor)
        => Assert.Equal(floor, TravelLeg.FloorFor(targetSeen, walkingOutToSpot));

    [Fact]
    public void ANewGoalDropsWhatTheMarkerWalkLearnedButKeepsItsRequest()
    {
        // A quest's target came into view on the way to its marker: the old marker's floor and height mustn't steer the walk back.
        var leg = new TravelLeg();
        var marker = new Vector3(288, -28, 65);
        leg.Issued(7, marker, RouteFloor.Nearby);
        Assert.Equal(new Vector3(288, -18, 65), leg.GroundFor(7, new Vector3(288, -18, 65)));
        leg.Redirected();
        Assert.True(leg.Owns(7));
        Assert.False(leg.FollowsMarker(7));
        Assert.Null(leg.GroundFor(7, new Vector3(288, -18, 65)));
        Assert.Null(leg.MarkerArrival(7, planning: false, completed: false, new Vector3(265, -14, 58), null));
        Assert.Equal(new Vector3(265, -14, 58), leg.MarkerHint(7, new Vector3(265, -14, 58)));
    }
}
