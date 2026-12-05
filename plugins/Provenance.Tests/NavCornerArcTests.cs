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
    public void TheArcsRadiusIsTheSpeedOverTheSteeringsSustainedTurnRate()
    {
        // The starting values: a run of 6, a ride of 12 and a flight of 20 yalms a second; 90 degrees a second on the ground, 45 in the air.
        Assert.Equal(90f, SteerLimits.OnFootSustainedDegrees);
        Assert.Equal(45f, SteerLimits.FlyingSustainedDegrees);
        var expected = new Dictionary<Moving, float> { [Moving.Running] = 6f / (90 * Deg), [Moving.Riding] = 12f / (90 * Deg), [Moving.Flying] = 20f / (45 * Deg) };
        foreach (var how in Enum.GetValues<Moving>())
        {
            var (maps, r) = Zigzag(how);
            var leg = Assert.Single(Plan(maps, r).Legs);
            var way = how == Moving.Flying ? AirZigzag : GroundZigzag;
            // In flight the first corners join a moving trip and stay as they are; the later ones are arcs.
            foreach (var corner in how == Moving.Flying ? new[] { 2, 3, 4, 5 } : new[] { 1, 2, 3, 4, 5 })
            {
                Assert.DoesNotContain(way[corner], leg.Points);
                Assert.Equal(expected[how], ArcRadius(leg.Points, way, corner), 2);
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

    [Fact]
    public void AnArcIsNeverLongerThanHalfTheShorterLegAndArcsDrawNothing()
    {
        // A 90-degree bend between legs of 30 and 5 yalms: at riding speed the arc would want 7.6 yalms each side.
        Vector3[] way = [new(0, 0, 0), new(0, 0, 30), new(5, 0, 30), new(5, 0, 70)];
        var maps = new GivenMaps { WalkAnswer = (_, _) => new GroundPath(PathEnd.Complete, way, polygons: 4) };
        var r = Request(Moving.Riding, way[0], way[^1]);
        var points = Assert.Single(Plan(maps, r).Legs).Points;
        Assert.All(points, p => Assert.False(p.Z < 30 - 2.5f - 0.01f && p.X > 0.01f, $"{p} starts the turn more than half the short leg early"));
        Assert.Contains(new Vector3(2.5f, 0, 30), points);
        // The same with any seed, in exact mode or not: arcs are behaviour, not variation.
        foreach (var seed in new[] { 1, 77, -5 })
        {
            Assert.Equal(points, Assert.Single(Plan(maps, r, variation: new TripVariation(seed)).Legs).Points);
            Assert.Equal(points, Assert.Single(Plan(maps, r, variation: new TripVariation(seed, Exact: true)).Legs).Points);
        }
    }

    [Fact]
    public void EveryChordOfAnArcIsCheckedAndAnArcThatDoesntFitKeepsItsCorner()
    {
        var asked = new List<(Vector3, Vector3)>();
        var (maps, r) = Zigzag(Moving.Flying);
        // Something solid inside the first 90-degree bend, where its arc would pass, well clear of both legs: its arc doesn't fit there.
        var (corner, inward, outward, turn) = CornerOf(AirZigzag, 3);
        var radius = WaypointTurns.Radius(Speed(Moving.Flying), SteerLimits.Flying);
        var middle = corner + Vector3.Normalize(outward - inward) * radius * (1 / MathF.Cos(turn / 2) - 1);
        var block = new Box3(middle - new Vector3(1.5f, 10, 1.5f), middle + new Vector3(1.5f, 10, 1.5f));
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
            Assert.Equal(WaypointTurns.Radius(Speed(how), SteerLimits.OnFoot), ArcRadius(points, way, 1), 2);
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
        var kept = 0;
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
            kept += way.Count(points.Contains) - 3;
        }
        Assert.True(rounded > 0, $"seed {seed}: no arc fitted anywhere");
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
        Assert.Equal(new[] { start, AirZigzag[0], AirZigzag[1] }, flight.Points.Take(3));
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
                At += step * (Speed(how) * (float)dt);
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
