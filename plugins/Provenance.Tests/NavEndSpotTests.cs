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
/// The varied end spot at NPCs and nodes: a trip whose caller lets its end vary ends at a random walkable spot strictly inside
/// its range, on the goal's floor, on the side the character arrives from (a 120-degree sector); exact ends never move; a goal
/// with no such spot ends as today; the character stops at the spot inside the range; a re-plan keeps the spot.
/// </summary>
public class NavEndSpotTests
{
    private static GroundMap Build(ZoneScene scene)
    {
        var settings = GroundSettings.Game with { TileCells = 200, MaxEdgeLength = 0 };
        var ground = new GroundMap(settings);
        var builder = new GroundTileBuilder(settings);
        foreach (var tile in GroundTileBuilder.TilesToBuild(scene, settings)) ground.Add(builder.Build(scene, tile));
        return ground;
    }

    private static float Across(Vector3 a, Vector3 b) => Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));

    /// <summary>Open ground, 80 by 80, with a deck 4 yalms up over its middle (not joined to the ground by any ramp).</summary>
    private static ZoneScene OpenWithDeck() => new ZoneScene.Builder()
        .Floor(-40, -40, 40, 40, 0)
        .Block(new Vector3(-10, 4, -10), new Vector3(10, 4.3f, 10))
        .Build();

    [Fact]
    public void TheGroundMapAnswersARandomPointStrictlyInsideACircleOnTheCentresOwnFloor()
    {
        using var ground = Build(OpenWithDeck());
        var centre = new Vector3(0, 0, 0);
        var points = new List<Vector3>();
        for (ulong seed = 1; seed <= 200; seed++)
        {
            var p = ground.RandomPointWithin(centre, 3f, TripPlanner.BesideRise, seed);
            Assert.NotNull(p);
            points.Add(p.Value);
            // Strictly inside the circle across, on the ground (not up on the deck over it), and walked to from the centre.
            Assert.True(Across(p.Value, centre) < 3f, $"seed {seed}: {p} is {Across(p.Value, centre):0.000} out");
            Assert.InRange(p.Value.Y, -0.35f, 0.35f);
            Assert.Equal(PathEnd.Complete, ground.FindPath(centre, p.Value).End);
        }
        // The same seed, the same point; the points spread over the circle (each quarter, near and far).
        Assert.Equal(ground.RandomPointWithin(centre, 3f, TripPlanner.BesideRise, 17), ground.RandomPointWithin(centre, 3f, TripPlanner.BesideRise, 17));
        foreach (var quarter in Enumerable.Range(0, 4))
            Assert.Contains(points, p => (int)MathF.Floor((MathF.Atan2(p.Z, p.X) + MathF.PI) / (MathF.PI / 2)) % 4 == quarter);
        Assert.Contains(points, p => Across(p, centre) < 1f);
        Assert.Contains(points, p => Across(p, centre) > 2.5f);
        // Off the map: none.
        Assert.Null(ground.RandomPointWithin(new Vector3(200, 0, 200), 3f, TripPlanner.BesideRise, 1));
    }

    /// <summary>A real ground map as the planner asks it (no flight map); the random point can be answered otherwise.</summary>
    private sealed class RealMaps(GroundMap ground) : ITripMaps
    {
        public Func<Vector3, float, float, ulong, Vector3?>? Random;
        public int RandomAsked;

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
        public Vector3? RandomPointWithin(Vector3 centre, float radius, float rise, ulong seed)
        {
            RandomAsked++;
            return Random != null ? Random(centre, radius, rise, seed) : ground.RandomPointWithin(centre, radius, rise, seed);
        }
    }

    private static TripPlan Plan(ITripMaps maps, TripRequest r, TripVariation variation)
        => TripPlanner.Plan(maps, r, CancellationToken.None, variation: variation).GetAwaiter().GetResult();

    /// <summary>On foot to an NPC: Travel asks 3.5 yalms to talk and walks to 1 less.</summary>
    private static TripRequest ToAnNpc(Vector3 from, Vector3 to, float range = 2.5f)
        => new(from, to, range, MayFly: false, MayMount: false, Mounted: false, Flying: false, Diving: false) { VariedEnd = true };

    private static IReadOnlyList<Vector3> Way(TripPlan plan)
    {
        Assert.Null(plan.Failure);
        return plan.Legs.SelectMany((l, i) => i == 0 ? l.Points : l.Points.Skip(1)).ToList();
    }

    /// <summary>The angle, across, from the way back towards <paramref name="from"/> to the spot, seen from the goal (degrees).</summary>
    private static float Bearing(Vector3 spot, Vector3 goal, Vector3 from)
    {
        var back = MathF.Atan2(from.Z - goal.Z, from.X - goal.X);
        var to = MathF.Atan2(spot.Z - goal.Z, spot.X - goal.X);
        var d = (to - back) * 180 / MathF.PI;
        while (d > 180) d -= 360;
        while (d < -180) d += 360;
        return d;
    }

    private static readonly Vector3 Goal = Vector3.Zero;

    [Fact]
    public async Task TheSpotSectorFollowsTheRetainedApproachWhenTheLastBendIsReplaced()
    {
        using var ground = Build(OpenWithDeck());
        var spot = new Vector3(-2, 0, 0);
        var maps = new RealMaps(ground) { Random = (_, _, _, _) => spot };
        var r = ToAnNpc(new(-12, 0, 0), Goal) with { EndRange = 3.5f };
        // This bend is inside the draw radius. Once replaced, it cannot define the approach from the north.
        var walk = new TripLeg(LegKind.Walk, [r.From, new(0, 0, -1.5f), Goal]);
        var placed = await EndSpot.Place(maps, r, new TripPlan([walk], false, "", null), new TripVariation(1), default);

        Assert.Equal(spot, placed.EndSpot);
        Assert.Equal(spot, Way(placed)[^1]);
    }

    [Fact]
    public async Task ASpotBeyondACrossingCannotSendThePlayerBackOverIt()
    {
        using var ground = Build(OpenWithDeck());
        var maps = new RealMaps(ground) { Random = (_, _, _, _) => new(-2, 0, 0) };
        var r = ToAnNpc(new(-12, 0, 0), Goal) with { EndRange = 3.5f };
        var walk = new TripLeg(LegKind.Walk, [r.From, new(-1, 0, 0), Goal]) { Pinned = new HashSet<int> { 0, 1 } };
        var plan = new TripPlan([walk], false, "", null);
        var placed = await EndSpot.Place(maps, r, plan, new TripVariation(1), CancellationToken.None);
        Assert.Null(placed.EndSpot);
        Assert.Equal(walk.Points, Way(placed));
    }

    [Theory]
    [InlineData(7, 5, 118)]
    [InlineData(6, 4, 109)]
    public void ASpotBeforeTheLastCornerDoesNotMakeTheWalkDoubleBack(float x, float z, int seed)
    {
        var scene = new ZoneScene.Builder().Floor(-40, -40, 40, 40, 0)
            .Block(new Vector3(-5, 0, -5), new Vector3(5, 5, 5)).Build();
        using var ground = Build(scene);
        var maps = new RealMaps(ground);
        var r = ToAnNpc(new(-20, 0, 4), new(x, 0, z)) with { EndRange = 3.5f };
        var plan = Plan(maps, r, new TripVariation(seed));
        var way = Way(plan);
        Assert.Equal(Assert.NotNull(plan.EndSpot), way[^1]);
        Assert.True(ground.GroundPathClear(way));
        for (var i = 1; i < way.Count - 1; i++)
            Assert.True(Vector3.Dot(way[i] - way[i - 1], way[i + 1] - way[i]) >= 0, string.Join(" ", way));
    }

    [Theory]
    [InlineData(-30f, 0f)]
    [InlineData(0f, 30f)]
    [InlineData(21f, -21f)]
    public void OverManySeedsTheSpotsSpreadAcrossTheApproachSideAndAreReachableInsideTheRange(float x, float z)
    {
        using var ground = Build(OpenWithDeck());
        var maps = new RealMaps(ground);
        var from = new Vector3(x, 0, z);
        var bearings = new List<float>();
        var distances = new List<float>();
        for (var seed = 1; seed <= 60; seed++)
        {
            var plan = Plan(maps, ToAnNpc(from, Goal), new TripVariation(seed));
            var way = Way(plan);
            if (plan.EndSpot is not { } spot) continue;
            Assert.Equal(spot, way[^1]);
            // Strictly inside the range, with room for the stop; on the goal's own floor (under the deck, not on it).
            Assert.True(Across(spot, Goal) < 2.5f - EndSpot.Inside + 1e-3f, $"seed {seed}: {spot} is {Across(spot, Goal):0.00} from the goal");
            // Never on top of the NPC.
            Assert.True(Across(spot, Goal) >= EndSpot.AwayFromGoal, $"seed {seed}: {spot} is only {Across(spot, Goal):0.00} from the goal");
            Assert.InRange(spot.Y, -0.35f, 0.35f);
            // On the side the character comes from: within 60 degrees of the way back.
            var bearing = Bearing(spot, Goal, from);
            Assert.True(MathF.Abs(bearing) <= 60.5f || Across(spot, Goal) < 0.05f, $"seed {seed}: {spot} lies {bearing:0} degrees off the approach");
            // Reached on foot: the way to it can be walked, and the map walks there from the start.
            Assert.True(ground.GroundPathClear(way), $"seed {seed}: {string.Join(" ", way)} can't be walked");
            Assert.Equal(PathEnd.Complete, ground.FindPath(from, spot).End);
            bearings.Add(bearing);
            distances.Add(Across(spot, Goal));
        }
        Assert.True(bearings.Count >= 59, $"only {bearings.Count} of 60 trips found a spot");
        // Spread over the sector: both sides of the approach, near the goal and out towards the edge.
        Assert.Contains(bearings, b => b < -25);
        Assert.Contains(bearings, b => b > 25);
        Assert.Contains(distances, d => d < 1.3f);
        Assert.Contains(distances, d => d > 1.6f);
    }

    [Fact]
    public void TheSameSeedGivesTheSameSpotAndExactModeTodaysEnd()
    {
        using var ground = Build(OpenWithDeck());
        var maps = new RealMaps(ground);
        var r = ToAnNpc(new Vector3(-30, 0, 0), Goal);
        Assert.Equal(Plan(maps, r, new TripVariation(5)).EndSpot, Plan(maps, r, new TripVariation(5)).EndSpot);
        Assert.NotEqual(Plan(maps, r, new TripVariation(5)).EndSpot, Plan(maps, r, new TripVariation(6)).EndSpot);
        var today = Way(Plan(maps, r with { VariedEnd = false }, TripVariation.ExactMode))[^1];
        foreach (var seed in new[] { 0, 5, 6 })
        {
            var exact = Plan(maps, r, new TripVariation(seed, Exact: true));
            Assert.Null(exact.EndSpot);
            Assert.Equal(today, Way(exact)[^1]);
        }
    }

    [Fact]
    public void AGoalWithNoSpotOnTheApproachSideEndsAsToday()
    {
        using var ground = Build(OpenWithDeck());
        var maps = new RealMaps(ground);
        var r = ToAnNpc(new Vector3(-30, 0, 0), Goal);
        // Every point the map draws lies behind the goal (east, the far side from the approach): after its tries, today's end.
        maps.Random = (centre, radius, _, _) => centre + new Vector3(radius * 0.5f, 0, 0);
        for (var seed = 1; seed <= 5; seed++)
        {
            maps.RandomAsked = 0;
            var plan = Plan(maps, r, new TripVariation(seed));
            Assert.Null(plan.EndSpot);
            Assert.Equal(EndSpot.Tries, maps.RandomAsked);
            Assert.Equal(Way(Plan(maps, r with { VariedEnd = false }, new TripVariation(seed))), Way(plan));
        }
        // No point at all (the map can't tell): the same.
        maps.Random = (_, _, _, _) => null;
        var none = Plan(maps, r, new TripVariation(3));
        Assert.Null(none.EndSpot);
        Assert.Equal(Way(Plan(maps, r with { VariedEnd = false }, new TripVariation(3))), Way(none));
    }

    public static TheoryData<string, TripRequest> ExactEnds()
    {
        var from = new Vector3(-30, 0, 0);
        TripRequest OnFoot(float range) => new(from, Goal, range, MayFly: false, MayMount: false, Mounted: false, Flying: false, Diving: false);
        return new TheoryData<string, TripRequest>
        {
            // Travel walks to a fishing stand within 1 (its 1.5 less 1); the stand is exact.
            { "a fishing stand", OnFoot(1f) },
            // Even if a caller let it vary, a range that small is a spot to stand on.
            { "a fishing stand let vary", OnFoot(1f) with { VariedEnd = true } },
            // A recorded stand for an awkward node: within 1.8 (2.8 less 1), but exact.
            { "a recorded stand", OnFoot(1.8f) },
            // A saved landing caps the range at 1.5 (Travel walks to 1).
            { "a saved landing", OnFoot(1f) },
            // A measured standing position (the bank walk-up), even if marked as varied.
            { "a precise end", OnFoot(0.8f) with { PreciseEnd = true, VariedEnd = true } },
        };
    }

    [Theory]
    [MemberData(nameof(ExactEnds))]
    public void ExactEndsNeverMove(string what, TripRequest r)
    {
        using var ground = Build(OpenWithDeck());
        var maps = new RealMaps(ground);
        var today = Way(Plan(maps, r, TripVariation.ExactMode))[^1];
        for (var seed = 1; seed <= 12; seed++)
        {
            var plan = Plan(maps, r, new TripVariation(seed));
            Assert.Null(plan.EndSpot);
            Assert.True(today == Way(plan)[^1], $"{what}, seed {seed}: ends at {Way(plan)[^1]}, not {today}");
        }
        Assert.Equal(0, maps.RandomAsked);
    }

    /// <summary>A character on foot following the trip, frame by frame.</summary>
    private sealed class Walker(Vector3 at, float facing)
    {
        public double T;
        public Vector3 At = at;
        public float Facing = facing;

        public void Step(Trip trip, double dt)
        {
            var o = trip.Tick(new TripSense(T, At, Facing, Mounted: false, Flying: false, Diving: false, Busy: false));
            if (o.Move)
            {
                var dir = Heading.Direction(o.Heading);
                At += new Vector3(dir.X, 0, dir.Z) * (6f * (float)dt);
                Facing = o.Heading;
            }
            T += dt;
        }
    }

    [Theory]
    [InlineData(30)]
    [InlineData(60)]
    public void TheCharacterArrivesAtTheSpotAndStopsInsideTheRange(int framesPerSecond)
    {
        using var ground = Build(OpenWithDeck());
        var maps = new RealMaps(ground);
        var from = new Vector3(-30, 0, 0);
        var r = ToAnNpc(from, Goal);
        var stopped = new List<float>();
        for (var seed = 1; seed <= 12; seed++)
        {
            var trip = new Trip(r, seed, openAhead: null);
            var plan = Plan(maps, r, trip.Variation);
            if (plan.EndSpot is not { } spot) continue;
            var walker = new Walker(from, Heading.Of(plan.Legs[0].Points[1] - from));
            trip.Planned(plan, 0);
            var dt = 1.0 / framesPerSecond;
            for (var i = 0; i < 60 * framesPerSecond && !trip.Over; i++) walker.Step(trip, dt);
            Assert.Equal(TripPhase.Done, trip.Phase);
            // At the spot (within the trip's end arrival and a frame's step), and inside the range the caller asked for.
            Assert.True(Across(walker.At, spot) <= 0.5f + 6f * (float)dt + 0.01f, $"seed {seed}: stopped {Across(walker.At, spot):0.00} from the spot");
            Assert.True(Across(walker.At, Goal) < r.Range, $"seed {seed}: stopped {Across(walker.At, Goal):0.00} from the goal");
            stopped.Add(Across(walker.At, Goal));
        }
        Assert.True(stopped.Count >= 11, $"only {stopped.Count} of 12 trips found a spot");
        // Where it stops varies with the spot (not always at the same distance from the goal).
        Assert.True(stopped.Max() - stopped.Min() > 0.5f, string.Join(", ", stopped.Select(d => d.ToString("0.00"))));
    }

    [Fact]
    public void ARePlanKeepsTheSpotAStuckOneEndsAsAskedAndANewGoalTakesANewOne()
    {
        using var ground = Build(OpenWithDeck());
        var maps = new RealMaps(ground);
        var from = new Vector3(-30, 0, 0);
        for (var seed = 1; seed <= 8; seed++)
        {
            var r = ToAnNpc(from, Goal);
            var trip = new Trip(r, seed, openAhead: null);
            var plan = Plan(maps, r, trip.Variation);
            var spot = Assert.NotNull(plan.EndSpot);
            trip.Planned(plan, 0);
            Assert.Equal(spot, trip.Variation.EndSpot);
            // Planned again from further along and off to the side (another last stretch, another sector): the same spot.
            var again = Plan(maps, r with { From = new Vector3(-12, 0, 9) }, trip.Variation);
            Assert.Equal(spot, again.EndSpot);
            Assert.Equal(spot, Way(again)[^1]);
            // After getting stuck the trip ends as asked (the spot may be what it got stuck on).
            var stuck = Plan(maps, r with { From = new Vector3(-12, 0, 9) }, trip.Variation with { TakeBest = true });
            Assert.Null(stuck.EndSpot);
            Assert.Equal(Way(Plan(maps, r with { From = new Vector3(-12, 0, 9), VariedEnd = false }, TripVariation.ExactMode))[^1], Way(stuck)[^1]);
            // A goal 20 yalms on: the old spot is far outside its range, so the plan takes one of its own (or ends as today).
            var moved = r with { From = new Vector3(-12, 0, 9), To = new Vector3(20, 0, 0) };
            var elsewhere = Plan(maps, moved, trip.Variation);
            Assert.NotEqual(spot, Way(elsewhere)[^1]);
            if (elsewhere.EndSpot is { } other) Assert.True(Across(other, moved.To) < moved.Range - EndSpot.Inside + 1e-3f);
        }
    }

    /// <summary>
    /// Travel's own reach and the yalm less it asks the trip for: the summoning bell, Cosmic gathering points and Cruisingway (2.5),
    /// ordinary nodes (2.8), an NPC (3.5).
    /// </summary>
    [Theory]
    [InlineData(2.5f)]
    [InlineData(2.8f)]
    [InlineData(3.5f)]
    public void ASpotIsDrawnInsideTheCallersOwnReachNotTheYalmLessTheWalkIsAskedFor(float reach)
    {
        using var ground = Build(OpenWithDeck());
        var maps = new RealMaps(ground);
        var from = new Vector3(-30, 0, 0);
        var r = ToAnNpc(from, Goal, reach - 1) with { EndRange = reach };
        var distances = new List<float>();
        for (var seed = 1; seed <= 40; seed++)
        {
            var plan = Plan(maps, r, new TripVariation(seed));
            if (plan.EndSpot is not { } spot) continue;
            Assert.Equal(spot, Way(plan)[^1]);
            Assert.True(Vector3.Distance(spot, Goal) < reach - EndSpot.Inside + 1e-3f, $"seed {seed}: {spot} is {Vector3.Distance(spot, Goal):0.00} from the goal");
            distances.Add(Across(spot, Goal));

            // The character walks to the spot and stops there, not at the trip's own (smaller) range.
            var trip = new Trip(r, seed, openAhead: null);
            trip.Planned(Plan(maps, r, trip.Variation), 0);
            Assert.True(trip.ToEndSpot);
            Assert.Equal(0f, trip.ShortBy);
            var walker = new Walker(from, Heading.Of(plan.Legs[0].Points[1] - from));
            for (var i = 0; i < 60 * 30 && !trip.Over; i++) walker.Step(trip, 1 / 30.0);
            Assert.Equal(TripPhase.Done, trip.Phase);
            Assert.True(Across(walker.At, spot) <= 0.5f + 0.2f + 0.01f, $"seed {seed}: stopped {Across(walker.At, spot):0.00} from the spot");
        }
        Assert.True(distances.Count >= 36, $"only {distances.Count} of 40 trips found a spot within {reach}");
        // Out beyond the yalm less as well, not only right at the way's end.
        Assert.Contains(distances, d => d > reach - 1);
    }

    [Fact]
    public void ASpotKeepsInsideTheRangeInThreeDimensionsToo()
    {
        using var ground = Build(OpenWithDeck());
        var maps = new RealMaps(ground);
        // An object standing 1.5 above the ground: a spot 1.9 across would be 2.4 from it, too far for the game. (With a reach of 3.5, an
        // NPC's: at 2.5 a goal that high leaves no room for a varied spot inside the raised margin at all.)
        var raised = new Vector3(0, 1.5f, 0);
        var r = ToAnNpc(new Vector3(-30, 0, 0), raised, 2.5f) with { EndRange = 3.5f };
        var found = 0;
        for (var seed = 1; seed <= 40; seed++)
        {
            if (Plan(maps, r, new TripVariation(seed)).EndSpot is not { } spot) continue;
            found++;
            Assert.True(Vector3.Distance(spot, raised) < 3.5f - EndSpot.Inside - EndSpot.RaisedMargin + 1e-3f, $"seed {seed}: {spot} is {Vector3.Distance(spot, raised):0.00} from the goal");
        }
        Assert.True(found >= 20, $"only {found} of 40 trips found a spot");
    }

    /// <summary>Open ground with a cliff rising from x = 0 eastwards (the Darksteel Ore node in Coerthas is set in such a face).</summary>
    private static ZoneScene OpenWithCliff() => new ZoneScene.Builder()
        .Floor(-40, -40, 40, 40, 0)
        .Block(new Vector3(0, 0, -15), new Vector3(15, 20, 15))
        .Build();

    /// <summary>Plans each seed of a request and gives the spots drawn (null where none was).</summary>
    private static List<Vector3?> Spots(ITripMaps maps, TripRequest r, int seeds)
        => Enumerable.Range(1, seeds).Select(seed => Plan(maps, r, new TripVariation(seed)).EndSpot).ToList();

    [Fact]
    public void ANodeWhoseGoalWasMovedOntoTheGroundStillVaries()
    {
        // The trip's floor search moves almost every node's goal a yalm or so onto the ground (a node stands on a rock, in a slope,
        // against a face): its end still varies, on the side the character comes from, measured from the node itself.
        using var ground = Build(OpenWithCliff());
        var maps = new RealMaps(ground);
        var node = new Vector3(0.1f, 1f, 0);
        var nearest = Way(Plan(maps, ToAnNpc(new Vector3(-30, 0, 2), node, 1.8f) with { EndRange = 2.8f, VariedEnd = false }, TripVariation.ExactMode))[^1];
        var moved = ToAnNpc(new Vector3(-30, 0, 2), nearest, 1.8f) with { EndRange = 2.8f, FloorHint = node };
        var spots = Spots(maps, moved, 30).OfType<Vector3>().ToList();
        Assert.True(spots.Count >= 20, $"only {spots.Count} of 30 trips drew a spot");
        Assert.True(spots.Distinct().Count() >= 15, $"only {spots.Distinct().Count()} different spots in {spots.Count} trips");
        foreach (var spot in spots)
        {
            Assert.True(Across(spot, node) >= EndSpot.AwayFromGoal, $"{spot} is only {Across(spot, node):0.00} across from the node");
            Assert.True(Vector3.Distance(spot, node) < 2.8f - EndSpot.Inside, $"{spot} is {Vector3.Distance(spot, node):0.00} from the node");
        }
    }

    [Fact]
    public void ADrawnSpotNeverLandsAtTheEdgeOfTheReachOfARaisedGoal()
    {
        // 0.35.3 report: Darksteel Ore 1.6 yalms above the ground; a spot was drawn 2.198 yalms from it, against a limit of 2.2, and the
        // game refused there. A goal above (or below) the spot leaves less of the game's reach: the drawn spots keep well inside.
        using var ground = Build(OpenWithDeck());
        var maps = new RealMaps(ground);
        var node = new Vector3(0, 1.6f, 0);
        var r = ToAnNpc(new Vector3(-30, 0, 0), node, 1.8f) with { EndRange = 2.8f };
        var spots = Spots(maps, r, 60).OfType<Vector3>().ToList();
        Assert.NotEmpty(spots);
        foreach (var spot in spots)
            Assert.True(Vector3.Distance(spot, node) <= 2.8f - EndSpot.Inside - EndSpot.RaisedMargin + 1e-3f,
                $"{spot} is {Vector3.Distance(spot, node):0.00} from the node, at the edge of the reach");
    }

    [Theory]
    [InlineData(PathEnd.Complete, 15f, 17.5f)] // The projected goal is reached, but only 0.4 yalm remains for the circle.
    [InlineData(PathEnd.Unreachable, 17.75f, 16.5f)] // Inside the caller's reach, outside the walk's range.
    public void WhenTheEndCannotVaryTheShortcutCanRunToTheLastPoint(PathEnd result, float goalZ, float npcZ)
    {
        Vector3[] around = [Vector3.Zero, new(5, 0, 5), new(5, 0, 10), new(0, 0, 15)];
        var maps = new NavWallOffsetTests.CornerWalls(new GroundPath(result, around)) { Walls = [around[1]] };
        var request = ToAnNpc(around[0], new Vector3(0, 0, goalZ)) with { EndRange = 3.5f, FloorHint = new Vector3(0, 0, npcZ) };
        var plan = Plan(maps, request, new TripVariation(1));
        Assert.Equal([around[0], around[^1]], Way(plan));
        if (result == PathEnd.Complete) Assert.Equal(around[^1], plan.EndSpot);
        else Assert.Null(plan.EndSpot);
    }

    [Fact]
    public void WhenEveryDrawFailsTheLastStretchCanStillTakeAClearShortcut()
    {
        Vector3[] around = [Vector3.Zero, new(5, 0, 5), new(5, 0, 10), new(0, 0, 15)];
        var maps = new NavWallOffsetTests.CornerWalls(new GroundPath(PathEnd.Complete, around)) { Walls = [around[1]] };
        var plan = Plan(maps, ToAnNpc(around[0], around[^1]), new TripVariation(1));
        Assert.Null(plan.EndSpot);
        Assert.Equal([around[0], around[^1]], Way(plan));
        Assert.Equal(2.5f, plan.Seconds);
        Assert.True(plan.Candidates[plan.Chosen].Seconds > plan.Seconds);
    }

    [Fact]
    public void AFailedDrawCannotTurnAScoredRideIntoAShortWalk()
    {
        Vector3[] around = [Vector3.Zero, new(18, 0, 0), new(18, 0, 6), new(0, 0, 6)];
        var maps = new NavWallOffsetTests.CornerWalls(new GroundPath(PathEnd.Complete, around)) { Walls = [around[1]] };
        var request = ToAnNpc(around[0], around[^1]) with { MayMount = true };
        var plan = Plan(maps, request, new TripVariation(1));
        Assert.True(plan.MountFirst);
        Assert.Contains(Way(plan), p => p.X > 10);
    }

    [Fact]
    public void TheLastShortcutKeepsTheExitOfAnEarlierOne()
    {
        Vector3[] around = [Vector3.Zero, new(5, 0, 5), new(5, 0, 10), new(0, 0, 15),
            new(0, 0, 20), new(5, 0, 25), new(5, 0, 30), new(0, 0, 35)];
        var maps = new NavWallOffsetTests.CornerWalls(new GroundPath(PathEnd.Complete, around))
        {
            Walls = [around[1], around[5]],
            Clear = (a, b) => !(around.Contains(a) && around.Contains(b)) || a == around[0] && b == around[3] || b == around[^1],
        };
        var plan = Plan(maps, ToAnNpc(around[0], around[^1]), new TripVariation(1));
        Assert.Equal([around[0], around[3], around[4], around[^1]], Way(plan));
    }

    [Fact]
    public void WhereNoVariedCircleFitsAndTheGroundStopsShortTheTripEndsOnTheNearestGround()
    {
        // A node set deep in a cliff face: its goal moved 1.8 yalms across onto the ground leaves no room inside the reach for a varied
        // spot. The trip then walks to that nearest ground itself, not stopping short of it at its usual distance from the goal.
        using var ground = Build(OpenWithCliff());
        var maps = new RealMaps(ground);
        var node = new Vector3(1.4f, 1f, 0);
        var nearest = Way(Plan(maps, ToAnNpc(new Vector3(-30, 0, 2), node with { X = 0.1f }, 1.8f) with { VariedEnd = false }, TripVariation.ExactMode))[^1];
        Assert.True(2.8f - EndSpot.Inside - Across(nearest, node) < EndSpot.LeastRadius, "the test's node leaves room for a circle");
        var moved = ToAnNpc(new Vector3(-30, 0, 2), nearest, 1.8f) with { EndRange = 2.8f, FloorHint = node };
        for (var seed = 1; seed <= 10; seed++)
        {
            var plan = Plan(maps, moved, new TripVariation(seed));
            Assert.True(Vector3.Distance(Way(plan)[^1], nearest) < 0.05f, $"seed {seed}: ends at {Way(plan)[^1]}, not {nearest}");
            Assert.Equal(Way(plan)[^1], plan.EndSpot);
        }
    }

    [Fact]
    public void ARaisedNodeWhereNoDrawnSpotFitsEndsOnTheNearestGround()
    {
        // A node 1.8 yalms up against a face (the Darksteel spawn at 310.1/309.9/-81.0 stands 1.5 up): a spot a yalm across from it is
        // already past the raised margin, so every draw fails. The trip then walks onto the nearest ground rather than stopping on the
        // way at its usual distance, nearly 3 yalms from the node, where the game refuses the click.
        using var ground = Build(OpenWithCliff());
        var maps = new RealMaps(ground);
        var node = new Vector3(0.3f, 2f, 0);
        var nearest = Way(Plan(maps, ToAnNpc(new Vector3(-30, 0, 2), node, 1.8f) with { VariedEnd = false }, TripVariation.ExactMode))[^1];
        Assert.True(Across(nearest, node) > EndSpot.OffGround, "the test's node isn't off the ground");
        var moved = ToAnNpc(new Vector3(-30, 0, 2), nearest, 1.8f) with { EndRange = 2.8f, FloorHint = node };
        for (var seed = 1; seed <= 10; seed++)
        {
            var plan = Plan(maps, moved, new TripVariation(seed));
            Assert.True(Vector3.Distance(Way(plan)[^1], nearest) < 0.05f, $"seed {seed}: ends at {Way(plan)[^1]}, not {nearest}");
            Assert.Equal(Way(plan)[^1], plan.EndSpot);
        }
    }

    [Fact]
    public void ASpotAnotherPlayerStandsOnIsNotDrawn()
    {
        using var ground = Build(OpenWithDeck());
        var maps = new RealMaps(ground);
        var r = ToAnNpc(new Vector3(-30, 0, 0), Goal, 2.5f) with { EndRange = 3.5f };
        for (var seed = 1; seed <= 10; seed++)
        {
            var free = Assert.NotNull(Plan(maps, r, new TripVariation(seed)).EndSpot);
            var taken = Plan(maps, r with { Occupied = new[] { free } }, new TripVariation(seed)).EndSpot;
            if (taken is { } other)
                Assert.True(Across(other, free) >= EndSpot.AwayFromOthers, $"seed {seed}: {other} is {Across(other, free):0.00} from the player at {free}");
        }
    }

    [Fact]
    public void AfterGettingStuckOnTheWayToASpotNoLaterPlanDrawsASpotNearIt()
    {
        using var ground = Build(OpenWithDeck());
        var maps = new RealMaps(ground);
        var from = new Vector3(-30, 0, 0);
        var r = ToAnNpc(from, Goal, 2.5f) with { EndRange = 3.5f };
        for (var seed = 1; seed <= 10; seed++)
        {
            var blocked = Assert.NotNull(Plan(maps, r, new TripVariation(seed)).EndSpot);
            var variation = new TripVariation(seed) { BlockedEnd = blocked };
            var again = Plan(maps, r with { From = new Vector3(-12, 0, 9) }, variation);
            if (again.EndSpot is { } other)
                Assert.True(Vector3.Distance(other, blocked) >= EndSpot.AwayFromBlocked, $"seed {seed}: {other} is {Vector3.Distance(other, blocked):0.00} from the spot it got stuck on");
            // Not even as the spot kept from before.
            var kept = Plan(maps, r, variation with { EndSpot = blocked });
            Assert.NotEqual(blocked, kept.EndSpot);
        }
    }

    [Fact]
    public void ATripRemembersTheSpotItGotStuckOnForEveryLaterPlan()
    {
        // A wall across the way 4 yalms short of the spot: stuck, a step aside, a new way.
        var goal = new Vector3(0, 0, 30);
        var spot = new Vector3(-0.6f, 0, 28.6f);
        var r = new TripRequest(Vector3.Zero, goal, 2.5f, MayFly: false, MayMount: false, Mounted: false, Flying: false, Diving: false)
            { VariedEnd = true, EndRange = 3.5f };
        var trip = new Trip(r, 3, openAhead: null);
        trip.Planned(new TripPlan([new TripLeg(LegKind.Walk, [Vector3.Zero, spot])], false, "", null) { EndSpot = spot }, 0);
        var t = 0.0;
        var at = Vector3.Zero;
        for (; t < 30 && trip.Phase != TripPhase.Replanning; t += 1 / 30.0)
        {
            var o = trip.Tick(new TripSense(t, at, 0, Mounted: false, Flying: false, Diving: false, Busy: false));
            if (!o.Move) continue;
            var dir = Heading.Direction(o.Heading);
            at += new Vector3(dir.X, 0, dir.Z) * 0.2f;
            at.Z = MathF.Min(at.Z, 24.6f);
        }
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        Assert.Equal(spot, trip.Variation.BlockedEnd);
        // The stuck re-plan ends as asked; the ordinary re-plans after it still keep away from the spot.
        trip.Planned(new TripPlan([new TripLeg(LegKind.Walk, [at, goal - new Vector3(0, 0, 1)])], false, "", null), t);
        Assert.False(trip.Variation.TakeBest);
        Assert.Equal(spot, trip.Variation.BlockedEnd);
    }

    [Fact]
    public void AskingForTheSameGoalWithAnotherEndSettingStartsANewTrip()
    {
        var r = ToAnNpc(new Vector3(-30, 0, 0), Goal, 2.5f) with { EndRange = 3.5f };
        var driver = new TripDriver();
        driver.Go(r, 132, 0);
        Assert.Equal(GoResult.Same, driver.Go(r, 132, 0.5).Result);
        // An exact end now (a walk-up), or another reach: not the trip that may end anywhere inside 3.5.
        Assert.Equal(GoResult.Started, driver.Go(r with { VariedEnd = false, EndRange = 0 }, 132, 1).Result);
        Assert.Equal(GoResult.Started, driver.Go(r, 132, 1.5).Result);
        Assert.Equal(GoResult.Started, driver.Go(r with { EndRange = 2.8f }, 132, 2).Result);
    }

    [Fact]
    public void TheReplayCarriesTheVariedEndAndTheKeptSpot()
    {
        var r = ToAnNpc(new Vector3(-30, 0, 0), Goal);
        r = r with { EndRange = 3.5f };
        var kept = new TripVariation(4) { EndSpot = new Vector3(-1.25f, 0.1f, 0.75f), BlockedEnd = new Vector3(0.5f, -0.25f, 1.5f) };
        var text = TripReplay.Arguments(132, r, kept, null);
        Assert.Contains("--varied-end", text);
        Assert.Contains("--end-range 3.5", text);
        Assert.Contains("--end-spot -1.25/0.1/0.75", text);
        Assert.Contains("--blocked-end 0.5/-0.25/1.5", text);
        var replay = TripReplay.Read(text.Split(' '));
        Assert.Equal(kept, replay.Variation);
        Assert.Equal(r, replay.Request);
        Assert.True(replay.Request.VariedEnd);
        Assert.False(TripReplay.Read(TripReplay.Arguments(132, r with { VariedEnd = false }, new TripVariation(4), null).Split(' ')).Request.VariedEnd);
        Assert.Empty(TripReplay.Unknown(text.Split(' '), new HashSet<string>()));
    }

    /// <summary>Two searches can walk differently on the same map, and the version that replays may have turned its own since.</summary>
    [Fact]
    public void TheReplayCarriesWhichGroundSearchWasUsed()
    {
        var r = ToAnNpc(new Vector3(-30, 0, 0), Goal);
        foreach (var search in Enum.GetValues<WaySearch>())
        {
            var text = TripReplay.Arguments(132, r, new TripVariation(4), null, search: search);
            Assert.Contains($"--search {search.ToString().ToLowerInvariant()}", text);
            Assert.Equal(search, TripReplay.Read(text.Split(' ')).Search);
            Assert.Empty(TripReplay.Unknown(text.Split(' '), new HashSet<string>()));
        }
        var old = TripReplay.Arguments(132, r, new TripVariation(4), null);
        Assert.Null(TripReplay.Read(old.Split(' ')).Search);
        Assert.Throws<FormatException>(() => TripReplay.Read($"{old} --search dtour".Split(' ')));
    }

    [Fact]
    public void TheReplayCarriesTheGoalAsAskedBeforeItWasMovedOntoItsFloor()
    {
        // A varied end measures from the goal as asked (a node set in a cliff), so a replay that lost it would vary the end again.
        var r = ToAnNpc(new Vector3(-30, 0, 0), new Vector3(-0.6f, 0.2f, 0)) with
        {
            EndRange = 2.8f, Floor = RouteFloor.Nearby, FloorHint = new Vector3(0.1f, 1f, 0),
        };
        var text = TripReplay.Arguments(155, r, new TripVariation(4), null);
        Assert.Contains("--floor-hint 0.1/1/0", text);
        Assert.Equal(r, TripReplay.Read(text.Split(' ')).Request);
        Assert.Empty(TripReplay.Unknown(text.Split(' '), new HashSet<string>()));
        Assert.DoesNotContain("--floor-hint", TripReplay.Arguments(155, r with { FloorHint = null }, new TripVariation(4), null));
    }
}
