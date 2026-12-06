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
/// Long straight stretches gently bowed: 2 to 4 % of their length, at most 3 yalms on the ground and 8 in the air, never more
/// than 70 % of the room beside them; one side for the whole trip; every bow on walkable ground or in free air; nothing that
/// must stay exact bowed; the character follows the bows without stopping or leaving them; the plan's time counts them.
/// </summary>
public class NavBowTests
{
    /// <summary>
    /// Open maps: the walk and the flight as given, the room beside a stretch as told (plenty unless told), every point on the
    /// ground at its own height and far from walls, every line clear unless told.
    /// </summary>
    private sealed class OpenMaps : ITripMaps
    {
        public Func<Vector3, Vector3, GroundPath> WalkAnswer = (a, b) => new GroundPath(PathEnd.Complete, [a, b], polygons: 2);
        public Func<Vector3, Vector3, AirPath> FlyAnswer = AirPaths.Straight;
        public Func<Vector3, Vector3, SideRoom> Room = (_, _) => new SideRoom(20, 20);
        public Func<IReadOnlyList<Vector3>, bool> GroundLine = _ => true;
        public Func<Vector3, Vector3, bool> ClearAir = (_, _) => true;
        public Func<Vector3, float?> Floor = _ => null;

        public Task<NavAnswer<GroundPath?>> Walk(Vector3 from, Vector3 to, CancellationToken cancel)
            => Task.FromResult(new NavAnswer<GroundPath?>(NavStatus.Ready, WalkAnswer(from, to)));
        public Task<NavStatus> FlightReady(CancellationToken cancel) => Task.FromResult(NavStatus.Ready);
        public Vector3? Lift(Vector3 point, AirMode mode) => point.Y < 30 ? point with { Y = 30 } : point;
        public Vector3? AirNear(Vector3 point, AirMode mode, Vector3 from) => point.Y < 30 ? point with { Y = 30 } : point;
        public AirPath Fly(Vector3 from, Vector3 to, AirMode mode) => FlyAnswer(from, to);
        public NavAnswer<float?> GroundUnder(Vector3 point, float depth) => new(NavStatus.Ready, Floor(point));
        public bool? SmallIsland(Vector3 point) => false;
        public bool GroundTurnClear(Vector3 from, Vector3 to) => GroundLine([from, to]);
        public bool GroundPathClear(IReadOnlyList<Vector3> points) => GroundLine(points);
        public bool AirTurnClear(Vector3 from, Vector3 to) => ClearAir(from, to);
        public WallRoom? WallDistance(Vector3 point, float reach) => new WallRoom(point, reach);
        public SideRoom? FreeWidth(Vector3 from, Vector3 to, float reach)
        {
            var room = Room(from, to);
            return new SideRoom(MathF.Min(room.Left, reach), MathF.Min(room.Right, reach));
        }
    }

    private static TripPlan Plan(ITripMaps maps, TripRequest r, TripVariation variation, params NavLink[] links)
        => TripPlanner.Plan(maps, r, CancellationToken.None, links, variation).GetAwaiter().GetResult();

    private static TripRequest OnFoot(Vector3 from, Vector3 to) => new(from, to, 1f, MayFly: false, MayMount: false, Mounted: false, Flying: false, Diving: false);
    private static TripRequest Riding(Vector3 from, Vector3 to) => new(from, to, 1f, MayFly: false, MayMount: true, Mounted: true, Flying: false, Diving: false);
    private static TripRequest InTheAir(Vector3 from, Vector3 to) => new(from, to, 2f, MayFly: true, MayMount: true, Mounted: true, Flying: true, Diving: false);

    private static OpenMaps Walking(params Vector3[] way) => new() { WalkAnswer = (_, _) => new GroundPath(PathEnd.Complete, way, polygons: 9) };

    private static OpenMaps Flying(params Vector3[] way)
        => new() { FlyAnswer = (_, _) => new AirPath(AirEnd.Complete, AirReason.None, way.Select(p => new AirPoint(p, AirMedium.Air)).ToArray(), 0, way.Length) };

    private static IReadOnlyList<Vector3> All(TripPlan plan)
    {
        Assert.Null(plan.Failure);
        return plan.Legs.SelectMany((l, i) => i == 0 ? l.Points : l.Points.Skip(1)).ToList();
    }

    /// <summary>
    /// How far out the way bows from the stretch a-b (across, and to which side: + left of a-b): the point of the way farthest
    /// from its line among those whose foot lies in the stretch's middle half (clear of the corner arcs at its ends; a bow is
    /// at least half out there, and its point nearest the middle within 1 % of its amplitude).
    /// </summary>
    private static float Bow(IReadOnlyList<Vector3> way, Vector3 a, Vector3 b)
    {
        var along = Vector3.Normalize((b - a) with { Y = 0 });
        var left = SideRoom.LeftOf(along);
        var length = Vector3.Distance(a with { Y = 0 }, b with { Y = 0 });
        var most = 0f;
        foreach (var p in way)
        {
            var d = (p - a) with { Y = 0 };
            var t = Vector3.Dot(d, along);
            if (t < 0.25f * length || t > 0.75f * length) continue;
            var across = Vector3.Dot(d, left);
            if (MathF.Abs(across) > MathF.Abs(most)) most = across;
        }
        return most;
    }

    private static readonly Vector3 Start = Vector3.Zero;

    [Fact]
    public void ABowStaysInsideTheShareTheCapAndTheRoom()
    {
        // In the open: a 100-yalm stretch bows 2 to 3 yalms (4 % would be 4: capped at 3 on the ground), on foot and riding;
        // a 40-yalm stretch 0.8 to 1.6.
        foreach (var length in new[] { 100f, 40f })
        {
            var end = new Vector3(0, 0, length);
            foreach (var request in new[] { OnFoot(Start, end), Riding(Start, end) })
                for (var seed = 1; seed <= 30; seed++)
                {
                    var bow = MathF.Abs(Bow(All(Plan(Walking(Start, end), request, new TripVariation(seed))), Start, end));
                    Assert.InRange(bow, 0.99f * Bows.LeastShare * length - 0.01f, MathF.Min(Bows.MostShare * length, Bows.GroundCap) + 0.01f);
                }
        }

        // Little room beside it: at most 70 % of what lies beyond the clearance (1 yalm to the map's edge, 0.3 kept: 0.49).
        var narrow = Walking(Start, new Vector3(0, 0, 100));
        narrow.Room = (_, _) => new SideRoom(1f, 1f);
        for (var seed = 1; seed <= 20; seed++)
        {
            var bow = MathF.Abs(Bow(All(Plan(narrow, OnFoot(Start, new Vector3(0, 0, 100)), new TripVariation(seed))), Start, new Vector3(0, 0, 100)));
            Assert.InRange(bow, Bows.Smallest, Bows.RoomShare * (1f - Bows.GroundClearance(narrow)) + 0.01f);
        }

        // In the air: a 300-yalm stretch bows 6 to 8 yalms (12 would be 4 %: capped at 8).
        Vector3 a = new(0, 30, 20), b = new(0, 30, 320);
        var air = Flying(new(0, 30, 0), new(0, 30, 10), a, b);
        for (var seed = 1; seed <= 30; seed++)
        {
            var bow = MathF.Abs(Bow(All(Plan(air, InTheAir(new(0, 30, 0), b), new TripVariation(seed))), a, b));
            Assert.InRange(bow, 0.99f * Bows.LeastShare * 300 - 0.01f, Bows.AirCap + 0.01f);
        }
    }

    [Fact]
    public void ABowThatDoesNotFitIsHalvedAndTheSideIsSetOnlyByABowMade()
    {
        // On the ground: a 100-yalm stretch wants 2 to 3 yalms; only a line within 1.6 of it can be walked: halved to 1 to 1.5.
        var end = new Vector3(0, 0, 100);
        var maps = Walking(Start, end);
        maps.GroundLine = line => line.All(p => MathF.Abs(p.X) <= 1.6f);
        for (var seed = 1; seed <= 10; seed++)
        {
            var plan = Plan(maps, OnFoot(Start, end), new TripVariation(seed));
            Assert.InRange(MathF.Abs(Bow(All(plan), Start, end)), 0.99f * Bows.LeastShare * 100 / 2 - 0.01f, Bows.GroundCap / 2 + 0.01f);
            Assert.NotEqual(0, plan.BowSide);
        }
        // No bow fits anywhere: straight, and the trip has no side yet.
        maps.GroundLine = line => line.All(p => p.X == 0);
        for (var seed = 1; seed <= 5; seed++)
        {
            var plan = Plan(maps, OnFoot(Start, end), new TripVariation(seed));
            Assert.Equal(new[] { Start, end }, All(plan));
            Assert.Equal(0, plan.BowSide);
        }

        // In the air, the trip's first bow in a canyon: a 300-yalm stretch wants 6 to 8 yalms, the air is free only within 7 of
        // its line on both sides, so the full bow's room fits neither side; halved (3 to 4) it does.
        Vector3 a = new(0, 30, 20), b = new(0, 30, 320);
        var air = Flying(new(0, 30, 0), new(0, 30, 10), a, b);
        air.ClearAir = (p, q) => MathF.Abs(p.X) <= 7 && MathF.Abs(q.X) <= 7;
        for (var seed = 1; seed <= 10; seed++)
        {
            var plan = Plan(air, InTheAir(new(0, 30, 0), b), new TripVariation(seed));
            Assert.InRange(MathF.Abs(Bow(All(plan), a, b)), 0.99f * Bows.LeastShare * 300 / 2 - 0.01f, Bows.AirCap / 2 + 0.01f);
            Assert.NotEqual(0, plan.BowSide);
        }
        // Free air only on the line itself: straight, no side.
        air.ClearAir = (p, q) => p.X == 0 && q.X == 0;
        var straight = Plan(air, InTheAir(new(0, 30, 0), b), new TripVariation(3));
        Assert.Equal(0f, Bow(All(straight), a, b), 3);
        Assert.Equal(0, straight.BowSide);
    }

    [Fact]
    public void TheBowGoesToTheFreerSideAndAStretchWithNoRoomThereStaysStraight()
    {
        var end = new Vector3(0, 0, 100);
        var maps = Walking(Start, end);
        // Going +z, left is -x: a wall half a yalm away there, open on the right.
        maps.Room = (_, _) => new SideRoom(0.5f, 20f);
        for (var seed = 1; seed <= 20; seed++)
            Assert.True(Bow(All(Plan(maps, OnFoot(Start, end), new TripVariation(seed))), Start, end) < -1.9f);
        // Room on neither side: straight.
        maps.Room = (_, _) => new SideRoom(0.4f, 0.4f);
        for (var seed = 1; seed <= 10; seed++)
            Assert.Equal(new[] { Start, end }, All(Plan(maps, OnFoot(Start, end), new TripVariation(seed))));
    }

    /// <summary>A walk of four long stretches turning left and right: 70, 60, 80 and 60 yalms.</summary>
    private static readonly Vector3[] LongZigzag = [new(0, 0, 0), new(0, 0, 70), new(42.43f, 0, 112.43f), new(42.43f, 0, 192.43f), new(0, 0, 234.86f)];

    [Fact]
    public void EveryBowOfATripIsOnTheSameSideAndTheSideDiffersFromTripToTrip()
    {
        var maps = Walking(LongZigzag);
        var sides = new HashSet<int>();
        for (var seed = 1; seed <= 30; seed++)
        {
            var way = All(Plan(maps, OnFoot(LongZigzag[0], LongZigzag[^1]), new TripVariation(seed)));
            var bows = Enumerable.Range(1, LongZigzag.Length - 1).Select(i => Bow(way, LongZigzag[i - 1], LongZigzag[i])).Where(b => MathF.Abs(b) > 0.5f).ToList();
            Assert.True(bows.Count >= 3, $"seed {seed}: only {bows.Count} stretches bowed");
            Assert.Single(bows.Select(MathF.Sign).Distinct());
            sides.Add(MathF.Sign(bows[0]));
        }
        Assert.Equal(2, sides.Count);
    }

    [Fact]
    public void ARePlanOfTheTripKeepsTheSideItsFirstBowTook()
    {
        // The first plan: room on the left only (going +z, left is -x), so the bow goes left. Further along the room is wider on
        // the right; a plan of a new trip would bow right there, a re-plan of this trip bows left again (where it has room).
        var start = new Vector3(0, 0, 0);
        var end = new Vector3(0, 0, 200);
        var first = Walking(start, end);
        first.Room = (_, _) => new SideRoom(20, 0.4f);
        var later = Walking(new Vector3(0, 0, 60), end);
        later.Room = (_, _) => new SideRoom(3, 20);
        for (var seed = 1; seed <= 10; seed++)
        {
            var r = OnFoot(start, end);
            var trip = new Trip(r, seed, openAhead: null);
            var plan = Plan(first, r, trip.Variation);
            Assert.True(Bow(All(plan), start, end) > 1f);
            Assert.Equal(1, plan.BowSide);
            trip.Planned(plan, 0);
            Assert.Equal(1, trip.Variation.BowSide);

            var again = OnFoot(new Vector3(0, 0, 60), end);
            Assert.True(Bow(All(Plan(later, again, new TripVariation(seed))), again.From, end) < -1f, $"seed {seed}: a new trip bows right there");
            var replanned = Plan(later, again, trip.Variation);
            Assert.True(Bow(All(replanned), again.From, end) > 1f, $"seed {seed}: the re-plan didn't keep the left side");
            trip.Planned(replanned, 1);
            Assert.Equal(1, trip.Variation.BowSide);
        }
        // The side goes into the replay, and a replay with it bows the same way.
        var kept = new TripVariation(4) { BowSide = -1 };
        var replay = TripReplay.Read(TripReplay.Arguments(132, OnFoot(start, end), kept, null).Split(' '));
        Assert.Equal(kept, replay.Variation);
        Assert.Contains("--bow-side right", TripReplay.Arguments(132, OnFoot(start, end), kept, null));
    }

    [Fact]
    public void TheSameSeedGivesTheSameBowsAndExactModeNone()
    {
        var maps = Walking(LongZigzag);
        var r = OnFoot(LongZigzag[0], LongZigzag[^1]);
        Assert.Equal(All(Plan(maps, r, new TripVariation(7))), All(Plan(maps, r, new TripVariation(7))));
        Assert.NotEqual(All(Plan(maps, r, new TripVariation(7))), All(Plan(maps, r, new TripVariation(8))));
        var exact = All(Plan(maps, r, TripVariation.ExactMode));
        foreach (var seed in new[] { 0, 7, 99 })
            Assert.Equal(exact, All(Plan(maps, r, new TripVariation(seed, Exact: true))));
        // Exact mode keeps every stretch straight (the corners still get their arcs).
        Assert.All(Enumerable.Range(1, LongZigzag.Length - 1), i => Assert.Equal(0f, Bow(exact, LongZigzag[i - 1], LongZigzag[i]), 3));
    }

    [Fact]
    public void ALongGroundBowKeepsItsChordsShortSoTheClearanceHoldsAllAlong()
    {
        // 300 yalms on foot: the bow is made of chords of about 6 yalms (the clearance is checked where they meet and halfway).
        var end = new Vector3(0, 0, 300);
        var way = All(Plan(Walking(Start, end), OnFoot(Start, end), new TripVariation(4)));
        Assert.True(way.Count >= 50, $"{way.Count} points");
        for (var i = 1; i < way.Count; i++) Assert.True(Vector3.Distance(way[i - 1], way[i]) <= 6.1f, $"a chord of {Vector3.Distance(way[i - 1], way[i]):0.0}");
    }

    [Fact]
    public void AStretchUnder30YalmsIsNotBowed()
    {
        var end = new Vector3(0, 0, 29.5f);
        for (var seed = 1; seed <= 20; seed++)
            Assert.Equal(new[] { Start, end }, All(Plan(Walking(Start, end), OnFoot(Start, end), new TripVariation(seed))));
    }

    [Theory]
    [InlineData(LinkKind.Jump)]
    [InlineData(LinkKind.Door)]
    [InlineData(LinkKind.WalkOver)]
    public void TheStretchesToAndFromACrossingStayStraight(LinkKind kind)
    {
        // 60-yalm stretches; the crossing from corner 2 to corner 3; the last stretch is free and bows.
        Vector3[] way = [new(0, 0, 0), new(0, 0, 60), new(0, 0, 120), new(0, 0, 123), new(0, 0, 183), new(0, 0, 243)];
        var maps = new OpenMaps { WalkAnswer = (_, _) => new GroundPath(PathEnd.Complete, way, polygons: 9, links: [new(2, 5u, kind)]) };
        var bowedLast = 0;
        for (var seed = 1; seed <= 10; seed++)
        {
            var points = All(Plan(maps, OnFoot(way[0], way[^1]), new TripVariation(seed)));
            for (var i = 1; i <= 4; i++) Assert.Equal(0f, Bow(points, way[i - 1], way[i]), 3);
            if (MathF.Abs(Bow(points, way[4], way[5])) > 1f) bowedLast++;
        }
        Assert.True(bowedLast > 5, $"the free stretch bowed {bowedLast} times");
    }

    [Fact]
    public void AnExactEndsLastStretchStaysStraight()
    {
        var maps = Walking(LongZigzag);
        var r = OnFoot(LongZigzag[0], LongZigzag[^1]) with { PreciseEnd = true, Range = 0.3f };
        for (var seed = 1; seed <= 10; seed++)
        {
            var points = All(Plan(maps, r, new TripVariation(seed)));
            Assert.Equal(LongZigzag[^2], points[^2]);
            Assert.Equal(LongZigzag[^1], points[^1]);
        }
    }

    [Fact]
    public void TheStretchesToAndFromALinkStayStraight()
    {
        // A lift 160 yalms along; a walk on each floor with two corners, a quarter and half way, out to the side: the walk to the
        // holder has its run-up (the corner starting its last stretch) kept and the stretches touching it straight, its first
        // stretch free; out from the landing the first stretch stays straight, the later ones are free.
        var holder = new Vector3(0, 0, 160);
        var landing = new Vector3(0, 90, 165);
        var goal = new Vector3(0, 90, 325);
        var lift = new NavLink(131092, 128, LinkTableKind.Lift, new LinkHolder(LinkTrigger.Npc, 1003597), holder, landing, 131092, 0, 0, 0, Array.Empty<uint>(), false, 0, false, 0, "");
        static Vector3[] Way(Vector3 a, Vector3 b) => [a, Vector3.Lerp(a, b, 0.25f) + new Vector3(10, 0, 0), Vector3.Lerp(a, b, 0.5f) + new Vector3(10, 0, 0), b];
        var maps = new OpenMaps
        {
            WalkAnswer = (a, b) => (a.Y > 50) != (b.Y > 50)
                ? new GroundPath(PathEnd.Unreachable, [a, a + new Vector3(1, 0, 0)], polygons: 1)
                : new GroundPath(PathEnd.Complete, Way(a, b), polygons: 4),
        };
        var r = OnFoot(Start, goal);
        var into = Way(Start, holder);
        var outOf = Way(landing, goal);
        int firstBowed = 0, laterBowed = 0;
        for (var seed = 1; seed <= 10; seed++)
        {
            var plan = Plan(maps, r, new TripVariation(seed), lift);
            Assert.Equal(RouteKind.Links, plan.Kind);
            var walks = plan.Legs.Where(l => l.Kind == LegKind.Walk).ToList();
            Assert.Equal(2, walks.Count);
            var before = walks[0].Points;
            var after = walks[1].Points;
            // Into the holder: its run-up corner as found, the stretch to it and on to the holder straight.
            Assert.Equal(holder, before[^1]);
            Assert.Equal(into[2], before[^2]);
            Assert.Equal(0f, Bow(before, into[1], into[2]), 3);
            // Out from the landing: straight to the first corner (its arc may start a little before it).
            Assert.Equal(landing, after[0]);
            Assert.Equal(0f, Bow(after, outOf[0], outOf[1]), 3);
            if (MathF.Abs(Bow(before, into[0], into[1])) > 0.5f) firstBowed++;
            if (MathF.Abs(Bow(after, outOf[2], outOf[3])) > 0.5f) laterBowed++;
        }
        // The free stretches do bow.
        Assert.True(firstBowed > 5, $"the free stretch to the lift bowed {firstBowed} times");
        Assert.True(laterBowed > 5, $"the free stretch from the lift bowed {laterBowed} times");
    }

    [Fact]
    public void AFlightKeepsItsTakeOffCornersAndItsLandingApproachStraight()
    {
        // From the ground: up into the air, a long flight of four 100-yalm stretches, down to the hover over the landing.
        Vector3[] air = [new(0, 30, 0), new(0, 30, 100), new(70.71f, 30, 170.71f), new(70.71f, 30, 270.71f), new(0, 30, 341.42f)];
        var maps = Flying(air);
        maps.Floor = _ => 0f;
        var r = new TripRequest(new Vector3(0, 0, -10), air[^1] with { Y = 0 }, 1f, MayFly: true, MayMount: true, Mounted: false, Flying: false, Diving: false)
            // The given flight map flies the same way wherever it is asked to: the landing stays the flight's own end.
            { ExactLanding = true };
        var middle = 0;
        for (var seed = 1; seed <= 10; seed++)
        {
            var flight = Plan(maps, r, new TripVariation(seed)).Legs[0];
            Assert.Equal(LegKind.Fly, flight.Kind);
            // The take-off (the forward one's corners where it fits) and the first flight direction as found; the last stretch to the
            // landing's corner and its hover.
            var takeOff = flight.Ramp?.End ?? 1;
            Assert.Equal(r.From, flight.Points[0]);
            Assert.Equal(new[] { air[0], air[1] }, flight.Points.Skip(takeOff).Take(2));
            Assert.All(Enumerable.Range(1, takeOff), i => Assert.Contains(i, flight.Pinned));
            Assert.Equal(air[^1] with { Y = TripPlanner.Hover }, flight.Points[^1]);
            Assert.Equal(air[^1], flight.Points[^2]);
            // The stretch on from the first flight direction's corner and the final approach stay straight.
            Assert.Equal(0f, Bow(flight.Points, air[1], air[2]), 3);
            Assert.Equal(0f, Bow(flight.Points, air[3], air[4]), 3);
            // The stretch in the middle may bow (between its corner arcs).
            if (MathF.Abs(Bow(flight.Points, air[2], air[3])) > 1f) middle++;
        }
        Assert.True(middle > 5, $"the free flight stretch bowed {middle} times");
    }

    [Fact]
    public void AFlightsStretchesIntoAndOutOfWaterStayStraight()
    {
        // Air, then down under water and along it, then up again: the stretches touching the surface crossings stay.
        AirPoint[] path =
        [
            new(new(0, 30, 0), AirMedium.Air), new(new(0, 30, 10), AirMedium.Air), new(new(0, 30, 60), AirMedium.Air),
            new(new(0, 30, 120), AirMedium.Air), new(new(0, -5, 160), AirMedium.Water), new(new(0, -5, 240), AirMedium.Water),
            new(new(0, -5, 320), AirMedium.Water), new(new(0, 30, 360), AirMedium.Air), new(new(0, 30, 420), AirMedium.Air),
        ];
        var maps = new OpenMaps { FlyAnswer = (_, _) => new AirPath(AirEnd.Complete, AirReason.None, path, 0, path.Length) };
        var r = InTheAir(path[0].Position, path[^1].Position) with { Diving = false };
        for (var seed = 1; seed <= 10; seed++)
        {
            var flight = Assert.Single(Plan(maps, r, new TripVariation(seed)).Legs);
            foreach (var (from, to) in new[] { (3, 4), (4, 5), (6, 7), (7, 8) })
            {
                Assert.Contains(path[from].Position, flight.Points);
                Assert.Equal(0f, Bow(flight.Points, path[from].Position, path[to].Position), 3);
            }
        }
    }

    /// <summary>On a real small map: open ground with crates; every bowed way is walkable and every point keeps the clearance.</summary>
    [Fact]
    public void OnARealMapEveryBowIsOnWalkableGroundAndKeepsOffTheWalls()
    {
        var settings = GroundSettings.Game with { TileCells = 200, MaxEdgeLength = 0 };
        var scene = new ZoneScene.Builder()
            .Floor(-10, -10, 130, 130, 0)
            .Block(new Vector3(20, 0, 40), new Vector3(24, 2, 44))
            .Block(new Vector3(56, 0, 10), new Vector3(60, 3, 70))
            .Block(new Vector3(8, 0, 80), new Vector3(50, 2, 84))
            .Build();
        using var ground = new GroundMap(settings);
        var builder = new GroundTileBuilder(settings);
        foreach (var tile in GroundTileBuilder.TilesToBuild(scene, settings)) ground.Add(builder.Build(scene, tile));
        var maps = new RealGround(ground);
        var bowed = 0;
        foreach (var (from, to) in new[] { (new Vector3(5, 0, 5), new Vector3(5, 0, 115)), (new Vector3(5, 0, 60), new Vector3(110, 0, 60)), (new Vector3(30, 0, 100), new Vector3(100, 0, 5)) })
            for (var seed = 1; seed <= 8; seed++)
            {
                var plan = Plan(maps, OnFoot(from, to), new TripVariation(seed));
                var exact = All(Plan(maps, OnFoot(from, to), TripVariation.ExactMode));
                var way = All(plan);
                Assert.True(ground.GroundPathClear(way), $"seed {seed}: {string.Join(" ", way)} can't be walked");
                foreach (var p in way.Where(p => !exact.Contains(p)))
                {
                    var room = ground.WallDistance(p, 1f);
                    Assert.NotNull(room);
                    Assert.True(room.Value.Distance >= Bows.GroundClearance(maps) - 0.01f, $"seed {seed}: {p} is {room.Value.Distance:0.00} from the map's edge");
                }
                if (way.Count > exact.Count + 4) bowed++;
            }
        Assert.True(bowed > 10, $"only {bowed} of 24 ways bowed");
    }

    private sealed class RealGround(GroundMap ground) : ITripMaps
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

    /// <summary>The height of a ridge running across the way at z 50, 5 yalms high, sloping down to 0 at z 0 and z 100.</summary>
    private static float Ridge(Vector3 p) => 5f * (1f - MathF.Abs(p.Z - 50f) / 50f);

    /// <summary>The ridge as a real map (60 yalms wide), with a deck 2.5 yalms over its top when asked.</summary>
    private static GroundMap RidgeMap(bool deck)
    {
        var builder = new ZoneScene.Builder();
        var up = builder.Mesh(new[] { new Vector3(-30, 0, 0), new Vector3(30, 0, 0), new Vector3(30, 5, 50), new Vector3(-30, 5, 50) }, new[] { 0, 2, 1, 0, 3, 2 });
        var down = builder.Mesh(new[] { new Vector3(-30, 5, 50), new Vector3(30, 5, 50), new Vector3(30, 0, 100), new Vector3(-30, 0, 100) }, new[] { 0, 2, 1, 0, 3, 2 });
        builder.Place(up, Matrix4x4.Identity, origin: ColliderOrigin.Terrain);
        builder.Place(down, Matrix4x4.Identity, origin: ColliderOrigin.Terrain);
        if (deck) builder.Block(new Vector3(-30, 7.5f, 30), new Vector3(30, 7.8f, 70));
        var settings = GroundSettings.Game with { TileCells = 200, MaxEdgeLength = 0 };
        var ground = new GroundMap(settings);
        var tiles = new GroundTileBuilder(settings);
        var scene = builder.Build();
        foreach (var tile in GroundTileBuilder.TilesToBuild(scene, settings)) ground.Add(tiles.Build(scene, tile));
        return ground;
    }

    /// <summary>
    /// A long stretch over a ridge far higher than the line between its ends (2.5 yalms or more at its middle) bows like one on the flat,
    /// every point on the ridge's own ground and the way walkable; with a deck over the ridge's top no point goes up onto it.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AStretchOverUnevenGroundBowsOnItsOwnGround(bool deck)
    {
        using var ground = RidgeMap(deck);
        var maps = new RealGround(ground);
        var from = new Vector3(0, Ridge(new(0, 0, 5)), 5);
        var to = new Vector3(0, Ridge(new(0, 0, 95)), 95);
        // The way's first stretch runs over the ridge's top: its middle lies far more than 1.5 yalms under the ground there.
        var corners = ground.FindPath(from, to).Corners;
        var (a, b) = (corners[0], corners[1]);
        var middle = (a + b) / 2;
        Assert.True(Ridge(middle) - middle.Y > 2.5f && Vector3.Distance(a, b) > 60, string.Join(" ", corners));
        var bowed = 0;
        for (var seed = 1; seed <= 8; seed++)
        {
            var way = All(Plan(maps, OnFoot(from, to), new TripVariation(seed)));
            Assert.True(ground.GroundPathClear(way), $"seed {seed}: {string.Join(" ", way)} can't be walked");
            foreach (var p in way) Assert.True(MathF.Abs(p.Y - Ridge(p)) <= 0.35f, $"seed {seed}: {p} isn't on the ridge ({Ridge(p):0.00})");
            if (MathF.Abs(Bow(way, a, b)) >= 0.99f * Bows.LeastShare * Vector3.Distance(a, b) - 0.01f) bowed++;
        }
        Assert.True(bowed >= 6, $"only {bowed} of 8 ways bowed");
    }

    /// <summary>
    /// In random worlds of blocks, flights along random zigzags of long free legs: every bowed flight stays in free air on the
    /// flight map and holds against the zone's own triangles; some stretches bow.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void InRandomWorldsEveryFlightBowIsInFreeAir(int seed)
    {
        var random = new Random(seed);
        var world = new ZoneScene.Builder().Floor(0, 0, 300, 300, 0);
        for (var i = 0; i < 40; i++)
        {
            float x = random.Next(0, 290), z = random.Next(0, 290), y = random.Next(0, 3) == 0 ? random.Next(4, 20) : 0;
            float w = random.Next(2, 24), d = random.Next(2, 24), h = random.Next(2, 40);
            world.Block(new Vector3(x, y, z), new Vector3(x + w, y + h, z + d));
        }
        var scene = world.Build();
        var air = AirMapBuilder.Build(scene);
        var proof = new AirProof(scene);
        var bowed = 0;
        for (var i = 0; i < 30; i++)
        {
            if (Zigzag(air, random) is not { } way) continue;
            var maps = new OpenMaps
            {
                FlyAnswer = (_, _) => new AirPath(AirEnd.Complete, AirReason.None, way.Select(p => new AirPoint(p, AirMedium.Air)).ToArray(), 0, way.Count),
                ClearAir = air.Clear,
            };
            var plan = Plan(maps, InTheAir(way[0], way[^1]), new TripVariation(seed * 100 + i));
            var points = Assert.Single(plan.Legs).Points;
            var exact = Assert.Single(Plan(maps, InTheAir(way[0], way[^1]), TripVariation.ExactMode).Legs).Points;
            for (var p = 1; p < points.Count; p++)
                Assert.True(air.Clear(points[p - 1], points[p]) || OnTheWay(way, points[p - 1], points[p]),
                    $"seed {seed}: {points[p - 1]} -> {points[p]} leaves the free air");
            var check = proof.Check(points.Skip(1).ToList());
            Assert.Equal(0, check.Crossings);
            Assert.Equal(0, check.UnderGround);
            if (points.Count > exact.Count + 4) bowed++;
        }
        Assert.True(bowed > 0, $"seed {seed}: no bow fitted anywhere");
    }

    private static bool OnTheWay(List<Vector3> way, Vector3 a, Vector3 b)
    {
        for (var i = 1; i < way.Count; i++)
            if (ToSegment(a, way[i - 1], way[i]) < 0.01f && ToSegment(b, way[i - 1], way[i]) < 0.01f) return true;
        return false;
    }

    private static float ToSegment(Vector3 p, Vector3 a, Vector3 b)
    {
        var ab = b - a;
        var t = Math.Clamp(Vector3.Dot(p - a, ab) / MathF.Max(ab.LengthSquared(), 1e-8f), 0f, 1f);
        return Vector3.Distance(p, a + ab * t);
    }

    /// <summary>A zigzag of six free points 40 to 100 yalms apart, each leg in free air; null when none is found quickly.</summary>
    private static List<Vector3>? Zigzag(AirMap air, Random random)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var start = new Vector3(random.NextSingle() * 300, 10 + random.NextSingle() * 40, random.NextSingle() * 300);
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

    public enum Moving { Running, Riding, Flying }

    private static float Speed(Moving how) => how switch { Moving.Running => 6f, Moving.Riding => 12f, _ => 20f };

    /// <summary>A flight of four long stretches with gentle bends, after its two first corners.</summary>
    private static readonly Vector3[] LongFlight =
        [new(0, 30, 0), new(0, 30, 20), new(0, 30, 120), new(50, 30, 206.6f), new(50, 30, 306.6f), new(0, 35, 393.2f)];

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
                var step = flying ? new Vector3(dir.X * MathF.Cos(o.Pitch), MathF.Sin(o.Pitch), dir.Z * MathF.Cos(o.Pitch)) : new Vector3(dir.X, 0, dir.Z);
                At += step * (Speed(how) * (float)dt);
                Facing = o.Heading;
            }
            T += dt;
        }
    }

    [Theory]
    [InlineData(Moving.Running, 30)]
    [InlineData(Moving.Running, 60)]
    [InlineData(Moving.Riding, 30)]
    [InlineData(Moving.Riding, 60)]
    [InlineData(Moving.Flying, 30)]
    [InlineData(Moving.Flying, 60)]
    public void TheCharacterFollowsABowedWayWithoutStoppingDoublingBackOrLeavingIt(Moving how, int framesPerSecond)
    {
        var flying = how == Moving.Flying;
        var maps = flying ? Flying(LongFlight) : Walking(LongZigzag);
        var r = how switch
        {
            Moving.Running => OnFoot(LongZigzag[0], LongZigzag[^1]),
            Moving.Riding => Riding(LongZigzag[0], LongZigzag[^1]),
            _ => InTheAir(LongFlight[0], LongFlight[^1]),
        };
        foreach (var seed in new[] { 3, 8 })
        {
            var plan = Plan(maps, r, new TripVariation(seed));
            var way = Assert.Single(plan.Legs).Points;
            Assert.True(way.Count > (flying ? LongFlight.Length + 6 : LongZigzag.Length + 6), "nothing was bowed");
            var trip = new Trip(r, seed, openAhead: null);
            var rider = new Rider(r.From, Heading.Of(way[flying ? 2 : 1] - way[0]), how);
            trip.Planned(plan, 0);
            var dt = 1.0 / framesPerSecond;
            for (var i = 0; i < 120 * framesPerSecond && !trip.Over; i++) rider.Step(trip, dt);
            Assert.Equal(TripPhase.Done, trip.Phase);
            var gone = 0f;
            var moving = false;
            foreach (var (at, order, phase) in rider.Frames)
            {
                var (beside, along) = Nearest(way, at, flying);
                Assert.True(beside <= (flying ? 1.2f : 0.4f), $"{how} at {framesPerSecond} fps, seed {seed}: {beside:0.00} yalms off the way at {at}");
                Assert.True(along >= gone - 0.05f, $"{how} at {framesPerSecond} fps, seed {seed}: went back from {gone:0.00} to {along:0.00} at {at}");
                gone = MathF.Max(gone, along);
                // Once under way it never stops (until it is there).
                var under = phase is TripPhase.Walk or TripPhase.Cruise;
                if (under && moving && along < Length(way) - 3f) Assert.True(order.Move, $"{how}: stopped at {at}");
                moving = under && order.Move;
            }
            Assert.True(gone > Length(way) - 3f, $"{how}: only {gone:0.0} of {Length(way):0.0} yalms gone");
        }
    }

    [Fact]
    public void ThePlansLengthAndTimeCountTheBows()
    {
        var maps = Walking(LongZigzag);
        var r = OnFoot(LongZigzag[0], LongZigzag[^1]);
        var exact = Plan(maps, r, TripVariation.ExactMode);
        var bowed = Plan(maps, r, new TripVariation(5));
        var extra = Assert.Single(bowed.Legs).Length - Assert.Single(exact.Legs).Length;
        Assert.True(extra > 0.05f, $"the bows added {extra:0.000} yalms");
        // Running at 6 yalms a second: the extra length's time, no more.
        Assert.Equal(extra / 6f, bowed.Seconds - exact.Seconds, 2);
        // The candidate keeps the seconds it was scored with (the plain corners, the same as exact mode's); the log line names
        // the shaped way's time beside it.
        Assert.Equal(exact.Candidates[exact.Chosen].Seconds, bowed.Candidates[bowed.Chosen].Seconds, 3);
        Assert.Equal(MathF.Abs(bowed.Seconds - bowed.Candidates[bowed.Chosen].Seconds) >= 0.05f,
            RouteChoice.Line(bowed).Contains(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"taken as shaped: {bowed.Seconds:0.0} s")));
        // Riding round two square bends, the arcs cut the corners by more: the shaped time is named.
        Vector3[] square = [new(0, 0, 0), new(0, 0, 60), new(60, 0, 60), new(60, 0, 120)];
        var ridden = Plan(Walking(square), Riding(square[0], square[^1]), new TripVariation(5));
        Assert.True(ridden.Candidates[ridden.Chosen].Seconds - ridden.Seconds >= 0.05f, $"{ridden.Candidates[ridden.Chosen].Seconds} against {ridden.Seconds}");
        Assert.Contains(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"taken as shaped: {ridden.Seconds:0.0} s"), RouteChoice.Line(ridden));
    }

    [Fact]
    public void AWalkOffsEdgeFollowsItsCornerWhenBowsAddPointsBeforeIt()
    {
        // A long walk to a ledge's edge, then down 2 yalms and on: the edge and the corners either side of it are pinned, the long
        // stretches before them bow. The walk-off's index must still name the edge (Sprint and the check of the edge read it).
        Vector3[] corners = [Start, new(0, 0, 100), new(0, 0, 200), new(0, 0, 202), new(0, -2, 204), new(0, -2, 210)];
        var leg = new TripLeg(LegKind.Walk, corners, Drop: 3) { Pinned = new HashSet<int> { 2, 3, 4 } };
        var plan = new TripPlan([leg], false, "", null);
        var bowed = 0;
        for (var seed = 1; seed <= 20; seed++)
        {
            var shaped = Assert.Single(HumanisingPass.Run(new OpenMaps(), plan, new TripVariation(seed)).Legs);
            if (shaped.Points.Count > corners.Length) bowed++;
            Assert.Equal(corners[3], shaped.Points[shaped.Drop]);
            Assert.Equal(corners[4], shaped.Points[shaped.Drop + 1]);
        }
        Assert.True(bowed > 0, "no seed bowed the stretches before the edge");
    }

    private static float Length(IReadOnlyList<Vector3> way)
    {
        var sum = 0f;
        for (var i = 1; i < way.Count; i++) sum += Vector3.Distance(way[i - 1], way[i]);
        return sum;
    }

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
