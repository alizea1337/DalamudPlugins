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

        private bool Solid(Vector3 a, Vector3 b) => Boxes.Any(x => x.IntersectsSegment(a, b));
        private bool OnGround(Box3 box) => box.Min.Y <= 0.5f;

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
            // Up over the start to 30 first where the straight line isn't clear (as a search round a roof would).
            if (!Solid(from, to)) return AirPaths.Straight(from, to);
            var up = new Vector3(from.X, 30, from.Z);
            return new AirPath(AirEnd.Complete, AirReason.None, [new AirPoint(from, AirMedium.Air), new AirPoint(up, AirMedium.Air), new AirPoint(to, AirMedium.Air)],
                Vector3.Distance(from, up) + Vector3.Distance(up, to), 3);
        }

        public NavAnswer<float?> GroundUnder(Vector3 point, float depth) => new(NavStatus.Ready, point.Y <= depth + 1.5f ? 0f : null);
        public bool? SmallIsland(Vector3 point) => false;
        public bool AirTurnClear(Vector3 from, Vector3 to) => MathF.Min(from.Y, to.Y) >= 1.5f - 1e-3f && !Solid(from, to);
        public bool GroundTurnClear(Vector3 from, Vector3 to) => !Boxes.Where(OnGround).Any(b => b.IntersectsSegment(from + Vector3.UnitY * 0.1f, to + Vector3.UnitY * 0.1f));

        public WallRoom? WallDistance(Vector3 point, float reach)
        {
            var on = point with { Y = 0 };
            return Boxes.Where(OnGround).Any(b => b.Holds(on + Vector3.UnitY * 0.1f)) ? null : new WallRoom(on, reach);
        }

        public void Box(Vector3 low, Vector3 high) => Boxes.Add(new Box3(low, high));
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
    /// air); flying, it moves at 20 yalms a second along heading and pitch, climbing no steeper than its cap unless told straight up.
    /// </summary>
    private sealed class Pilot(Vector3 at, float facing, bool manual)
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
        private double? flyAt, hopFrom;

        public TripSense Sense() => new(T, At, Facing, Mounted: true, Flying, Diving: false, Busy: false, MoveState: Flying ? (byte)0 : MoveState,
            Jumping: MoveState is 1 or 2, ManualTakeOff: manual);

        public void Step(Trip trip)
        {
            var o = trip.Tick(Sense());
            Frames.Add((T, At, o, trip.Phase));
            if (o.Press == TripPress.Jump && !Flying)
            {
                if (RefuseJumps > 0)
                {
                    RefuseJumps--;
                    trip.TakeOffJumpRefused();
                }
                else if (!manual) flyAt ??= T + 0.6;
                else if (MoveState == 0 && hopFrom == null) hopFrom = T;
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
                At.Y = MathF.Max(At.Y, 1.5f);
            }
            if (o.Move)
            {
                var dir = Heading.Direction(o.Heading);
                if (Flying)
                {
                    var pitch = ClimbCapDegrees is { } cap && o.Pitch < 85 * Deg ? MathF.Min(o.Pitch, cap * Deg) : o.Pitch;
                    At += new Vector3(dir.X * MathF.Cos(pitch), MathF.Sin(pitch), dir.Z * MathF.Cos(pitch)) * (20f * (float)Frame);
                }
                else At += dir * (12f * (float)Frame);
                Facing = o.Heading;
            }
            T += Frame;
        }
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
        // The take-off moves forward (what the take-off trace shows): moving along the ramp's heading on every frame of it.
        Assert.All(pilot.Frames.Where(f => f.Phase == TripPhase.TakeOff && f.Order.Press == TripPress.None).Skip(1), f => Assert.True(f.Order.Move));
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
        // Moved off where the take-off was planned from: straight up too.
        Assert.Null(plan.CheckFlightStart(new Vector3(2, 0, -1), (_, _) => false).Legs[0].Ramp);
        // Both blocked: no flight from here (the navigator then asks for a way on the ground).
        Assert.NotNull(plan.CheckFlightStart(Start, (_, _) => true).Failure);
    }
}
