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
/// Corners taken as arcs that fit the speed: tighter on foot, wider on a mount and in flight; each arc checked against the
/// map; the corners that must stay exact left alone; and the trip's own steering following the arcs at real speeds and
/// frame times without leaving them, swinging wide or doubling back.
/// </summary>
public class NavCornerArcTests
{
    private const float Deg = MathF.PI / 180f;

    /// <summary>
    /// Maps that answer with given ways: the walk's corners, the flight's corners (in the air, ending there), everything
    /// clear unless told otherwise.
    /// </summary>
    private sealed class GivenMaps : ITripMaps
    {
        public Func<Vector3, Vector3, GroundPath> WalkAnswer = (a, b) => new GroundPath(PathEnd.Complete, [a, b], polygons: 2);
        public Func<Vector3, Vector3, AirPath> FlyAnswer = (a, b) => AirPaths.Straight(a, b);
        public Func<Vector3, Vector3, bool> ClearGround = (_, _) => true;
        public Func<Vector3, Vector3, bool> ClearAir = (_, _) => true;
        public Func<Vector3, float?> Floor = _ => null;
        public Func<Vector3, Vector3?> Snap = p => p;

        public Task<NavAnswer<GroundPath?>> Walk(Vector3 from, Vector3 to, CancellationToken cancel)
            => Task.FromResult(new NavAnswer<GroundPath?>(NavStatus.Ready, WalkAnswer(from, to)));
        public Task<NavStatus> FlightReady(CancellationToken cancel) => Task.FromResult(NavStatus.Ready);
        public Vector3? Lift(Vector3 point, AirMode mode) => Snap(point);
        public Vector3? AirNear(Vector3 point, AirMode mode, Vector3 from) => Snap(point);
        public AirPath Fly(Vector3 from, Vector3 to, AirMode mode) => FlyAnswer(from, to);
        public NavAnswer<float?> GroundUnder(Vector3 point, float depth) => new(NavStatus.Ready, Floor(point));
        public bool? SmallIsland(Vector3 point) => false;
        public bool GroundTurnClear(Vector3 from, Vector3 to) => ClearGround(from, to);
        public bool AirTurnClear(Vector3 from, Vector3 to) => ClearAir(from, to);
        // A flat floor: a line is on it where every piece is clear.
        public IReadOnlyList<Vector3>? GroundCurve(IReadOnlyList<Vector3> points, float clearance)
            => points.Count >= 2 && points.Zip(points.Skip(1)).All(c => ClearGround(c.First, c.Second)) ? points : null;
    }

    private static TripPlan Plan(ITripMaps maps, TripRequest r, TripTimeModel? times = null, TripVariation? variation = null)
        => TripPlanner.Plan(maps, r, CancellationToken.None, variation: variation, times: times).GetAwaiter().GetResult();

    /// <summary>On foot (no mount allowed), riding (on the mount already) or flying (in the air on it).</summary>
    public enum Moving { Running, Riding, Flying }

    /// <summary>The speeds the simulated character moves at: running, riding and flying, as the owner's logs measured them.</summary>
    private static float Speed(Moving how) => how switch { Moving.Running => 6f, Moving.Riding => 12f, _ => 20f };

    private static TripRequest Request(Moving how, Vector3 from, Vector3 to) => how switch
    {
        Moving.Running => new(from, to, 1f, MayFly: false, MayMount: false, Mounted: false, Flying: false, Diving: false),
        Moving.Riding => new(from, to, 1f, MayFly: false, MayMount: true, Mounted: true, Flying: false, Diving: false),
        _ => new(from, to, 2f, MayFly: true, MayMount: true, Mounted: true, Flying: true, Diving: false),
    };

    /// <summary>A walk with bends of 45, 90 and 60 degrees, legs long enough for a full arc at riding speed.</summary>
    private static readonly Vector3[] GroundZigzag =
    [
        new(0, 0, 0), new(0, 0, 30), new(21.2132f, 0, 51.2132f), new(21.2132f, 0, 81.2132f), new(51.2132f, 0, 81.2132f),
        new(51.2132f + 25.9808f, 0, 81.2132f + 15f), new(51.2132f + 25.9808f, 0, 126.2132f),
    ];

    /// <summary>
    /// A flight at 30 yalms with bends of 10 (the first, which joins a moving trip and stays a corner: gentle enough to fly
    /// through), 45, 90, 90 and 35 degrees, legs of 60 yalms or more.
    /// </summary>
    private static readonly Vector3[] AirZigzag =
    [
        new(0, 30, 0), new(0, 30, 60), new(12.1554f, 30, 128.9365f), new(-33.7307f, 30, 194.4687f), new(48.1845f, 30, 251.8263f),
        new(-9.1732f, 30, 333.7416f), new(-9.1732f, 30, 403.7416f),
    ];

    private static (GivenMaps Maps, TripRequest Request) Zigzag(Moving how)
    {
        if (how != Moving.Flying)
            return (new GivenMaps { WalkAnswer = (a, b) => new GroundPath(PathEnd.Complete, GroundZigzag, polygons: 9) },
                Request(how, GroundZigzag[0], GroundZigzag[^1]));
        var maps = new GivenMaps
        {
            FlyAnswer = (_, _) => new AirPath(AirEnd.Complete, AirReason.None, AirZigzag.Select(p => new AirPoint(p, AirMedium.Air)).ToArray(), 500, 7),
        };
        return (maps, Request(how, AirZigzag[0], AirZigzag[^1]));
    }

    /// <summary>The corner of the zigzag at <paramref name="index"/> and how far its way turns there.</summary>
    private static (Vector3 Corner, Vector3 In, Vector3 Out, float Turn) CornerOf(Vector3[] way, int index)
    {
        var a = Vector3.Normalize(way[index] - way[index - 1]);
        var b = Vector3.Normalize(way[index + 1] - way[index]);
        return (way[index], a, b, MathF.Acos(Math.Clamp(Vector3.Dot(a, b), -1, 1)));
    }

    /// <summary>The radius of the arc through a corner: from where the rounded way leaves the leg before it, as r = t / tan(theta/2).</summary>
    private static float ArcRadius(IReadOnlyList<Vector3> rounded, Vector3[] way, int index)
    {
        var (corner, inward, _, turn) = CornerOf(way, index);
        // The point where the arc starts lies on the leg before the corner; the first one off the leg ends the leg.
        var enter = rounded.Where(p => Vector3.Distance(p, corner - inward * Vector3.Dot(corner - p, inward)) < 0.01f
                                       && Vector3.Dot(corner - p, inward) > 0.01f && Vector3.Dot(corner - p, inward) < Vector3.Distance(way[index - 1], corner) - 0.01f)
            .OrderBy(p => Vector3.Dot(corner - p, inward)).First();
        return Vector3.Dot(corner - enter, inward) / MathF.Tan(turn / 2);
    }

    [Fact]
    public void TheArcStepReportsWhereEveryKeptCornerWentEvenWhenAPointOccursTwice()
    {
        // The walk passes the same spot twice (corners 2 and 4); only corner 1 is rounded, its arc adding points, so the first
        // occurrence moves to where the second one was: found by value, the second corner would be pinned at the first.
        Vector3 x = new(20, 0, 20);
        Vector3[] points = [new(0, 0, 0), new(0, 0, 20), x, new(20, 0, 40), x, new(40, 0, 20)];
        var where = new int[points.Length];
        var rounded = WaypointTurns.Round(points, flying: false, 3f, (_, _) => true, c => c == 1, where: where);
        Assert.True(rounded.Count > points.Length, "corner 1 wasn't rounded");
        Assert.Equal(-1, where[1]);
        foreach (var i in new[] { 0, 2, 3, 4, 5 }) Assert.Equal(points[i], rounded[where[i]]);
        Assert.Equal(rounded.Count - 2, where[4]);
        Assert.Equal(rounded.Count - 1, where[5]);
        Assert.True(where[2] < where[3] && where[3] < where[4]);
    }

    [Fact]
    public void TheArcsRadiusIsTheSpeedOverTheSteeringsSustainedTurnRate()
    {
        // The starting values: a run of 6, a ride of 12 and a flight of 20 yalms a second, turning 90 degrees a second on the
        // ground and 45 in the air, give radii of 3.82, 7.64 and 25.46 yalms.
        var expected = new Dictionary<Moving, float> { [Moving.Running] = 3.82f, [Moving.Riding] = 7.64f, [Moving.Flying] = 25.46f };
        foreach (var how in Enum.GetValues<Moving>())
        {
            var (maps, r) = Zigzag(how);
            var leg = Assert.Single(Plan(maps, r).Legs);
            var way = how == Moving.Flying ? AirZigzag : GroundZigzag;
            // In flight the first corners join a moving trip and stay as they are; the later ones are arcs.
            foreach (var corner in how == Moving.Flying ? new[] { 2, 3, 4, 5 } : new[] { 1, 2, 3, 4, 5 })
            {
                Assert.DoesNotContain(way[corner], leg.Points);
                Assert.Equal(expected[how], ArcRadius(leg.Points, way, corner), 1);
            }
        }
        // Tighter on foot, wider on a mount, wider still in flight.
        Assert.True(expected[Moving.Running] < expected[Moving.Riding] && expected[Moving.Riding] < expected[Moving.Flying]);
    }

    [Fact]
    public void AMeasuredSlowerRideTurnsTighter()
    {
        var (maps, r) = Zigzag(Moving.Riding);
        var leg = Assert.Single(Plan(maps, r, new TripTimeModel { RideSpeed = 9f }).Legs);
        Assert.Equal(9f / (90 * Deg), ArcRadius(leg.Points, GroundZigzag, 2), 2);
    }

    [Theory]
    [InlineData(9f, 5.73f)]
    [InlineData(12f, 7.64f)]
    [InlineData(16f, 10f)]
    public void TheSpeedBooksRidingSpeedSizesTheArcsInsideTheirBand(float speed, float radius)
    {
        // Two rides at this speed teach the book; the plan's model then rides at it.
        const ulong character = 0x0040_0000_1234_5678;
        var book = new SpeedBook();
        var ride = new[] { new SpeedSample(SpeedKind.Ride, speed, 4f), new SpeedSample(SpeedKind.Ride, speed, 3f) };
        book.Record(character, 813, ride);
        book.Record(character, 813, ride);
        var times = book.Apply(TripTimeModel.Starting, character, 813);
        Assert.Equal(speed, times.RideSpeed, 2);

        var (maps, r) = Zigzag(Moving.Riding);
        var arc = ArcRadius(Assert.Single(Plan(maps, r, times).Legs).Points, GroundZigzag, 2);

        Assert.Equal(radius, arc, 1);
        Assert.InRange(arc, WaypointTurns.LeastGroundRadius - 0.05f, WaypointTurns.MostGroundRadius + 0.05f);
    }

    [Fact]
    public void AWrongMeasuredSpeedKeepsTheArcsInsideTheirBand()
    {
        var (maps, r) = Zigzag(Moving.Riding);
        // A ride measured at 1 or at 60 yalms a second: arcs of 2.5 and 10 yalms, not 0.6 and 38.
        Assert.Equal(2.5f, ArcRadius(Assert.Single(Plan(maps, r, new TripTimeModel { RideSpeed = 1f }).Legs).Points, GroundZigzag, 3), 1);
        Assert.Equal(10f, ArcRadius(Assert.Single(Plan(maps, r, new TripTimeModel { RideSpeed = 60f }).Legs).Points, GroundZigzag, 3), 1);
        var (air, flight) = Zigzag(Moving.Flying);
        Assert.Equal(14f, ArcRadius(Assert.Single(Plan(air, flight, new TripTimeModel { FlySpeed = 2f }).Legs).Points, AirZigzag, 3), 1);
        Assert.Equal(40f, ArcRadius(Assert.Single(Plan(air, flight, new TripTimeModel { FlySpeed = 90f }).Legs).Points, AirZigzag, 3), 1);
    }

    [Fact]
    public void AnArcIsNeverLongerThanHalfTheShorterLegAndArcsDrawNothing()
    {
        // A 90-degree bend between legs of 30 and 5 yalms: running, the arc would want 3.8 yalms each side.
        Vector3[] way = [new(0, 0, 0), new(0, 0, 30), new(5, 0, 30), new(5, 0, 70)];
        var maps = new GivenMaps { WalkAnswer = (_, _) => new GroundPath(PathEnd.Complete, way, polygons: 4) };
        var r = Request(Moving.Running, way[0], way[^1]);
        var points = Assert.Single(Plan(maps, r).Legs).Points;
        Assert.All(points, p => Assert.False(p.Z < 30 - 2.5f - 0.01f && p.X > 0.01f, $"{p} starts the turn more than half the short leg early"));
        Assert.Contains(new Vector3(2.5f, 0, 30), points);
        // The same with any seed, in exact mode or not: arcs are behaviour, not variation.
        foreach (var seed in new[] { 1, 77, -5 })
        {
            Assert.Equal(points, Assert.Single(Plan(maps, r, variation: new TripVariation(seed)).Legs).Points);
            Assert.Equal(points, Assert.Single(Plan(maps, r, variation: new TripVariation(seed, Exact: true)).Legs).Points);
        }
        // Riding, an arc of 2.5 yalms is far tighter than the 7.6 the steering follows at 12 yalms a second: the corner stays.
        Assert.Equal(way, Assert.Single(Plan(maps, Request(Moving.Riding, way[0], way[^1])).Legs).Points);
    }

    [Fact]
    public void EveryChordOfAnArcIsCheckedAndAnArcThatDoesntFitKeepsItsCorner()
    {
        var asked = new List<(Vector3, Vector3)>();
        var (maps, r) = Zigzag(Moving.Flying);
        // Something solid inside the first 90-degree bend, along where every arc of it would pass (the full one and the smaller ones a
        // corner the trip would stop at tries), well clear of both legs: no arc fits there.
        var (corner, inward, outward, turn) = CornerOf(AirZigzag, 3);
        var radius = WaypointTurns.Radius(Speed(Moving.Flying), flying: true);
        var bisector = Vector3.Normalize(outward - inward);
        var full = radius * (1 / MathF.Cos(turn / 2) - 1);
        var near = corner + bisector * (0.35f * full);
        var far = corner + bisector * (1.2f * full);
        var block = new Box3(Vector3.Min(near, far) - new Vector3(1f, 10, 1f), Vector3.Max(near, far) + new Vector3(1f, 10, 1f));
        maps.ClearAir = (a, b) =>
        {
            asked.Add((a, b));
            return !block.IntersectsSegment(a, b);
        };
        var points = Assert.Single(Plan(maps, r).Legs).Points;
        Assert.Contains(AirZigzag[3], points);
        Assert.DoesNotContain(AirZigzag[4], points);
        Assert.All(points.Zip(points.Skip(1)), chord => Assert.False(block.IntersectsSegment(chord.First, chord.Second)));
        // Each new chord was asked about.
        Assert.All(points.Zip(points.Skip(1)).Where(c => !OnTheWay(AirZigzag, c.First, c.Second)), c => Assert.Contains(c, asked));
    }

    /// <summary>A chord along one of the way's own legs (no new chord).</summary>
    private static bool OnTheWay(Vector3[] way, Vector3 a, Vector3 b)
    {
        for (var i = 1; i < way.Length; i++)
            if (DistanceToSegment(a, way[i - 1], way[i]) < 0.01f && DistanceToSegment(b, way[i - 1], way[i]) < 0.01f) return true;
        return false;
    }

    private static float DistanceToSegment(Vector3 p, Vector3 a, Vector3 b)
    {
        var ab = b - a;
        var t = Math.Clamp(Vector3.Dot(p - a, ab) / MathF.Max(ab.LengthSquared(), 1e-8f), 0f, 1f);
        return Vector3.Distance(p, a + ab * t);
    }

    /// <summary>On a real small map: an open bend becomes an arc on walkable ground; a bend with a crate inside it keeps its corner, turned on the open side.</summary>
    [Fact]
    public void OnARealMapEveryArcPointIsOnWalkableGround()
    {
        var settings = GroundSettings.Game with { TileCells = 200, MaxEdgeLength = 0 };
        var scene = new ZoneScene.Builder()
            .Floor(-10, -10, 70, 70, 0)
            // A crate just inside the second bend, a yalm from both legs.
            .Block(new Vector3(46, 0, 41), new Vector3(49, 2, 44))
            .Build();
        using var ground = new GroundMap(settings);
        var builder = new GroundTileBuilder(settings);
        foreach (var tile in GroundTileBuilder.TilesToBuild(scene, settings)) ground.Add(builder.Build(scene, tile));
        Vector3[] way = [new(5, 0, 5), new(5, 0, 45), new(50, 0, 45), new(50, 0, 5)];
        var maps = new GivenMaps { WalkAnswer = (_, _) => new GroundPath(PathEnd.Complete, way, polygons: 9), ClearGround = ground.GroundTurnClear };
        foreach (var how in new[] { Moving.Running, Moving.Riding })
        {
            var points = Assert.Single(Plan(maps, Request(how, way[0], way[^1])).Legs).Points;
            Assert.All(points.Zip(points.Skip(1)), chord => Assert.True(ground.GroundTurnClear(chord.First, chord.Second), $"{chord} isn't walkable"));
            // The open bend is an arc; the one with the crate inside keeps its corner.
            Assert.DoesNotContain(way[1], points);
            Assert.Equal(WaypointTurns.Radius(Speed(how), flying: false), ArcRadius(points, way, 1), 2);
            Assert.Contains(way[2], points);
        }
    }

    /// <summary>
    /// In random worlds of blocks, flights along random zigzags of free legs: every arc the planner keeps stays in free air and
    /// holds against the zone's own triangles (an independent check of the flight map's answer); arcs that don't fit leave
    /// their corners as they were.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void InRandomWorldsEveryFlightArcIsInFreeAir(int seed)
    {
        var random = new Random(seed);
        var world = new ZoneScene.Builder().Floor(0, 0, 200, 200, 0);
        for (var i = 0; i < 30; i++)
        {
            float x = random.Next(0, 190), z = random.Next(0, 190), y = random.Next(0, 3) == 0 ? random.Next(4, 20) : 0;
            float w = random.Next(2, 24), d = random.Next(2, 24), h = random.Next(2, 40);
            world.Block(new Vector3(x, y, z), new Vector3(x + w, y + h, z + d));
        }
        var scene = world.Build();
        var air = AirMapBuilder.Build(scene);
        var proof = new AirProof(scene);
        var rounded = 0;
        for (var i = 0; i < 40; i++)
        {
            if (Zigzag(air, random) is not { } way) continue;
            var maps = new GivenMaps
            {
                FlyAnswer = (_, _) => new AirPath(AirEnd.Complete, AirReason.None, way.Select(p => new AirPoint(p, AirMedium.Air)).ToArray(), 0, way.Count),
                ClearAir = air.Clear,
            };
            var plan = Plan(maps, Request(Moving.Flying, way[0], way[^1]));
            Assert.Null(plan.Failure);
            var points = Assert.Single(plan.Legs).Points;
            for (var p = 1; p < points.Count; p++)
                Assert.True(air.Clear(points[p - 1], points[p]) || OnTheWay(way.ToArray(), points[p - 1], points[p]),
                    $"seed {seed}: {points[p - 1]} -> {points[p]} leaves the free air");
            var check = proof.Check(points.Skip(1).ToList());
            Assert.Equal(0, check.Crossings);
            Assert.Equal(0, check.UnderGround);
            rounded += points.Count - way.Count - 1;
            // Every new point belongs to an arc at one of the way's corners: within its trim (half the longer leg) of it.
            foreach (var p in points.Skip(1).Where(p => !way.Contains(p)))
                Assert.Contains(Enumerable.Range(1, way.Count - 2), c => Vector3.Distance(p, way[c])
                    <= 0.5f * MathF.Max(Vector3.Distance(way[c - 1], way[c]), Vector3.Distance(way[c], way[c + 1])) + 0.01f);
        }
        Assert.True(rounded > 0, $"seed {seed}: no arc fitted anywhere");
    }

    /// <summary>
    /// In random worlds of crates and walls on a floor, walks along random zigzags of walkable legs, run and ridden: every
    /// chord of the way the planner gives is walkable on the real ground map; some bends become arcs.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void InRandomWorldsEveryGroundArcIsOnWalkableGround(int seed)
    {
        var random = new Random(seed);
        var world = new ZoneScene.Builder().Floor(0, 0, 120, 120, 0);
        for (var i = 0; i < 25; i++)
        {
            float x = random.Next(0, 115), z = random.Next(0, 115);
            float w = random.Next(1, 12), d = random.Next(1, 12);
            world.Block(new Vector3(x, 0, z), new Vector3(x + w, 2 + random.Next(0, 4), z + d));
        }
        var scene = world.Build();
        var settings = GroundSettings.Game with { TileCells = 200, MaxEdgeLength = 0 };
        using var ground = new GroundMap(settings);
        var builder = new GroundTileBuilder(settings);
        foreach (var tile in GroundTileBuilder.TilesToBuild(scene, settings)) ground.Add(builder.Build(scene, tile));
        var rounded = 0;
        for (var i = 0; i < 30; i++)
        {
            if (GroundZig(ground, random) is not { } way) continue;
            var maps = new GivenMaps { WalkAnswer = (_, _) => new GroundPath(PathEnd.Complete, way, polygons: 9), ClearGround = ground.GroundTurnClear };
            foreach (var how in new[] { Moving.Running, Moving.Riding })
            {
                var plan = Plan(maps, Request(how, way[0], way[^1]));
                Assert.Null(plan.Failure);
                var points = Assert.Single(plan.Legs).Points;
                for (var p = 1; p < points.Count; p++)
                    Assert.True(ground.GroundTurnClear(points[p - 1], points[p]), $"seed {seed}: {points[p - 1]} -> {points[p]} isn't walkable");
                rounded += points.Count - way.Count;
            }
        }
        Assert.True(rounded > 0, $"seed {seed}: no arc fitted anywhere");
    }

    /// <summary>A zigzag of five points on the ground 8 to 30 yalms apart, each leg walkable; null when none is found quickly.</summary>
    private static List<Vector3>? GroundZig(GroundMap ground, Random random)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var start = new Vector3(5 + random.NextSingle() * 110, 0, 5 + random.NextSingle() * 110);
            if (ground.WallDistance(start, 1f) is not { } on) continue;
            var way = new List<Vector3> { on.At };
            var heading = random.NextSingle() * MathF.Tau;
            for (var tries = 0; way.Count < 5 && tries < 60; tries++)
            {
                var turn = (random.NextSingle() * 2 - 1) * 100 * Deg;
                var length = 8 + random.NextSingle() * 22;
                var next = way[^1] + new Vector3(MathF.Sin(heading + turn) * length, 0, MathF.Cos(heading + turn) * length);
                if (ground.WallDistance(next, 1f) is not { } at || !ground.GroundTurnClear(way[^1], at.At)) continue;
                heading = MathF.Atan2(at.At.X - way[^1].X, at.At.Z - way[^1].Z);
                way.Add(at.At);
            }
            if (way.Count == 5) return way;
        }
        return null;
    }

    /// <summary>A zigzag of six free points at least 25 yalms apart, each leg in free air; null when none is found quickly.</summary>
    private static List<Vector3>? Zigzag(AirMap air, Random random)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var start = new Vector3(random.NextSingle() * 200, 6 + random.NextSingle() * 40, random.NextSingle() * 200);
            if (!air.Snap(start, AirMode.Fly, out start)) continue;
            var way = new List<Vector3> { start };
            var heading = random.NextSingle() * MathF.Tau;
            for (var tries = 0; way.Count < 6 && tries < 60; tries++)
            {
                var turn = (random.NextSingle() * 2 - 1) * 100 * Deg;
                var length = 25 + random.NextSingle() * 45;
                var next = way[^1] + new Vector3(MathF.Sin(heading + turn) * length, (random.NextSingle() * 2 - 1) * 6, MathF.Cos(heading + turn) * length);
                if (!air.Snap(next, AirMode.Fly, out var free) || Vector3.Distance(free, way[^1]) < 25 || !air.Clear(way[^1], free)) continue;
                heading = MathF.Atan2(free.X - way[^1].X, free.Z - way[^1].Z);
                way.Add(free);
            }
            if (way.Count == 6) return way;
        }
        return null;
    }

    /// <summary>
    /// A 90-degree flight bend between legs of 20 yalms: its arc is capped at a radius of 10, where chords of 10 degrees would
    /// be too short to fly, and fewer, longer chords would turn so far each that the mount stops to turn; so it stays a corner.
    /// A bend between long legs is rounded with chords turning 10 degrees at most, none steeper than the flight's limit.
    /// </summary>
    [Fact]
    public void AFlightArcTooTightForGentleChordsKeepsItsCornerAndEveryChordIsGentle()
    {
        Vector3[] tight = [new(0, 30, 0), new(0, 30, 60), new(0, 30, 120), new(0, 30, 140), new(20, 30, 140), new(20, 30, 200)];
        var maps = new GivenMaps { FlyAnswer = (_, _) => new AirPath(AirEnd.Complete, AirReason.None, tight.Select(p => new AirPoint(p, AirMedium.Air)).ToArray(), 0, 6) };
        var points = Assert.Single(Plan(maps, Request(Moving.Flying, tight[0], tight[^1])).Legs).Points;
        Assert.Contains(tight[3], points);
        Assert.Contains(tight[4], points);

        // Long legs, one of them climbing: each chord of the arcs turns 10 degrees at most and climbs no steeper than 0.85.
        Vector3[] wide = [new(0, 30, 0), new(0, 30, 60), new(0, 30, 120), new(0, 30, 200), new(80, 75, 200), new(80, 75, 280)];
        maps.FlyAnswer = (_, _) => new AirPath(AirEnd.Complete, AirReason.None, wide.Select(p => new AirPoint(p, AirMedium.Air)).ToArray(), 0, 6);
        var flown = Assert.Single(Plan(maps, Request(Moving.Flying, wide[0], wide[^1])).Legs).Points;
        Assert.DoesNotContain(wide[3], flown);
        for (var i = 1; i < flown.Count - 1; i++)
        {
            var a = Vector3.Normalize(flown[i] - flown[i - 1]);
            var b = Vector3.Normalize(flown[i + 1] - flown[i]);
            if (wide.Contains(flown[i])) continue;
            Assert.True(MathF.Acos(Math.Clamp(Vector3.Dot(a, b), -1, 1)) <= 10.5f * Deg, $"a chord turns too far at {flown[i]}");
            Assert.True(MathF.Abs(a.Y) <= 0.85f && MathF.Abs(b.Y) <= 0.85f, $"a chord is too steep at {flown[i]}");
        }
    }

    [Fact]
    public void AFlightCornerTheMountWouldStopAtIsRoundedEvenWhereItsLegIsShort()
    {
        // Garlemald (Issue #58, a tester's flight at 17:58): a 29-degree corner with a 7.8-yalm leg after it. An arc may use only half
        // that leg, 3.9 yalms, under the 4 an air arc needed: the corner stayed, and beyond 25 degrees the trip held the mount to turn.
        var turn = 29f * Deg;
        var corner = new Vector3(0, 30, 77);
        var on = new Vector3(MathF.Sin(turn), 0, MathF.Cos(turn));
        Vector3[] way = [new(0, 30, 0), new(0, 30, 60), corner, corner + on * 7.8f, corner + on * 15.8f, corner + on * 60f];
        var maps = new GivenMaps { FlyAnswer = (_, _) => new AirPath(AirEnd.Complete, AirReason.None, way.Select(p => new AirPoint(p, AirMedium.Air)).ToArray(), 0, 6) };
        var flown = Assert.Single(Plan(maps, Request(Moving.Flying, way[0], way[^1])).Legs).Points;

        Assert.DoesNotContain(corner, flown);
        for (var i = 1; i < flown.Count - 1; i++)
        {
            // The flight's start is given twice (where it takes off from): no turn there.
            if (flown[i] == flown[i - 1] || flown[i + 1] == flown[i]) continue;
            var a = Vector3.Normalize(flown[i] - flown[i - 1]);
            var b = Vector3.Normalize(flown[i + 1] - flown[i]);
            Assert.True(MathF.Acos(Math.Clamp(Vector3.Dot(a, b), -1, 1)) <= 10.5f * Deg, $"turns too far at {flown[i]}: {string.Join(" > ", flown)}");
        }
    }

    [Fact]
    public void AFlightCornerTheMountWouldStopAtTakesASmallerArcWhereTheFullOneDoesntFit()
    {
        // Garlemald (Issue #58, a tester's flight at 17:58): a second flight's 29-degree corner beside something solid. Its arc cut too far
        // inside the corner to be clear on the flight map, so the corner stayed and the trip held the mount there. A tighter arc keeps closer
        // to the corner and fits.
        var turn = 30f * Deg;
        var corner = new Vector3(0, 30, 100);
        var on = new Vector3(MathF.Sin(turn), 0, MathF.Cos(turn));
        Vector3[] way = [new(0, 30, 0), new(0, 30, 50), corner, corner + on * 50, corner + on * 100];
        var radius = WaypointTurns.Radius(Speed(Moving.Flying), flying: true);
        // Inside the corner where the full arc's middle passes, clear of the corner and of where a smaller arc's middle passes.
        var inside = Vector3.Normalize(on - Vector3.UnitZ);
        var full = radius * (1 / MathF.Cos(turn / 2) - 1);
        var block = new Box3(corner + inside * (0.92f * full) - new Vector3(0.05f, 5, 0.05f), corner + inside * (1.4f * full) + new Vector3(0.05f, 5, 0.05f));
        var maps = new GivenMaps
        {
            FlyAnswer = (_, _) => new AirPath(AirEnd.Complete, AirReason.None, way.Select(p => new AirPoint(p, AirMedium.Air)).ToArray(), 0, 5),
            ClearAir = (a, b) => !block.IntersectsSegment(a, b),
        };
        var flown = Assert.Single(Plan(maps, Request(Moving.Flying, way[0], way[^1])).Legs).Points;

        Assert.DoesNotContain(corner, flown);
        for (var i = 1; i < flown.Count; i++) Assert.False(block.IntersectsSegment(flown[i - 1], flown[i]), $"cuts through the block: {string.Join(" > ", flown)}");
        for (var i = 1; i < flown.Count - 1; i++)
        {
            if (flown[i] == flown[i - 1] || flown[i + 1] == flown[i]) continue;
            var a = Vector3.Normalize(flown[i] - flown[i - 1]);
            var b = Vector3.Normalize(flown[i + 1] - flown[i]);
            Assert.True(MathF.Acos(Math.Clamp(Vector3.Dot(a, b), -1, 1)) <= 10.5f * Deg, $"turns too far at {flown[i]}: {string.Join(" > ", flown)}");
        }
    }

    [Theory]
    [InlineData(LinkKind.Jump)]
    [InlineData(LinkKind.Drop)]
    [InlineData(LinkKind.Door)]
    public void AWalkWithACrossingKeepsEveryCorner(LinkKind kind)
    {
        Vector3[] way = [new(0, 0, 0), new(0, 0, 30), new(30, 0, 30), new(30, 0, 33), new(30, 0, 70), new(60, 0, 70)];
        var maps = new GivenMaps { WalkAnswer = (_, _) => new GroundPath(PathEnd.Complete, way, polygons: 9, links: [new(2, 5u, kind)]) };
        var plan = Plan(maps, Request(Moving.Running, way[0], way[^1]));
        Assert.Null(plan.Failure);
        Assert.Equal(way, plan.Legs.SelectMany((l, i) => i == 0 ? l.Points : l.Points.Skip(1)));
    }

    [Fact]
    public void AnExactEndKeepsEveryCorner()
    {
        var maps = new GivenMaps { WalkAnswer = (_, _) => new GroundPath(PathEnd.Complete, GroundZigzag, polygons: 9) };
        var r = Request(Moving.Running, GroundZigzag[0], GroundZigzag[^1]) with { PreciseEnd = true, Range = 0.3f };
        Assert.Equal(GroundZigzag, Assert.Single(Plan(maps, r).Legs).Points);
    }

    [Fact]
    public void AFlightKeepsItsFirstCornersAndItsFinalHover()
    {
        // From the ground: up into the air, along the zigzag, down to the hover over the landing.
        var start = new Vector3(0, 0, -10);
        var maps = new GivenMaps
        {
            Snap = p => p.Y < 30 ? p with { Y = 30 } : p,
            FlyAnswer = (a, b) => new AirPath(AirEnd.Complete, AirReason.None, AirZigzag.Select(p => new AirPoint(p, AirMedium.Air)).ToArray(), 500, 7),
            Floor = _ => 0f,
        };
        var r = new TripRequest(start, AirZigzag[^1] with { Y = 0 }, 1f, MayFly: true, MayMount: true, Mounted: false, Flying: false, Diving: false);
        var flight = Plan(maps, r).Legs[0];
        Assert.Equal(LegKind.Fly, flight.Kind);
        Assert.True(flight.Land);
        // The take-off (the forward one's corners where it fits) and the first flight direction as found.
        var takeOff = flight.Ramp?.End ?? 1;
        Assert.Equal(start, flight.Points[0]);
        Assert.Equal(new[] { AirZigzag[0], AirZigzag[1] }, flight.Points.Skip(takeOff).Take(2));
        Assert.All(Enumerable.Range(1, takeOff), i => Assert.Contains(i, flight.Pinned));
        Assert.Equal(AirZigzag[^1] with { Y = TripPlanner.Hover }, flight.Points[^1]);
        Assert.Equal(AirZigzag[^1], flight.Points[^2]);
    }

    /// <summary>The character as the trip moves it: along the heading (and pitch, in the air) at its speed, every frame.</summary>
    private sealed class Rider(Vector3 at, float facing, Moving how)
    {
        public double T;
        public Vector3 At = at;
        public float Facing = facing;
        public readonly List<(Vector3 At, TripOrder Order, TripPhase Phase)> Frames = new();

        public void Step(Trip trip, double dt)
        {
            var flying = how == Moving.Flying;
            var o = trip.Tick(new TripSense(T, At, Facing, Mounted: how != Moving.Running, Flying: flying, Diving: false, Busy: false));
            Frames.Add((At, o, trip.Phase));
            if (o.Move)
            {
                var dir = Heading.Direction(o.Heading);
                var step = flying
                    ? new Vector3(dir.X * MathF.Cos(o.Pitch), MathF.Sin(o.Pitch), dir.Z * MathF.Cos(o.Pitch))
                    : new Vector3(dir.X, 0, dir.Z);
                At += step * (Speed(how) * (o.Creep ? Trip.CreepInput : 1f) * (float)dt);
                Facing = o.Heading;
            }
            T += dt;
        }
    }

    /// <summary>How near the character may pass beside the arcs' chords: within the map's own margin from walls (0.5 on the ground, 1.5 in the air).</summary>
    private static float Beside(Moving how) => how == Moving.Flying ? 1.2f : 0.4f;

    [Theory]
    [InlineData(Moving.Running, 30)]
    [InlineData(Moving.Running, 60)]
    [InlineData(Moving.Riding, 30)]
    [InlineData(Moving.Riding, 60)]
    [InlineData(Moving.Flying, 30)]
    [InlineData(Moving.Flying, 60)]
    public void TheCharacterFollowsTheArcsWithoutSwingingWideCuttingInOrDoublingBack(Moving how, int framesPerSecond)
    {
        var (maps, r) = Zigzag(how);
        var leg = Assert.Single(Plan(maps, r).Legs);
        var way = leg.Points;
        var flying = how == Moving.Flying;
        foreach (var exact in new[] { true, false })
        {
            var trip = new Trip(r, seed: 9, openAhead: null, exact: exact);
            var rider = new Rider(r.From, Heading.Of(way[2] - way[0]), how);
            trip.Planned(Plan(maps, r), 0);
            var dt = 1.0 / framesPerSecond;
            for (var i = 0; i < 120 * framesPerSecond && !trip.Over; i++) rider.Step(trip, dt);
            Assert.Equal(TripPhase.Done, trip.Phase);

            var gone = 0f;
            var cruising = false;
            foreach (var (at, order, phase) in rider.Frames)
            {
                var (beside, along) = Nearest(way, at, flying);
                Assert.True(beside <= Beside(how), $"{how} at {framesPerSecond} fps (exact {exact}): {beside:0.00} yalms off the way at {at}");
                Assert.True(along >= gone - 0.05f, $"{how} at {framesPerSecond} fps (exact {exact}): went back from {gone:0.00} to {along:0.00} at {at}");
                gone = MathF.Max(gone, along);
                // In the air the mount never stops to turn on an arc (the frame it is found flying starts the cruise standing).
                if (flying && phase == TripPhase.Cruise && cruising) Assert.True(order.Move, $"stopped to turn at {at}");
                cruising = phase == TripPhase.Cruise;
            }
            Assert.True(gone > Length(way) - 3f, $"{how}: only {gone:0.0} of {Length(way):0.0} yalms gone");
        }
    }

    /// <summary>The awkward bends a ridden walk meets: arcs capped by short legs, and the curve through the corner where an arc doesn't fit.</summary>
    public enum Awkward { ShortLegs, SharedShortLeg, ThroughTheCorner }

    /// <summary>
    /// Bends at 90 and 60 degrees between legs of 4 to 8 yalms (the arcs there are capped at half the shorter leg, two of them
    /// on one 4-yalm leg), or full legs with a crate inside each bend so the arc can't pass and the way turns through the
    /// corner on the open side. The second value is the map's check.
    /// </summary>
    private static (Vector3[] Way, Func<Vector3, Vector3, bool> Clear) AwkwardWay(Awkward kind, Moving how)
    {
        switch (kind)
        {
            case Awkward.ShortLegs:
                return ([new(0, 0, 0), new(0, 0, 30), new(8, 0, 30), new(8, 0, 36), new(8 + 5.196f, 0, 39), new(8 + 5.196f, 0, 70)], (_, _) => true);
            case Awkward.SharedShortLeg:
                return ([new(0, 0, 0), new(0, 0, 30), new(4, 0, 30), new(4, 0, 70)], (_, _) => true);
            default:
                var way = GroundZigzag;
                var crates = new List<Box3>();
                for (var i = 1; i < way.Length - 1; i++)
                {
                    var (corner, inward, outward, turn) = CornerOf(way, i);
                    var radius = WaypointTurns.Radius(Speed(how), flying: false);
                    var middle = corner + Vector3.Normalize(outward - inward) * radius * (1 / MathF.Cos(turn / 2) - 1);
                    if (turn > 80 * Deg) crates.Add(new Box3(middle - new Vector3(0.6f, 1, 0.6f), middle + new Vector3(0.6f, 1, 0.6f)));
                }
                return (way, (a, b) => crates.All(c => !c.IntersectsSegment(a, b)));
        }
    }

    [Theory]
    [InlineData(Awkward.ShortLegs, Moving.Riding, 30)]
    [InlineData(Awkward.ShortLegs, Moving.Riding, 60)]
    [InlineData(Awkward.SharedShortLeg, Moving.Riding, 30)]
    [InlineData(Awkward.SharedShortLeg, Moving.Riding, 60)]
    [InlineData(Awkward.ThroughTheCorner, Moving.Riding, 30)]
    [InlineData(Awkward.ThroughTheCorner, Moving.Riding, 60)]
    [InlineData(Awkward.ShortLegs, Moving.Running, 30)]
    [InlineData(Awkward.SharedShortLeg, Moving.Running, 60)]
    [InlineData(Awkward.ThroughTheCorner, Moving.Running, 30)]
    [InlineData(Awkward.ThroughTheCorner, Moving.Running, 60)]
    public void AWalkThroughAwkwardBendsStaysWithinTheWallMarginOfItsCheckedChords(Awkward kind, Moving how, int framesPerSecond)
    {
        var (way, clear) = AwkwardWay(kind, how);
        var maps = new GivenMaps { WalkAnswer = (_, _) => new GroundPath(PathEnd.Complete, way, polygons: 9), ClearGround = clear };
        var r = Request(how, way[0], way[^1]);
        var leg = Assert.Single(Plan(maps, r).Legs);
        var points = leg.Points;
        var curves = CheckedCurves(leg);
        // Every chord the way is made of was checked (the crates are never crossed).
        Assert.All(points.Zip(points.Skip(1)), c => Assert.True(clear(c.First, c.Second), $"{c} isn't clear"));
        if (kind == Awkward.ThroughTheCorner)
        {
            // Running, the 90-degree bend with the crate turns through its corner; riding, that curve is too tight and the corner stays plain.
            Assert.Contains(way[3], points);
            Assert.Equal(how == Moving.Running, points.Any(p => p != way[3] && Vector3.Distance(p, way[3]) < 2f));
        }
        foreach (var exact in new[] { true, false })
        {
            var trip = new Trip(r, seed: 9, openAhead: null, exact: exact);
            var rider = new Rider(r.From, Heading.Of(points[1] - points[0]), how);
            trip.Planned(Plan(maps, r), 0);
            var dt = 1.0 / framesPerSecond;
            for (var i = 0; i < 60 * framesPerSecond && !trip.Over; i++) rider.Step(trip, dt);
            Assert.Equal(TripPhase.Done, trip.Phase);
            var gone = 0f;
            var worst = 0f;
            foreach (var (at, _, _) in rider.Frames)
            {
                var (beside, along) = Nearest(points, at, flying: false);
                worst = MathF.Max(worst, MathF.Min(MathF.Min(beside, Nearest(way, at, flying: false).Beside), BesideAny(curves, at)));
                Assert.True(along >= gone - 0.05f, $"{kind} at {framesPerSecond} fps (exact {exact}): went back from {gone:0.00} to {along:0.00} at {at}");
                gone = MathF.Max(gone, along);
            }
            // Within the map's own margin from walls and ledges (0.5 yalm) of a checked line (a chord, or a ridden corner's curve the
            // map showed room for): a ledge just outside one is never overrun.
            Assert.True(worst <= 0.5f, $"{kind} at {framesPerSecond} fps (exact {exact}): {worst:0.00} yalms outside the checked lines");
        }
    }

    /// <summary>
    /// A ridden walk with plain corners the planner couldn't round (a crate inside each sharp bend, or legs too short for an arc
    /// at riding speed): the mount turns in before each corner on an eased curve, never stopping; only where two 90-degree corners
    /// share a leg of 4 yalms (round a post), too short for both turns, does it pass the second at its point and turn standing there
    /// rather than cut through the inside.
    /// </summary>
    [Theory]
    [InlineData(Awkward.ThroughTheCorner, 30)]
    [InlineData(Awkward.ThroughTheCorner, 60)]
    [InlineData(Awkward.ShortLegs, 30)]
    [InlineData(Awkward.ShortLegs, 60)]
    [InlineData(Awkward.SharedShortLeg, 30)]
    [InlineData(Awkward.SharedShortLeg, 60)]
    public void ARiddenSharpCornerIsTurnedWithoutStopping(Awkward kind, int framesPerSecond)
    {
        var (way, clear) = AwkwardWay(kind, Moving.Riding);
        var maps = new GivenMaps { WalkAnswer = (_, _) => new GroundPath(PathEnd.Complete, way, polygons: 9), ClearGround = clear };
        var r = Request(Moving.Riding, way[0], way[^1]);
        var points = Assert.Single(Plan(maps, r).Legs).Points;
        // Plain ridden corners of 60 and 90 degrees are left in the way.
        Assert.Contains(points.Skip(1).Take(points.Count - 2), p => way.Contains(p));
        foreach (var exact in new[] { true, false })
        {
            var trip = new Trip(r, seed: 9, openAhead: null, exact: exact);
            var rider = new Rider(r.From, Heading.Of(points[1] - points[0]), Moving.Riding);
            trip.Planned(Plan(maps, r), 0);
            var dt = 1.0 / framesPerSecond;
            for (var i = 0; i < 60 * framesPerSecond && !trip.Over; i++) rider.Step(trip, dt);
            Assert.Equal(TripPhase.Done, trip.Phase);
            var moving = false;
            foreach (var (at, order, phase) in rider.Frames)
            {
                // Once riding it never stops until it is there (but at the shared leg's second corner).
                var standsHere = kind == Awkward.SharedShortLeg && Vector3.Distance(at with { Y = 0 }, way[2] with { Y = 0 }) < 1.5f;
                if (phase == TripPhase.Walk && moving && !standsHere && Vector3.Distance(at with { Y = 0 }, way[^1] with { Y = 0 }) > 1.5f)
                    Assert.True(order.Underway(), $"{kind} at {framesPerSecond} fps (exact {exact}): stopped at {at}");
                moving = phase == TripPhase.Walk && order.Underway();
            }
        }
    }

    /// <summary>
    /// The curves the planner checked at a leg's ridden sharp corners: at each corner with room, every tried cut up to the room's
    /// deepest (the room is that plus the safe cut).
    /// </summary>
    private static List<IReadOnlyList<Vector3>> CheckedCurves(TripLeg leg)
    {
        var curves = new List<IReadOnlyList<Vector3>>();
        foreach (var (corner, room) in leg.TurnRoom)
            foreach (var cut in RiddenTurn.Tries.Where(t => t <= room - RiddenTurn.SafeCut + 1e-3f))
                curves.Add(RiddenTurn.Curve(leg.Points[corner - 1], leg.Points[corner], leg.Points[corner + 1], cut));
        return curves;
    }

    private static float BesideAny(List<IReadOnlyList<Vector3>> curves, Vector3 at)
        => curves.Count == 0 ? float.MaxValue : curves.Min(c => Nearest(c, at, flying: false).Beside);

    private static float Length(IReadOnlyList<Vector3> way)
    {
        var sum = 0f;
        for (var i = 1; i < way.Count; i++) sum += Vector3.Distance(way[i - 1], way[i]);
        return sum;
    }

    /// <summary>How far a point lies beside a way (across, on the ground) and how far along it its nearest point is.</summary>
    private static (float Beside, float Along) Nearest(IReadOnlyList<Vector3> way, Vector3 p, bool flying)
    {
        Vector3 Flat(Vector3 v) => flying ? v : v with { Y = 0 };
        var best = (Beside: float.MaxValue, Along: 0f);
        var start = 0f;
        for (var i = 1; i < way.Count; i++)
        {
            var a = Flat(way[i - 1]);
            var ab = Flat(way[i]) - a;
            var length = ab.Length();
            var t = length < 1e-5f ? 0 : Math.Clamp(Vector3.Dot(Flat(p) - a, ab) / (length * length), 0f, 1f);
            var beside = Vector3.Distance(Flat(p), a + ab * t);
            if (beside < best.Beside - 1e-4f) best = (beside, start + t * length);
            start += length;
        }
        return best;
    }
}
