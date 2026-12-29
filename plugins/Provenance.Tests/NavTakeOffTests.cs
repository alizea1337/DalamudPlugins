using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Air;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Maps;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// The forward take-off: a flight from the ground starts with a ramp towards where it flies (12, 8, 5 or 3 yalms across at the
/// measured climb, after the measured distance a moving take-off covers), checked on the flight map and with the game's own ray, the
/// flight searched from its end; sometimes a few yalms ridden on the ground first (never in exact mode); straight up where it is boxed
/// in. The simulated mount takes off along the ramp from its first jump, in both take-off modes, after a refused jump and when it climbs
/// less steeply than expected, never wandering off sideways or doubling back.
/// </summary>
public class NavTakeOffTests
{
    private const float Deg = MathF.PI / 180f;
    private const double Frame = 1 / 30.0;

    /// <summary>
    /// Open ground at height 0, free air from 1.5 up, with boxes standing on it or over it where told (walls, a roof). Walks and flights
    /// are straight; a line of flight is clear where it keeps 1.5 over the ground and crosses no box; the ground is walkable where it
    /// crosses no box standing on it.
    /// </summary>
    private sealed class Field : ITripMaps
    {
        public readonly List<Box3> Boxes = new();
        public int Flights;

        /// <summary>A cliff's edge: no ground north of this (Z); null: ground everywhere.</summary>
        public float? Edge;
        /// <summary>Ground beside the way that ends: no ground where this says so (a ledge's far side); null: none.</summary>
        public Func<Vector3, bool>? Off;
        /// <summary>The flight map's way between two points where it isn't the straight one (null: as below).</summary>
        public Func<Vector3, Vector3, AirPath?>? Route;

        private bool Solid(Vector3 a, Vector3 b) => Boxes.Any(x => x.IntersectsSegment(a, b));
        private bool OnGround(Box3 box) => box.Min.Y <= 0.5f;
        private bool PastEdge(Vector3 p) => Edge is { } edge && p.Z > edge || Off?.Invoke(p) == true;

        public Task<NavAnswer<GroundPath?>> Walk(Vector3 from, Vector3 to, CancellationToken cancel)
            => Task.FromResult(new NavAnswer<GroundPath?>(NavStatus.Ready, new GroundPath(PathEnd.Complete, [from, to], polygons: 2)));
        public Task<NavStatus> FlightReady(CancellationToken cancel) => Task.FromResult(NavStatus.Ready);
        public Vector3? Lift(Vector3 point, AirMode mode) => Free(point);
        public Vector3? AirNear(Vector3 point, AirMode mode, Vector3 from) => Free(point);

        private Vector3? Free(Vector3 point)
        {
            var p = point with { Y = MathF.Max(point.Y, 1.5f) };
            return Boxes.Any(b => b.Holds(p)) ? null : p;
        }

        public AirPath Fly(Vector3 from, Vector3 to, AirMode mode)
        {
            Flights++;
            if (Route?.Invoke(from, to) is { } routed) return routed;
            // Up over the start to 30 first where the straight line isn't clear (as a search round a roof would).
            if (!Solid(from, to)) return AirPaths.Straight(from, to);
            var up = new Vector3(from.X, 30, from.Z);
            return new AirPath(AirEnd.Complete, AirReason.None, [new AirPoint(from, AirMedium.Air), new AirPoint(up, AirMedium.Air), new AirPoint(to, AirMedium.Air)],
                Vector3.Distance(from, up) + Vector3.Distance(up, to), 3);
        }

        public NavAnswer<float?> GroundUnder(Vector3 point, float depth) => new(NavStatus.Ready, point.Y <= depth + 1.5f ? 0f : null);
        public bool? SmallIsland(Vector3 point) => false;
        public bool AirTurnClear(Vector3 from, Vector3 to) => MathF.Min(from.Y, to.Y) >= 1.5f - 1e-3f && !Solid(from, to);
        public bool GroundTurnClear(Vector3 from, Vector3 to)
            => !PastEdge(from) && !PastEdge(to) && !Boxes.Where(OnGround).Any(b => b.IntersectsSegment(from + Vector3.UnitY * 0.1f, to + Vector3.UnitY * 0.1f));

        public WallRoom? WallDistance(Vector3 point, float reach)
        {
            var on = point with { Y = 0 };
            if (PastEdge(on)) return null;
            var room = Edge is { } edge ? MathF.Min(reach, edge - on.Z) : reach;
            // A low box (a kerb) has a top to stand on; a tall one is a wall.
            var standing = Boxes.Where(OnGround).Where(b => b.Holds(on + Vector3.UnitY * 0.1f)).ToList();
            if (standing.Count > 0) return standing.All(b => b.Max.Y <= 1f) ? new WallRoom(on with { Y = standing.Max(b => b.Max.Y) }, 0f) : null;
            return new WallRoom(on, room);
        }

        public void Box(Vector3 low, Vector3 high) => Boxes.Add(new Box3(low, high));
    }

    /// <summary>A real built ground map: a floor at height 0 from 10 yalms behind the start to <paramref name="end"/> ahead (a cliff's edge there).</summary>
    private static GroundMap Floor(float end)
    {
        var scene = new ZoneScene.Builder().Floor(-10, -10, 10, end, 0).Build();
        var settings = GroundSettings.Game with { TileCells = 200, MaxEdgeLength = 0 };
        var ground = new GroundMap(settings);
        var tiles = new GroundTileBuilder(settings);
        foreach (var tile in GroundTileBuilder.TilesToBuild(scene, settings)) ground.Add(tiles.Build(scene, tile));
        return ground;
    }

    /// <summary>The open field's air over a real ground map's ground (the take-off's ground questions asked of the real map).</summary>
    private sealed class OnGround(GroundMap ground) : ITripMaps
    {
        private readonly ITripMaps air = new Field();
        public Task<NavAnswer<GroundPath?>> Walk(Vector3 from, Vector3 to, CancellationToken cancel) => air.Walk(from, to, cancel);
        public Task<NavStatus> FlightReady(CancellationToken cancel) => air.FlightReady(cancel);
        public Vector3? Lift(Vector3 point, AirMode mode) => air.Lift(point, mode);
        public Vector3? AirNear(Vector3 point, AirMode mode, Vector3 from) => air.AirNear(point, mode, from);
        public AirPath Fly(Vector3 from, Vector3 to, AirMode mode) => air.Fly(from, to, mode);
        public NavAnswer<float?> GroundUnder(Vector3 point, float depth) => air.GroundUnder(point, depth);
        public bool? SmallIsland(Vector3 point) => false;
        public bool AirTurnClear(Vector3 from, Vector3 to) => air.AirTurnClear(from, to);
        public bool GroundTurnClear(Vector3 from, Vector3 to) => ground.GroundTurnClear(from, to);
        public bool GroundPathClear(IReadOnlyList<Vector3> points) => ground.GroundPathClear(points);
        public WallRoom? WallDistance(Vector3 point, float reach) => ground.WallDistance(point, reach);
    }

    private static readonly Vector3 Start = Vector3.Zero, Goal = new(0, 0, 200);

    private static TripRequest FromTheGround(bool mounted = true)
        => new(Start, Goal, 1f, MayFly: true, MayMount: true, Mounted: mounted, Flying: false, Diving: false) { ExactLanding = true };

    private static TripPlan Plan(ITripMaps maps, TripRequest r, TripVariation variation, TripTimeModel? times = null)
        => TripPlanner.Plan(maps, r, CancellationToken.None, variation: variation, times: times).GetAwaiter().GetResult();

    private static TripLeg Flight(TripPlan plan)
    {
        Assert.Null(plan.Failure);
        var leg = plan.Legs[0];
        Assert.Equal(LegKind.Fly, leg.Kind);
        return leg;
    }

    [Fact]
    public void ThePlansFirstFlightCornersFormTheRampFromTheMeasuredValues()
    {
        // In the open: the longest ramp, towards the goal, after the take-off's distance (9 yalms until measured) at the climb (30 degrees).
        var field = new Field();
        var flight = Flight(Plan(field, FromTheGround(), TripVariation.ExactMode));
        var ramp = Assert.IsType<TakeOffRamp>(flight.Ramp);
        Assert.Equal(0, ramp.Spot);
        Assert.Equal(12f, ramp.Length);
        Assert.Equal(Start, flight.Points[0]);
        var (lift, end) = (flight.Points[ramp.Lift], flight.Points[ramp.End]);
        Assert.Equal(new Vector3(0, 1.5f, 9), lift);
        Assert.Equal(30f, Heading.Pitch(end - lift) / Deg, 1);
        Assert.Equal(12f, end.Z - lift.Z, 2);
        // The flight goes on from the ramp's end, ahead, and the corners are kept as found.
        Assert.True(flight.Points[ramp.End + 1].Z > end.Z);
        Assert.All(Enumerable.Range(1, ramp.End + 1), i => Assert.Contains(i, flight.Pinned));

        // Measured: a take-off that flies after 6 yalms, a mount that climbs 22 degrees: the ramp follows them.
        var measured = new TripTimeModel { TakeOffYalms = 6f, ClimbDegrees = 22f };
        var other = Flight(Plan(field, FromTheGround(), TripVariation.ExactMode, measured));
        var r2 = other.Ramp!;
        Assert.Equal(6f, other.Points[r2.Lift].Z, 3);
        Assert.Equal(22f, Heading.Pitch(other.Points[r2.End] - other.Points[r2.Lift]) / Deg, 1);
        // They reach the replay.
        var text = TripReplay.TimesText(measured);
        Assert.Contains("takeoff.yalms=6", text);
        Assert.Equal(measured, TripReplay.Read(TripReplay.Arguments(132, FromTheGround(), TripVariation.ExactMode, null, measured).Split(' ')).Times);
        // The store hands them in: a moving take-off's distance and time, under the game's take-off mode.
        var store = new MoveMeasures();
        Assert.Equal(MoveMeasures.ExpectedMovingTakeOffYalms, store.Times(manualTakeOff: false).TakeOffYalms);
        Assert.Equal(store.TakeOff(moving: true, manual: true).Seconds, store.Times(manualTakeOff: true).TakeOffMovingSeconds);
    }

    [Fact]
    public void AShorterRampWhereTheLongestDoesntFitAndStraightUpWhereBoxedIn()
    {
        // A wall 18 yalms ahead: the 12-yalm ramp would reach it (9 + 12), the 8-yalm one doesn't.
        var walled = new Field();
        walled.Box(new Vector3(-10, 0, 18), new Vector3(10, 40, 19));
        Assert.Equal(8f, Flight(Plan(walled, FromTheGround(), TripVariation.ExactMode)).Ramp!.Length);

        // A wall 4 yalms ahead, and a roof over the way ahead from 2 yalms on: no ramp; up over the start as before.
        foreach (var (low, high) in new[] { (new Vector3(-10, 0, 4), new Vector3(10, 40, 5)), (new Vector3(-10, 3, 2), new Vector3(10, 4, 60)) })
        {
            var boxed = new Field();
            boxed.Box(low, high);
            var plan = Plan(boxed, FromTheGround(), TripVariation.ExactMode);
            var flight = Flight(plan);
            Assert.Null(flight.Ramp);
            Assert.Equal(Start, flight.Points[0]);
            Assert.Equal(new Vector3(0, 1.5f, 0), flight.Points[1]);
            // Straight up costs the way its take-off risk; a forward take-off doesn't.
            Assert.Equal(RouteRisk.TakeOffSeconds, plan.Risk.TakeOff);
        }
        Assert.Equal(0f, Plan(new Field(), FromTheGround(), TripVariation.ExactMode).Risk.TakeOff);
    }

    [Fact]
    public void NoRampOffACliffEdgeWhereAManualHopWouldComeDownPastIt()
    {
        // A cliff's edge 3 yalms ahead: the take-off's 9 yalms would carry the mount over it on the hop, and a Manual hop whose follow-up
        // the game refuses comes down where it is. No ramp: up over the start as before. Ground beyond the hop: the ramp as usual.
        var cliff = new Field { Edge = 3f };
        var r = FromTheGround();
        var plan = Plan(cliff, r, TripVariation.ExactMode);
        var flight = Flight(plan);
        Assert.Null(flight.Ramp);
        Assert.Equal(new Vector3(0, 1.5f, 0), flight.Points[1]);
        Assert.NotNull(Flight(Plan(new Field { Edge = 10f }, r, TripVariation.ExactMode)).Ramp);
        // Not one seed rides a ground run towards it either.
        for (var seed = 1; seed <= 30; seed++) Assert.Null(Flight(Plan(cliff, r, new TripVariation(seed))).Ramp);
        // The same on a real built ground map: a floor that ends 3 yalms ahead gives no ramp, one that runs on 12 does.
        foreach (var (end, ramp) in new[] { (3.5f, false), (14f, true) })
        {
            using var ground = Floor(end);
            Assert.Equal(ramp, Flight(Plan(new OnGround(ground), r, TripVariation.ExactMode)).Ramp != null);
        }

        // Manual, the follow-up refused: the mount takes off from where it stands and never goes over the edge.
        var trip = new Trip(r, 3, openAhead: null, exact: true);
        var pilot = new Pilot(r.From, 0f, manual: true) { RefuseFollowUps = 3 };
        trip.Planned(plan, 0);
        for (var i = 0; i < 6 / Frame && !trip.Over && !pilot.Flying; i++) pilot.Step(trip);
        Assert.All(pilot.Frames, f => Assert.True(f.At.Z <= 3f, $"went over the edge to {f.At}"));
    }

    [Fact]
    public void NoRampWhereTheFlightFromItsEndTurnsBackWithinTenYalmsOrItAddsMoreThanAFewYalms()
    {
        var r = FromTheGround();
        var plain = Flight(Plan(new Field(), r, TripVariation.ExactMode));
        var end = plain.Points[plain.Ramp!.End];
        // From the ramp's end the flight map's way goes 2 yalms on, then turns 110 degrees (6 yalms sideways and back) before going on: no
        // ramp, though no single stretch turns back by more than 120 degrees.
        var turning = new Field();
        turning.Route = (from, to) => Vector3.Distance(from, end) < 0.01f
            ? new AirPath(AirEnd.Complete, AirReason.None,
                [new AirPoint(from, AirMedium.Air), new AirPoint(from + new Vector3(0, 0, 2), AirMedium.Air),
                 new AirPoint(from + new Vector3(5.6f, 0, 0), AirMedium.Air), new AirPoint(to, AirMedium.Air)],
                2 + 6 + Vector3.Distance(from + new Vector3(5.6f, 0, 0), to), 4)
            : null;
        Assert.Null(Flight(Plan(turning, r, TripVariation.ExactMode)).Ramp);
        // Turning under 60 degrees within the first ten yalms (and adding under 4 yalms): the ramp.
        var gentle = new Field();
        gentle.Route = (from, to) => Vector3.Distance(from, end) < 0.01f
            ? new AirPath(AirEnd.Complete, AirReason.None,
                [new AirPoint(from, AirMedium.Air), new AirPoint(from + new Vector3(3, 0, 2), AirMedium.Air), new AirPoint(to, AirMedium.Air)],
                MathF.Sqrt(13) + Vector3.Distance(from + new Vector3(3, 0, 2), to), 3)
            : null;
        Assert.NotNull(Flight(Plan(gentle, r, TripVariation.ExactMode)).Ramp);

        // Something in the air ahead above the straight-up line (from 30 yalms on, 7 to 12 up): the ramp's end is high enough that its
        // flight has to go up and over it, 25 yalms more than the straight-up take-off's flight under it. Straight up instead.
        var over = new Field();
        over.Box(new Vector3(-10, 7, 30), new Vector3(10, 12, 40));
        var flight = Flight(Plan(over, r, TripVariation.ExactMode));
        Assert.Null(flight.Ramp);
        Assert.Equal(new Vector3(0, 1.5f, 0), flight.Points[1]);
        Assert.All(flight.Points, p => Assert.True(p.Y < 7f, $"went up over it at {p}"));
    }

    [Fact]
    public void AJumpThatEndsUnderWaterStandsForTheFrameAndComesRoundBeforeItSwimsOn()
    {
        // From the surface of a lake down along a way that leads off behind the mount: under water nothing has changed.
        Vector3[] points = [Start, new(0, -2, 0), new(0, -6, -60)];
        var trip = new Trip(FromTheGround() with { To = points[^1] }, 3, openAhead: null, exact: true);
        trip.Planned(new TripPlan([new TripLeg(LegKind.Fly, points, AirMode.Either)], false, "", null), 0);
        var on = new TripSense(0, Start, 0, Mounted: true, Flying: false, Diving: false, Busy: false);
        Assert.Equal(TripPress.Jump, trip.Tick(on).Press);
        var under = on with { Time = 0.6, Position = points[1], Diving = true };
        Assert.False(trip.Tick(under).Move);
        Assert.Equal(TripPhase.Cruise, trip.Phase);
        Assert.False(trip.Tick(under with { Time = 0.6 + Frame }).Move);
    }

    [Fact]
    public void ASecondJumpRefusedJustBeforeTheHopLandsAddsNoMovementOnTheGround()
    {
        // At five frames a second: refused 0.2 s before the hop is down, and the landing itself falls between two frames.
        var plan = Plan(new Field(), FromTheGround(), TripVariation.ExactMode);
        var trip = new Trip(FromTheGround(), 3, openAhead: null, exact: true);
        trip.Planned(plan, 0);
        var pilot = new Pilot(Start, 0, manual: true, frame: 0.2) { RefuseFollowUps = 2 };
        while (pilot.T < 1.3) pilot.Step(trip);
        Assert.Equal(0, pilot.RefuseFollowUps);
        var landed = pilot.Frames.Where(f => f.T > 0.9).ToList();
        Assert.All(landed, f => Assert.False(f.Order.Move, $"rode on at {f.T:0.0} s"));
    }

    [Fact]
    public void APlanInTheAirNeverBuildsARamp()
    {
        var r = new TripRequest(new Vector3(0, 20, 0), Goal, 1f, MayFly: true, MayMount: true, Mounted: true, Flying: true, Diving: false) { ExactLanding = true };
        Assert.Null(Flight(Plan(new Field(), r, new TripVariation(3))).Ramp);
    }

    [Fact]
    public void TheGroundRunHappensOnlyOnSomeSeedsStaysOnWalkableGroundAndNeverInExactMode()
    {
        // A low kerb across the way 3.5 yalms ahead: nothing rides over it (the air above it is free).
        var field = new Field();
        field.Box(new Vector3(-10, 0, 3.5f), new Vector3(10, 0.8f, 4));
        var runs = 0;
        for (var seed = 1; seed <= 80; seed++)
        {
            var flight = Flight(Plan(field, FromTheGround(), new TripVariation(seed)));
            var ramp = flight.Ramp!;
            Assert.Equal(0f, Flight(Plan(field, FromTheGround(), new TripVariation(seed, Exact: true))).Ramp!.Run);
            if (ramp.Run <= 0)
            {
                Assert.Equal(0, ramp.Spot);
                continue;
            }
            runs++;
            var spot = flight.Points[ramp.Spot];
            Assert.InRange(ramp.Run, ForwardTakeOff.RunLeast - 0.01f, ForwardTakeOff.RunMost + 0.01f);
            Assert.True(spot.Z < 3.5f, $"seed {seed}: rode over the kerb to {spot}");
            Assert.Equal(0f, spot.Y);
            Assert.True(((ITripMaps)field).GroundPathClear([Start, spot]));
            // Along the flight's way, and the ramp starts there.
            Assert.Equal(0f, spot.X, 3);
            Assert.True(flight.Points[ramp.Lift].Z > spot.Z);
        }
        Assert.InRange(runs, 5, 30);
    }

    /// <summary>
    /// The mounted character taking off: on the ground it rides at 12 yalms a second along the heading it is told; a jump starts the
    /// take-off as the game's mode has it (Auto: flying 0.6 s after the jump; Manual: a hop, flying 0.15 s after a second jump in the
    /// air); flying, it moves as <see cref="MountModel"/> has it, climbing no steeper than its cap unless told straight up.
    /// </summary>
    private sealed class Pilot(Vector3 at, float facing, bool manual, double frame = Frame, float flightHeight = 1.5f)
    {
        public double T;
        public Vector3 At = at;
        public float Facing = facing;
        public bool Flying;
        public byte MoveState;
        public float? ClimbCapDegrees;
        /// <summary>The game refuses this many jumps first (the press goes nowhere).</summary>
        public int RefuseJumps;
        public readonly List<(double T, Vector3 At, TripOrder Order, TripPhase Phase)> Frames = new();
        /// <summary>The way it faced on each frame, as the trip saw it.</summary>
        public readonly List<float> Facings = new();
        /// <summary>The game refuses this many airborne follow-up jumps (Manual: the hop lands again on the ground).</summary>
        public int RefuseFollowUps;
        /// <summary>
        /// From the second press taken up until the game says the mount flies: the take-off traces show it reporting the ground meanwhile
        /// (move state 0), and in one start in about sixty no flight comes of it at all (infinite).
        /// </summary>
        public double? GroundReportedFor;
        private double? flyAt, hopFrom;
        private readonly MountModel mount = new();

        public TripSense Sense() => new(T, At, Facing, Mounted: true, Flying, Diving: false, Busy: false, MoveState: Flying ? (byte)0 : MoveState,
            Jumping: MoveState is 1 or 2, ManualTakeOff: manual);

        public void Step(Trip trip)
        {
            var o = trip.Tick(Sense());
            Frames.Add((T, At, o, trip.Phase));
            Facings.Add(Facing);
            if (o.Press == TripPress.Jump && !Flying)
            {
                if (RefuseJumps > 0)
                {
                    RefuseJumps--;
                    trip.TakeOffJumpRefused();
                }
                else if (!manual) flyAt ??= T + 0.6;
                else if (MoveState == 0 && hopFrom == null) hopFrom = T;
                else if (MoveState is 3 or 4 && RefuseFollowUps > 0)
                {
                    RefuseFollowUps--;
                    trip.TakeOffJumpRefused();
                }
                else if (MoveState is 3 or 4 && GroundReportedFor is { } reported) (flyAt, hopFrom, MoveState) = (T + reported, null, 0);
                else if (MoveState is 3 or 4) flyAt ??= T + 0.15;
            }
            if (hopFrom is { } h)
            {
                var since = T - h;
                MoveState = since < 0.06 ? (byte)1 : since < 0.7 ? (byte)3 : since < 0.8 ? (byte)5 : (byte)0;
                if (since >= 0.8) hopFrom = null;
            }
            if (flyAt is { } f && T >= f)
            {
                Flying = true;
                flyAt = null;
                hopFrom = null;
                MoveState = 0;
                At.Y = MathF.Max(At.Y, flightHeight);
            }
            // As the take-off traces show it, on the ground too: the mount goes along the heading it is told at once, while its model comes
            // round behind the order, and only while it is given movement input (told a heading while standing, it stays as it is).
            var pitch = ClimbCapDegrees is { } cap && o.Pitch < 85 * Deg ? MathF.Min(o.Pitch, cap * Deg) : o.Pitch;
            if (Flying) At += mount.Fly(o, pitch, 20f, frame);
            else if (o.Move) At += Heading.Direction(o.Heading) * (12f * (o.Creep ? Trip.CreepInput : 1f) * (float)frame);
            if (o.Move) Facing = MountModel.Turn(Facing, o.Heading, frame);
            T += frame;
        }
    }

    [Theory]
    [InlineData(true, 15, 0.5f)]
    [InlineData(true, 30, 0.5f)]
    [InlineData(true, 60, 0.5f)]
    [InlineData(true, 144, 0.5f)]
    [InlineData(true, 30, 1.5f)]
    [InlineData(false, 30, 1.8f)]
    public void TheOutskirtsVerticalLaunchDoesNotDoubleBackInTheSimulatedFlight(bool manual, int fps, float height)
    {
        // #48. First corners of the zone 1191 replay, relative to the teleport. The recording used automatic take-off.
        Vector3[] points = [Start, new(0, 1.5f, 0), new(3, 2.5f, -3.7f), new(5, 2.5f, -7.5f), new(7.5f, 2.5f, -13.6f),
            new(9.1f, 2.8f, -17.5f), new(10.6f, 4.2f, -21.4f), new(12.1f, 6.1f, -25.4f)];
        var trip = new Trip(FromTheGround() with { To = points[^1] }, 423254516, openAhead: null, exact: false);
        trip.Planned(new TripPlan([new TripLeg(LegKind.Fly, points)], false, "", null), 0);
        var pilot = new Pilot(Start, 2.29f, manual, 1.0 / fps, height);
        var forward = Vector3.Normalize(points[2] with { Y = 0 });
        var furthest = 0f;
        for (var i = 0; i < 6 * fps && !trip.Over; i++)
        {
            pilot.Step(trip);
            var flat = pilot.At with { Y = 0 };
            var progress = Vector3.Dot(flat, forward);
            Assert.True(progress >= furthest - 0.01f, $"Reversed at {pilot.At} after {furthest} yalms");
            if (progress <= 4) Assert.InRange((flat - forward * progress).Length(), 0, 0.5f);
            furthest = Math.Max(furthest, progress);
        }
        if (height < points[1].Y)
        {
            var firstMove = pilot.Frames.First(f => f.Order.Move);
            Assert.True(firstMove.Order.Lift);
            Assert.Equal(height, firstMove.At.Y, 3);
        }
        Assert.Equal(manual ? 2 : 1, pilot.Frames.Count(f => f.Order.Press == TripPress.Jump));
        Assert.True(pilot.Flying);
        Assert.Equal(TripPhase.Done, trip.Phase);
    }

    [Theory]
    [InlineData(true, 180f)]
    [InlineData(false, 180f)]
    [InlineData(true, 90f)]
    [InlineData(true, -137f)]
    public void AFlightFromStandingMovesTowardsItsWayOnTheFirstFrameInTheAir(bool manual, float offDegrees)
    {
        // The hop ends level with the first corner: the way on leads off beside or behind the mount.
        Vector3[] points = [Start, new(0, 1.5f, 0), new(0, 6f, 40), new(0, 6f, 120)];
        var trip = new Trip(FromTheGround() with { To = points[^1] }, 3, openAhead: null, exact: true);
        trip.Planned(new TripPlan([new TripLeg(LegKind.Fly, points)], false, "", null), 0);
        var pilot = new Pilot(Start, offDegrees * Deg, manual);
        for (var i = 0; i < 4 * 30 && !trip.Over; i++) pilot.Step(trip);

        var flown = pilot.Frames.SkipWhile(f => f.Phase != TripPhase.Cruise).ToList();
        Assert.True(flown.Count > 60, $"only {flown.Count} frames flown");
        Assert.True(flown[0].Order.Move, "stood on the first frame in the air");
        Assert.InRange(MathF.Abs(Heading.Wrap(flown[0].Order.Heading - Heading.Of(points[2] - points[1]))), 0, 5 * Deg);
        Assert.All(flown, f => Assert.True(f.Order.Move, $"stood at {f.At}"));
        // Never carried off beside the way or back along it.
        Assert.All(flown, f => Assert.True(MathF.Abs(f.At.X) <= 0.6f && f.At.Z >= -0.1f, $"off the way at {f.At}"));
    }

    /// <summary>Runs a trip from its plan until the mount is past the ramp's end (or <paramref name="seconds"/>).</summary>
    private static (Trip Trip, Pilot Pilot) TakeOff(TripPlan plan, TripRequest r, bool manual, float facing = 0f, Action<Pilot>? set = null, int seed = 3,
        double seconds = 12, bool exact = true)
    {
        var trip = new Trip(r, seed, openAhead: null, exact: exact);
        var pilot = new Pilot(r.From, facing, manual);
        set?.Invoke(pilot);
        trip.Planned(plan, 0);
        var ramp = plan.Legs[0].Ramp!;
        for (var i = 0; i < seconds / Frame && !trip.Over; i++)
        {
            pilot.Step(trip);
            if (pilot.Flying && pilot.At.Z > plan.Legs[0].Points[ramp.End].Z + 20) break;
        }
        return (trip, pilot);
    }

    /// <summary>
    /// The take-off went along the ramp: from the first jump on, never sideways off the ramp's line by more than half a yalm, never back
    /// along it, every order heading along it; on to its end and past.
    /// </summary>
    private static void AlongTheRamp(TripLeg flight, Pilot pilot, string what)
    {
        var ramp = flight.Ramp!;
        var (spot, end) = (flight.Points[ramp.Spot], flight.Points[ramp.End]);
        var d = Vector3.Normalize(new Vector3(end.X - spot.X, 0, end.Z - spot.Z));
        var jump = pilot.Frames.FindIndex(f => f.Order.Press == TripPress.Jump);
        Assert.True(jump >= 0, $"{what}: never jumped");
        Assert.True(pilot.Frames[jump].Order.Move, $"{what}: stood on the first jump");
        var furthest = float.MinValue;
        var reached = false;
        foreach (var f in pilot.Frames.Skip(jump))
        {
            var along = Vector3.Dot(f.At - spot, d);
            var beside = (f.At - spot - d * along) with { Y = 0 };
            Assert.True(beside.Length() <= 0.5f, $"{what}: {beside.Length():0.00} beside the ramp at {f.At}");
            Assert.True(along >= furthest - 0.05f, $"{what}: went back along the ramp at {f.At} (from {furthest:0.00})");
            furthest = MathF.Max(furthest, along);
            if (f.Order.Move && !reached)
                Assert.True(MathF.Abs(Heading.Wrap(f.Order.Heading - Heading.Of(d))) <= 10 * Deg, $"{what}: heading {f.Order.Heading / Deg:0} off the ramp at {f.At}");
            reached |= Vector3.Distance(f.At, end) <= 1.2f || along >= Vector3.Dot(end - spot, d) && f.At.Y >= end.Y - 0.6f;
        }
        Assert.True(reached, $"{what}: never reached the ramp's end {end}, last at {pilot.At}");
        Assert.True(pilot.Flying);
    }

    [Theory]
    [InlineData(false, 0f)]
    [InlineData(true, 0f)]
    [InlineData(false, 120f)]
    [InlineData(true, -150f)]
    public void TheMountTakesOffAlongTheRampInEitherTakeOffMode(bool manual, float facingDegrees)
    {
        var r = FromTheGround();
        var plan = Plan(new Field(), r, TripVariation.ExactMode);
        var (trip, pilot) = TakeOff(plan, r, manual, facingDegrees * Deg);
        Assert.Equal(TripPhase.Cruise, trip.Phase);
        AlongTheRamp(plan.Legs[0], pilot, $"{(manual ? "Manual" : "Auto")}, facing {facingDegrees}");
        // Manual: the second jump in the air, on the hop.
        Assert.Equal(manual ? 2 : 1, pilot.Frames.Count(f => f.Order.Press == TripPress.Jump));
        // The take-off moves forward (what the take-off trace shows): from the first jump, moving along the ramp's heading on every frame of it.
        var jump = pilot.Frames.FindIndex(f => f.Order.Press == TripPress.Jump);
        Assert.All(pilot.Frames.Skip(jump).Where(f => f.Phase == TripPhase.TakeOff && f.Order.Press == TripPress.None).Skip(1), f => Assert.True(f.Order.Move));
        // Facing away, it first crept round (the game turns a mount only while it gets movement input: the input barely pushed, so it
        // moved under a yalm), and set off really facing the ramp within 25 degrees (and the frame's turn the mount is behind its
        // steering: 10 degrees at 300 a second).
        Assert.All(pilot.Frames.Take(jump), f => Assert.True(f.Order.Move && f.Order.Creep, $"stood or rode at {f.At}"));
        Assert.True(Vector3.Distance(pilot.Frames[jump].At, r.From) < 1f, $"crept to {pilot.Frames[jump].At}");
        Assert.Equal(facingDegrees == 0, jump == 0);
        var ramp = plan.Legs[0].Ramp!;
        var along = Heading.Of(plan.Legs[0].Points[ramp.End] - plan.Legs[0].Points[ramp.Spot]);
        Assert.True(MathF.Abs(Heading.Wrap(pilot.Frames[jump].Order.Heading - along)) <= 10 * Deg);
        Assert.True(MathF.Abs(Heading.Wrap(pilot.Facings[jump] - along)) <= 35 * Deg + 1e-3f, $"set off facing {pilot.Facings[jump] / Deg:0}");
        Assert.True(pilot.Frames[jump].T <= 1.5, $"turned for {pilot.Frames[jump].T:0.00} s");
    }

    [Fact]
    public void TheCreepRoundBeforeATakeOffNeverLeadsOntoGroundTheMapDidntShow()
    {
        // The mount faces south of east (150 degrees), the ramp heads north, and the ground ends a little east of it from just south of
        // it northwards (a ledge's corner). Creeping round the short way, through east, would carry it over that ledge as it comes round:
        // it creeps round the long way, through south and west, over the ground the map shows.
        var r = FromTheGround();
        static bool OverTheLedge(Vector3 p) => p.X > 0.2f && p.Z > -0.15f;
        var ledge = new Field { Off = OverTheLedge };
        var plan = Plan(ledge, r, TripVariation.ExactMode);
        Assert.NotNull(Flight(plan).Ramp);
        var (trip, pilot) = TakeOff(plan, r, manual: false, facing: 150 * Deg);
        var jump = pilot.Frames.FindIndex(f => f.Order.Press == TripPress.Jump);
        Assert.True(jump > 0, "never crept round");
        Assert.All(pilot.Frames.Take(jump), f => Assert.False(OverTheLedge(f.At), $"crept over the ledge to {f.At}"));
        Assert.Contains(pilot.Frames.Take(jump), f => f.Order.Creep);
        // The debug log says how far the creep really turned (to tune its input if the game turns nothing at so little).
        Assert.Matches(@"^creep \(take-off: .*\): turned -?\d+ degrees in \d+\.\d\d s over \d+\.\d\d y$", trip.TakeCreepLine());

        // A causeway with ledges on both sides, the mount facing over one: no creep at all (the take-off turns as it sets off, as before
        // the creep).
        var causeway = new Field { Off = p => MathF.Abs(p.X) > 0.05f };
        plan = Plan(causeway, r, TripVariation.ExactMode);
        Assert.NotNull(Flight(plan).Ramp);
        (trip, pilot) = TakeOff(plan, r, manual: false, facing: 120 * Deg);
        Assert.DoesNotContain(pilot.Frames, f => f.Order.Creep);
        Assert.Equal(0, pilot.Frames.FindIndex(f => f.Order.Press == TripPress.Jump));
        Assert.Equal("creep (take-off: no ground shown round the spot, turning as it sets off)", trip.TakeCreepLine());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AfterARefusedFirstJumpTheMountStandsThenTakesOffAlongTheRamp(bool manual)
    {
        var r = FromTheGround();
        var plan = Plan(new Field(), r, TripVariation.ExactMode);
        var (trip, pilot) = TakeOff(plan, r, manual, set: p => p.RefuseJumps = 1);
        Assert.Equal(TripPhase.Cruise, trip.Phase);
        // Not one yalm ridden on the ground between the refused jump and the next.
        var presses = pilot.Frames.Select((f, i) => (f, i)).Where(x => x.f.Order.Press == TripPress.Jump).Select(x => x.i).ToList();
        Assert.True(presses.Count >= 2);
        Assert.True(Vector3.Distance(pilot.Frames[presses[1]].At, Start) < 0.5f, $"rode to {pilot.Frames[presses[1]].At} before the second jump");
        AlongTheRamp(plan.Legs[0], pilot, manual ? "Manual, refused" : "Auto, refused");
        // A refused jump: no take-off, distance or climb sample.
        Assert.DoesNotContain(trip.Samples, s => s.What is >= MoveMeasure.TakeOffStandingAuto and <= MoveMeasure.TakeOffMovingManualYalms or MoveMeasure.Climb);
    }

    [Fact]
    public void AfterTheSecondJumpTheForwardTakeOffKeepsMovingUntilTheGameSaysItFlies()
    {
        var r = FromTheGround();
        var plan = Plan(new Field(), r, TripVariation.ExactMode);
        var (trip, pilot) = TakeOff(plan, r, manual: true, set: p => p.GroundReportedFor = 0.3);
        Assert.Equal(TripPhase.Cruise, trip.Phase);
        var jump = pilot.Frames.FindIndex(f => f.Order.Press == TripPress.Jump);
        Assert.All(pilot.Frames.Skip(jump), f => Assert.True(f.Order.Move, $"stood at {f.At} ({f.T:0.00} s)"));
        AlongTheRamp(plan.Legs[0], pilot, "ground reported after the second jump");
    }

    [Fact]
    public void AfterASecondJumpThatNeverFliesTheForwardTakeOffStopsMovingWithinHalfASecond()
    {
        var r = FromTheGround();
        var plan = Plan(new Field(), r, TripVariation.ExactMode);
        var (_, pilot) = TakeOff(plan, r, manual: true, set: p => p.GroundReportedFor = double.PositiveInfinity, seconds: 2.5);
        var second = pilot.Frames.FindLastIndex(f => f.Order.Press == TripPress.Jump);
        Assert.Equal(2, pilot.Frames.Count(f => f.Order.Press == TripPress.Jump));
        var since = pilot.Frames[second].T;
        Assert.All(pilot.Frames.Skip(second).Where(f => f.T < since + 0.45), f => Assert.True(f.Order.Move));
        Assert.All(pilot.Frames.Skip(second).Where(f => f.T > since + 0.5), f => Assert.False(f.Order.Move));
        var ramp = plan.Legs[0].Ramp!;
        Assert.True(pilot.At.Z <= plan.Legs[0].Points[ramp.End].Z + 0.5f, $"ran past the ramp's end to {pilot.At}");
    }

    [Fact]
    public void ASecondJumpTheGameRefusesAddsNoMovementAfterTheHopHasLanded()
    {
        var r = FromTheGround();
        var plan = Plan(new Field(), r, TripVariation.ExactMode);
        var (_, pilot) = TakeOff(plan, r, manual: true, set: p => p.RefuseFollowUps = 2, seconds: 2);
        var last = pilot.Frames.FindLastIndex(f => f.Order.Press == TripPress.Jump);
        // The hop (0.8 s from its press) is over: on the ground again, it stands until the next try.
        Assert.All(pilot.Frames.Skip(last).Where(f => f.T > 0.9), f => Assert.False(f.Order.Move, $"rode on at {f.At}"));
    }

    [Fact]
    public void AMountThatClimbsLessSteeplyThanTheRampStillReachesItsEndAndTellsItsClimb()
    {
        // The ramp climbs at 30 degrees; this mount manages 18. It comes in under the ramp's end and climbs straight up to it.
        var r = FromTheGround();
        var plan = Plan(new Field(), r, TripVariation.ExactMode);
        var (trip, pilot) = TakeOff(plan, r, manual: false, set: p => p.ClimbCapDegrees = 18);
        AlongTheRamp(plan.Legs[0], pilot, "capped at 18 degrees");
        Assert.InRange(trip.Samples.Single(s => s.What == MoveMeasure.Climb).Value, 16f, 19.5f);
        // A good take-off: its time and its distance across the ground as a moving one.
        Assert.Single(trip.Samples, s => s.What == MoveMeasure.TakeOffMovingAuto);
        Assert.InRange(trip.Samples.Single(s => s.What == MoveMeasure.TakeOffMovingAutoYalms).Value, 6.5f, 8f);

        // A mount that climbs as told says nothing about its climb.
        var (free, _) = TakeOff(plan, r, manual: false);
        Assert.DoesNotContain(free.Samples, s => s.What == MoveMeasure.Climb);
        Assert.Contains(free.Samples, s => s.What == MoveMeasure.TakeOffMovingAutoYalms);
    }

    [Theory]
    [InlineData(true)] // a flat climber comes in under the ramp's end and climbs straight up to it
    [InlineData(false)] // one that climbs as told flies through it
    public void AWayThatTurnsBackAtTheRampsEndIsFlownOnWithoutAHoverAfterTheClimb(bool flatClimber)
    {
        var r = FromTheGround();
        var plan = Plan(new Field(), r, TripVariation.ExactMode);
        var end = plan.Legs[0].Points[plan.Legs[0].Ramp!.End];
        var on = end + new Vector3(60, 3, -20);
        plan = plan with { Legs = [plan.Legs[0] with { Points = [.. plan.Legs[0].Points.Take(plan.Legs[0].Ramp!.End + 1), on] }] };
        var trip = new Trip(r with { To = on }, 3, openAhead: null, exact: true);
        trip.Planned(plan, 0);
        var pilot = new Pilot(Start, 0, manual: false) { ClimbCapDegrees = flatClimber ? 18 : null };
        for (var i = 0; i < 12 * 30 && !trip.Over && pilot.At.X < 30; i++) pilot.Step(trip);

        Assert.True(pilot.At.X >= 30, $"did not fly on, last at {pilot.At}");
        var lifted = pilot.Frames.FindLastIndex(f => f.Order.Lift);
        Assert.Equal(flatClimber, lifted >= 0);
        if (flatClimber) Assert.All(pilot.Frames.Skip(lifted), f => Assert.True(f.Order.Move, $"hovered at {f.At}"));
    }

    [Fact]
    public void WithAGroundRunTheCharacterRidesItThenTakesOffMoving()
    {
        var field = new Field();
        var r = FromTheGround();
        var seed = Enumerable.Range(1, 200).First(s => Flight(Plan(field, r, new TripVariation(s))).Ramp!.Run > 3);
        var plan = Plan(field, r, new TripVariation(seed));
        var flight = Flight(plan);
        var spot = flight.Points[flight.Ramp!.Spot];
        var (trip, pilot) = TakeOff(plan, r, manual: false, seed: seed, exact: false);
        Assert.Equal(TripPhase.Cruise, trip.Phase);
        // Ridden on the ground to the take-off spot (no jump before it), then the jump while moving.
        var jump = pilot.Frames.FindIndex(f => f.Order.Press == TripPress.Jump);
        Assert.InRange(pilot.Frames[jump].At.Z, spot.Z - 0.6f, spot.Z + 0.6f);
        Assert.All(pilot.Frames.Take(jump), f => Assert.True(f.Order.Move && MathF.Abs(f.At.X) < 0.3f));
        AlongTheRamp(flight, pilot, "after a ground run");
        Assert.Contains(trip.Samples, s => s.What == MoveMeasure.TakeOffMovingAutoYalms);
    }

    [Fact]
    public void WhereTheGamesRayFindsTheRampBlockedTheFlightGoesStraightUpToItsEnd()
    {
        var r = FromTheGround();
        var plan = Plan(new Field(), r, TripVariation.ExactMode);
        var ramp = plan.Legs[0].Ramp!;
        var end = plan.Legs[0].Points[ramp.End];
        // Clear: as planned.
        Assert.Same(plan, plan.CheckFlightStart(Start, (_, _) => false));
        // The ray hits something on the ramp (a railing the flight map doesn't know): up over the start, then on to the ramp's end.
        var up = plan.CheckFlightStart(Start, (a, b) => b == plan.Legs[0].Points[ramp.Lift]);
        Assert.Null(up.Failure);
        var flight = up.Legs[0];
        Assert.Null(flight.Ramp);
        Assert.Equal(new[] { Start, new Vector3(0, 1.5f, 0), end }, flight.Points.Take(3));
        Assert.Equal(plan.Legs[0].Points.Skip(ramp.End).ToArray(), flight.Points.Skip(2).ToArray());
        Assert.Contains(1, flight.Pinned);
        Assert.Contains(2, flight.Pinned);
        // Moved off where the take-off was planned from (2 yalms aside, 1 back): from where it is now to the lift-off and the ramp's end,
        // checked by the ray from there, never back to the free point over where it stood.
        var moved = new Vector3(2, 0, -1);
        var lift = plan.Legs[0].Points[ramp.Lift];
        var rays = new List<(Vector3, Vector3)>();
        var on = plan.CheckFlightStart(moved, (a, b) => { rays.Add((a, b)); return false; }).Legs[0];
        Assert.Equal(new[] { moved, lift, end }, on.Points.Take(3));
        Assert.Equal(plan.Legs[0].Points.Skip(ramp.End + 1).ToArray(), on.Points.Skip(3).ToArray());
        Assert.Equal(2, on.Ramp!.End);
        Assert.Contains((moved, lift), rays);
        Assert.DoesNotContain(on.Points, p => Vector3.Distance(p, new Vector3(0, 1.5f, 0)) < 0.01f);
        // The ray from here to the lift-off blocked: straight on to the ramp's end.
        var direct = plan.CheckFlightStart(moved, (a, b) => b == lift).Legs[0];
        Assert.Null(direct.Ramp);
        Assert.Equal(new[] { moved, end }, direct.Points.Take(2));
        Assert.Contains(1, direct.Pinned);
        // Both blocked from here: no flight.
        Assert.NotNull(plan.CheckFlightStart(moved, (_, _) => true).Failure);
        // Both blocked: no flight from here (the navigator then asks for a way on the ground).
        Assert.NotNull(plan.CheckFlightStart(Start, (_, _) => true).Failure);
    }

    [Theory]
    [InlineData(0.05)]
    [InlineData(0.2)]
    [InlineData(0.4)]
    public void ANewWayTakenOverWhileTheMountIsStillComingRoundDoesNotStopIt(double after)
    {
        // Set off from standing facing away: the mount moves along its way while its model still comes round. A new way, nearly the same.
        Vector3[] points = [Start, new(0, 1.5f, 0), new(0, 6f, 40), new(0, 6f, 120)];
        var trip = new Trip(FromTheGround() with { To = points[^1] }, 3, openAhead: null, exact: true);
        trip.Planned(new TripPlan([new TripLeg(LegKind.Fly, points)], false, "", null), 0);
        var pilot = new Pilot(Start, 180 * Deg, manual: true);
        while (trip.Phase != TripPhase.Cruise) pilot.Step(trip);
        for (var from = pilot.T; pilot.T < from + after;) pilot.Step(trip);
        var goal = points[^1] + 2 * Vector3.UnitX;
        Assert.True(trip.Retarget(goal, 1.5f));
        trip.Planned(new TripPlan([new TripLeg(LegKind.Fly, [pilot.At, new(0, 6f, 40), goal])], false, "", null), pilot.T);

        var before = pilot.Frames.Count;
        for (var i = 0; i < 2 * 30; i++) pilot.Step(trip);
        Assert.All(pilot.Frames.Skip(before), f => Assert.True(f.Order.Move, $"stood at {f.At}"));
    }

    [Fact]
    public void AMountUnderWayWithItsModelStillComingRoundIsTurnedBeforeItFliesBack()
    {
        // The model still faces back while the mount already moves along its way: a new way back is no way straight on.
        Vector3[] points = [Start, new(0, 1.5f, 0), new(0, 6f, 40), new(0, 6f, 120)];
        var trip = new Trip(FromTheGround() with { To = points[^1] }, 3, openAhead: null, exact: true);
        trip.Planned(new TripPlan([new TripLeg(LegKind.Fly, points)], false, "", null), 0);
        var pilot = new Pilot(Start, 180 * Deg, manual: true);
        while (trip.Phase != TripPhase.Cruise) pilot.Step(trip);
        pilot.Step(trip);
        Assert.True(pilot.Frames[^1].Order.Move);
        var back = new Vector3(0, 6f, -120);
        Assert.True(trip.Retarget(back, 1.5f));
        trip.Planned(new TripPlan([new TripLeg(LegKind.Fly, [pilot.At, back])], false, "", null), pilot.T);

        pilot.Step(trip);
        Assert.False(pilot.Frames[^1].Order.Move);
    }
}
