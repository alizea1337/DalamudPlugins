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
/// Second routes: a second way on the ground (searched keeping away from the first way's line, or through a via point to one side)
/// and a second flight (through a waypoint to one side of the first) join the candidates; one is kept only when it is really another
/// way (at most about 60 % of it within 3 yalms of the first, 10 in the air) and inside the leeway, and the draw takes either. Searched
/// only after the first way exists, only where it can be drawn, within the plan's few seconds for extra searches.
/// </summary>
public class NavSecondRouteTests
{
    private static GroundMap Build(ZoneScene scene)
    {
        // The game's own tiles and polygon edges (a search steps between polygons, so their size matters here).
        var settings = GroundSettings.Game;
        var ground = new GroundMap(settings);
        var builder = new GroundTileBuilder(settings);
        foreach (var tile in GroundTileBuilder.TilesToBuild(scene, settings)) ground.Add(builder.Build(scene, tile));
        return ground;
    }

    /// <summary>The real ground map as the planner asks it, the search round a line included; no flight map.</summary>
    private sealed class GroundMaps(GroundMap ground) : ITripMaps
    {
        public TimeSpan TimeLeft = Timeout.InfiniteTimeSpan;
        /// <summary>The search round a line never answers (a map still working).</summary>
        public bool AvoidHangs;
        /// <summary>The search round a line comes back with the plain walk (as on a map whose polygons give it nothing else).</summary>
        public bool AvoidIgnoresLine;
        /// <summary>The search round a line throws (a fault in the map's code).</summary>
        public bool AvoidThrows;
        public int Avoided;
        /// <summary>Asking for the room beside a wall on this side of the pillar throws (+1 north, -1 south; 0: never).</summary>
        public int RoomThrowsOn;
        /// <summary>A walk to this point crosses a spot the trip got stuck at again and again (null: none).</summary>
        public Vector3? RepeatedOnTheWayTo;

        public Task<NavAnswer<GroundPath?>> Walk(Vector3 from, Vector3 to, CancellationToken cancel)
        {
            var path = ground.FindPath(from, to);
            if (path != null && RepeatedOnTheWayTo is { } spot && Vector3.Distance(spot, to) < 0.5f) path.CrossesRepeatedSpot = true;
            return Task.FromResult(new NavAnswer<GroundPath?>(NavStatus.Ready, path));
        }

        public Task<NavAnswer<GroundPath?>> WalkAvoiding(Vector3 from, Vector3 to, IReadOnlyList<Vector3> avoid, CancellationToken cancel)
        {
            Avoided++;
            if (AvoidHangs) return new TaskCompletionSource<NavAnswer<GroundPath?>>().Task;
            if (AvoidThrows) throw new InvalidOperationException("the map's search broke");
            if (AvoidIgnoresLine) return Walk(from, to, cancel);
            return Task.FromResult(new NavAnswer<GroundPath?>(NavStatus.Ready, ground.FindPath(from, to, rules: new NavRules { Avoid = new AvoidLine(avoid) })));
        }

        public TimeSpan SearchTime => TimeLeft;
        public Task<NavStatus> FlightReady(CancellationToken cancel) => Task.FromResult(NavStatus.NoFlightMap);
        public Vector3? Lift(Vector3 point, AirMode mode) => null;
        public Vector3? AirNear(Vector3 point, AirMode mode, Vector3 from) => null;
        public AirPath Fly(Vector3 from, Vector3 to, AirMode mode) => AirPath.None(AirReason.StartNotFree);
        public NavAnswer<float?> GroundUnder(Vector3 point, float depth) => new(NavStatus.Ready, null);
        public bool? SmallIsland(Vector3 point) => ground.SmallIsland(point);
        public bool GroundTurnClear(Vector3 from, Vector3 to) => ground.GroundTurnClear(from, to);
        public bool GroundPathClear(IReadOnlyList<Vector3> points) => ground.GroundPathClear(points);
        public WallRoom? WallDistance(Vector3 point, float reach)
            => RoomThrowsOn != 0 && MathF.Abs(point.X) < 15 && MathF.Sign(point.Z) == RoomThrowsOn
                ? throw new InvalidOperationException("the map's answer broke")
                : ground.WallDistance(point, reach);
        public SideRoom? FreeWidth(Vector3 from, Vector3 to, float reach) => ground.FreeWidth(from, to, reach);
        public IReadOnlyList<Vector3>? GroundCurve(IReadOnlyList<Vector3> points, float clearance) => ground.GroundCurve(points, clearance);
    }

    /// <summary>Open ground with a pillar in the middle: the way from west to east goes round it, north or south, both as long.</summary>
    private static ZoneScene Pillar() => new ZoneScene.Builder()
        .Floor(-60, -60, 60, 60, 0)
        .Block(new Vector3(-8, 0, -8), new Vector3(8, 6, 8))
        .Build();

    private static readonly Vector3 West = new(-40, 0, 0), East = new(40, 0, 0);

    private static TripRequest OnFoot(Vector3 from, Vector3 to)
        => new(from, to, 1f, MayFly: false, MayMount: false, Mounted: false, Flying: false, Diving: false);

    private static TripPlan Plan(ITripMaps maps, TripRequest r, TripVariation variation)
        => TripPlanner.Plan(maps, r, CancellationToken.None, variation: variation).GetAwaiter().GetResult();

    private static IReadOnlyList<Vector3> Way(TripPlan plan)
    {
        Assert.Null(plan.Failure);
        return plan.Legs.SelectMany((l, i) => i == 0 ? l.Points : l.Points.Skip(1)).ToList();
    }

    /// <summary>Which side of the pillar a way passes: +1 north (positive z), -1 south.</summary>
    private static int Side(IReadOnlyList<Vector3> way)
    {
        var middle = way.Where(p => MathF.Abs(p.X) < 9).Select(p => p.Z).DefaultIfEmpty(0).Average();
        return MathF.Sign(middle);
    }

    [Fact]
    public void TheGroundMapAnswersAWalkKeepingAwayFromALineAndItsCostStaysTheWalksOwn()
    {
        using var ground = Build(Pillar());
        var first = ground.FindPath(West, East);
        Assert.Equal(PathEnd.Complete, first.End);

        var second = ground.FindPath(West, East, rules: new NavRules { Avoid = new AvoidLine(first.Corners) });

        Assert.Equal(PathEnd.Complete, second.End);
        // Round the other side of the pillar, the walk's own length its cost (the line only steered the search).
        Assert.Equal(-Side(first.Corners), Side(second.Corners));
        Assert.Equal(second.Length, second.RoutingCost, 2);
        Assert.True(RouteOverlap.Different(first.Corners, second.Corners));
    }

    [Fact]
    public void AnExtraWayThatCannotBeFinishedIsLeftOutAndTheOtherOneIsWalked()
    {
        using var ground = Build(Pillar());
        var plain = Side(ground.FindPath(West, East).Corners);
        var maps = new GroundMaps(ground) { RoomThrowsOn = -plain };
        for (var seed = 1; seed <= 20; seed++)
        {
            var plan = Plan(maps, OnFoot(West, East), new TripVariation(seed));
            Assert.Equal(RouteKind.Ground, plan.Kind);
            Assert.Equal(plain, Side(Way(plan)));
            Assert.Contains(plan.Passed, p => p.Contains("finishing it failed (InvalidOperationException)", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void BothWaysRoundAnObstacleAreFoundAndBothAreChosenAcrossSeeds()
    {
        using var ground = Build(Pillar());
        var maps = new GroundMaps(ground);
        var kinds = new HashSet<RouteKind>();
        var sides = new HashSet<int>();
        for (var seed = 1; seed <= 40; seed++)
        {
            var plan = Plan(maps, OnFoot(West, East), new TripVariation(seed));
            Assert.Contains(plan.Candidates, c => c.Kind == RouteKind.Ground);
            var second = Assert.Single(plan.Candidates, c => c.Kind == RouteKind.SecondGround);
            var way = Way(plan);
            // Either way is walked as shaped (the humanising pass runs on whichever is taken), on the map all along, to the goal.
            Assert.True(ground.GroundPathClear(way), $"seed {seed}: {string.Join(" ", way)}");
            Assert.True(TripPlanner.GetsThere(way[^1], East, 1f));
            kinds.Add(plan.Kind!.Value);
            sides.Add(Side(way));
        }
        Assert.Equal(new HashSet<RouteKind> { RouteKind.Ground, RouteKind.SecondGround }, kinds);
        Assert.Equal(new HashSet<int> { 1, -1 }, sides);
    }

    /// <summary>
    /// A main street (z -6 to 6) between blocks, with a kiosk 120 yalms long in its middle (z -3 to 3): two lanes past it, alike. A
    /// parallel street runs 100 yalms north, joined to the main street only at the blocks' ends (x beyond 125).
    /// </summary>
    private static ZoneScene Street() => new ZoneScene.Builder()
        .Floor(-150, -150, 150, 150, 0)
        .Block(new Vector3(-125, 0, 6), new Vector3(125, 6, 95))
        .Block(new Vector3(-150, 0, 105), new Vector3(150, 6, 150))
        .Block(new Vector3(-150, 0, -150), new Vector3(150, 6, -6))
        .Block(new Vector3(-60, 0, -3), new Vector3(60, 6, 3))
        .Build();

    [Fact]
    public void InAStreetTheSecondWayTakesTheOtherLaneNotTheParallelStreet()
    {
        // Real zones (navlab secondroutes, December 2026): with the first line's polygons and surroundings weighed 5 times over, the search
        // kept clear of the first way's whole length, going a street or more away: 40 to 65 % longer in cities, mostly outside the leeway
        // (here the street 100 yalms north, 60 % longer). At twice their cost it takes the other lane past the kiosk, sharing the main
        // street's ends.
        using var ground = Build(Street());
        var maps = new GroundMaps(ground);
        var (from, to) = (new Vector3(-140, 0, 0), new Vector3(140, 0, 0));
        var first = ground.FindPath(from, to);
        Assert.Equal(PathEnd.Complete, first.End);
        var second = ground.FindPath(from, to, rules: new NavRules { Avoid = new AvoidLine(first.Corners) });
        Assert.Equal(PathEnd.Complete, second.End);
        Assert.Equal(-Side(first.Corners), Side(second.Corners));
        Assert.True(second.Corners.Max(p => p.Z) < 10, string.Join(" ", second.Corners));
        var plan = Plan(maps, OnFoot(from, to), new TripVariation(3));
        Assert.Contains(plan.Candidates, c => c.Kind == RouteKind.SecondGround);
    }

    [Fact]
    public void WhereTheSearchRoundTheLineFindsNothingElseAViaPointToOneSideDoes()
    {
        using var ground = Build(Pillar());
        var maps = new GroundMaps(ground) { AvoidIgnoresLine = true };
        for (var seed = 1; seed <= 30; seed++)
        {
            var plan = Plan(maps, OnFoot(West, East), new TripVariation(seed));
            var second = Assert.Single(plan.Candidates, c => c.Kind == RouteKind.SecondGround);
            var way = Way(plan);
            Assert.True(ground.GroundPathClear(way), $"seed {seed}: {string.Join(" ", way)}");
            Assert.True(TripPlanner.GetsThere(way[^1], East, 1f));
            // The way over the via point goes round the other side of the pillar.
            var plainWay = Way(Assert.Single(plan.Considered, w => w.Kind == RouteKind.Ground).Plan);
            var secondWay = Way(Assert.Single(plan.Considered, w => w.Kind == RouteKind.SecondGround).Plan);
            Assert.True(ground.GroundPathClear(secondWay), $"seed {seed}: {string.Join(" ", secondWay)}");
            Assert.Equal(-Side(plainWay), Side(secondWay));
            // It turns at the via point: finished like the other, but not drawn beside a walk with no corner at all.
            Assert.Equal(1, second.Shape!.Value.Corners);
            Assert.Equal(0, Assert.Single(plan.Candidates, c => c.Kind == RouteKind.Ground).Shape!.Value.Corners);
            Assert.Equal(RouteKind.Ground, plan.Kind);
        }
    }

    [Fact]
    public void ASecondWayTooLikeTheFirstOrTooSlowIsDropped()
    {
        // A wall from the south edge almost to the middle: round its end is the only way; the search round the first way's line
        // swings wider past the same end, which is not another way.
        using var walled = Build(new ZoneScene.Builder()
            .Floor(-60, -60, 60, 60, 0)
            .Block(new Vector3(-0.5f, 0, -60), new Vector3(0.5f, 6, 5))
            .Build());
        var maps = new GroundMaps(walled);
        var one = Plan(maps, OnFoot(new Vector3(-20, 0, 0), new Vector3(20, 0, 0)), new TripVariation(3));
        Assert.Equal(RouteKind.Ground, one.Kind);
        Assert.DoesNotContain(one.Candidates, c => c.Kind == RouteKind.SecondGround);
        Assert.Contains("second ground: it only swings wide of the first", RouteChoice.Line(one));

        // A wall with a narrow gap at its north end (too narrow to swing wide in) and open ground round its south end: round the south
        // is another way, but far outside the leeway. (From 38 yalms out: from 30, with the avoid line's cost as tuned on real zones, the
        // search keeps to the gap, and the way round the south isn't looked at.)
        using var slow = Build(new ZoneScene.Builder()
            .Floor(-60, -60, 60, 60, 0)
            .Block(new Vector3(-0.5f, 0, 10), new Vector3(0.5f, 6, 52))
            .Build());
        var far = Plan(new GroundMaps(slow), OnFoot(new Vector3(-38, 0, 50), new Vector3(38, 0, 50)), new TripVariation(3));
        Assert.Equal(RouteKind.Ground, far.Kind);
        Assert.DoesNotContain(far.Candidates, c => c.Kind == RouteKind.SecondGround);
        Assert.Contains("second ground: slower than the leeway", RouteChoice.Line(far));
        // From 20 yalms out the search round the line keeps to the gap (round the south costs more than sharing the first's line), and
        // the via points come back to the same way: passed over as the first way again, not as too slow.
        var near = Plan(new GroundMaps(slow), OnFoot(new Vector3(-20, 0, 45), new Vector3(20, 0, 45)), new TripVariation(3));
        Assert.Equal(RouteKind.Ground, near.Kind);
        Assert.DoesNotContain(near.Candidates, c => c.Kind == RouteKind.SecondGround);
        Assert.Contains("second ground: shares 100 % with the first", RouteChoice.Line(near));
    }

    [Fact]
    public void ExactModeAndAStraightWalkSearchNoSecondWay()
    {
        using var ground = Build(Pillar());
        var maps = new GroundMaps(ground);
        var exact = Plan(maps, OnFoot(West, East), new TripVariation(5, Exact: true));
        Assert.Equal(RouteKind.Ground, exact.Kind);
        Assert.Equal(0, maps.Avoided);

        // In the open the walk is straight: there is no other way to look for.
        Plan(maps, OnFoot(new Vector3(-40, 0, 30), new Vector3(40, 0, 30)), new TripVariation(5));
        Assert.Equal(0, maps.Avoided);
    }

    [Fact]
    public void ARePlanKeepsTheSecondWayAndTheTripRemembersIt()
    {
        using var ground = Build(Pillar());
        var maps = new GroundMaps(ground);
        var seed = Enumerable.Range(1, 60).First(s => Plan(maps, OnFoot(West, East), new TripVariation(s)).Kind == RouteKind.SecondGround);
        var trip = new Trip(OnFoot(West, East), seed: seed, openAhead: null);
        var first = Plan(maps, OnFoot(West, East), trip.Variation);
        trip.Planned(first, 0);
        Assert.Equal(RouteKind.SecondGround, trip.Variation.Keep);
        Assert.NotNull(trip.Variation.Through);
        var side = Side(Way(first));

        // Planned again from the start (a map change before setting off): the second way through the same point, whatever the draw says.
        for (var s = 1; s <= 10; s++)
        {
            var again = Plan(maps, OnFoot(West, East), trip.Variation with { Seed = s });
            Assert.Equal(RouteKind.SecondGround, again.Kind);
            Assert.Equal(side, Side(Way(again)));
        }
        // From halfway round the pillar the plain way from there is that same way: it is taken, round the same side.
        var along = Way(first).First(p => MathF.Abs(p.X) < 9 && MathF.Abs(p.Z) > 8);
        for (var s = 1; s <= 10; s++)
        {
            var again = Plan(maps, OnFoot(along, East), trip.Variation with { Seed = s });
            Assert.Equal(side, Side(Way(again)));
        }
        // Where there is no second way (in the open), the best is taken.
        Assert.Equal(RouteKind.Ground, Plan(maps, OnFoot(new Vector3(-40, 0, 30), new Vector3(40, 0, 30)), trip.Variation).Kind);
        // The replay carries the point.
        var replay = TripReplay.Read(TripReplay.Arguments(132, OnFoot(West, East), trip.Variation, null).Split(' '));
        Assert.Equal(trip.Variation.Through, replay.Variation.Through);
    }

    [Fact]
    public async Task ASecondWayStillSearchingWhenTheExtraTimeRunsOutIsDroppedNotWaitedFor()
    {
        using var ground = Build(Pillar());
        var maps = new GroundMaps(ground) { TimeLeft = TimeSpan.FromSeconds(30), AvoidHangs = true };
        var clock = System.Diagnostics.Stopwatch.StartNew();

        var plan = await TripPlanner.Plan(maps, OnFoot(West, East), CancellationToken.None, variation: new TripVariation(2)).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.InRange(clock.Elapsed.TotalSeconds, TripPlanner.ExtraMost.TotalSeconds - 0.2, TripPlanner.ExtraMost.TotalSeconds + 2.5);
        Assert.Equal(RouteKind.Ground, plan.Kind);
        Assert.Contains(plan.Candidates, c => c.Kind == RouteKind.SecondGround && c.Dropped);
        Assert.Contains("second ground: dropped", RouteChoice.Line(plan));

        // Too little of the plan's time left: not searched at all.
        var late = new GroundMaps(ground) { TimeLeft = TimeSpan.FromSeconds(0.5) };
        var quick = Plan(late, OnFoot(West, East), new TripVariation(2));
        Assert.Equal(0, late.Avoided);
        Assert.Contains(quick.Candidates, c => c.Kind == RouteKind.SecondGround && c.Dropped);
    }

    // Flights.

    /// <summary>
    /// Open ground and free air from 1.5 up, with a pillar taller than any flight from the ground up. A flight goes straight where the
    /// line is clear, otherwise round the pillar's nearer side (as the flight map's search would); walks are straight.
    /// </summary>
    private sealed class Sky(Box3? pillar = null) : ITripMaps
    {
        public readonly Box3 Pillar = pillar ?? new(new Vector3(-10, -1, 90), new Vector3(10, 200, 110));
        private const float Margin = 1.5f;
        public int Flights;

        private bool Blocked(Vector3 a, Vector3 b)
            => new Box3(Pillar.Min - new Vector3(Margin), Pillar.Max + new Vector3(Margin)).IntersectsSegment(a, b);

        public Task<NavAnswer<GroundPath?>> Walk(Vector3 from, Vector3 to, CancellationToken cancel)
            => Task.FromResult(new NavAnswer<GroundPath?>(NavStatus.Ready, new GroundPath(PathEnd.Complete, [from, to], polygons: 2)));
        public Task<NavStatus> FlightReady(CancellationToken cancel) => Task.FromResult(NavStatus.Ready);
        public Vector3? Lift(Vector3 point, AirMode mode) => Free(point);
        public Vector3? AirNear(Vector3 point, AirMode mode, Vector3 from) => Free(point);

        private Vector3? Free(Vector3 point)
        {
            var p = point with { Y = MathF.Max(point.Y, 1.5f) };
            return new Box3(Pillar.Min - new Vector3(Margin), Pillar.Max + new Vector3(Margin)).Holds(p) ? null : p;
        }

        public AirPath Fly(Vector3 from, Vector3 to, AirMode mode)
        {
            Flights++;
            if (!Blocked(from, to)) return AirPaths.Straight(from, to);
            // Round the side nearer the straight line: past both of the pillar's corners on that side, at the flight's height.
            var x = (from.X + to.X) / 2 >= 0 ? Pillar.Max.X + 2 * Margin : Pillar.Min.X - 2 * Margin;
            var (nearZ, farZ) = from.Z < to.Z ? (Pillar.Min.Z - 2 * Margin, Pillar.Max.Z + 2 * Margin) : (Pillar.Max.Z + 2 * Margin, Pillar.Min.Z - 2 * Margin);
            Vector3[] corners = [from, new(x, from.Y, nearZ), new(x, to.Y, farZ), to];
            var points = corners.Select(p => new AirPoint(p, AirMedium.Air)).ToList();
            var length = 0f;
            for (var i = 1; i < corners.Length; i++) length += Vector3.Distance(corners[i - 1], corners[i]);
            return new AirPath(AirEnd.Complete, AirReason.None, points, length, 1);
        }

        /// <summary>The tokens the searches that can stop early were handed (an extra search's: its own time's).</summary>
        public readonly List<CancellationToken> Tokens = new();

        public AirPath Fly(Vector3 from, Vector3 to, AirMode mode, CancellationToken cancel)
        {
            lock (Tokens) Tokens.Add(cancel);
            return Fly(from, to, mode);
        }

        public NavAnswer<float?> GroundUnder(Vector3 point, float depth) => new(NavStatus.Ready, point.Y <= depth + 1.5f ? 0f : null);
        public bool? SmallIsland(Vector3 point) => false;
        /// <summary>
        /// No straight hop between two points near the goal is clear, except into the goal's own air (a landing drawn beside the goal is then
        /// flown to with a search, as on a real map where the hop is too steep or crosses something).
        /// </summary>
        public bool HopsBlocked;

        public bool AirTurnClear(Vector3 from, Vector3 to)
            => MathF.Min(from.Y, to.Y) >= 1.5f - 1e-3f && !Blocked(from, to)
               && !(HopsBlocked && Vector3.Distance(from, Goal) < 30 && Vector3.Distance(to, Goal) < 30 && Vector3.Distance(to, Goal with { Y = 1.5f }) > 0.01f);
        public bool GroundTurnClear(Vector3 from, Vector3 to) => !Blocked(from + Vector3.UnitY * 0.1f, to + Vector3.UnitY * 0.1f);
        public WallRoom? WallDistance(Vector3 point, float reach) => new WallRoom(point with { Y = 0 }, reach);
    }

    private static readonly Vector3 Goal = new(0, 0, 200);

    private static TripRequest Afar(bool exactLanding = true)
        => new(Vector3.Zero, Goal, 1f, MayFly: true, MayMount: true, Mounted: true, Flying: false, Diving: false) { ExactLanding = exactLanding };

    private static TripLeg Flight(TripPlan plan) => Assert.Single(plan.Legs, l => l.Kind == LegKind.Fly);

    [Fact]
    public void ASecondFlightGoesRoundTheOtherSideIsClearEverywhereAndLandsAsTheFirstWould()
    {
        var sky = new Sky();
        var kinds = new HashSet<RouteKind>();
        Vector3? landing = null;
        for (var seed = 1; seed <= 40; seed++)
        {
            var plan = Plan(sky, Afar(), new TripVariation(seed));
            Assert.Contains(plan.Candidates, c => c.Kind == RouteKind.Flight);
            Assert.Contains(plan.Candidates, c => c.Kind == RouteKind.SecondFlight);
            // Chosen by score: neither flight is finished only to be compared by its shape.
            Assert.All(plan.Candidates, c => Assert.Null(c.Shape));
            // Never the ground (the fallback) while a flight is there: the draw is among the flights.
            Assert.NotEqual(RouteKind.Ground, plan.Kind);
            var flight = Flight(plan);
            // Clear everywhere once in the air (from the lift-off to the hover it comes down from).
            for (var i = (flight.Ramp?.Lift ?? 1) + 1; i < flight.Points.Count - 1; i++)
                Assert.True(((ITripMaps)sky).AirTurnClear(flight.Points[i - 1], flight.Points[i]),
                    $"seed {seed}, {plan.Kind}: {flight.Points[i - 1]} to {flight.Points[i]} isn't clear");
            // Round the pillar on one side or the other, landing on the same spot over the goal.
            var round = flight.Points.Where(p => p.Z is > 85 and < 115).Select(p => MathF.Sign(p.X)).Distinct().ToList();
            Assert.Single(round);
            landing ??= flight.Points[^1];
            Assert.Equal(landing.Value, flight.Points[^1]);
            kinds.Add(plan.Kind!.Value);
        }
        Assert.Equal(new HashSet<RouteKind> { RouteKind.Flight, RouteKind.SecondFlight }, kinds);
    }

    [Fact]
    public void ASecondFlightKeepsItsSideWhenItsLandingIsFlownToWithASearch()
    {
        // Real zones (navlab secondroutes, December 2026): a landing off the flight's end that no straight hop reaches was flown to
        // by a new search from the start, which went the first flight's way: the second flight became the first, point for point.
        var sky = new Sky { HopsBlocked = true };
        var seconds = 0;
        for (var seed = 1; seed <= 60; seed++)
        {
            // Another player stands under the flight's end, so it lands beside it.
            var plan = Plan(sky, Afar(exactLanding: false) with { Occupied = [Goal] }, new TripVariation(seed));
            if (plan.Kind != RouteKind.SecondFlight) continue;
            seconds++;
            // The second flight goes round the pillar's west side, the other side from the first's search (the first flight lands as
            // released: AFirstFlightsLandingNeedingASearchIsSearchedFromTheStartAsReleased).
            var flight = Flight(plan);
            Assert.True(Vector3.Distance(flight.Points[^1] with { Y = 0 }, Goal) >= LandingChoice.AwayFromOthers);
            var round = flight.Points.Where(p => p.Z is > 85 and < 115).Select(p => MathF.Sign(p.X)).Distinct().ToList();
            Assert.Equal([-1], round);
        }
        Assert.True(seconds > 0, "no second flight was drawn");
    }

    [Fact]
    public void AFirstFlightsLandingNeedingASearchIsSearchedFromTheStartAsReleased()
    {
        // The flight found round the pillar's west side, its landing beyond any straight hop: a first flight searches anew from the
        // start (released in 0.35.0: the search's own nearer side, east); a second flight goes on from its last corner, still west.
        var sky = new Sky { HopsBlocked = true };
        Vector3[] corners = [Vector3.Zero, new(-14.5f, 1.5f, 85.5f), new(-14.5f, 1.5f, 114.5f), Goal with { Y = 1.5f }];
        var reached = new AirPath(AirEnd.Complete, AirReason.None, corners.Select(p => new AirPoint(p, AirMedium.Air)).ToList(), 220, 1);
        var free = new Vector3(6, 1.5f, 196);
        var first = TripPlanner.FlightTo(sky, reached, free, AirMode.Fly);
        Assert.Equal(sky.Fly(Vector3.Zero, free, AirMode.Fly).Points.Select(p => p.Position), first.Points.Select(p => p.Position));
        var second = TripPlanner.FlightTo(sky, reached, free, AirMode.Fly, keepSide: true);
        Assert.Equal(corners[..3], second.Points.Take(3).Select(p => p.Position));
        Assert.Equal(free, second.Points[^1].Position);
        Assert.All(second.Points.Where(p => p.Position.Z is > 85 and < 115), p => Assert.True(p.Position.X < 0));
    }

    [Theory]
    [InlineData(0, 197)]
    [InlineData(0, 195.5f)]
    [InlineData(3, 200)]
    [InlineData(2, 198)]
    public void AShortClearLandingApproachDoesNotAddASidewaysHookOrDoubleBack(float x, float z)
    {
        var before = new Vector3(0, 4, 176);
        var end = new Vector3(0, 4, 200);
        var free = new Vector3(x, 4, z);
        var route = TripPlanner.FlightTo(new Sky(), AirPaths.Straight(before, end), free, AirMode.Fly);
        Assert.Equal([before, free], route.Points.Select(p => p.Position));
        Assert.Equal(Vector3.Distance(before, free), route.Length, 3);
    }

    [Fact]
    public void ABlockedLandingHopSearchesForAClearApproachWithTheOwnersToken()
    {
        var before = new Vector3(0, 4, 176);
        var end = new Vector3(0, 4, 200);
        var free = new Vector3(0, 4, 208);
        var sky = new Sky(new Box3(new(-1, 0, 203), new(1, 12, 205)));
        Assert.False(sky.AirTurnClear(end, free));
        using var owner = new CancellationTokenSource();

        var route = TripPlanner.FlightTo(sky, AirPaths.Straight(before, end), free, AirMode.Fly, cancel: owner.Token);

        Assert.Equal(1, sky.Flights);
        Assert.Equal(owner.Token, Assert.Single(sky.Tokens));
        Assert.Equal(before, route.Points[0].Position);
        Assert.Equal(free, route.Points[^1].Position);
        for (var i = 1; i < route.Points.Count; i++)
            Assert.True(sky.AirTurnClear(route.Points[i - 1].Position, route.Points[i].Position));
    }

    [Fact]
    public void AForwardLandingKeepsTheClearHopWhenTheLowDiagonalBrushesGround()
    {
        var before = new Vector3(0, 4, 176);
        var end = new Vector3(0, 4, 200);
        var free = new Vector3(1, 4, 202);
        var sky = new Sky(new Box3(new(1.85f, 0, 188), new(2f, 2.6f, 193)));
        Assert.False(sky.AirTurnClear(before, free));
        Assert.True(sky.AirTurnClear(before, free + Vector3.UnitY));
        Assert.True(sky.AirTurnClear(before, end));
        Assert.True(sky.AirTurnClear(end, free));

        var route = TripPlanner.FlightTo(sky, AirPaths.Straight(before, end), free, AirMode.Fly);

        Assert.Equal([before, end, free], route.Points.Select(p => p.Position));
        Assert.Equal(Vector3.Distance(before, end) + Vector3.Distance(end, free), route.Length, 3);
        Assert.Equal(0, sky.Flights);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(2.6f, 1)]
    [InlineData(8, 2)]
    public void ALandingBehindTheFlightEndUsesAClearDiagonalOrDescendsFromAbove(float obstacleTop, int approach)
    {
        var before = new Vector3(0, 4, 176);
        var end = new Vector3(0, 4, 200);
        var free = new Vector3(1, 4, 198.5f);
        var sky = new Sky(obstacleTop > 0 ? new Box3(new(1.85f, 0, 188), new(2f, obstacleTop, 193)) : null);
        var reached = new AirPath(AirEnd.Complete, AirReason.None,
            [new(before, AirMedium.Air), new(end, AirMedium.Air)], Vector3.Distance(before, end), 2);

        var route = TripPlanner.FlightTo(sky, reached, free, AirMode.Fly);
        Vector3[] expected = approach switch
        {
            0 => [before, free],
            1 => [before, free + Vector3.UnitY, free],
            _ => [before, end, free],
        };
        Assert.Equal(expected, route.Points.Select(p => p.Position));
        var distance = 0f;
        for (var i = 1; i < expected.Length; i++)
        {
            Assert.True(sky.AirTurnClear(expected[i - 1], expected[i]));
            distance += Vector3.Distance(expected[i - 1], expected[i]);
        }
        Assert.Equal(distance, route.Length, 3);
    }

    [Fact]
    public async Task ASecondFlightsSearchesCanBeStoppedByItsOwnTime()
    {
        // The second flight is an extra search, dropped when its share of the plan's time runs out: its flight searches get its own
        // token, so a search still running then stops instead of keeping a core busy for nothing.
        var sky = new Sky();
        using var owner = new CancellationTokenSource();
        var plan = await TripPlanner.Plan(sky, Afar(), owner.Token, variation: new TripVariation(3));
        Assert.Contains(plan.Candidates, c => c.Kind == RouteKind.SecondFlight);
        Assert.NotEmpty(sky.Tokens);
        Assert.Equal(sky.Flights, sky.Tokens.Count);
        Assert.Contains(owner.Token, sky.Tokens);
        Assert.Contains(sky.Tokens, t => t != owner.Token);
        Assert.All(sky.Tokens, t => Assert.True(t.CanBeCanceled));
    }

    [Fact]
    public void AStraightFlightThroughOpenAirHasNoSecond()
    {
        var sky = new Sky();
        var r = Afar() with { To = new Vector3(60, 0, 40) };
        var plan = Plan(sky, r, new TripVariation(4));
        Assert.Equal(RouteKind.Flight, plan.Kind);
        Assert.DoesNotContain(plan.Candidates, c => c.Kind == RouteKind.SecondFlight);
        // The flight found and nothing more: no search for a second one.
        Assert.Equal(1, sky.Flights);
    }

    [Fact]
    public void AReplanInTheAirKeepsTheSecondFlightRoundTheSameSide()
    {
        var sky = new Sky();
        var seed = Enumerable.Range(1, 60).First(s => Plan(sky, Afar(), new TripVariation(s)).Kind == RouteKind.SecondFlight);
        var trip = new Trip(Afar(), seed: seed, openAhead: null);
        var first = Plan(sky, Afar(), trip.Variation);
        trip.Planned(first, 0);
        Assert.Equal(RouteKind.SecondFlight, trip.Variation.Keep);
        var side = Round(first);

        static TripRequest InTheAir(Vector3 at) => new(at, Goal, 1f, MayFly: true, MayMount: true, Mounted: true, Flying: true, Diving: false) { ExactLanding = true };
        static int Round(TripPlan plan) => MathF.Sign(Flight(plan).Points.Where(p => p.Z is > 85 and < 115).Average(p => p.X));

        // Early on, nearer the first flight's side: the plain flight from there goes the other way; the second, through its waypoint, is kept.
        for (var s = 1; s <= 8; s++)
        {
            var again = Plan(sky, InTheAir(new Vector3(-side * 3, 20, 10)), trip.Variation with { Seed = s });
            Assert.Equal(RouteKind.SecondFlight, again.Kind);
            Assert.Equal(side, Round(again));
        }
        // Well along the second flight: the plain flight from there is that same flight now, and is taken.
        for (var s = 1; s <= 8; s++)
        {
            var again = Plan(sky, InTheAir(new Vector3(side * 12, 20, 60)), trip.Variation with { Seed = s });
            Assert.Equal(side, Round(again));
        }
    }

    // Review fixes (ticket 14).

    [Fact]
    public void ARePlanNearTheGoalOrShortOfTimeStillKeepsTheSecondWaysSide()
    {
        // The goal 14 yalms past the pillar: the trip's ways are about 60 yalms; a re-plan 35 yalms out, nudged to the other side of the
        // middle line (the plain way from there goes round the other side), or one with too little time for extra searches, must still
        // go round the side the trip took.
        using var ground = Build(Pillar());
        var goal = new Vector3(14, 0, 0);
        var maps = new GroundMaps(ground);
        var seed = Enumerable.Range(1, 60).First(s => Plan(maps, OnFoot(West, goal), new TripVariation(s)).Kind == RouteKind.SecondGround);
        var trip = new Trip(OnFoot(West, goal), seed: seed, openAhead: null);
        var first = Plan(maps, OnFoot(West, goal), trip.Variation);
        trip.Planned(first, 0);
        var side = Side(Way(first));

        var near = new Vector3(-14, 0, -side * 0.5f);
        var plain = ground.FindPath(near, goal);
        Assert.True(plain.Length < TripPlanner.SecondFrom, $"the plain way from the re-plan is {plain.Length:0.0} yalms");
        Assert.Equal(-side, Side(plain.Corners));
        for (var s = 1; s <= 6; s++)
        {
            var again = Plan(maps, OnFoot(near, goal), trip.Variation with { Seed = s });
            Assert.Equal(RouteKind.SecondGround, again.Kind);
            Assert.Equal(side, Side(Way(again)));
        }

        // No time left for extra searches: the kept way is searched all the same (two walks), not dropped.
        var late = new GroundMaps(ground) { TimeLeft = TimeSpan.FromSeconds(0.5) };
        var hurried = Plan(late, OnFoot(West, goal), trip.Variation);
        Assert.Equal(RouteKind.SecondGround, hurried.Kind);
        Assert.Equal(side, Side(Way(hurried)));
        Assert.DoesNotContain(hurried.Candidates, c => c.Dropped);
    }

    [Fact]
    public void ARePlanDropsTheKeptSecondWayWhereItNowCrossesASpotTheTripKeptGettingStuckAt()
    {
        // The trip took the second way round the pillar; it has since got stuck again and again on the way to the way's point. A re-plan
        // keeping that way checks it as any second way is checked: it no longer works, and the plain way is taken.
        using var ground = Build(Pillar());
        var maps = new GroundMaps(ground);
        var seed = Enumerable.Range(1, 60).First(s => Plan(maps, OnFoot(West, East), new TripVariation(s)).Kind == RouteKind.SecondGround);
        var trip = new Trip(OnFoot(West, East), seed: seed, openAhead: null);
        trip.Planned(Plan(maps, OnFoot(West, East), trip.Variation), 0);
        Assert.Equal(RouteKind.SecondGround, trip.Variation.Keep);
        Assert.Equal(RouteKind.SecondGround, Plan(maps, OnFoot(West, East), trip.Variation).Kind);

        maps.RepeatedOnTheWayTo = trip.Variation.Through;
        var again = Plan(maps, OnFoot(West, East), trip.Variation);
        Assert.Equal(RouteKind.Ground, again.Kind);
        Assert.Contains("the way through its point no longer works", RouteChoice.Line(again));
    }

    [Fact]
    public void ARePlanWhoseWayBendsRoundInAUStillGoesThroughItsPoint()
    {
        // A wall between the trip's start and its goal (both 5 yalms from it): either way goes out to an end of the wall and back, so the
        // second way's point (at the wall's end) lies further from the goal than the trip itself does, though it is still ahead.
        using var ground = Build(new ZoneScene.Builder()
            .Floor(-60, -60, 60, 60, 0)
            .Block(new Vector3(-20, 0, -0.5f), new Vector3(20, 6, 0.5f))
            .Build());
        var (start, goal) = (new Vector3(0, 0, -5), new Vector3(0, 0, 5));
        var maps = new GroundMaps(ground);
        static int EndSide(IReadOnlyList<Vector3> way) => MathF.Sign(way.OrderBy(p => MathF.Abs(p.Z)).First().X);
        var seed = Enumerable.Range(1, 60).First(s => Plan(maps, OnFoot(start, goal), new TripVariation(s)).Kind == RouteKind.SecondGround);
        var trip = new Trip(OnFoot(start, goal), seed: seed, openAhead: null);
        var first = Plan(maps, OnFoot(start, goal), trip.Variation);
        trip.Planned(first, 0);
        var side = EndSide(Way(first));
        var point = trip.Variation.Through!.Value;
        Assert.True(Vector2.Distance(new(point.X, point.Z), new(goal.X, goal.Z)) > 10, $"the point {point} isn't out at the wall's end");

        // A re-plan just after setting off, nudged to the other side (the plain way from there goes round the other end).
        var nudged = start with { X = -side * 0.5f };
        Assert.Equal(-side, EndSide(ground.FindPath(nudged, goal).Corners));
        var again = Plan(maps, OnFoot(nudged, goal), trip.Variation);
        Assert.Equal(RouteKind.SecondGround, again.Kind);
        Assert.Equal(side, EndSide(Way(again)));

        // Walking the way: the trip keeps the second way until it has gone past its point along the way, then the plain way from there.
        var at = start;
        var facing = 0f;
        Vector3? switchedAt = null;
        for (var t = 0.0; t < 30 && !trip.Over; t += 1 / 30.0)
        {
            var kept = trip.Variation;
            if (kept.Keep == RouteKind.Ground && kept.Through == null) switchedAt ??= at;
            else
            {
                Assert.Null(switchedAt);
                Assert.Equal(RouteKind.SecondGround, kept.Keep);
                Assert.Equal(point, kept.Through);
            }
            var order = trip.Tick(new TripSense(t, at, facing, Mounted: false, Flying: false, Diving: false, Busy: false, InCombat: false));
            if (!order.Move) continue;
            at += Heading.Direction(order.Heading) * (6f / 30);
            facing = order.Heading;
        }
        Assert.NotNull(switchedAt);
        Assert.True(Vector2.Distance(new(switchedAt.Value.X, switchedAt.Value.Z), new(point.X, point.Z)) < 8,
            $"switched to the plain way at {switchedAt}, the point is {point}");
    }

    [Fact]
    public void ASecondFlightOnlyWiderOnTheFirstsSideIsNoSecondFlight()
    {
        // The pillar reaches far out to the west: the only way round is its east side. A waypoint west lies inside it; one east gives the
        // same pass as the first, only wider, which is no other flight.
        var sky = new Sky(new Box3(new Vector3(-200, -1, 90), new Vector3(10, 200, 110)));
        for (var seed = 1; seed <= 6; seed++)
        {
            var plan = Plan(sky, Afar(), new TripVariation(seed));
            Assert.Equal(RouteKind.Flight, plan.Kind);
            Assert.DoesNotContain(plan.Candidates, c => c.Kind == RouteKind.SecondFlight);
            Assert.Contains("second flight: it only passes wider on the first's side", RouteChoice.Line(plan));
        }
        // Round the pillar in the middle, the second flight passes the other side.
        var open = new Sky();
        for (var seed = 1; seed <= 6; seed++)
        {
            var plan = Plan(open, Afar(), new TripVariation(seed));
            Assert.Contains(plan.Candidates, c => c.Kind == RouteKind.SecondFlight);
        }
    }

    [Fact]
    public void ASecondWaySearchThatFailsLeavesTheWayThatWorks()
    {
        using var ground = Build(Pillar());
        var maps = new GroundMaps(ground) { AvoidThrows = true };
        var plan = Plan(maps, OnFoot(West, East), new TripVariation(3));
        Assert.Equal(RouteKind.Ground, plan.Kind);
        Assert.Contains("second ground: its search failed (InvalidOperationException)", RouteChoice.Line(plan));
    }
}
