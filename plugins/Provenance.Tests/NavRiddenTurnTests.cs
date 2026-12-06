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

    private static TripPlan Plan(ITripMaps maps, TripRequest r, float speed = 12f)
        => TripPlanner.Plan(maps, r, CancellationToken.None, times: new TripTimeModel { RideSpeed = speed }).GetAwaiter().GetResult();

    /// <summary>The mounted character as the trip moves it, at its speed; one frame may be long (a hitch).</summary>
    private sealed class Rider(Vector3 at, float facing, float speed)
    {
        public double T;
        public Vector3 At = at;
        public float Facing = facing;
        public readonly List<(Vector3 At, TripOrder Order, TripPhase Phase, int Leg, double Dt)> Frames = new();

        public void Step(Trip trip, double dt)
        {
            var o = trip.Tick(new TripSense(T, At, Facing, Mounted: true, Flying: false, Diving: false, Busy: false));
            Frames.Add((At, o, trip.Phase, trip.Leg, dt));
            if (o.Move)
            {
                At += Heading.Direction(o.Heading) * (speed * (float)dt);
                Facing = o.Heading;
            }
            T += dt;
        }
    }

    /// <summary>Rides a trip to its end (or to <paramref name="until"/>); <paramref name="hitchAfter"/> turning frames, one frame of 0.1 s.</summary>
    private static Rider Ride(Trip trip, TripPlan plan, TripRequest r, float speed, int framesPerSecond, int hitchAfter = -1, Func<Trip, bool>? until = null)
    {
        var points = plan.Legs[0].Points;
        var rider = new Rider(r.From, Heading.Of(points[1] - points[0]), speed);
        trip.Planned(plan, 0);
        var turning = 0;
        var hitched = false;
        for (var i = 0; i < 90 * framesPerSecond && !trip.Over && !(until?.Invoke(trip) ?? false); i++)
        {
            var dt = 1.0 / framesPerSecond;
            if (hitchAfter >= 0 && !hitched && rider.Frames.Count > 0 && rider.Frames[^1].Order.Move
                && MathF.Abs(Heading.Wrap(rider.Frames[^1].Order.Heading - rider.Facing)) < 1e-6f
                && rider.Frames.Count > 1 && MathF.Abs(Heading.Wrap(rider.Frames[^1].Order.Heading - rider.Frames[^2].Order.Heading)) > 1 * Deg
                && ++turning > hitchAfter)
            {
                dt = 0.1;
                hitched = true;
            }
            rider.Step(trip, dt);
        }
        return rider;
    }

    /// <summary>The lines the planner checked on a leg: its chords, and at each ridden corner with room every tried cut's curve.</summary>
    private static List<IReadOnlyList<Vector3>> Checked(TripLeg leg)
    {
        var lines = new List<IReadOnlyList<Vector3>> { leg.Points };
        foreach (var (corner, room) in leg.TurnRoom)
            foreach (var cut in RiddenTurn.Tries.Where(t => t <= room - RiddenTurn.SafeCut + 1e-3f))
                lines.Add(RiddenTurn.Curve(leg.Points[corner - 1], leg.Points[corner], leg.Points[corner + 1], cut));
        return lines;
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
            Assert.Contains(frames, f => !f.Order.Move && Vector3.Distance(f.At, corner) < 1.2f);
            var last = frames[^1];
            Assert.True(MathF.Abs(Heading.Wrap(last.Order.Heading - MathF.PI / 2)) < 2 * Deg, $"facing {last.Order.Heading / Deg:0.0} at the ledge");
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
                if (f.Phase == TripPhase.Walk && moving && !f.Order.Move) stops.Add(f.At);
                moving = f.Phase == TripPhase.Walk && f.Order.Move;
                if (i > 0) Assert.False(maps.Crates[0].IntersectsSegment(rider.Frames[i - 1].At, f.At), $"through the post at {f.At}");
            }
            var stop = Assert.Single(stops, p => p.Z > 1.5f);
            Assert.True(Vector3.Distance(stop, maps.Way[2]) < 1.2f, $"stood at {stop} (exact {exact})");
            Assert.True(Worst(rider, Checked(leg)) <= 0.5f);
        }
    }

    /// <summary>
    /// The bends a ridden walk meets (a corner beside a crate the arc can't pass, two plain corners on legs of 8 and 6 yalms) at 20,
    /// 30 and 60 frames a second, at 12 and 16 yalms a second, with and without one long frame (0.1 s) in the middle of a turn: the
    /// ride never leaves the map's half-yalm margin of the lines the planner checked.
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
                    Assert.True(worst <= 0.5f, $"{framesPerSecond} fps at {speed} y/s (hitch {hitch}, exact {exact}): {worst:0.00} outside the checked lines");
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
        var stood = rider.Frames.Any(f => f.Phase == TripPhase.Walk && !f.Order.Move && Vector3.Distance(f.At, points[^1]) > 1.5f);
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
                if (f.Phase == TripPhase.Walk && moving && Vector3.Distance(f.At, maps.Way[^1]) > 1.5f) Assert.True(f.Order.Move, $"stopped at {f.At} (exact {exact})");
                moving = f.Phase == TripPhase.Walk && f.Order.Move;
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
}
