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
/// Routes keep off walls: the ground map tells how far the nearest wall is, how much room a stretch has to either side and
/// whether a whole line of corners can be walked; the planner then moves each ground corner a random 0.8 to 2 yalms off the
/// real wall where there is room, and leaves narrow passages, crossings and exact ends as they are.
/// </summary>
public class NavWallOffsetTests
{
    /// <summary>The map keeps this far off real walls already: its edge is the "wall" its answers measure to.</summary>
    private const float Radius = 0.4f;
    /// <summary>
    /// How far the map's edge really lies inside a wall's face: the radius in whole cells of 0.2 (0.4), and up to a cell more
    /// where the wall's face falls inside a cell.
    /// </summary>
    private const float LeastMargin = 0.35f, MostMargin = 0.65f;

    /// <summary>A distance the map measures to its edge, for a point <paramref name="fromFace"/> yalms from a wall's face.</summary>
    private static void FromFace(float fromFace, float measured)
        => Assert.InRange(measured, fromFace - MostMargin, fromFace - LeastMargin);

    private static readonly GroundSettings Settings = GroundSettings.Game with { TileCells = 200, MaxEdgeLength = 0 };

    private static GroundMap Build(ZoneScene scene)
    {
        var ground = new GroundMap(Settings);
        var builder = new GroundTileBuilder(Settings);
        foreach (var tile in GroundTileBuilder.TilesToBuild(scene, Settings)) ground.Add(builder.Build(scene, tile));
        return ground;
    }

    /// <summary>A floor with a wall (a 2-yalm-high block) along x = 20, from z = 0 to z = 30, a yalm thick.</summary>
    private static ZoneScene OneWall() => new ZoneScene.Builder()
        .Floor(-10, -10, 60, 60, 0)
        .Block(new Vector3(20, 0, 0), new Vector3(21, 2, 30))
        .Build();

    [Fact]
    public void TheMapTellsHowFarTheNearestWallIs()
    {
        using var ground = Build(OneWall());
        // 5 yalms from the wall's face: 5 less the map's own margin to its edge.
        var room = ground.WallDistance(new Vector3(15, 0.3f, 15), 10f);
        Assert.NotNull(room);
        FromFace(5, room.Value.Distance);
        // Put on the ground (the floor's top as the map holds it, within a cell).
        Assert.InRange(room.Value.At.Y, -0.05f, 0.25f);
        // Far from every wall: the reach asked for.
        Assert.Equal(3f, ground.WallDistance(new Vector3(40, 0, 40), 3f)!.Value.Distance, 3);
        // Off the map (inside the wall): no answer.
        Assert.Null(ground.WallDistance(new Vector3(20.5f, 0, 15), 3f));
    }

    [Fact]
    public void TheMapTellsTheRoomToEitherSideOfAStretch()
    {
        // A passage 4 yalms wide between two walls along z.
        var scene = new ZoneScene.Builder()
            .Floor(-10, -10, 60, 60, 0)
            .Block(new Vector3(18, 0, 0), new Vector3(20, 2, 40))
            .Block(new Vector3(24, 0, 0), new Vector3(26, 2, 40))
            .Build();
        using var ground = Build(scene);
        var along = ground.FreeWidth(new Vector3(21, 0, 5), new Vector3(21, 0, 35), 10f);
        Assert.NotNull(along);
        // Going +z, left is -x: the wall at x = 20 is a yalm away, the one at x = 24 three.
        Assert.Equal(-Vector3.UnitX, SideRoom.LeftOf(Vector3.UnitZ));
        FromFace(1, along.Value.Left);
        FromFace(3, along.Value.Right);
        // The passage's width between the map's edges: 4 less both margins.
        Assert.InRange(along.Value.Across, 4 - 2 * MostMargin, 4 - 2 * LeastMargin);
        // In the open: the reach both ways.
        Assert.Equal(new SideRoom(5f, 5f), ground.FreeWidth(new Vector3(40, 0, 10), new Vector3(40, 0, 30), 5f));
        // A stretch that runs past the passage's end into the open: the least room along it.
        var beyond = ground.FreeWidth(new Vector3(21, 0, 30), new Vector3(21, 0, 50), 10f)!.Value;
        Assert.InRange(beyond.Left, 0, 1);
        // A stretch with a piece off the ground: no answer.
        Assert.Null(ground.FreeWidth(new Vector3(10, 0, 19), new Vector3(30, 0, 19), 5f));
    }

    [Fact]
    public void TheMapTellsWhetherAWholeLineOfCornersCanBeWalked()
    {
        using var ground = Build(OneWall());
        // Round the wall's end: walkable. Through the wall: not. One bad piece spoils the line.
        Vector3[] round = [new(15, 0, 15), new(15, 0, 33), new(26, 0, 33), new(26, 0, 15)];
        Vector3[] through = [new(15, 0, 15), new(15, 0, 20), new(26, 0, 20), new(26, 0, 15)];
        Assert.True(ground.GroundPathClear(round));
        Assert.False(ground.GroundPathClear(through));
        Assert.False(ground.GroundPathClear([.. round, new Vector3(15, 0, 15)]));
        // The same answer as asking each piece.
        Assert.True(round.Zip(round.Skip(1)).All(p => ground.GroundTurnClear(p.First, p.Second)));
    }

    /// <summary>A real ground map as the planner asks it (no flight map); the room questions can be switched off.</summary>
    private sealed class RealMaps(GroundMap ground) : ITripMaps
    {
        public bool Rooms = true;
        /// <summary>A walk to answer with instead of the map's own search.</summary>
        public GroundPath? Given;

        public Task<NavAnswer<GroundPath?>> Walk(Vector3 from, Vector3 to, CancellationToken cancel)
            => Task.FromResult(new NavAnswer<GroundPath?>(NavStatus.Ready, Given ?? ground.FindPath(from, to)));
        public Task<NavStatus> FlightReady(CancellationToken cancel) => Task.FromResult(NavStatus.NoFlightMap);
        public Vector3? Lift(Vector3 point, AirMode mode) => null;
        public Vector3? AirNear(Vector3 point, AirMode mode, Vector3 from) => null;
        public AirPath Fly(Vector3 from, Vector3 to, AirMode mode) => AirPath.None(AirReason.StartNotFree);
        public NavAnswer<float?> GroundUnder(Vector3 point, float depth) => new(NavStatus.Ready, null);
        public bool? SmallIsland(Vector3 point) => ground.SmallIsland(point);
        public bool GroundTurnClear(Vector3 from, Vector3 to) => ground.GroundTurnClear(from, to);
        public bool GroundPathClear(IReadOnlyList<Vector3> points) => ground.GroundPathClear(points);
        public WallRoom? WallDistance(Vector3 point, float reach) => Rooms ? ground.WallDistance(point, reach) : null;
        public SideRoom? FreeWidth(Vector3 from, Vector3 to, float reach) => Rooms ? ground.FreeWidth(from, to, reach) : null;
    }

    private static TripPlan Plan(ITripMaps maps, TripRequest r, TripVariation? variation, TripTimeModel? times = null)
        => TripPlanner.Plan(maps, r, CancellationToken.None, variation: variation, times: times).GetAwaiter().GetResult();

    private static TripRequest OnFoot(Vector3 from, Vector3 to) => new(from, to, 1f, MayFly: false, MayMount: false, Mounted: false, Flying: false, Diving: false);

    /// <summary>Open ground with a block (10 by 30, 2 high) the walk from (10, 10) to (40, 10) goes round at its southern end.</summary>
    private static readonly Vector3 BlockLow = new(20, 0, 0), BlockHigh = new(30, 2, 30);
    private static readonly Vector3 West = new(10, 0, 10), East = new(40, 0, 10);

    private static ZoneScene OneBlock() => new ZoneScene.Builder().Floor(-10, -10, 70, 70, 0).Block(BlockLow, BlockHigh).Build();

    /// <summary>How far a point is, across, from the block's sides: the real wall.</summary>
    private static float ToBlock(Vector3 p)
    {
        var dx = MathF.Max(MathF.Max(BlockLow.X - p.X, 0), p.X - BlockHigh.X);
        var dz = MathF.Max(MathF.Max(BlockLow.Z - p.Z, 0), p.Z - BlockHigh.Z);
        return MathF.Sqrt(dx * dx + dz * dz);
    }

    private static IReadOnlyList<Vector3> Walk(TripPlan plan)
    {
        Assert.Null(plan.Failure);
        var leg = Assert.Single(plan.Legs);
        Assert.Equal(LegKind.Walk, leg.Kind);
        return leg.Points;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheWalkCanPassInFrontOfAPostEvenWhenSkippingOneCornerHitsIt(bool exact)
    {
        // Old Gridania. The whole search took the far side of the post, even though the road is open.
        using var ground = Build(new ZoneScene.Builder().Floor(-10, -10, 40, 50, 0)
            .Block(new Vector3(8.2f, 0, 17.7f), new Vector3(8.8f, 3, 18.3f)).Build());
        Vector3[] around = [Vector3.Zero, new(10, 0, 18), new(10, 0, 21), new(6, 0, 26), new(6.5f, 0, 31), new(6.5f, 0, 34)];
        Assert.True(ground.GroundPathClear(around));
        Assert.False(ground.GroundTurnClear(around[0], around[2]));
        Assert.True(ground.GroundTurnClear(around[0], around[^1]));

        var maps = new RealMaps(ground) { Given = new GroundPath(PathEnd.Complete, around) };
        var plan = Plan(maps, OnFoot(around[0], around[^1]), new TripVariation(2108641403, exact));
        var walk = Walk(plan);
        if (exact) Assert.Equal(new[] { around[0], around[^1] }, walk);
        Assert.True(ground.GroundPathClear(walk));
        Assert.All(walk, p => Assert.True(p.X < 8));
        Assert.True(plan.Legs[0].Length < 36);
    }

    [Fact]
    public void ABlockedLinePastTheRejoinStillAllowsTheShorterCut()
    {
        Vector3[] around = [Vector3.Zero, new(5, 0, 5), new(5, 0, 10), new(0, 0, 15), new(0.5f, 0, 16)];
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, around))
        {
            // Room along the line is ample, but the full segment to the goal crosses a gate.
            Clear = (from, to) => from != around[0] || to != around[^1],
        };
        var walk = Walk(Plan(maps, OnFoot(around[0], around[^1]), TripVariation.ExactMode));
        Assert.Equal(new[] { around[0], around[^2], around[^1] }, walk);
    }

    [Fact]
    public void TheWalkCanLeaveAnEdgeIfTheWholeShortcutIsWalkableAndItsInteriorIsWide()
    {
        using var ground = Build(OneWall());
        var start = ground.Nearest(new Vector3(21, 0, 4), 1f, 1f, walkOnly: true)!.Value + Vector3.UnitX * 0.02f;
        Vector3[] around = [start, new(30, 0, 20), new(30, 0, 23), new(27, 0, 38)];
        Assert.True(ground.GroundTurnClear(start, around[^1]), $"start {start}, wall {ground.WallDistance(start, 1)}");
        Assert.True(ground.FreeWidth(start, around[^1], 1f)!.Value.Left < Radius);

        var maps = new RealMaps(ground) { Given = new GroundPath(PathEnd.Complete, around) };
        var walk = Walk(Plan(maps, OnFoot(start, around[^1]), TripVariation.ExactMode));
        Assert.Equal(new[] { start, around[^1] }, walk);
    }

    [Fact]
    public void AShorterWalkNeedsRoomOnBothSidesOfTheNewLine()
    {
        Vector3[] around = [Vector3.Zero, new(4, 0, 5), new(4, 0, 10), new(0, 0, 15)];
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, around))
        {
            Room = (_, _, reach) => new SideRoom(reach, 0.1f),
        };
        var walk = Walk(Plan(maps, OnFoot(around[0], around[^1]), TripVariation.ExactMode));
        Assert.Contains(walk, p => p.X > 3);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AShortcutMustNotTurnAShortStepIntoASharpBendAtEitherEnd(bool reverse)
    {
        // Solution Nine. A shortcut across the bend left a 44 degree turn into a 0.72 yalm step.
        Vector3[] way = [new(-350, 0, 157.8f), new(-320, 0, 160), new(-308.8f, 0, 163),
            new(-308.4f, 0, 163.4f), new(-305.8f, 0, 167.8f), new(-305.4f, 0, 168.4f)];
        var (a, b) = (way[0], way[4]);
        if (reverse) Array.Reverse(way);
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, way))
        {
            Clear = (from, to) => (from == a && to == b) || (from == b && to == a)
                || (!way.Contains(from) && !way.Contains(to) && Vector3.Distance(from, to) > 35),
        };
        var walk = Walk(Plan(maps, OnFoot(way[0], way[^1]), TripVariation.ExactMode));
        Assert.Equal(way, walk);
    }

    [Fact]
    public void TheRunUpToATightCornerSurvivesAShortcut()
    {
        // A one-yalm step leads straight into a right angle. Keep the approach used to ease that bend.
        Vector3[] way = [Vector3.Zero, new(5, 0, 3), new(10, 0, 3), new(15, 0, 0), new(16, 0, 0), new(16, 0, 8)];
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, way))
        {
            Clear = (from, to) => !way.Contains(from) && !way.Contains(to) || from == way[0] && to == way[3],
        };
        var walk = Walk(Plan(maps, OnFoot(way[0], way[^1]), TripVariation.ExactMode));
        Assert.Contains(walk, p => p.Z > 2 && p.X < 12);
    }

    [Fact]
    public void TheMountDecisionUsesTheShorterWalk()
    {
        Vector3[] around = [Vector3.Zero, new(18, 0, 0), new(18, 0, 6), new(0, 0, 6)];
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, around));
        var plan = Plan(maps, OnFoot(around[0], around[^1]) with { MayMount = true }, TripVariation.ExactMode);
        // Keep the original route for comparison against alternatives, then shorten the chosen walk.
        Assert.Equal(around, Walk(Assert.Single(plan.Considered).Plan));
        Assert.Equal(new[] { around[0], around[^1] }, Walk(plan));
        Assert.False(plan.MountFirst);
    }

    [Theory]
    [InlineData(2f)]
    [InlineData(8f)]
    [InlineData(18f)]
    public void AShortcutDoesNotGrazeAPostEvenNearTheEnds(float z)
    {
        using var ground = Build(new ZoneScene.Builder().Floor(-10, -10, 40, 40, 0)
            .Block(new Vector3(10.75f, 0, z - 0.3f), new Vector3(11.35f, 3, z + 0.3f)).Build());
        Vector3[] around = [new(10, 0, 0), new(6, 0, 5), new(6, 0, 15), new(10, 0, 20)];
        Assert.True(ground.GroundTurnClear(around[0], around[^1]));
        Assert.True(ground.WallDistance(new Vector3(10, 0, z), 1f)!.Value.Distance < Radius);

        var maps = new RealMaps(ground) { Given = new GroundPath(PathEnd.Complete, around) };
        var walk = Walk(Plan(maps, OnFoot(around[0], around[^1]), TripVariation.ExactMode));
        Assert.Contains(walk, p => p.X < 7);
    }

    [Fact]
    public void MovedCornersKeepOffTheRealWallWhereThereIsRoomAndStayOnTheMap()
    {
        using var ground = Build(OneBlock());
        var maps = new RealMaps(ground);
        var r = OnFoot(West, East);
        // Today's way: two corners hugging the block's southern corners, on the map's edge.
        var today = ground.FindPath(West, East).Corners;
        Assert.Equal(4, today.Count);
        Assert.All(today.Skip(1).Take(2), c => Assert.InRange(ground.WallDistance(c, 3)!.Value.Distance, 0f, 0.05f));
        var exact = Walk(Plan(maps, r, TripVariation.ExactMode));
        var moved = 0;
        for (var seed = 1; seed <= 12; seed++)
        {
            // With the corner arcs on, as the trip walks it.
            var way = Walk(Plan(maps, r, new TripVariation(seed)));
            if (!way.SequenceEqual(exact)) moved++;
            // The start and the end stay.
            Assert.Equal(today[0], way[0]);
            Assert.Equal(today[^1], way[^1]);
            foreach (var p in way.Skip(1).Take(way.Count - 2))
            {
                if (today.Contains(p)) continue;
                // Every moved corner and every point of the arcs on them: at least 0.8 off the real wall as the map measures it
                // (its edge plus the radius), on the map, and measured from the block itself.
                var room = ground.WallDistance(p, 5);
                Assert.NotNull(room);
                Assert.True(room.Value.Distance + Radius >= 0.8f - 0.01f, $"seed {seed}: {p} is {room.Value.Distance + Radius:0.00} off the wall");
                Assert.True(ToBlock(p) >= 0.8f, $"seed {seed}: {p} is {ToBlock(p):0.00} from the block");
            }
            Assert.True(ground.GroundPathClear(way), $"seed {seed}: the moved way can't be walked");
        }
        Assert.True(moved >= 10, $"only {moved} of 12 ways moved");
    }

    /// <summary>
    /// Plans the walk with several seeds and checks every point that isn't one of today's corners: on the map, at least 0.8 off
    /// the real wall as the map measures it, at least <paramref name="least"/> from the real obstacle (<paramref name="toWall"/>),
    /// on the floor <paramref name="floor"/> gives for it, and the whole way walkable. Some ways must move.
    /// </summary>
    private static void CheckMoved(GroundMap ground, TripRequest r, Func<Vector3, float> toWall, float least, Func<Vector3, float> floor)
    {
        var maps = new RealMaps(ground);
        var exact = Walk(Plan(maps, r, TripVariation.ExactMode));
        var moved = 0;
        for (var seed = 1; seed <= 10; seed++)
        {
            var way = Walk(Plan(maps, r, new TripVariation(seed)));
            if (!way.SequenceEqual(exact)) moved++;
            // Every piece the pass changed (one with a point not among today's corners) can be walked.
            for (var i = 1; i < way.Count; i++)
                if (!exact.Contains(way[i - 1]) || !exact.Contains(way[i]))
                    Assert.True(ground.GroundTurnClear(way[i - 1], way[i]), $"seed {seed}: {way[i - 1]} -> {way[i]} can't be walked");
            foreach (var p in way.Skip(1).Take(way.Count - 2).Where(p => !exact.Contains(p)))
            {
                var room = ground.WallDistance(p, 5);
                Assert.NotNull(room);
                Assert.True(room.Value.Distance + Radius >= 0.8f - 0.01f, $"seed {seed}: {p} is {room.Value.Distance + Radius:0.00} off the wall by the map");
                Assert.True(toWall(p) >= least, $"seed {seed}: {p} is {toWall(p):0.00} from the obstacle");
                Assert.True(MathF.Abs(p.Y - floor(p)) <= 0.35f, $"seed {seed}: {p} isn't on its floor ({floor(p):0.00})");
            }
        }
        Assert.True(moved >= 7, $"only {moved} of 10 ways moved");
    }

    /// <summary>
    /// A corner the map gives already well off the wall (here 2.2 yalms from the block's corner, its legs 1.58 off the block's
    /// sides) isn't moved, but its arc must still keep 0.8 off the real wall: a full arc on foot would cut in to about 0.65
    /// from the block's corner (walkable on the map, but nearer than 0.8), so the arc is made tighter or the corner stays.
    /// </summary>
    [Fact]
    public void AnUnmovedCornerAlreadyOffTheWallKeepsItsDistanceWithItsArc()
    {
        using var ground = Build(OneBlock());
        const float e = 1.58f;
        Vector3[] given = [new(20 - e, 0, 10), new(20 - e, 0, -e), new(30 + e, 0, -e), new(30 + e, 0, 10)];
        var maps = new RealMaps(ground) { Given = new GroundPath(PathEnd.Complete, given, polygons: 9) };
        Assert.All(given.Skip(1).Take(2), c => Assert.True(ground.WallDistance(c, 5)!.Value.Distance + Radius >= 0.8f));
        foreach (var variation in new[] { TripVariation.ExactMode, new TripVariation(3), new TripVariation(9) })
        {
            var way = Walk(Plan(maps, OnFoot(given[0], given[^1]), variation));
            Assert.True(ground.GroundPathClear(way), string.Join(" ", way));
            foreach (var p in way.Where(p => !given.Contains(p)))
            {
                var room = ground.WallDistance(p, 5);
                Assert.NotNull(room);
                Assert.True(room.Value.Distance + Radius >= 0.8f - 0.01f, $"{p} is {room.Value.Distance + Radius:0.00} off the wall by the map");
            }
        }
    }

    [Fact]
    public void TheOtherWayRoundTheCornersMoveOffTheWallAsWell()
    {
        // The same block walked east to west: the walk turns the other way at each corner.
        using var ground = Build(OneBlock());
        CheckMoved(ground, OnFoot(East, West), ToBlock, 0.8f, _ => 0f);
    }

    [Fact]
    public void OnASlopeTheMovedCornersStayOnTheSlope()
    {
        // The floor climbs a yalm every ten yalms northwards; the block stands on it.
        static float Height(Vector3 p) => 0.1f * p.Z;
        var builder = new ZoneScene.Builder();
        var slope = builder.Mesh(new[] { new Vector3(-10, -1, -10), new Vector3(70, -1, -10), new Vector3(70, 7, 70), new Vector3(-10, 7, 70) }, new[] { 0, 2, 1, 0, 3, 2 });
        builder.Place(slope, Matrix4x4.Identity, origin: ColliderOrigin.Terrain);
        builder.Block(new Vector3(20, -3, 0), new Vector3(30, 10, 30));
        using var ground = Build(builder.Build());
        CheckMoved(ground, OnFoot(West with { Y = Height(West) }, East with { Y = Height(East) }), ToBlock, 0.8f, Height);
    }

    [Fact]
    public void UnderAnUpperFloorTheMovedCornersStayOnTheirOwnFloor()
    {
        // A deck 4 yalms up over the whole ground, high enough to walk under: the corners round the block below stay below.
        var scene = new ZoneScene.Builder()
            .Floor(-10, -10, 70, 70, 0)
            .Block(BlockLow, BlockHigh)
            .Block(new Vector3(-10, 4, -10), new Vector3(70, 4.3f, 70))
            .Build();
        using var ground = Build(scene);
        CheckMoved(ground, OnFoot(West, East), ToBlock, 0.8f, _ => 0f);
    }

    [Fact]
    public void RoundACurvedObstacleTheMovedCornersKeepOffIt()
    {
        // A round pillar of radius 6 between the two ends. Its outline is simplified on the map, so 0.8 off its edge by the map can
        // come to a little less off the real curve: never under 0.6 (ticket 06's comments).
        var centre = new Vector3(25, 0, 10);
        var builder = new ZoneScene.Builder().Floor(-10, -10, 70, 70, 0);
        builder.Place(builder.Mesh(UnitShapes.Cylinder), Matrix4x4.CreateScale(6, 2, 6) * Matrix4x4.CreateTranslation(centre + new Vector3(0, 1, 0)));
        using var ground = Build(builder.Build());
        CheckMoved(ground, OnFoot(new Vector3(10, 0, 9), new Vector3(40, 0, 11)),
            p => Vector2.Distance(new(p.X, p.Z), new(centre.X, centre.Z)) - 6, 0.6f, _ => 0f);
    }

    /// <summary>
    /// The corners alone (the arcs are tested above): each moved corner 0.8 to 2 yalms off the real wall, on the map. A
    /// crossing at the start keeps the walk's corners from being rounded, so the moved corners themselves are seen.
    /// </summary>
    [Fact]
    public void MovedCornersAreWithinTheirDistanceOfTheWall()
    {
        using var ground = Build(OneBlock());
        var today = ground.FindPath(West, East).Corners;
        var start = today[0] - new Vector3(3, 0, 0);
        var walk = new GroundPath(PathEnd.Complete, [start, .. today], polygons: 9, links: [new(0, 5u, LinkKind.WalkOver)]);
        var maps = new RealMaps(ground) { Given = walk };
        var corners = 0;
        for (var seed = 1; seed <= 12; seed++)
        {
            var way = Corners(Plan(maps, OnFoot(start, East), new TripVariation(seed)));
            Assert.Equal(walk.Corners.Count, way.Count);
            // The walk-over's corner after it stays; the two corners round the block are moved.
            foreach (var corner in way.Skip(2).Take(2))
            {
                if (today.Contains(corner)) continue;
                corners++;
                var room = ground.WallDistance(corner, 5);
                Assert.NotNull(room);
                Assert.InRange(room.Value.Distance + Radius, 0.8f - 1e-3f, 2.0f + 0.05f);
                Assert.Equal(room.Value.At, corner);
                // From the block itself: never nearer than 0.8 (the map's edge lies a little more than the radius inside the
                // wall, so up to a few tenths more than 2).
                Assert.InRange(ToBlock(corner), 0.8f, 2.0f + MostMargin - Radius);
            }
        }
        Assert.True(corners >= 20, $"only {corners} of 24 corners moved");
    }

    [Fact]
    public void TheSameSeedGivesTheSameOffsetsAndDifferentSeedsDiffer()
    {
        using var ground = Build(OneBlock());
        var maps = new RealMaps(ground);
        var r = OnFoot(West, East);
        var ways = Enumerable.Range(1, 6).Select(seed => Walk(Plan(maps, r, new TripVariation(seed)))).ToList();
        Assert.Equal(ways[0], Walk(Plan(maps, r, new TripVariation(1))));
        Assert.Equal(ways[3], Walk(Plan(maps, r, new TripVariation(4))));
        // Every seed its own way.
        Assert.Equal(ways.Count, ways.Select(w => string.Join(";", w)).Distinct().Count());
        // The corner arcs, made on the moved corners, are still checked against the map: every piece can be walked.
        Assert.All(ways, w => Assert.True(ground.GroundPathClear(w), string.Join(" ", w)));
    }

    [Fact]
    public void ExactModeGivesTodaysCorners()
    {
        using var ground = Build(OneBlock());
        var maps = new RealMaps(ground);
        var r = OnFoot(West, East);
        // Today's way: the corner arcs on the corners as the map gives them, with nothing to say how far the walls are.
        maps.Rooms = false;
        var today = Walk(Plan(maps, r, new TripVariation(5)));
        maps.Rooms = true;
        foreach (var seed in new[] { 0, 5, 77 })
            Assert.Equal(today, Walk(Plan(maps, r, new TripVariation(seed, Exact: true))));
        Assert.NotEqual(today, Walk(Plan(maps, r, new TripVariation(5))));
    }

    /// <summary>
    /// A passage 1.8 yalms wide with a bend: going north from its open southern end, then east to its closed end. Its walls
    /// are on whole cells, so the map's ground in it is a cell or two across.
    /// </summary>
    private static ZoneScene Passage() => new ZoneScene.Builder()
        .Floor(-10, -10, 40, 40, 0)
        .Block(new Vector3(-2, 0, 0), new Vector3(0, 2, 24))
        .Block(new Vector3(-2, 0, 22), new Vector3(24, 2, 24))
        .Block(new Vector3(22, 0, 18), new Vector3(24, 2, 24))
        .Block(new Vector3(1.4f, 0, 0), new Vector3(22, 2, 20.6f))
        .Build();

    [Fact]
    public void InAPassageTooNarrowForTheOffsetTheRouteIsTodaysAndCountsAsNarrow()
    {
        using var ground = Build(Passage());
        var maps = new RealMaps(ground);
        var r = OnFoot(new Vector3(0.9f, 0, -5), new Vector3(20, 0, 21.1f));
        var exact = Plan(maps, r, TripVariation.ExactMode);
        var way = Walk(exact);
        // The way goes up the passage and round its bend.
        Assert.True(way.Count >= 4, string.Join(" ", way));
        Assert.Contains(way, p => p.Z > 19 && p.X < 2);
        Assert.True(way[^1].X > 19, string.Join(" ", way));
        // Under 0.5 of the map's ground across (under 1.5 between the real walls as the map measures them): no corner can keep
        // 0.8 off both walls.
        Assert.InRange(ground.FreeWidth(new Vector3(0.9f, 0, 5), new Vector3(0.9f, 0, 15), 3)!.Value.Across, 0.05f, 0.45f);
        for (var seed = 1; seed <= 8; seed++)
        {
            Assert.Equal(way, Walk(Plan(maps, r, new TripVariation(seed))));
        }
        // About 40 yalms of it run between walls under 1.5 apart (the passage, not the open ground before it): a narrow passage
        // in the score, at 1 second per 20 yalms.
        Assert.InRange(exact.Risk.Narrow, 36 / RouteRisk.NarrowStretch, 45 / RouteRisk.NarrowStretch);
        Assert.Contains("narrow", exact.Risk.ToString());
    }

    /// <summary>Maps whose every passage is narrow (0.4 yalms of ground across), counting how often they are asked.</summary>
    private sealed class NarrowEverywhere(GroundPath walk) : ITripMaps
    {
        public int Asked;

        public Task<NavAnswer<GroundPath?>> Walk(Vector3 from, Vector3 to, CancellationToken cancel) => Task.FromResult(new NavAnswer<GroundPath?>(NavStatus.Ready, walk));
        public Task<NavStatus> FlightReady(CancellationToken cancel) => Task.FromResult(NavStatus.NoFlightMap);
        public Vector3? Lift(Vector3 point, AirMode mode) => null;
        public Vector3? AirNear(Vector3 point, AirMode mode, Vector3 from) => null;
        public AirPath Fly(Vector3 from, Vector3 to, AirMode mode) => AirPath.None(AirReason.StartNotFree);
        public NavAnswer<float?> GroundUnder(Vector3 point, float depth) => new(NavStatus.Ready, null);
        public bool? SmallIsland(Vector3 point) => false;
        public bool GroundTurnClear(Vector3 from, Vector3 to) => true;
        public SideRoom? FreeWidth(Vector3 from, Vector3 to, float reach)
        {
            Asked++;
            return new SideRoom(0.2f, 0.2f);
        }
    }

    [Fact]
    public void AVeryLongNarrowWalkCountsAsNarrowAllAlongWithinTheProbeCap()
    {
        // One straight walk of 1,500 yalms, narrow all along: all of it is priced, not just its first 600 yalms, and the map is
        // still asked no more often than the cap.
        var maps = new NarrowEverywhere(new GroundPath(PathEnd.Complete, [Vector3.Zero, new Vector3(0, 0, 1500)], polygons: 2));
        var plan = Plan(maps, OnFoot(Vector3.Zero, new Vector3(0, 0, 1500)), TripVariation.ExactMode);
        Assert.Equal(1500 / RouteRisk.NarrowStretch * RouteRisk.NarrowSeconds, plan.Risk.Narrow, 1);
        Assert.InRange(maps.Asked, 1, RouteRisk.MostNarrowProbes);
    }

    [Fact]
    public void ACancelledPlanStopsAskingTheMap()
    {
        var maps = new NarrowEverywhere(new GroundPath(PathEnd.Complete, [Vector3.Zero, new Vector3(0, 0, 300)], polygons: 2));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => TripPlanner.Plan(maps, OnFoot(Vector3.Zero, new Vector3(0, 0, 300)), cancelled.Token,
            variation: new TripVariation(3)).GetAwaiter().GetResult());
        Assert.Equal(0, maps.Asked);
    }

    /// <summary>
    /// Maps that answer with a given walk, where a wall stands right at each of its corners and nowhere else (a corner's wall
    /// distance is how far it is from the walk's nearest corner), with plenty of room beside.
    /// </summary>
    private sealed class CornerWalls(GroundPath walk) : ITripMaps
    {
        /// <summary>Whether a changed piece of the walk fits (everything, unless told).</summary>
        public Func<IReadOnlyList<Vector3>, bool> Fits = _ => true;
        public Func<Vector3, Vector3, bool> Clear = (_, _) => true;
        /// <summary>The room beside a stretch (plenty both ways, unless told).</summary>
        public Func<Vector3, Vector3, float, SideRoom?> Room = (_, _, reach) => new SideRoom(reach, reach);

        /// <summary>The corners that stand at a wall (all of them, unless told).</summary>
        public IReadOnlyList<Vector3>? Walls;

        public float ToCorner(Vector3 p) => (Walls ?? walk.Corners).Min(c => Vector3.Distance(c, p));

        public Task<NavAnswer<GroundPath?>> Walk(Vector3 from, Vector3 to, CancellationToken cancel) => Task.FromResult(new NavAnswer<GroundPath?>(NavStatus.Ready, walk));
        public Task<NavStatus> FlightReady(CancellationToken cancel) => Task.FromResult(NavStatus.NoFlightMap);
        public Vector3? Lift(Vector3 point, AirMode mode) => null;
        public Vector3? AirNear(Vector3 point, AirMode mode, Vector3 from) => null;
        public AirPath Fly(Vector3 from, Vector3 to, AirMode mode) => AirPath.None(AirReason.StartNotFree);
        public NavAnswer<float?> GroundUnder(Vector3 point, float depth) => new(NavStatus.Ready, null);
        public bool? SmallIsland(Vector3 point) => false;
        public bool GroundTurnClear(Vector3 from, Vector3 to) => Clear(from, to);
        public bool GroundPathClear(IReadOnlyList<Vector3> points) => Fits(points);
        public WallRoom? WallDistance(Vector3 point, float reach) => new WallRoom(point, MathF.Min(ToCorner(point), reach));
        public SideRoom? FreeWidth(Vector3 from, Vector3 to, float reach) => Room(from, to, reach);
    }

    /// <summary>A zigzag of nine corners with 90-degree bends every 10 yalms.</summary>
    private static readonly Vector3[] Zigzag = Enumerable.Range(0, 9).Select(i => new Vector3((i + 1) / 2 * 10, 0, i / 2 * 10)).ToArray();

    private static IReadOnlyList<Vector3> Corners(TripPlan plan)
    {
        Assert.Null(plan.Failure);
        return plan.Legs.SelectMany((l, i) => i == 0 ? l.Points : l.Points.Skip(1)).ToList();
    }

    [Theory]
    [InlineData(LinkKind.Jump)]
    [InlineData(LinkKind.Drop)]
    [InlineData(LinkKind.Door)]
    [InlineData(LinkKind.WalkOver)]
    public void ACrossingsCornersAndTheCornerLeadingUpToItStay(LinkKind kind)
    {
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, Zigzag, polygons: 9, links: [new(4, 5u, kind)]));
        var way = Corners(Plan(maps, OnFoot(Zigzag[0], Zigzag[^1]), new TripVariation(3)));
        Assert.Equal(Zigzag.Length, way.Count);
        for (var i = 0; i < Zigzag.Length; i++)
        {
            // The start, the end, the crossing (corners 4 and 5) and its run-up (corner 3) stay; every other corner moves.
            if (i is 0 or 3 or 4 or 5 or 8) Assert.Equal(Zigzag[i], way[i]);
            else Assert.InRange(Vector3.Distance(Zigzag[i], way[i]), WallOffsets.Least - Radius - 1e-3f, WallOffsets.Most - Radius + 1e-3f);
        }
    }

    public static TheoryData<int> MarketBoardSeeds()
    {
        var seeds = new TheoryData<int> { 1117428601, 144787397 };
        for (var seed = 0; seed < 50; seed++) seeds.Add(seed);
        return seeds;
    }

    [Theory]
    [MemberData(nameof(MarketBoardSeeds))]
    public void RidingPastTheMarketBoardDoesNotTurnAShallowBendIntoTwoSharpTurns(int seed)
    {
        // The Lavender Beds. The two corners 0.45 yalms apart turn by 2 and 14 degrees.
        // Only the second would move away from the wall. Neither has room for a rounding arc.
        Vector3[] raw = [new(-850.8f, 2.2f, -629.6f), new(-828f, 4.8f, -624f), new(-823.2f, 5.4f, -621.8f),
            new(-822.8f, 5.4f, -621.6f), new(-806.7625f, 5.718535f, -607.9911f)];
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, raw));
        var request = OnFoot(raw[0], raw[^1]) with { MayMount = true, Mounted = true };
        var way = Walk(Plan(maps, request, new TripVariation(seed)));
        Assert.Equal(raw[0], way[0]);
        Assert.Equal(raw[^1], way[^1]);
        Assert.Equal(raw[2..], way.TakeLast(3));
        NoSharpTurns(way);
    }

    [Theory]
    [InlineData(1117428601)]
    [InlineData(144787397)]
    public void OneOffsetCannotTurnANearlyStraightStepIntoALongerZigzag(int seed)
    {
        // Only the second corner moves. It pulls a 1.6-yalm step past the two-yalm
        // minimum for an arc, but the resulting turn still cannot be rounded at riding speed.
        Vector3[] raw = [new(0, 0, 0), new(8, 0, 0), new(9.6f, 0, 0.06f), new(17.6f, 0, 3.06f)];
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, raw));
        var request = OnFoot(raw[0], raw[^1]) with { MayMount = true, Mounted = true };
        NoSharpTurns(Walk(Plan(maps, request, new TripVariation(seed))));
    }

    [Fact]
    public void MovingBothEndsOfAShortStretchApartCannotIntroduceASharpSwitchback()
    {
        // The middle stretch grows from 1.84 to 2.43 yalms. It is still too tight to round at riding speed.
        Vector3[] raw = [new(0, 0, 0), new(8, 0, 0), new(9.8f, 0, 0.4f), new(18, 0, 0.4f)];
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, raw))
        {
            Room = (_, _, _) => new SideRoom(1.35f, 4f),
        };
        var request = OnFoot(raw[0], raw[^1]) with { MayMount = true, Mounted = true };
        var way = Walk(Plan(maps, request, new TripVariation(144787397)));
        NoSharpTurns(way);
    }

    [Fact]
    public void ASidewaysMoveCannotSharpenAShortBendToNearlyARightAngle()
    {
        // Zone 621, walk 55. The second turn was already sharp (48 degrees).
        Vector3[] raw = [new(288, 18.6f, -384), new(311.2f, 22, -383.6f), new(312.4f, 22.2f, -383.6f),
            new(329.2f, 22.4f, -402.4f)];
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, raw));
        var way = new WallOffsets(maps, new TripVariation(55)).Move(raw, new HashSet<int>());
        Assert.Equal(raw, way);
    }

    [Fact]
    public void AShortStepBetweenTwoTurnsInTheSameDirectionCannotSwingSideways()
    {
        // Limsa, walk 10. The first turn sharpened from 28 to 76 degrees without ever reversing.
        Vector3[] raw = [new(-406, 3.8f, 69.8f), new(-406.6f, 3.8f, 49.2f),
            new(-406.4f, 4, 48.8f), new(-400.6f, 5, 48.8f)];
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, raw))
        {
            Room = (_, _, _) => new SideRoom(1.23564f, 4f),
        };
        var way = new WallOffsets(maps, new TripVariation(10)).Move(raw, new HashSet<int> { 2 });
        Assert.Equal(raw, way);
    }

    [Fact]
    public void AShortFirstStepCannotTurnSidewaysEvenWithoutANeighbouringBend()
    {
        // Zone 956, walk 61. The walk starts just 0.2 yalms from the first corner.
        Vector3[] raw = [new(218.6f, 87, -494.59998f), new(218.6f, 87, -494.4f), new(209, 78.4f, -459.6f)];
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, raw));
        NoSharpTurns(new WallOffsets(maps, new TripVariation(61)).Move(raw, new HashSet<int>()));
    }

    [Fact]
    public void ReconnectingToTheNextOffsetCannotSplitABendIntoOppositeTurns()
    {
        // Zone 956, walk 119. The corner at 320 stays put. The two offsets after it
        // wrap one obstacle. Keeping just the last makes a left-right at the end.
        Vector3[] raw = [new(284, 81.8f, -280.8f), new(317.2f, 85.8f, -289), new(318.2f, 86.4f, -288.8f),
            new(320, 87, -288), new(327.6f, 84.600006f, -293.4f), new(328.2f, 84.600006f, -294),
            new(334f, 84.8822f, -300.7f)];
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, raw));
        var way = new WallOffsets(maps, new TripVariation(119)).Move(raw, new HashSet<int> { 3 });
        NoSharpTurns(way.Take(4).ToArray());
        Assert.Equal(raw[3..], way.Skip(3));
    }

    [Fact]
    public void AReconnectedOffsetCannotStretchAShortBendIntoASwitchback()
    {
        // Both corners moved away from the same wall. Keeping the last one alone
        // would stretch the 1.69-yalm step to 2.2 and leave a 56-degree turn.
        Vector3[] raw = [new(4, 0, 0), new(6.75f, 0, 0), new(8, 0, 0), new(9.68f, 0, 0.1766f),
            new(17.68f, 0, 3.3766f)];
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, raw))
        {
            Room = (_, _, _) => new SideRoom(2.35f, 4f),
        };
        NoSharpTurns(new WallOffsets(maps, new TripVariation(1)).Move(raw, new HashSet<int>()));
    }

    [Fact]
    public void ASharperCornerThatTakesTheTurnOffASharperNeighbourKeepsItsOffset()
    {
        // Zone 340, walk 7. Only the corner before a 0.6-yalm step stands at a wall. Moving it sharpens it from 35 degrees,
        // but the 76-degree corner after the step eases: the walk is no sharper there than before.
        Vector3[] raw = [new(9.8f, 2.8f, 196.8f), new(3.2f, 2.8f, 197.2f), new(2.6f, 2.8f, 197.2f), new(-0.8f, 2.2f, 196.2f),
            new(-8, 0.8f, 191.2f), new(-8.6f, 0.6f, 191.2f), new(-8.8f, 0.2f, 192), new(-10.4f, 0.2f, 214.6f),
            new(-10.4f, 0.2f, 216.8f), new(-9.2f, 0.2f, 234.8f), new(-2, 0.73f, 241.3f)];
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, raw)) { Walls = [raw[4]] };
        var way = new WallOffsets(maps, new TripVariation(7)).Move(raw, new HashSet<int>());
        Assert.NotEqual(raw[4], way[4]);
        Assert.True(Sharpest(way) >= Sharpest(raw), $"sharper than the map's own walk: {string.Join(" ", way)}");
    }

    // Corner 2 sits between a 10-yalm and a 0.6-yalm step; only it moved. On the map it turns 35 degrees and the
    // next corner 76: moving it to 66 eases the next to 46, so the walk is no sharper there.
    private static readonly Vector3[] SharedBend = [new(0, 0, 0), new(10, 0, 0), new(20, 0, 0), new(20.491f, 0, -0.344f),
        new(16.908f, 0, -9.68f), new(13.324f, 0, -19.016f)];

    [Fact]
    public void AShortBendMaySharpenWhenItsOwnMoveEasesTheSharperNextCorner()
    {
        Vector3[] way = [.. SharedBend];
        way[2] = new(20.249f, 0, 0.175f);
        Assert.False(WallOffsets.SpoilsTurn(SharedBend, way, 2));
    }

    [Fact]
    public void AShortBendMayNotSharpenPastTheSharpestCornerBesideIt()
    {
        // The next corner turns 60 on the map. Moving corner 2 to 75 eases it to 20, but 75 is sharper than anything there was.
        Vector3[] original = [new(0, 0, 0), new(10, 0, 0), new(20, 0, 0), new(20.491f, 0, -0.344f), new(19.62f, 0, -10.306f),
            new(18.748f, 0, -20.268f)];
        Vector3[] way = [.. original];
        way[2] = new(20.375f, 0, 0.078f);
        Assert.True(WallOffsets.SpoilsTurn(original, way, 2));
    }

    [Fact]
    public void EasingTheNextCornerDoesNotExcuseAShortLeftRightBeforeIt()
    {
        // Corner 2 sharpens from 45 to 75 and eases the 76-degree corner after it by a fraction, but the straight corner
        // before it swings 30 degrees the other way across a 1.5-yalm step.
        Vector3[] original = [new(0, 0, 0), new(10, 0, 0), new(11.5f, 0, 0), new(12.207f, 0, -0.707f), new(7.057f, 0, -9.279f),
            new(1.906f, 0, -17.85f)];
        Vector3[] way = [.. original];
        way[2] = new(10.959f, 0, 0.549f);
        Assert.True(WallOffsets.SpoilsTurn(original, way, 2));
    }

    /// <summary>The cosine of a walk's sharpest turn.</summary>
    private static float Sharpest(IReadOnlyList<Vector3> way)
    {
        var least = 1f;
        for (var i = 1; i < way.Count - 1; i++)
        {
            var incoming = (way[i] - way[i - 1]) with { Y = 0 };
            var outgoing = (way[i + 1] - way[i]) with { Y = 0 };
            least = MathF.Min(least, Vector3.Dot(incoming, outgoing) / (incoming.Length() * outgoing.Length()));
        }
        return least;
    }

    [Fact]
    public void AnExistingGentleSBendKeepsItsWallClearance()
    {
        Vector3[] raw = [new(0, 0, 0), new(8, 0, 0), new(9.8f, 0, 0.2f), new(18, 0, 0.2f)];
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, raw))
        {
            Room = (_, _, _) => new SideRoom(0.85f, 4f),
        };
        var way = new WallOffsets(maps, new TripVariation(55)).Move(raw, new HashSet<int>());
        NoSharpTurns(way);
        Assert.True(way[1].Z < raw[1].Z);
        Assert.True(way[2].Z > raw[2].Z);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UndoingAnOffsetKeepsOnlyCheckedConnectionsToTheNextOffset(bool clear)
    {
        Vector3[] raw = [new(0, 0, 0), new(5, 0, 0), new(10, 0, 2), new(10.4f, 0, 2.2f),
            new(20, 0, 11), new(30, 0, 12)];
        var checks = new List<(Vector3 From, Vector3 At, Vector3 To)>();
        var joins = new List<(Vector3 From, Vector3 To)>();
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, raw))
        {
            Fits = piece =>
            {
                checks.Add((piece[0], piece[1], piece[2]));
                return true;
            },
            Clear = (from, to) =>
            {
                joins.Add((from, to));
                return clear;
            },
        };
        var way = new WallOffsets(maps, new TripVariation(144787397)).Move(raw, new HashSet<int> { 2 });
        var kept = Assert.Single(checks, c => c.From == raw[0] && c.To == raw[2]);
        Assert.NotEqual(raw[1], kept.At);
        // The next offset was checked from the rejected point. Keeping it requires a new forward check.
        var rejected = Assert.Single(checks, c => c.From == raw[2] && c.To == raw[4]);
        Assert.NotEqual(raw[3], rejected.At);
        var dependent = Assert.Single(checks, c => c.To == raw[5]);
        Assert.Equal(rejected.At, dependent.From);
        Assert.NotEqual(raw[4], dependent.At);
        Assert.Equal((raw[3], dependent.At), Assert.Single(joins));
        Assert.Equal([raw[0], kept.At, raw[2], raw[3], clear ? dependent.At : raw[4], raw[5]], way);
    }

    private static void NoSharpTurns(IReadOnlyList<Vector3> way)
    {
        for (var i = 1; i < way.Count - 1; i++)
        {
            var incoming = (way[i] - way[i - 1]) with { Y = 0 };
            var outgoing = (way[i + 1] - way[i]) with { Y = 0 };
            var size = incoming.Length() * outgoing.Length();
            Assert.True(Vector3.Dot(incoming, outgoing) >= MathF.Cos(RiddenTurn.SharpCorner) * size,
                $"sharp turn at {way[i]} in {string.Join(" ", way)}");
        }
    }

    [Fact]
    public void OffsetsAtCloselySpacedCornersDoNotMakeThePathDoubleBack()
    {
        // Limsa Lower Decks. The middle corner is only 0.2 yalms from the next one.
        Vector3[] raw = [new(-395.1f, 3.2f, 77.4f), new(-397.8f, 3.4f, 73.6f), new(-398.2f, 3.8f, 73f),
            new(-398.2f, 3.8f, 72.8f), new(-387f, 6f, 50.4f)];
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, raw));
        foreach (var seed in Enumerable.Range(1, 100))
        {
            // A neighbouring corner can be fixed at a crossing or have no room to move.
            var way = new WallOffsets(maps, new TripVariation(seed)).Move(raw, new HashSet<int> { 1, 3 });
            for (var i = 1; i < way.Count - 1; i++)
            {
                var incoming = (way[i] - way[i - 1]) with { Y = 0 };
                var outgoing = (way[i + 1] - way[i]) with { Y = 0 };
                Assert.True(Vector3.Dot(incoming, outgoing) >= 0, $"seed {seed}: {string.Join(" ", way)}");
            }
        }
    }

    [Fact]
    public void ACornerOnAVertexOfTheMapIsStillMeasuredAndMoved()
    {
        // A ray that starts exactly on a corner of the walk (a vertex of the map) finds no room at all; from just off it, plenty.
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, Zigzag, polygons: 9, links: [new(0, 5u, LinkKind.WalkOver)]));
        maps.Room = (from, to, reach) => Zigzag.Contains((from + to) / 2) ? new SideRoom(0, 0) : new SideRoom(reach, reach);
        var way = Corners(Plan(maps, OnFoot(Zigzag[0], Zigzag[^1]), new TripVariation(3)));
        foreach (var i in Enumerable.Range(2, 6))
            Assert.InRange(Vector3.Distance(Zigzag[i], way[i]), WallOffsets.Least - Radius - 1e-3f, WallOffsets.Most - Radius + 1e-3f);
    }

    [Fact]
    public void AnExactEndsLastStretchStays()
    {
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, Zigzag, polygons: 9));
        var r = OnFoot(Zigzag[0], Zigzag[^1]) with { PreciseEnd = true, Range = 0.3f };
        var way = Walk(Plan(maps, r, new TripVariation(3)));
        Assert.Equal(Zigzag[^2], way[^2]);
        Assert.Equal(Zigzag[^1], way[^1]);
        Assert.All(Enumerable.Range(1, Zigzag.Length - 3), i => Assert.NotEqual(Zigzag[i], way[i]));
    }

    [Fact]
    public void ARePlanFromFurtherAlongGivesTheCornersAheadTheSameOffsets()
    {
        // The trip planned from the start, then again from its third corner (the same walk on from there, as the map would give
        // it): every corner still ahead keeps the line it had, whatever corners lay behind. A walk-over at the end keeps the arcs
        // off, so the corners themselves are seen.
        var whole = new GroundPath(PathEnd.Complete, Zigzag, polygons: 9, links: [new(7, 5u, LinkKind.WalkOver)]);
        var rest = new GroundPath(PathEnd.Complete, Zigzag[2..], polygons: 7, links: [new(5, 5u, LinkKind.WalkOver)]);
        var moved = 0;
        for (var seed = 1; seed <= 6; seed++)
        {
            var first = Corners(Plan(new CornerWalls(whole), OnFoot(Zigzag[0], Zigzag[^1]), new TripVariation(seed)));
            var again = Corners(Plan(new CornerWalls(rest), OnFoot(Zigzag[2], Zigzag[^1]), new TripVariation(seed)));
            // The corners after the re-plan's first one, up to the walk-over's run-up: each where the first plan put it.
            for (var i = 3; i <= 5; i++)
            {
                Assert.Equal(first[i], again[i - 2]);
                if (first[i] != Zigzag[i]) moved++;
            }
        }
        Assert.True(moved > 12, $"only {moved} corners moved");
    }

    [Fact]
    public void ExactModeMovesNoCorner()
    {
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, Zigzag, polygons: 9, links: [new(4, 5u, LinkKind.Jump)]));
        Assert.Equal(Zigzag, Corners(Plan(maps, OnFoot(Zigzag[0], Zigzag[^1]), new TripVariation(3, Exact: true))));
    }

    [Fact]
    public void AMoveThatDoesntFitIsHalvedWhileItKeepsTheLeastDistanceThenDropped()
    {
        // Only a corner moved at most half a yalm fits: moves are halved down to that, and never below 0.3 off the map's edge
        // (0.8 off the real wall).
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, Zigzag, polygons: 9, links: [new(0, 5u, LinkKind.WalkOver)]));
        maps.Fits = piece => maps.ToCorner(piece[1]) <= 0.5f;
        int moved = 0, kept = 0;
        for (var seed = 1; seed <= 10; seed++)
        {
            var way = Corners(Plan(maps, OnFoot(Zigzag[0], Zigzag[^1]), new TripVariation(seed)));
            foreach (var i in Enumerable.Range(2, 6))
            {
                var off = Vector3.Distance(Zigzag[i], way[i]);
                if (off == 0) kept++;
                else
                {
                    moved++;
                    Assert.InRange(off, WallOffsets.Least - Radius - 1e-3f, 0.5f);
                }
            }
        }
        // Some draws halve into the window (1.2 to 0.6 to 0.3), others can't without going under 0.3 (0.9 to 0.45 to 0.225).
        Assert.True(moved > 0 && kept > 0, $"moved {moved}, kept {kept}");
    }

    /// <summary>
    /// A walk round a curved obstacle: corners 2 yalms apart, all turning the same way. They share one distance off the wall,
    /// so the line round it stays smooth instead of jagged (1.9, 0.8, 1.9 â€¦).
    /// </summary>
    [Fact]
    public void CornersCloseTogetherRoundOneObstacleKeepTheSameDistance()
    {
        var curve = new List<Vector3> { new(0, 0, -20) };
        for (var k = 0; k < 7; k++) curve.Add(new Vector3(10 * MathF.Cos(MathF.PI - k * 0.2f) + 10, 0, 10 * MathF.Sin(MathF.PI - k * 0.2f)));
        curve.Add(curve[^1] + new Vector3(20, 0, -10));
        // A walk-over at the end keeps the last corners where they are and the arcs off, so the corners themselves are seen.
        var maps = new CornerWalls(new GroundPath(PathEnd.Complete, curve.ToArray(), polygons: 9, links: [new(curve.Count - 2, 5u, LinkKind.WalkOver)]));
        var differ = 0;
        for (var seed = 1; seed <= 10; seed++)
        {
            var way = Corners(Plan(maps, OnFoot(curve[0], curve[^1]), new TripVariation(seed)));
            var offs = Enumerable.Range(1, 5).Select(i => Vector3.Distance(curve[i], way[i])).ToList();
            Assert.All(offs, off => Assert.InRange(off, WallOffsets.Least - Radius - 1e-3f, WallOffsets.Most - Radius + 1e-3f));
            Assert.All(offs, off => Assert.Equal(offs[0], off, 3));
            if (seed > 1 && MathF.Abs(offs[0] - Vector3.Distance(curve[1], Corners(Plan(maps, OnFoot(curve[0], curve[^1]), new TripVariation(seed - 1)))[1])) > 0.01f) differ++;
        }
        // The shared distance still differs from trip to trip.
        Assert.True(differ > 3, $"only {differ} seeds differ");
    }

    /// <summary>The character as the trip moves it: along the heading at running speed, every frame.</summary>
    private sealed class Runner(Vector3 at, float facing)
    {
        public double T;
        public Vector3 At = at;
        public float Facing = facing;
        public readonly List<Vector3> Frames = new();

        public void Step(Trip trip, double dt)
        {
            var o = trip.Tick(new TripSense(T, At, Facing, Mounted: false, Flying: false, Diving: false, Busy: false));
            Frames.Add(At);
            if (o.Move)
            {
                var dir = Heading.Direction(o.Heading);
                At += new Vector3(dir.X, 0, dir.Z) * (6f * (float)dt);
                Facing = o.Heading;
            }
            T += dt;
        }
    }

    [Fact]
    public void TheCharacterWalksTheMovedRouteWithoutCatchingACorner()
    {
        using var ground = Build(OneBlock());
        var maps = new RealMaps(ground);
        var r = OnFoot(West, East);
        var exact = Walk(Plan(maps, r, TripVariation.ExactMode));
        foreach (var seed in new[] { 2, 9, 31 })
        {
            var plan = Plan(maps, r, new TripVariation(seed));
            Assert.NotEqual(exact, Walk(plan));
            var trip = new Trip(r, seed, openAhead: null);
            var runner = new Runner(r.From, Heading.Of(Walk(plan)[1] - r.From));
            trip.Planned(plan, 0);
            for (var i = 0; i < 60 * 30 && !trip.Over; i++) runner.Step(trip, 1.0 / 30);
            Assert.Equal(TripPhase.Done, trip.Phase);
            // Never nearer the block than the map's own margin (it stays on the map, give or take a cell), never caught on a
            // corner, and it got there.
            Assert.All(runner.Frames, at => Assert.True(ToBlock(at) >= Radius, $"seed {seed}: {ToBlock(at):0.00} from the block at {at}"));
            Assert.True(Vector2.Distance(new(runner.At.X, runner.At.Z), new(East.X, East.Z)) <= 1.5f, $"seed {seed}: ended at {runner.At}");
        }
    }
}
