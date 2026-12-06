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
/// Long flights cruise a little higher: one raise of 3 to 15 yalms per trip, kept when the trip plans again, ramped in after the
/// take-off and out before the landing, limited by the free height over each piece and smooth where it has to give way, every
/// raised piece in free air; short flights, dives and exact mode as they were; the mount flies it without stopping.
/// </summary>
public class NavCruiseHeightTests
{
    /// <summary>Open sky: the flight as given, room above every line as told (plenty unless told), every line clear unless told.</summary>
    private sealed class Sky : ITripMaps
    {
        public Func<Vector3, Vector3, AirPath> FlyAnswer = AirPaths.Straight;
        public Func<Vector3, Vector3, float?> Room = (_, _) => 60f;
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
        public float? FreeHeight(Vector3 from, Vector3 to) => Room(from, to);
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
    public void TheRaiseIsInsideItsBandAndTheSameForEveryPlanOfATrip()
    {
        var maps = Flying(Level);
        var r = InTheAir(Level[0], Level[^1]);
        var raises = new HashSet<float>();
        for (var seed = 1; seed <= 30; seed++)
        {
            var trip = new Trip(r, seed, openAhead: null);
            var plan = Plan(maps, r, trip.Variation);
            Assert.NotNull(plan.Raise);
            var raise = plan.Raise.Value;
            Assert.InRange(raise, CruiseHeight.Least, CruiseHeight.Most);
            raises.Add(raise);
            var way = Flight(plan);
            // The middle of a long level flight cruises the whole raise higher, no point higher than that.
            Assert.Equal(30 + raise, way.Max(p => p.Y), 2);
            // The first corners (where the trip starts, the flight's start, its first direction) and the end keep their heights.
            Assert.Equal(new[] { Level[0], Level[0], Level[1] }, way.Take(3));
            Assert.Equal(Level[^1], way[^1]);
            trip.Planned(plan, 0);
            Assert.Equal(raise, trip.Variation.Raise);

            // Planned again from 150 yalms along, where the mount cruises the whole raise higher: the flight map's new line starts at
            // the mount and runs straight down to the goal's height (as its search does). The same raise, and no second one on top:
            // the profile starts at the height the mount has, the middle cruises the raise above the lowest line, nothing higher.
            var on = new Vector3(30, 30 + raise, 150);
            Vector3[] onward = [on, new(31, 30, 151), new(80, 30, 200), Level[4], Level[5]];
            var total = Length(onward);
            var gone = 0f;
            for (var k = 1; k < onward.Length; k++)
            {
                gone += Vector3.Distance(onward[k - 1], onward[k]);
                onward[k].Y = 30 + raise * (1 - gone / total);
            }
            var later = Flying(onward);
            var again = Plan(later, InTheAir(on, Level[^1]), trip.Variation with { RaisedBy = raise });
            Assert.Equal(raise, again.Raise);
            var flown = Flight(again);
            Assert.True(flown.Max(p => p.Y) <= 30 + raise + 0.05f, $"climbed to {flown.Max(p => p.Y) - 30:0.00} over the lowest line (raise {raise:0.00})");
            // (Within half a yalm: how high the new line still lies is measured along it.)
            Assert.All(flown.Where(p => p.Z > 300 && p.Z < 380), p => Assert.True(MathF.Abs(p.Y - 30 - raise) < 0.5f, $"{p.Y - 30:0.00} over the lowest line at {p} (raise {raise:0.00})"));
            // It never dips on the way: from the start to the middle no point is more than a yalm under the start.
            Assert.All(flown.Where(p => p.Z < 300), p => Assert.True(p.Y >= on.Y - 1f, $"dipped to {p.Y:0.00} at {p}"));
        }
        Assert.True(raises.Count > 20, $"only {raises.Count} different raises in 30 trips");
        // A kept raise goes into the replay and comes back from it.
        var kept = new TripVariation(5) { Raise = 7.25f };
        var logged = TripReplay.Arguments(132, r, kept, null);
        Assert.Contains("--raise 7.25", logged);
        Assert.Equal(kept, TripReplay.Read(logged.Split(' ')).Variation);
    }

    [Fact]
    public void AnInAirRePlanMeasuresHowHighItsNewLineStillLiesInsteadOfTakingItToFallEvenly()
    {
        // Planned again from 150 yalms along, cruising the whole raise higher; the flight map's new line drops back to the lowest line at
        // once and stays there. Its middle cruises the whole raise above the lowest line, as before the re-plan, not less.
        var raise = 10f;
        var on = new Vector3(30, 30 + raise, 150);
        Vector3[] onward = [on, new(31, 30, 151), new(80, 30, 200), Level[4], Level[5]];
        var flown = Flight(Plan(Flying(onward), InTheAir(on, Level[^1]), new TripVariation(3) { Raise = raise, RaisedBy = raise }));
        Assert.True(flown.Max(p => p.Y) <= 30 + raise + 0.05f, $"climbed to {flown.Max(p => p.Y) - 30:0.00} over the lowest line");
        Assert.All(flown.Where(p => p.Z > 260 && p.Z < 380), p => Assert.True(MathF.Abs(p.Y - 30 - raise) < 0.5f, $"{p.Y - 30:0.00} over the lowest line at {p}"));
    }

    [Fact]
    public void ATripCruisingRaisedHandsOnHowHighAboveTheLowestLineItIs()
    {
        var maps = Flying(Level);
        var r = InTheAir(Level[0], Level[^1]);
        var trip = new Trip(r, seed: 5, openAhead: null);
        var plan = Plan(maps, r, trip.Variation);
        var raise = plan.Raise!.Value;
        Assert.Null(trip.Variation.RaisedBy);
        var rider = new Rider(r.From, 0);
        trip.Planned(plan, 0);
        // Halfway along the long middle stretch the mount cruises the whole raise higher, and says so for a re-plan from there.
        for (var i = 0; i < 60 * 30 && rider.At.Z < 300 && !trip.Over; i++) rider.Step(trip, 1 / 30.0);
        Assert.Equal(TripPhase.Cruise, trip.Phase);
        Assert.Equal(raise, trip.Variation.RaisedBy!.Value, 1);
        // The replay carries it.
        var logged = TripReplay.Arguments(132, r, trip.Variation, null);
        Assert.Contains("--raised-by", logged);
        Assert.Equal(trip.Variation.RaisedBy!.Value, TripReplay.Read(logged.Split(' ')).Variation.RaisedBy!.Value, 2);
    }

    [Fact]
    public void AShortFlightRisesSteeperButNeverPastTheMountsClimb()
    {
        // 130 yalms: too short for two ramps at 1 in 5, so one hump at up to 1 in 3: a 15-yalm raise reaches over 9 yalms (at 1 in 5
        // it could reach 7.6 at most). With a measured climb of only 12 degrees the hump is held to 0.6 of that climb's slope.
        Vector3[] shortWay = [new(0, 30, 0), new(0, 30, 15), new(0, 30, 145)];
        var r = InTheAir(shortWay[0], shortWay[^1]);
        var variation = new TripVariation(1) { Raise = 15f };
        var high = Flight(Plan(Flying(shortWay), r, variation));
        Assert.True(high.Max(p => p.Y) - 30 > 9f, $"only {high.Max(p => p.Y) - 30:0.00} yalms up");
        AssertClimbs(high, 18.5f);
        var gentle = Flight(Plan(Flying(shortWay), r, variation, new TripTimeModel { ClimbDegrees = 12f }));
        Assert.True(gentle.Max(p => p.Y) > 30.5f, "nothing was raised");
        AssertClimbs(gentle, MathF.Atan(0.6f * MathF.Tan(12 * MathF.PI / 180)) * 180 / MathF.PI + 0.5f);
        // The replay carries a measured climb.
        var times = new TripTimeModel { ClimbDegrees = 12f };
        var logged = TripReplay.Arguments(5, r, variation, null, times);
        Assert.Contains("climb=12", logged);
        Assert.Equal(12f, TripReplay.Read(logged.Split(' ')).Times.ClimbDegrees);
    }

    [Fact]
    public void ARaisedPieceThatWouldClimbPastTheMountsClimbIsNotRaisedThere()
    {
        // The flight map's line already climbs at 25 degrees over its middle stretch; a 30-degree climb leaves no room to ramp up
        // on top of it there. Every raised piece climbs no steeper than the climb (or the piece as found) and the arcs' limit.
        var climbing = new Vector3[] { new(0, 30, 0), new(0, 30, 20), new(0, 30, 120), new(0, 30 + 100 * MathF.Tan(25 * MathF.PI / 180), 220), new(0, 30 + 100 * MathF.Tan(25 * MathF.PI / 180), 420) };
        var r = InTheAir(climbing[0], climbing[^1]);
        for (var seed = 1; seed <= 6; seed++)
        {
            var plan = Plan(Flying(climbing), r, new TripVariation(seed));
            var way = Flight(plan);
            for (var i = 1; i < way.Count; i++)
            {
                var (a, b) = (way[i - 1], way[i]);
                var across = Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));
                var rise = b.Y - a.Y;
                Assert.True(rise <= MathF.Max(MathF.Tan(30 * MathF.PI / 180) * across, 0) + 0.01f || rise <= MathF.Tan(25 * MathF.PI / 180) * across + 0.01f,
                    $"seed {seed}: {a} to {b} climbs at {MathF.Atan2(rise, across) * 180 / MathF.PI:0.0} degrees");
                Assert.True(MathF.Abs(rise) <= 0.85f * Vector3.Distance(a, b) + 0.01f);
            }
        }
    }

    /// <summary>No piece of a flight that was level climbs or dives steeper than <paramref name="degrees"/>.</summary>
    private static void AssertClimbs(IReadOnlyList<Vector3> way, float degrees)
    {
        for (var i = 1; i < way.Count; i++)
        {
            var across = Vector2.Distance(new(way[i - 1].X, way[i - 1].Z), new(way[i].X, way[i].Z));
            var angle = MathF.Atan2(MathF.Abs(way[i].Y - way[i - 1].Y), across) * 180 / MathF.PI;
            Assert.True(angle <= degrees, $"{way[i - 1]} to {way[i]} at {angle:0.0} degrees (at most {degrees:0.0})");
        }
    }

    [Fact]
    public void ShortFlightsDivesAndExactModeAreUnchanged()
    {
        // 95 yalms: no raise. Exact mode: none. A plan that can't be told the room above: none either.
        Vector3[] shortWay = [new(0, 30, 0), new(0, 30, 15), new(0, 30, 95)];
        var noRoom = Flying(shortWay);
        noRoom.Room = (_, _) => null;
        for (var seed = 1; seed <= 5; seed++)
        {
            var plan = Plan(Flying(shortWay), InTheAir(shortWay[0], shortWay[^1]), new TripVariation(seed));
            Assert.Null(plan.Raise);
            Assert.Equal(Flight(Plan(noRoom, InTheAir(shortWay[0], shortWay[^1]), new TripVariation(seed))), Flight(plan));
            Assert.All(Flight(plan), p => Assert.Equal(30f, p.Y));
        }
        var r = InTheAir(Level[0], Level[^1]);
        var exact = Plan(Flying(Level), r, new TripVariation(3, Exact: true));
        Assert.Null(exact.Raise);
        Assert.All(Flight(exact), p => Assert.Equal(30f, p.Y));

        // A dive (under water the whole way) keeps its heights.
        AirPoint[] water = [new(new(0, -10, 0), AirMedium.Water), new(new(0, -10, 20), AirMedium.Water), new(new(0, -10, 120), AirMedium.Water),
            new(new(80, -10, 200), AirMedium.Water), new(new(80, -10, 400), AirMedium.Water)];
        var sea = new Sky { FlyAnswer = (_, _) => new AirPath(AirEnd.Complete, AirReason.None, water, 0, water.Length) };
        var dive = Plan(sea, InTheAir(water[0].Position, water[^1].Position) with { Flying = false, Diving = true }, new TripVariation(3));
        Assert.All(Flight(dive), p => Assert.Equal(-10f, p.Y));
    }

    [Fact]
    public void AFlightThatLandsKeepsItsTakeOffAndItsLandingApproach()
    {
        var maps = Flying(Level);
        maps.Floor = _ => 0f;
        var r = new TripRequest(new Vector3(0, 0, -10), Level[^1] with { Y = 0 }, 1f, MayFly: true, MayMount: true, Mounted: false, Flying: false, Diving: false)
            // The given flight map flies the same way wherever it is asked to: the landing stays the flight's own end.
            { ExactLanding = true };
        for (var seed = 1; seed <= 10; seed++)
        {
            var flight = Plan(maps, r, new TripVariation(seed)).Legs[0];
            Assert.True(flight.Land);
            // The take-off (the forward one's corners where it fits) and the first flight direction as found.
            var takeOff = flight.Ramp?.End ?? 1;
            Assert.Equal(r.From, flight.Points[0]);
            Assert.Equal(new[] { Level[0], Level[1] }, flight.Points.Skip(takeOff).Take(2));
            Assert.All(Enumerable.Range(1, takeOff), i => Assert.Contains(i, flight.Pinned));
            Assert.Equal(Level[^1], flight.Points[^2]);
            Assert.Equal(Level[^1] with { Y = TripPlanner.Hover }, flight.Points[^1]);
            Assert.True(flight.Points.Max(p => p.Y) > 30 + CruiseHeight.Least - 0.01f);
        }
    }

    /// <summary>The raise at each point of a flight that was level at 30 yalms, and how far along it the point is.</summary>
    private static List<(float Along, float Lift)> Lifts(IReadOnlyList<Vector3> way)
    {
        var lifts = new List<(float, float)>();
        var along = 0f;
        for (var i = 0; i < way.Count; i++)
        {
            if (i > 0) along += Vector2.Distance(new(way[i - 1].X, way[i - 1].Z), new(way[i].X, way[i].Z));
            lifts.Add((along, way[i].Y - 30));
        }
        return lifts;
    }

    [Fact]
    public void UnderACeilingTheRaiseIsLimitedThereAndStaysSmooth()
    {
        // A ceiling over the long stretch from z = 250 to 300: 4 yalms of room above the flight there, plenty elsewhere. The
        // map's clear check holds the same ceiling.
        static bool Under(Vector3 p) => p.Z is >= 250 and <= 300 && p.X > 40;
        var maps = Flying(Level);
        maps.Room = (a, b) => Under(a) || Under(b) || Under((a + b) / 2) ? 4f : 60f;
        maps.ClearAir = (a, b) => Enumerable.Range(0, 11).Select(k => Vector3.Lerp(a, b, k / 10f)).All(p => !Under(p) || p.Y <= 34.01f);
        var r = InTheAir(Level[0], Level[^1]);
        var full = 0;
        for (var seed = 1; seed <= 20; seed++)
        {
            var plan = Plan(maps, r, new TripVariation(seed));
            var way = Flight(plan);
            var raise = plan.Raise!.Value;
            var lifts = Lifts(way);
            // Under the ceiling at most the room there; the raise not dropped for the whole flight.
            Assert.All(way.Where(Under), p => Assert.True(p.Y <= 34.01f, $"seed {seed}: {p} is above the ceiling's room"));
            if (raise > 6 && lifts.Max(l => l.Lift) > raise - 0.01f) full++;
            // Smooth: never steeper than the ramps and the give-way together, and no sawtooth (it rises, may dip once under the
            // ceiling and rise again, and falls: at most three turns between climbing and descending).
            var turns = 0;
            var direction = 0;
            for (var i = 1; i < lifts.Count; i++)
            {
                var run = lifts[i].Along - lifts[i - 1].Along;
                var rise = lifts[i].Lift - lifts[i - 1].Lift;
                if (run > 0.5f) Assert.True(MathF.Abs(rise) <= 0.4f * run + 0.05f, $"seed {seed}: climbs {rise:0.00} in {run:0.00} at {way[i]}");
                var now = rise > 0.02f ? 1 : rise < -0.02f ? -1 : 0;
                if (now == 0) continue;
                if (direction != 0 && now != direction) turns++;
                direction = now;
            }
            Assert.True(turns <= 3, $"seed {seed}: the height turns {turns} times");
            Assert.All(way.Zip(way.Skip(1)), piece => Assert.True(maps.ClearAir(piece.First, piece.Second)));
        }
        Assert.True(full > 5, $"only {full} flights reached their full raise away from the ceiling");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void InRandomWorldsEveryRaisedFlightIsInFreeAirAndEndsWhereItDid(int seed)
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
        var raised = 0;
        for (var i = 0; i < 25; i++)
        {
            if (Zigzag(air, random) is not { } way) continue;
            var maps = new Sky
            {
                FlyAnswer = (_, _) => new AirPath(AirEnd.Complete, AirReason.None, way.Select(p => new AirPoint(p, AirMedium.Air)).ToArray(), 0, way.Count),
                ClearAir = air.Clear,
                Room = air.FreeAbove,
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
            if (Length(points) > CruiseHeight.From && points.Max(p => p.Y) > exact.Max(p => p.Y) + 1f) raised++;
        }
        Assert.True(raised > 0, $"seed {seed}: no flight was raised");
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

    [Fact]
    public void ThePlansTimeCountsTheExtraLength()
    {
        var raised = Flying(Level);
        var flat = Flying(Level);
        flat.Room = (_, _) => null;
        var r = InTheAir(Level[0], Level[^1]);
        var up = Plan(raised, r, new TripVariation(6));
        var level = Plan(flat, r, new TripVariation(6));
        var extra = Length(Flight(up)) - Length(Flight(level));
        Assert.True(extra > 0.05f, $"the raise added {extra:0.000} yalms");
        // Flying at 20 yalms a second: the extra length's time, no more.
        Assert.Equal(extra / 20f, up.Seconds - level.Seconds, 2);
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
    public void TheMountFliesARaisedBowedArcedFlightWithoutStoppingOrDoublingBack(int framesPerSecond)
    {
        // Bends of 45 and 90 degrees between long stretches: arcs at the bends, bows on the stretches, the raise over it all.
        Vector3[] zigzag = [new(0, 30, 0), new(0, 30, 20), new(0, 30, 140), new(90, 30, 230), new(90, 30, 400), new(-60, 30, 400), new(-60, 30, 560)];
        var maps = Flying(zigzag);
        var r = InTheAir(zigzag[0], zigzag[^1]);
        foreach (var seed in new[] { 2, 7, 11 })
        {
            var plan = Plan(maps, r, new TripVariation(seed));
            var way = Flight(plan);
            Assert.True(way.Max(p => p.Y) >= 30 + CruiseHeight.Least - 0.01f, "nothing was raised");
            Assert.True(way.Count > zigzag.Length + 20, "no arcs or bows were made");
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
