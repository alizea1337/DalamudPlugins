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
/// A flight keeps the height of the line the flight map found, whatever the trip's seed: nothing is added by chance. Its arcs and bows
/// stay in free air, and the mount flies them without stopping.
/// </summary>
public class NavFlightHeightTests
{
    /// <summary>Open sky: the flight as given, plenty of room above every line, every line clear unless told.</summary>
    private sealed class Sky : ITripMaps
    {
        public Func<Vector3, Vector3, AirPath> FlyAnswer = AirPaths.Straight;
        public Func<Vector3, Vector3, bool> ClearAir = (_, _) => true;
        public Func<Vector3, float?> Floor = _ => null;
        /// <summary>The free point nearest a point: no lower than 30 yalms unless told.</summary>
        public Func<Vector3, Vector3> Snap = p => p.Y < 30 ? p with { Y = 30 } : p;

        public Task<NavAnswer<GroundPath?>> Walk(Vector3 from, Vector3 to, CancellationToken cancel)
            => Task.FromResult(new NavAnswer<GroundPath?>(NavStatus.Ready, new GroundPath(PathEnd.Complete, [from, to], polygons: 2)));
        public Task<NavStatus> FlightReady(CancellationToken cancel) => Task.FromResult(NavStatus.Ready);
        public Vector3? Lift(Vector3 point, AirMode mode) => Snap(point);
        public Vector3? AirNear(Vector3 point, AirMode mode, Vector3 from) => Snap(point);
        public AirPath Fly(Vector3 from, Vector3 to, AirMode mode) => FlyAnswer(from, to);
        public NavAnswer<float?> GroundUnder(Vector3 point, float depth) => new(NavStatus.Ready, Floor(point));
        public bool? SmallIsland(Vector3 point) => false;
        public bool AirTurnClear(Vector3 from, Vector3 to) => ClearAir(from, to);
        public float? FreeHeight(Vector3 from, Vector3 to) => 60f;
    }

    private static Sky Flying(params Vector3[] way)
        => new() { FlyAnswer = (_, _) => new AirPath(AirEnd.Complete, AirReason.None, way.Select(p => new AirPoint(p, AirMedium.Air)).ToArray(), 0, way.Length) };

    private static TripPlan Plan(ITripMaps maps, TripRequest r, TripVariation variation, TripTimeModel? times = null)
        => TripPlanner.Plan(maps, r, CancellationToken.None, variation: variation, times: times).GetAwaiter().GetResult();

    private static TripRequest InTheAir(Vector3 from, Vector3 to) => new(from, to, 2f, MayFly: true, MayMount: true, Mounted: true, Flying: true, Diving: false);

    /// <summary>A level flight at 30 yalms, 480 long: its two first corners, then bends of 45 degrees between long stretches.</summary>
    private static readonly Vector3[] Level =
        [new(0, 30, 0), new(0, 30, 20), new(0, 30, 120), new(80, 30, 200), new(80, 30, 400), new(0, 30, 480)];

    private static IReadOnlyList<Vector3> Flight(TripPlan plan)
    {
        Assert.Null(plan.Failure);
        var leg = Assert.Single(plan.Legs);
        Assert.Equal(LegKind.Fly, leg.Kind);
        return leg.Points;
    }

    private static float Length(IReadOnlyList<Vector3> way)
    {
        var sum = 0f;
        for (var i = 1; i < way.Count; i++) sum += Vector3.Distance(way[i - 1], way[i]);
        return sum;
    }

    [Fact]
    public void ALongFlightKeepsTheHeightOfItsLineWhateverTheSeed()
    {
        for (var seed = 1; seed <= 20; seed++)
            Assert.All(Flight(Plan(Flying(Level), InTheAir(Level[0], Level[^1]), new TripVariation(seed))), p => Assert.Equal(30f, p.Y, 3));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void InRandomWorldsEveryShapedFlightIsInFreeAirAndEndsWhereItDid(int seed)
    {
        var random = new Random(seed);
        var world = new ZoneScene.Builder().Floor(0, 0, 400, 400, 0);
        for (var i = 0; i < 50; i++)
        {
            float x = random.Next(0, 390), z = random.Next(0, 390), y = random.Next(0, 3) == 0 ? random.Next(8, 30) : 0;
            float w = random.Next(2, 30), d = random.Next(2, 30), h = random.Next(2, 30);
            world.Block(new Vector3(x, y, z), new Vector3(x + w, y + h, z + d));
        }
        var scene = world.Build();
        var air = AirMapBuilder.Build(scene);
        var proof = new AirProof(scene);
        var shaped = 0;
        for (var i = 0; i < 25; i++)
        {
            if (Zigzag(air, random) is not { } way) continue;
            var maps = new Sky
            {
                FlyAnswer = (_, _) => new AirPath(AirEnd.Complete, AirReason.None, way.Select(p => new AirPoint(p, AirMedium.Air)).ToArray(), 0, way.Count),
                ClearAir = air.Clear,
                Snap = p => p,
            };
            var r = InTheAir(way[0], way[^1]);
            var plan = Plan(maps, r, new TripVariation(seed * 100 + i));
            var points = Flight(plan);
            var exact = Flight(Plan(maps, r, TripVariation.ExactMode));
            for (var p = 1; p < points.Count; p++)
                Assert.True(air.Clear(points[p - 1], points[p]) || exact.Contains(points[p - 1]) && exact.Contains(points[p]),
                    $"seed {seed}: {points[p - 1]} -> {points[p]} leaves the free air");
            var check = proof.Check(points.Skip(1).ToList());
            Assert.Equal(0, check.Crossings);
            Assert.Equal(0, check.UnderGround);
            Assert.Equal(way[^1], points[^1]);
            Assert.Equal(way[1], points[2]);
            if (points.Count > way.Count) shaped++;
        }
        Assert.True(shaped > 0, $"seed {seed}: no flight was shaped");
    }

    /// <summary>A zigzag of six free points 40 to 100 yalms apart, each leg in free air; null when none is found quickly.</summary>
    private static List<Vector3>? Zigzag(AirMap air, Random random)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var start = new Vector3(random.NextSingle() * 400, 10 + random.NextSingle() * 30, random.NextSingle() * 400);
            if (!air.Snap(start, AirMode.Fly, out start)) continue;
            var way = new List<Vector3> { start };
            var heading = random.NextSingle() * MathF.Tau;
            for (var tries = 0; way.Count < 6 && tries < 60; tries++)
            {
                var turn = (random.NextSingle() * 2 - 1) * 100 * MathF.PI / 180;
                var length = 40 + random.NextSingle() * 60;
                var next = way[^1] + new Vector3(MathF.Sin(heading + turn) * length, (random.NextSingle() * 2 - 1) * 6, MathF.Cos(heading + turn) * length);
                if (!air.Snap(next, AirMode.Fly, out var free) || Vector3.Distance(free, way[^1]) < 40 || !air.Clear(way[^1], free)) continue;
                heading = MathF.Atan2(free.X - way[^1].X, free.Z - way[^1].Z);
                way.Add(free);
            }
            if (way.Count == 6) return way;
        }
        return null;
    }

    /// <summary>The mount as the trip flies it: along the heading and pitch at 20 yalms a second, every frame.</summary>
    private sealed class Rider(Vector3 at, float facing)
    {
        public double T;
        public Vector3 At = at;
        public float Facing = facing;
        public readonly List<(Vector3 At, TripOrder Order, TripPhase Phase)> Frames = new();

        public void Step(Trip trip, double dt)
        {
            var o = trip.Tick(new TripSense(T, At, Facing, Mounted: true, Flying: true, Diving: false, Busy: false));
            Frames.Add((At, o, trip.Phase));
            if (o.Move)
            {
                var dir = Heading.Direction(o.Heading);
                At += new Vector3(dir.X * MathF.Cos(o.Pitch), MathF.Sin(o.Pitch), dir.Z * MathF.Cos(o.Pitch)) * (20f * (float)dt);
                Facing = o.Heading;
            }
            T += dt;
        }
    }

    private static (float Beside, float Along) Nearest(IReadOnlyList<Vector3> way, Vector3 p)
    {
        var best = (Beside: float.MaxValue, Along: 0f);
        var start = 0f;
        for (var i = 1; i < way.Count; i++)
        {
            var ab = way[i] - way[i - 1];
            var length = ab.Length();
            var t = length < 1e-5f ? 0 : Math.Clamp(Vector3.Dot(p - way[i - 1], ab) / (length * length), 0f, 1f);
            var beside = Vector3.Distance(p, way[i - 1] + ab * t);
            if (beside < best.Beside - 1e-4f) best = (beside, start + t * length);
            start += length;
        }
        return best;
    }

    [Theory]
    [InlineData(30)]
    [InlineData(60)]
    public void TheMountFliesABowedArcedFlightWithoutStoppingOrDoublingBack(int framesPerSecond)
    {
        // Bends of 45 and 90 degrees between long stretches: arcs at the bends, bows on the stretches.
        Vector3[] zigzag = [new(0, 30, 0), new(0, 30, 20), new(0, 30, 140), new(90, 30, 230), new(90, 30, 400), new(-60, 30, 400), new(-60, 30, 560)];
        var maps = Flying(zigzag);
        var r = InTheAir(zigzag[0], zigzag[^1]);
        foreach (var seed in new[] { 2, 7, 11 })
        {
            var plan = Plan(maps, r, new TripVariation(seed));
            var way = Flight(plan);
            Assert.True(way.Count > zigzag.Length + 10, "no arcs or bows were made");
            var trip = new Trip(r, seed, openAhead: null);
            var rider = new Rider(r.From, Heading.Of(way[2] - way[0]));
            trip.Planned(plan, 0);
            var dt = 1.0 / framesPerSecond;
            for (var i = 0; i < 120 * framesPerSecond && !trip.Over; i++) rider.Step(trip, dt);
            Assert.Equal(TripPhase.Done, trip.Phase);
            var gone = 0f;
            var cruising = false;
            foreach (var (at, order, phase) in rider.Frames)
            {
                var (beside, along) = Nearest(way, at);
                Assert.True(beside <= 1.2f, $"{framesPerSecond} fps, seed {seed}: {beside:0.00} yalms off the way at {at}");
                Assert.True(along >= gone - 0.05f, $"{framesPerSecond} fps, seed {seed}: went back from {gone:0.00} to {along:0.00} at {at}");
                gone = MathF.Max(gone, along);
                if (phase == TripPhase.Cruise && cruising && along < Length(way) - 3f) Assert.True(order.Move, $"seed {seed}: stopped at {at}");
                cruising = phase == TripPhase.Cruise;
            }
            Assert.True(gone > Length(way) - 3f, $"only {gone:0.0} of {Length(way):0.0} yalms flown");
        }
    }
}
