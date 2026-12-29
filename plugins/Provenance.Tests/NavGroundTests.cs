using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

public class NavGroundTests
{
    /// <summary>The game's settings with tiles of 16 yalms, so that small worlds still have several tiles.</summary>
    private static readonly GroundSettings Small = GroundSettings.Game with { TileCells = 80 };

    [Fact]
    public void GameKeepsTwoCellsOfRoomAndRetiresTheOldThreeCellTiles()
    {
        var settings = GroundSettings.Game;
        Assert.Equal(0.4f, settings.WalkableRadiusCells * settings.CellSize);
        Assert.Equal(2, settings.WalkableRadiusCells);
        var old = settings with { AgentRadius = 0.5f };
        var scene = new ZoneScene.Builder().Floor(0, 0, 32, 32, 0).Build();
        Assert.NotEqual(TileFingerprint.Of(scene, default, old), TileFingerprint.Of(scene, default, settings));
    }

    internal static GroundMap BuildAll(ZoneScene scene, GroundSettings? settings = null, Func<TileCoord, bool>? which = null)
    {
        settings ??= Small;
        var map = new GroundMap(settings);
        var builder = new GroundTileBuilder(settings);
        foreach (var tile in GroundTileBuilder.TilesToBuild(scene, settings))
            if (which == null || which(tile)) map.Add(builder.Build(scene, tile));
        return map;
    }

    /// <summary>A sloping plane from x0 (height 0) to x1 (height <paramref name="rise"/>), facing up, across z0..z1.</summary>
    private static void Ramp(ZoneScene.Builder builder, float x0, float x1, float z0, float z1, float rise)
    {
        var mesh = builder.Mesh(
            new[] { new Vector3(x0, 0, z0), new Vector3(x1, rise, z0), new Vector3(x1, rise, z1), new Vector3(x0, 0, z1) },
            new[] { 0, 2, 1, 0, 3, 2 });
        builder.Place(mesh, Matrix4x4.Identity);
    }

    private static void Near(float expected, float actual, float within, string what)
        => Assert.True(MathF.Abs(expected - actual) <= within, $"{what}: expected {expected} ± {within}, got {actual}");

    [Fact]
    public void OnAFlatFloorThePathIsStraight()
    {
        var scene = new ZoneScene.Builder().Floor(0, 0, 30, 30, 0).Build();
        using var map = BuildAll(scene);

        var path = map.FindPath(new Vector3(3, 0, 3), new Vector3(20, 0, 25));

        Assert.Equal(PathEnd.Complete, path.End);
        Assert.Equal(2, path.Corners.Count);
        Near(MathF.Sqrt(17 * 17 + 22 * 22), path.Length, 0.3f, "length");
        Near(0.1f, path.Corners[^1].Y, 0.11f, "height of the end (Recast rounds up to the next cell)");
        Assert.True(Vector3.Distance(path.Corners[^1], new Vector3(20, 0, 25)) < 0.3f);
    }

    [Theory]
    [InlineData(WaySearch.Detour), InlineData(WaySearch.Polyanya)]
    public void BetweenScatteredBoxesThePathTakesTheClearSideNotTheCorridorRoundTheFarSide(WaySearch search)
    {
        // Detour's search measures its steps between the middles of big polygons' edges; with these exact boxes and points it
        // went round their far side, 44.6 yalms for a clear way of 38.1 (the pillar by the personnel officer in Ul'dah: 29.4 for 25.1).
        var scene = new ZoneScene.Builder().Floor(0, 0, 48, 48, 0)
            .Block(new(30.712679f, 0, 34.05513f), new(33.37565f, 3, 35.26993f))
            .Block(new(38.222057f, 0, 29.286629f), new(39.43561f, 3, 31.31123f))
            .Block(new(36.03815f, 0, 34.98088f), new(39.796097f, 3, 37.947567f))
            .Block(new(41.374355f, 0, 32.60784f), new(44.86806f, 3, 35.73318f))
            .Build();
        using var map = BuildAll(scene);
        map.WaySearch = search;
        var from = new Vector3(43.239597f, 0, 42.037136f);
        var to = new Vector3(33.526855f, 0, 5.178754f);

        var path = map.FindPath(from, to);

        Assert.Equal(PathEnd.Complete, path.End);
        Assert.InRange(path.Length, 38f, 39.5f);
    }

    [Theory]
    [InlineData(WaySearch.Detour), InlineData(WaySearch.Polyanya)]
    public void AShorterWayBetweenTheBoxesThatCostsMoreIsNotTaken(WaySearch search)
    {
        // The same boxes, with the gap between them priced: the repaired way through the gap must not beat a dearer walk on price.
        var scene = new ZoneScene.Builder().Floor(0, 0, 48, 48, 0)
            .Block(new(30.712679f, 0, 34.05513f), new(33.37565f, 3, 35.26993f))
            .Block(new(38.222057f, 0, 29.286629f), new(39.43561f, 3, 31.31123f))
            .Block(new(36.03815f, 0, 34.98088f), new(39.796097f, 3, 37.947567f))
            .Block(new(41.374355f, 0, 32.60784f), new(44.86806f, 3, 35.73318f))
            .Build();
        using var map = BuildAll(scene);
        map.WaySearch = search;
        var gap = new GapCost(new Vector3(39f, 0, 33f), 2f, 50f);

        var path = map.FindPath(new Vector3(43.239597f, 0, 42.037136f), new Vector3(33.526855f, 0, 5.178754f),
            rules: NavRules.None with { StepCosts = gap });

        Assert.Equal(PathEnd.Complete, path.End);
        Assert.True(path.RoutingCost < path.Length + 50f, $"{path.RoutingCost} for {path.Length}");
    }

    /// <summary>A step that passes within <paramref name="radius"/> of <paramref name="at"/> (across) costs <paramref name="cost"/> more.</summary>
    private sealed class GapCost(Vector3 at, float radius, float cost) : IStepCosts
    {
        public float Extra(Vector3 from, Vector3 to)
        {
            var a = new Vector2(from.X, from.Z);
            var b = new Vector2(to.X, to.Z);
            var p = new Vector2(at.X, at.Z);
            var d = b - a;
            var t = d.LengthSquared() < 1e-6f ? 0 : Math.Clamp(Vector2.Dot(p - a, d) / d.LengthSquared(), 0, 1);
            return Vector2.Distance(a + t * d, p) <= radius ? cost : 0;
        }
    }

    /// <summary>A deck whose edge runs through <paramref name="edge"/> square to <paramref name="outwards"/>, with a second floor that far below beyond it (0: none).</summary>
    internal static GroundMap Deck(Vector3 edge, Vector3 outwards, float below)
    {
        var along = new Vector3(-outwards.Z, 0, outwards.X) * 40;
        var builder = new ZoneScene.Builder();
        // Corners in this order face up.
        void Plane(Vector3 far, Vector3 near)
            => builder.Place(builder.Mesh(new[] { far - along, far + along, near + along, near - along }, new[] { 0, 2, 1, 0, 3, 2 }), Matrix4x4.Identity);
        Plane(edge, edge - outwards * 40);
        if (below > 0) Plane(edge + outwards * 40 - Vector3.UnitY * below, edge - outwards * 10 - Vector3.UnitY * below);
        return BuildAll(builder.Build(), GroundSettings.Game);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1.5f)]
    public void AWayToASpotItselfNeverReachesPastTheEdge(float below)
    {
        // The plain question takes the ground nearest the end, up to 1.41 yalms from it and square to the edge: past a slanted edge that is
        // the deck again. A floor under the end doesn't make it part of the deck either.
        var edge = new Vector3(100, 5, 100);
        for (var turn = 0; turn < 360; turn += 45)
        {
            var outwards = Heading.Direction(turn * MathF.PI / 180);
            using var map = Deck(edge, outwards, below);
            for (var slant = -75; slant <= 75; slant += 15)
            {
                var way = Heading.Direction((turn + slant) * MathF.PI / 180);
                var from = edge - outwards * 1.5f;
                var share = Vector3.Dot(way, outwards);
                Assert.False(map.WalkableTo(from, from + way * (1.5f / share)), $"edge {turn}, slant {slant}: past the edge");
                Assert.True(map.WalkableTo(from, from + way * (0.8f / share)), $"edge {turn}, slant {slant}: on the deck");
            }
        }
    }

    [Fact]
    public void FromAWallTheCharacterLeansOnTheWayAlongItIsOpen()
    {
        // Where the body stops at a wall can lie a little off the map: the map keeps its room in whole cells.
        using var map = BuildAll(new ZoneScene.Builder().Floor(0, 0, 40, 40, 0).Block(new(0, 0, 20), new(40, 5, 21)).Build(), GroundSettings.Game);
        for (var x = 10f; x <= 30; x += 2.5f)
        {
            var at = Assert.IsType<Vector3>(map.Nearest(new(x, 0, 19.7f), 1f, 1f)) + Vector3.UnitZ * 0.1f;
            Assert.True(map.WalkableTo(at, at + Vector3.UnitX * 5), $"from {x}");
            Assert.False(map.WalkableTo(at, at + Vector3.UnitZ * 0.5f), $"into the wall from {x}");
        }
    }

    [Fact]
    public void FromTheMapsOwnEdgeTheFirstStrideInwardsIsOpenWhateverItsLength()
    {
        // A character that a wall or a snag stopped stands on the map's edge or a little off it. Its first strides are centimetres long.
        var edge = new Vector3(100, 5, 100);
        var (asked, wrong) = (0, new List<string>());
        for (var turn = 0; turn < 360; turn += 12)
        {
            var outwards = Heading.Direction(turn * MathF.PI / 180);
            var along = new Vector3(outwards.Z, 0, -outwards.X);
            using var map = Deck(edge, outwards, 0);
            for (var side = -6f; side <= 6; side += 0.37f)
            {
                var at = edge - outwards * 0.5f + along * side;
                if (!map.WalkableTo(at, at - outwards)) continue;
                asked++;
                foreach (var stride in new[] { 0f, 0.004f, 0.02f, 0.1f })
                    if (!map.WalkableTo(at, at - outwards * stride)) wrong.Add($"{turn} degrees, {side:0.00} along: {stride}");
            }
        }
        Assert.True(asked > 900, $"only {asked} places asked");
        // A stride from one polygon into the next, both on the border, can still be told no: that only cuts the odd step aside short.
        Assert.True(wrong.Count <= asked * 4 / 100, $"{wrong.Count} of {asked * 4}: {string.Join("; ", wrong.Take(5))}");
    }

    [Fact]
    public void ATurnMustStayOnTheFloorEvenJustPastItsErodedEdge()
    {
        using var map = BuildAll(new ZoneScene.Builder().Floor(0, 0, 24, 16, 0).Build());
        var inside = new Vector3(8, 0, 8);
        var edge = Assert.IsType<Vector3>(map.Nearest(new(8, 0, 0), 2f, 1f, walkOnly: true));
        var outside = edge - Vector3.UnitZ * 0.02f;

        Assert.True(map.Walkable(outside, inside));
        Assert.True(map.GroundTurnClear(inside, new(18, 0, 8)));
        Assert.False(map.GroundTurnClear(outside, inside));
        Assert.False(map.GroundTurnClear(inside, outside));
    }

    [Fact]
    public void ATurnCanEndExactlyOnTheSeamOfTwoBuiltTiles()
    {
        using var map = BuildAll(new ZoneScene.Builder().Floor(0, 0, 64, 64, 0).Build());
        var inside = new Vector3(31.6875f, 0.2f, 12.8125f);
        var onSeam = new Vector3(32, 0.2f, 15);
        Assert.True(map.GroundTurnClear(inside, onSeam));
        Assert.NotNull(map.WalkHeight(inside, onSeam));
        Assert.True(map.GroundTurnClear(onSeam, inside));
        map.Remove(new TileCoord(2, 0));
        Assert.Null(map.WalkHeight(inside, onSeam));
        Assert.False(map.GroundTurnClear(inside, onSeam));
    }

    [Fact]
    public void AWallIsPassedThroughItsGap()
    {
        var scene = new ZoneScene.Builder()
            .Floor(0, 0, 32, 16, 0)
            .Block(new Vector3(15, 0, 0), new Vector3(16, 3, 7))
            .Block(new Vector3(15, 0, 10), new Vector3(16, 3, 16))
            .Build();
        using var map = BuildAll(scene);

        var path = map.FindPath(new Vector3(5, 0, 2), new Vector3(26, 0, 2));

        Assert.Equal(PathEnd.Complete, path.End);
        Assert.Contains(path.Corners, c => c.X > 14 && c.X < 17 && c.Z > 7 && c.Z < 10);
        Assert.True(path.Length > 23, $"the way round through the gap is longer than the straight line, got {path.Length}");
        Assert.False(map.Walkable(new Vector3(5, 0, 2), new Vector3(26, 0, 2)));
        Assert.True(map.Walkable(new Vector3(5, 0, 8.5f), new Vector3(26, 0, 8.5f)));
    }

    [Theory]
    [InlineData(0.4f, PathEnd.Complete)]
    [InlineData(1.2f, PathEnd.Unreachable)]
    public void AStepIsWalkedUpOnlyWithinTheClimb(float height, PathEnd expected)
    {
        var scene = new ZoneScene.Builder()
            .Floor(0, 0, 10, 16, 0)
            .Block(new Vector3(10, 0, 0), new Vector3(20, height, 16))
            .Build();
        using var map = BuildAll(scene);

        var path = map.FindPath(new Vector3(4, 0, 8), new Vector3(16, height, 8), rules: new NavRules { Links = GroundLinkUse.WalkOver });

        Assert.Equal(expected, path.End);
        if (expected == PathEnd.Unreachable) Assert.True(path.Corners[^1].X < 10.5f, "the path ends at the foot of the step");
    }

    /// <summary>
    /// The top of a small placed object is stepped onto only up to <see cref="GroundSettings.PlacedClimb"/>; the ground
    /// keeps the game's 0.6. The planters by the Carline Canopy in New Gridania (f1t0_a0_plnt1: street at -8.05, their
    /// top at -7.51) were walked over and the player stuck on them (2026-11-30); a bank of the ground as high stays a
    /// step. Here the boxes count as small (the rule itself; a real planter is too narrow to keep a top after erosion).
    /// </summary>
    [Fact]
    public void APlanterIsNoStepButTheGroundAsHighIs()
    {
        var scene = new ZoneScene.Builder()
            .Floor(0, 0, 10, 32, -8.05f)
            .Block(new Vector3(10, -8.05f, 0), new Vector3(20, -7.51f, 14))
            .Floor(10, 18, 20, 32, -7.50f)
            .Build();
        using var map = BuildAll(scene, Small with { SmallFootprint = 1000 });

        var walking = new NavRules { Links = GroundLinkUse.WalkOver };
        Assert.Equal(PathEnd.Unreachable, map.FindPath(new Vector3(4, -8.05f, 7), new Vector3(16, -7.51f, 7), rules: walking).End);
        Assert.Equal(PathEnd.Complete, map.FindPath(new Vector3(4, -8.05f, 25), new Vector3(16, -7.50f, 25), rules: walking).End);
    }

    /// <summary>
    /// A row of planters with a gap: the way goes through the gap, never over a planter (the inn in New Gridania). The
    /// planters are their true size, small, so their tops are no step.
    /// </summary>
    [Fact]
    public void AWayGoesBetweenPlantersNotOverThem()
    {
        var builder = new ZoneScene.Builder().Floor(0, 0, 24, 24, -8.05f);
        // Planters 2.5 by 1.3 along z = 12, from wall to wall but for a gap of 2.4 between x = 10.8 and 13.2.
        for (var x = 10.8f; x > 0; x -= 2.5f) builder.Block(new Vector3(x - 2.5f, -8.05f, 11.4f), new Vector3(x, -7.51f, 12.7f));
        for (var x = 13.2f; x < 24; x += 2.5f) builder.Block(new Vector3(x, -8.05f, 11.4f), new Vector3(x + 2.5f, -7.51f, 12.7f));
        using var map = BuildAll(builder.Build());

        var path = map.FindPath(new Vector3(4, -8.05f, 4), new Vector3(4, -8.05f, 20));
        Assert.Equal(PathEnd.Complete, path.End);
        Assert.All(path.Corners, c => Assert.True(c.Y < -7.8f, $"over a planter at {c}"));
        // The two corners can lie outside the planter row. Check the actual crossing at
        // both edges and throughout the gap, including the character's clearance.
        for (var z = 11.4f; z <= 12.71f; z += 0.1f)
        {
            var crossings = path.Corners.Zip(path.Corners.Skip(1))
                .Where(pair => pair.First.Z <= z && pair.Second.Z > z)
                .Select(pair => Vector3.Lerp(pair.First, pair.Second, (z - pair.First.Z) / (pair.Second.Z - pair.First.Z)));
            Assert.InRange(Assert.Single(crossings).X, 11.1f, 12.9f);
        }
    }

    /// <summary>The town's own floors are not small: a placed deck 0.45 up, and stairs of placed pieces, are walked.</summary>
    [Theory]
    [InlineData(0.45f)]
    [InlineData(0.55f)]
    public void APlacedDeckAStepUpIsWalked(float rise)
    {
        var scene = new ZoneScene.Builder()
            .Floor(0, 0, 10, 16, 0)
            .Block(new Vector3(10, -1, 0), new Vector3(24, rise, 16))
            .Build();
        using var map = BuildAll(scene);

        Assert.Equal(PathEnd.Complete, map.FindPath(new Vector3(4, 0, 8), new Vector3(18, rise, 8)).End);
    }

    [Fact]
    public void StairsOfSmallPlacedPiecesAreWalked()
    {
        // Steps 0.3 high and 1 deep, each its own piece 1 by 2.5 (small): rises within two cells are always a step.
        var builder = new ZoneScene.Builder().Floor(0, 0, 10, 2.5f, 0);
        for (var i = 0; i < 6; i++) builder.Block(new Vector3(10 + i, -1, 0), new Vector3(11 + i, 0.3f * (i + 1), 2.5f));
        builder.Block(new Vector3(16, -1, 0), new Vector3(26, 1.8f, 2.5f));
        using var map = BuildAll(builder.Build());

        Assert.Equal(PathEnd.Complete, map.FindPath(new Vector3(4, 0, 1.25f), new Vector3(22, 1.8f, 1.25f)).End);
    }

    [Theory]
    [InlineData(30f, PathEnd.Complete)]
    [InlineData(60f, PathEnd.Unreachable)]
    public void ASlopeIsWalkedOnlyWithinTheLimit(float degrees, PathEnd expected)
    {
        var rise = 4 * MathF.Tan(degrees / 180f * MathF.PI);
        var builder = new ZoneScene.Builder().Floor(0, 0, 8, 16, 0);
        Ramp(builder, 8, 12, 0, 16, rise);
        builder.Block(new Vector3(12, 0, 0), new Vector3(20, rise, 16));
        using var map = BuildAll(builder.Build());

        var path = map.FindPath(new Vector3(3, 0, 8), new Vector3(16, rise, 8));

        Assert.Equal(expected, path.End);
        var onRamp = map.Nearest(new Vector3(10, rise / 2, 8), 0.3f, 0.6f);
        Assert.Equal(expected == PathEnd.Complete, onRamp != null);
        // On a slope a cell's top is its highest corner, rounded up to the next cell height: up to about 0.35 above.
        if (onRamp is { } q) Near(rise / 2 + 0.17f, map.HeightAt(10, 8, q.Y) ?? float.NaN, 0.2f, "height on the ramp");
    }

    [Fact]
    public void ASimpleShapeIsSolidThroughAndThrough()
    {
        // A floor running through a box, as the plaza floor runs through the tall box round an aetheryte's crystal.
        var builder = new ZoneScene.Builder().Floor(0, 0, 16, 16, 0);
        builder.Place(builder.Mesh(UnitShapes.Box), Matrix4x4.CreateScale(2) * Matrix4x4.CreateTranslation(8, 1, 8));
        builder.Place(builder.Mesh(UnitShapes.Cylinder), Matrix4x4.CreateScale(1.5f) * Matrix4x4.CreateTranslation(3, 0.5f, 3));
        using var map = BuildAll(builder.Build());

        Assert.Null(map.Nearest(new Vector3(8, 0, 8), 0.5f, 0.5f));
        Assert.Null(map.Nearest(new Vector3(3, 0, 3), 0.3f, 0.5f));
        Assert.NotNull(map.Nearest(new Vector3(8, 3, 8), 0.5f, 0.5f));
        Assert.NotNull(map.Nearest(new Vector3(13, 0, 13), 0.5f, 0.5f));
    }

    [Fact]
    public void ALoadedBoxWithNoKindOfSurfaceRoundAHouseRoomLeavesItsFloorWalkable()
    {
        // 0.36.1 report (Shirogane house, zone 1250): two boxes the game had loaded, material 7000 and no kind of surface, each
        // round the whole room (30 x 10 x 30 and 26 x 23 x 20). Filled as solids they buried the floor the character stood on,
        // and the only ground left was the top of the taller one, 15 yalms up.
        var builder = new ZoneScene.Builder().Floor(0, 0, 24, 16, 0);
        builder.Place(builder.Mesh(UnitShapes.Box), Matrix4x4.CreateScale(15, 5, 15) * Matrix4x4.CreateTranslation(12, 0, 8),
            key: 0xA727BB, materialId: 0x7000, materialMask: ulong.MaxValue, origin: ColliderOrigin.Live);
        builder.Place(builder.Mesh(UnitShapes.Box), Matrix4x4.CreateScale(13.1f, 11.6f, 10) * Matrix4x4.CreateTranslation(12, 3.4f, 8),
            key: 0xA727BE, materialId: 0x7000, materialMask: ulong.MaxValue, origin: ColliderOrigin.Live);
        using var map = BuildAll(builder.Build());

        Assert.NotNull(map.Nearest(new Vector3(12, 0, 12), 0.5f, 0.5f));
        Assert.Equal(PathEnd.Complete, map.FindPath(new Vector3(12, 0, 12), new Vector3(21, 0, 9)).End);
    }

    [Fact]
    public void APathIntoATileNotBuiltNamesItAndCompletesOnceItIs()
    {
        var scene = new ZoneScene.Builder().Floor(0, 0, 48, 16, 0).Build();
        using var map = BuildAll(scene, which: t => t.X != 1);
        var from = new Vector3(4, 0, 8);
        var to = new Vector3(44, 0, 8);

        var first = map.FindPath(from, to);

        Assert.Equal(PathEnd.NeedsTiles, first.End);
        Assert.Equal(new TileCoord(1, 0), first.Needed[0]);
        Assert.True(first.Corners[^1].X <= 16.1f, "the partial path stops at the edge of what is built");
        Assert.False(map.GroundTurnClear(from, to));
        Assert.Null(map.WalkHeight(from, to));

        map.Add(new GroundTileBuilder(Small).Build(scene, new TileCoord(1, 0)));
        var second = map.FindPath(from, to);
        Assert.NotNull(map.WalkHeight(from, to));
        Assert.Equal(PathEnd.Complete, second.End);
        Assert.True(map.GroundTurnClear(from, to));
        Near(40, second.Length, 0.3f, "length");
    }

    [Fact]
    public void AGoalInATileNotBuiltNamesThatTile()
    {
        var scene = new ZoneScene.Builder().Floor(0, 0, 48, 16, 0).Build();
        using var map = BuildAll(scene, which: t => t.X == 0);

        var path = map.FindPath(new Vector3(4, 0, 8), new Vector3(44, 0, 8));

        Assert.Equal(PathEnd.NeedsTiles, path.End);
        Assert.Contains(new TileCoord(2, 0), path.Needed);
    }

    [Fact]
    public void AGoalAcrossAGapIsUnreachable()
    {
        var scene = new ZoneScene.Builder().Floor(0, 0, 10, 16, 0).Floor(14, 0, 30, 16, 0).Build();
        using var map = BuildAll(scene);

        var path = map.FindPath(new Vector3(4, 0, 8), new Vector3(24, 0, 8));

        Assert.Equal(PathEnd.Unreachable, path.End);
        Assert.Empty(path.Needed);
        Assert.True(path.Corners[^1].X is > 8.5f and < 10.1f, $"ends at the near edge of the gap, got {path.Corners[^1]}");
    }

    [Fact]
    public void ReachableCountsOnlyTheIslandOneStandsOn()
    {
        // A big floor and, across a gap, a small one: each counts its own polygons only.
        var scene = new ZoneScene.Builder().Floor(0, 0, 30, 30, 0).Floor(34, 0, 38, 4, 0).Build();
        using var map = BuildAll(scene);

        var big = map.Reachable(new Vector3(10, 0, 10));
        var small = map.Reachable(new Vector3(36, 0, 2));

        Assert.True(small > 0);
        Assert.True(big > small, $"big {big}, small {small}");
        Assert.Equal(0, map.Reachable(new Vector3(10, 30, 10)));
        Assert.Equal(1, map.Reachable(new Vector3(10, 0, 10), limit: 1));
    }

    /// <summary>
    /// A rock's top with a closed pocket of ground under it (the hollow inside the rock): the pocket's own floor lies
    /// nearer some places. The top is a placed object's (under the terrain's own ground there is only earth).
    /// </summary>
    private static ZoneScene Pocket()
    {
        var builder = new ZoneScene.Builder();
        var top = builder.Mesh(new[] { new Vector3(0, 0, 0), new Vector3(30, 0, 0), new Vector3(30, 0, 30), new Vector3(0, 0, 30) }, new[] { 0, 2, 1, 0, 3, 2 });
        builder.Place(top, Matrix4x4.Identity);
        return builder.Floor(13, 13, 17, 17, -2.5f).Build();
    }

    [Fact]
    public void ATurnMustFinishAtTheHeightOfTheFloorItsRayReached()
    {
        using var map = BuildAll(Pocket());
        var from = new Vector3(5, 0, 5);
        var top = new Vector3(15, 0, 15);
        var bottom = top with { Y = -2.5f };
        Assert.NotNull(map.HeightAt(bottom.X, bottom.Z, bottom.Y, Small.AgentClimb, walkOnly: true));
        Assert.True(map.GroundTurnClear(from, top));
        Assert.False(map.GroundTurnClear(from, bottom));
        Assert.False(map.GroundTurnClear(top + Vector3.UnitY * 1.5f, from));
    }

    [Fact]
    public void AGoalWhoseNearestFloorIsAClosedPocketIsReachedOnTheGroundJoinedToTheStart()
    {
        using var map = BuildAll(Pocket());
        var goal = new Vector3(15, -2, 15);
        // Its nearest floor is the pocket's; nothing joins that to the start.
        Assert.True(map.Nearest(goal, 3, 5)!.Value.Y < -2f);

        var path = map.FindPath(new Vector3(5, 0, 5), goal);

        Assert.Equal(PathEnd.Complete, path.End);
        Near(0f, path.Corners[^1].Y, 0.3f, "the end's height (the floor joined to the start)");
        Assert.True(Vector2.Distance(new Vector2(path.Corners[^1].X, path.Corners[^1].Z), new Vector2(15, 15)) < 0.5f, $"ends at {path.Corners[^1]}");
    }

    [Fact]
    public void TheNearestPointJoinedToTheCharacterLeavesOutClosedPockets()
    {
        using var map = BuildAll(Pocket());
        var joined = map.NearestJoined(new Vector3(15, -2, 15), 3, 5, from: new Vector3(5, 0, 5));
        Assert.NotNull(joined);
        Near(0f, joined!.Value.Y, 0.3f, "the joined floor's height");
        // Standing in the pocket, the pocket is the ground joined to the character.
        Assert.True(map.NearestJoined(new Vector3(15, -2, 15), 3, 5, from: new Vector3(14, -2.5f, 14))!.Value.Y < -2f);
    }

    [Fact]
    public void AStartOrGoalWithNoGroundNearIsSaidSo()
    {
        var scene = new ZoneScene.Builder().Floor(0, 0, 16, 16, 0).Build();
        using var map = BuildAll(scene);

        Assert.Equal(PathEnd.GoalOffMesh, map.FindPath(new Vector3(4, 0, 4), new Vector3(8, 40, 8)).End);
        Assert.Equal(PathEnd.StartOffMesh, map.FindPath(new Vector3(8, 40, 8), new Vector3(4, 0, 4)).End);
        Assert.Null(map.Nearest(new Vector3(8, 40, 8), 3, 5));
        Assert.NotNull(map.Nearest(new Vector3(8, 3, 8), 3, 5));
    }

    [Fact]
    public void TwoTilesSideBySideJoinAtTheirBorder()
    {
        var scene = new ZoneScene.Builder().Floor(0, 0, 32, 16, 0).Build();
        using var map = BuildAll(scene);

        var path = map.FindPath(new Vector3(4, 0, 8), new Vector3(28, 0, 8));
        var borders = map.CheckBorders();

        Assert.Equal(2, map.Count);
        Assert.Equal(PathEnd.Complete, path.End);
        Near(24, path.Length, 0.3f, "length");
        Assert.True(borders.PortalEdges > 0);
        Assert.Equal(0, borders.Unjoined);
        Assert.Equal(0, borders.Broken);
        Assert.True(map.Walkable(new Vector3(4, 0, 8), new Vector3(28, 0, 8)));
    }

    /// <summary>Floors, blocks and ramps scattered over nine tiles, always the same.</summary>
    private static ZoneScene Clutter()
    {
        var random = new Random(7);
        var builder = new ZoneScene.Builder().Floor(0, 0, 48, 48, 0);
        for (var i = 0; i < 40; i++)
        {
            var at = new Vector3(random.NextSingle() * 44, 0, random.NextSingle() * 44);
            var size = new Vector3(0.5f + random.NextSingle() * 4, 0.2f + random.NextSingle() * 3, 0.5f + random.NextSingle() * 4);
            builder.Block(at, at + size);
        }
        Ramp(builder, 20, 26, 20, 24, 2);
        builder.Floor(30, 30, 40, 34, 4, Surfaces.Water);
        return builder.Build();
    }

    [Fact]
    public void ATileBuiltAloneAndInParallelIsTheSameByteForByte()
    {
        var scene = Clutter();
        var tiles = GroundTileBuilder.TilesToBuild(scene, Small);
        var alone = new GroundTileBuilder(Small);
        var once = tiles.ToDictionary(t => t, t => alone.Build(scene, t).ToBytes());
        var again = tiles.ToDictionary(t => t, t => alone.Build(scene, t).ToBytes());

        var parallel = new Dictionary<TileCoord, byte[]>();
        Parallel.ForEach(tiles.Concat(tiles).Concat(tiles), new ParallelOptions { MaxDegreeOfParallelism = 4 },
            () => new GroundTileBuilder(Small),
            (tile, _, builder) =>
            {
                var bytes = builder.Build(scene, tile).ToBytes();
                lock (parallel)
                {
                    if (parallel.TryGetValue(tile, out var seen)) Assert.Equal(seen, bytes);
                    else parallel[tile] = bytes;
                }
                return builder;
            },
            _ => { });

        Assert.Equal(9, tiles.Count);
        foreach (var tile in tiles)
        {
            Assert.Equal(once[tile], again[tile]);
            Assert.Equal(once[tile], parallel[tile]);
        }
    }

    [Fact]
    public void ATileSavedAndLoadedGivesTheSameAnswers()
    {
        var scene = Clutter();
        var builder = new GroundTileBuilder(Small);
        using var built = new GroundMap(Small);
        using var loaded = new GroundMap(Small);
        foreach (var tile in GroundTileBuilder.TilesToBuild(scene, Small))
        {
            var original = builder.Build(scene, tile);
            var bytes = original.ToBytes();
            var copy = GroundTile.FromBytes(bytes, Small);
            Assert.Equal(original.Coord, copy.Coord);
            Assert.Equal(original.Fingerprint, copy.Fingerprint);
            Assert.Equal(bytes, copy.ToBytes());
            built.Add(original);
            loaded.Add(copy);
        }

        var random = new Random(3);
        for (var i = 0; i < 50; i++)
        {
            var a = new Vector3(random.NextSingle() * 48, 0, random.NextSingle() * 48);
            var b = new Vector3(random.NextSingle() * 48, 0, random.NextSingle() * 48);
            var p = built.FindPath(a, b);
            var q = loaded.FindPath(a, b);
            Assert.Equal(p.End, q.End);
            Assert.Equal(p.Corners, q.Corners);
            Assert.Equal(built.Nearest(a, 2, 4), loaded.Nearest(a, 2, 4));
        }
        Assert.Throws<System.IO.InvalidDataException>(() => GroundTile.FromBytes(new byte[] { 1, 2, 3 }, Small));
    }

    [Fact]
    public void WaterBecomesSwimmingAndCostsMore()
    {
        // A pool four yalms deep in a raised floor: its top is swum, its bottom is not walked.
        var builder = new ZoneScene.Builder()
            .Floor(0, 0, 10, 16, 4).Floor(22, 0, 32, 16, 4).Floor(10, 0, 22, 4, 4).Floor(10, 12, 22, 16, 4)
            .Floor(10, 4, 22, 12, 3.8f, Surfaces.Water)
            .Floor(10, 4, 22, 12, 0);
        var scene = builder.Build();
        using var map = BuildAll(scene);

        var flags = new List<(Vector3 Centre, GroundFlags Flags)>();
        foreach (var coord in map.Tiles())
            map.Tile(coord)!.Polygons((corners, f) =>
            {
                var c = Vector3.Zero;
                foreach (var v in corners) c += v;
                flags.Add((c / corners.Length, f));
            });

        Assert.Contains(flags, p => (p.Flags & GroundFlags.Swim) != 0);
        Assert.All(flags.Where(p => (p.Flags & GroundFlags.Swim) != 0), p => Assert.InRange(p.Centre.X, 10f, 22f));
        // Heights come out up to two cell heights high: the top of a cell, and the detail mesh's allowed error.
        Assert.InRange(map.HeightAt(16, 8, 4) ?? float.NaN, 3.75f, 4.25f);
        Assert.Null(map.Nearest(new Vector3(16, 0, 8), 2, 1));
        // Straight across the pool is shorter, but swimming costs half as much again: the path goes round.
        var path = map.FindPath(new Vector3(5, 4, 8), new Vector3(27, 4, 8));
        Assert.Equal(PathEnd.Complete, path.End);
        Assert.True(path.Length > 24, $"the way round the pool, got {path.Length}");
        using var cheap = BuildAll(scene, Small with { SwimCost = 1 });
        Near(22, cheap.FindPath(new Vector3(5, 4, 8), new Vector3(27, 4, 8)).Length, 0.5f, "straight across when swimming costs the same");
    }

    /// <summary>
    /// Western La Noscea: the terrain holds rock arches over the road (an underside 3.6 yalms over the road, the top 1.6
    /// above that). The road under an arch is walked; only a single sheet of the terrain has earth under it.
    /// </summary>
    [Fact]
    public void TheRoadUnderAnArchOfTheTerrainIsWalked()
    {
        var builder = new ZoneScene.Builder().Floor(0, 0, 40, 16, 0);
        var v = new[]
        {
            new Vector3(14, 3.6f, 0), new Vector3(24, 3.6f, 0), new Vector3(24, 3.6f, 16), new Vector3(14, 3.6f, 16),
            new Vector3(14, 5.2f, 0), new Vector3(24, 5.2f, 0), new Vector3(24, 5.2f, 16), new Vector3(14, 5.2f, 16),
        };
        var i = new[] { 0, 1, 2, 0, 2, 3, 4, 6, 5, 4, 7, 6, 0, 4, 5, 0, 5, 1, 1, 5, 6, 1, 6, 2, 2, 6, 7, 2, 7, 3, 3, 7, 4, 3, 4, 0 };
        builder.Place(builder.Mesh(v, i), Matrix4x4.Identity, origin: ColliderOrigin.Terrain);
        using var map = BuildAll(builder.Build());

        Assert.Equal(PathEnd.Complete, map.FindPath(new Vector3(4, 0, 8), new Vector3(36, 0, 8)).End);
        Assert.NotNull(map.Nearest(new Vector3(19, 0, 8), 1f, 0.5f));
    }

    /// <summary>
    /// Western La Noscea: the terrain holds single sheets with air under them (a way 16 yalms over the road, no
    /// underside). Taking what lies under a sheet of the terrain for earth cut Aleport's plaza off from the land; under a
    /// sheet, the road is walked and the water swum.
    /// </summary>
    [Fact]
    public void TheRoadAndTheWaterUnderASheetOfTheTerrainStay()
    {
        var builder = new ZoneScene.Builder()
            .Floor(0, 0, 40, 8, 0)
            .Floor(0, 8, 40, 16, 0, Surfaces.Water).Floor(0, 8, 40, 16, -3);
        var sheet = builder.Mesh(new[] { new Vector3(14, 16, 0), new Vector3(24, 16, 0), new Vector3(24, 16, 16), new Vector3(14, 16, 16) }, new[] { 0, 2, 1, 0, 3, 2 });
        builder.Place(sheet, Matrix4x4.Identity, origin: ColliderOrigin.Terrain);
        using var map = BuildAll(builder.Build());

        Assert.Equal(PathEnd.Complete, map.FindPath(new Vector3(4, 0, 4), new Vector3(36, 0, 4)).End);
        Assert.NotNull(map.Nearest(new Vector3(19, 0, 12), 1f, 0.5f));
    }

    /// <summary>A pier of a single sheet, or a deck thinner than a step (its underside merges with its top), is no ground over the water: it is swum under.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WaterUnderAThinOrOneSidedPierIsSwum(bool oneSided)
    {
        var builder = new ZoneScene.Builder()
            .Floor(0, 0, 40, 16, 0, Surfaces.Water)
            .Floor(0, 0, 40, 16, -3);
        if (oneSided)
        {
            var sheet = builder.Mesh(new[] { new Vector3(14, 3, 0), new Vector3(24, 3, 0), new Vector3(24, 3, 16), new Vector3(14, 3, 16) }, new[] { 0, 2, 1, 0, 3, 2 });
            builder.Place(sheet, Matrix4x4.Identity);
        }
        else builder.Block(new Vector3(14, 3, 0), new Vector3(24, 3.2f, 16));
        using var map = BuildAll(builder.Build());

        Assert.NotNull(map.Nearest(new Vector3(19, 0, 8), 0.5f, 0.5f));
    }

    /// <summary>
    /// For "Show the path and map": the ground joined to where the character stands, round it. A stream sunk between
    /// walls under a town's decks (New Gridania) is an island of its own and isn't drawn from the street.
    /// </summary>
    [Fact]
    public void TheGroundJoinedRoundAPointLeavesOutOtherIslandsAndWhatIsFar()
    {
        // A wall separates the street from the stream three yalms below. Its top must not be
        // flush with the street, or it is itself a walkable extension when two cells are trimmed.
        var scene = new ZoneScene.Builder()
            .Floor(0, 0, 90, 10, 3)
            .Floor(0, 12, 30, 20, 0, Surfaces.Water)
            .Floor(0, 12, 30, 20, -0.3f)
            .Block(new Vector3(0, -1, 10), new Vector3(30, 5, 12))
            .Build();
        using var map = BuildAll(scene);

        var seen = new List<(Vector3 Centre, GroundFlags Flags)>();
        map.JoinedAround(new Vector3(5, 3, 5), 40f, 3000, (corners, flags) =>
        {
            var c = Vector3.Zero;
            foreach (var v in corners) c += v;
            seen.Add((c / corners.Length, flags));
        });

        Assert.NotEmpty(seen);
        Assert.DoesNotContain(seen, p => (p.Flags & GroundFlags.Swim) != 0);
        Assert.All(seen, p => Assert.True(p.Centre.Z < 11, $"street only, got {p.Centre}"));
        Assert.All(seen, p => Assert.True(p.Centre.X < 60, $"within reach, got {p.Centre}"));
    }

    [Fact]
    public void WalkOnlyQuestionsLeaveOutTheTopOfWater()
    {
        // The same pool: its top is ground of the map, but not ground to stand on or land on.
        var scene = new ZoneScene.Builder()
            .Floor(0, 0, 10, 16, 4).Floor(22, 0, 32, 16, 4).Floor(10, 0, 22, 4, 4).Floor(10, 12, 22, 16, 4)
            .Floor(10, 4, 22, 12, 3.8f, Surfaces.Water)
            .Floor(10, 4, 22, 12, 0)
            .Build();
        using var map = BuildAll(scene);

        Assert.NotNull(map.Nearest(new Vector3(16, 4, 8), 1, 1));
        Assert.Null(map.Nearest(new Vector3(16, 4, 8), 1, 1, walkOnly: true));
        Assert.NotNull(map.HeightAt(16, 8, 4));
        Assert.Null(map.HeightAt(16, 8, 4, walkOnly: true));
        Assert.False(map.GroundTurnClear(new(5, 4, 8), new(27, 4, 8)));
        // Beside the pool the floor counts either way, and the nearest floor to a point over the water is its edge.
        Assert.NotNull(map.HeightAt(5, 8, 4, walkOnly: true));
        var shore = map.Nearest(new Vector3(11, 4, 8), 3, 1, walkOnly: true);
        Assert.NotNull(shore);
        Assert.True(shore!.Value.X <= 10.01f, $"on the floor west of the pool (or its very edge), got {shore}");
    }

    [Fact]
    public void TheNearestPointIsAlwaysInsideTheBoxAskedAbout()
    {
        // Detour's own nearest-polygon question answers with the nearest point of any polygon whose bounds touch the
        // box, even far outside it. Round blocks and gaps, every answer must lie in the box, and none where there is
        // no ground in it.
        var scene = Clutter();
        using var map = BuildAll(scene);
        var random = new Random(11);
        var answered = 0;
        for (var i = 0; i < 2000; i++)
        {
            var p = new Vector3(random.NextSingle() * 48, random.NextSingle() * 4 - 1, random.NextSingle() * 48);
            var half = 0.1f + random.NextSingle();
            if (map.Nearest(p, half, half) is not { } q) continue;
            answered++;
            Assert.True(MathF.Abs(q.X - p.X) <= half + 0.01f && MathF.Abs(q.Z - p.Z) <= half + 0.01f && MathF.Abs(q.Y - p.Y) <= half + 0.01f,
                $"{q} is outside the box of {half} round {p}");
        }
        Assert.True(answered > 500, $"most points have ground near, got {answered}");
    }

    /// <summary>A floor at 0 and, from x = 8.6 on, a platform a step (0.4) higher, of another kind (no landing), so that the two are separate polygons.</summary>
    private static ZoneScene Step(bool apart = true) => new ZoneScene.Builder().Floor(0, 0, 16, 16, 0).Block(new Vector3(8.6f, 0, 0), new Vector3(16, 0.4f, 16), apart ? Surfaces.LandingBarred : 0).Build();

    [Fact]
    public void TheGroundAPointStandsOverWinsOverANearerEdgeWithinTheClimb()
    {
        // Just short of the platform's edge, a little above the floor: the platform's edge is nearer in a straight line,
        // but the point stands over the floor within a step of it, and that is Detour's (and the player's) choice.
        using var map = BuildAll(Step());
        var floor = map.HeightAt(4, 8, 0)!.Value;
        for (var x = 8.0f; x < 8.6f; x += 0.02f)
            for (var up = 0.1f; up < 0.55f; up += 0.05f)
            {
                var at = map.Nearest(new Vector3(x, floor + up, 8), 1, 1);
                Assert.NotNull(at);
                Assert.True(MathF.Abs(at!.Value.X - x) < 0.01f && MathF.Abs(at.Value.Z - 8) < 0.01f, $"straight below ({x}, {floor + up}), got {at}");
            }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AtAStepsEdgeTheHeightIsThatOfTheGroundRightUnderThePoint(bool apart)
    {
        using var map = BuildAll(Step(apart));
        var floor = map.HeightAt(4, 8, 0)!.Value;
        var top = map.HeightAt(12, 8, 0.4f)!.Value;

        for (var x = 8.45f; x <= 8.75f; x += 0.01f)
        {
            var h = map.HeightAt(x, 8, (floor + top) / 2);
            Assert.True(h != null, $"some ground straight under x = {x}");
            // Two polygons: one or the other. One polygon over both: its detail mesh slopes across the step, so anything
            // between the two.
            if (apart) Assert.True(MathF.Abs(h!.Value - floor) < 0.15f || MathF.Abs(h.Value - top) < 0.15f, $"the floor or the platform at x = {x}, got {h}");
            else Assert.InRange(h!.Value, floor - 0.15f, top + 0.15f);
        }
    }

    [Fact]
    public void ABoxOverThousandsOfPolygonsStillFindsTheNearestPoint()
    {
        // Posts every four yalms over a floor 64 yalms wide: thousands of polygons in a box 30 yalms across.
        var builder = new ZoneScene.Builder().Floor(0, 0, 64, 64, 0);
        for (var x = 2; x < 64; x += 4)
            for (var z = 2; z < 64; z += 4)
                builder.Block(new Vector3(x, 0, z), new Vector3(x + 1, 3, z + 1));
        using var map = BuildAll(builder.Build());
        var random = new Random(13);
        for (var i = 0; i < 100; i++)
        {
            var p = new Vector3(4 + random.NextSingle() * 56, 0.5f + random.NextSingle() * 2, 4 + random.NextSingle() * 56);
            var near = map.Nearest(p, 1, 1);
            var wide = map.Nearest(p, 30, 30);
            Assert.NotNull(wide);
            if (near is { } n) Assert.True(Vector3.Distance(wide!.Value, p) <= Vector3.Distance(n, p) + 0.01f, $"the wide box found {wide} for {p}, the narrow one {n}");
        }
    }

    [Fact]
    public void AskingForTheNearestPointMakesNoGarbage()
    {
        using var map = BuildAll(Clutter());
        var p = new Vector3(20, 1, 20);
        const int lookups = 1000;
        // Warm both call sites before measuring. Every measured lookup must stay allocation-free.
        for (var warmup = 0; warmup < 5; warmup++) RunLookups(map, p, lookups);
        var before = GC.GetAllocatedBytesForCurrentThread();
        RunLookups(map, p, lookups);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0L, allocated);

        static void RunLookups(GroundMap map, Vector3 p, int iterations)
        {
            for (var i = 0; i < iterations; i++)
            {
                map.Nearest(p, 2, 2);
                map.HeightAt(p.X, p.Z, p.Y);
            }
        }
    }

    [Fact]
    public void AFingerprintFollowsOnlyWhatTouchesTheTile()
    {
        ZoneScene Scene(Vector3 rock, ulong rockMaterial, Vector3 far)
            => new ZoneScene.Builder()
                .Floor(0, 0, 48, 16, 0)
                .Block(rock, rock + Vector3.One, rockMaterial)
                .Block(far, far + Vector3.One)
                .Build();

        var tile = new TileCoord(0, 0);
        var basis = TileFingerprint.Of(Scene(new Vector3(5, 0, 5), 0, new Vector3(40, 0, 5)), tile, Small);

        Assert.Equal(basis, TileFingerprint.Of(Scene(new Vector3(5, 0, 5), 0, new Vector3(40, 0, 5)), tile, Small));
        Assert.Equal(basis, TileFingerprint.Of(Scene(new Vector3(5, 0, 5), 0, new Vector3(42, 0, 9)), tile, Small));
        Assert.NotEqual(basis, TileFingerprint.Of(Scene(new Vector3(5.5f, 0, 5), 0, new Vector3(40, 0, 5)), tile, Small));
        Assert.NotEqual(basis, TileFingerprint.Of(Scene(new Vector3(5, 0, 5), Surfaces.Hole, new Vector3(40, 0, 5)), tile, Small));
        Assert.NotEqual(basis, TileFingerprint.Of(Scene(new Vector3(5, 0, 5), 0, new Vector3(40, 0, 5)), tile, Small with { AgentRadius = 0.6f }));
        // The far rock touches the tile beside it, which notices the move.
        var right = new TileCoord(2, 0);
        Assert.NotEqual(TileFingerprint.Of(Scene(new Vector3(5, 0, 5), 0, new Vector3(40, 0, 5)), right, Small),
            TileFingerprint.Of(Scene(new Vector3(5, 0, 5), 0, new Vector3(42, 0, 9)), right, Small));
        Assert.Equal(new GroundTileBuilder(Small).Build(Scene(new Vector3(5, 0, 5), 0, new Vector3(40, 0, 5)), tile).Fingerprint, basis);
    }

    [Fact]
    public void ATileBelongsToOneMapAtATime()
    {
        var scene = new ZoneScene.Builder().Floor(0, 0, 16, 16, 0).Build();
        var tile = new GroundTileBuilder(Small).Build(scene, new TileCoord(0, 0));
        using var first = new GroundMap(Small);
        using var second = new GroundMap(Small);
        first.Add(tile);

        Assert.Throws<InvalidOperationException>(() => second.Add(tile));
        Assert.True(first.Remove(tile.Coord));
        second.Add(tile);
        Assert.NotNull(second.Nearest(new Vector3(8, 0, 8), 1, 1));
        Assert.Null(first.Nearest(new Vector3(8, 0, 8), 1, 1));
    }

    [Fact]
    public void AnEmptySquareIsATileThatHoldsNothing()
    {
        var scene = new ZoneScene.Builder().Floor(0, 0, 16, 16, 0).Build();
        var builder = new GroundTileBuilder(Small);
        var empty = builder.Build(scene, new TileCoord(5, 5));
        using var map = new GroundMap(Small);
        map.Add(builder.Build(scene, new TileCoord(0, 0)));

        Assert.True(empty.IsEmpty);
        Assert.Equal(PathEnd.NeedsTiles, map.FindPath(new Vector3(4, 0, 4), new Vector3(88, 0, 88)).End);
        map.Add(empty);
        Assert.True(map.Has(new TileCoord(5, 5)));
        Assert.Equal(PathEnd.GoalOffMesh, map.FindPath(new Vector3(4, 0, 4), new Vector3(88, 0, 88)).End);
        Assert.True(GroundTile.FromBytes(empty.ToBytes(), Small).IsEmpty);
    }
}
