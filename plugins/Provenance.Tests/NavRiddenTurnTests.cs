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
/// A mount riding round the sharp corners the planner left plain: an eased turn (the rate grows and falls back smoothly, its peak
/// under the cap) started before the corner and cut as deep as the room the map shows there, each corner cut a little differently;
/// pinned corners (a jump's run-up, a gate's lead-in) passed at their point and turned standing; one turn at a time; and the ride
/// within the map's margin of the lines the planner checked at any frame rate, at 16 yalms a second and through a hitch.
/// </summary>
public class NavRiddenTurnTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TravelCanChangeModeAfterTheSnaggedWalkHasFinished(bool flight)
    {
        var (driver, request, at, ended) = FinishedBlockedWalk();
        var next = flight ? request with { MayFly = !request.MayFly } : request with { RideFollows = !request.RideFollows };
        Assert.Equal(GoResult.Started, driver.Go(next, 133, ended + 1, character: 1).Result);
        Assert.Equal(at, driver.Trip!.ShortcutSnagAt);
        Assert.True(driver.Trip.Variation.SkipShortcuts);
    }

    [Fact]
    public void AFrameWithNoCharacterReadKeepsTheFinishedWalksSnagForTheReissue()
    {
        var (driver, request, at, ended) = FinishedBlockedWalk();
        driver.ResolveCharacter(0, 133, ended + 0.2);
        Assert.Equal(GoResult.Started, driver.Go(request with { MayFly = !request.MayFly }, 133, ended + 0.5, character: 1).Result);
        Assert.Equal(at, driver.Trip!.ShortcutSnagAt);
    }

    [Fact]
    public void AModeChangeLongAfterTheSnaggedWalkFinishedStartsWithoutItsSnag()
    {
        // Travel gave up after the walk; a later run to the same goal with flight off is a trip of its own.
        var (driver, request, _, ended) = FinishedBlockedWalk();
        var next = request with { MayFly = !request.MayFly };
        Assert.Equal(GoResult.Started, driver.Go(next, 133, ended + TripDriver.FinishedSnagCarry + 1, character: 1).Result);
        Assert.Null(driver.Trip!.ShortcutSnagAt);
    }

    private static (TripDriver Driver, TripRequest Next, double SnagAt, double Ended) FinishedBlockedWalk()
    {
        var (driver, request, now, at) = DriverAtBlockedBend();
        driver.Planned(new TripPlan([new TripLeg(LegKind.Walk, [request.From, request.To])], false, "", null), now);
        var feet = new TripSense(now + 1, request.To, 0, true, false, false, false);
        driver.Tick(new NavWorld(feet, 133));
        Assert.False(driver.Busy);
        Assert.True(driver.TakeEnd()?.Arrived);
        return (driver, request with { From = feet.Position }, at, feet.Time);
    }

    [Theory]
    [InlineData("zone")]
    [InlineData("character")]
    [InlineData("zoneVisit")]
    [InlineData("characterSwitch")]
    [InlineData("goal")]
    [InlineData("floor")]
    [InlineData("range")]
    [InlineData("unchanged")]
    [InlineData("refused")]
    public void OnlyTheNextMatchingModeChangeCanInheritTheFinishedWalksSnag(string change)
    {
        var (driver, request, _, ended) = FinishedBlockedWalk();
        var flip = request with { RideFollows = !request.RideFollows };
        if (change == "zoneVisit") driver.Tick(new NavWorld(new TripSense { Time = ended + 0.5 }, 134));
        if (change == "characterSwitch") driver.ResolveCharacter(2, 133, ended + 0.5);
        var other = change switch
        {
            "goal" => flip with { To = flip.To + Vector3.UnitX },
            "floor" => flip with { Floor = RouteFloor.Nearby },
            "range" => flip with { Range = flip.Range + 1 },
            "unchanged" => request,
            _ => flip,
        };
        driver.Go(other, change == "zone" ? 134u : 133u, ended + 1, character: change == "character" ? 2UL : 1UL,
            refusal: change == "refused" ? new NavFailure("busy") : null);
        Assert.Null(driver.Trip?.ShortcutSnagAt);
        driver.Go(flip, 133, ended + 2, character: 1);
        Assert.Null(driver.Trip!.ShortcutSnagAt);
    }

    [Fact]
    public void AModeRestartCanFollowTheLastLinkBeforeTheNextTick()
    {
        var (driver, request, now, at) = DriverAtBlockedBend();
        var lift = new NavLink(1, 133, LinkTableKind.Teleporter, new LinkHolder(LinkTrigger.Object, 2),
            request.From, request.To, 1, 0, 0, 0, [], false, 0, false, 0, "");
        driver.Planned(new TripPlan([TripLeg.Taking(lift)], false, "", null), now);
        driver.LinkTaken(now + 1, request.To);
        Assert.False(driver.Busy);
        var next = request with { From = request.To, RideFollows = !request.RideFollows };
        Assert.Equal(GoResult.Started, driver.Go(next, 133, now + 1.1, character: 1).Result);
        Assert.Equal(at, driver.Trip!.ShortcutSnagAt);
    }

    [Fact]
    public void ChangingRideModeNearAPadStartsANewWalkWithTheSnag()
    {
        var (driver, request, now, at) = DriverAtBlockedBend();
        var entry = request.From + 4 * Vector3.UnitZ;
        var pad = new NavLink(1, 133, LinkTableKind.Teleporter, new LinkHolder(LinkTrigger.Pad, 2),
            entry, entry + 30 * Vector3.UnitY, 1, 0, 0, 0, [], false, 0, false, 0, "");
        driver.Planned(new TripPlan([new TripLeg(LegKind.Walk, [request.From, entry]), TripLeg.Taking(pad)], false, "", null), now);
        var old = driver.Trip!;
        Assert.True(old.NearPad(request.From));
        var next = request with { RideFollows = !request.RideFollows };
        Assert.Equal(GoResult.Started, driver.Go(next, 133, now + .1, character: 1).Result);
        Assert.NotSame(old, driver.Trip);
        Assert.Equal(at, driver.Trip!.ShortcutSnagAt);
    }

    [Fact]
    public void AModeChangeDuringLandingSeedsANewTripInsteadOfUpdatingTheOldFlight()
    {
        var (driver, request, now, at) = DriverAtBlockedBend();
        var hover = request.To + TripPlanner.Hover * Vector3.UnitY;
        driver.Planned(new TripPlan([new TripLeg(LegKind.Fly, [hover + Vector3.UnitZ, hover], Land: true)], false, "", null), now);
        var flying = new TripSense(now + .1, hover, 0, true, true, false, false);
        driver.Tick(new NavWorld(flying, 133));
        driver.Tick(new NavWorld(flying with { Time = now + .2 }, 133));
        var old = driver.Trip!;
        Assert.Equal(TripPhase.Land, old.Phase);
        var next = request with { From = hover, Flying = true, MayFly = !request.MayFly };
        var change = driver.Go(next, 133, now + .3, character: 1);
        Assert.Equal(GoResult.Started, change.Result);
        Assert.Same(next, change.Plan);
        Assert.NotSame(old, driver.Trip);
        Assert.Equal(at, driver.Trip!.ShortcutSnagAt);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ChangingModeAtTheSameGoalKeepsTheOriginalSnag(bool flight)
    {
        var (driver, request, now, at) = DriverAtBlockedBend();
        driver.Planned(new TripPlan([new TripLeg(LegKind.Walk, [request.From, request.To])], false, "", null), now);
        var changed = flight ? request with { MayFly = !request.MayFly } : request with { RideFollows = !request.RideFollows };
        Assert.Equal(GoResult.Started, driver.Go(changed, 133, at + 61, character: 1).Result);
        Assert.Equal(at, driver.Trip!.ShortcutSnagAt);
        Assert.True(driver.Trip.Variation.SkipShortcuts);
    }

    private const float Deg = MathF.PI / 180f;

    /// <summary>A flat floor with crates on it: the walk as given, a line clear where it crosses no crate.</summary>
    private sealed class Floor : ITripMaps
    {
        public Vector3[] Way = [];
        public IReadOnlyList<GroundCrossing> Crossings = [];
        public readonly List<Box3> Crates = new();

        private bool Clear(Vector3 a, Vector3 b) => Crates.All(c => !c.IntersectsSegment(a, b));

        public Task<NavAnswer<GroundPath?>> Walk(Vector3 from, Vector3 to, CancellationToken cancel)
            => Task.FromResult(new NavAnswer<GroundPath?>(NavStatus.Ready, new GroundPath(PathEnd.Complete, Way, polygons: 9, links: Crossings)));
        public Task<NavStatus> FlightReady(CancellationToken cancel) => Task.FromResult(NavStatus.Ready);
        public Vector3? Lift(Vector3 point, AirMode mode) => point;
        public Vector3? AirNear(Vector3 point, AirMode mode, Vector3 from) => point;
        public AirPath Fly(Vector3 from, Vector3 to, AirMode mode) => AirPaths.Straight(from, to);
        public NavAnswer<float?> GroundUnder(Vector3 point, float depth) => new(NavStatus.Ready, null);
        public bool? SmallIsland(Vector3 point) => false;
        public bool GroundTurnClear(Vector3 from, Vector3 to) => Clear(from, to);
        public IReadOnlyList<Vector3>? GroundCurve(IReadOnlyList<Vector3> points, float clearance)
            => points.Count >= 2 && points.Zip(points.Skip(1)).All(c => Clear(c.First, c.Second)) ? points : null;

        public void Crate(Vector3 centre, float half) => Crates.Add(new Box3(centre - new Vector3(half, 1, half), centre + new Vector3(half, 1, half)));
    }

    private static TripRequest Riding(Vector3 from, Vector3 to) => new(from, to, 1f, MayFly: false, MayMount: true, Mounted: true, Flying: false, Diving: false);

    private static TripPlan Plan(ITripMaps maps, TripRequest r, float speed = 12f, TripVariation? variation = null)
        => TripPlanner.Plan(maps, r, CancellationToken.None, variation: variation, times: new TripTimeModel { RideSpeed = speed }).GetAwaiter().GetResult();

    /// <summary>
    /// The mounted character as the trip moves it, at its speed times how far the input is pushed (a creep barely); as in game, it turns
    /// only while it gets movement input (standing, it stays facing as it was). One frame may be long (a hitch).
    /// </summary>
    private sealed class Rider(Vector3 at, float facing, float speed)
    {
        public double T;
        public Vector3 At = at;
        public float Facing = facing;
        public readonly List<(Vector3 At, TripOrder Order, TripPhase Phase, int Leg, double Dt)> Frames = new();
        /// <summary>The way it really faced on each frame, as the trip saw it.</summary>
        public readonly List<float> Facings = new();
        /// <summary>
        /// Turns at most this fast (radians a second) and moves the way it faces, as it comes round; null: faces the way it is sent at once.
        /// </summary>
        public float? TurnRate;

        public void Step(Trip trip, double dt)
        {
            var o = trip.Tick(new TripSense(T, At, Facing, Mounted: true, Flying: false, Diving: false, Busy: false));
            Frames.Add((At, o, trip.Phase, trip.Leg, dt));
            Facings.Add(Facing);
            if (o.Move)
            {
                Facing = TurnRate is { } rate
                    ? Heading.Wrap(Facing + Math.Clamp(Heading.Wrap(o.Heading - Facing), -rate * (float)dt, rate * (float)dt))
                    : o.Heading;
                At += Heading.Direction(Facing) * (speed * (o.Creep ? Trip.CreepInput : 1f) * (float)dt);
            }
            T += dt;
        }
    }

    private static Trip RidingToSpot(Vector3 spot, bool repeatEnd = false)
    {
        var request = Riding(Vector3.Zero, spot + Vector3.UnitZ * 2) with { VariedEnd = true, EndRange = 3.5f };
        var trip = new Trip(request, 5, openAhead: null, exact: true);
        var walk = new TripLeg(LegKind.Walk, repeatEnd ? [request.From, spot, spot] : [request.From, spot]);
        trip.Planned(new TripPlan([walk], false, "", null) { EndSpot = spot }, 0);
        return trip;
    }

    [Theory]
    [InlineData(0f, 19.45f, false)]
    [InlineData(1.2f, 20.7f, true)]
    public void RepeatingTheLastPointStillDistinguishesApproachFromOvershoot(float x, float z, bool overshot)
    {
        var trip = RidingToSpot(new Vector3(0, 0, 20), repeatEnd: true);
        // The intermediate point can pass at 0.6 yalms while the end still needs 0.5.
        var order = trip.Tick(new TripSense(0, new Vector3(x, 0, z), 0, true, false, false, false));

        Assert.Equal(TripPhase.Walk, trip.Phase);
        Assert.True(order.Move);
        Assert.Equal(overshot, order.Creep);
    }

    [Theory]
    [InlineData(0.55f, 60)]
    [InlineData(1.2f, 10)]
    [InlineData(2.5f, 5)]
    [InlineData(1.2f, 15, 180f)]
    public void ARiderWhoPassedBesideAVariedSpotReturnsWithoutCircling(float beside, int fps, float? turnDegrees = null)
    {
        var spot = new Vector3(0, 0, 20);
        var trip = RidingToSpot(spot);
        Assert.True(trip.ToEndSpot);

        // A late frame carries the mount from just before the spot to just beyond, out of its half-yalm reach.
        var rider = new Rider(new Vector3(beside, 0, 19.3f), 0, 12);
        rider.Step(trip, 1d / fps);
        rider.At = new Vector3(beside, 0, 20.7f);
        rider.Facing = 0;
        rider.TurnRate = turnDegrees * Deg;
        var miss = Vector3.Distance(rider.At, spot);
        for (var i = 0; i < fps * 3 && !trip.Over; i++) rider.Step(trip, 1d / fps);

        Assert.Equal(TripPhase.Done, trip.Phase);
        Assert.True(Vector3.Distance(rider.At, spot) <= 0.5f, $"stopped {rider.At} for {spot}");
        Assert.All(rider.Frames.Skip(1), frame => Assert.True(Vector3.Distance(frame.At, spot) <= miss + (turnDegrees == null ? 0.1f : GroundSettings.Game.AgentRadius),
            $"rode out to {frame.At} from a miss of {miss}"));
    }

    [Fact]
    public void ABlockedCorrectionBesideAVariedSpotStopsInsteadOfCirclingOrAcceptingIt()
    {
        var spot = new Vector3(0, 0, 20);
        var trip = RidingToSpot(spot);
        var rider = new Rider(new Vector3(1, 0, 19.3f), 0, 0);
        rider.Step(trip, 0.1);
        rider.At = new Vector3(1, 0, 20.7f);
        for (var i = 0; i < 13 && !trip.Over; i++) rider.Step(trip, 0.1);

        Assert.Equal(TripPhase.Failed, trip.Phase);
        Assert.True(trip.FailureRetryable);
        Assert.True(trip.NoHeadway);
    }

    /// <summary>A way that ends four yalms short of its goal, at (0, 0, 20): as close as the map gets.</summary>
    private static Trip RidingToAnEndShortOfTheGoal()
    {
        var end = new Vector3(0, 0, 20);
        var trip = new Trip(Riding(Vector3.Zero, end + 4 * Vector3.UnitZ), 5, openAhead: null, exact: true);
        trip.Planned(new TripPlan([new TripLeg(LegKind.Walk, [Vector3.Zero, end])], false, "", null), 0);
        Assert.False(trip.ToEndSpot);
        Assert.True(trip.ShortBy > 0);
        return trip;
    }

    [Theory]
    [InlineData(0.55f, 60, null)]
    [InlineData(1.2f, 10, null)]
    [InlineData(2.5f, 5, null)]
    [InlineData(1.2f, 15, 180f)]
    [InlineData(1.2f, 30, 360f)]
    [InlineData(0.8f, 60, 360f)]
    public void ARiderWhoPassedBesideTheEndOfAWayThatStopsShortReturnsWithoutCircling(float beside, int fps, float? turnDegrees)
    {
        var trip = RidingToAnEndShortOfTheGoal();
        var rider = new Rider(new Vector3(beside, 0, 19.3f), 0, 12);
        rider.Step(trip, 1d / fps);
        (rider.At, rider.Facing, rider.TurnRate) = (new Vector3(beside, 0, 20.7f), 0, turnDegrees * Deg);
        for (var i = 0; i < fps * 3 && !trip.Over; i++) rider.Step(trip, 1d / fps);

        Assert.Equal(TripPhase.Done, trip.Phase);
        Assert.InRange(Vector3.Distance(rider.At, new Vector3(0, 0, 20)), 0, 0.5f);
    }

    [Fact]
    public void ABlockedReturnToTheEndOfAWayThatStopsShortEndsWithinTwoSeconds()
    {
        var trip = RidingToAnEndShortOfTheGoal();
        var rider = new Rider(new Vector3(1, 0, 19.3f), 0, 0);
        rider.Step(trip, 0.1);
        rider.At = new Vector3(1, 0, 20.7f);
        for (var i = 0; i < 13 && !trip.Over; i++) rider.Step(trip, 0.1);

        Assert.Equal(TripPhase.Failed, trip.Phase);
        Assert.True(trip.FailureRetryable);
        Assert.True(trip.NoHeadway);
    }

    /// <summary>Rides a trip to its end (or to <paramref name="until"/>); <paramref name="hitchAfter"/> turning frames, one frame of <paramref name="hitch"/> s.</summary>
    private static Rider Ride(Trip trip, TripPlan plan, TripRequest r, float speed, int framesPerSecond, int hitchAfter = -1, Func<Trip, bool>? until = null,
        double hitch = 0.1, float? turnRate = null, Func<int, Vector3, double>? frameTime = null)
    {
        var points = plan.Legs[0].Points;
        var rider = new Rider(r.From, Heading.Of(points[1] - points[0]), speed) { TurnRate = turnRate };
        trip.Planned(plan, 0);
        var turning = 0;
        var hitched = false;
        for (var i = 0; i < 90 * framesPerSecond && !trip.Over && !(until?.Invoke(trip) ?? false); i++)
        {
            var dt = frameTime?.Invoke(i, rider.At) ?? 1.0 / framesPerSecond;
            if (hitchAfter >= 0 && !hitched && rider.Frames.Count > 0 && rider.Frames[^1].Order.Underway()
                && MathF.Abs(Heading.Wrap(rider.Frames[^1].Order.Heading - rider.Facing)) < 1e-6f
                && rider.Frames.Count > 1 && MathF.Abs(Heading.Wrap(rider.Frames[^1].Order.Heading - rider.Frames[^2].Order.Heading)) > 1 * Deg
                && ++turning > hitchAfter)
            {
                dt = hitch;
                hitched = true;
            }
            rider.Step(trip, dt);
        }
        return rider;
    }

    /// <summary>
    /// The lines the planner checked on a leg: its chords, at each ridden corner with room every tried cut's curve, and at each corner
    /// with swing room every swung curve tried.
    /// </summary>
    private static List<IReadOnlyList<Vector3>> Checked(TripLeg leg)
    {
        var lines = new List<IReadOnlyList<Vector3>> { leg.Points };
        foreach (var (corner, room) in leg.TurnRoom)
        {
            var k = RiddenTurn.CornerAt(leg.Points, corner, leg.Pinned)!.Value;
            foreach (var cut in RiddenTurn.Tries.Where(t => t <= room - RiddenTurn.SafeCut + 1e-3f))
                lines.Add(RiddenTurn.Curve(k.Before, k.Apex, k.After, cut));
            // A joined corner's curve its way fits, checked on its own.
            if (k.First != k.Last && room <= RiddenTurn.SafeCut + 1e-3f) lines.Add(RiddenTurn.Curve(k.Before, k.Apex, k.After, room));
        }
        foreach (var (corner, wide) in leg.TurnOut)
        {
            var k = RiddenTurn.CornerAt(leg.Points, corner, leg.Pinned)!.Value;
            var inside = leg.TurnRoom.TryGetValue(corner, out var room) ? MathF.Max(room - RiddenTurn.SafeCut, 0f) : 0f;
            foreach (var swing in RiddenTurn.SwingTries.Where(t => t <= wide + 1e-3f))
                lines.Add(RiddenTurn.SwingCurve(k.Before, k.Apex, k.After, inside + swing, swing));
        }
        return lines;
    }

    /// <summary>The frames the trip stood still on the walk after moving, away from its end: standing turns.</summary>
    private static List<Vector3> Stops(Rider rider, Vector3 end)
    {
        var stops = new List<Vector3>();
        var moving = false;
        foreach (var f in rider.Frames)
        {
            if (f.Phase == TripPhase.Walk && moving && !f.Order.Underway() && Vector3.Distance(f.At, end) > 1.5f) stops.Add(f.At);
            moving = f.Phase == TripPhase.Walk && f.Order.Underway();
        }
        return stops;
    }

    private static float Beside(IReadOnlyList<Vector3> line, Vector3 p)
    {
        var best = float.MaxValue;
        for (var i = 1; i < line.Count; i++)
        {
            var a = new Vector2(line[i - 1].X, line[i - 1].Z);
            var ab = new Vector2(line[i].X, line[i].Z) - a;
            var t = ab.LengthSquared() < 1e-8f ? 0 : Math.Clamp(Vector2.Dot(new Vector2(p.X, p.Z) - a, ab) / ab.LengthSquared(), 0f, 1f);
            best = MathF.Min(best, Vector2.Distance(new Vector2(p.X, p.Z), a + ab * t));
        }
        return best;
    }

    private static float Worst(Rider rider, List<IReadOnlyList<Vector3>> lines, int leg = 0)
        => rider.Frames.Where(f => f.Leg == leg).Max(f => lines.Min(l => Beside(l, f.At)));

    [Theory]
    [InlineData(LinkKind.Jump)]
    [InlineData(LinkKind.Door)]
    public void ARiddenRunUpToAJumpOrAGateKeepsItsExactCorner(LinkKind kind)
    {
        // A 90-degree corner 30 yalms before the ledge or the gate: its run-up corner is pinned. Riding, the mount passes the corner
        // at its point (never cutting it), turns standing there and is lined up on the run-up long before the crossing.
        var maps = new Floor { Way = [new(0, 0, 0), new(0, 0, 30), new(30, 0, 30), new(30, 0, 33), new(30, 0, 70)], Crossings = [new(2, 5u, kind)] };
        var r = Riding(maps.Way[0], maps.Way[^1]);
        foreach (var exact in new[] { true, false })
        {
            var plan = Plan(maps, r);
            var walk = plan.Legs[0];
            Assert.Equal(LegKind.Walk, walk.Kind);
            Assert.Contains(1, walk.Pinned);
            var trip = new Trip(r, seed: 4, openAhead: null, exact: exact);
            var rider = Ride(trip, plan, r, 12f, 30, until: t => t.Leg > 0);
            var corner = maps.Way[1];
            var frames = rider.Frames.Where(f => f.Leg == 0).ToList();
            // Never inside the corner: on the way in until within the follower's reach of it (0.6), then along the run-up.
            Assert.All(frames, f => Assert.True(f.At.X < 0.05f || f.At.Z > 29.35f, $"cut the pinned corner at {f.At} (exact {exact})"));
            Assert.True(frames.Min(f => Vector3.Distance(f.At, corner)) <= 0.6f);
            // It stood to turn there, and rode the run-up facing the ledge.
            Assert.Contains(frames, f => !f.Order.Underway() && Vector3.Distance(f.At, corner) < 1.2f);
            // Without a creep: a pinned corner is a narrow exact spot, and a creep would carry the mount off its line.
            Assert.DoesNotContain(frames, f => f.Order.Creep);
            var last = frames[^1];
            Assert.True(MathF.Abs(Heading.Wrap(last.Order.Heading - MathF.PI / 2)) < 2 * Deg, $"facing {last.Order.Heading / Deg:0.0} at the ledge");
        }
    }

    [Theory]
    [InlineData(30)]
    [InlineData(60)]
    public void ACornerTurnedStandingCreepsRoundUntilTheMountReallyFacesTheWayOn(int framesPerSecond)
    {
        // The game turns a mount only while it gets movement input: standing still to turn would only be a pause, after which the mount
        // sets off still facing the old way. Round the post's second corner (turned standing), the trip creeps round instead, the input
        // barely pushed, and rides on at full input only once the mount really faces the way on.
        var maps = new Floor { Way = [new(0, 0, 0), new(0, 0, 30), new(5, 0, 30), new(5, 0, 0)] };
        maps.Crate(new Vector3(2.5f, 0, 27.5f), 0.6f);
        var r = Riding(maps.Way[0], maps.Way[^1]);
        foreach (var exact in new[] { true, false })
        {
            var plan = Plan(maps, r);
            var trip = new Trip(r, seed: 11, openAhead: null, exact: exact);
            var rider = Ride(trip, plan, r, 12f, framesPerSecond);
            Assert.Equal(TripPhase.Done, trip.Phase);
            var creeps = rider.Frames.Select((f, i) => (f, i)).Where(x => x.f.Order.Move && x.f.Order.Creep).ToList();
            Assert.NotEmpty(creeps);
            Assert.All(creeps, x => Assert.True(Vector3.Distance(x.f.At, maps.Way[2]) < 1.5f, $"crept at {x.f.At} (exact {exact})"));
            // Under a yalm crept in all.
            Assert.True(Vector3.Distance(creeps[0].f.At, creeps[^1].f.At) < 1f);
            for (var i = 1; i < rider.Frames.Count; i++)
            {
                var (f, before) = (rider.Frames[i], rider.Frames[i - 1]);
                if (f.Phase != TripPhase.Walk || !f.Order.Underway() || before.Order.Underway() || i < 2) continue;
                // Riding on after the turn: the mount really faced the way it was sent (within the 8 degrees the creep ends at, and the
                // steering's first step).
                Assert.True(MathF.Abs(Heading.Wrap(rider.Facings[i] - f.Order.Heading)) <= 15 * Deg,
                    $"set off at {f.At} facing {rider.Facings[i] / Deg:0}, sent {f.Order.Heading / Deg:0} (exact {exact})");
            }
        }
    }

    public static TheoryData<int, float> HairpinRates()
    {
        var rates = new TheoryData<int, float>();
        for (var fps = 5; fps <= 16; fps++) rates.Add(fps, 60f);
        rates.Add(30, 60f);
        rates.Add(30, 120f);
        rates.Add(60, 90f);
        return rates;
    }

    [Theory]
    [MemberData(nameof(HairpinRates))]
    public void ACreepRoundAHairpinStaysWithinTheMarginOfTheWay(int framesPerSecond, float turnDegrees)
    {
        // A hairpin (165 degrees, too sharp for a curve) is passed at its point and turned standing by a creep. A mount that comes round
        // slowly moves the way it faces as it turns, on past the corner and out to the side: the creep stops before it is further from
        // the way (in or on) than the margin the map keeps off the real wall, and the mount sets off from there.
        var hairpin = new Vector3(0, 0, 30);
        var back = hairpin + Heading.Direction(165 * Deg) * 30;
        var maps = new Floor { Way = [Vector3.Zero, hairpin, back] };
        var r = Riding(maps.Way[0], maps.Way[^1]);
        foreach (var exact in new[] { true, false })
        {
            var plan = Plan(maps, r);
            var trip = new Trip(r, seed: 5, openAhead: null, exact: exact);
            var rider = Ride(trip, plan, r, 12f, framesPerSecond, turnRate: turnDegrees * Deg);
            Assert.Equal(TripPhase.Done, trip.Phase);
            var creeps = rider.Frames.Where(f => f.Order.Creep).ToList();
            Assert.NotEmpty(creeps);
            // The final creep's result is first seen on the frame that resumes riding.
            foreach (var (before, after) in rider.Frames.Zip(rider.Frames.Skip(1)))
                if (before.Order.Creep) Assert.True(Beside(maps.Way, after.At) <= GroundSettings.Game.AgentRadius,
                    $"creep left the margin at {after.At} ({framesPerSecond} fps, exact {exact})");
            Assert.All(creeps, f => Assert.True(Beside(maps.Way, f.At) <= GroundSettings.Game.AgentRadius,
                $"crept {Beside(maps.Way, f.At):0.00} off the way at {f.At} ({turnDegrees} degrees a second, exact {exact})"));
        }
    }

    [Theory]
    [InlineData(30)]
    [InlineData(60)]
    public void TwoCornersRoundAPostTurnTheSecondStandingInsteadOfCuttingThroughTheInside(int framesPerSecond)
    {
        // Round a post: two 90-degree corners 5 yalms apart, too close for both eased turns (3.5 yalms of lead each at 12 yalms a
        // second). The first is turned in, the second passed at its point and turned standing; nothing crosses the post.
        var maps = new Floor { Way = [new(0, 0, 0), new(0, 0, 30), new(5, 0, 30), new(5, 0, 0)] };
        maps.Crate(new Vector3(2.5f, 0, 27.5f), 0.6f);
        var r = Riding(maps.Way[0], maps.Way[^1]);
        foreach (var exact in new[] { true, false })
        {
            var plan = Plan(maps, r);
            var leg = Assert.Single(plan.Legs);
            Assert.Equal(maps.Way, leg.Points);
            var trip = new Trip(r, seed: 11, openAhead: null, exact: exact);
            var rider = Ride(trip, plan, r, 12f, framesPerSecond);
            Assert.Equal(TripPhase.Done, trip.Phase);
            var moving = false;
            var stops = new List<Vector3>();
            for (var i = 0; i < rider.Frames.Count; i++)
            {
                var f = rider.Frames[i];
                if (f.Phase == TripPhase.Walk && moving && !f.Order.Underway()) stops.Add(f.At);
                moving = f.Phase == TripPhase.Walk && f.Order.Underway();
                if (i > 0) Assert.False(maps.Crates[0].IntersectsSegment(rider.Frames[i - 1].At, f.At), $"through the post at {f.At}");
            }
            var stop = Assert.Single(stops, p => p.Z > 1.5f);
            Assert.True(Vector3.Distance(stop, maps.Way[2]) < 1.2f, $"stood at {stop} (exact {exact})");
            var lines = Checked(leg);
            var worstFrame = rider.Frames.Where(f => f.Leg == 0).MaxBy(f => lines.Min(l => Beside(l, f.At)));
            Assert.True(Worst(rider, lines) <= GroundSettings.Game.AgentRadius, $"{Worst(rider, lines):0.00} outside the checked lines at {worstFrame.At} (exact {exact})");
        }
    }

    /// <summary>
    /// The bends a ridden walk meets (a corner beside a crate the arc can't pass, two plain corners on legs of 8 and 6 yalms) at 20,
    /// 30 and 60 frames a second, at 12 and 16 yalms a second, with and without one long frame (0.1 s) in the middle of a turn: the
    /// ride never leaves the map's wall margin of the lines the planner checked.
    /// </summary>
    [Theory]
    [InlineData(20, 9f, false)]
    [InlineData(60, 9f, false)]
    [InlineData(30, 9f, true)]
    [InlineData(20, 12f, false)]
    [InlineData(30, 12f, false)]
    [InlineData(60, 12f, false)]
    [InlineData(20, 16f, false)]
    [InlineData(30, 16f, false)]
    [InlineData(60, 16f, false)]
    [InlineData(30, 12f, true)]
    [InlineData(60, 12f, true)]
    [InlineData(20, 16f, true)]
    [InlineData(30, 16f, true)]
    [InlineData(10, 12f, false)]
    [InlineData(10, 16f, false)]
    public void TheRideStaysWithinTheMarginOfTheCheckedLinesAtAnyFrameRateSpeedOrHitch(int framesPerSecond, float speed, bool hitch)
    {
        foreach (var maps in new[] { CrateInTheBend(speed), ShortLegs() })
        {
            var r = Riding(maps.Way[0], maps.Way[^1]);
            foreach (var exact in new[] { true, false })
                for (var hitchAfter = hitch ? 1 : -1; hitchAfter <= (hitch ? 6 : -1); hitchAfter += hitch ? 5 : 1)
                {
                    var plan = Plan(maps, r, speed);
                    var leg = Assert.Single(plan.Legs);
                    var trip = new Trip(r, seed: 7, openAhead: null, exact: exact);
                    var rider = Ride(trip, plan, r, speed, framesPerSecond, hitchAfter);
                    Assert.Equal(TripPhase.Done, trip.Phase);
                    if (hitch) Assert.Contains(rider.Frames, f => f.Dt == 0.1);
                    var worst = Worst(rider, Checked(leg));
                    Assert.True(worst <= GroundSettings.Game.AgentRadius, $"{framesPerSecond} fps at {speed} y/s (hitch {hitch}, exact {exact}): {worst:0.00} outside the checked lines");
                    for (var i = 1; i < rider.Frames.Count; i++)
                        Assert.All(maps.Crates, c => Assert.False(c.IntersectsSegment(rider.Frames[i - 1].At, rider.Frames[i].At), $"through a crate at {rider.Frames[i].At}"));
                }
        }
    }

    /// <summary>A 90-degree corner between legs of 40 yalms with a crate where the arc for the speed would run: the corner stays plain.</summary>
    private static Floor CrateInTheBend(float speed)
    {
        var maps = new Floor { Way = [new(0, 0, 0), new(0, 0, 40), new(40, 0, 40), new(40, 0, 80)] };
        var radius = WaypointTurns.Radius(speed, flying: false);
        var inward = Vector3.Normalize(new Vector3(1, 0, -1));
        // The arc's middle lies radius * (sqrt 2 - 1) inside the corner; the crate sits there, beyond the deepest eased cut.
        foreach (var corner in new[] { maps.Way[1] })
            maps.Crate(corner + inward * MathF.Max(radius * (MathF.Sqrt(2) - 1), 3.3f), 0.6f);
        maps.Crate(maps.Way[2] + Vector3.Normalize(new Vector3(-1, 0, 1)) * MathF.Max(radius * (MathF.Sqrt(2) - 1), 3.3f), 0.6f);
        return maps;
    }

    private static Floor ShortLegs() => new() { Way = [new(0, 0, 0), new(0, 0, 30), new(8, 0, 30), new(8, 0, 36), new(8 + 5.196f, 0, 39), new(8 + 5.196f, 0, 70)] };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BeforeTheMountHasMovedItsFirstCornerIsJudgedAtTheMeasuredRidingSpeed(bool measured)
    {
        // The way turns 90 degrees just inside the lead an eased turn needs at the 9 y/s measured for this character and zone:
        // turned in at once at 9, too late for the 12 assumed (and too late for 9 a frame on), so turned standing.
        var turn = 90 * Deg;
        var lead = RiddenTurn.Lead(turn, RiddenTurn.LeastCut(turn, 9f));
        var corner = new Vector3(0, 0, lead - 0.05f);
        var points = new[] { Vector3.Zero, corner, corner + new Vector3(40, 0, 0) };
        var r = Riding(points[0], points[^1]);
        var plan = new TripPlan(new[] { new TripLeg(LegKind.Walk, points) { TurnRoom = new Dictionary<int, float> { [1] = 1.55f } } }, false, "", null)
            { Times = measured ? new TripTimeModel { RideSpeed = 9f } : TripTimeModel.Starting };
        var trip = new Trip(r, seed: 3, openAhead: null, exact: true);

        var rider = Ride(trip, plan, r, 9f, 30);

        Assert.Equal(TripPhase.Done, trip.Phase);
        var stood = rider.Frames.Any(f => f.Phase == TripPhase.Walk && !f.Order.Underway() && Vector3.Distance(f.At, points[^1]) > 1.5f);
        Assert.Equal(!measured, stood);
    }

    [Theory]
    [InlineData(30)]
    [InlineData(60)]
    public void At16YalmsASecondAnOrdinary90DegreeCornerIsStillTurnedWhileMoving(int framesPerSecond)
    {
        var maps = CrateInTheBend(16f);
        var r = Riding(maps.Way[0], maps.Way[^1]);
        var plan = Plan(maps, r, 16f);
        var leg = Assert.Single(plan.Legs);
        Assert.Contains(maps.Way[1], leg.Points);
        Assert.True(leg.TurnRoom[1] >= RiddenTurn.LeastCut(90 * Deg, 16f), $"room {leg.TurnRoom[1]:0.00}");
        foreach (var exact in new[] { true, false })
        {
            var trip = new Trip(r, seed: 3, openAhead: null, exact: exact);
            var rider = Ride(trip, plan, r, 16f, framesPerSecond);
            Assert.Equal(TripPhase.Done, trip.Phase);
            var moving = false;
            foreach (var f in rider.Frames)
            {
                if (f.Phase == TripPhase.Walk && moving && Vector3.Distance(f.At, maps.Way[^1]) > 1.5f) Assert.True(f.Order.Underway(), $"stopped at {f.At} (exact {exact})");
                moving = f.Phase == TripPhase.Walk && f.Order.Underway();
            }
        }
    }

    [Fact]
    public void ARiddenTurnEasesInAndOutUnderItsCapAndEachCornerIsCutItsOwnWay()
    {
        var maps = CrateInTheBend(12f);
        var r = Riding(maps.Way[0], maps.Way[^1]);
        var plan = Plan(maps, r);
        var corner = maps.Way[1];
        var cuts = new List<float>();
        for (var seed = 1; seed <= 12; seed++)
        {
            var trip = new Trip(r, seed, openAhead: null, exact: seed == 12);
            var rider = Ride(trip, plan, r, 12f, 60, until: t => t.Leg > 0 || t.Over);
            var frames = rider.Frames.Where(f => f.Order.Move && f.At.Z < 41 && f.At.X < 6).ToList();
            // The turn rate, frame to frame: under the steering's cap for a curve, growing and falling back gradually (no snap).
            var rates = new List<float>();
            for (var i = 1; i < frames.Count; i++)
                rates.Add(MathF.Abs(Heading.Wrap(frames[i].Order.Heading - frames[i - 1].Order.Heading)) / (float)frames[i].Dt);
            Assert.True(rates.Max() <= RiddenTurn.SteerRate + 5 * Deg, $"seed {seed}: {rates.Max() / Deg:0} degrees a second");
            Assert.True(rates[0] < 30 * Deg && rates[^1] < 30 * Deg);
            // Frame to frame the rate changes by at most 75 degrees a second (at 60 frames a second, a degree and a quarter more or
            // less turned in a frame: the profile's own growth, and the step where the curve takes over); the old turn-in jumped to
            // 720 at once.
            for (var i = 1; i < rates.Count; i++)
                Assert.True(MathF.Abs(rates[i] - rates[i - 1]) <= 75 * Deg, $"seed {seed}: the rate jumped from {rates[i - 1] / Deg:0} to {rates[i] / Deg:0}");
            // How deep it cut: the nearest it came to the corner, over the root of two (the curve's middle lies on the bisector).
            cuts.Add(frames.Min(f => Vector2.Distance(new(f.At.X, f.At.Z), new(corner.X, corner.Z))) / MathF.Sqrt(2));
        }
        // Every cut lies between the least for the speed and the room; the trips don't all cut alike.
        Assert.All(cuts, c => Assert.InRange(c, RiddenTurn.LeastCut(90 * Deg, 12f) - 0.1f, plan.Legs[0].TurnRoom[1] + 0.1f));
        Assert.True(cuts.Take(11).Max() - cuts.Take(11).Min() > 0.1f, $"cuts {string.Join(", ", cuts.Select(c => c.ToString("0.00")))}");
    }

    [Fact]
    public void ThePlannerShowsRoomOnlyWhereTheCurveFitsAndNeverAtAPinnedCorner()
    {
        // Open ground: the deepest try plus the safe cut. A crate right inside the corner: none beyond the safe cut. A pinned corner
        // (an exact end's last stretch) and a walk on foot: none looked for.
        // (Each with a crate where the arc for the speed would run, so the corner stays plain.)
        var open = CrateInTheBend(12f);
        Assert.Equal(RiddenTurn.Tries[^1] + RiddenTurn.SafeCut, Plan(open, Riding(open.Way[0], open.Way[^1])).Legs[0].TurnRoom[1], 3);
        var tight = CrateInTheBend(12f);
        tight.Crate(new Vector3(0.35f, 0, 39.65f), 0.2f);
        var plain = Plan(tight, Riding(open.Way[0], open.Way[^1])).Legs[0];
        Assert.Contains(open.Way[1], plain.Points);
        Assert.False(plain.TurnRoom.ContainsKey(1));
        var precise = Riding(open.Way[0], open.Way[^1]) with { PreciseEnd = true, Range = 0.3f };
        Assert.False(Plan(open, precise).Legs[0].TurnRoom.ContainsKey(2));
        var onFoot = new TripRequest(open.Way[0], open.Way[^1], 1f, MayFly: false, MayMount: false, Mounted: false, Flying: false, Diving: false);
        Assert.Empty(Plan(open, onFoot).Legs[0].TurnRoom);
    }

    [Fact]
    public void ThePlannerShowsRoomToSwingOutOnlyWhereTheInsideIsShortAndTheOutsideIsOpen()
    {
        // Room enough inside: nothing to swing. A crate right inside the corner (the corner hugs it): the swing room the open outside
        // gives. A crate beside the way in on the outside as well: no swing room either.
        var open = CrateInTheBend(12f);
        Assert.Empty(Plan(open, Riding(open.Way[0], open.Way[^1])).Legs[0].TurnOut);
        var hugging = CrateInTheBend(12f);
        hugging.Crate(new Vector3(0.35f, 0, 39.65f), 0.2f);
        var leg = Plan(hugging, Riding(open.Way[0], open.Way[^1])).Legs[0];
        Assert.False(leg.TurnRoom.ContainsKey(1));
        Assert.Equal(RiddenTurn.SwingTries[^1], leg.TurnOut[1], 3);
        var boxed = CrateInTheBend(12f);
        boxed.Crate(new Vector3(0.35f, 0, 39.65f), 0.2f);
        boxed.Crate(new Vector3(-0.3f, 0, 38f), 0.15f);
        var tight = Plan(boxed, Riding(open.Way[0], open.Way[^1])).Legs[0];
        Assert.False(tight.TurnRoom.ContainsKey(1));
        Assert.False(tight.TurnOut.ContainsKey(1));
    }

    [Theory]
    [InlineData(12f, 30)]
    [InlineData(16f, 30)]
    [InlineData(16f, 20)]
    public void ACornerHuggingAWallSwingsOutAndIsTurnedWhileMovingWithItsInnermostPointAtTheCorner(float speed, int framesPerSecond)
    {
        // No room inside the corner, room outside: the curve swings out to the open side first, its innermost point at the corner.
        var points = new[] { Vector3.Zero, new Vector3(0, 0, 40), new Vector3(40, 0, 40) };
        var walk = new TripLeg(LegKind.Walk, points) { TurnOut = new Dictionary<int, float> { [1] = RiddenTurn.SwingTries[^1] } };
        var r = Riding(points[0], points[^1]);
        var plan = new TripPlan([walk], false, "", null) { Times = new TripTimeModel { RideSpeed = speed } };
        foreach (var exact in new[] { true, false })
        {
            var trip = new Trip(r, seed: 9, openAhead: null, exact: exact);
            var rider = Ride(trip, plan, r, speed, framesPerSecond);
            Assert.Equal(TripPhase.Done, trip.Phase);
            Assert.Empty(Stops(rider, points[^1]));
            var worst = Worst(rider, Checked(walk));
            Assert.True(worst <= GroundSettings.Game.AgentRadius, $"{speed} y/s, {framesPerSecond} fps (exact {exact}): {worst:0.00} outside the checked lines");
            // It really swung out (to the -x side before the corner), and cut inside the corner by no more than the safe cut and a little.
            Assert.Contains(rider.Frames, f => f.At.X < -0.3f && f.At.Z < 40);
            var inside = rider.Frames.Where(f => f.At.X > 0 && f.At.Z < 40).Select(f => MathF.Min(f.At.X, 40 - f.At.Z)).DefaultIfEmpty(0).Max();
            Assert.True(inside <= RiddenTurn.SafeCut + 0.15f, $"cut {inside:0.00} inside the corner (exact {exact})");
        }
    }

    [Fact]
    public void ShortStrideAtFiveFramesPerSecondCanCloseTwoYalms()
    {
        var points = new[] { Vector3.Zero, new Vector3(0, 0, 26), new Vector3(24, 0, 26) };
        var r = Riding(points[0], points[^1]);
        var trip = new Trip(r, seed: 5, openAhead: null, exact: true);
        var plan = new TripPlan([new TripLeg(LegKind.Walk, points) { Pinned = new HashSet<int> { 1 } }], false, "", null)
            { Times = new TripTimeModel { RideSpeed = 12 } };
        var rider = Ride(trip, plan, r, 12, 5);
        Assert.Contains(rider.Frames, f => f.Order.Creep && MathF.Abs(f.At.Z - 24) < .01f);
        Assert.False(trip.NoHeadway);
        Assert.Equal(TripPhase.Done, trip.Phase);
    }

    [Fact]
    public void ShortStrideAtASharpCornerPausesWhileTalkingAndStillBoundsAStalledMount()
    {
        var points = new[] { Vector3.Zero, new Vector3(0, 0, 30), new Vector3(40, 0, 30) };
        var trip = new Trip(Riding(points[0], points[^1]), seed: 5, openAhead: null, exact: true);
        trip.Planned(new TripPlan([new TripLeg(LegKind.Walk, points)], false, "", null)
            { Times = new TripTimeModel { RideSpeed = 16 } }, 0);
        var rider = new Rider(Vector3.Zero, 0, 16);
        for (var i = 0; i < 19; i++) rider.Step(trip, 0.1);
        Assert.True(rider.Frames[^1].Order.Creep);
        var paused = new TripSense(rider.T + 2, rider.At, rider.Facing, true, false, false, false);
        trip.Wait(paused, talking: true);
        Assert.True(trip.Tick(paused with { Time = paused.Time + 0.1 }).Creep);
        for (var i = 2; i < 14 && !trip.Over; i++) trip.Tick(paused with { Time = paused.Time + i * 0.1 });
        Assert.True(trip.NoHeadway);
        Assert.False(trip.FailureRetryable);
        Assert.Equal(TripPhase.Failed, trip.Phase);
    }

    [Fact]
    public void ACornerWithNoRoomInsideOrOutIsTurnedAtTheFasterRateWhereThatFitsAndStandingOnlyWhereItDoesnt()
    {
        // A 90-degree corner with no room found inside or out: at 12 yalms a second the safe cut is ridden at the faster rate it needs
        // (under the fastest); at 16 it would need more, so the mount stands to turn, the last resort.
        var points = new[] { Vector3.Zero, new Vector3(0, 0, 40), new Vector3(40, 0, 40) };
        foreach (var (speed, moving) in new[] { (12f, true), (16f, false) })
            foreach (var exact in new[] { true, false })
            {
                var r = Riding(points[0], points[^1]);
                var plan = new TripPlan([new TripLeg(LegKind.Walk, points)], false, "", null) { Times = new TripTimeModel { RideSpeed = speed } };
                var trip = new Trip(r, seed: 5, openAhead: null, exact: exact);
                var rider = Ride(trip, plan, r, speed, 30);
                Assert.Equal(TripPhase.Done, trip.Phase);
                Assert.Equal(moving ? 0 : 1, Stops(rider, points[^1]).Count);
                if (!moving) continue;
                var rates = new List<float>();
                for (var i = 1; i < rider.Frames.Count; i++)
                    if (rider.Frames[i].Order.Underway() && rider.Frames[i - 1].Order.Underway())
                        rates.Add(MathF.Abs(Heading.Wrap(rider.Frames[i].Order.Heading - rider.Frames[i - 1].Order.Heading)) / (float)rider.Frames[i].Dt);
                Assert.InRange(rates.Max(), RiddenTurn.SteerRate + 10 * Deg, RiddenTurn.FastestRate * 1.25f + 5 * Deg);
                Assert.Equal(1, FastTurns(rider));
                Assert.True(Worst(rider, [points]) <= GroundSettings.Game.AgentRadius);
            }
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void TheMountStaysWithinTheCheckedMarginAtAShortcutBevel(bool exact, bool room)
    {
        foreach (var speed in new[] { 9f, 12f, 16f })
        foreach (var reverse in new[] { false, true })
        {
            var (request, plan, _) = NavWalkShortcutTests.ShortcutBevel(exact, room, reverse, speed);
            var leg = Assert.Single(plan.Legs);
            Assert.Equal(4, leg.Points.Count);
            var lines = Checked(leg);
            foreach (var fps in Enumerable.Range(5, 26).Concat([60, 120, 144]))
            {
                var trip = new Trip(request, seed: 1, openAhead: null, exact: exact);
                var rider = Ride(trip, plan, request, speed, fps);
                Assert.Equal(TripPhase.Done, trip.Phase);
                var stops = Stops(rider, request.To);
                // Stops includes the first reduced step. At low FPS that can start a full stride
                // before the bend, even on open ground. A blocked turn must still slow at the bend.
                float ToBevel(Vector3 p) => MathF.Min(Vector3.Distance(p, leg.Points[1]), Vector3.Distance(p, leg.Points[2]));
                if (room && fps >= 15) Assert.Empty(stops);
                if (!room)
                {
                    Assert.NotEmpty(stops);
                    Assert.Contains("ridden corner", trip.TakeCreepLine());
                    Assert.Contains(rider.Frames, f => !f.Order.Underway() && ToBevel(f.At) < 1.2f);
                }
                Assert.All(stops, p => Assert.True(ToBevel(p) < MathF.Max(1.2f, speed / fps)));
                var worst = Worst(rider, lines);
                Assert.True(worst <= GroundSettings.Game.AgentRadius, $"{speed} y/s, {fps} fps, reverse {reverse}: {worst:0.000} outside the checked lines");
            }
        }
    }

    private static double Jitter(int frame) => (frame % 4) switch
    {
        0 => 1.0 / 10,
        1 => 1.0 / 18,
        2 => 1.0 / 13,
        _ => 1.0 / 20,
    };

    private static (TripRequest Request, TripPlan Plan) OrdinaryBevel(float degrees, float gap, float speed, bool room)
    {
        var first = new Vector3(0, 0, 25);
        var second = first + Heading.Direction(degrees * Deg) * gap;
        Vector3[] points = [Vector3.Zero, first, second, second + Heading.Direction(2 * degrees * Deg) * 25];
        var request = Riding(points[0], points[^1]);
        var plan = Plan(new Floor { Way = points }, request, speed);
        var leg = Assert.Single(plan.Legs);
        Assert.Equal(points, leg.Points);
        Assert.True(leg.TurnRoom.ContainsKey(1));
        if (!room)
            plan = plan with { Legs = [leg with { TurnRoom = new Dictionary<int, float>(), TurnOut = new Dictionary<int, float>() }] };
        return (request, plan);
    }

    // Each digest covers 261 rides from 7ee7417d, before shortcuts. Compare every frame of ordinary
    // steering, including the 1,188 slow and uneven rides at 10–20 fps from the original regression.
    // The raw floats deliberately catch even a one-bit change. To check for runtime differences,
    // extract "git archive 7ee7417d plugins/Provenance/src plugins/Provenance.Tests" into a scratch
    // folder. In its copy of this class replace Ride with this version (frameTime support), then
    // copy Jitter, OrdinaryBevel and this theory. Print the full digest just before Assert.Equal with
    // Console.WriteLine(FormattableString.Invariant($"TRACE {degrees} {gap} {room} {actual}"));
    // Run dotnet test plugins/Provenance.Tests -c Release --filter FullyQualifiedName~OrdinaryBevelsKeepTheirTurnInAcrossSlowAndUnevenFrames
    // --logger "console;verbosity=detailed" there. Compare all twelve TRACE lines on the same runtime
    // before changing a baseline. Never generate the expected values from the new steering.
    [Theory]
    [InlineData(25f, 0.5f, true, "9F128D868EB5274CD6FF337D66D0F389950C051EE4D8AC889C71F44E89D9D9E6")]
    [InlineData(25f, 0.5f, false, "7FBA87A779A4783232BA49CCC700255ABFF95156E0E7B92472E4BA326755C7BC")]
    [InlineData(25f, 1.5f, true, "BD5FB78B17F8BF30388B76CE1C1B0C292147ACC01E79ED80CFCB1437B1B4643B")]
    [InlineData(25f, 1.5f, false, "C8604595219323E75561386A7A41C699A29FCE6CE9962C1A2FABC50287064AF3")]
    [InlineData(38f, 0.5f, true, "7CBA2A173E270CB004BCA3499380B031979B700C2577549FB68A56E95FFB938A")]
    [InlineData(38f, 0.5f, false, "BDE13D13F200DD0B07C319CF375B15F6EEDC718416EB8223AE6D6E47C196DB3E")]
    [InlineData(38f, 1.5f, true, "6C2BE87D4ED25C4A549534EE2889CEDEB200E6567CA0B7F28A160B6F51978B0F")]
    [InlineData(38f, 1.5f, false, "CA86EF3E0F8F2D080E7B3166CF73478B10A6B136AEAA21709BA998E79E44BF56")]
    [InlineData(45f, 0.5f, true, "5D48A0F118ED1AFA023775592E2C3B4EE669F8DFC5AAEDC1D0E01F5B196BCF19")]
    [InlineData(45f, 0.5f, false, "3D1CD01372F154B5E371D46EA5E793471F12589E72887EE6F4B1D81008E63EBB")]
    [InlineData(45f, 1.5f, true, "909D2618D41CEFA4D3283739A988B64A4057E5582045743FBD0E64EC8A0C8A1C")]
    [InlineData(45f, 1.5f, false, "8249A3311BA429878E51849F8FFA967A643D0F937C8EC88B732D70BAAB26CECA")]
    public void OrdinaryBevelsKeepTheirTurnInAcrossSlowAndUnevenFrames(float degrees, float gap, bool room, string expected)
    {
        using var frames = new System.IO.MemoryStream();
        using var trace = new System.IO.BinaryWriter(frames);
        foreach (var speed in new[] { 9f, 12f, 16f })
        {
            var (request, plan) = OrdinaryBevel(degrees, gap, speed, room);
            foreach (var fps in Enumerable.Range(5, 26).Concat([60, 120, 144]))
            foreach (var mode in new[] { "steady", "jitter", "hitch" })
            {
                var trip = new Trip(request, seed: 1, openAhead: null, exact: true);
                var hitched = false;
                double FrameTime(int i, Vector3 at)
                {
                    if (mode == "hitch" && !hitched && at.Z > 16)
                    {
                        hitched = true;
                        return 0.12;
                    }
                    return mode == "jitter" ? Jitter(i + fps) : 1.0 / fps;
                }
                var rider = Ride(trip, plan, request, speed, fps, frameTime: FrameTime);
                Assert.Equal(TripPhase.Done, trip.Phase);
                var stops = Stops(rider, request.To);
                if (room && (fps >= 7 || mode == "jitter")) Assert.Empty(stops);
                if (!room && degrees <= 40) Assert.InRange(stops.Count, 0, 1);
                trace.Write(stops.Count);
                trace.Write(rider.Frames.Count);
                foreach (var f in rider.Frames)
                {
                    trace.Write(f.At.X);
                    trace.Write(f.At.Z);
                    trace.Write(f.Order.Heading);
                    trace.Write(f.Order.Move);
                    trace.Write(f.Order.Creep);
                }
            }
        }
        var actual = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(frames.ToArray()));
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void AShortcutEarlierOnTheSameWalkDoesNotBreakAnOrdinaryTurnIn()
    {
        var first = new Vector3(0, 0, 40);
        var second = first + Heading.Direction(25 * Deg) * 1.5f;
        Vector3[] around = [Vector3.Zero, new(5, 0, 5), new(5, 0, 10), new(0, 0, 15), first, second, second + Heading.Direction(50 * Deg) * 25];
        var maps = new NavWallOffsetTests.CornerWalls(new GroundPath(PathEnd.Complete, around))
        {
            Walls = [around[1]],
            Clear = (a, b) => !(around.Contains(a) && around.Contains(b)) || a == around[0] && b == around[3],
        };
        var request = Riding(around[0], around[^1]);
        var plan = Plan(maps, request, 16, new TripVariation(1, true));
        var leg = Assert.Single(plan.Legs);
        Assert.DoesNotContain(around[1], leg.Points);
        Assert.Contains(first, leg.Points);
        Assert.Contains(second, leg.Points);
        var trip = new Trip(request, seed: 1, openAhead: null, exact: true);
        var rider = Ride(trip, plan, request, 16, 10);
        Assert.Equal(TripPhase.Done, trip.Phase);
        Assert.Empty(Stops(rider, request.To));
    }

    [Fact]
    public void AStalledMountTurningAtAShortcutBevelKeepsTheStandingCreepLimit()
    {
        var (request, plan, _) = NavWalkShortcutTests.ShortcutBevel(exact: true, room: false, reverse: false, speed: 16);
        var trip = new Trip(request, seed: 1, openAhead: null, exact: true);
        trip.Planned(plan, 0);
        // Get within reach of the first bend. A 2-yalm stride would overshoot the second.
        TripOrder Tick(int frame, float z) => trip.Tick(new TripSense(frame / 8.0, new(0, 0, z), 0, true, false, false, false));
        for (var i = 0; i < 8; i++) Tick(i, 2 * i);
        for (var i = 8; i < 20; i++)
        {
            var order = Tick(i, 14.55f);
            Assert.False(trip.Over);
            Assert.True(order.Creep);
            Assert.Null(trip.TakeCreepLine());
        }
        Tick(20, 14.55f);
        Assert.Contains("ridden corner: bound reached", trip.TakeCreepLine());
    }

    [Fact]
    public void AHitchDuringAnOrdinaryBevelStillDropsTheCurveOnce()
    {
        var (request, plan) = OrdinaryBevel(38, 0.5f, 16, room: true);
        var trip = new Trip(request, seed: 1, openAhead: null, exact: true);
        var rider = Ride(trip, plan, request, 16, 30, hitchAfter: 0, hitch: 0.25);
        var h = rider.Frames.FindIndex(f => f.Dt == 0.25);
        Assert.True(h >= 0);
        Assert.False(rider.Frames[h + 1].Order.Move);
        Assert.Single(Stops(rider, request.To));
        Assert.Equal(TripPhase.Done, trip.Phase);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UnevenFramesCannotCarryTheMountAcrossAShortcutBevel(bool room)
    {
        foreach (var reverse in new[] { false, true })
        foreach (var speed in new[] { 12f, 16f })
        {
            var (request, plan, _) = NavWalkShortcutTests.ShortcutBevel(true, room, reverse, speed);
            var lines = Checked(Assert.Single(plan.Legs));
            for (var offset = 0; offset < 4; offset++)
            {
                var trip = new Trip(request, seed: 1, openAhead: null, exact: true);
                var rider = Ride(trip, plan, request, speed, 20, frameTime: (i, _) => Jitter(i + offset));
                Assert.Equal(TripPhase.Done, trip.Phase);
                Assert.InRange(Worst(rider, lines), 0, GroundSettings.Game.AgentRadius);
            }
        }
    }

    [Fact]
    public void OneFastFrameDoesNotStartAnUnsafeTurnAtAShortcut()
    {
        var (request, plan, _) = NavWalkShortcutTests.ShortcutBevel(true, true, true, 16);
        // Replay an uneven approach between 10 and 20 fps.
        int[] fps = [13, 12, 10, 10, 13, 14, 19, 10, 10, 13, 14, 17, 13, 20, 13, 16, 15, 14, 10, 13, 13, 19, 13, 11];
        var trip = new Trip(request, seed: 1, openAhead: null, exact: true);
        var rider = Ride(trip, plan, request, 16, 20, frameTime: (i, _) => 1.0 / fps[i % fps.Length]);
        Assert.Equal(TripPhase.Done, trip.Phase);
        Assert.InRange(Worst(rider, Checked(Assert.Single(plan.Legs))), 0, GroundSettings.Game.AgentRadius);
    }

    [Fact]
    public void ALongerStepJustBeforeABlockedShortcutBendStaysWithinTheMargin()
    {
        var (request, plan, _) = NavWalkShortcutTests.ShortcutBevel(true, false, false, 12);
        var leg = Assert.Single(plan.Legs);
        var trip = new Trip(request, seed: 1, openAhead: null, exact: true);
        var hitched = false;
        double FrameTime(int i, Vector3 at)
        {
            if (hitched || Vector3.Distance(at, leg.Points[1]) >= 0.48f) return 1.0 / 16;
            hitched = true;
            return 0.12;
        }
        var rider = Ride(trip, plan, request, 12, 16, frameTime: FrameTime);
        Assert.True(hitched);
        Assert.Equal(TripPhase.Done, trip.Phase);
        Assert.InRange(Worst(rider, Checked(leg)), 0, GroundSettings.Game.AgentRadius);
    }

    [Fact]
    public void AHitchOutsideTheReachDiameterCanStillCarryTheMountAcrossBothBends()
    {
        var (request, plan, _) = NavWalkShortcutTests.ShortcutBevel(true, false, false, 16);
        var trip = new Trip(request, seed: 1, openAhead: null, exact: true);
        // Two slightly faster frames leave 1.22 yalms to the bend before the 1.92-yalm step.
        var rider = Ride(trip, plan, request, 16, 16, frameTime: (i, _) => i switch
        {
            12 or 13 => 1.0 / 18,
            14 => 0.12,
            _ => 1.0 / 16,
        });
        Assert.Equal(TripPhase.Done, trip.Phase);
        Assert.InRange(Worst(rider, Checked(Assert.Single(plan.Legs))), 0, GroundSettings.Game.AgentRadius);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void APostOnTheTurnInOrAtFullInputBlocksTheShortcutEvenAfterAnEarlierStepAside(bool room, bool usedAside)
    {
        var (request, plan, _) = NavWalkShortcutTests.ShortcutBevel(true, room, false, 16);
        var trip = new Trip(request, 1, (_, _) => room, exact: true);
        var rider = new Rider(request.From, 0, 16);
        const double dt = 1d / 144;
        if (usedAside)
        {
            // An earlier snag on a plain stretch has spent the ordinary step aside.
            trip.Planned(new TripPlan([new TripLeg(LegKind.Walk, [request.From, request.To])], false, "", null), 0);
            for (var i = 0; i < 144 * 6; i++)
            {
                var first = trip.Tick(new TripSense(rider.T, request.From, 0, true, false, false, false));
                rider.T += dt;
                if (first.Replan) break;
            }
            Assert.Equal(TripPhase.Replanning, trip.Phase);
            Assert.False(trip.Variation.SkipShortcuts);
            Assert.Equal(1, trip.Asides);
        }
        trip.Planned(plan, rider.T);
        // Once the checked curve starts the follower already aims past both bends.
        // Without a curve, catch the mount before it starts approaching slowly.
        for (var i = 0; i < 144 && (room ? rider.Facing < 3 * Deg : rider.At.Z < 13); i++) rider.Step(trip, dt);
        Assert.True(rider.Frames[^1].Order.Underway());
        Assert.True(rider.At.Z < 15);
        Assert.Equal(room, rider.Facing >= 3 * Deg);
        var order = TripOrder.Still();
        for (var i = 0; i < 144 * 6 && !trip.Over && !order.Replan; i++)
            order = trip.Tick(new TripSense(rider.T + i * dt, rider.At, rider.Facing, true, false, false, false));
        Assert.True(order.Replan);
        Assert.Equal(1, trip.Asides);
        Assert.True(trip.Variation.TakeBest);
        Assert.True(trip.Variation.SkipShortcuts);
    }

    [Fact]
    public void ACompletedRetryDoesNotClearTheMinuteAfterABlockedShortcut()
    {
        var (driver, request, now, _) = DriverAtBlockedBend();
        driver.Stop(new NavFailure("waiting for map", Retryable: true), now);
        Assert.Equal(GoResult.Started, driver.Go(request, 133, now + 1, character: 1).Result);
        Assert.True(driver.Trip!.Variation.SkipShortcuts);
        Assert.False(driver.Trip.Variation.TakeBest);
        driver.Planned(new TripPlan([], false, "", "map changed") { Retryable = true }, now + 2);
        driver.Tick(new NavWorld(new TripSense { Time = now + 2, Position = request.From }, 133));
        Assert.True(driver.Failure?.Retryable);
        driver.Go(request, 133, now + 3, character: 1);
        Assert.True(driver.Trip!.Variation.SkipShortcuts);

        driver.Planned(new TripPlan([new TripLeg(LegKind.Walk, [request.From, request.To])], false, "", null), now + 3);
        driver.Tick(new NavWorld(new TripSense { Time = now + 4, Position = request.To, Mounted = true }, 133));
        Assert.True(driver.TakeEnd()?.Arrived);
        driver.Go(request, 133, now + 5, character: 1);
        Assert.True(driver.Trip!.Variation.SkipShortcuts);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RepeatedFailuresCannotExtendTheMinuteAfterTheOriginalShortcutSnag(bool externalStop)
    {
        var (driver, request, _, snagAt) = DriverAtBlockedBend();
        void Fail(double time)
        {
            if (externalStop) driver.Stop(new NavFailure("busy", Retryable: true), time);
            else
            {
                driver.Planned(new TripPlan([], false, "", "map changed") { Retryable = true }, time);
                driver.Tick(new NavWorld(new TripSense { Time = time, Position = request.From }, 133));
            }
            Assert.True(driver.Failure?.Retryable);
        }

        foreach (var delay in new[] { 10, 30, 59, 60, 61 })
        {
            Fail(snagAt + delay - .5);
            Assert.Equal(GoResult.Started, driver.Go(request, 133, snagAt + delay, character: 1).Result);
            Assert.Equal(delay <= 60, driver.Trip!.Variation.SkipShortcuts);
        }
    }

    [Theory]
    [InlineData(true, 60, true)]
    [InlineData(true, 61, false)]
    [InlineData(false, 60, true)]
    [InlineData(false, 61, true)]
    public void OnlyTheTripThatHitTheShortcutKeepsItsBlockAfterTheMinute(bool retry, int delay, bool skip)
    {
        var (driver, request, now, snagAt) = DriverAtBlockedBend();
        if (retry)
        {
            driver.Stop(new NavFailure("busy", Retryable: true), now);
            driver.Go(request, 133, snagAt + 59, character: 1);
        }
        var trip = driver.Trip!;
        var plannedAt = retry ? snagAt + 59 : now;
        trip.ReleaseQuery(plannedAt);
        Assert.True(trip.Variation.SkipShortcuts);
        driver.Planned(new TripPlan([new TripLeg(LegKind.Walk, [request.From, request.To])], false, "", null), plannedAt);
        Assert.True(trip.MapChanged(snagAt + delay));
        var sense = new TripSense { Time = snagAt + delay, Position = request.From, Mounted = true };
        Assert.NotNull(driver.Tick(new NavWorld(sense, 133)).Plan);
        trip.ReleaseQuery(snagAt + delay);
        Assert.Equal(skip, trip.Variation.SkipShortcuts);
    }

    [Fact]
    public void ReplacingTheWalkOfTheSamePursuitKeepsItsSnagAcrossFloorsDistancesAndModes()
    {
        var (driver, request, now, at) = DriverAtBlockedBend();
        driver.Planned(new TripPlan([new TripLeg(LegKind.Walk, [request.From, request.To])], false, "", null), now);
        foreach (var target in new[]
        {
            request with { To = request.To + 20 * Vector3.UnitX },
            request with { Floor = RouteFloor.Nearby },
            request with { RideFollows = !request.RideFollows },
        })
        {
            var old = driver.Trip!;
            var change = driver.Go(target, 133, at + 61, character: 1, continuing: driver.ActiveRequest);
            Assert.Equal(GoResult.Started, change.Result);
            var current = driver.Trip!;
            Assert.NotSame(old, current);
            Assert.Equal(at, current.ShortcutSnagAt);
            current.ReleaseQuery(at + 61);
            Assert.True(current.Variation.SkipShortcuts);
            driver.Planned(new TripPlan([new TripLeg(LegKind.Walk, [target.From, target.To])], false, "", null), at + 61);
        }
        driver.Stop(null, at + 62);
        driver.Go(request, 133, at + 63, character: 1);
        Assert.False(driver.Trip!.Variation.SkipShortcuts);
    }

    [Fact]
    public void RecheckingArrivalBeforeTheFirstWayOfAReplacementStillSetsATravelDeadline()
    {
        var (driver, request, now, _) = DriverAtBlockedBend();
        var here = request.From;
        var far = request with { To = here + 10 * Vector3.UnitZ, RideFollows = !request.RideFollows, Range = 1 };
        var near = far with { To = here - .8f * Vector3.UnitZ };
        Assert.Equal(GoResult.Started, driver.Go(far, 133, now, character: 1, continuing: driver.ActiveRequest).Result);
        var trip = driver.Trip!;
        var owner = trip.ReleaseQuery(now);
        Assert.Null(driver.Go(near, 133, now + .1, character: 1, continuing: driver.ActiveRequest).Plan);
        var way = new TripPlan([new TripLeg(LegKind.Walk, [here, far.To])], false, "", null);
        Assert.False(driver.PlannedFor(owner, way, trip.InitialPlanWindow, now + .2, out _, inAir: false, position: here));
        Assert.Null(driver.Go(far, 133, now + .3, character: 1, continuing: driver.ActiveRequest).Plan);
        var sense = new TripSense { Time = now + .4, Position = here, Mounted = true };
        Assert.NotNull(driver.Tick(new NavWorld(sense, 133)).Plan);
        Assert.True(driver.PlannedFor(trip.ReleaseQuery(now + .5), way, trip.InitialPlanWindow,
            now + .6, out _, inAir: false, position: here));
        Assert.True(trip.TimeLimit > 0);
        driver.Tick(new NavWorld(sense with { Time = now + 100 }, 133));
        Assert.False(driver.Busy);
        Assert.NotNull(driver.Failure);
    }

    [Fact]
    public void ANewTripCannotClaimTheSnagOfAnUnidentifiedPredecessor()
    {
        var (driver, request, now, _) = DriverAtBlockedBend(0);
        var other = request with { To = request.To + 21 * Vector3.UnitX };
        Assert.Equal(GoResult.Started, driver.Go(other, 133, now + 1, character: 2).Result);
        Assert.False(driver.Trip!.Variation.SkipShortcuts);
        driver.Stop(null, now + 2);
        driver.Go(request, 133, now + 3, character: 2);
        Assert.False(driver.Trip!.Variation.SkipShortcuts);
    }

    [Fact]
    public void ALateCharacterCanClaimAnAnonymousSnagOnlyAlongTheSamePursuit()
    {
        var (driver, request, now, at) = DriverAtBlockedBend(0);
        var moved = request with { To = request.To + 21 * Vector3.UnitX };
        var active = driver.ActiveRequest;
        driver.Go(moved, 133, now + 1, continuing: active);
        Assert.True(driver.NeedsCharacter);
        Assert.True(driver.Trip!.HasOwnSnag);
        driver.ResolveCharacter(1, 133, now + 2);
        driver.Stop(null, now + 3);
        driver.Go(moved, 133, at + 59, character: 1, continuing: active);
        Assert.True(driver.Trip!.Variation.SkipShortcuts);
        Assert.False(driver.Trip.HasOwnSnag);
        driver.Trip.ReleaseQuery(at + 61);
        Assert.False(driver.Trip.Variation.SkipShortcuts);
    }

    [Theory]
    [InlineData(133, 1, true)]
    [InlineData(133, 2, false)]
    [InlineData(132, 1, false)]
    public void AStaleRequestOrADifferentCharacterOrZoneEndsThePursuit(uint zone, ulong character, bool stale)
    {
        var (driver, request, now, at) = DriverAtBlockedBend();
        driver.Planned(new TripPlan([new TripLeg(LegKind.Walk, [request.From, request.To])], false, "", null), now);
        var id = driver.ActiveRequest;
        var move = driver.Go(request with { To = request.To + 4 * Vector3.UnitX }, zone, at + 61,
            character: character, continuing: stale ? id + 1 : id);
        Assert.Equal(GoResult.Started, move.Result);
        Assert.False(driver.Trip!.Variation.SkipShortcuts);
    }

    [Fact]
    public void WaitingForTheMapCanUseUpTheRestOfTheMinuteBeforeTheFirstPlan()
    {
        var (driver, request, now, snagAt) = DriverAtBlockedBend();
        driver.Stop(new NavFailure("busy", Retryable: true), now);
        driver.Go(request, 133, snagAt + 59, character: 1);
        var trip = driver.Trip!;
        Assert.True(trip.Variation.SkipShortcuts);
        trip.ReleaseQuery(snagAt + 61);
        Assert.False(trip.Variation.SkipShortcuts);
    }

    [Theory]
    [InlineData(RouteFloor.Flag, 5, 0)]
    [InlineData(RouteFloor.Nearby, 5, 0)]
    [InlineData(RouteFloor.Flag, 0, 5)]
    [InlineData(RouteFloor.Nearby, 0, 5)]
    public void ResolvingAMarkerCannotClearTheZoneBlock(RouteFloor floor, float markerY, float floorY)
    {
        var (driver, request, now, _) = DriverAtBlockedBend();
        driver.Stop(new NavFailure("busy", Retryable: true), now);
        var marker = request with { Floor = floor, To = request.To + markerY * Vector3.UnitY };
        Assert.Equal(GoResult.Started, driver.Go(marker, 133, now + 1, character: 1).Result);
        var trip = driver.Trip!;
        trip.UpdatePlanningRequest(marker with { FloorHint = marker.To, To = request.To + floorY * Vector3.UnitY });
        trip.ReleaseQuery(now + 1);
        Assert.True(trip.Variation.SkipShortcuts);
    }

    [Theory]
    [InlineData(.5f)]
    [InlineData(2f)]
    public void ReplacingABlockedTripKeepsTheBlockAtAnyGoal(float shift)
    {
        var (driver, request, now, _) = DriverAtBlockedBend();
        var replacement = request with { MayFly = !request.MayFly, To = request.To + shift * Vector3.UnitX };
        Assert.Equal(GoResult.Started, driver.Go(replacement, 133, now + 1, character: 1).Result);
        Assert.True(driver.Trip!.Variation.SkipShortcuts);
    }

    [Fact]
    public void SuccessiveReplacementsKeepTheBlockBeyondTheOriginalGoal()
    {
        var (driver, request, now, _) = DriverAtBlockedBend();
        var near = request with { MayFly = !request.MayFly, To = request.To + .5f * Vector3.UnitX };
        Assert.Equal(GoResult.Started, driver.Go(near, 133, now + 1, character: 1).Result);
        Assert.True(driver.Trip!.Variation.SkipShortcuts);
        // Another half-yalm step is a full yalm from the original goal.
        var further = request with { To = request.To + Vector3.UnitX };
        Assert.Equal(GoResult.Started, driver.Go(further, 133, now + 2, character: 1).Result);
        Assert.True(driver.Trip!.Variation.SkipShortcuts);
    }

    [Theory]
    [InlineData(RouteFloor.Nearby, 5f)]
    [InlineData(RouteFloor.Flag, -5f)]
    public void ResolvingAnotherFloorKeepsTheRecoveryOfTheTripThatHitThePost(RouteFloor floor, float rise)
    {
        var (driver, request, now, _) = DriverAtBlockedBend();
        var trip = driver.Trip!;
        var target = request.To + rise * Vector3.UnitY;
        trip.UpdatePlanningRequest(request with { Floor = floor, FloorHint = request.To, To = target });
        Assert.Equal(target, trip.ReleaseQuery(now).To);
        Assert.True(trip.Variation.SkipShortcuts);

        // A separate trip to the new floor still belongs to this zone.
        driver.Stop(new NavFailure("busy", Retryable: true), now);
        Assert.Equal(GoResult.Started, driver.Go(request with { To = target }, 133, now + 1, character: 1).Result);
        Assert.True(driver.Trip!.Variation.SkipShortcuts);
    }

    [Theory]
    [InlineData(5, 5f)]
    [InlineData(61, .5f)]
    public void FollowingAMovingTargetKeepsTheOriginalRecoveryForTheEntireTrip(int delay, float firstShift)
    {
        var (driver, request, now, snagAt) = DriverAtBlockedBend();
        var trip = driver.Trip!;
        // A search near a marker can turn into an exact target even within the usual arrival radius.
        trip.UpdatePlanningRequest(request with { Floor = RouteFloor.Nearby, FloorHint = request.To });
        driver.Planned(WalkTo(request.To), now);
        var time = snagAt + delay;
        foreach (var shift in new[] { firstShift, 8, 3, 10, 0 })
        {
            var goal = request.To + shift * Vector3.UnitX;
            var move = driver.Go(request with { To = goal }, 133, time, character: 1);
            Assert.Equal(GoResult.Retargeted, move.Result);
            Assert.Same(trip, driver.Trip);
            Assert.Equal(goal, move.Plan!.To);
            Assert.True(trip.Variation.SkipShortcuts);
            trip.ReleaseQuery(time);
            Assert.True(trip.Variation.SkipShortcuts);
            driver.Planned(WalkTo(goal), time);
            time++;
        }

        TripPlan WalkTo(Vector3 goal) => new([new TripLeg(LegKind.Walk, [request.From, goal])], false, "", null);
    }

    [Theory]
    [InlineData(false, 5, 5, true)]
    [InlineData(true, 5, 5, true)]
    [InlineData(false, .625f, 5, true)]
    [InlineData(true, .625f, 5, true)]
    [InlineData(true, .625f, 61, false)]
    public void RetargetingChecksTimeSinceTheSnagAtAnyDistance(bool walking, float shift, int delay, bool skip)
    {
        var (driver, request, now, snagAt) = DriverAtBlockedBend();
        driver.Stop(new NavFailure("busy", Retryable: true), now);
        // The two nearby goals are over one yalm apart, so a change between
        // them re-aims the active trip even though both are near the first snag.
        var retry = request with { To = request.To - .625f * Vector3.UnitX };
        driver.Go(retry, 133, now + 1, character: 1);
        var trip = driver.Trip!;
        Assert.True(trip.Variation.SkipShortcuts);
        if (walking) driver.Planned(new TripPlan([new TripLeg(LegKind.Walk, [retry.From, retry.To])], false, "", null), now + 1);
        var latest = request with { To = request.To + shift * Vector3.UnitX };
        Assert.Equal(GoResult.Retargeted, driver.Go(latest, 133, snagAt + delay, character: 1).Result);
        Assert.Same(trip, driver.Trip);
        Assert.Equal(skip, trip.Variation.SkipShortcuts);
    }

    [Theory]
    [InlineData(132, 1, 0, 1, false, false)]
    [InlineData(133, 2, 0, 1, false, false)]
    [InlineData(133, 1, 5, 1, false, true)]
    [InlineData(133, 1, 0, 61, false, false)]
    [InlineData(133, 1, 0, 1, true, true)]
    public void OnlyZoneCharacterAndTimeDecideWhetherARideSkipsShortcuts(uint zone, ulong character, float shift, int delay, bool cancel, bool skip)
    {
        var (driver, request, now, _) = DriverAtBlockedBend();
        driver.Stop(cancel ? null : new NavFailure("busy", Retryable: true), now);
        driver.Go(request with { To = request.To + shift * Vector3.UnitX }, zone, now + delay, character: character);
        Assert.Equal(skip, driver.Trip!.Variation.SkipShortcuts);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    public void AShortcutBlockCannotPassBetweenTripsWithAnUnknownCharacter(ulong first, ulong retry)
    {
        var (driver, request, now, _) = DriverAtBlockedBend(first);
        driver.Stop(new NavFailure("busy", Retryable: true), now);
        Assert.Equal(GoResult.Started, driver.Go(request, 133, now + 1, character: retry).Result);
        Assert.False(driver.Trip!.Variation.SkipShortcuts);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public void OnlyAKnownDifferentCharacterStartsAnIndependentRoute(ulong character, bool skip)
    {
        var (driver, request, now, _) = DriverAtBlockedBend();
        driver.Stop(new NavFailure("busy", Retryable: true), now);
        driver.Go(request, 133, now + 1, character: 1);
        var trip = driver.Trip!;
        Assert.True(trip.Variation.SkipShortcuts);
        Assert.Equal(character == 2 ? GoResult.Started : GoResult.Same, driver.Go(request, 133, now + 2, character: character).Result);
        Assert.Equal(skip, ReferenceEquals(trip, driver.Trip));
        driver.Trip!.ReleaseQuery(now + 2);
        Assert.Equal(skip, driver.Trip.Variation.SkipShortcuts);
    }

    [Theory]
    [InlineData(0, 133, true)]
    [InlineData(2, 133, false)]
    [InlineData(1, 0, false)]
    public void ALoadingFrameKeepsTheLastKnownOwnerButADifferentCharacterDoesNot(ulong repeatedBy, uint zone, bool skip)
    {
        var (driver, request, now, _) = DriverAtBlockedBend(1, repeatedBy, zone);
        driver.Stop(new NavFailure("busy", Retryable: true), now);
        driver.Go(request, zone, now + 1, character: 1);
        Assert.Equal(skip, driver.Trip!.Variation.SkipShortcuts);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void ALoadingFrameNeverLosesTheCurrentDetourOrRestartsTheMinute(ulong initial)
    {
        var (driver, request, now, at) = DriverAtBlockedBend(initial);
        var trip = driver.Trip!;
        foreach (var id in new ulong[] { 0, 1, 0, 1 })
        {
            now += 1;
            Assert.Equal(GoResult.Same, driver.Go(request, 133, now, character: id).Result);
            Assert.Same(trip, driver.Trip);
            trip.ReleaseQuery(now);
            Assert.True(trip.Variation.SkipShortcuts);
        }
        driver.Stop(null, now);
        driver.Go(request, 133, at + 59, character: 1);
        Assert.True(driver.Trip!.Variation.SkipShortcuts);
        driver.Trip.ReleaseQuery(at + 61);
        Assert.False(driver.Trip.Variation.SkipShortcuts);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void AReturningCharacterUsesTheOriginalZoneDeadlineOnTheSameRequest(ulong other)
    {
        var (driver, request, now, at) = DriverAtBlockedBend();
        driver.Stop(null, now);
        driver.Go(request, 133, now + 1, character: 1);
        Assert.True(driver.Trip!.Variation.SkipShortcuts);
        var action = other == 0 ? GoResult.Same : GoResult.Started;
        Assert.Equal(action, driver.Go(request, 133, now + 2, character: other).Result);
        Assert.Equal(other == 0, driver.Trip!.Variation.SkipShortcuts);
        Assert.Equal(action, driver.Go(request, 133, now + 3, character: 1).Result);
        driver.Trip.ReleaseQuery(at + 59);
        Assert.True(driver.Trip.Variation.SkipShortcuts);
        driver.Trip.ReleaseQuery(at + 61);
        Assert.False(driver.Trip.Variation.SkipShortcuts);
    }

    [Fact]
    public void AnIgnoredAdjustmentKeepsTheAcceptedDestinationAndTheZoneBlock()
    {
        var (driver, request, now, _) = DriverAtBlockedBend();
        driver.Stop(new NavFailure("busy", Retryable: true), now);
        var retry = request with { To = request.To + .625f * Vector3.UnitX };
        driver.Go(retry, 133, now + 1, character: 1);
        var trip = driver.Trip!;
        var adjustment = request with { To = request.To + Vector3.UnitX };
        Assert.Equal(GoResult.Same, driver.Go(adjustment, 133, now + 2, character: 1).Result);
        Assert.Equal(retry.To, trip.ReleaseQuery(now + 2).To);
        Assert.True(trip.Variation.SkipShortcuts);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(8)]
    public void LearningTheCharacterAfterDepartureReplacesTheShortcutWithoutStartingAnotherMinute(int frames)
    {
        var (driver, _, now, first) = DriverAtBlockedBend();
        driver.Stop(null, now);
        var (request, plan, _) = NavWalkShortcutTests.ShortcutBevel(true, false, false, 16);
        driver.Go(request, 133, now + 1);
        Assert.True(driver.NeedsCharacter);
        driver.Planned(plan, now + 1);
        Assert.False(driver.Trip!.Variation.SkipShortcuts);
        for (var i = 0; i < frames; i++)
        {
            var step = new TripSense(now + 1 + i / 30d, new(0, 0, i * 16f / 30), 0, true, false, false, false);
            Assert.Null(driver.Tick(new NavWorld(step, 133)).Plan);
        }
        driver.ResolveCharacter(1, 133, now + 1 + frames / 30d);
        Assert.False(driver.NeedsCharacter);
        Assert.True(driver.Trip.Variation.SkipShortcuts);
        var here = new Vector3(0, 0, frames * 16f / 30);
        var sense = new TripSense(now + 1 + frames / 30d, here, 0, true, false, false, false);
        var order = driver.Tick(new NavWorld(sense, 133));
        Assert.False(order.Move);
        Assert.Equal(here, order.Plan!.From);
        Assert.Equal(request.To, order.Plan.To);
        Assert.False(driver.Trip.HasOwnSnag);
        Assert.Null(driver.Tick(new NavWorld(sense with { Time = sense.Time + .1 }, 133)).Plan);
        var query = driver.Trip.ReleaseQuery(sense.Time + .2);
        Assert.True(driver.Trip.Variation.SkipShortcuts);
        var safe = new TripPlan([new TripLeg(LegKind.Walk, [here, request.To])], false, "", null);
        Assert.True(driver.PlannedFor(query, safe, RoutePlanWindow.ForTrip(driver.Trip, sense.Time), sense.Time + .3, out _, inAir: false));
        Assert.Equal(TripPhase.Walk, driver.Trip.Phase);
        driver.Trip.ReleaseQuery(first + 61);
        Assert.False(driver.Trip.Variation.SkipShortcuts);
    }

    private static (TripDriver Driver, TripRequest Request, double Now, double SnagAt) DriverAtBlockedBend(
        ulong character = 1, ulong? repeatedBy = null, uint zone = 133)
    {
        var (request, plan, _) = NavWalkShortcutTests.ShortcutBevel(true, false, false, 16);
        var driver = new TripDriver { Exact = true };
        driver.Go(request, zone, 0, character: character);
        if (repeatedBy.HasValue)
            Assert.Equal(repeatedBy != 0 && repeatedBy != character ? GoResult.Started : GoResult.Same, driver.Go(request, zone, 0, character: repeatedBy.Value).Result);
        driver.Planned(plan, 0);
        double? snagAt = null;
        for (var i = 0; i < 6 * 30; i++)
        {
            var sense = new TripSense(i / 30d, new(0, 0, MathF.Min(i * 16f / 30, 13)), 0, true, false, false, false);
            var order = driver.Tick(new NavWorld(sense, zone));
            if (driver.Trip?.Variation.SkipShortcuts == true) snagAt ??= sense.Time;
            if (order.Plan is not { } retry) continue;
            Assert.True(driver.Trip!.Variation.SkipShortcuts);
            return (driver, retry, sense.Time, snagAt!.Value);
        }
        throw new InvalidOperationException("The snag at the post did not lead to a new plan.");
    }

    [Fact]
    public void AStalledShortcutApproachAsksOnceForTheUncutWayAndKeepsItForThisTrip()
    {
        var (request, plan, _) = NavWalkShortcutTests.ShortcutBevel(true, false, false, 16);
        var trip = new Trip(request, seed: 1, openAhead: null, exact: true);
        trip.Planned(plan, 0);
        // The post catches the mount one yalm before the first bend. Never move or turn it past the post.
        TripSense At(int frame) => new(frame / 8.0, new(0, 0, Math.Min(frame * 2, 14)), 0, true, false, false, false);
        for (var i = 0; i < 7; i++) trip.Tick(At(i));
        for (var i = 7; i < 15; i++) Assert.True(trip.Tick(At(i)).Creep);
        var order = trip.Tick(At(15));
        Assert.True(order.Replan);
        Assert.False(order.Move);
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        Assert.True(trip.Variation.TakeBest);
        Assert.False(trip.Tick(At(16)).Replan);

        // A new plan from here could cut across the same obstacle. Keep both original corners
        // through a replay of the recovery and on later map changes.
        var from = At(16).Position;
        Vector3[] around = [from, from + new Vector3(1, 0, -4), request.To + new Vector3(-1, 0, -4), request.To];
        var maps = new NavWallOffsetTests.CornerWalls(new GroundPath(PathEnd.Complete, around))
        {
            Walls = [around[1]],
            Fits = _ => false,
        };
        var remaining = request with { From = from };
        var replay = TripReplay.Read(TripReplay.Arguments(133, remaining, trip.Variation, null).Split(' '));
        var recovery = Plan(maps, remaining, 16, replay.Variation);
        Assert.Contains(around[1], Assert.Single(recovery.Legs).Points);
        trip.Planned(recovery, At(17).Time);
        Assert.False(trip.Variation.TakeBest);
        Assert.False(trip.NoHeadway);
        Assert.Contains(around[1], Assert.Single(Plan(maps, remaining, 16, trip.Variation).Legs).Points);
        Assert.DoesNotContain(around[1], Assert.Single(Plan(maps, remaining, 16).Legs).Points);
    }

    [Fact]
    public void TheHeldFrameBetweenTwoShortcutBendsIsNotEvidenceOfGettingStuck()
    {
        var (request, plan, _) = NavWalkShortcutTests.ShortcutBevel(true, false, true, 16);
        var probes = 0;
        var trip = new Trip(request, seed: 1, openAhead: (_, _) => { probes++; return true; }, exact: true);
        var rider = Ride(trip, plan, request, 16, 5);
        Assert.Equal(TripPhase.Done, trip.Phase);
        Assert.Contains(rider.Frames, f => f.Phase == TripPhase.Walk && !f.Order.Move);
        Assert.Equal(rider.Frames.Count(f => f.Order.Underway()), probes);
    }

    private static Rider CheckedRide(TripRequest request, TripPlan plan, int speed, int fps, bool exact = true,
        Func<int, Vector3, double>? frameTime = null)
    {
        var trip = new Trip(request, seed: 1, openAhead: null, exact: exact);
        var rider = Ride(trip, plan, request, speed, fps, frameTime: frameTime);
        Assert.Equal(TripPhase.Done, trip.Phase);
        Assert.InRange(Worst(rider, Checked(Assert.Single(plan.Legs))), 0, GroundSettings.Game.AgentRadius);
        return rider;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ShortRidingFramesNeedNoReducedInputOnTheApproachToAShortcutBend(bool room)
    {
        foreach (var reverse in new[] { false, true })
        {
            var (request, plan, _) = NavWalkShortcutTests.ShortcutBevel(true, room, reverse, 16);
            var leg = Assert.Single(plan.Legs);
            foreach (var fps in new[] { 60, 120, 144, 240 })
            {
                var rider = CheckedRide(request, plan, 16, fps);
                var slow = rider.Frames.Where(f => f.Phase == TripPhase.Walk && !f.Order.Underway()).ToArray();
                if (room) Assert.Empty(slow);
                else
                {
                    Assert.NotEmpty(slow);
                    // The mount must still turn at a blocked bend, but need never brake on the straight.
                    Assert.All(slow, f => Assert.True(Vector3.Distance(f.At, leg.Points[1]) <= 0.6f
                        || Vector3.Distance(f.At, leg.Points[2]) <= 0.6f, $"Unexpected slow step at {f.At} at {fps} fps"));
                }
            }
        }
    }

    [Fact]
    public void TheFirstStrideLeavingABlockedBevelKeepsTheCheckedExitHeading()
    {
        var (request, plan, _) = NavWalkShortcutTests.ShortcutBevel(true, false, false, 9);
        // Uneven frames at 15–25 fps can put the mount within reach of both bends, still beside the exit.
        int[] fps = [18, 18, 22, 20, 23, 23, 17, 21, 22, 15, 24, 16, 23, 24, 25, 23, 18, 19, 21, 19,
            16, 15, 24, 20, 21, 21, 16, 15, 24, 20, 15, 24, 19, 23, 15, 23, 15, 15, 18];
        CheckedRide(request, plan, 9, 20, frameTime: (i, _) => 1.0 / fps[i % fps.Length]);
    }

    [Theory]
    [InlineData(21, 1.8f, true, true, 16, 15)]
    [InlineData(21, 0.25f, true, false, 16, 16)]
    [InlineData(39.9f, 0.35f, false, false, 9, 240)]
    [InlineData(-39, 0.25f, false, false, 9, 240)]
    [InlineData(-25, 1.8f, true, true, 9, 16)]
    [InlineData(25, 2.4f, false, true, 12, 240)]
    public void TheMountFollowsTheWholeShortcutBendAcrossAnglesAndSpacings(float degrees, float gap, bool room,
        bool reverse, int speed, int fps)
    {
        foreach (var exact in new[] { true, false })
        {
            var (request, plan, _) = NavWalkShortcutTests.ShortcutBevel(exact, room, reverse, speed, degrees: degrees, gap: gap);
            var leg = Assert.Single(plan.Legs);
            Assert.Contains(2, leg.ShortcutBends);
            var rider = CheckedRide(request, plan, speed, fps, exact);
            if (room) Assert.Empty(Stops(rider, request.To));
        }
    }

    [Theory]
    [InlineData(144, 0.25f, 0.3f)]
    [InlineData(60, 0.5f, 0.2f)]
    public void OneFrameAtFifteenFpsBetweenBlockedBendsStaysInsideTheCheckedTurn(int fps, float gap, float fromBend)
    {
        foreach (var reverse in new[] { true, false })
        {
            var (request, plan, _) = NavWalkShortcutTests.ShortcutBevel(true, false, reverse, 16, degrees: 39.9f, gap: gap);
            RideWithFrameDrop(request, plan, 16, fps, fromBend, exact: true);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheMountCanTakeTheShorterSideOfABlockAndTurnOnTheGroundMap(bool reverse)
    {
        using var ground = NavWallOffsetTests.Build(new ZoneScene.Builder().Floor(-10, -10, 40, 40, 0)
            .Block(new Vector3(4, 0, 6), new Vector3(6, 3, 8))
            .Block(new Vector3(11, 0, 13), new Vector3(13, 3, 15)).Build());
        Vector3[] around = [new(1, 0, 0), new(10, 0, 5), new(10, 0, 10), new(1, 0, 15), new(2, 0, 16.4f), new(14, 0, 20.4f)];
        if (reverse) Array.Reverse(around);
        Assert.True(ground.GroundPathClear(around));
        Assert.False(ground.GroundTurnClear(around[0], around[^1]));
        var maps = new NavWallOffsetTests.RealMaps(ground) { Given = new GroundPath(PathEnd.Complete, around) };
        var request = Riding(around[0], around[^1]);
        var plan = Plan(maps, request, 16, new TripVariation(1, true));
        var leg = Assert.Single(plan.Legs);
        Assert.True(ground.GroundPathClear(leg.Points));
        Assert.Equal(4, leg.Points.Count);
        Assert.Contains(2, leg.ShortcutBends);
        Assert.True(leg.TurnRoom.ContainsKey(1));
        foreach (var fps in new[] { 15, 30, 60, 144 })
        {
            var rider = CheckedRide(request, plan, 16, fps);
            Assert.Empty(Stops(rider, request.To));
            Assert.True(ground.GroundPathClear(rider.Frames.Select(f => f.At).ToArray()));
        }
    }

    [Theory]
    [InlineData(15)]
    [InlineData(20)]
    [InlineData(60)]
    [InlineData(144)]
    public void TheRideThatPaysForABlockedTurnArrivesSoonerThanTheOriginalDetour(int fps)
    {
        foreach (var reverse in new[] { false, true })
        {
            int Frames(bool skip)
            {
                var (request, plan, _) = NavWalkShortcutTests.ShortcutBevel(true, false, reverse, 16, skipShortcuts: skip);
                Assert.Equal(skip, Assert.Single(plan.Legs).ShortcutBends.Count == 0);
                var trip = new Trip(request, seed: 1, openAhead: null, exact: true);
                var rider = Ride(trip, plan, request, 16, fps);
                Assert.Equal(TripPhase.Done, trip.Phase);
                return rider.Frames.Count;
            }
            Assert.True(Frames(false) < Frames(true));
        }
    }

    [Theory]
    [InlineData(21, 0.25f, false, 60, 1.7f)]
    [InlineData(39.9f, 0.5f, true, 144, 3f)]
    public void TheMountCanStillEnterAClearCurveAfterASingleLongerFrame(float degrees, float gap, bool reverse, int fps, float atGap)
    {
        var (request, plan, _) = NavWalkShortcutTests.ShortcutBevel(false, true, reverse, 12, degrees: degrees, gap: gap);
        var rider = RideWithFrameDrop(request, plan, 12, fps, atGap, exact: false);
        Assert.Empty(Stops(rider, request.To));
    }

    [Theory]
    [InlineData(false, 39.9f, .05f, 120, .9f)]
    [InlineData(false, 39.9f, .4f, 90, .7f)]
    [InlineData(false, 39.9f, 1.8f, 60, .7f)]
    [InlineData(true, 21f, 2.4f, 144, 3.9f)]
    [InlineData(true, 21f, 2.4f, 60, 4.2f)]
    public void OneLateFrameCannotSkipATightPairOrStopAClearTurn(bool room, float degrees, float gap, int fps, float fromBend)
    {
        foreach (var reverse in new[] { false, true })
        {
            var (request, plan, _) = NavWalkShortcutTests.ShortcutBevel(false, room, reverse, 16, degrees: degrees, gap: gap);
            Assert.Contains(2, Assert.Single(plan.Legs).ShortcutBends);
            var rider = RideWithFrameDrop(request, plan, 16, fps, fromBend, exact: false, drop: .085);
            if (room) Assert.Empty(Stops(rider, request.To));
        }
    }

    [Fact]
    public void TheOldTurnCanReachTheGoalEvenWhenItsStraightSegmentsMiss()
    {
        Vector3[] around = [Vector3.Zero, new(0, 0, 10), new(10, 0, 10), new(25, 0, 10), new(30, 0, 10), new(1.3f, 0, 8.7f)];
        var maps = new NavWallOffsetTests.CornerWalls(new GroundPath(PathEnd.Complete, around))
        {
            Walls = [around[1]],
            Clear = (a, b) => !around.Contains(a) || !around.Contains(b) || a == around[0] && b == around[3],
        };
        var request = NavWallOffsetTests.OnFoot(around[0], around[^1]) with { MayMount = true, Mounted = true };
        int Frames(bool skip)
        {
            var plan = NavWallOffsetTests.Plan(maps, request, new TripVariation(1, true) { SkipShortcuts = skip },
                new TripTimeModel { RideSpeed = 9 });
            var trip = new Trip(request, 1, openAhead: null, exact: true);
            var rider = Ride(trip, plan, request, 9, 60);
            Assert.Equal(TripPhase.Done, trip.Phase);
            return rider.Frames.Count;
        }
        var plain = Frames(true);
        Assert.InRange(plain, 1, 90);
        Assert.InRange(Frames(false), 1, plain);
    }

    [Theory]
    [InlineData(true, 16, 30)]
    [InlineData(false, 9, 15)]
    public void AShorterPartOfTheRideCannotSkipAnEarlierArrival(bool exact, int speed, int fps)
    {
        // The leg doubles back. The original ride can finish beside the goal
        // on its third stretch, well before reaching its last point in order.
        int Frames(bool skip)
        {
            var (request, plan, _) = NavWalkShortcutTests.ShortcutBevel(exact, false, false, speed, offset: 12,
                degrees: 35, gap: 2.4f, exitDegrees: 125, skipShortcuts: skip);
            var trip = new Trip(request, 1, openAhead: null, exact: exact);
            var rider = Ride(trip, plan, request, speed, fps);
            Assert.Equal(TripPhase.Done, trip.Phase);
            return rider.Frames.Count;
        }
        var plain = Frames(true);
        Assert.True(plain <= 2 * fps);
        Assert.InRange(Frames(false), 1, plain);
    }

    [Fact]
    public void TheSecondBendOfABlockedShortcutTurnCannotStartItsOwnUncheckedCurve()
    {
        var (request, plan, _) = NavWalkShortcutTests.ShortcutBevel(false, false, false, 16, offset: 15,
            degrees: 39.9f, gap: 2.05f, exitDegrees: 99.9f);
        Assert.Contains(2, Assert.Single(plan.Legs).ShortcutBends);
        CheckedRide(request, plan, 16, 240, exact: false);
    }

    [Fact]
    public void ALateStrideCannotBypassASquareCornerOnTheApproachToAShortcut()
    {
        var (request, plan, _) = NavWalkShortcutTests.ShortcutBevel(true, false, true, 16, offset: 15,
            degrees: 35, gap: 2.4f, exitDegrees: 125);
        Assert.Contains(2, Assert.Single(plan.Legs).ShortcutBends);
        RideWithFrameDrop(request, plan, 16, 60, .9f, exact: true, drop: .1);
    }

    [Fact]
    public void OneSlowFrameBetweenBendsCannotPullTheNextFullStrideAcrossTheStep()
    {
        var (request, plan, _) = NavWalkShortcutTests.ShortcutBevel(false, false, false, 16, degrees: 39.9f, gap: 2.4f);
        Assert.Contains(2, Assert.Single(plan.Legs).ShortcutBends);
        var rider = RideWithFrameDrop(request, plan, 16, 60, .5f, exact: false, drop: .072);
        Assert.InRange(Stops(rider, request.To).Count, 0, 2); // At most one stop for each blocked bend.
    }

    [Theory]
    [InlineData(60, .5f, .7f, .09)]
    [InlineData(120, .5f, .65f, .1)]
    [InlineData(120, .4f, .8f, .1)]
    [InlineData(120, .05f, 1.02f, .1)]
    [InlineData(224, .61f, .65f, .1)]
    [InlineData(240, .5f, .65f, .1)]
    public void AFrameSpikeOnAFastRideKeepsTheLastFullStrideInsideTheTightTurn(int fps, float gap, float fromBend, double drop)
    {
        foreach (var reverse in new[] { false, true })
        {
            var (request, plan, _) = NavWalkShortcutTests.ShortcutBevel(true, false, reverse, 16, degrees: 39.9f, gap: gap);
            Assert.Contains(2, Assert.Single(plan.Legs).ShortcutBends);
            RideWithFrameDrop(request, plan, 16, fps, fromBend, exact: true, drop: drop);
        }
    }

    private static Rider RideWithFrameDrop(TripRequest request, TripPlan plan, int speed, int fps, float atGap, bool exact,
        double drop = 1.0 / 15)
    {
        var bend = Assert.Single(plan.Legs).Points[1];
        return RideWithFrameDrop(request, plan, speed, fps, at => Vector3.Distance(at, bend) < atGap, exact, drop);
    }

    private static Rider RideWithFrameDrop(TripRequest request, TripPlan plan, int speed, int fps, Func<Vector3, bool> due, bool exact, double drop)
    {
        var changed = false;
        double FrameTime(int i, Vector3 at)
        {
            if (changed || !due(at)) return 1.0 / fps;
            changed = true;
            return drop;
        }
        var rider = CheckedRide(request, plan, speed, fps, exact, FrameTime);
        Assert.True(changed);
        return rider;
    }

    [Fact]
    public void RealFifteenFpsFramesStayOnTheMovingTurn()
    {
        // 400 ms for six updates. No single frame duration is exactly 1/15 s.
        int[] milliseconds = [67, 72, 61, 65, 66, 69];
        foreach (var reverse in new[] { false, true })
        foreach (var room in new[] { false, true })
        foreach (var speed in new[] { 9, 12, 16 })
        {
            var (request, plan, _) = NavWalkShortcutTests.ShortcutBevel(true, room, reverse, speed);
            for (var shift = 0; shift < milliseconds.Length; shift++)
            {
                var rider = CheckedRide(request, plan, speed, 15, frameTime: (i, _) => milliseconds[(i + shift) % milliseconds.Length] / 1000d);
                if (room) Assert.Empty(Stops(rider, request.To));
            }
        }
    }

    [Theory]
    [InlineData(30)]
    [InlineData(60)]
    [InlineData(144)]
    public void OneLateUpdateBeforeAClearBendDoesNotForceAStandingTurn(int fps)
    {
        var (request, plan, _) = NavWalkShortcutTests.ShortcutBevel(true, true, false, 16);
        foreach (var milliseconds in new[] { 69, 72, 85, 100 })
        for (var at = 8; at <= 13; at++)
        {
            var rider = RideWithFrameDrop(request, plan, 16, fps, position => position.Z >= at, exact: true, drop: milliseconds / 1000d);
            Assert.Empty(Stops(rider, request.To));
        }
    }

    [Fact]
    public void TheGameClockCanRoundAFrameUpAtExactlyFifteenFps()
    {
        var (request, plan, _) = NavWalkShortcutTests.ShortcutBevel(true, true, false, 16);
        static double At(int frame) => Math.Round(frame * (double)TimeSpan.TicksPerSecond / 15) / TimeSpan.TicksPerSecond;
        var rider = CheckedRide(request, plan, 16, 15, frameTime: (i, _) => At(i + 1) - At(i));
        Assert.Empty(Stops(rider, request.To));
    }

    [Fact]
    public void AlternatingSlowAndFullOrdersAtABlockedShortcutStillReplan()
    {
        var (request, plan, _) = NavWalkShortcutTests.ShortcutBevel(true, false, false, 16);
        var trip = new Trip(request, seed: 1, openAhead: null, exact: true);
        trip.Planned(plan, 0);
        const double stopped = 53.0 / 60;
        var time = 0d;
        TripOrder Tick() => trip.Tick(new TripSense(time, new(0, 0, (float)Math.Min(time, stopped) * 16),
            0, true, false, false, false));
        for (var i = 0; i <= 53; i++)
        {
            time = i / 60.0;
            Tick();
        }
        var slow = false;
        var full = false;
        for (var i = 0; time - stopped < 1.25; i++)
        {
            time += i % 6 == 0 ? 1.0 / 15 : 1.0 / 60;
            var order = Tick();
            slow |= order.Creep;
            full |= order.Underway();
            if (order.Replan) break;
        }
        Assert.True(slow && full);
        Assert.InRange(time - stopped, 1, 1.2);
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        Assert.True(trip.Variation.SkipShortcuts);
    }

    [Theory]
    [InlineData(120, 110, 0.2f)]
    [InlineData(109, 98, 0.05f)]
    public void AFrameDropAtTheFirstTurnCannotCarryTheMountAcrossATinyBevel(int fps, int slowerFrame, float gap)
    {
        var (request, plan, _) = NavWalkShortcutTests.ShortcutBevel(true, false, false, 16, degrees: 39.9f, gap: gap);
        // A frame just before or after the first short step lasts 1/15 s, over a yalm at full speed.
        CheckedRide(request, plan, 16, fps, frameTime: (i, _) => i == slowerFrame ? 1.0 / 15 : 1.0 / fps);
    }

    [Fact]
    public void TheMountStaysInsideTheLastCheckedCurveAtAPartlyBlockedShortcut()
    {
        var post = new Vector3(0.92f, 0, 14.556f);
        var (request, plan, _) = NavWalkShortcutTests.ShortcutBevel(true, true, false, 16, degrees: 39.9f,
            fits: line => line.All(p => Vector3.Distance(p, post) >= 0.5f));
        var leg = Assert.Single(plan.Legs);
        Assert.Equal(0.5f + RiddenTurn.SafeCut, leg.TurnRoom[1], 3);
        foreach (var fps in new[] { 240, 144, 60, 30, 15 })
            CheckedRide(request, plan, 16, fps);
    }

    [Fact]
    public void ABevelledCornerWithNoRoomShownIsNeverCutOnTheSafeCutAlone()
    {
        // The map's bevel: a 90-degree corner cut into two of 45 half a yalm apart, joined into one to turn at. The safe cut is safe only
        // for a single corner (a joined corner's curve can sit 0.76 outside its chords): with no room shown, it is turned standing.
        var points = new[] { Vector3.Zero, new Vector3(0, 0, 39.5f), new Vector3(0.5f, 0, 40), new Vector3(40, 0, 40) };
        Assert.Equal(90 * Deg, RiddenTurn.CornerAt(points, 1, new HashSet<int>())!.Value.Turn, 2);
        var r = Riding(points[0], points[^1]);
        var plan = new TripPlan([new TripLeg(LegKind.Walk, points)], false, "", null) { Times = new TripTimeModel { RideSpeed = 12f } };
        foreach (var exact in new[] { true, false })
        {
            var rider = Ride(new Trip(r, seed: 5, openAhead: null, exact: exact), plan, r, 12f, 30);
            // Stood to turn at the bevel (at each of its two corners, as a passed bevel always was), nowhere else.
            var stops = Stops(rider, points[^1]);
            Assert.NotEmpty(stops);
            Assert.All(stops, p => Assert.True(Vector3.Distance(p, points[1]) < 1.2f || Vector3.Distance(p, points[2]) < 1.2f, $"stood at {p}"));
            Assert.All(rider.Frames, f => Assert.True(f.At.X <= 0.55f || f.At.Z >= 39.45f, $"cut the bevelled corner at {f.At} (exact {exact})"));
        }
    }

    [Fact]
    public void ACornerIsNotJoinedAcrossAPinnedOneWhenJudgingWhetherItWasPassedSharp()
    {
        // Two corners of 30 degrees a yalm and a half apart, the second pinned (a lift's lead-in): neither is sharp, and joined only across
        // the pin would they be. The mount turns through both moving.
        var c = new Vector3(0, 0, 40);
        var d = c + new Vector3(MathF.Sin(30 * Deg), 0, MathF.Cos(30 * Deg)) * 1.5f;
        var points = new[] { Vector3.Zero, c, d, d + new Vector3(MathF.Sin(60 * Deg), 0, MathF.Cos(60 * Deg)) * 40 };
        var r = Riding(points[0], points[^1]);
        var plan = new TripPlan([new TripLeg(LegKind.Walk, points) { Pinned = new HashSet<int> { 2 } }], false, "", null) { Times = new TripTimeModel { RideSpeed = 12f } };
        var trip = new Trip(r, seed: 5, openAhead: null, exact: true);
        var rider = Ride(trip, plan, r, 12f, 30);
        Assert.Equal(TripPhase.Done, trip.Phase);
        Assert.Empty(Stops(rider, points[^1]));
    }

    [Fact]
    public void ASwungCurveKeepsClearOfWhatLiesJustOutsideIt()
    {
        // A corner hugging a crate inside it swings out; a post a fifth of a yalm outside the widest swung curve leaves that one out (the
        // ride strays up to about half a yalm outside its line), the narrower swings still fit.
        var hugging = CrateInTheBend(12f);
        hugging.Crate(new Vector3(0.35f, 0, 39.65f), 0.2f);
        var r = Riding(hugging.Way[0], hugging.Way[^1]);
        Assert.Equal(RiddenTurn.SwingTries[^1], Plan(hugging, r).Legs[0].TurnOut[1], 3);
        var k = RiddenTurn.CornerAt(hugging.Way, 1, new HashSet<int>())!.Value;
        var widest = RiddenTurn.SwingCurve(k.Before, k.Apex, k.After, RiddenTurn.SwingTries[^1], RiddenTurn.SwingTries[^1]);
        var outermost = widest.MinBy(p => p.X);
        var post = hugging;
        post.Crate(outermost with { X = outermost.X - 0.3f }, 0.1f);
        var room = Plan(post, r).Legs[0].TurnOut;
        Assert.True(room.TryGetValue(1, out var swing) && swing < RiddenTurn.SwingTries[^1] && swing > 0, $"swing room {swing}");
    }

    [Theory]
    [InlineData(12f)]
    [InlineData(16f)]
    public void AQuarterSecondFrameInTheMiddleOfACurveStopsTheMountSoItsDriftDoesntGrow(float speed)
    {
        var maps = CrateInTheBend(speed);
        var r = Riding(maps.Way[0], maps.Way[^1]);
        var plan = Plan(maps, r, speed);
        var leg = Assert.Single(plan.Legs);
        foreach (var hitchAfter in new[] { 2, 6, 10 })
        {
            var trip = new Trip(r, seed: 7, openAhead: null, exact: true);
            var rider = Ride(trip, plan, r, speed, 30, hitchAfter, hitch: 0.25);
            Assert.Equal(TripPhase.Done, trip.Phase);
            var h = rider.Frames.FindIndex(f => f.Dt == 0.25);
            Assert.True(h >= 0);
            // The frame after the long one stands; nothing after it lies further outside than where the long frame put the mount.
            Assert.False(rider.Frames[h + 1].Order.Move);
            var lines = Checked(leg);
            var drifted = lines.Min(l => Beside(l, rider.Frames[h + 1].At));
            var after = rider.Frames.Skip(h + 1).Max(f => lines.Min(l => Beside(l, f.At)));
            Assert.True(after <= MathF.Max(drifted, 0.5f) + 0.05f, $"hitch after {hitchAfter}: drifted {drifted:0.00}, then {after:0.00}");
        }
    }

    /// <summary>
    /// A town's narrow street, 5 yalms between the buildings' walls (4 of walkable ground on the map): north 40 yalms, a right turn
    /// east for 40, a left turn north again. The map's walk hugs the inner wall at both corners.
    /// </summary>
    private static readonly (Vector3 Low, Vector3 High)[] Buildings =
    [
        (new(-10, 0, -10), new(-2.5f, 4, 90)),
        (new(2.5f, 0, -10), new(37.5f, 4, 37.5f)),
        (new(-2.5f, 0, 42.5f), new(37.5f, 4, 90)),
        (new(42.5f, 0, -10), new(60, 4, 90)),
        (new(37.5f, 0, -10), new(42.5f, 4, 37.5f)),
    ];

    private static readonly Vector3 StreetStart = new(0, 0, 0), StreetEnd = new(40, 0, 80);

    private static GroundMap Street()
    {
        var builder = new ZoneScene.Builder().Floor(-10, -10, 60, 90, 0);
        foreach (var (low, high) in Buildings) builder.Block(low, high);
        var scene = builder.Build();
        var settings = GroundSettings.Game with { TileCells = 200, MaxEdgeLength = 0 };
        var ground = new GroundMap(settings);
        var tiles = new GroundTileBuilder(settings);
        foreach (var tile in GroundTileBuilder.TilesToBuild(scene, settings)) ground.Add(tiles.Build(scene, tile));
        return ground;
    }

    /// <summary>How far a point is, across, from the nearest building's wall.</summary>
    private static float ToBuildings(Vector3 p) => Buildings.Min(b =>
    {
        var dx = MathF.Max(MathF.Max(b.Low.X - p.X, 0), p.X - b.High.X);
        var dz = MathF.Max(MathF.Max(b.Low.Z - p.Z, 0), p.Z - b.High.Z);
        return MathF.Sqrt(dx * dx + dz * dz);
    });

    /// <summary>A real ground map as the planner asks it (no flight map).</summary>
    private sealed class RealMaps(GroundMap ground) : ITripMaps
    {
        public Task<NavAnswer<GroundPath?>> Walk(Vector3 from, Vector3 to, CancellationToken cancel)
            => Task.FromResult(new NavAnswer<GroundPath?>(NavStatus.Ready, ground.FindPath(from, to)));
        public Task<NavStatus> FlightReady(CancellationToken cancel) => Task.FromResult(NavStatus.NoFlightMap);
        public Vector3? Lift(Vector3 point, AirMode mode) => null;
        public Vector3? AirNear(Vector3 point, AirMode mode, Vector3 from) => null;
        public AirPath Fly(Vector3 from, Vector3 to, AirMode mode) => AirPath.None(AirReason.StartNotFree);
        public NavAnswer<float?> GroundUnder(Vector3 point, float depth) => new(NavStatus.Ready, null);
        public bool? SmallIsland(Vector3 point) => ground.SmallIsland(point);
        public bool GroundTurnClear(Vector3 from, Vector3 to) => ground.GroundTurnClear(from, to);
        public bool GroundPathClear(IReadOnlyList<Vector3> points) => ground.GroundPathClear(points);
        public WallRoom? WallDistance(Vector3 point, float reach) => ground.WallDistance(point, reach);
        public SideRoom? FreeWidth(Vector3 from, Vector3 to, float reach) => ground.FreeWidth(from, to, reach);
        public IReadOnlyList<Vector3>? GroundCurve(IReadOnlyList<Vector3> points, float clearance) => ground.GroundCurve(points, clearance);
    }

    [Theory]
    [InlineData(12f)]
    [InlineData(16f)]
    public void ARiddenWayDownANarrowTownStreetTurnsItsCornersWhileMovingAndNeverThroughAWall(float speed)
    {
        using var ground = Street();
        var maps = new RealMaps(ground);
        var r = Riding(StreetStart, StreetEnd);
        var swung = 0;
        var fast = new List<int>();
        foreach (var (seed, exact) in new[] { (1, true), (1, false), (2, false), (3, false), (4, false) })
        {
            var plan = Plan(maps, r, speed, new TripVariation(seed, exact));
            Assert.Null(plan.Failure);
            var leg = Assert.Single(plan.Legs);
            swung += leg.TurnOut.Count;
            var trip = new Trip(r, seed, openAhead: null, exact: exact);
            var rider = Ride(trip, plan, r, speed, 30);
            Assert.Equal(TripPhase.Done, trip.Phase);
            var stops = Stops(rider, StreetEnd);
            Assert.True(stops.Count == 0, $"{speed} y/s, seed {seed} (exact {exact}): stood to turn at {string.Join(", ", stops)}");
            var nearest = rider.Frames.Min(f => ToBuildings(f.At));
            Assert.True(nearest >= 0.1f, $"{speed} y/s, seed {seed} (exact {exact}): {nearest:0.00} from a wall");
            fast.Add(FastTurns(rider));
        }
        // In exact mode the corners hug the walls (nothing moves them off): those are the corners that swing out.
        Assert.True(swung >= 2, $"only {swung} corners swung out");
        // The turns steered faster than the eased turn's own rate (the fallback up to 720 degrees a second, for a corner with no room
        // inside or out to swing): how often it fires on this street, two corners a trip.
        Assert.True(fast.Sum() <= FastestAllowed, $"{speed} y/s: {fast.Sum()} turns faster than the ordinary steering over {fast.Count} trips ({string.Join(", ", fast)})");
    }

    /// <summary>The turns (runs of moving frames) a ride steered faster than the eased turn's own steering rate allows.</summary>
    private static int FastTurns(Rider rider)
    {
        var (turns, inTurn) = (0, false);
        for (var i = 1; i < rider.Frames.Count; i++)
        {
            var (a, b) = (rider.Frames[i - 1], rider.Frames[i]);
            var fast = a.Order.Underway() && b.Order.Underway() && MathF.Abs(Heading.Wrap(b.Order.Heading - a.Order.Heading)) / (float)b.Dt > RiddenTurn.SteerRate + 10 * Deg;
            if (fast && !inTurn) turns++;
            inTurn = fast;
        }
        return turns;
    }

    /// <summary>The faster turns allowed over the street test's five trips (ten corners) at one speed.</summary>
    private const int FastestAllowed = 0;
}

/// <summary>What the ridden-turn tests ask of an order.</summary>
internal static class TripOrderReading
{
    /// <summary>Moving on at the full input: not standing, not creeping round on the spot to face the way.</summary>
    public static bool Underway(this TripOrder order) => order.Move && !order.Creep;
}
