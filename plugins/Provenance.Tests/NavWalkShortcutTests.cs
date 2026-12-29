using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Nav.Move;
using Provenance.Core.Logic.Run;
using Xunit;
using static Provenance.Tests.NavWallOffsetTests;

namespace Provenance.Tests;

public class NavWalkShortcutTests
{
    private static Vector3 Heading(float degrees) =>
        new(MathF.Sin(degrees * MathF.PI / 180), 0, MathF.Cos(degrees * MathF.PI / 180));

    internal static (TripRequest Request, TripPlan Plan, bool CheckedCurve) ShortcutBevel(bool exact, bool room, bool reverse,
        float speed = TripTimeModel.StartingRideSpeed, float offset = 10, float degrees = 38, float gap = 0.5f,
        bool skipShortcuts = false, Func<IReadOnlyList<Vector3>, bool>? fits = null, float? exitDegrees = null)
    {
        var join = new Vector3(0, 0, 15);
        var bevel = join + Heading(degrees) * gap;
        Vector3[] around = [Vector3.Zero, new(offset, 0, 5), new(offset, 0, 10), join, bevel, bevel + Heading(exitDegrees ?? 2 * degrees) * 12];
        if (reverse) Array.Reverse(around);
        var checkedCurve = false;
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, around))
        {
            Walls = [new(offset, 0, 5)],
            Clear = (a, b) => !(around.Contains(a) && around.Contains(b))
                || (a == Vector3.Zero && b == join) || (a == join && b == Vector3.Zero),
            Fits = line =>
            {
                // Sampling the floor along the straight shortcut is not a turn probe.
                checkedCurve |= line.Any(p => Vector3.Cross(p - line[0], line[^1] - line[0]).LengthSquared() > 1e-6f);
                return room && (fits == null || fits(line));
            },
        };
        var request = OnFoot(around[0], around[^1]) with { MayMount = true, Mounted = true };
        var plan = Plan(maps, request, new TripVariation(1, exact) { SkipShortcuts = skipShortcuts }, new TripTimeModel { RideSpeed = speed });
        return (request, plan, checkedCurve);
    }

    [Theory]
    [InlineData(true, 7, 0, true)]
    [InlineData(false, 7, 0, true)]
    [InlineData(true, -7, 0, false)]
    [InlineData(false, -7, 0, false)]
    [InlineData(true, 7, 5, false)]
    [InlineData(false, 7, 0, true, .8f)]
    [InlineData(false, 7, 0, true, -1f)]
    [InlineData(false, 7, 0, false, 2f)]
    [InlineData(false, 7, 1.5f, true, .9f)]
    [InlineData(false, 7, 1.8f, true, 1.2f)]
    [InlineData(false, 7, 2f, false)]
    [InlineData(false, 7, -2.4f, false, .9f)]
    [InlineData(false, 7, 2.4f, false, -.9f)]
    [InlineData(false, 7, 4, false, .9f)]
    public void OnlyAPostOnTheStraightShortcutAndItsOwnFloorBlocksIt(bool mounted, float z, float floor, bool blocks, float push = 0)
    {
        Vector3[] around = [new(0, 0, -15), Vector3.Zero, new(5, 0, 5), new(5, 0, 10), new(0, 0, 15)];
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, around))
        {
            Walls = [around[2]],
            Clear = (a, b) => !around.Contains(a) || !around.Contains(b) || a == Vector3.Zero && b == around[^1],
            Fits = _ => false,
        };
        var request = OnFoot(around[0], around[^1]) with { Mounted = mounted, MayMount = mounted };
        var plan = Plan(maps, request, TripVariation.ExactMode);
        Assert.Equal([around[0], Vector3.Zero, around[^1]], Walk(plan));
        Assert.Equal(blocks, BlockedByPost(request, plan, new Vector3(push, floor, z)));
    }

    private static NavWorld AtPost(double now) => new(new TripSense { Time = now, Position = new(.9f, 0, 7) }, 133);

    private static (TripDriver Driver, TripRequest Request, TripPlan Plan) WalkIntoPost(int frames, bool variedEnd = false, bool mayFly = false)
    {
        var from = Vector3.Zero;
        var goal = 40 * Vector3.UnitZ;
        var request = OnFoot(from, goal) with { MayMount = mayFly, MayFly = mayFly };
        if (variedEnd) request = request with { VariedEnd = true, EndRange = 3.5f };
        var line = new TripLeg(LegKind.Walk, [from, goal]) { ShortcutLines = [(from, goal)] };
        var plan = new TripPlan([line], false, "", null);
        var driver = new TripDriver { Exact = !variedEnd };
        driver.Go(request, 133, 0, character: 1);
        driver.Planned(plan, 0);
        for (var i = 0; i < frames; i++) driver.Tick(AtPost(i / 60d));
        return (driver, request with { From = AtPost(0).Character.Position }, plan);
    }

    [Fact]
    public void StoppingAtThePostProtectsEveryDestinationOnlyForThisCharacterAndZone()
    {
        var (driver, request, _) = WalkIntoPost(222);
        Assert.Equal(TripPhase.StepAside, driver.Trip!.Phase);
        driver.Stop(null, 3.8);
        var far = request with { To = request.To + 100 * Vector3.UnitX };
        foreach (var (zone, character, skip) in new[] { (133u, 1UL, true), (132u, 1UL, false), (133u, 2UL, false), (133u, 1UL, true) })
        {
            Assert.Equal(GoResult.Started, driver.Go(far, zone, 4, character: character).Result);
            driver.Trip!.ReleaseQuery(4);
            Assert.Equal(skip, driver.Trip.Variation.SkipShortcuts);
            driver.Stop(null, 4);
        }
    }

    [Theory]
    [InlineData(true, 5, false)]
    [InlineData(false, 5, true)]
    [InlineData(true, 66, true)]
    public void IdentifyingTheCharacterBeforePublicationChecksTheRouteAgainstTheOriginalMinute(bool shortcut, int now, bool accept)
    {
        var (driver, request, plan) = WalkIntoPost(222);
        driver.Stop(null, 4);
        driver.Go(request, 133, now - .5);
        var trip = driver.Trip!;
        var owner = trip.ReleaseQuery(now - .5);
        Assert.False(trip.Variation.SkipShortcuts);
        driver.ResolveCharacter(1, 133, now - .2);
        var answer = shortcut ? plan : PlainWalk([request.From, request.To]);
        Assert.Equal(accept, driver.PlannedFor(owner, answer, trip.InitialPlanWindow, now, out var retry, inAir: false));
        if (accept)
        {
            Assert.Null(retry);
            Assert.Equal(TripPhase.Walk, trip.Phase);
            return;
        }
        Assert.Equal(request.To, retry!.To);
        Assert.Equal(TripPhase.Planning, trip.Phase);
        Assert.False(trip.OwnsQuery(owner));
        var next = trip.ReleaseQuery(now + .1);
        Assert.True(trip.Variation.SkipShortcuts);
        Assert.True(driver.PlannedFor(next, PlainWalk([request.From, request.To]), trip.InitialPlanWindow,
            now + .2, out _, inAir: false));
    }

    [Fact]
    public void EvenALateWorkerCannotPublishAShortcutOnTheTripThatHitThePost()
    {
        var (driver, request, shortcut) = WalkIntoPost(222);
        var trip = driver.Trip!;
        Assert.NotNull(driver.Tick(AtPost(5)).Plan);
        driver.Planned(PlainWalk([request.From, request.To]), 5.1);
        Assert.True(trip.MapChanged(65));
        Assert.NotNull(driver.Tick(AtPost(65)).Plan);
        var owner = trip.ReleaseQuery(65);
        var window = RoutePlanWindow.ForTrip(trip, 65);
        Assert.False(driver.PlannedFor(owner, shortcut, window, 65.2, out var retry, inAir: false));
        Assert.Equal(request.To, retry!.To);
        Assert.True(trip.Variation.SkipShortcuts);
        Assert.True(driver.PlannedFor(trip.ReleaseQuery(65.3), PlainWalk([request.From, request.To]),
            window, 65.4, out _, inAir: false));
        Assert.Equal(TripPhase.Walk, trip.Phase);
    }

    [Fact]
    public void AnUnknownCharacterCanFinishItsOwnDetourButCannotShareIt()
    {
        var (_, request, plan) = WalkIntoPost(0);
        var driver = new TripDriver { Exact = true };
        driver.Go(request, 133, 0);
        driver.Planned(plan, 0);
        for (var i = 0; i < 222; i++) driver.Tick(AtPost(i / 60d));
        Assert.True(driver.Trip!.Variation.SkipShortcuts);
        Assert.Equal(GoResult.Same, driver.Go(request, 133, 3.8).Result);
        Assert.NotNull(driver.Tick(AtPost(5)).Plan);
        driver.Trip.ReleaseQuery(5);
        Assert.True(driver.Trip.Variation.SkipShortcuts);
        driver.Stop(null, 6);
        driver.Go(request, 133, 7);
        Assert.False(driver.Trip!.Variation.SkipShortcuts);
    }

    [Fact]
    public void ANewSnagAfterTheCharacterReturnsStillStartsTheMinute()
    {
        var (driver, request, _) = WalkIntoPost(10);
        Assert.Equal(GoResult.Same, driver.Go(request, 133, .2, character: 0).Result);
        Assert.Equal(GoResult.Same, driver.Go(request, 133, .3, character: 1).Result);
        for (var i = 19; i < 222; i++) driver.Tick(AtPost(i / 60d));
        Assert.True(driver.Trip!.Variation.SkipShortcuts);
        Assert.Equal(GoResult.Same, driver.Go(request, 133, 3.8, character: 1).Result);
        Assert.True(driver.Trip.Variation.SkipShortcuts);
        driver.Stop(null, 4);
        driver.Go(request, 133, 5, character: 1);
        Assert.True(driver.Trip!.Variation.SkipShortcuts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALateRetargetCannotReplaceTheStepAsideAtABlockedShortcut(bool failed)
    {
        var (driver, request, plan) = WalkIntoPost(204);
        var trip = driver.Trip!;
        var target = request with { To = request.To + 2 * Vector3.UnitX };
        Assert.Equal(GoResult.Retargeted, driver.Go(target, 133, 3.4, character: 1).Result);
        var pending = trip.ReleaseQuery(3.4);
        var window = RoutePlanWindow.ForTrip(trip, 3.4);
        Assert.False(trip.Variation.SkipShortcuts);
        for (var i = 204; i < 222; i++) driver.Tick(AtPost(i / 60d));
        Assert.Equal(TripPhase.StepAside, trip.Phase);
        Assert.True(trip.Variation.SkipShortcuts);
        Assert.False(driver.PlannedFor(pending, failed ? TripPlan.Fail("late") : plan, window, 3.7, out _, inAir: false));
        Assert.Equal(TripPhase.StepAside, trip.Phase);
        var replan = driver.Tick(AtPost(5)).Plan;
        Assert.Equal(target.To, replan!.To);
        Assert.False(trip.OwnsQuery(pending));
        Assert.True(trip.Variation.SkipShortcuts);
        Assert.Equal(1, trip.Asides);
        var current = trip.ReleaseQuery(5);
        Assert.False(driver.PlannedFor(pending, plan, window, 5.1, out _, inAir: false));
        var safe = new TripPlan([new TripLeg(LegKind.Walk, [target.From, target.To])], false, "", null);
        Assert.True(driver.PlannedFor(current, safe, RoutePlanWindow.ForTrip(trip, 5), 5.2, out _, inAir: false));
        Assert.Equal(TripPhase.Walk, trip.Phase);
        Assert.True(trip.Variation.SkipShortcuts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TrackingTheGoalDuringShortcutRecoveryCannotRestartTheTrip(bool waitingForPlan)
    {
        var (driver, request, _) = WalkIntoPost(222);
        var trip = driver.Trip!;
        Assert.Equal(TripPhase.StepAside, trip.Phase);
        if (waitingForPlan) Assert.NotNull(driver.Tick(AtPost(5)).Plan);
        var now = waitingForPlan ? 5.1 : 3.8;
        var latest = request with { To = request.To + 3 * Vector3.UnitX };
        var move = driver.Go(latest, 133, now, character: 1);
        Assert.Equal(GoResult.Retargeted, move.Result);
        Assert.Same(trip, driver.Trip);
        Assert.Equal(waitingForPlan, move.Plan != null);
        var next = move.Plan ?? driver.Tick(AtPost(5)).Plan;
        Assert.Equal(latest.To, next!.To);
        Assert.True(trip.Variation.SkipShortcuts);
        Assert.Equal(1, trip.Asides);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALaterOrdinaryStepAsideKeepsThePendingQueryForTheMovingGoal(bool waitingForMap)
    {
        var (driver, request, _) = WalkIntoPost(222, mayFly: true);
        var trip = driver.Trip!;
        Assert.Equal(TripPhase.StepAside, trip.Phase);
        Assert.True(trip.SteppingOffShortcut);
        Assert.NotNull(driver.Tick(AtPost(5)).Plan);
        var air = request.From + 6 * Vector3.UnitY;
        driver.Planned(Flight(request.To), 5.1);
        for (var i = 0; i < 250; i++) Fly(i);
        Assert.Equal(TripPhase.Cruise, trip.Phase);
        var moved = request with { From = air, To = request.To + 4 * Vector3.UnitX, Mounted = true, Flying = true };
        Assert.Equal(GoResult.Retargeted, driver.Go(moved, 133, 9.26, character: 1).Result);
        var query = waitingForMap ? null : trip.ReleaseQuery(9.26);
        for (var i = 250; i < 289; i++) Fly(i);
        Assert.Equal(TripPhase.StepAside, trip.Phase);
        Assert.Equal(2, trip.Asides);
        Assert.True(trip.Variation.SkipShortcuts);
        Assert.False(trip.SteppingOffShortcut);
        if (waitingForMap)
        {
            var pending = moved with { WalkOff = false, WalkOffMissed = true };
            moved = moved with { To = moved.To + 4 * Vector3.UnitX };
            var change = driver.Go(moved, 133, 9.92, waitingForMap: true, character: 1);
            Assert.Equal(GoResult.Retargeted, change.Result);
            Assert.Null(change.Plan);
            var refreshed = trip.MapDestination(pending);
            Assert.Equal(moved.To, refreshed.To);
            Assert.False(refreshed.WalkOff);
            Assert.True(refreshed.WalkOffMissed);
            query = trip.ReleaseQuery(9.97);
        }
        Assert.NotNull(query);
        Assert.True(driver.PlannedFor(query, Flight(moved.To), RoutePlanWindow.ForTrip(trip, 9.26), 10, out _, inAir: true));
        Assert.Equal(moved.To, trip.WayEnd);

        void Fly(int frame) => driver.Tick(new NavWorld(new TripSense(5.1 + frame / 60d, air, 0, true, true, false, false), 133));
        TripPlan Flight(Vector3 goal) => new([new TripLeg(LegKind.Fly, [air, goal])], false, "", null);
    }

    [Fact]
    public void TravelKeepsItsOwnRecoveryWhenAVisibleTargetMovesDuringTheStepAndAgainOnFoot()
    {
        var (driver, request, _) = WalkIntoPost(222);
        var trip = driver.Trip!;
        var leg = new TravelLeg();
        leg.Issued(driver.ActiveRequest, request.To, RouteFloor.Exact);

        TripRequest? Follow(double now)
        {
            var goal = request.To + 4 * Vector3.UnitX;
            Assert.True(leg.GoalMoved(request.To, goal, RouteFloor.Exact, 3));
            Assert.False(driver.Pathfinding);
            Assert.False(driver.KeepForRetarget(leg.Request + 1, goal, RouteFloor.Exact));
            Assert.False(driver.KeepForRetarget(leg.Request, goal, RouteFloor.Nearby));
            Assert.False(driver.KeepForRetarget(leg.Request, goal + 20 * Vector3.UnitX, RouteFloor.Exact));
            if (!driver.KeepForRetarget(leg.Request, goal, RouteFloor.Exact)) driver.Stop(now: now);
            request = request with { To = goal };
            var move = driver.Go(request, 133, now, character: 1);
            Assert.Equal(GoResult.Retargeted, move.Result);
            Assert.Same(trip, driver.Trip);
            Assert.True(trip.Variation.SkipShortcuts);
            leg.Issued(driver.ActiveRequest, goal, RouteFloor.Exact);
            return move.Plan;
        }

        Assert.Equal(TripPhase.StepAside, trip.Phase);
        Assert.Null(Follow(3.8));
        var replan = driver.Tick(AtPost(5)).Plan!;
        Assert.Equal(request.To, replan.To);
        driver.Planned(new TripPlan([new TripLeg(LegKind.Walk, [replan.From, replan.To])], false, "", null), 5.1);
        Assert.Equal(TripPhase.Walk, trip.Phase);
        var walk = Follow(5.2);
        Assert.Equal(request.To, walk!.To);
        Assert.Equal(1, trip.Asides);
        driver.Stop(now: 6);
        Assert.False(driver.KeepForRetarget(leg.Request, request.To, RouteFloor.Exact));
        driver.Go(request, 133, 7, character: 1);
        Assert.True(driver.Trip!.Variation.SkipShortcuts);
    }

    [Fact]
    public void MovingWhileMountingKeepsTheRecoveryAndWaitsForTheMount()
    {
        var (driver, request, _) = WalkIntoPost(222, mayFly: true);
        var trip = driver.Trip!;
        Assert.NotNull(driver.Tick(AtPost(5)).Plan);
        var walk = new TripLeg(LegKind.Walk, [request.From, request.To]);
        driver.Planned(new TripPlan([walk], true, "", null), 5.1);
        Assert.Equal(TripPress.Mount, driver.Tick(AtPost(5.2)).Press);
        var current = FollowDuringTransfer(driver, request, TripPhase.Mount);
        var mounted = AtPost(6.5).Character with { Mounted = true };
        var order = driver.Tick(new NavWorld(mounted, 133));
        var next = order.Plan ?? driver.Tick(new NavWorld(mounted with { Time = 6.6 }, 133)).Plan;
        Assert.NotNull(next);
        Assert.Equal(current.To, next.To);
        Assert.True(next.Mounted);
        Assert.True(trip.Variation.SkipShortcuts);
        Assert.Null(driver.Tick(new NavWorld(mounted with { Time = 6.7 }, 133)).Plan);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheSameGoalStillGetsItsSecondGroundAttemptAfterASnag(bool mounted)
    {
        var (driver, request, _) = WalkIntoPost(222, mayFly: true);
        Assert.NotNull(driver.Tick(AtPost(5)).Plan);
        var leg = mounted ? new TripLeg(LegKind.Fly, [request.From, request.To + 5 * Vector3.UnitY])
            : new TripLeg(LegKind.Walk, [request.From, request.To]);
        driver.Planned(new TripPlan([leg], !mounted, "", null), 5.1);
        var here = AtPost(5.2).Character with { Mounted = mounted };
        var press = mounted ? TripPress.Jump : TripPress.Mount;
        Assert.Equal(press, driver.Tick(new NavWorld(here, 133)).Press);
        Assert.Equal(press, driver.Tick(new NavWorld(here with { Time = mounted ? 8.3 : 10.3 }, 133)).Press);
        Assert.True(driver.Trip!.HasOwnSnag);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARefusedMountWithAMovingGoalFallsBackToWalking(bool combat)
    {
        var (driver, request, _) = WalkIntoPost(222, mayFly: true);
        var trip = driver.Trip!;
        var retry = driver.Tick(AtPost(5)).Plan!;
        var walk = new TripLeg(LegKind.Walk, [retry.From, retry.To]);
        driver.Planned(new TripPlan([walk], true, "", null), 5.1);
        Assert.Equal(TripPress.Mount, driver.Tick(AtPost(5.2)).Press);
        var latest = FollowDuringTransfer(driver, request, TripPhase.Mount);
        // A failed cast can retry for the same goal. For a changed goal plan the walk first.
        var now = combat ? 6.5 : 10.3;
        var feet = AtPost(now).Character with { InCombat = combat };
        Assert.Equal(TripPress.None, driver.Tick(new NavWorld(feet, 133)).Press);
        var next = driver.Tick(new NavWorld(feet with { Time = now + .1 }, 133)).Plan!;
        Assert.Equal(latest.To, next.To);
        Assert.False(next.MayMount);
        Assert.False(next.Mounted);
        Assert.True(trip.Variation.SkipShortcuts);
        var owner = trip.ReleaseQuery(now + .1);
        latest = latest with { To = latest.To + 4 * Vector3.UnitX };
        Assert.Null(driver.Go(latest, 133, now + .2, character: 1).Plan);
        Assert.Same(trip, driver.Trip);
        var way = new TripPlan([new TripLeg(LegKind.Walk, [next.From, next.To])], false, "", null);
        Assert.True(driver.PlannedFor(owner, way, RoutePlanWindow.ForTrip(trip, now + .1), now + .3, out var reaim, inAir: false));
        Assert.NotNull(reaim);
        Assert.False(trip.Departing(reaim, feet.Position, false, false, false).MayMount);
        Assert.True(driver.Tick(new NavWorld(feet with { Time = now + .4 }, 133)).Move);

        // Travel can see another move after the follow-up worker is gone.
        var follow = trip.ReleaseQuery(now + .5);
        Assert.True(driver.PlannedFor(follow, PlainWalk([feet.Position, latest.To]), RoutePlanWindow.ForTrip(trip, now + .5), now + .6, out _, inAir: false));
        Assert.False(trip.QueryPending);
        var moved = latest with { To = latest.To + 4 * Vector3.UnitX };
        if (!driver.KeepForRetarget(driver.ActiveRequest, moved.To, moved.Floor)) driver.Stop(now: now + .7);
        var update = driver.Go(moved, 133, now + .7, character: 1);
        Assert.Same(trip, driver.Trip);
        Assert.Equal(GoResult.Retargeted, update.Result);
        Assert.False(trip.Departing(update.Plan!, feet.Position, false, false, false).MayMount);
        Assert.Equal(TripPress.None, driver.Tick(new NavWorld(feet with { Time = now + .8 }, 133)).Press);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CombatDoesNotDisableMountingForAnOrdinaryTripEvenDuringAZoneBlock(bool zoneBlocked)
    {
        var (driver, request, _) = WalkIntoPost(zoneBlocked ? 222 : 0, mayFly: true);
        driver.Stop(null, 4);
        driver.Go(request, 133, 5, character: 1);
        var trip = driver.Trip!;
        Assert.Equal(zoneBlocked, trip.Variation.SkipShortcuts);
        driver.Planned(new TripPlan([new TripLeg(LegKind.Walk, [request.From, request.To])], true, "", null), 5.1);
        driver.Tick(new NavWorld(AtPost(5.2).Character with { InCombat = true }, 133));
        Assert.Equal(TripPhase.Walk, trip.Phase);
        var moved = request with { To = request.To + 4 * Vector3.UnitX };
        Assert.True(trip.Departing(moved, request.From, false, false, false).MayMount);
        Assert.False(driver.KeepForRetarget(driver.ActiveRequest, moved.To, moved.Floor));
        Assert.True(trip.MapChanged(6));
        Assert.True(driver.Tick(AtPost(6.1)).Plan!.MayMount);
    }

    [Theory]
    [InlineData(TripPhase.Link)]
    [InlineData(TripPhase.Door)]
    [InlineData(TripPhase.Mount)]
    public void AnOrdinaryTripCanLeaveAnObsoleteTransferWhenTheGoalMoves(TripPhase phase)
    {
        var (driver, request, _) = WalkIntoPost(0, mayFly: true);
        var exit = request.From + 4 * Vector3.UnitZ;
        var leg = phase switch
        {
            TripPhase.Link => TripLeg.Taking(Teleporter(request.From, exit)),
            TripPhase.Door => new TripLeg(LegKind.Crossing, [request.From, exit],
                Crossing: new GroundLink(request.From, exit, LinkKind.Door, false, 37)),
            _ => new TripLeg(LegKind.Walk, [request.From, request.To]),
        };
        driver.Planned(new TripPlan([leg], phase == TripPhase.Mount, "", null), .1);
        var old = driver.Trip!;
        Assert.Equal(phase, old.Phase);
        var moved = request with { To = request.To + 4 * Vector3.UnitX };
        Assert.False(driver.KeepForRetarget(driver.ActiveRequest, moved.To, moved.Floor));
        var change = driver.Go(moved, 133, .2, character: 1);
        Assert.Equal(GoResult.Started, change.Result);
        Assert.NotSame(old, driver.Trip);
        Assert.Equal(moved.To, change.Plan!.To);
        Assert.Null(driver.Tick(AtPost(.3)).Take);
    }

    private static NavLink Teleporter(Vector3 entry, Vector3 exit)
        => new(1, 133, LinkTableKind.Teleporter, new LinkHolder(LinkTrigger.Object, 2),
            entry, exit, 1, 0, 0, 0, [], false, 0, false, 0, "");

    private static NavLink AutomaticPad(Vector3 entry)
        => Teleporter(entry, entry + new Vector3(40, 30, 0)) with { Holder = new LinkHolder(LinkTrigger.Pad, 2) };

    [Fact]
    public void AnOrdinaryFirstSearchDoesNotReserveAnObsoleteLink()
    {
        var driver = new TripDriver();
        var request = OnFoot(Vector3.Zero, 40 * Vector3.UnitZ);
        driver.Go(request, 133, 0, character: 1);
        var trip = driver.Trip!;
        var owner = trip.ReleaseQuery(0);
        var latest = request with { To = request.To + 4 * Vector3.UnitX };
        Assert.Null(driver.Go(latest, 133, .2, character: 1).Plan);
        var link = Teleporter(request.From, 8 * Vector3.UnitZ);
        var route = new TripPlan([TripLeg.Taking(link), new TripLeg(LegKind.Walk, [link.To, request.To])], false, "", null);
        Assert.True(driver.PlannedFor(owner, route, trip.InitialPlanWindow, .4, out var reaim, inAir: false));
        Assert.Same(latest, reaim);
        Assert.Equal(TripPhase.Link, trip.Phase);
        Assert.False(trip.WaitingForTransfer);
        Assert.False(driver.PlannedFor(owner, route, trip.InitialPlanWindow, .41, out _, inAir: false));
        var follow = trip.ReleaseQuery(.42);
        Assert.True(driver.PlannedFor(follow, PlainWalk([request.From, latest.To]), RoutePlanWindow.ForTrip(trip, .42), .45, out _, inAir: false));
        Assert.Equal(TripPhase.Walk, trip.Phase);
        Assert.Null(driver.Tick(new NavWorld(new TripSense { Time = .5, Position = link.From }, 133)).Take);
        Assert.Equal(latest.To, trip.WayEnd);
        Assert.False(trip.Variation.SkipShortcuts);
    }

    [Theory]
    [InlineData(TripPhase.Mount)]
    [InlineData(TripPhase.Door)]
    [InlineData(TripPhase.Link)]
    [InlineData(TripPhase.Mount, true)]
    [InlineData(TripPhase.Door, true)]
    [InlineData(TripPhase.Link, true)]
    public void NoObsoleteActionStartsWhileFollowingAnOrdinaryMovingTarget(TripPhase phase, bool failed = false)
    {
        var driver = new TripDriver();
        var request = OnFoot(Vector3.Zero, 40 * Vector3.UnitZ) with { MayMount = true };
        driver.Go(request, 133, 0, character: 1);
        var trip = driver.Trip!;
        var owner = trip.ReleaseQuery(0);
        var latest = request with { To = request.To + 4 * Vector3.UnitX };
        Assert.Null(driver.Go(latest, 133, .2, character: 1).Plan);
        var entry = 2 * Vector3.UnitZ;
        var exit = entry + 4 * Vector3.UnitZ;
        var first = new TripLeg(LegKind.Walk, [request.From, entry]);
        var old = phase switch
        {
            TripPhase.Mount => new TripPlan([first], true, "", null),
            TripPhase.Link => new TripPlan([first, TripLeg.Taking(Teleporter(entry, exit))], false, "", null),
            _ => new TripPlan([first, new TripLeg(LegKind.Crossing, [entry, exit],
                Crossing: new GroundLink(entry, exit, LinkKind.Door, false, 37))], false, "", null),
        };
        Assert.True(driver.PlannedFor(owner, old, trip.InitialPlanWindow, .4, out var reaim, inAir: false));
        Assert.Same(latest, reaim);
        var follow = trip.ReleaseQuery(.41);
        var here = phase == TripPhase.Mount ? request.From : entry;
        if (failed)
            Assert.True(driver.PlannedFor(follow, TripPlan.Fail("busy", retryable: true), RoutePlanWindow.ForTrip(trip, .41), .5,
                out _, inAir: false));
        for (var i = 0; i < 3; i++)
        {
            var order = driver.Tick(new NavWorld(new TripSense { Time = .6 + .1 * i, Position = here }, 133));
            Assert.Null(order.Take);
            Assert.Equal(TripPress.None, order.Press);
            Assert.False(order.Move);
            Assert.Null(order.Plan);
        }
        if (failed)
        {
            Assert.True(driver.Failure?.Retryable);
            Assert.Equal("busy", driver.Failure!.Text);
            return;
        }
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        Assert.True(driver.PlannedFor(follow, PlainWalk([here, latest.To]), RoutePlanWindow.ForTrip(trip, .41), 1, out _, inAir: false));
        Assert.Equal(TripPhase.Walk, trip.Phase);
    }

    [Fact]
    public void ALateFlightFromTheGroundMustWaitForTheNewWayBeforePressingJump()
    {
        var (driver, request, _) = WalkIntoPost(222, mayFly: true);
        var trip = driver.Trip!;
        var start = driver.Tick(AtPost(5)).Plan!.From;
        var owner = trip.ReleaseQuery(5);
        var latest = request with { To = request.To + 4 * Vector3.UnitX, Mounted = true };
        Assert.Null(driver.Go(latest, 133, 5.2, character: 1).Plan);
        var old = new TripPlan([new TripLeg(LegKind.Fly, [start, request.To])], false, "", null);
        var window = RoutePlanWindow.ForTrip(trip, 5);
        Assert.True(driver.PlannedFor(owner, old, window, 5.3, out var reaim, inAir: false));
        Assert.Same(latest, reaim);
        var next = trip.ReleaseQuery(5.4);
        var still = driver.Tick(new NavWorld(AtPost(5.5).Character with { Mounted = true }, 133));
        Assert.False(still.Move);
        Assert.Equal(TripPress.None, still.Press);
        Assert.True(driver.PlannedFor(next, PlainWalk([start, latest.To]), window, 5.6, out _, inAir: false));
        Assert.Equal(TripPhase.Walk, trip.Phase);
    }

    [Theory]
    [InlineData(TripPhase.TakeOff, false)]
    [InlineData(TripPhase.TakeOff, true)]
    [InlineData(TripPhase.Crossing, false)]
    [InlineData(TripPhase.Crossing, true)]
    public void NoLaunchOrLedgeRunOnThePreviousRouteWhileFollowingAMovingTarget(TripPhase next, bool snag)
    {
        var (driver, request, _) = WalkIntoPost(snag ? 222 : 0, mayFly: true);
        var trip = driver.Trip!;
        if (snag) Assert.NotNull(driver.Tick(AtPost(5)).Plan);
        var entry = request.From + 6 * Vector3.UnitZ;
        var exit = entry + 4 * Vector3.UnitZ;
        var walk = new TripLeg(LegKind.Walk, [request.From, entry]);
        var action = next == TripPhase.TakeOff ? new TripLeg(LegKind.Fly, [entry, exit + 5 * Vector3.UnitY])
            : new TripLeg(LegKind.Crossing, [entry, exit], Crossing: new GroundLink(entry, exit, LinkKind.Jump, false, 37));
        driver.Planned(new TripPlan([walk, action], false, "", null), 5.1);
        var latest = request with { To = request.To + 4 * Vector3.UnitX };
        Assert.NotNull(driver.Go(latest, 133, 5.2, character: 1).Plan);
        var owner = trip.ReleaseQuery(5.2);
        for (var i = 0; i < 3; ++i)
        {
            var order = driver.Tick(new NavWorld(new TripSense { Time = 5.3 + i * .1,
                Position = entry, Mounted = next == TripPhase.TakeOff }, 133));
            Assert.False(order.Move);
            Assert.Equal(TripPress.None, order.Press);
            Assert.Null(order.Plan);
        }
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        Assert.True(driver.PlannedFor(owner, PlainWalk([entry, latest.To]), RoutePlanWindow.ForTrip(trip, 5.2),
            5.7, out _, inAir: false, position: entry));
        Assert.Equal(TripPhase.Walk, trip.Phase);
    }

    [Fact]
    public void AnOrdinaryFollowerWaitingAtADoorDoesNotWalkBackToAnOldLink()
    {
        var (driver, request, _) = WalkIntoPost(0);
        var trip = driver.Trip!;
        var entry = request.From + 12 * Vector3.UnitZ;
        var exit = entry + 4 * Vector3.UnitZ;
        var door = new TripLeg(LegKind.Crossing, [entry, exit], Crossing: new GroundLink(entry, exit, LinkKind.Door, false, 37));
        driver.Planned(new TripPlan([new TripLeg(LegKind.Walk, [request.From, entry]), door], false, "", null), 1);
        var latest = request with { To = request.To + 4 * Vector3.UnitX };
        Assert.NotNull(driver.Go(latest, 133, 1.1, character: 1).Plan);
        var owner = trip.ReleaseQuery(1.1);
        var window = RoutePlanWindow.ForTrip(trip, 1.1);
        for (var i = 0; i < 2; i++)
            driver.Tick(new NavWorld(new TripSense { Time = 3 + .1 * i, Position = entry }, 133));
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        var stale = new TripPlan([TripLeg.Taking(Teleporter(request.From, latest.To))], false, "", null);
        Assert.False(driver.PlannedFor(owner, stale, window, 3.2, out var next, inAir: false, position: entry));
        Assert.Equal(latest.To, next!.To);
        Assert.True(driver.PlannedFor(trip.ReleaseQuery(3.3), PlainWalk([entry, latest.To]), window, 3.4, out _, inAir: false));
        Assert.Equal(TripPhase.Walk, trip.Phase);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false, true)]
    [InlineData(false, false, true)]
    [InlineData(true, true, true)]
    [InlineData(false, true, true)]
    public void ADetourDoesNotStartAnOldDoorOrLinkBeforeTheNewRouteArrives(bool door, bool first, bool moveAgain = false)
    {
        var (driver, request, _) = WalkIntoPost(222);
        var trip = driver.Trip!;
        var retry = driver.Tick(AtPost(5)).Plan!;
        var owner = trip.ReleaseQuery(5);
        var latest = request with { To = request.To + 4 * Vector3.UnitX };
        Assert.Null(driver.Go(latest, 133, 5.2, character: 1).Plan);
        var entry = first ? retry.From : retry.From + 1.5f * Vector3.UnitZ;
        var exit = entry + 4 * Vector3.UnitZ;
        var leg = door ? new TripLeg(LegKind.Crossing, [entry, exit],
            Crossing: new GroundLink(entry, exit, LinkKind.Door, false, 37)) : TripLeg.Taking(Teleporter(entry, exit));
        var end = new TripLeg(LegKind.Walk, [exit, retry.To]);
        var old = new TripPlan(first ? [leg, end] : [new TripLeg(LegKind.Walk, [retry.From, entry]), leg, end], false, "", null);
        var window = RoutePlanWindow.ForTrip(trip, 5);
        Assert.True(driver.PlannedFor(owner, old, window, 5.3, out var reaim, inAir: false));
        Assert.Same(latest, reaim);
        var follow = trip.ReleaseQuery(5.31);
        for (var i = 0; i < 3; i++)
        {
            if (moveAgain && i == (first ? 0 : 1))
            {
                latest = latest with { To = latest.To + 4 * Vector3.UnitX };
                Assert.Null(driver.Go(latest, 133, 5.45 + .1 * i, character: 1).Plan);
                Assert.False(trip.WaitingForTransfer);
                Assert.True(trip.OwnsQuery(follow));
            }
            var order = driver.Tick(new NavWorld(new TripSense { Time = 5.5 + .1 * i, Position = entry }, 133));
            Assert.False(trip.WaitingForTransfer);
            Assert.Null(order.Take);
            Assert.False(order.Move);
            Assert.True(trip.OwnsQuery(follow));
        }
        if (moveAgain)
        {
            Assert.False(driver.PlannedFor(follow, PlainWalk([retry.From, follow.To]), window, 5.8, out var updated, inAir: false));
            Assert.Equal(latest.To, updated!.To);
            follow = trip.ReleaseQuery(5.85);
        }
        Assert.True(driver.PlannedFor(follow, PlainWalk([entry, latest.To]), window, 5.9, out _, inAir: false));
        Assert.Equal(TripPhase.Walk, trip.Phase);
        Assert.Equal(latest.To, trip.WayEnd);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void AStaleApproachCannotWalkOntoAnAutomaticPad(bool snag, bool padFirst)
    {
        var (driver, request, _) = WalkIntoPost(snag ? 222 : 0);
        if (snag) Assert.NotNull(driver.Tick(AtPost(5)).Plan);
        else
        {
            driver.Stop();
            driver.Go(request, 133, 5, character: 1);
        }
        var trip = driver.Trip!;
        var owner = trip.ReleaseQuery(5);
        var latest = request with { To = request.To + 4 * Vector3.UnitX };
        Assert.Null(driver.Go(latest, 133, 5.2, character: 1).Plan);
        var entry = request.From + 6 * Vector3.UnitZ;
        var pad = AutomaticPad(entry);
        var walk = new TripLeg(LegKind.Walk, [request.From, entry]);
        var ride = TripLeg.Taking(pad);
        var old = new TripPlan(padFirst ? [ride] : [walk, ride], false, "", null);
        var window = RoutePlanWindow.ForTrip(trip, 5);
        Assert.True(driver.PlannedFor(owner, old, window, 5.3, out var reaim, inAir: false, position: request.From));
        Assert.Same(latest, reaim);
        var follow = trip.ReleaseQuery(5.4);
        var wait = driver.Tick(AtPost(5.5));
        Assert.False(wait.Move);
        Assert.Null(wait.Take);
        Assert.Equal(TripPress.None, wait.Press);
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        Assert.True(driver.PlannedFor(follow, PlainWalk([request.From, latest.To]), window, 5.6, out _, inAir: false));
        Assert.Equal(TripPhase.Walk, trip.Phase);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void APublishedAnswerCannotInterruptAnAutomaticRideBeforeTheNextMovementTick(bool snag)
    {
        var (driver, request, _) = WalkIntoPost(snag ? 222 : 0);
        var trip = driver.Trip!;
        if (snag) Assert.NotNull(driver.Tick(AtPost(5)).Plan);
        var entry = request.From + 6 * Vector3.UnitZ;
        var pad = AutomaticPad(entry);
        var exit = pad.To;
        driver.Planned(new TripPlan([new TripLeg(LegKind.Walk, [request.From, entry]), TripLeg.Taking(pad)], false, "", null), 5.1);
        var latest = request with { To = request.To + 4 * Vector3.UnitX };
        Assert.NotNull(driver.Go(latest, 133, 5.2, character: 1).Plan);
        var owner = trip.ReleaseQuery(5.2);
        Assert.False(driver.PlannedFor(owner, PlainWalk([entry, latest.To]), RoutePlanWindow.ForTrip(trip, 5.2),
            5.3, out var retry, inAir: false, position: entry));
        Assert.Null(retry);
        trip.CancelQuery();
        var here = new TripSense { Time = 5.3, Position = entry };
        Assert.False(driver.Tick(new NavWorld(here, 133)).Move);
        Assert.Same(pad, driver.Tick(new NavWorld(here with { Time = 5.4 }, 133)).Take);
        driver.LinkTaken(6, exit);
        var fresh = driver.Tick(new NavWorld(here with { Time = 6.1, Position = exit }, 133)).Plan!;
        Assert.Equal(exit, fresh.From);
        Assert.Equal(latest.To, fresh.To);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void ANewGoalAtTheEdgeOfAPadKeepsWatchingForAnAutomaticRide(bool travel, bool ride)
    {
        var (driver, request, _) = WalkIntoPost(0);
        var trip = driver.Trip!;
        var entry = request.From + 10 * Vector3.UnitZ;
        var pad = AutomaticPad(entry);
        var exit = pad.To;
        driver.Planned(new TripPlan([new TripLeg(LegKind.Walk, [request.From, entry]), TripLeg.Taking(pad)], false, "", null), 5);
        var edge = entry - 3.5f * Vector3.UnitZ;
        if (travel) Assert.True(Step(5.1, edge).Move);
        var latest = request with { From = edge, To = request.To + 4 * Vector3.UnitX };
        Assert.NotNull(driver.Go(latest, 133, 5.2, character: 1, continuing: travel ? driver.ActiveRequest : null, targetMoved: travel).Plan);
        var owner = driver.Trip!.ReleaseQuery(5.2);
        var window = RoutePlanWindow.ForTrip(driver.Trip!, 5.2);
        var wait = Step(5.3, edge);
        Assert.False(wait.Move);
        Assert.Null(wait.Take);
        var here = ride ? entry + 4 * Vector3.UnitY : edge;
        var accepted = driver.PlannedFor(owner, PlainWalk([edge, latest.To]), window, 5.4, out _, inAir: false, position: here);
        Assert.Equal(!ride, accepted);
        if (!ride)
        {
            Assert.True(Step(5.5, edge).Move);
            return;
        }
        Assert.Same(trip, driver.Trip);
        Assert.False(Step(5.5, here).Move);
        Assert.Same(pad, Step(5.6, here).Take);
        driver.LinkTaken(6, exit);
        var next = Step(6.1, exit).Plan!;
        Assert.Equal(exit, next.From);
        Assert.Equal(latest.To, next.To);

        DriverOrder Step(double time, Vector3 at) => driver.Tick(new NavWorld(new TripSense { Time = time, Position = at }, 133));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReachingAnAutomaticPadWithTheFollowUpSearchPendingProtectsTheRide(bool waitingForMap)
    {
        var (driver, request, _) = WalkIntoPost(222);
        var trip = driver.Trip!;
        var retry = driver.Tick(AtPost(5)).Plan!;
        var owner = trip.ReleaseQuery(5);
        var latest = request with { To = request.To + 4 * Vector3.UnitX };
        Assert.Null(driver.Go(latest, 133, 5.2, character: 1).Plan);
        var entry = retry.From + 1.5f * Vector3.UnitZ;
        var exit = entry + 4 * Vector3.UnitZ;
        var link = Teleporter(entry, exit) with { Holder = new LinkHolder(LinkTrigger.Pad, 2) };
        var way = new TripPlan([new TripLeg(LegKind.Walk, [retry.From, entry]), TripLeg.Taking(link),
            new TripLeg(LegKind.Walk, [exit, retry.To])], false, "", null);
        Assert.True(driver.PlannedFor(owner, way, RoutePlanWindow.ForTrip(trip, 5), 5.3, out var reaim, inAir: false));
        Assert.Same(latest, reaim);
        var window = RoutePlanWindow.ForTrip(trip, 5.3);
        trip.QueueQuery();
        var follow = waitingForMap ? null : trip.ReleaseQuery(5.3);
        Step(5.5, entry);
        Assert.Same(link, Step(5.6, entry).Take);
        follow ??= trip.ReleaseQuery(5.7);
        Assert.False(driver.PlannedFor(follow, TripPlan.Fail("obsolete approach"), window, 5.8, out _, inAir: false));
        Assert.Same(link, Step(5.9, entry).Take);
        driver.LinkTaken(6, exit);
        var next = Step(6.1, exit).Plan!;
        Assert.Equal(exit, next.From);
        Assert.Equal(latest.To, next.To);
        Assert.True(trip.Variation.SkipShortcuts);

        DriverOrder Step(double time, Vector3 at) => driver.Tick(new NavWorld(new TripSense { Time = time, Position = at }, 133));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void ARefusedActionDoesNotCommitTheFollowerToAnObsoleteFlight(bool snag, bool mounted)
    {
        var (driver, request, _) = WalkIntoPost(snag ? 222 : 0, mayFly: true);
        if (snag) Assert.NotNull(driver.Tick(AtPost(5)).Plan);
        var leg = new TripLeg(LegKind.Fly, [request.From, request.To + 5 * Vector3.UnitY]);
        driver.Planned(new TripPlan([leg], !mounted, "", null), 5.1);
        var here = AtPost(5.2).Character with { Mounted = mounted };
        Assert.Equal(mounted ? TripPress.Jump : TripPress.Mount, driver.Tick(new NavWorld(here, 133)).Press);
        if (mounted) driver.Trip!.TakeOffJumpRefused();
        else driver.Trip!.MountRefused();
        var latest = request with { To = request.To + 4 * Vector3.UnitX, Mounted = mounted };
        var change = driver.Go(latest, 133, 5.3, character: 1, continuing: driver.ActiveRequest, targetMoved: true);
        Assert.NotNull(change.Plan);
        Assert.Equal(TripPress.None, driver.Tick(new NavWorld(here with { Time = 10.4 }, 133)).Press);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void ANewGoalKeepsTheSameHopButDoesNotStartAnotherOnTheGround(bool manual, bool inHop)
    {
        var (driver, request, _) = WalkIntoPost(0, mayFly: true);
        var leg = new TripLeg(LegKind.Fly, [request.From, request.To + 5 * Vector3.UnitY]);
        driver.Planned(new TripPlan([leg], false, "", null), 5.1);
        var here = AtPost(5.2).Character with { Mounted = true, ManualTakeOff = manual };
        Assert.Equal(TripPress.Jump, driver.Tick(new NavWorld(here, 133)).Press);
        var latest = request with { To = request.To + 4 * Vector3.UnitX, Mounted = true };
        Assert.Null(driver.Go(latest, 133, 5.3, character: 1, continuing: driver.ActiveRequest, targetMoved: true).Plan);
        if (inHop)
        {
            var up = here with { Time = 5.45, MoveState = 3, Position = here.Position + Vector3.UnitY };
            Assert.Equal(TripPress.Jump, driver.Tick(new NavWorld(up, 133)).Press);
        }
        var retry = here with { Time = manual ? 8.3 : 6.5 };
        var change = driver.Tick(new NavWorld(retry, 133));
        Assert.Equal(TripPress.None, change.Press);
        var plan = change.Plan ?? driver.Tick(new NavWorld(retry with { Time = retry.Time + .1 }, 133)).Plan;
        Assert.NotNull(plan);
        Assert.Equal(latest.To, plan.To);
        Assert.False(plan.Flying);
    }

    [Theory]
    [InlineData(TripPhase.Door, false)]
    [InlineData(TripPhase.Crossing, false)]
    [InlineData(TripPhase.Link, false)]
    [InlineData(TripPhase.TakeOff, false)]
    [InlineData(TripPhase.Mount, false)]
    [InlineData(TripPhase.Door, true)]
    [InlineData(TripPhase.Link, true)]
    [InlineData(TripPhase.Crossing, true)]
    public void TravelChangesCourseBeforeTheActionAndFinishesTransfersAlreadyStarted(TripPhase phase, bool started)
    {
        var (driver, request, _) = WalkIntoPost(started ? 0 : 222, mayFly: true);
        if (!started) Assert.NotNull(driver.Tick(AtPost(5)).Plan);
        var trip = driver.Trip!;
        var entry = request.From + 1.5f * Vector3.UnitZ;
        var exit = entry + 4 * Vector3.UnitZ;
        var link = Teleporter(entry, exit);
        var part = phase switch
        {
            TripPhase.Mount => new TripLeg(LegKind.Walk, [request.From, request.To]),
            TripPhase.TakeOff => new TripLeg(LegKind.Fly, [request.From, exit + 5 * Vector3.UnitY]),
            TripPhase.Link => TripLeg.Taking(link),
            _ => new TripLeg(LegKind.Crossing, [entry, exit], Crossing: new GroundLink(entry, exit,
                phase == TripPhase.Door ? LinkKind.Door : LinkKind.Jump, false, 37)),
        };
        driver.Planned(new TripPlan([part], phase == TripPhase.Mount, "", null), 5.1);
        Assert.Equal(phase, trip.Phase);
        // Travel still needs to read a moving target until it hands the link to the game.
        Assert.False(driver.AtLinkFor(driver.ActiveRequest));
        if (started)
        {
            if (phase == TripPhase.Link) Assert.Same(link, Step(5.2, entry).Take);
            else Assert.True(Step(5.2, request.From).Move);
            if (phase == TripPhase.Crossing) Assert.Equal(TripPress.Jump, Step(5.44, entry).Press);
            Assert.Equal(phase == TripPhase.Link, driver.AtLinkFor(driver.ActiveRequest));
        }
        var latest = request with { To = request.To + 4 * Vector3.UnitX };
        // A target entering a building must not start a dismount during a crossing.
        Assert.Equal(started, trip.TransferUnderWay);
        var change = driver.Go(latest, 133, 5.5, character: 1, continuing: driver.ActiveRequest, targetMoved: true);
        if (!started)
        {
            Assert.Equal(latest.To, change.Plan!.To);
            var wait = Step(5.6, request.From);
            Assert.False(wait.Move);
            Assert.Equal(TripPress.None, wait.Press);
            Assert.Null(wait.Take);
            Assert.True(driver.Trip!.HasOwnSnag);
            return;
        }
        Assert.Null(change.Plan);
        Assert.Same(trip, driver.Trip);
        if (phase == TripPhase.Link) driver.LinkTaken(5.8, exit);
        else
        {
            if (phase == TripPhase.Crossing) Step(5.7, entry + Vector3.UnitY, 4);
            Step(6, exit);
        }
        var plan = Step(6.1, exit).Plan!;
        Assert.False(trip.TransferUnderWay);
        Assert.Equal(exit, plan.From);
        Assert.Equal(latest.To, plan.To);
        Assert.False(trip.Variation.SkipShortcuts);

        DriverOrder Step(double time, Vector3 at, byte state = 0)
            => driver.Tick(new NavWorld(new TripSense(time, at, 0, false, false, false, state != 0,
                MoveState: state, DoorOpen: true), 133));
    }

    [Theory]
    [InlineData(TripPhase.Link)]
    [InlineData(TripPhase.Door)]
    [InlineData(TripPhase.Crossing)]
    [InlineData(TripPhase.Land)]
    public void MovingDuringTheLastTransferPlansOnceFromTheExitWithoutAnotherShortcut(TripPhase phase)
    {
        var (driver, request, _) = WalkIntoPost(222, mayFly: true);
        var trip = driver.Trip!;
        Assert.NotNull(driver.Tick(AtPost(5)).Plan);
        var entry = request.From + 1.5f * Vector3.UnitZ;
        var exit = entry + 4 * Vector3.UnitZ;
        var hover = exit + TripPlanner.Hover * Vector3.UnitY;
        var link = Teleporter(entry, exit);
        var crossing = new GroundLink(entry, exit, phase == TripPhase.Door ? LinkKind.Door : LinkKind.Jump, false, 37);
        var leg = phase switch
        {
            TripPhase.Link => TripLeg.Taking(link),
            TripPhase.Land => new TripLeg(LegKind.Fly, [hover, hover], Land: true),
            _ => new TripLeg(LegKind.Crossing, [entry, exit], Crossing: crossing),
        };
        driver.Planned(new TripPlan([leg], false, "", null), 5.1);
        if (phase == TripPhase.Land)
        {
            Step(5.2, hover, flying: true);
            Step(5.3, hover, flying: true);
            request = request with { From = hover, Flying = true, Mounted = true };
        }
        if (phase == TripPhase.Link) Assert.Same(link, Step(5.2, entry).Take);
        if (phase == TripPhase.Door) Assert.True(Step(5.2, entry).Move);
        if (phase == TripPhase.Crossing)
        {
            Assert.True(Step(5.2, request.From).Move);
            Assert.Equal(TripPress.Jump, Step(5.44, entry).Press);
            Step(5.7, entry + Vector3.UnitY, state: 4);
        }
        var latest = FollowDuringTransfer(driver, request, phase);
        if (phase == TripPhase.Link)
        {
            // A map requested on the approach must not claim the new goal
            // if its tiles finally arrive while the link is in use.
            var late = trip.ReleaseQuery(6.21);
            Assert.False(driver.PlannedFor(late, TripPlan.Fail("old approach"), RoutePlanWindow.ForTrip(trip, 6.21), 6.25, out _, inAir: false));
            Assert.Same(link, Step(6.3, entry).Take);
            driver.LinkTaken(6.4, exit);
        }
        else if (phase == TripPhase.Crossing)
        {
            Assert.Equal(TripPress.None, Step(6.3, entry + Vector3.UnitY, state: 4).Press);
            Step(7.3, exit);
        }
        else Step(6.5, exit);
        var next = Step(7.4, exit).Plan;
        Assert.NotNull(next);
        Assert.Equal(exit, next.From);
        Assert.Equal(latest.To, next.To);
        Assert.False(next.Flying);
        Assert.True(trip.Variation.SkipShortcuts);
        Assert.Null(Step(7.5, exit).Plan);

        DriverOrder Step(double time, Vector3 at, byte state = 0, bool flying = false)
            => driver.Tick(new NavWorld(new TripSense(time, at, 0, flying, flying, false, state != 0,
                MoveState: state, DoorOpen: true), 133));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MovingDuringTakeOffKeepsTheRecoveryAndLetsTheRampFinish(bool ramp)
    {
        var (driver, request, _) = WalkIntoPost(222, mayFly: true);
        var trip = driver.Trip!;
        Assert.NotNull(driver.Tick(AtPost(5)).Plan);
        var top = request.From + new Vector3(0, 6, 6);
        var flight = new TripLeg(LegKind.Fly, [request.From, top, request.To + 8 * Vector3.UnitY])
        {
            Ramp = ramp ? new TakeOffRamp(0, 1, 0, 8.5f, null) : null,
        };
        driver.Planned(new TripPlan([flight], false, "", null), 5.1);
        var launch = AtPost(5.2).Character with { Mounted = true };
        Assert.Equal(TripPress.Jump, driver.Tick(new NavWorld(launch, 133)).Press);
        var latest = FollowDuringTransfer(driver, request with { Mounted = true }, TripPhase.TakeOff);
        var lifted = request.From + 2 * Vector3.UnitY;
        var next = Fly(6.3, lifted);
        if (ramp)
        {
            Assert.True(next.Move);
            Assert.Null(next.Plan);
            latest = latest with { From = lifted, Flying = true, To = latest.To + 4 * Vector3.UnitX };
            Assert.True(driver.KeepForRetarget(driver.ActiveRequest, latest.To, latest.Floor));
            Assert.Null(driver.Go(latest, 133, 6.31, character: 1).Plan);
            next = Fly(6.4, top);
        }
        var ready = ramp ? top : lifted;
        var plan = next.Plan ?? Fly(6.5, ready).Plan;
        Assert.NotNull(plan);
        Assert.Equal(ready, plan.From);
        Assert.True(plan.Flying);
        Assert.Equal(latest.To, plan.To);
        Assert.True(trip.Variation.SkipShortcuts);
        Assert.Null(Fly(6.6, ready).Plan);

        DriverOrder Fly(double time, Vector3 at) => driver.Tick(new NavWorld(new TripSense(time, at, 0, true, true, false, false), 133));
    }

    private static TripRequest FollowDuringTransfer(TripDriver driver, TripRequest request, TripPhase phase)
    {
        var trip = driver.Trip!;
        Assert.Equal(phase, trip.Phase);
        foreach (var time in new[] { 5.8, 6d, 6.2 })
        {
            request = request with { To = request.To + 4 * Vector3.UnitX };
            Assert.True(driver.KeepForRetarget(driver.ActiveRequest, request.To, request.Floor));
            var change = driver.Go(request, 133, time, character: 1);
            Assert.Equal(GoResult.Retargeted, change.Result);
            Assert.Same(trip, driver.Trip);
            Assert.Equal(phase, trip.Phase);
            Assert.Null(change.Plan);
            Assert.Equal(request.To, trip.Request.To);
            Assert.True(trip.Variation.SkipShortcuts);
        }
        return request;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MovingTheGoalAfterRecoveryUsesThePlayersNearTheNewStoppingPlace(bool viaTravel)
    {
        var (driver, request, _) = WalkIntoPost(222, variedEnd: true);
        var trip = driver.Trip!;
        var retry = driver.Tick(AtPost(5)).Plan!;
        driver.Planned(new TripPlan([new TripLeg(LegKind.Walk, [retry.From, retry.To])], false, "", null), 5.1);
        // This player was outside the search radius around the previous destination.
        var goal = request.To - 15 * Vector3.UnitZ;
        var player = goal - 2.8f * Vector3.UnitZ;
        Assert.True(driver.KeepForRetarget(driver.ActiveRequest, goal, RouteFloor.Exact));
        if (viaTravel) driver.Stop(now: 5.2); // An explicit interruption, not just another move.
        var move = driver.Go(request with { To = goal, Occupied = [player] }, 133, 5.2, character: 1);
        Assert.Equal(viaTravel ? GoResult.Started : GoResult.Retargeted, move.Result);
        Assert.Equal(player, Assert.Single(move.Plan!.Occupied));
        Assert.Equal(player, Assert.Single(driver.Trip!.Request.Occupied));
        Assert.True(driver.Trip.Variation.SkipShortcuts);
    }

    [Fact]
    public void TravelStillStopsOrdinaryWalksAndKeepsOnlyItsOwnPendingQuery()
    {
        var (driver, request, _) = WalkIntoPost(50);
        var goal = request.To + 4 * Vector3.UnitX;
        Assert.False(driver.KeepForRetarget(driver.ActiveRequest, goal, RouteFloor.Exact));
        driver.Stop(now: 1);
        driver.Go(request, 133, 2, character: 1);
        Assert.True(driver.KeepForRetarget(driver.ActiveRequest, goal, RouteFloor.Exact));
        Assert.False(driver.KeepForRetarget(null, goal, RouteFloor.Exact));
        Assert.False(driver.KeepForRetarget(driver.ActiveRequest + 1, goal, RouteFloor.Exact));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnOrdinaryRetargetStillReplacesThePreviousSearch(bool flying)
    {
        var (driver, request, _) = WalkIntoPost(0, mayFly: flying);
        var trip = driver.Trip!;
        if (flying)
        {
            request = request with { From = request.From + 6 * Vector3.UnitY, Mounted = true, Flying = true };
            driver.Planned(new TripPlan([new TripLeg(LegKind.Fly, [request.From, request.To])], false, "", null), 1);
            driver.Tick(new NavWorld(new TripSense(1.1, request.From, 0, true, true, false, false), 133));
        }
        var target = request with { To = request.To + 4 * Vector3.UnitX };
        Assert.NotNull(driver.Go(target, 133, 2, character: 1).Plan);
        var worker = trip.ReleaseQuery(2);
        var latest = target with { To = target.To + 4 * Vector3.UnitX };
        Assert.False(driver.KeepForRetarget(driver.ActiveRequest, latest.To, latest.Floor));
        var update = driver.Go(latest, 133, 2.1, character: 1);
        Assert.Equal(GoResult.Retargeted, update.Result);
        Assert.Equal(latest.To, update.Plan!.To);
        Assert.False(trip.OwnsQuery(worker));
        Assert.False(trip.Variation.SkipShortcuts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AReleasedRecoveryFollowUpCanFinishWhileTheTargetKeepsMoving(bool flying)
    {
        var (driver, request, _) = WalkIntoPost(222, mayFly: flying);
        var trip = driver.Trip!;
        Assert.NotNull(driver.Tick(AtPost(5)).Plan);
        var from = request.From + (flying ? 6 : 0) * Vector3.UnitY;
        request = request with { From = from, Mounted = flying, Flying = flying };
        TripPlan Route(Vector3 target) =>
            new([new TripLeg(flying ? LegKind.Fly : LegKind.Walk, [from, target])], false, "", null);
        driver.Planned(Route(request.To), 5.1);
        var sense = new TripSense(5.2, from, 0, flying, flying, false, false);
        driver.Tick(new NavWorld(sense, 133));
        Assert.Equal(flying ? TripPhase.Cruise : TripPhase.Walk, trip.Phase);
        var move = request with { To = request.To + 4 * Vector3.UnitX };
        Assert.NotNull(driver.Go(move, 133, 5.3, character: 1).Plan);
        var window = RoutePlanWindow.ForTrip(trip, 5.3);
        var worker = trip.ReleaseQuery(5.3);
        for (var i = 1; i <= 7; ++i)
        {
            move = move with { To = move.To + 4 * Vector3.UnitX };
            Assert.True(driver.KeepForRetarget(driver.ActiveRequest, move.To, move.Floor));
            var update = driver.Go(move, 133, 5.3 + i * .1, character: 1);
            Assert.Equal(GoResult.Retargeted, update.Result);
            Assert.Null(update.Plan);
            Assert.True(trip.OwnsQuery(worker));
            Assert.True(trip.Variation.SkipShortcuts);
        }
        // The character already has a usable route. A stale answer cannot send it
        // back towards the position it left while that search was running.
        Assert.False(driver.PlannedFor(worker, Route(worker.To), window, 6.1, out var latest, inAir: flying));
        Assert.Equal(move.To, latest!.To);
        Assert.Equal(request.To, trip.WayEnd);
        Assert.False(trip.OwnsQuery(worker));
        Assert.True(driver.Tick(new NavWorld(sense with { Time = 6.15 }, 133)).Move);
        Assert.True(driver.PlannedFor(trip.ReleaseQuery(6.2), Route(move.To), window, 6.3, out _, inAir: flying));
        Assert.Equal(move.To, trip.WayEnd);
    }

    [Fact]
    public void AReleasedRecoverySearchCanFinishWhileTheTargetKeepsMoving()
    {
        var (driver, request, _) = WalkIntoPost(222);
        var trip = driver.Trip!;
        var retry = driver.Tick(AtPost(5)).Plan!;
        var window = RoutePlanWindow.ForTrip(trip, 5);
        var owner = trip.ReleaseQuery(5);
        var latest = request;
        for (var i = 1; i <= 8; i++)
        {
            latest = latest with { To = latest.To + 4 * Vector3.UnitX };
            var change = driver.Go(latest, 133, 5 + i * .1, character: 1);
            Assert.EndsWith("waiting for the current search", trip.RetargetLine(latest.To, change.Plan));
            Assert.Equal(GoResult.Retargeted, change.Result);
            Assert.Null(change.Plan);
            Assert.Same(latest, trip.Request);
            Assert.True(trip.Variation.SkipShortcuts);
            Assert.Null(driver.Tick(AtPost(5 + i * .1)).Plan);
        }

        var first = new TripPlan([new TripLeg(LegKind.Walk, [retry.From, retry.To])], false, "", null);
        Assert.True(driver.PlannedFor(owner, first, window, 6, out var reaim, inAir: false));
        Assert.Same(latest, reaim);
        Assert.Equal(TripPhase.Walk, trip.Phase);
        Assert.Equal(retry.To, trip.WayEnd);
        Assert.True(driver.Tick(AtPost(6.1)).Move);
        Assert.False(driver.PlannedFor(owner, first, window, 6.2, out _, inAir: false));
        var updated = new TripPlan([new TripLeg(LegKind.Walk, [retry.From, latest.To])], false, "", null);
        Assert.True(driver.PlannedFor(trip.ReleaseQuery(6.3), updated, RoutePlanWindow.ForTrip(trip, 6.3), 6.5, out _, inAir: false));
        Assert.Equal(latest.To, trip.WayEnd);
        Assert.True(trip.Variation.SkipShortcuts);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void ReachingTheOldEndKeepsOnlyTheRemainingSearchWindow(bool waitingForMap, bool late)
    {
        var (driver, request, _) = WalkIntoPost(222);
        var trip = driver.Trip!;
        var retry = driver.Tick(AtPost(5)).Plan!;
        var owner = trip.ReleaseQuery(5);
        var latest = request with { To = request.To + 4 * Vector3.UnitX };
        Assert.Null(driver.Go(latest, 133, 5.1, character: 1).Plan);
        var first = new TripPlan([new TripLeg(LegKind.Walk, [retry.From, retry.To])], false, "", null);
        Assert.True(driver.PlannedFor(owner, first, RoutePlanWindow.ForTrip(trip, 5), 5.2, out var reaim, inAir: false));
        Assert.Same(latest, reaim);
        trip.QueueQuery();
        var follow = waitingForMap ? null : trip.ReleaseQuery(5.3);
        var window = RoutePlanWindow.ForTrip(trip, 5.3);
        Assert.Null(AtEnd(10).Plan);
        Assert.Same(trip, driver.Trip);
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        Assert.Equal(waitingForMap, trip.WaitingForReplanMap);
        Assert.Null(AtEnd(10.1).Plan);
        Assert.True(trip.Variation.SkipShortcuts);
        follow ??= trip.ReleaseQuery(10.1);
        var updated = new TripPlan([new TripLeg(LegKind.Walk, [retry.To, latest.To])], false, "", null);
        if (late)
        {
            Assert.False(driver.PlannedFor(follow, updated, window, 5.3 + window.Remaining(5.3).TotalSeconds, out _, inAir: false));
            Assert.False(driver.Busy);
            return;
        }
        Assert.True(driver.PlannedFor(follow, updated, window, 10.2, out _, inAir: false));
        Assert.Equal(TripPhase.Walk, trip.Phase);
        Assert.Equal(latest.To, trip.WayEnd);

        DriverOrder AtEnd(double time) => driver.Tick(new NavWorld(new TripSense { Time = time, Position = retry.To }, 133));
    }

    private static (TripDriver Driver, Trip Trip, TripRequest Retry) WalkingAfterThePost()
    {
        var (driver, request, _) = WalkIntoPost(222);
        var trip = driver.Trip!;
        var retry = driver.Tick(AtPost(5)).Plan!;
        driver.Planned(PlainWalk([retry.From, retry.To]), 5.1);
        return (driver, trip, retry);
    }

    [Theory]
    [InlineData(false, 5)]
    [InlineData(false, 20)]
    [InlineData(true, 5)]
    [InlineData(true, 20)]
    public void RidingPastTheFirstCornerDoesNotDiscardAUsableAnswer(bool snag, float distance)
    {
        var (driver, request, _) = WalkIntoPost(snag ? 222 : 0, mayFly: true);
        var trip = driver.Trip!;
        if (snag) Assert.NotNull(driver.Tick(AtPost(5)).Plan);
        var from = request.From;
        driver.Planned(PlainWalk([from, request.To]), 5.1);
        var latest = request with { Mounted = true, To = request.To + 4 * Vector3.UnitX };
        Assert.NotNull(driver.Go(latest, 133, 5.2, character: 1).Plan);
        var owner = trip.ReleaseQuery(5.2);
        var window = RoutePlanWindow.ForTrip(trip, 5.2);
        var pos = from + distance * Vector3.UnitZ;
        var answer = PlainWalk([from, from + 2 * Vector3.UnitZ, from + 28 * Vector3.UnitZ, latest.To]);
        var at = 5.2 + distance / 10;
        Assert.True(driver.PlannedFor(owner, answer, window, at, out var retry, inAir: false, position: pos));
        Assert.Null(retry);
        Assert.Equal(latest.To, trip.WayEnd);
        var order = driver.Tick(new NavWorld(new TripSense(at, pos, 0, true, false, false, false), 133));
        Assert.True(order.Move);
        Assert.True(MathF.Cos(order.Heading) > 0);
        Assert.Null(order.Plan);
    }

    [Fact]
    public void RunningOutOfTimeOnACoveredMapDoesNotReportMissingTiles()
    {
        var (driver, trip, request) = WalkingAfterThePost();
        var latest = request with { To = request.To + 4 * Vector3.UnitX };
        Assert.NotNull(driver.Go(latest, 133, 5.2, character: 1).Plan);
        var owner = trip.ReleaseQuery(5.2);
        var window = RoutePlanWindow.ForTrip(trip, 5.2);
        var at = 5.2 + window.Remaining(5.2).TotalSeconds;
        Assert.False(driver.PlannedFor(owner, PlainWalk([request.From, latest.To]), window, at, out _, inAir: false));
        driver.Tick(new NavWorld(new TripSense { Time = at, Position = request.To }, 133));
        var end = Assert.IsType<NavEnd>(driver.TakeEnd());
        Assert.False(end.Arrived);
        Assert.True(end.Failure!.Retryable);
        Assert.Null(end.Failure.MapRequest);
    }

    [Fact]
    public void ADepartedRouteThatCannotBeJoinedReplansOnceFromRest()
    {
        var (driver, trip, request) = WalkingAfterThePost();
        var latest = request with { Mounted = true, To = request.To + 4 * Vector3.UnitX };
        Assert.NotNull(driver.Go(latest, 133, 5.2, character: 1).Plan);
        var owner = trip.ReleaseQuery(5.2);
        var window = RoutePlanWindow.ForTrip(trip, 5.2);
        var pos = request.From + 12 * Vector3.UnitZ;
        var stale = PlainWalk([request.From, request.From + 4 * Vector3.UnitX, latest.To]);
        Assert.False(driver.PlannedFor(owner, stale, window, 6.4, out var retry, inAir: false, position: pos));
        Assert.Equal(latest.To, retry!.To);
        trip.QueueQuery();
        var wait = driver.Tick(new NavWorld(new TripSense(6.41, pos, 0, true, false, false, false), 133));
        Assert.False(wait.Move);
        Assert.Null(wait.Plan);
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        Assert.True(driver.PlannedFor(trip.ReleaseQuery(6.5), PlainWalk([pos, latest.To]), window, 7,
            out var another, inAir: false, position: pos));
        Assert.Null(another);
        Assert.Equal(TripPhase.Walk, trip.Phase);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, true, true)]
    public void AMatchingTargetCannotSendTheWalkerBackToAnOldDeparture(bool movedBack, bool beforeTick, bool linkFirst)
    {
        var (driver, trip, retry) = WalkingAfterThePost();
        var target = retry with { To = retry.To + 4 * Vector3.UnitX };
        Assert.NotNull(driver.Go(target, 133, 5.2, character: 1).Plan);
        var owner = trip.ReleaseQuery(5.2);
        if (movedBack)
        {
            Assert.Null(driver.Go(target with { To = target.To + 4 * Vector3.UnitX }, 133, 5.3, character: 1).Plan);
            Assert.Null(driver.Go(target, 133, 5.4, character: 1).Plan);
        }
        var end = new TripSense { Time = 10, Position = retry.To };
        var frame = beforeTick ? end with { Position = end.Position - Vector3.UnitZ } : end;
        Assert.Null(driver.Tick(new NavWorld(frame, 133)).Plan);
        Assert.Equal(beforeTick ? TripPhase.Walk : TripPhase.Replanning, trip.Phase);
        var corner = retry.From + 4 * Vector3.UnitX;
        var stale = linkFirst
            ? new TripPlan([TripLeg.Taking(Teleporter(retry.From, corner)), new TripLeg(LegKind.Walk, [corner, target.To])], false, "", null)
            : PlainWalk([retry.From, corner, target.To]);
        var window = RoutePlanWindow.ForTrip(trip, 5.2);
        Assert.False(driver.PlannedFor(owner, stale, window, 10.1, out var next, inAir: false, position: end.Position));
        // OwnNavigator queues the replacement before ticking the arrival frame.
        trip.QueueQuery();
        if (beforeTick) Assert.Null(driver.Tick(new NavWorld(end with { Time = 10.1 }, 133)).Plan);
        Assert.Equal(target.To, next!.To);
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        Assert.True(driver.PlannedFor(trip.ReleaseQuery(10.2), PlainWalk([end.Position, target.To]), window, 10.3, out _, inAir: false));
        Assert.Equal(target.To, trip.WayEnd);
    }

    [Theory]
    [InlineData(.7f)]
    [InlineData(.95f)]
    [InlineData(.7f, true)]
    public void ATargetThatMovesIntoReachEndsTheDetourWithoutAnotherSearch(float distance, bool playerInput = false)
    {
        var (driver, trip, retry) = WalkingAfterThePost();
        var target = retry with { To = retry.To + 4 * Vector3.UnitX };
        Assert.NotNull(driver.Go(target, 133, 5.2, character: 1).Plan);
        trip.QueueQuery();
        var end = new TripSense { Time = 10, Position = retry.To };
        Assert.Null(driver.Tick(new NavWorld(end, 133)).Plan);
        var before = target with { From = end.Position, To = retry.To + .7f * Vector3.UnitX };
        Assert.Equal(GoResult.Retargeted, driver.Go(before, 133, 10.1, character: 1).Result);
        var owner = trip.ReleaseQuery(10.2);
        var latest = before with { To = retry.To - distance * Vector3.UnitX };
        Assert.Null(driver.Go(latest, 133, 10.3, character: 1).Plan);
        var window = RoutePlanWindow.ForTrip(trip, 5.2);
        Assert.False(driver.PlannedFor(owner, PlainWalk([end.Position, before.To]), window, 10.4,
            out var reaim, inAir: false));
        Assert.Null(reaim);
        Assert.False(trip.QueryPending);
        var world = new NavWorld(end with { Time = 10.5 }, 133);
        var order = driver.Tick(playerInput ? world with { Input = InputSeen.Player } : world);
        Assert.False(order.Move);
        Assert.Null(order.Plan);
        var result = Assert.IsType<NavEnd>(driver.TakeEnd());
        if (playerInput)
        {
            Assert.True(result.Failure?.ByPlayer);
            Assert.False(result.Arrived);
            return;
        }
        Assert.True(result.Arrived);
        Assert.Null(driver.TakeEnd());
        Assert.Null(driver.Failure);
    }

    [Theory]
    [InlineData(0, false, true)]
    [InlineData(4, false, false)]
    [InlineData(0, true, false)]
    public void ANewTargetWithinReachNeedsTheRightFloorAndNoLanding(float height, bool landing, bool reached)
    {
        var (driver, request, _) = WalkIntoPost(222, mayFly: true);
        var trip = driver.Trip!;
        var start = driver.Tick(AtPost(5)).Plan!.From;
        var owner = trip.ReleaseQuery(5);
        var latest = request with { To = start + new Vector3(.3f, height, 0) };
        // Bring the target back to the character while the request is in flight.
        for (var shift = 10; shift <= 30; shift += 10)
            Assert.Null(driver.Go(request with { To = request.To - shift * Vector3.UnitZ }, 133, 5 + shift * .01, character: 1).Plan);
        Assert.Null(driver.Go(latest, 133, 5.4, character: 1).Plan);
        var leg = landing ? new TripLeg(LegKind.Fly, [start, request.To], Land: true)
            : new TripLeg(LegKind.Walk, [start, request.To]);
        var route = new TripPlan([leg], false, "", null);
        driver.PlannedFor(owner, route, RoutePlanWindow.ForTrip(trip, 5), 5.5, out var reaim, inAir: landing, position: start);
        if (reached)
        {
            Assert.Null(reaim);
            Assert.True(driver.Busy);
            Assert.Null(driver.Tick(AtPost(5.6)).Plan);
            Assert.True(driver.TakeEnd()?.Arrived);
        }
        else
        {
            var sense = AtPost(5.6).Character with { Mounted = landing, Flying = landing };
            driver.Tick(new NavWorld(sense, 133));
            Assert.Null(driver.TakeEnd());
            Assert.True(driver.Busy);
            Assert.NotEqual(TripEnd.Arrived, trip.Ended);
        }
    }

    [Fact]
    public void PacingAcrossTheArrivalRangeCannotRenewTheSearchOrHideItsTimeout()
    {
        var (driver, trip, request) = WalkingAfterThePost();
        var here = request.To;
        var far = request with { To = here + 4 * Vector3.UnitX };
        var near = request with { From = here, To = here - .9f * Vector3.UnitX };
        var window = RoutePlanWindow.ForTrip(trip, 6);
        Assert.NotNull(driver.Go(far, 133, 6, character: 1).Plan);
        trip.QueueQuery();
        Assert.Null(driver.Tick(At(7)).Plan);
        for (var now = 8; now <= 40; now += 4)
        {
            var owner = trip.ReleaseQuery(now);
            Assert.Null(driver.Go(near, 133, now + .1, character: 1).Plan);
            Assert.False(driver.PlannedFor(owner, PlainWalk([here, far.To]), window, now + .2,
                out var reaim, inAir: false, position: here));
            Assert.Null(reaim);
            Assert.Null(driver.Go(far, 133, now + .3, character: 1).Plan);
            var tick = driver.Tick(At(now + .4));
            Assert.Equal(far.To, tick.Plan!.To);
            window = RoutePlanWindow.ForTrip(trip, now + .4);
            Assert.Equal(TimeSpan.Zero, window.Remaining(41));
        }
        var last = trip.ReleaseQuery(40.5);
        Assert.False(driver.PlannedFor(last, PlainWalk([here, far.To]), window, 41, out _, inAir: false));
        Assert.False(driver.Busy);
        Assert.True(driver.Failure?.Retryable);
        Assert.Null(driver.Failure!.MapRequest);

        NavWorld At(double now) => new(new TripSense { Time = now, Position = here }, 133);
    }

    [Fact]
    public void ANewSearchFromTheOldEndpointCanAdvanceTowardsAMovingTarget()
    {
        var (driver, trip, retry) = WalkingAfterThePost();
        var target = retry with { To = retry.To + 10 * Vector3.UnitZ };
        Assert.NotNull(driver.Go(target, 133, 5.2, character: 1).Plan);
        trip.QueueQuery();
        var end = new TripSense { Time = 10, Position = retry.To };
        Assert.Null(driver.Tick(new NavWorld(end, 133)).Plan);
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        var owner = trip.ReleaseQuery(10.1);
        var latest = target with { From = end.Position, To = target.To + 4 * Vector3.UnitZ };
        Assert.Null(driver.Go(latest, 133, 10.2, character: 1).Plan);
        var approach = PlainWalk([end.Position, target.To]);
        Assert.True(driver.PlannedFor(owner, approach, RoutePlanWindow.ForTrip(trip, 5.2), 10.3,
            out var reaim, inAir: false));
        Assert.Equal(latest.To, reaim!.To);
        Assert.True(driver.Tick(new NavWorld(end with { Time = 10.4 }, 133)).Move);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(.4f, .5f)]
    public void AnObsoleteFollowUpCannotTurnBackAtTheOldEndOrRenewTheSearchDeadline(float x, float y)
    {
        var (driver, trip, retry) = WalkingAfterThePost();
        var target = retry with { To = retry.To + 4 * Vector3.UnitX };
        Assert.NotNull(driver.Go(target, 133, 5.2, character: 1).Plan);
        var window = RoutePlanWindow.ForTrip(trip, 5.2);
        var old = trip.ReleaseQuery(5.2);
        target = target with { To = target.To + 4 * Vector3.UnitX };
        Assert.Null(driver.Go(target, 133, 5.3, character: 1).Plan);
        var end = new TripSense { Time = 10, Position = retry.To };
        Assert.Null(driver.Tick(new NavWorld(end, 133)).Plan);
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        var stale = PlainWalk([retry.From, retry.From + 4 * Vector3.UnitX, old.To]);
        Assert.False(driver.PlannedFor(old, stale, window, 10.1, out var next, inAir: false));
        Assert.Equal(target.To, next!.To);
        for (var second = 11; second <= 40; ++second)
        {
            var owner = trip.ReleaseQuery(second);
            target = target with { To = retry.To + (second % 2 == 0 ? 8 : 4) * Vector3.UnitX };
            Assert.Null(driver.Go(target, 133, second + .1, character: 1).Plan);
            Assert.False(driver.PlannedFor(owner, PlainWalk([retry.To, retry.To + new Vector3(x, y, 0)]), window, second + .2,
                out var reaim, inAir: false));
            if (!window.CanRetry(second + .2))
            {
                Assert.Null(reaim);
                Assert.False(driver.Busy);
                Assert.True(driver.Failure?.Retryable);
                return;
            }
            Assert.Equal(target.To, reaim!.To);
            Assert.Equal(TripPhase.Replanning, trip.Phase);
        }
        Assert.Fail("Each answer renewed the original deadline.");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DroppingTheOnlySearchAtTheOldEndAsksAgainOnTheNextFrame(bool released)
    {
        var (driver, trip, retry) = WalkingAfterThePost();
        var latest = retry with { To = retry.To + 4 * Vector3.UnitX };
        Assert.NotNull(driver.Go(latest, 133, 5.2, character: 1).Plan);
        trip.QueueQuery();
        var dropped = released ? trip.ReleaseQuery(5.3) : null;
        Assert.Null(AtEnd(10).Plan);
        Assert.Equal(TripPhase.Replanning, trip.Phase);

        trip.CancelQuery();
        var replacement = Assert.IsType<TripRequest>(AtEnd(10.02).Plan);
        Assert.Equal(latest.To, replacement.To);
        Assert.Equal(retry.To, replacement.From);
        Assert.True(trip.Variation.SkipShortcuts);
        Assert.Null(AtEnd(10.04).Plan);
        var owner = trip.ReleaseQuery(10.05);
        var window = RoutePlanWindow.ForTrip(trip, 10.05);
        if (dropped != null) Assert.False(driver.PlannedFor(dropped, TripPlan.Fail("obsolete"), window, 10.06, out _, inAir: false));
        Assert.True(driver.PlannedFor(owner, PlainWalk([retry.To, latest.To]), window, 10.08, out _, inAir: false));
        Assert.True(AtEnd(10.1).Move);

        DriverOrder AtEnd(double time) => driver.Tick(new NavWorld(new TripSense { Time = time, Position = retry.To }, 133));
    }

    [Fact]
    public void ReachingTheOldEndStillReportsAFailedFollowUpSearch()
    {
        var (driver, request, _) = WalkIntoPost(222);
        var trip = driver.Trip!;
        var retry = driver.Tick(AtPost(5)).Plan!;
        driver.Planned(new TripPlan([new TripLeg(LegKind.Walk, [retry.From, retry.To])], false, "", null), 5.1);
        var latest = request with { To = request.To + 4 * Vector3.UnitX };
        Assert.NotNull(driver.Go(latest, 133, 5.2, character: 1).Plan);
        trip.QueueQuery();
        var follow = trip.ReleaseQuery(5.3);
        var failed = TripPlan.Fail("no tiles", retryable: true) with { NeedsTiles = true };
        Assert.True(driver.PlannedFor(follow, failed, RoutePlanWindow.ForTrip(trip, 5.3), 5.4, out _, inAir: false));
        var id = driver.ActiveRequest;
        var order = driver.Tick(new NavWorld(new TripSense { Time = 10, Position = retry.To }, 133));
        Assert.Null(order.Plan);
        Assert.False(driver.Busy);
        var failure = Assert.IsType<NavFailure>(driver.TakeEnd()?.Failure);
        Assert.Equal(failed.Failure, failure.Text);
        Assert.Equal(id, failure.MapRequest);
    }

    [Fact]
    public void ARecoveryWaitsForTheLatestRouteBeforeStartingToMount()
    {
        var (driver, request, _) = WalkIntoPost(222, mayFly: true);
        var trip = driver.Trip!;
        var retry = driver.Tick(AtPost(5)).Plan!;
        var owner = trip.ReleaseQuery(5);
        var latest = request with { To = request.To + 4 * Vector3.UnitX };
        Assert.Null(driver.Go(latest, 133, 5.2, character: 1).Plan);
        var route = new TripPlan([new TripLeg(LegKind.Walk, [retry.From, retry.To])], true, "", null);
        Assert.True(driver.PlannedFor(owner, route, RoutePlanWindow.ForTrip(trip, 5), 5.3, out var reaim, inAir: false));
        Assert.Same(latest, reaim);
        var follow = trip.ReleaseQuery(5.31);
        Assert.Equal(TripPress.None, driver.Tick(AtPost(5.4)).Press);
        Assert.Null(driver.Tick(AtPost(5.5)).Plan);
        Assert.True(driver.PlannedFor(follow, PlainWalk([retry.From, latest.To]), RoutePlanWindow.ForTrip(trip, 5), 5.6,
            out _, inAir: false));
        Assert.Equal(TripPhase.Walk, trip.Phase);
        Assert.True(driver.Tick(AtPost(5.7)).Move);
        Assert.True(trip.Variation.SkipShortcuts);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARecoveryFlightAlreadyInTheAirStartsMovingWhileTheNewGoalIsPlanned(bool flyingWhenGoalMoved)
    {
        var (driver, request, _) = WalkIntoPost(222, mayFly: true);
        var trip = driver.Trip!;
        var air = request.From + 6 * Vector3.UnitY;
        var retry = Fly(5).Plan!;
        Assert.True(retry.InAir);
        var owner = trip.ReleaseQuery(5);
        Assert.False(owner.InAir);
        var latest = request with { From = air, Mounted = true, Flying = flyingWhenGoalMoved };
        for (var i = 1; i <= 4; i++)
        {
            latest = latest with { To = latest.To + 4 * Vector3.UnitX };
            Assert.Null(driver.Go(latest, 133, 5 + i * .1, character: 1).Plan);
        }
        var first = new TripPlan([new TripLeg(LegKind.Fly, [air, retry.To])], false, "", null);
        Assert.True(driver.PlannedFor(owner, first, RoutePlanWindow.ForTrip(trip, 5), 5.5, out var reaim, inAir: true));
        Assert.Same(latest, reaim);
        Assert.Null(Fly(5.51).Plan);
        var flight = Fly(5.53);
        Assert.True(flight.Move);
        Assert.Null(flight.Plan);
        Assert.Equal(TripPhase.Cruise, trip.Phase);
        Assert.True(trip.Variation.SkipShortcuts);

        DriverOrder Fly(double time) => driver.Tick(new NavWorld(new TripSense(time, air, 0, true, true, false, false), 133));
    }

    [Fact]
    public void ALandingBeforeTheAnswerDoesNotUseTheFlightStateFromTheMovingTarget()
    {
        var (driver, request, _) = WalkIntoPost(222, mayFly: true);
        var trip = driver.Trip!;
        var air = request.From + 6 * Vector3.UnitY;
        var flying = new TripSense(5, air, 0, true, true, false, false);
        var retry = driver.Tick(new NavWorld(flying, 133)).Plan!;
        var owner = trip.ReleaseQuery(5);
        var moved = retry with { To = retry.To + 4 * Vector3.UnitX };
        Assert.True(moved.InAir);
        Assert.Null(driver.Go(moved, 133, 5.2, character: 1).Plan);
        var first = new TripPlan([new TripLeg(LegKind.Fly, [air, retry.To])], false, "", null);
        var landed = AtPost(5.5).Character with { Mounted = true };
        Assert.True(driver.PlannedFor(owner, first, RoutePlanWindow.ForTrip(trip, 5), 5.5, out var reaim,
            inAir: landed.Flying || landed.Diving));
        Assert.Same(moved, reaim);
        Assert.Equal(TripPhase.TakeOff, trip.Phase);
        trip.QueueQuery();
        var wait = driver.Tick(new NavWorld(landed, 133));
        Assert.Null(wait.Plan);
        Assert.False(wait.Move);
        Assert.Equal(TripPress.None, wait.Press);
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        // The player can leave the ground again while the new route waits for tiles.
        var airborne = flying with { Time = 5.7 };
        Assert.Null(driver.Tick(new NavWorld(airborne, 133)).Plan);
        var resumed = trip.Departing(reaim!, airborne.Position, airborne.Mounted, airborne.Flying, airborne.Diving);
        Assert.Equal(moved.To, resumed.To);
        Assert.True(resumed.InAir);
        var flight = new TripPlan([new TripLeg(LegKind.Fly, [air, moved.To])], false, "", null);
        Assert.True(driver.PlannedFor(trip.ReleaseQuery(5.8), flight, RoutePlanWindow.ForTrip(trip, 5), 5.9,
            out var another, inAir: true, position: air));
        Assert.Null(another);
        Assert.Equal(TripPress.None, driver.Tick(new NavWorld(airborne with { Time = 6 }, 133)).Press);
        Assert.Equal(TripPhase.Cruise, trip.Phase);
    }

    [Fact]
    public void AFailedSearchForThePreviousGoalCanReaimOnlyWithinTheOriginalBudget()
    {
        var (driver, request, _) = WalkIntoPost(222);
        var trip = driver.Trip!;
        Assert.NotNull(driver.Tick(AtPost(5)).Plan);
        var first = trip.ReleaseQuery(5);
        var window = RoutePlanWindow.ForTrip(trip, 5);
        var moved = request with { To = request.To + 4 * Vector3.UnitX };
        Assert.Null(driver.Go(moved, 133, 6, character: 1).Plan);
        Assert.False(driver.PlannedFor(first, TripPlan.Fail("old goal"), window, 7, out var retry, inAir: false));
        Assert.Same(moved, retry);
        Assert.False(trip.Over);
        var second = trip.ReleaseQuery(7);
        Assert.Null(driver.Go(request, 133, 8, character: 1).Plan);
        Assert.False(driver.PlannedFor(second, TripPlan.Fail("late"), window, 5 + window.Remaining(5).TotalSeconds, out var expired, inAir: false));
        Assert.Null(expired);
        Assert.False(driver.Busy);
        Assert.True(driver.Failure!.Retryable);
    }

    [Fact]
    public void ARecoverySearchThatAlreadyReachesTheMovingTargetDoesNotPlanAgain()
    {
        var (driver, request, _) = WalkIntoPost(222);
        var trip = driver.Trip!;
        var retry = driver.Tick(AtPost(5)).Plan!;
        var owner = trip.ReleaseQuery(5);
        var moved = request with { To = request.To + 4 * Vector3.UnitX };
        Assert.Null(driver.Go(moved, 133, 5.2, character: 1).Plan);
        var returned = request with { To = request.To + .4f * Vector3.UnitX };
        Assert.Null(driver.Go(returned, 133, 5.4, character: 1).Plan);
        var answer = new TripPlan([new TripLeg(LegKind.Walk, [retry.From, retry.To])], false, "", null);
        Assert.True(driver.PlannedFor(owner, answer, RoutePlanWindow.ForTrip(trip, 5), 6, out var reaim, inAir: false));
        Assert.Null(reaim);
        Assert.Same(returned, trip.Request);
        Assert.Equal(TripPhase.Walk, trip.Phase);
        Assert.True(trip.Variation.SkipShortcuts);
    }

    [Fact]
    public void MovingBeforeTheNextRecoveryQueryDoesNotLaunchTwoSearches()
    {
        var (driver, request, _) = WalkIntoPost(222);
        var trip = driver.Trip!;
        Assert.NotNull(driver.Tick(AtPost(5)).Plan);
        driver.Planned(new TripPlan([new TripLeg(LegKind.Walk, [request.From, request.To])], false, "", null), 5.1);
        Assert.True(trip.MapChanged(6));
        var moved = request with { To = request.To + 4 * Vector3.UnitX };
        var change = driver.Go(moved, 133, 6.1, character: 1);
        Assert.Equal(GoResult.Retargeted, change.Result);
        Assert.Null(change.Plan);
        Assert.Equal(moved.To, driver.Tick(AtPost(6.2)).Plan!.To);
        Assert.Null(driver.Tick(AtPost(6.3)).Plan);
    }

    [Fact]
    public void MovingWhileTheRecoveryMapIsPendingKeepsTheFallbackRestrictions()
    {
        var (driver, request, _) = WalkIntoPost(222, mayFly: true);
        var trip = driver.Trip!;
        var pending = driver.Tick(AtPost(5)).Plan! with { MayFly = false, WalkOff = false, WalkOffMissed = true };
        var latest = request with { To = request.To + 4 * Vector3.UnitX };
        var change = driver.Go(latest, 133, 6, waitingForMap: true, character: 1);
        Assert.Equal(GoResult.Retargeted, change.Result);
        Assert.True(trip.WaitingForReplanMap);
        var refreshed = trip.MapDestination(pending);
        Assert.Equal(latest.To, refreshed.To);
        Assert.False(refreshed.MayFly);
        Assert.False(refreshed.WalkOff);
        Assert.True(refreshed.WalkOffMissed);
        Assert.Equal(latest.To, trip.ReleaseQuery(7).To);
        Assert.False(trip.WaitingForReplanMap);
        Assert.Null(driver.Tick(AtPost(7.1)).Plan);
    }

    [Fact]
    public void ATargetThatKeepsMovingCannotExtendTheRecoveryQueryForever()
    {
        var (driver, request, _) = WalkIntoPost(222);
        var trip = driver.Trip!;
        Assert.NotNull(driver.Tick(AtPost(5)).Plan);
        for (var second = 1; second <= Trip.PlanLimit.TotalSeconds; second++)
        {
            var goal = request.To + (second % 2 == 0 ? 0 : 3) * Vector3.UnitX;
            var now = 5 + second;
            Assert.Equal(GoResult.Retargeted, driver.Go(request with { To = goal }, 133, now, character: 1).Result);
            Assert.Equal(goal, trip.ReleaseQuery(now).To);
            driver.Tick(AtPost(now));
            Assert.Equal(TripPhase.Replanning, trip.Phase);
            Assert.True(trip.Variation.SkipShortcuts);
        }
        driver.Tick(AtPost(5 + Trip.PlanLimit.TotalSeconds + .02));
        Assert.Equal(TripPhase.Failed, trip.Phase);
        Assert.Equal(1, trip.Asides);
    }

    private static bool BlockedByPost(TripRequest request, TripPlan plan, Vector3 post)
    {
        var trip = new Trip(request, 1, openAhead: null, exact: true);
        trip.Planned(plan, 0);
        var order = TripOrder.Still();
        for (var i = 0; i < 360 && !trip.Over && !order.Replan; i++)
            order = trip.Tick(new TripSense(i / 60d, i == 0 ? request.From : post, 0, request.Mounted, false, false, false));
        Assert.True(order.Replan);
        Assert.Equal(1, trip.Asides);
        return trip.Variation.SkipShortcuts;
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void AShortCutPastTwoBendsMustPayForAnExpectedStandingTurn(bool room, bool reverse)
    {
        // The small detour saves 4.14 yalms, about a quarter second at 16 y/s.
        // On this path the mount loses more than that if it has to brake and turn in place.
        var (_, plan, _) = ShortcutBevel(true, room, reverse, 16, offset: 5);
        var scored = Assert.Single(plan.Considered).Plan;
        var way = Assert.Single(scored.Legs);
        Assert.Equal(room ? 4 : 6, way.Points.Count);
        Assert.Equal(way.Length / 16, scored.Seconds, 3);
    }

    [Fact]
    public void ADeeperCurveCannotOutvoteTheBlockedFirstTurnProbeWhenPricingAShortcut()
    {
        var join = new Vector3(0, 0, 15);
        var bevel = join + Heading(38) * 2.4f;
        Vector3[] around = [Vector3.Zero, new(5, 0, 5), new(5, 0, 10), join, bevel, bevel + Heading(76) * 12];
        var post = new Vector3(0, 0, 16.523f);
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, around))
        {
            Walls = [around[1]],
            Clear = (a, b) => !around.Contains(a) || !around.Contains(b) || a == Vector3.Zero && b == join,
            Fits = line => line.All(p => Vector3.Distance(p, post) >= 0.55f),
        };

        // There is room deeper inside, but the steering only uses consecutive clear cuts.
        Vector3[] direct = [around[0], join, bevel, around[^1]];
        var budget = RiddenTurn.MostCorners;
        var (inside, swing) = RiddenTurn.Room(maps, direct, TripLeg.NoPins, 16, ref budget);
        Assert.Null(inside);
        Assert.Null(swing);
        var request = OnFoot(around[0], around[^1]) with { MayMount = true, Mounted = true };
        var plan = Plan(maps, request, new TripVariation(1, true), new TripTimeModel { RideSpeed = 16 });
        Assert.Equal(around, Assert.Single(Assert.Single(plan.Considered).Plan.Legs).Points);
    }

    [Theory]
    [InlineData(39, true)]
    [InlineData(40, false)]
    public void EarlierSharpTurnsUseUpTheProbeBudgetBeforeTheShortcut(int turns, bool cut)
    {
        var prefix = new List<Vector3> { Vector3.Zero };
        for (var i = 0; i <= turns; i++)
            prefix.Add(prefix[^1] - (i % 2 == 0 ? Vector3.UnitZ : Vector3.UnitX) * 20);
        prefix.Reverse();
        var join = new Vector3(0, 0, 15);
        var bevel = join + Heading(38) * 0.5f;
        Vector3[] around = [.. prefix, new(5, 0, 5), new(5, 0, 10), join, bevel, bevel + Heading(76) * 12];
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, around))
        {
            Walls = [around[^5]],
            Clear = (a, b) => !around.Contains(a) || !around.Contains(b) || a == Vector3.Zero && b == join,
        };
        var plan = WalkShortcuts.Apply(maps, PlainWalk(around), RouteKind.Ground, false, new TripVariation(1, true),
            default, rideSpeed: 16);
        Assert.Equal(cut ? around.Length - 2 : around.Length, Assert.Single(plan.Legs).Points.Count);
    }

    [Theory]
    [InlineData(.4f)]
    [InlineData(1.5f)]
    public void TooLittleRoomToTurnBeforeTheFirstBendCostsTimeEvenWithAnOpenExit(float exit)
    {
        // The two bends meet well after the first one. By the time the short exit permits
        // a turn, the rider has reached the first bend and has to turn on the spot.
        var join = new Vector3(0, 0, 15);
        var bevel = join + Heading(21) * 2.4f;
        Vector3[] around = [Vector3.Zero, new(2, 0, 5), new(2, 0, 10), join, bevel, bevel + Heading(42) * exit];
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, around))
        {
            Walls = [around[1]],
            Clear = (a, b) => !around.Contains(a) || !around.Contains(b) || a == Vector3.Zero && b == join,
        };
        var plan = WalkShortcuts.Apply(maps, PlainWalk(around), RouteKind.Ground, false, new TripVariation(1, true),
            default, rideSpeed: 12);
        Assert.Equal(around, Assert.Single(plan.Legs).Points);
    }

    [Theory]
    [InlineData(16)]
    [InlineData(20)]
    public void TwoVeryCloseBendsPayForBrakingBeforeOneLateStride(float speed)
    {
        // A 100 ms stride can cross both corners. Slowing starts before the first
        // reach, but only 0.05 yalms remain between the corners at that point.
        const float gap = .05f;
        var (_, plan, _) = ShortcutBevel(true, false, false, speed, offset: 16, gap: gap);
        var leg = Assert.Single(plan.Legs);
        var approach = speed * .1f - gap - .35f - .6f;
        var extra = (approach + gap) * (1f / (speed * .1f) - 1f / speed);
        Assert.True(leg.ShortcutTurnSeconds >= 76f / 300 + extra - .00001f);
    }

    [Fact]
    public void TheScoreIncludesTheLongerSlowApproachToASquareFirstBend()
    {
        // A 90 degree entry cannot turn into the next step at full speed.
        // At 16 y/s the 16 yalms saved don't pay for the early braking.
        var (_, plan, _) = ShortcutBevel(true, false, true, 16, offset: 12, degrees: 35, gap: 2.4f, exitDegrees: 125);
        Assert.Equal(6, Assert.Single(Assert.Single(plan.Considered).Plan.Legs).Points.Count);
    }

    [Fact]
    public void ABlockedBendAlsoCostsTheSlowApproachBeforeTheFirstCorner()
    {
        // Saving 10.59 yalms would cover the second step and a turn at the curve's peak
        // rate. It does not cover slowing before the first corner and turning on the spot.
        foreach (var reverse in new[] { false, true })
        {
            var (_, plan, _) = ShortcutBevel(true, false, reverse, 16, offset: 9);
            Assert.Equal(6, Assert.Single(Assert.Single(plan.Considered).Plan.Legs).Points.Count);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ALongStraightShortcutCannotPayForASlowOneElsewhereOnTheRide(bool reverse)
    {
        var join = new Vector3(0, 0, 15);
        var bevel = join + Heading(38) * .5f;
        Vector3[] around = [new(0, 0, -30), new(16, 0, -25), new(16, 0, -20), new(0, 0, -15),
            Vector3.Zero, new(5, 0, 5), new(5, 0, 10), join, bevel, bevel + Heading(76) * 12];
        Vector3[] expected = [around[0], .. around[3..]];
        if (reverse)
        {
            Array.Reverse(around);
            Array.Reverse(expected);
        }
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, around))
        {
            Walls = [new(5, 0, 5)],
            Clear = (a, b) => !around.Contains(a) || !around.Contains(b)
                || (a, b) == (expected[0], expected[1]) || (a, b) == (expected[^2], expected[^1])
                || (a, b) == (Vector3.Zero, join) || (a, b) == (join, Vector3.Zero),
            Fits = _ => false,
        };
        var plan = WalkShortcuts.Apply(maps, PlainWalk(around), RouteKind.Ground, false, new TripVariation(1, true),
            default, rideSpeed: 16);
        var leg = Assert.Single(plan.Legs);
        Assert.Equal(expected, leg.Points);
        var start = reverse ? expected.Length - 2 : 0;
        Assert.Equal([start], leg.ShortcutStarts);
        Assert.True(leg.Pinned.SetEquals([start, start + 1]));
        Assert.Equal(0, leg.ShortcutTurnSeconds);
    }

    [Fact]
    public void TwoShortcutsAtTheSameBendShareOneTurnButAFinalShortcutPaysForAnyNewDelay()
    {
        var join = new Vector3(0, 0, 15);
        var bevel = join + Heading(38) * .5f;
        var on = Heading(76);
        var side = Heading(-14) * 9;
        Vector3[] around = [Vector3.Zero, new(9, 0, 5), new(9, 0, 10), join,
            bevel, bevel + on * 5 + side, bevel + on * 10 + side, bevel + on * 15];
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, around))
        {
            Walls = [around[1], around[^2]],
            Clear = (a, b) => !around.Contains(a) || !around.Contains(b)
                || (a, b) == (Vector3.Zero, join) || (a, b) == (bevel, around[^1]),
            Fits = _ => false,
        };
        var variation = new TripVariation(1, true);
        var plan = WalkShortcuts.Apply(maps, PlainWalk(around), RouteKind.Ground, false, variation, default, rideSpeed: 16);
        var both = Assert.Single(plan.Legs);
        Assert.Equal([Vector3.Zero, join, bevel, around[^1]], both.Points);
        Assert.InRange(both.ShortcutTurnSeconds, .65f, .75f);

        var earlier = WalkShortcuts.Apply(maps, PlainWalk(around), RouteKind.Ground, true, variation, default, rideSpeed: 16);
        Assert.Equal([0], Assert.Single(earlier.Legs).ShortcutStarts);
        Assert.Equal(0, earlier.Legs[0].ShortcutTurnSeconds);
        var finish = WalkShortcuts.Apply(maps, earlier, RouteKind.Ground, false, variation, default, finishOnly: true, rideSpeed: 16);
        Assert.Same(earlier, finish);
    }

    [Fact]
    public void ALongerDetourStillPaysForAStandingTurnInTheScoreAndTheChosenRide()
    {
        var (_, plan, _) = ShortcutBevel(true, false, false, 16, offset: 10);
        var scored = Assert.Single(plan.Considered).Plan;
        var way = Assert.Single(scored.Legs);
        Assert.Equal(4, way.Points.Count);
        var original = 2 * MathF.Sqrt(125) + 5 + 0.5f + 12;
        Assert.InRange(scored.Seconds, way.Length / 16 + 0.2f, (original - 0.5f) / 16);
        Assert.Equal(scored.Seconds, Assert.Single(plan.Candidates).Seconds, 3);
        Assert.Equal(scored.Seconds, plan.Seconds, 3);
        Assert.Equal(plan.Seconds, Assert.Single(plan.Legs).Seconds, 3);
    }

    [Theory]
    [InlineData(true, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]
    public void TheMountChecksTheWholeBevelAtEitherEndOfAShortcut(bool exact, bool room, bool reverse)
    {
        var (_, plan, checkedCurve) = ShortcutBevel(exact, room, reverse);
        var leg = Assert.Single(plan.Legs);
        Assert.Equal(4, leg.Points.Count);
        var turn = RiddenTurn.CornerAt(leg.Points, 1, leg.Pinned);
        Assert.NotNull(turn);
        Assert.Equal(2, turn.Value.Last);
        Assert.Equal(76f, turn.Value.Turn * 180 / MathF.PI, 2);
        Assert.True(checkedCurve);
        Assert.Equal(room, leg.TurnRoom.ContainsKey(1));
        if (!room) Assert.Equal(0f, RiddenTurn.Safe(turn.Value));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APostOnTheRoundedJoinBlocksTheShortcutButOneFurtherDownTheOrdinaryWalkDoesNot(bool reverse)
    {
        var join = new Vector3(0, 0, 15);
        var exit = Heading(39);
        Vector3[] around = [Vector3.Zero, new(5, 0, 5), new(5, 0, 10), join, join + exit * 12];
        if (reverse) Array.Reverse(around);
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, around))
        {
            Walls = [around[2]],
            Clear = (a, b) => !around.Contains(a) || !around.Contains(b)
                || (a, b) == (Vector3.Zero, join) || (a, b) == (join, Vector3.Zero),
        };
        var request = OnFoot(around[0], around[^1]);
        var plan = Plan(maps, request, TripVariation.ExactMode);
        var path = Walk(plan);
        Assert.DoesNotContain(join, path);
        var outer = reverse ? path[1] : path[^2];
        Assert.InRange(Vector3.Distance(outer, join), 1.25f, 1.5f);
        Assert.False(BlockedByPost(request, plan, join + exit * 4));
        Assert.True(BlockedByPost(request, plan, outer));

        // The arc itself fits but the trimmed connection back to the ordinary walk fails.
        var clear = maps.Clear;
        maps.Clear = (a, b) => clear(a, b) && (reverse ? (a, b) != (around[0], outer) : (a, b) != (outer, around[^1]));
        var sharp = Plan(maps, request, TripVariation.ExactMode);
        Assert.Contains(join, Walk(sharp));
        Assert.False(BlockedByPost(request, sharp, outer));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ASingleRiddenJoinRoundsOnlyWhereTheArcHasSideRoom(bool exact)
    {
        var join = new Vector3(0, 0, 15);
        Vector3[] around = [Vector3.Zero, new(5, 0, 5), new(5, 0, 10), join, join + Heading(35) * 12];
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, around))
        {
            Walls = [around[1]],
            Clear = (a, b) => !(around.Contains(a) && around.Contains(b)) || (a == around[0] && b == join),
        };
        var request = OnFoot(around[0], around[^1]) with { MayMount = true, Mounted = true };
        var trip = new TripVariation(1, exact);
        var open = Walk(Plan(maps, request, trip));
        Assert.True(open.Count > 3);
        Assert.DoesNotContain(join, open);
        Assert.DoesNotContain(around[1], open);
        Assert.DoesNotContain(around[2], open);
        // A post beside the curve blocks its side rays. The original straight shortcut still fits.
        var clear = maps.Clear;
        maps.Clear = (a, b) => clear(a, b) && !(Vector3.Distance(a, b) < 3 && a.X < -0.1f && a.Z > 10);
        Assert.Equal([around[0], join, around[^1]], Walk(Plan(maps, request, trip)));

        // A trimmed stretch may end on the wrong floor, even when the arc itself fits.
        maps.Clear = (a, b) => clear(a, b) && !(a == around[0] && b == open[1]);
        Assert.Equal([around[0], join, around[^1]], Walk(Plan(maps, request, trip)));
        maps.Clear = (a, b) => clear(a, b) && !(a == open[^2] && b == around[^1]);
        Assert.Equal([around[0], join, around[^1]], Walk(Plan(maps, request, trip)));
    }

    [Theory]
    [InlineData(true, 12f)]
    [InlineData(false, 60f)]
    public void TheJoinStillRoundsAfterAnEarlierArcOrBowAddsPoints(bool exact, float approach)
    {
        var join = new Vector3(0, 0, 15);
        Vector3[] around = [new(-approach, 0, -14), new(0, 0, -14), Vector3.Zero, new(5, 0, 5), new(5, 0, 10), join, join + Heading(35) * 12];
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, around))
        {
            Walls = [around[3]],
            Clear = (a, b) => !(around.Contains(a) && around.Contains(b)) || (a == Vector3.Zero && b == join),
        };
        var request = OnFoot(around[0], around[^1]) with { MayMount = true, Mounted = true };
        var way = Walk(Plan(maps, request, new TripVariation(1, exact)));
        // The middle of the long approach bows well before the first corner arc.
        if (!exact) Assert.Contains(way, p => p.X < -20 && MathF.Abs(p.Z + 14) > 0.5f);
        Assert.True(way.Count(p => p.Z < 0) > 2);
        Assert.DoesNotContain(around[1], way);
        Assert.DoesNotContain(around[3], way);
        Assert.DoesNotContain(around[4], way);
        Assert.DoesNotContain(join, way);
        Assert.True(way.Count(p => p.Z > 0) > 2);
    }

    [Theory]
    [InlineData(false, -1, 1)]
    [InlineData(false, 1, -1)]
    [InlineData(true, -1, 1)]
    [InlineData(true, 1, -1)]
    [InlineData(false, 1, 1)]
    [InlineData(true, -1, -1)]
    public void APostBesideAWallCornerBlocksTheShortcut(bool reverse, int side, int wallSide)
    {
        // The first wall ends behind the start. The post stands two yalms beyond the corner.
        var wall = 10 + wallSide * 0.9f;
        var post = 10 + side * 1.05f;
        using var ground = Build(new ZoneScene.Builder().Floor(-10, -10, 40, 40, 0)
            .Block(new Vector3(wall - 0.4f, 0, -6), new Vector3(wall + 0.4f, 3, -0.5f))
            .Block(new Vector3(post - 0.3f, 0, 1.7f), new Vector3(post + 0.3f, 3, 2.3f)).Build());
        Vector3[] around = [new(10, 0, 0), new(10 - 4 * side, 0, 5), new(10 - 4 * side, 0, 15), new(10, 0, 20)];
        Assert.True(ground.WallDistance(around[0], 1)!.Value.Distance < Radius);
        Assert.True(ground.WallDistance(new Vector3(10, 0, 2), 1)!.Value.Distance < Radius);
        if (reverse) Array.Reverse(around);
        Assert.True(ground.GroundPathClear(around));
        Assert.True(ground.GroundTurnClear(around[0], around[^1]));
        var maps = new RealMaps(ground) { Given = new GroundPath(PathEnd.Complete, around) };
        var walk = Walk(Plan(maps, OnFoot(around[0], around[^1]), TripVariation.ExactMode));
        Assert.Contains(walk, p => MathF.Abs(p.X - 10) > 3);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public void ASideRayCanVetoAClearCentreAndWidthProbes(int side)
    {
        Vector3[] around = [Vector3.Zero, new(4, 0, 5), new(4, 0, 10), new(0, 0, 15)];
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, around))
        {
            Walls = [around[1]],
            Clear = (a, b) => !(a.X * side > 0 && b.X * side > 0 && a.Z == 0 && b.Z == 15),
        };
        Assert.Contains(Walk(Plan(maps, OnFoot(around[0], around[^1]), TripVariation.ExactMode)), p => p.X > 3);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheWalkCanPassInFrontOfAPostEvenWhenSkippingOneCornerHitsIt(bool exact)
    {
        // Old Gridania. The whole search took the far side of the post, even though the road is open.
        using var ground = Build(new ZoneScene.Builder().Floor(-10, -10, 40, 50, 0)
            .Block(new Vector3(8.2f, 0, 17.7f), new Vector3(8.8f, 3, 18.3f)).Build());
        Vector3[] around = [Vector3.Zero, new(10, 0, 18), new(10, 0, 21), new(6, 0, 26), new(6.5f, 0, 31), new(6.5f, 0, 34)];
        Assert.True(ground.GroundPathClear(around));
        Assert.False(ground.GroundTurnClear(around[0], around[2]));
        Assert.True(ground.GroundTurnClear(around[0], around[^1]));

        var maps = new RealMaps(ground) { Given = new GroundPath(PathEnd.Complete, around) };
        const int reportSeed = 2108641403;
        var plan = Plan(maps, OnFoot(around[0], around[^1]), new TripVariation(reportSeed, exact));
        var walk = Walk(plan);
        Assert.Equal(new[] { around[0], around[^1] }, walk);
        Assert.True(ground.GroundPathClear(walk));
        Assert.All(walk, p => Assert.True(p.X < 8));
        Assert.Equal(Vector3.Distance(around[0], around[^1]), plan.Legs[0].Length, 3);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RoundingAnEarlierCornerKeepsBothEndsOfTheCheckedLine(bool exact)
    {
        Vector3[] around = [new(-10, 0, -16), new(-4, 0, -16), Vector3.Zero, new(5, 0, 5),
            new(5, 0, 10), new(0, 0, 15), new(-3, 0, 24)];
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, around))
        {
            // Only the original shortcut can cross the opening.
            Clear = (a, b) => (a == around[2] && b == around[5]) || ((b.Z - a.Z < 14 || b.Z - a.Z > 16)
                && !(around.Contains(a) && around.Contains(b))),
            Walls = [around[2], around[5]],
        };
        var plan = Plan(maps, OnFoot(around[0], around[^1]), new TripVariation(1, exact));
        var points = Walk(plan);
        Assert.DoesNotContain(around[1], points);
        Assert.True(points.Count > 5); // The earlier corner was rounded.
        Assert.Equal(around[2], points[^3]);
        Assert.Equal(around[5], points[^2]);
    }

    [Fact]
    public void AnOffsetCanMoveBothJoinsOnlyWhileItsNewSidesAreClear()
    {
        Vector3[] around = [new(-4, 0, -16), Vector3.Zero, new(5, 0, 5), new(5, 0, 10), new(0, 0, 15), new(-3, 0, 24)];
        var rays = new List<(Vector3 From, Vector3 To)>();
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, around))
        {
            Clear = (a, b) =>
            {
                rays.Add((a, b));
                return !(around.Contains(a) && around.Contains(b)) || (a == around[1] && b == around[4]);
            },
            Walls = [around[1], around[4]],
        };
        var request = OnFoot(around[0], around[^1]);
        var trip = new TripVariation(1);
        var points = Walk(Plan(maps, request, trip));
        Assert.Equal(4, points.Count);
        Assert.NotEqual(around[1], points[1]);
        Assert.NotEqual(around[4], points[2]);
        var side = SideRoom.LeftOf(points[2] - points[1]) * WallOffsets.LeastOffEdge(maps);
        Assert.Contains((points[1], points[2]), rays);
        Assert.Contains((points[1] + side, points[2] + side), rays);
        Assert.Contains((points[1] - side, points[2] - side), rays);

        // Same offsets, now with just the left side blocked. The moved centre still fits.
        var clear = maps.Clear;
        maps.Clear = (a, b) => (a, b) != (points[1] + side, points[2] + side) && clear(a, b);
        Assert.True(maps.GroundTurnClear(points[1], points[2]));
        var kept = Walk(Plan(maps, request, trip));
        Assert.Equal([around[0], around[1], around[4], around[5]], kept);
    }

    [Theory]
    [InlineData(1, 0.80f, 0.20f, 0.6f)] // The wider retry fits both sides.
    [InlineData(1, 0.80f, 0.35f, 0f)]   // Even the wider retry clips a side. Keep the original line.
    [InlineData(4, 0.44f, 0.00f, 0.4f)] // Only the ordinary, smaller offset fits. Keep it.
    public void ATightExitMustFitTheContinuationAndBothSidesOfTheShortcut(int seed, float limit, float blocked, float least)
    {
        // Old Gridania. The first draw puts the exit too far out for the next stretch.
        // Half of it fits along the centre, but a side can now clip the wall at the join.
        var (leg, maps, trip) = TightExit(seed, limit, blocked);
        var exit = leg.Points[2];
        Assert.Equal(4, leg.Points.Count);
        var ordinary = new WallOffsets(maps, trip).Move(leg.Points, TripLeg.NoPins);
        Assert.InRange(Vector3.Distance(ordinary[2], exit), 0.4f, 0.5f);
        Assert.Equal(blocked == 0, WalkShortcuts.JoinsFit(maps, leg, ordinary, default));

        var moved = WalkShortcuts.Offset(maps, leg, new WallOffsets(maps, trip), default);
        if (least == 0) Assert.Equal(leg.Points, moved);
        else Assert.InRange(Vector3.Distance(moved[2], exit), least, limit);
        if (blocked == 0) Assert.Equal(ordinary, moved);
        Assert.True(WalkShortcuts.JoinsFit(maps, leg, moved, default));
        Assert.True(maps.GroundPathClear([moved[1], moved[2], moved[3]]));
    }

    [Fact]
    public void APartialRetryCannotLoseTheOffsetsFurtherAlongTheWalk()
    {
        // Enough checks for the first pass and the fallback, but not another whole pass.
        var (leg, maps, trip) = TightExit(1, 0.8f, 0.2f, following: 22);
        var fallback = new WallOffsets(maps, trip).Move(leg.Points, leg.Pinned);
        Assert.NotEqual(leg.Points[^2], fallback[^2]);
        var moved = WalkShortcuts.Offset(maps, leg, new WallOffsets(maps, trip), default);
        Assert.Equal(fallback[^2], moved[^2]);
    }

    private static (TripLeg, CornerWalls, TripVariation) TightExit(int seed, float limit, float blocked, int following = 0)
    {
        Vector3[] around = [new(-4, 0, -16), Vector3.Zero, new(5, 0, 5), new(5, 0, 10), new(0, 0, 15), new(-3, 0, 24),
            .. Enumerable.Range(1, following).Select(i => new Vector3(-3 - (i + 1) / 2 * 10, 0, 24 + i / 2 * 10))];
        var exit = around[4];
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, around))
        {
            Walls = [around[1], exit, .. around.Skip(6)],
            Fits = line => line[^1] != around[5] || Vector3.Distance(line[1], exit) <= limit,
            Clear = (a, b) => (!(around.Contains(a) && around.Contains(b)) || a == around[1] && b == exit)
                && (b == exit || Vector3.Distance(b, exit) >= blocked),
        };
        var trip = new TripVariation(seed);
        var leg = Assert.Single(WalkShortcuts.Apply(maps, PlainWalk(around), RouteKind.Ground, false, trip, default).Legs);
        return (leg, maps, trip);
    }

    [Fact]
    public void RejectedShortcutOffsetsStillMoveAnIndependentNeighbour()
    {
        Vector3[] around = [new(-12, 0, -22), new(-4, 0, -16), Vector3.Zero, new(5, 0, 5),
            new(5, 0, 10), new(0, 0, 15), new(-3, 0, 24)];
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, around))
        {
            Walls = [around[1], around[2], around[5]],
            Clear = (a, b) => !(around.Contains(a) && around.Contains(b)) || (a == around[2] && b == around[5]),
        };
        var trip = new TripVariation(1);
        var leg = Assert.Single(WalkShortcuts.Apply(maps, PlainWalk(around), RouteKind.Ground, false, trip, default).Legs);
        Assert.Equal(5, leg.Points.Count);
        var first = new WallOffsets(maps, trip).Move(leg.Points, TripLeg.NoPins);
        Assert.NotEqual(leg.Points[2], first[2]);
        var blocked = false;
        var clear = maps.Clear;
        maps.Clear = (a, b) =>
        {
            if (a != first[2] || b != first[3]) return clear(a, b);
            blocked = true;
            return false;
        };
        var moved = WalkShortcuts.Offset(maps, leg, new WallOffsets(maps, trip), default);
        Assert.True(blocked);
        Assert.NotEqual(leg.Points[1], moved[1]);
        Assert.Equal(leg.Points[2], moved[2]);
        Assert.Equal(leg.Points[3], moved[3]);
    }

    [Fact]
    public void ABlockedLinePastTheRejoinStillAllowsTheShorterCut()
    {
        Vector3[] around = [Vector3.Zero, new(5, 0, 5), new(5, 0, 10), new(0, 0, 15), new(0.5f, 0, 16)];
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, around))
        {
            // Room along the line is ample, but the full segment to the goal crosses a gate.
            Clear = (from, to) => from != around[0] || to != around[^1],
        };
        var walk = Walk(Plan(maps, OnFoot(around[0], around[^1]), TripVariation.ExactMode));
        Assert.Equal(new[] { around[0], around[^2], around[^1] }, walk);
    }

    [Fact]
    public void TheWalkCanLeaveAnEdgeIfTheWholeShortcutIsWalkableAndItsInteriorIsWide()
    {
        using var ground = Build(OneWall());
        var start = ground.Nearest(new Vector3(21, 0, 4), 1f, 1f, walkOnly: true)!.Value + Vector3.UnitX * 0.02f;
        Vector3[] around = [start, new(30, 0, 20), new(30, 0, 23), new(27, 0, 38)];
        Assert.True(ground.GroundTurnClear(start, around[^1]), $"start {start}, wall {ground.WallDistance(start, 1)}");
        Assert.True(ground.FreeWidth(start, around[^1], 1f)!.Value.Left < Radius);

        var maps = new RealMaps(ground) { Given = new GroundPath(PathEnd.Complete, around) };
        var walk = Walk(Plan(maps, OnFoot(start, around[^1]), TripVariation.ExactMode));
        Assert.Equal(new[] { start, around[^1] }, walk);
    }

    [Fact]
    public void AShorterWalkNeedsRoomOnBothSidesOfTheNewLine()
    {
        Vector3[] around = [Vector3.Zero, new(4, 0, 5), new(4, 0, 10), new(0, 0, 15)];
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, around))
        {
            Room = (_, _, reach) => new SideRoom(reach, 0.1f),
        };
        var walk = Walk(Plan(maps, OnFoot(around[0], around[^1]), TripVariation.ExactMode));
        Assert.Contains(walk, p => p.X > 3);
    }

    [Theory]
    [InlineData(true, 0.8f)]
    [InlineData(false, 0.8f)]
    [InlineData(true, 2.8f)]
    [InlineData(false, 2.8f)]
    public void AShortcutAtAWallLeavesRoomOnTheShortStepBesideIt(bool reverse, float length)
    {
        // The direct line and both its sides fit, but the next step would follow the map edge.
        var join = new Vector3(0, 0, 15);
        var next = join + Heading(10) * length;
        Vector3[] around = [Vector3.Zero, new(5, 0, 5), new(5, 0, 10), join, next, next + Heading(25) * 10];
        if (reverse) Array.Reverse(around);
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, around))
        {
            Walls = [join, (join + next) / 2, next],
            Clear = (a, b) => !(around.Contains(a) && around.Contains(b))
                || (a == Vector3.Zero && b == join) || (a == join && b == Vector3.Zero),
        };
        var request = OnFoot(around[0], around[^1]);
        var way = Walk(Plan(maps, request, TripVariation.ExactMode));
        Assert.Contains(way, p => p.X > 4 && p.Z <= 11);

        // Same angles and distances with space off the wall.
        maps.Walls = [join, next];
        var open = Walk(Plan(maps, request, TripVariation.ExactMode));
        Assert.DoesNotContain(open, p => p.X > 4 && p.Z <= 11);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AShortcutMustNotTurnAShortStepIntoASharpBendAtEitherEnd(bool reverse)
    {
        // Solution Nine. A shortcut across the bend left a 44 degree turn into a 0.72 yalm step.
        Vector3[] way = [new(-350, 0, 157.8f), new(-320, 0, 160), new(-308.8f, 0, 163),
            new(-308.4f, 0, 163.4f), new(-305.8f, 0, 167.8f), new(-305.4f, 0, 168.4f)];
        var (a, b) = (way[0], way[4]);
        if (reverse) Array.Reverse(way);
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, way))
        {
            Walls = [way[2]],
            Clear = (from, to) => (from == a && to == b) || (from == b && to == a)
                || (!way.Contains(from) && !way.Contains(to) && Vector3.Distance(from, to) > 35),
        };
        var walk = Walk(Plan(maps, OnFoot(way[0], way[^1]), TripVariation.ExactMode));
        Assert.Equal(way, walk);
    }

    [Fact]
    public void TheRunUpToATightCornerSurvivesAShortcut()
    {
        // A one-yalm step leads straight into a right angle. Keep the approach used to ease that bend.
        Vector3[] way = [Vector3.Zero, new(5, 0, 3), new(10, 0, 3), new(15, 0, 0), new(16, 0, 0), new(16, 0, 8)];
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, way))
        {
            Clear = (from, to) => (!way.Contains(from) && !way.Contains(to)) || (from == way[0] && to == way[3]),
            Walls = [way[1]],
        };
        var walk = Walk(Plan(maps, OnFoot(way[0], way[^1]), TripVariation.ExactMode));
        Assert.Contains(walk, p => p.Z > 2 && p.X < 12);
    }

    [Theory]
    [InlineData(20, 0, 18.5f, true)]
    [InlineData(17, 1.5f, 16, false)] // The spot fits, but would force a 56 degree turn at the pinned join.
    public void AVariedEndRejoinsAfterTheShortcutOnlyIfTheTurnFits(float endZ, float spotX, float spotZ, bool accepted)
    {
        using var ground = Build(new ZoneScene.Builder().Floor(-10, -10, 30, 40, 0).Build());
        Vector3[] around = [Vector3.Zero, new(5, 0, 5), new(5, 0, 10), new(0, 0, 15), new(0, 0, endZ)];
        var spot = new Vector3(spotX, 0, spotZ);
        var request = OnFoot(around[0], around[^1]) with { VariedEnd = true, Range = 2.5f };
        Vector3? rejoin = null;
        var maps = new RealMaps(ground)
        {
            Search = (from, to) =>
            {
                if (to != spot) return new GroundPath(PathEnd.Complete, around);
                rejoin = from;
                return new GroundPath(PathEnd.Complete, [from, to]);
            },
        };
        var plan = Plan(maps, request, new TripVariation(1) { EndSpot = spot });
        Assert.Equal(accepted ? spot : (Vector3?)null, plan.EndSpot);
        Assert.Equal(around[^2], rejoin);
        Assert.Equal([around[0], around[^2], accepted ? spot : around[^1]], Walk(plan));
    }

    [Fact]
    public async Task AVariedStopMustLeaveRoomOnTheNewStepOutOfTheShortcut()
    {
        var join = new Vector3(0, 0, 15);
        var goal = new Vector3(0, 0, 18);
        var spot = new Vector3(0, 0, 16.5f);
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, [join, spot])) { Walls = [join] };
        var request = OnFoot(Vector3.Zero, goal) with { VariedEnd = true, Range = 2.5f };
        var variation = new TripVariation(1) { EndSpot = spot };
        var plain = PlainWalk([Vector3.Zero, new(5, 0, 5), new(5, 0, 10), join, goal]);
        var plan = WalkShortcuts.Apply(maps, plain, RouteKind.Ground, true, variation, default);
        Assert.Equal(spot, (await EndSpot.Place(maps, request, plan, variation, default)).EndSpot);
        maps.Walls = [join, (join + spot) / 2];
        var blocked = await EndSpot.Place(maps, request, plan, variation, default);
        Assert.Null(blocked.EndSpot);
        Assert.Equal([Vector3.Zero, join, goal], Walk(blocked));
    }

    [Fact]
    public void AnOffsetOnTheNeighbourMustLeaveRoomOnTheStepOutOfTheShortcut()
    {
        var join = new Vector3(0, 0, 15);
        var next = new Vector3(0, 0, 18);
        var plan = PlainWalk([Vector3.Zero, new(5, 0, 5), new(5, 0, 10), join, next, next + Heading(25) * 10]);
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, plan.Legs[0].Points))
        {
            Walls = [join, next],
            Clear = (a, b) => a != Vector3.Zero || b == join,
        };
        var variation = new TripVariation(1);
        var leg = Assert.Single(WalkShortcuts.Apply(maps, plan, RouteKind.Ground, false, variation, default).Legs);
        Assert.Equal(4, leg.Points.Count);
        var open = WalkShortcuts.Offset(maps, leg, new WallOffsets(maps, variation), default);
        Assert.NotEqual(next, open[2]);
        maps.Walls = [join, next, (join + open[2]) / 2];
        var blocked = WalkShortcuts.Offset(maps, leg, new WallOffsets(maps, variation), default);
        Assert.Equal(next, blocked[2]);
    }

    [Fact]
    public void MovingOnlyANeighbourMustNotSharpenThePinnedTurn()
    {
        Vector3[] around = [Vector3.Zero, new(5, 0, 5), new(5, 0, 10), new(0, 0, 15), new(1.26f, 0, 16.8f), new(1.26f, 0, 26.8f)];
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, around))
        {
            Clear = (a, b) => !(around.Contains(a) && around.Contains(b)) || (a == around[0] && b == around[3]),
            Walls = [around[4]],
        };
        var points = Walk(Plan(maps, OnFoot(around[0], around[^1]), new TripVariation(1)));
        Assert.Equal(around[3], points[1]);
        Assert.True(RiddenTurn.TurnAt(points[0], points[1], points[2]) <= RiddenTurn.SharpCorner);
    }

    [Fact]
    public void AShortWalkDoesNotRequestFlightForTheOriginalDetour()
    {
        using var ground = Build(new ZoneScene.Builder().Floor(-10, -10, 30, 30, 0).Build());
        Vector3[] around = [Vector3.Zero, new(18, 0, 0), new(18, 0, 6), new(0, 0, 6)];
        var maps = new RealMaps(ground) { Given = new GroundPath(PathEnd.Complete, around) };
        var request = OnFoot(around[0], around[^1]) with { MayMount = true, MayFly = true };
        var plan = Plan(maps, request, TripVariation.ExactMode);
        Assert.Equal([around[0], around[^1]], Walk(plan));
        Assert.Equal(0, maps.FlightChecks);
    }

    [Fact]
    public void TheMountDecisionUsesTheShorterWalk()
    {
        Vector3[] around = [Vector3.Zero, new(18, 0, 0), new(18, 0, 6), new(0, 0, 6)];
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, around));
        var request = OnFoot(around[0], around[^1]) with { MayMount = true };
        var times = new TripTimeModel { RunSpeed = 5, RideSpeed = 12 };
        var plan = Plan(maps, request, TripVariation.ExactMode, times);
        Assert.Equal(new[] { around[0], around[^1] }, Walk(plan));
        Assert.False(plan.MountFirst);
        var scored = Assert.Single(plan.Considered).Plan;
        Assert.False(scored.MountFirst);
        Assert.Equal(Walk(plan), Walk(scored));
        Assert.Equal(WaypointTurns.Radius(times.RunSpeed, flying: false), scored.Legs[0].Turn);
        Assert.Equal(6 / times.RunSpeed, plan.Seconds, 3);
        Assert.Equal(plan.Seconds, Assert.Single(plan.Candidates).Seconds);
        Assert.Equal(RouteRisk.Of(scored, request, maps, CancellationToken.None), plan.Risk);
    }

    [Theory]
    [InlineData(2f)]
    [InlineData(8f)]
    [InlineData(18f)]
    public void AShortcutDoesNotGrazeAPostEvenNearTheEnds(float z)
    {
        using var ground = Build(new ZoneScene.Builder().Floor(-10, -10, 40, 40, 0)
            .Block(new Vector3(10.75f, 0, z - 0.3f), new Vector3(11.35f, 3, z + 0.3f)).Build());
        Vector3[] around = [new(10, 0, 0), new(6, 0, 5), new(6, 0, 15), new(10, 0, 20)];
        Assert.True(ground.GroundTurnClear(around[0], around[^1]));
        Assert.True(ground.WallDistance(new Vector3(10, 0, z), 1f)!.Value.Distance < Radius);

        var maps = new RealMaps(ground) { Given = new GroundPath(PathEnd.Complete, around) };
        var walk = Walk(Plan(maps, OnFoot(around[0], around[^1]), TripVariation.ExactMode));
        Assert.Contains(walk, p => p.X < 7);
    }

    private static TripPlan PlainWalk(Vector3[] points) => new([new TripLeg(LegKind.Walk, points)], false, "", null);

    private static TripPlan Shorten(RealMaps maps, TripPlan plan, RouteKind kind = RouteKind.Ground, TripVariation? variation = null)
        => WalkShortcuts.Apply(maps, plan, kind, varyEnd: false, variation ?? new TripVariation(1), CancellationToken.None);

    [Fact]
    public void OnlyAnOrdinaryWalkCanLoseItsCorners()
    {
        using var ground = Build(new ZoneScene.Builder().Floor(0, 0, 30, 30, 0).Build());
        var maps = new RealMaps(ground);
        Vector3[] way = [new(10, 0, 5), new(15, 0, 10), new(15, 0, 15), new(10, 0, 20)];
        var plan = PlainWalk(way);
        var walk = plan.Legs[0];
        Assert.Equal([way[0], way[^1]], Walk(Shorten(maps, plan)));

        void Unchanged(TripPlan original, RouteKind kind = RouteKind.Ground, TripVariation? trip = null)
            => Assert.Equal(original, Shorten(maps, original, kind, trip));

        Unchanged(plan, RouteKind.SecondGround);
        Unchanged(plan with { Through = way[1] });
        Unchanged(plan, trip: new TripVariation(1) { Through = way[1] });
        Unchanged(plan with { StuckYalms = 1f });
        Unchanged(plan with { Legs = [walk with { Pinned = new HashSet<int> { 1 } }] });
        Unchanged(plan with { Legs = [walk with { Drop = 1 }] });

        var next = way[^1] + Vector3.UnitZ * 3;
        var jump = new GroundLink(way[^1], next, LinkKind.Jump, false, 1);
        Unchanged(plan with { Legs = [walk with { Crossing = jump }] });
        Unchanged(plan with { Legs = [walk, new(LegKind.Crossing, [way[^1], next], Crossing: jump)] });
        Unchanged(plan with { Legs = [walk, new(LegKind.Walk, [way[^1], next])] });

        maps.Given = new GroundPath(PathEnd.Complete, way);
        var precise = OnFoot(way[0], way[^1]) with { PreciseEnd = true, Range = 0.3f };
        Assert.Equal(way, Walk(Plan(maps, precise, TripVariation.ExactMode)));
    }

    [Fact]
    public void AnOpenDeckAboveAPostDoesNotGiveTheWalkBelowAShortcut()
    {
        using var ground = Build(new ZoneScene.Builder().Floor(0, 0, 30, 30, 0)
            .Block(new(9, 0, 12), new(11, 2, 13))
            .Floor(0, 0, 30, 30, 4).Build());
        var maps = new RealMaps(ground);
        static Vector3[] Route(float y) => [new(10, y, 5), new(15, y, 10), new(15, y, 15), new(10, y, 20)];
        var lower = Route(0);
        var upper = Route(4);
        Assert.True(ground.GroundPathClear(lower));
        Assert.False(ground.GroundTurnClear(lower[0], lower[^1]));
        Assert.Equal([upper[0], upper[^1]], Walk(Shorten(maps, PlainWalk(upper))));
        Assert.Equal(lower, Walk(Shorten(maps, PlainWalk(lower))));
    }

    [Fact]
    public void KeepAnEarlierPassUnderTheGoalWhenTheGroundMayRiseToIt()
    {
        // A 20-yalm stretch can cross a crest four yalms above its ends.
        Vector3[] around = [Vector3.Zero, new(0, 0, 20), new(5, 0, 20), new(10, 0, 20), new(15, 0, 30), new(0, 4, 10)];
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, around))
        {
            Clear = (a, b) => !around.Contains(a) || !around.Contains(b) || a == around[0] && b == around[3],
            Walls = [around[1]],
        };
        var plan = PlainWalk(around);
        Assert.Same(plan, WalkShortcuts.Apply(maps, plan, RouteKind.Ground, false, TripVariation.ExactMode, default));
    }

    [Theory]
    [InlineData(2.9f)]
    [InlineData(-2.9f)]
    public void ASnagOnANarrowRiseOrDipBetweenTheWidthProbesStillBlocksTheShortcut(float height)
    {
        var scene = new ZoneScene.Builder().Floor(0, 0, 30, 13, 0).Floor(0, 17, 30, 30, 0);
        var crest = scene.Mesh([new(0, 0, 13), new(30, 0, 13), new(30, height, 15), new(0, height, 15),
            new(30, 0, 17), new(0, 0, 17)], [0, 2, 1, 0, 3, 2, 3, 4, 2, 3, 5, 4]);
        using var ground = Build(scene.Place(crest, Matrix4x4.Identity, origin: ColliderOrigin.Terrain).Build());
        Vector3[] around = [new(10, 0, 5), new(15, 0, 10), new(15, 0, 20), new(10, 0, 25)];
        var maps = new RealMaps(ground) { Given = new GroundPath(PathEnd.Complete, around) };
        var request = OnFoot(around[0], around[^1]);
        var plan = Plan(maps, request, TripVariation.ExactMode);
        Assert.Equal([around[0], around[^1]], Walk(plan));
        // The character stands on the scene's surface. The baked map can smooth out the dip.
        Assert.True(BlockedByPost(request, plan, new(10, height, 15)));
    }

    [Theory]
    [InlineData(4, true)]
    [InlineData(9, false)]
    public void ASnagOnTheCrestCountsOnlyOnTheFloorTheShortcutFollows(float height, bool blocks)
    {
        var scene = new ZoneScene.Builder();
        var hill = scene.Mesh([new(0, -2, 0), new(30, -2, 0), new(30, 4, 15), new(0, 4, 15),
            new(30, -2, 30), new(0, -2, 30)], [0, 2, 1, 0, 3, 2, 3, 4, 2, 3, 5, 4]);
        using var ground = Build(scene.Place(hill, Matrix4x4.Identity, origin: ColliderOrigin.Terrain)
            .Floor(0, 10, 30, 20, 9).Build());
        Vector3[] around = [new(10, 0, 5), new(15, 2, 10), new(15, 2, 20), new(10, 0, 25)];
        var maps = new RealMaps(ground) { Given = new GroundPath(PathEnd.Complete, around) };
        var request = OnFoot(around[0], around[^1]);
        var plan = Plan(maps, request, TripVariation.ExactMode);
        Assert.Equal([around[0], around[^1]], Walk(plan));
        var post = ground.WallDistance(new(10, height, 15), 1)!.Value.At;
        Assert.InRange(post.Y, height - 0.3f, height + 0.3f);
        Assert.Equal(blocks, BlockedByPost(request, plan, post));
    }

    [Theory]
    [InlineData(4)]
    [InlineData(-4)]
    [InlineData(4, 8)]
    [InlineData(-4, 8)]
    [InlineData(4, 15)]
    [InlineData(-4, 15)]
    [InlineData(4, 8, 22)]
    [InlineData(-4, 8, 22)]
    [InlineData(4, 8, 8.5f)]
    [InlineData(-4, 8, 8.5f)]
    [InlineData(4, 8, 22, 2)]
    [InlineData(-4, 8, 22, 2)]
    [InlineData(4, 8, 22, 3)]
    [InlineData(-4, 8, 22, 3)]
    [InlineData(9, 8, 22, 3)]
    [InlineData(-9, 8, 22, 3)]
    // The crest itself is the only confirmed point between two gaps.
    [InlineData(4, 14, 15.5f, 2)]
    [InlineData(-4, 14, 15.5f, 2)]
    [InlineData(9, 13, 15.5f, 4)]
    [InlineData(-9, 13, 15.5f, 4)]
    // At the next readable sample the other deck is closer to the last height than the slope.
    [InlineData(4, 6.5f, 17.5f, 13)]
    [InlineData(-4, 6.5f, 17.5f, 13)]
    [InlineData(9, 5.5f, 0, 5)]
    [InlineData(9, 5.5f, 19, 5)]
    [InlineData(9, 5.5f, 22.5f, 5)]
    [InlineData(-9, 5.5f, 22.5f, 5)]
    [InlineData(4, 5.5f, 17.5f, 15)]
    [InlineData(-4, 5.5f, 17.5f, 15)]
    public void ARejectedCurveReadDoesNotMoveTheSnagToAnotherDeckAtTheHeightOfTheEnds(
        float height, float missingZ = 0, float secondGap = 0, int missedSamples = 1)
    {
        var scene = new ZoneScene.Builder();
        var slope = scene.Mesh([new(0, -height / 2, 0), new(30, -height / 2, 0), new(30, height, 15), new(0, height, 15),
            new(30, -height / 2, 30), new(0, -height / 2, 30)], [0, 2, 1, 0, 3, 2, 3, 4, 2, 3, 5, 4]);
        using var ground = Build(scene.Place(slope, Matrix4x4.Identity, origin: ColliderOrigin.Terrain)
            .Floor(0, 13, 30, 17, 0).Build());
        Vector3[] around = [new(10, 0, 5), new(15, height / 2, 10), new(15, height / 2, 20), new(10, 0, 25)];
        var maps = new RealMaps(ground)
        {
            Given = new GroundPath(PathEnd.Complete, around),
            RejectCurves = true,
            MissingFloor = p => InGap(p.Z, missingZ) || InGap(p.Z, secondGap),
        };
        var request = OnFoot(around[0], around[^1]);
        var plan = Plan(maps, request, TripVariation.ExactMode);
        Assert.Equal([around[0], around[^1]], Walk(plan));
        var post = ground.WallDistance(new(10.9f, height, 15), 1)!.Value.At;
        var deck = ground.WallDistance(new(10.9f, 0, 15), 1)!.Value.At;
        Assert.True(MathF.Abs(post.Y - deck.Y) > PathFollower.FloorRise);
        Assert.True(BlockedByPost(request, plan, post));
        Assert.False(BlockedByPost(request, plan, deck));

        bool InGap(float z, float start) => z > start - .1f && z < start + .5f * (missedSamples - 1) + .1f;
    }

    [Theory]
    [InlineData(false, 0, 4, .9f, true)]
    [InlineData(true, .9f, 0, 0, true)]
    [InlineData(false, 0, 4, 0, true)]
    [InlineData(true, 0, 0, 0, true)]
    [InlineData(false, 0, 2, 0, false)]
    public void AShortcutCrossingItselfChecksEachPassOnItsOwnFloor(bool reverse, float x, float y, float z, bool blocks)
    {
        Vector3[] ramp = [new(0, 0, -12), new(0, 0, 6), new(6, 2, 6), new(6, 4, 0), new(-12, 4, 0)];
        Assert.Equal(blocks, BlockedOnRamp(ramp, reverse, new Vector3(x, y, z)));
    }

    [Theory]
    [InlineData(false, 0, 4, true)]
    [InlineData(true, 0, 4, true)]
    [InlineData(false, .5f, 0, true)]
    [InlineData(true, .5f, 0, true)]
    [InlineData(false, 0, 2, false)]
    [InlineData(true, .5f, 2, false)]
    [InlineData(false, .5f, 0, true, .7f)]
    [InlineData(true, .5f, 0, true, .7f)]
    [InlineData(false, 0, 4, true, .7f)]
    [InlineData(true, 0, 4, true, .7f)]
    [InlineData(false, .5f, 0, true, .81f)]
    [InlineData(true, .5f, 0, true, .81f)]
    [InlineData(false, 0, 4, true, .81f)]
    [InlineData(true, 0, 4, true, .81f)]
    [InlineData(false, .5f, 0, false, 2.1f)]
    [InlineData(true, 0, 4, false, 2.1f)]
    public void ATightSwitchbackCanReturnOnAnotherFloorWithoutLeavingReach(bool reverse, float z, float y, bool blocks, float x = 0)
    {
        Vector3[] ramp = [new(-10, 0, 0), new(.8f, 0, 0), new(.8f, 4, .5f), new(-10, 4, .5f)];
        Vector3[] sampled = [ramp[0], ramp[1], new(.8f, 1, .125f), new(.8f, 2, .25f), new(.8f, 3, .375f), ramp[2], ramp[3]];
        var post = new Vector3(x, y, z);
        Assert.Equal(blocks, BlockedOnRamp(ramp, reverse, post));
        Assert.Equal(blocks, BlockedOnRamp(sampled, reverse, post));
    }

    private static bool BlockedOnRamp(Vector3[] ramp, bool reverse, Vector3 post)
    {
        if (reverse) Array.Reverse(ramp);
        var leg = new TripLeg(LegKind.Walk, ramp) { ShortcutLines = ramp.Zip(ramp.Skip(1)).ToArray() };
        var plan = new TripPlan([leg], false, "", null);
        return BlockedByPost(OnFoot(ramp[0], ramp[^1]), plan, post);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(.00001f)]
    public void TwoPassesDirectlyAboveEachOtherCanShareAProjectedCorner(float seam)
    {
        Vector3[] ramp = [new(-10, 0, 0), new(0, 0, 0), new(seam, 4, 0), new(10, 4, 0)];
        Assert.True(BlockedOnRamp(ramp, false, new Vector3(0, 4, .1f)));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(3, true)]
    [InlineData(.5f, false)]
    public void APostUnderACrestCannotMatchALowerSampleFurtherDownTheSlope(float height, bool blocks)
    {
        var a = new Vector3(0, 0, 10);
        var b = new Vector3(0, 0, 20);
        var crest = new Vector3(0, 3, 15);
        var slope = new Vector3(0, 2.4f, 16);
        var leg = new TripLeg(LegKind.Walk, [a, b]) { ShortcutLines = [(a, crest), (crest, slope), (slope, b)] };
        var plan = new TripPlan([leg], false, "", null);
        Assert.Equal(blocks, BlockedByPost(OnFoot(a, b), plan, new Vector3(0, height, 15)));
    }

    [Fact]
    public void AShortcutAcrossASlopeNeedsBothSidesWithinAStepOfTheCentre()
    {
        var scene = new ZoneScene.Builder();
        var slope = scene.Mesh([new(0, 0, 0), new(30, 30, 0), new(30, 30, 30), new(0, 0, 30)], [0, 2, 1, 0, 3, 2]);
        using var ground = Build(scene.Place(slope, Matrix4x4.Identity, origin: ColliderOrigin.Terrain).Build());
        var maps = new RealMaps(ground);
        Vector3 At(float x, float z) => ground.WallDistance(new(x, x, z), 1)!.Value.At;
        // A start half a yalm above the map still reaches the centre, but the downhill side is out of reach.
        Vector3[] way = [At(10, 5) + Vector3.UnitY * 0.5f, At(14, 10), At(14, 15), At(10, 20)];
        var side = Vector3.UnitX * WallOffsets.LeastOffEdge(maps);
        Assert.True(ground.GroundPathClear(way));
        Assert.True(ground.GroundTurnClear(way[0], way[^1]));
        Assert.False(ground.GroundTurnClear(way[0] - side, way[^1] - side));
        Assert.Equal(way, Walk(Shorten(maps, PlainWalk(way))));
    }
}
