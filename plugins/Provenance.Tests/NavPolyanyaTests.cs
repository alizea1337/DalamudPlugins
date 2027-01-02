using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Threading;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Ground;
using Xunit;
using Xunit.Abstractions;

namespace Provenance.Tests;

/// <summary>The any-angle search over the ground map's polygons, asked through the map (<see cref="WaySearch.Polyanya"/>).</summary>
public class NavPolyanyaTests(ITestOutputHelper output)
{
    /// <summary>Tiles of 16 yalms, no jumps looked for.</summary>
    internal static readonly GroundSettings Small = GroundSettings.Game with { TileCells = 80, Jumps = new() { JumpAcross = 0, MaxDrop = 0 } };

    internal static GroundMap Map(ZoneScene scene, GroundSettings settings, params GroundLink[] links)
    {
        var map = new GroundMap(settings) { WaySearch = WaySearch.Polyanya };
        var builder = new GroundTileBuilder(settings);
        foreach (var tile in GroundTileBuilder.TilesToBuild(scene, settings)) map.Add(builder.Build(scene, tile, links));
        return map;
    }

    /// <summary>A floor with posts and boxes at any angle, and a deck in the middle of it, that high, where one is asked for.</summary>
    internal static ZoneScene Scattered(int seed, float size, int things, float? deck = null)
    {
        var random = new Random(seed);
        float Between(float a, float b) => a + (b - a) * random.NextSingle();
        var builder = new ZoneScene.Builder().Floor(0, 0, size, size, 0);
        if (deck is { } high) builder.Floor(size / 2 - 5, size / 2 - 5, size / 2 + 5, size / 2 + 5, high);
        for (var i = 0; i < things; i++)
        {
            var round = i % 2 == 0;
            var half = round ? new Vector2(Between(0.2f, 1.2f)) : new Vector2(Between(0.3f, 4f), Between(0.3f, 1.5f));
            builder.Place(builder.Mesh(round ? UnitShapes.Cylinder : UnitShapes.Box), Matrix4x4.CreateScale(half.X, 1.5f, half.Y)
                * Matrix4x4.CreateRotationY(Between(0, MathF.PI)) * Matrix4x4.CreateTranslation(Between(1, size - 1), 1.5f, Between(1, size - 1)));
        }
        return builder.Build();
    }

    private static double Across(IReadOnlyList<Vector3> line)
        => line.Zip(line.Skip(1), (a, b) => (double)Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z))).Sum();

    /// <summary>Asks for ways between drawn points and holds each against the reference; how many had one.</summary>
    private int Compare(ZoneScene scene, GroundSettings settings, int seed, int pairs)
    {
        using var map = Map(scene, settings);
        var reference = new WayReference(map, y => y < 1);
        var random = new Random(seed);
        var ways = 0;
        double longest = double.NegativeInfinity, shortest = double.PositiveInfinity, pulledApart = 0, outside = 0;
        for (var i = 0; i < pairs; i++)
        {
            var (from, to) = (reference.Draw(random), reference.Draw(random));
            var path = map.FindPath(from, to, 0.05f, 1f);
            var best = reference.Shortest(from, to);
            Assert.True(best != null == path.IsComplete, $"seed {seed}: {from} to {to}: {path}, the reference {best}");
            if (best == null) continue;
            Assert.True(path.SearchCost != null, $"seed {seed}: Detour had to answer {from} to {to}");
            ways++;
            var off = path.SearchCost.Value - best.Value;
            Assert.True(Math.Abs(off) < 0.01, $"seed {seed}: {from} to {to}: {path.SearchCost:0.0000} where the reference has {best:0.0000}");
            longest = Math.Max(longest, off);
            shortest = Math.Min(shortest, off);
            pulledApart = Math.Max(pulledApart, Math.Abs(Across(path.Corners) - path.SearchCost.Value));
            outside = Math.Max(outside, reference.MostOutside(path.Corners));
        }
        output.WriteLine($"seed {seed}: {ways} of {pairs}, {reference.Corners} corners; off the reference {shortest:0.00000} to {longest:0.00000}; "
            + $"pulled line {pulledApart:0.00000} from the search's, {outside:0.00000} outside");
        Assert.True(pulledApart < 0.01, $"seed {seed}: the pulled line is {pulledApart} from the search's own");
        Assert.True(outside < 0.01, $"seed {seed}: a way runs {outside} off the polygons");
        return ways;
    }

    [Theory]
    [InlineData(1), InlineData(2), InlineData(3), InlineData(4)]
    public void OnOneTileTheWayIsTheShortestThereIs(int seed)
        => Assert.True(Compare(Scattered(seed, 47, 40), Small with { TileCells = 240 }, seed, 40) > 30);

    [Theory]
    [InlineData(11, 80), InlineData(12, 80), InlineData(13, 80), InlineData(14, 80), InlineData(15, 80), InlineData(16, 80)]
    [InlineData(21, 40), InlineData(22, 40), InlineData(23, 40), InlineData(24, 40)]
    public void OverTileBordersTheWayIsTheShortestThereIs(int seed, int cells)
        => Assert.True(Compare(Scattered(seed, 58, 60), Small with { TileCells = cells }, seed, 40) > 30);

    /// <summary>
    /// From and to the very walls: a point there is a hair off the wall's line once it is in single precision, on the wrong side of it as often
    /// as not.
    /// </summary>
    [Theory]
    [InlineData(41), InlineData(42), InlineData(43), InlineData(44)]
    public void FromWallToWallTheWayIsAsShortAsDetoursAndTheSameBackwards(int seed)
    {
        using var map = Map(Scattered(seed, 58, 40), Small);
        var random = new Random(seed);
        var ways = 0;
        while (ways < 200)
        {
            // Points inside things and off the floor come to lie on the nearest wall.
            if (OnWall() is not { } from || OnWall() is not { } to) continue;
            map.WaySearch = WaySearch.Detour;
            var before = map.FindPath(from, to, 0.05f, 1f);
            map.WaySearch = WaySearch.Polyanya;
            var path = map.FindPath(from, to, 0.05f, 1f);
            var back = map.FindPath(to, from, 0.05f, 1f);
            Assert.Equal(before.End, path.End);
            if (!path.IsComplete) continue;
            ways++;
            Assert.True(path.SearchCost < Across(before.Corners) + 0.01, $"{from} to {to}: {path.SearchCost} where Detour's is {Across(before.Corners)}");
            Assert.Equal(path.SearchCost!.Value, back.SearchCost!.Value, 0.01);
        }

        Vector3? OnWall()
        {
            Vector3 at = new(58 * random.NextSingle(), 0, 58 * random.NextSingle());
            return map.Nearest(at, 1.5f, 0.6f) is { } near && Vector2.Distance(new(at.X, at.Z), new(near.X, near.Z)) > 0.05f && near.Y < 1 ? near : null;
        }
    }

    /// <summary>
    /// A wall along the tile border from z 18 to 6.8, on its far side two polygons that meet halfway: turning at the wall's one end the way sees
    /// its other end, and the edge beyond that, all in one line.
    /// </summary>
    [Fact]
    public void AnEdgeInTheVeryLineOfSightIsSeen()
    {
        using var map = HandLaid.Map([(24, 20), (32, 18), (32, 26.4f), (25.4f, 25)], [(25.6f, 0), (32, 0), (32, 6.8f), (23.6f, 5.6f)],
            [(32, 0), (37.4f, 0), (36.8f, 10.4f), (32, 10.2f)], [(32, 10.2f), (36.8f, 10.4f), (37.8f, 23), (32, 22.6f)]);
        Vector3 from = new(28, 0, 21), to = new(28, 0, 3);

        var path = map.FindPath(from, to);

        var paper = Vector2.Distance(new(28, 21), new(32, 18)) + 11.2f + Vector2.Distance(new(32, 6.8f), new(28, 3));
        Assert.Equal(paper, path.SearchCost!.Value, 0.001);
        Assert.Equal(paper, path.Length, 0.01);
        Assert.Equal(paper, map.FindPath(to, from).SearchCost!.Value, 0.001);
    }

    /// <summary>
    /// The way comes down a wall on the tile border, turns at its end, z 8, and the next edge starts there too, while Detour has that end of the
    /// border a 255th off: pulling the corridor tight by Detour's stretches misses the corner and goes round the next one.
    /// </summary>
    [Fact]
    public void WhereDetoursRoundedStretchesPullTheWayRoundTheWrongCornerTheSearchsOwnLineIsTaken()
    {
        using var map = HandLaid.Map([(23.2f, 11.8f), (32, 12), (32, 20.4f), (23.2f, 18.8f)], [(22, 0), (32, 7), (32, 8)], [(22, 0), (32, 8), (21.2f, 7.6f)],
            [(32, 7), (38.4f, 7.2f), (40.4f, 12.4f), (32, 13.4f)], [(32, 13.4f), (40.4f, 12.4f), (40, 21), (32, 20.4f)]);
        Vector3 from = new(28, 0, 16), to = new(22, 0, 6);

        var path = map.FindPath(from, to);

        var paper = Vector2.Distance(new(28, 16), new(32, 12)) + 4 + Vector2.Distance(new(32, 8), new(22, 6));
        Assert.Equal(paper, path.SearchCost!.Value, 0.001);
        Assert.Equal(paper, path.Length, 0.01);
    }

    /// <summary>The same ground on a slope: the corners of the search's own line lie on it, where Detour finds no height right at a polygon's corner too.</summary>
    [Theory]
    [InlineData(0.6f, 0), InlineData(0, 0.6f)]
    public void TheCornersOfTheSearchsOwnLineLieOnTheGround(float alongX, float alongZ)
    {
        float High(float x, float z) => x * alongX + z * alongZ;
        using var map = HandLaid.Map(High, [(23.2f, 11.8f), (32, 12), (32, 20.4f), (23.2f, 18.8f)], [(22, 0), (32, 7), (32, 8)], [(22, 0), (32, 8), (21.2f, 7.6f)],
            [(32, 7), (38.4f, 7.2f), (40.4f, 12.4f), (32, 13.4f)], [(32, 13.4f), (40.4f, 12.4f), (40, 21), (32, 20.4f)]);
        Vector3 from = new(28, High(28, 16), 16), to = new(22, High(22, 6), 6);

        var (there, back) = (map.FindPath(from, to), map.FindPath(to, from));

        Assert.Equal(4, there.Corners.Count);
        Assert.All(there.Corners.Concat(back.Corners), c => Assert.Equal(High(c.X, c.Z), c.Y, 0.3f));
        Assert.True(map.GroundPathClear(there.Corners));
    }

    /// <summary>The same ground with an upright wall on it: from its foot the search's own line begins where Detour's does, not up on the wall.</summary>
    [Fact]
    public void FromTheFootOfAWallTheSearchsOwnLineBeginsWhereDetoursDoes()
    {
        const float wall = 23.19f; // The same cell as 23.2: upright.
        using var map = HandLaid.Map((x, _) => x == wall ? 5 : 0, [(23.2f, 11.8f), (23.2f, 18.8f), (wall, 16.4f)], [(23.2f, 11.8f), (32, 12), (32, 20.4f), (23.2f, 18.8f)],
            [(22, 0), (32, 7), (32, 8)], [(22, 0), (32, 8), (21.2f, 7.6f)], [(32, 7), (38.4f, 7.2f), (40.4f, 12.4f), (32, 13.4f)], [(32, 13.4f), (40.4f, 12.4f), (40, 21), (32, 20.4f)]);
        Vector3 from = new(23, 5, 16), to = new(22, 0, 6);

        var path = map.FindPath(from, to, 1, 5);
        map.WaySearch = WaySearch.Detour;
        var before = map.FindPath(from, to, 1, 5);

        Assert.NotNull(path.SearchCost);
        Assert.Equal(path.SearchCost.Value, path.Length, 0.01);
        Assert.Equal(before.Corners[0], path.Corners[0]);
    }

    /// <summary>
    /// The ground round a corner goes a little more than all the way round: its last polygon lies partly over the first, as on a steep slope
    /// in Outer La Noscea, where such a corner was taken for none and the way led round the next one.
    /// </summary>
    [Theory]
    [InlineData(16), InlineData(32)]
    public void AWayTurnsWhereTheGroundGoesRoundACornerMoreThanOnce(float x)
    {
        using var map = HandLaid.Map([(x, 16), (x - 8, 17.2f), (x - 8, 8), (x, 8)], [(x, 16), (x, 8), (x + 8, 8), (x + 8, 16)],
            [(x, 16), (x + 8, 16), (x + 8, 24), (x, 24)], [(x, 16), (x, 24), (x - 8, 24), (x - 8, 16)]);

        var path = map.FindPath(new(x - 7, 0, 19), new(x - 7, 0, 13));

        Assert.Equal(2 * Math.Sqrt(7 * 7 + 3 * 3), path.SearchCost!.Value, 0.001);
    }

    [Fact]
    public void WhereSheetsOfGroundLieOverEachOtherAtABorderTheSearchDoesNotGoRoundInCircles()
    {
        // Two polygons on each side share the same stretch of the border (as two floors within a step of each other do in a real zone): one can
        // go from one to the next round the corner at (32, 10) without end.
        using var map = HandLaid.Map([(24, 2), (32, 2), (32, 10), (24, 10)], [(26, 4), (32, 4), (32, 10), (26, 10)], [(24, 12), (32, 12), (32, 18), (24, 18)],
            [(32, 2), (40, 2), (40, 10), (32, 10)], [(32, 4), (38, 4), (38, 10), (32, 10)], [(32, 10), (40, 10), (40, 18), (32, 18)]);

        var path = map.FindPath(new(25, 0, 3), new(26, 0, 17));

        Assert.NotNull(path.SearchCost);
        Assert.InRange(path.Searched, 1, 200);
        Assert.Equal(Vector2.Distance(new(25, 3), new(32, 10)) + 2 + Vector2.Distance(new(32, 12), new(26, 17)), path.Length, 0.01);
    }

    /// <summary>
    /// The same in the Azim Steppe: over the very same stretch of the border (x 32, z 8 to 12) one polygon leads onto two sheets, and only the upper
    /// one, which begins there, has a wall at the stretch's end. By the lower one the ground goes all round it.
    /// </summary>
    [Theory]
    [InlineData(false), InlineData(true)]
    public void AWayTurnsWhereOnlyOneOfTwoSheetsBeyondABorderHasAWall(bool upperFirst)
    {
        (float, float)[] lower = [(26, 8), (32, 8), (32, 12), (26, 12)], upper = [(20, 8), (32, 8), (32, 12), (20, 12)];
        using var map = HandLaid.Map(upperFirst ? upper : lower, upperFirst ? lower : upper, [(26, 0), (32, 0), (32, 8), (26, 8)], [(26, 12), (32, 12), (32, 20), (26, 20)],
            [(32, 0), (40, 0), (40, 20), (32, 20)]);
        Vector3 from = new(36, 0, 3), to = new(22, 0, 8.5f);
        var paper = Vector2.Distance(new(36, 3), new(32, 8)) + Vector2.Distance(new(32, 8), new(22, 8.5f));

        Assert.Equal(paper, map.FindPath(from, to, 0.1f, 1f).SearchCost!.Value, 0.001);
        Assert.Equal(paper, map.FindPath(to, from, 0.1f, 1f).SearchCost!.Value, 0.001);
    }

    /// <summary>
    /// The same at a point, (32, 12), where another piece of ground touches the one with the two sheets: that one has no corner there, and the ways onto either sheet have to know it as
    /// the corner of their own ground.
    /// </summary>
    [Theory]
    [InlineData(false), InlineData(true)]
    public void AWayTurnsOntoEitherOfTwoSheetsWhereOtherGroundTouchesToo(bool longFirst)
    {
        (float, float)[] longer = [(32, 8), (38, 8), (38, 20), (32, 20)], shorter = [(32, 8), (36, 8), (36, 12), (32, 12)];
        using var map = HandLaid.Map([(32, 12), (30, 16), (26, 16), (26, 13)], [(26, 8), (32, 8), (32, 12), (26, 11.6f)], longFirst ? longer : shorter, longFirst ? shorter : longer);
        Vector3 from = new(27, 0, 9), to = new(33, 0, 19);
        var paper = Vector2.Distance(new(27, 9), new(32, 12)) + Vector2.Distance(new(32, 12), new(33, 19));

        Assert.Equal(paper, map.FindPath(from, to, 0.1f, 1f).SearchCost!.Value, 0.001);
        Assert.Equal(paper, map.FindPath(to, from, 0.1f, 1f).SearchCost!.Value, 0.001);
    }

    /// <summary>
    /// Recast can leave a small triangle the wrong way round, folded over the polygon beside it (one in each of zones 153, 180, 398 and 401): at one of its
    /// corners, (120.2, 4.6), two walls then leave and none comes in.
    /// </summary>
    [Fact]
    public void AWayTurnsAtTheCornerOfAPolygonFoldedOverItsNeighbour()
    {
        using var map = HandLaid.Map([(127.4f, 0.6f), (127.4f, 11.2f), (120.2f, 4.6f), (120.4f, 4), (121, 0.6f)], [(120.2f, 4.6f), (127.4f, 11.2f), (119, 4.4f)],
            [(119, 4.4f), (127.4f, 11.2f), (115.8f, 11.8f)], [(110, 4.4f), (119, 4.4f), (115.8f, 11.8f)],
            [(100, 0), (127.4f, 0), (127.4f, 0.6f), (121, 0.6f), (104, 0.6f), (100, 0.6f)], [(100, 0.6f), (104, 0.6f), (110, 4.4f), (115.8f, 11.8f), (100, 11.8f)],
            [(119.2f, 4.6f), (120.2f, 4.6f), (119, 4.4f)]);
        Vector3 from = new(118, 0, 5), to = new(122, 0, 3);
        var paper = Vector2.Distance(new(118, 5), new(120.2f, 4.6f)) + Vector2.Distance(new(120.2f, 4.6f), new(122, 3));

        Assert.Equal(paper, map.FindPath(from, to).Length, 0.01);
        Assert.Equal(paper, map.FindPath(to, from).Length, 0.01);
    }

    /// <summary>
    /// The same at a corner the folded polygon shares with its neighbours, (37.4, 48): the edges round it no longer say where the open ground is, so it counts
    /// as a corner to turn at. The way by the border, (32, 35) to (32, 53), is five yalms longer.
    /// </summary>
    [Fact]
    public void AWayTurnsAtACornerThatAFoldedPolygonShares()
    {
        using var map = HandLaid.Map([(8.8f, 32), (32, 32), (32, 53), (8.8f, 54.8f)], [(32, 32), (37, 32), (38, 35), (32, 35)], [(32, 46.4f), (37.4f, 48), (39, 64)], [(32, 46.4f), (39, 64), (32, 64)],
            [(37, 32), (64, 32), (64, 35.4f), (38, 35)], [(38, 35), (64, 35.4f), (64, 46.2f), (37.4f, 48)], [(37.4f, 48), (64, 46.2f), (64, 64), (39, 64)], [(37.4f, 48), (32, 46.4f), (36.2f, 52.8f)]);
        Vector2 from = new(34.68695f, 32.47482f), to = new(35.57263f, 50.946022f);
        var paper = Vector2.Distance(from, new(38, 35)) + Vector2.Distance(new(38, 35), new(37.4f, 48)) + Vector2.Distance(new(37.4f, 48), to);

        Assert.Equal(paper, map.FindPath(new(from.X, 0, from.Y), new(to.X, 0, to.Y), 0.3f, 1f).Length, 0.01);
    }

    /// <summary>The two ways between two points, held against Detour's: never dearer, whichever way round the polygons were given.</summary>
    private static void HoldsAgainstDetour(GroundMap map, Vector3 from, Vector3 to, float reach = 0.3f)
    {
        foreach (var (a, b) in new[] { (from, to), (to, from) })
        {
            map.WaySearch = WaySearch.Detour;
            var before = map.FindPath(a, b, reach, 1f);
            map.WaySearch = WaySearch.Polyanya;
            var now = map.FindPath(a, b, reach, 1f);
            Assert.True(before.IsComplete && now.IsComplete, $"{a} to {b}: {before}, {now}");
            Assert.True(now.RoutingCost <= before.RoutingCost + 0.01, $"{a} to {b}: {now.RoutingCost} by {string.Join(" ", now.Corners)}, where Detour's costs {before.RoutingCost} by {string.Join(" ", before.Corners)}");
        }
    }

    /// <summary>
    /// A landing with two decks on the same stretch of its border (x 32), one climbing away from it and one falling away. From deck to deck one has to come
    /// to the landing and turn back: there is no straight way, though seen from above one lies right over the other.
    /// </summary>
    [Theory]
    [InlineData(false), InlineData(true)]
    public void FromOneDeckToTheOtherTheWayComesToTheLandingBothHangOn(bool upperFirst)
    {
        // The lower deck is a cell wider, so that the two can be told apart by where their corners lie.
        static float High(float x, float z) => x > 31.9f ? 20 : z is > 3.9f and < 8.1f ? 20 + (32 - x) / 2 : 20 - (32 - x) / 2;
        (float, float)[] upper = [(16, 4), (32, 4), (32, 8), (16, 8)], lower = [(16, 3.8f), (32, 3.8f), (32, 8.2f), (16, 8.2f)];
        using var map = HandLaid.Map(High, upperFirst ? upper : lower, upperFirst ? lower : upper, [(32, 2), (40, 2), (40, 10), (32, 10)]);
        var random = new Random(1);
        for (var i = 0; i < 200; i++)
        {
            Vector3 below = new(17 + 14 * random.NextSingle(), 0, 4.3f + 3.4f * random.NextSingle()), above = new(17 + 14 * random.NextSingle(), 0, 4.3f + 3.4f * random.NextSingle());
            below.Y = 20 - (32 - below.X) / 2;
            above.Y = 20 + (32 - above.X) / 2;

            HoldsAgainstDetour(map, below, above, 0.1f);

            foreach (var way in new[] { map.FindPath(below, above, 0.1f, 1f), map.FindPath(above, below, 0.1f, 1f) })
                Assert.True(way.Corners.Max(c => c.X) > 31.9f, $"{below} to {above} straight through the deck: {string.Join(" ", way.Corners)}");
        }
    }

    /// <summary>
    /// Two sheets side by side on a landing's border (x 32) that only touch, in (32, 12), one there two yalms over the other: each fits the landing somewhere along its
    /// edge, so the map joins both to it. From one to the other one goes by the bridge behind them.
    /// </summary>
    [Fact]
    public void WhereTwoSheetsTouchFarOverEachOtherTheWayDoesNotTurnThere()
    {
        (float, float)[] left = [(20, 0), (32, 0), (32, 12), (20, 12), (20, 11)], right = [(20, 12.4f), (32, 12), (32, 24), (20, 24), (20, 13.4f)], bridge = [(18, 11), (20, 11), (20, 12), (20, 12.4f), (20, 13.4f), (18, 13.4f)];
        using var map = HandLaid.Map((polygon, x, z) => (x, z) != (32, 12) ? 20 : polygon == 0 ? 21 : polygon == 1 ? 19 : 20, left, right, bridge, [(32, 0), (40, 0), (40, 24), (32, 24)]);
        Vector3 from = new(26, 20, 11), to = new(26, 20, 13);

        HoldsAgainstDetour(map, from, to, 0.1f);

        Assert.All(map.FindPath(from, to, 0.1f, 1f).Corners.Concat(map.FindPath(to, from, 0.1f, 1f).Corners), c => Assert.InRange(c.X, 18, 26.01f));
    }

    /// <summary>
    /// Sheets on both sides of a border (x 32) that lie yalms apart at one end of what they share: there the search's own line can turn in the air. It is held against the ground and Detour
    /// asked where it can't be walked; and where the corridor pulled tight cuts such a corner, so that it is the shorter of the two, the search's own is taken.
    /// </summary>
    [Theory]
    [InlineData(new[] { 34.520214f, 28.867086f, 24.616972f, 13.094913f, 30.015207f, 10.083403f }, false, new[] { "5.4 31.1 0 32 25.7 0 32 28.6 25.8", "0 30.9 9.2 32 29.1 9.2 32 27.8 17.4",
        "32 25.7 0 49.2 31.4 25.8 32 28.1 24.4", "32 28 24 36.4 28.8 24 36.4 32.3 29", "32 28 24 36.4 32.3 29 32 31.4 29" })]
    [InlineData(new[] { 26.101154f, 28.975916f, 14.047032f, 25.987223f, 28.511992f, 12.758243f }, true, new[] { "21.6 28.6 11 32 28.4 11.4 32 28.4 13.6", "21.6 28.6 11 32 28.4 13.6 23 28.6 13.6",
        "18.6 30.7 12.2 32 28.4 12.2 32 27.5 16", "32 28.4 9.2 48.2 27.5 32 32 27.6 32", "32 28.4 12.4 46.4 34.5 15.6 32 30.2 15.6" })]
    public void OverABorderWhereSheetsLieApartEveryStepCanBeWalked(float[] ends, bool searched, string[] polygons)
    {
        var rings = polygons.Select(p => p.Split(' ').Select(v => float.Parse(v, CultureInfo.InvariantCulture)).Chunk(3).ToArray()).ToArray();
        using var map = HandLaid.Map((polygon, x, z) => rings[polygon].First(c => c[0] == x && c[2] == z)[1], rings.Select(r => r.Select(c => (c[0], c[2])).ToArray()).ToArray());

        var path = map.FindPath(new(ends[0], ends[1], ends[2]), new(ends[3], ends[4], ends[5]), 0.1f, 0.5f);

        Assert.True(path.IsComplete);
        Assert.Equal(searched, path.SearchCost != null);
        Assert.All(path.Corners.Zip(path.Corners.Skip(1)), step => Assert.True(map.GroundTurnClear(step.First, step.Second), $"{step} of {string.Join(" ", path.Corners)}"));
    }

    /// <summary>
    /// The same with a long way round on level ground from the one to the other. It costs just what it is long, so nothing but what the search knows it passed over says that Detour's, by the
    /// border, is the shorter: over one stretch where both hang on it, or round the point where they touch.
    /// </summary>
    [Theory]
    [InlineData(false), InlineData(true)]
    public void BesideALongWayRoundTheWayByTheBorderIsNotForgotten(bool touching)
    {
        using var map = touching
            ? HandLaid.Map((polygon, x, z) => (x, z) != (32, 12) ? 20 : polygon == 0 ? 20.4f : polygon == 1 ? 19.6f : 20, [(20, 10), (32, 10), (32, 12), (20, 12)], [(20, 12.4f), (32, 12), (32, 14), (20, 14)],
                [(2, 10), (20, 10), (20, 12), (2.2f, 12), (2, 12)], [(2, 12), (2.2f, 12), (2.2f, 12.4f), (2, 12.4f)], [(2, 12.4f), (2.2f, 12.4f), (20, 12.4f), (20, 14), (2, 14)], [(32, 10), (40, 10), (40, 14), (32, 14)])
            : HandLaid.Map([(24, 4), (32, 4), (32, 8), (24, 8)], [(16, 4.4f), (32, 4.4f), (32, 7), (16, 7)], [(24, 8), (32, 8), (32, 12), (24, 12)], [(12, 8), (16, 8), (24, 8), (24, 12), (12, 12)],
                [(12, 4.4f), (16, 4.4f), (16, 7), (16, 8), (12, 8)], [(32, 3), (40, 3), (40, 8), (32, 8)]);

        if (touching) HoldsAgainstDetour(map, new(30, 20, 11), new(30, 20, 13), 0.1f);
        else HoldsAgainstDetour(map, new(31, 0, 7.7f), new(23, 0, 5.7f), 0.1f);
    }

    /// <summary>The same on level ground, where only the length can be wrong: in over the border (z 32) and out again over the same stretch, a corner nearer than the one that ends the wall.</summary>
    [Theory]
    [InlineData(false), InlineData(true)]
    public void InAndOutOverOneStretchOfABorderTheWayIsNoDearerThanDetours(bool turned)
    {
        (float, float)[][] ground = [[(41, 30), (48, 29.8f), (47.8f, 32), (42.4f, 32)], [(48, 29.8f), (49.6f, 30), (50, 32), (47.8f, 32)], [(49.6f, 30), (64, 29.4f), (64, 32), (50, 32)],
            [(40.4f, 26), (46.4f, 26), (46.4f, 32), (40.4f, 32)], [(44, 32), (57.8f, 32), (57.4f, 35)]];
        using var map = HandLaid.Map(turned ? ground.Reverse().ToArray() : ground);

        HoldsAgainstDetour(map, new(57.69527f, 0, 30.075827f), new(44.42879f, 0, 31.0899f));
    }

    /// <summary>Two pieces of ground that touch in a corner of a folded polygon, (47.2, 37.4): what gets to that point on the one says nothing of the other.</summary>
    [Fact]
    public void PastTheCornerOfAFoldedPolygonTheWayIsNoDearerThanDetours()
    {
        using var map = HandLaid.Map([(32, 38.4f), (47.2f, 37.4f), (47.2f, 64), (32, 64)], [(47.2f, 32), (47.4f, 32), (47.4f, 37.2f)], [(47.2f, 32), (47.4f, 37.2f), (47.2f, 37.4f)],
            [(47.2f, 37.4f), (47.4f, 37.2f), (47.4f, 64), (47.2f, 64)], [(47.4f, 37.2f), (64, 38), (64, 64), (47.4f, 64)], [(47.2f, 37.4f), (32, 38.4f), (39.6f, 51)], [(64, 52.2f), (84.2f, 51.8f), (84.8f, 61), (64, 61.4f)],
            [(64, 61.4f), (84.8f, 61), (85.4f, 64)], [(64, 61.4f), (85.4f, 64), (64, 64)], [(84.2f, 51.8f), (91.4f, 52.6f), (91.2f, 61.6f), (84.8f, 61)], [(84.8f, 61), (91.2f, 61.6f), (90.2f, 64), (85.4f, 64)],
            [(91.2f, 61.6f), (96, 61.4f), (96, 64), (90.2f, 64)]);

        HoldsAgainstDetour(map, new(93.19099f, 0, 62.938538f), new(40.355873f, 0, 43.519066f));
    }

    /// <summary>A way over the polygons a fold touches, (66.2, 16.6) to (94.6, 32) and its neighbours, need not be the shortest any more than one over the fold itself: Detour is asked there too.</summary>
    [Fact]
    public void PastAPolygonThatAFoldLiesOverTheWayIsNoDearerThanDetours()
    {
        using var map = HandLaid.Map([(0f, 0f), (24.8f, 0f), (25f, 3.6f), (0f, 3.6f)], [(0f, 3.6f), (25f, 3.6f), (24.4f, 4f), (0f, 4f)], [(0f, 4f), (24.4f, 4f), (25.2f, 21f), (0f, 18.2f)],
            [(0f, 18.2f), (25.2f, 21f), (25.4f, 32f), (0f, 32f)], [(24.8f, 0f), (30.4f, 0f), (30.4f, 3.6f)], [(24.8f, 0f), (30.4f, 3.6f), (25f, 3.6f)],
            [(25.2f, 21f), (30.4f, 16.2f), (30.6f, 32f), (25.4f, 32f)], [(30.4f, 0f), (32f, 0f), (32f, 3.6f), (30.4f, 3.6f)], [(29.8f, 4f), (32f, 4f), (32f, 16.6f)],
            [(29.8f, 4f), (32f, 16.6f), (30.4f, 16.2f)], [(30.4f, 16.2f), (32f, 16.6f), (32f, 32f)], [(30.4f, 16.2f), (32f, 32f), (30.6f, 32f)],
            [(11.8f, 32f), (21.2f, 32f), (20.4f, 45f)], [(32f, 0f), (38f, 0f), (39f, 15.2f), (32f, 16.2f)], [(38f, 0f), (43.2f, 0f), (42f, 14.8f), (39f, 15.2f)],
            [(43.2f, 0f), (52f, 0f), (51f, 15.6f), (42f, 14.8f)], [(52f, 0f), (59f, 0f), (60f, 15.2f)], [(52f, 0f), (60f, 15.2f), (51f, 15.6f)],
            [(59f, 0f), (64f, 0f), (64f, 12.8f)], [(59f, 0f), (64f, 12.8f), (60f, 15.2f)], [(64f, 0f), (66f, 0f), (66.6f, 11f)],
            [(64f, 0f), (66.6f, 11f), (64f, 11.2f)], [(64f, 11.2f), (66.6f, 11f), (66.2f, 16.6f)], [(64f, 11.2f), (66.2f, 16.6f), (64f, 15.6f)],
            [(66f, 0f), (94.2f, 0f), (94.2f, 11.6f), (66.6f, 11f)], [(66.2f, 16.6f), (94.4f, 16.2f), (94.6f, 32f)], [(66.2f, 16.6f), (94.6f, 32f), (66.4f, 32f)],
            [(94.2f, 0f), (96f, 0f), (96f, 12.6f), (94.2f, 11.6f)], [(94.2f, 11.6f), (96f, 12.6f), (96f, 16.4f), (94.4f, 16.2f)], [(94.4f, 16.2f), (96f, 16.4f), (96f, 32f), (94.6f, 32f)],
            [(66.2f, 16.6f), (66.4f, 32f), (75.8f, 26.8f)], [(88.4f, 32f), (91.4f, 32f), (91.6f, 52.8f), (88.4f, 54.4f)]);

        HoldsAgainstDetour(map, new(91.42318f, 0, 34.410294f), new(20.07907f, 0, 35.11376f));
    }

    /// <summary>The start lies in the folded polygon itself, the one with the corner (15.4, 2.4); the polygons far from it only make the map take that one for the start's.</summary>
    [Fact]
    public void OutOfAFoldedPolygonTheWayIsNoDearerThanDetours()
    {
        using var map = HandLaid.Map([(0, 0), (1.6f, 0), (1.4f, 1.6f), (0, 1.2f)], [(0, 1.2f), (1.4f, 1.6f), (1.4f, 4.2f), (0, 4.2f)], [(0, 4.2f), (1.4f, 4.2f), (1.8f, 4.6f), (0, 4.6f)], [(0, 4.6f), (1.8f, 4.6f), (1.4f, 32), (0, 32)],
            [(1.4f, 1.6f), (22.6f, 1.2f), (22.4f, 4.2f)], [(1.4f, 1.6f), (22.4f, 4.2f), (1.4f, 4.2f)], [(1.4f, 4.2f), (22.4f, 4.2f), (22.6f, 4.6f), (1.8f, 4.6f)], [(1.8f, 4.6f), (22.6f, 4.6f), (23, 32), (1.4f, 32)],
            [(22.2f, 0), (24.6f, 0), (25.4f, 1.4f), (22.6f, 1.2f)], [(22.6f, 1.2f), (25.4f, 1.4f), (24.6f, 4.2f)], [(22.6f, 1.2f), (24.6f, 4.2f), (22.4f, 4.2f)], [(22.4f, 4.2f), (24.6f, 4.2f), (25, 4.6f)],
            [(22.4f, 4.2f), (25, 4.6f), (22.6f, 4.6f)], [(22.6f, 4.6f), (25, 4.6f), (25, 32)], [(22.6f, 4.6f), (25, 32), (23, 32)], [(25, 4.6f), (32, 4.6f), (32, 32), (25, 32)],
            [(22.6f, 1.2f), (1.4f, 1.6f), (15.4f, 2.4f)], [(32, 12.4f), (51.4f, 11.4f), (46.6f, 14.6f), (32, 14.6f)], [(32, 14.6f), (46.6f, 14.6f), (46.2f, 32)], [(46.6f, 14.6f), (64, 14), (64, 32)],
            [(46.6f, 14.6f), (64, 32), (46.2f, 32)], [(64, 26.8f), (77.6f, 28.2f), (75.6f, 32), (64, 32)], [(64, 32), (75.8f, 32), (76.8f, 59.8f)], [(75.8f, 32), (81.4f, 32), (81.2f, 60.4f), (76.8f, 59.8f)]);

        HoldsAgainstDetour(map, new(14.833901f, 0, 2.1009881f), new(23.138023f, 0, 13.325701f));
        HoldsAgainstDetour(map, new(14.833901f, 0, 2.1009881f), new(78.83483f, 0, 57.16906f));
    }

    /// <summary>
    /// Walls whose room ends right on a tile's border, so that the neighbour's edge goes on past their corners: the way turns at the end of a
    /// partly shared edge. Detour keeps such an end to a 255th of the edge only, so the pulled line may lie a little off the search's own.
    /// </summary>
    [Theory]
    [InlineData(15.6f, 5.1f, 9.3f), InlineData(15.6f, 3.3f, 26.7f), InlineData(31.6f, 9.9f, 24.3f)]
    public void AWayTurnsAtTheEndOfAPartlySharedEdge(float wall, float low, float high)
    {
        var scene = new ZoneScene.Builder().Floor(0, 0, 48, 32, 0).Block(new(wall - 3, 0, low), new(wall, 3, high)).Build();
        using var map = Map(scene, Small);
        var reference = new WayReference(map, y => y < 1);
        var random = new Random(3);
        var turned = 0;
        for (var i = 0; i < 40; i++)
        {
            Vector3 from = new(wall - 8 + 4 * random.NextSingle(), 0, low + (high - low) * random.NextSingle());
            Vector3 to = new(wall + 0.6f + 3 * random.NextSingle(), 0, low + (high - low) * random.NextSingle());

            var path = map.FindPath(from, to, 0.05f, 1f);

            var best = reference.Shortest(from, to)!.Value;
            Assert.InRange(path.SearchCost!.Value, best - 0.001, best + 0.001);
            Assert.InRange(Across(path.Corners), best - 0.01, best + 0.01);
            Assert.True(reference.MostOutside(path.Corners) < 0.04);
            if (path.Corners.Count > 2) turned++;
        }
        Assert.True(turned > 30);
    }

    [Theory]
    [InlineData(0, 0), InlineData(1, 0), InlineData(0, 1), InlineData(1, 1)]
    public void WhereFourTilesMeetAWayGoesStraightOverOrRoundTheCornerThere(int right, int up)
    {
        Vector3 from = new(10, 0, 10), to = new(22, 0, 22);
        using var open = Map(new ZoneScene.Builder().Floor(0, 0, 32, 32, 0).Build(), Small);
        Assert.Equal(2, open.FindPath(from, to).Corners.Count);
        Assert.NotNull(open.FindPath(from, to).SearchCost);

        // A block in one of the four tiles, its room ending exactly where they meet.
        Vector3 least = new(right == 1 ? 16.4f : 11, 0, up == 1 ? 16.4f : 11);
        using var map = Map(new ZoneScene.Builder().Floor(0, 0, 32, 32, 0).Block(least, least + new Vector3(4.6f, 3, 4.6f)).Build(), Small);
        var reference = new WayReference(map, y => y < 1);
        foreach (var (a, b) in new[] { (from, to), (to, from), (new Vector3(10, 0, 22), new Vector3(22, 0, 10)), (new Vector3(22, 0, 10), new Vector3(10, 0, 22)),
            (new Vector3(8, 0, 15), new Vector3(15, 0, 8)), (new Vector3(24, 0, 17), new Vector3(17, 0, 24)) })
            Assert.Equal(reference.Shortest(a, b)!.Value, map.FindPath(a, b).SearchCost!.Value, 0.001);
    }

    [Fact]
    public void AWayIntoATileNotBuiltIsAnsweredByDetourAndFoundOnceItIsThere()
    {
        var scene = new ZoneScene.Builder().Floor(0, 0, 48, 16, 0).Build();
        using var map = new GroundMap(Small) { WaySearch = WaySearch.Polyanya };
        var builder = new GroundTileBuilder(Small);
        map.Add(builder.Build(scene, new(0, 0)));
        map.Add(builder.Build(scene, new(2, 0)));
        Vector3 from = new(3, 0, 8), to = new(45, 0, 8);

        var early = map.FindPath(from, to);
        map.Add(builder.Build(scene, new(1, 0)));
        var late = map.FindPath(from, to);

        Assert.Equal(PathEnd.NeedsTiles, early.End);
        Assert.Equal([new TileCoord(1, 0)], early.Needed);
        Assert.Null(early.SearchCost);
        Assert.Equal(PathEnd.Complete, late.End);
        Assert.Equal(42, late.SearchCost!.Value, 0.01);
    }

    /// <summary>A cost that throws at one of the times it is asked, and only then.</summary>
    private sealed class ThrowsOnce(int at) : IStepCosts
    {
        private int asked;

        public float Extra(Vector3 from, Vector3 to) => ++asked == at ? throw new IndexOutOfRangeException() : 0;
    }

    /// <summary>
    /// An error in the any-angle search costs the player nothing but the straighter way: Detour answers, the log hears of it once, and the next question starts afresh.
    /// Costs that throw once do so on that search's turn, which comes first: in what weighs its way (the first time), and in what is asked beside it (the later ones).
    /// </summary>
    [Theory]
    [InlineData(1), InlineData(2), InlineData(10), InlineData(40)]
    public void WhereTheSearchThrowsDetourAnswersAndTheNextQuestionIsAsBefore(int at)
    {
        var said = new List<string>();
        using var map = Map(Scattered(4, 58, 60), Small);
        map.Report = said.Add;
        Vector3 from = new(1, 0, 1), to = new(57, 0, 57);
        NavRules Costs(int throws) => new() { StepCosts = new ThrowsOnce(throws) };
        var before = map.FindPath(from, to, rules: Costs(0));
        map.WaySearch = WaySearch.Detour;
        var detours = map.FindPath(from, to, rules: Costs(0));
        map.WaySearch = WaySearch.Polyanya;
        Assert.NotEqual(detours.Corners, before.Corners);

        var failed = map.FindPath(from, to, rules: Costs(at));
        var again = map.FindPath(from, to, rules: Costs(at));
        var after = map.FindPath(from, to, rules: Costs(0));

        Assert.Equal(PathEnd.Complete, failed.End);
        Assert.Equal(detours.Corners, failed.Corners);
        Assert.Equal(detours.Corners, again.Corners);
        Assert.Equal(before.Corners, after.Corners);
        Assert.Contains(nameof(IndexOutOfRangeException), Assert.Single(said));
    }

    /// <summary>Without anybody to tell, in tests and tools, an error isn't covered up.</summary>
    [Fact]
    public void WithNobodyToTellAnErrorOfTheSearchIsThrownOn()
    {
        using var map = Map(Scattered(4, 58, 60), Small);

        Assert.Throws<IndexOutOfRangeException>(() => map.FindPath(new(1, 0, 1), new(46, 0, 46), rules: new NavRules { StepCosts = new ThrowsOnce(1) }));
    }

    /// <summary>An unreachable goal makes the map find out what is joined to what: that holds until a tile changes.</summary>
    [Fact]
    public void WhatALongVainSearchFoundOutIsForgottenOnceATileChanges()
    {
        // Two fields full of posts and boxes with a gap of four yalms between them, then with a bridge over it.
        ZoneScene Fields(bool bridge)
        {
            var random = new Random(5);
            var builder = new ZoneScene.Builder().Floor(0, 0, 94, 96, 0).Floor(98, 0, 128, 96, 0);
            if (bridge) builder.Floor(94, 40, 98, 44, 0);
            for (var i = 0; i < 500; i++)
            {
                Vector3 at = new(90 * random.NextSingle(), 0, 94 * random.NextSingle());
                builder.Block(at, at + new Vector3(0.3f + random.NextSingle(), 3, 0.3f + random.NextSingle()));
            }
            return builder.Build();
        }
        var (apart, joined) = (Fields(false), Fields(true));
        using var map = Map(apart, Small);
        Vector3 from = new(1, 0, 1), to = new(120, 0, 90);
        void Put(ZoneScene scene) { for (var x = 5; x <= 6; x++) map.Add(new GroundTileBuilder(Small).Build(scene, new TileCoord(x, 2), [])); }

        for (var round = 0; round < 2; round++)
        {
            Assert.Equal(PathEnd.Unreachable, map.FindPath(from, to).End);
            Assert.Equal(PathEnd.Unreachable, map.FindPath(from, to).End);
            Put(joined);
            Assert.NotNull(map.FindPath(from, to).SearchCost);
            Put(apart);
        }
    }

    /// <summary>
    /// Three tiles in a row, asked before the third is there. A corner on the first one's border is named by a point of the second, and the third
    /// cuts the second's other border anew, so that its points are numbered otherwise: what the first knew of them is wrong then.
    /// </summary>
    [Fact]
    public void AfterATileComesTheCornersTwoTilesAwayAreStillTheirOwn()
    {
        (float, float)[][] first = [[(20, 2), (32, 2), (32, 6), (20, 6)]];
        (float, float)[][] second = [[(56, 0.6f), (64, 0.6f), (64, 20), (56, 20), (56, 13), (56, 10)], [(32, 0.6f), (40, 0.6f), (40, 10), (40, 13), (40, 20), (32, 20)], [(40, 10), (56, 10), (56, 13), (40, 13)]];
        (float, float)[][] third = [[(64, 4), (70, 4), (70, 10), (64, 10)], [(64, 4), (65.2f, 2.2f), (66.2f, 2.2f), (70, 4)], [(65.2f, 2.2f), (66, 1), (72, 1), (72, 2.2f), (66.2f, 2.2f)],
            [(64, 15), (72, 15), (72, 19), (64, 19)], [(72, 1), (74, 1), (74, 19), (72, 19), (72, 15), (72, 2.2f)]];
        using var map = HandLaid.Map([.. first, .. second]);
        using var apart = HandLaid.Map(third);
        Vector3 from = new(28, 0, 5.4f), to = new(66.1f, 0, 1.2f);
        Assert.True(map.FindPath(from, new(58, 0, 12)).IsComplete);
        var tile = apart.Tile(new TileCoord(2, 0))!;
        apart.Remove(new TileCoord(2, 0));

        map.Add(tile);

        // By (32, 6), (40, 10), (56, 10) and (64, 4).
        var paper = Vector2.Distance(new(28, 5.4f), new(32, 6)) + Vector2.Distance(new(32, 6), new(40, 10)) + 16 + 10 + Vector2.Distance(new(64, 4), new(66.1f, 1.2f));
        Assert.Equal(paper, map.FindPath(from, to).SearchCost!.Value, 0.001);
    }

    /// <summary>The views of a tile and its neighbours go when it changes: each answer is a map's that was built that way from the start.</summary>
    [Fact]
    public void AfterATileIsReplacedOrTakenOutTheWayIsThatOfTheMapAsItIsNow()
    {
        var plain = new ZoneScene.Builder().Floor(0, 0, 48, 48, 0).Build();
        var walled = new ZoneScene.Builder().Floor(0, 0, 48, 48, 0).Block(new(17, 0, 20), new(31, 3, 22)).Block(new(20, 0, 26), new(48, 3, 28)).Build();
        using var map = Map(plain, Small);
        using var fresh = Map(walled, Small);
        var builder = new GroundTileBuilder(Small);
        Vector3 from = new(24, 0, 3), to = new(26, 0, 45);
        var straight = map.FindPath(from, to);

        foreach (var tile in fresh.Tiles()) map.Add(builder.Build(walled, tile));
        var round = map.FindPath(from, to);
        map.Remove(new(1, 1));
        var beside = map.FindPath(from, to);
        foreach (var tile in fresh.Tiles()) map.Add(builder.Build(plain, tile));
        var again = map.FindPath(from, to);

        Assert.Equal(fresh.FindPath(from, to).Corners, round.Corners);
        Assert.True(round.Length > straight.Length + 3);
        Assert.True(beside.IsComplete && beside.SearchCost != null && beside.Corners.All(c => c.X is <= 16.01f or >= 31.99f || c.Z is <= 16.01f or >= 31.99f), $"{beside}");
        Assert.Equal(straight.Corners, again.Corners);
    }

    /// <summary>A floor, a deck 4 yalms over its far half, one stair between them, and pillars through both.</summary>
    private static ZoneScene Storeys()
    {
        var builder = new ZoneScene.Builder().Floor(0, 0, 64, 48, 0).Floor(30, 0, 64, 48, 4);
        builder.Place(builder.Mesh([new(22, 0, 38), new(30, 4, 38), new(30, 4, 42), new(22, 0, 42)], [0, 2, 1, 0, 3, 2]), Matrix4x4.Identity);
        foreach (var (x, z) in new[] { (36f, 10f), (44f, 22f), (52f, 14f), (40f, 34f), (56f, 32f), (48f, 6f) })
            builder.Block(new(x - 1.5f, 0, z - 1.5f), new(x + 1.5f, 8, z + 1.5f));
        return builder.Build();
    }

    [Theory]
    [InlineData(0f), InlineData(4f)]
    public void OnEitherOfTwoStoreysTheCornersOfTheOtherAreNothing(float storey)
    {
        using var map = Map(Storeys(), Small);
        var reference = new WayReference(map, y => MathF.Abs(y - storey) < 0.5f);
        var random = new Random(8);
        var ways = 0;
        for (var i = 0; i < 60; i++)
        {
            Vector3 On() => reference.Draw(random) with { Y = storey };
            Vector3 a, b;
            do (a, b) = (On(), On()); while (a.X < 32 || b.X < 32);
            // The other storey first, so that its corners were seen by the same searcher.
            map.FindPath(a with { Y = 4 - storey }, b with { Y = 4 - storey }, 1f, 1f);

            var path = map.FindPath(a, b, 0.05f, 1f);

            // The blocks are hollow: a point drawn inside one has no way out, for either.
            var best = reference.Shortest(a, b);
            Assert.True(best != null == (path.SearchCost != null), $"{a} to {b}: {path}, the reference {best}");
            if (best == null) continue;
            ways++;
            Assert.Equal(best.Value, path.SearchCost!.Value, 0.001);
            Assert.All(path.Corners, c => Assert.InRange(c.Y, storey - 0.3f, storey + 0.5f));
        }
        Assert.True(ways > 40, $"{ways}");
    }

    [Fact]
    public void FromOneStoreyToTheOtherTheWayGoesByTheStair()
    {
        using var map = Map(Storeys(), Small);
        Vector3 under = new(50, 0, 10), over = new(50, 4, 10);

        foreach (var (from, to) in new[] { (under, over), (over, under) })
        {
            var path = map.FindPath(from, to, 1f, 1f);

            Assert.True(path.IsComplete && path.SearchCost != null, $"{path}");
            Assert.True(MathF.Abs(path.Corners[^1].Y - to.Y) < 0.5f, $"{path.Corners[^1]}");
            // Twice from the pillars' field to the stair's top at x 30, and the stair itself twice.
            Assert.InRange(path.Length, 80f, 100f);
            for (var i = 1; i < path.Corners.Count; i++)
            {
                var (a, b) = (path.Corners[i - 1], path.Corners[i]);
                Assert.True(MathF.Abs(a.Y - b.Y) <= 0.3f + 0.75f * Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z)), $"{a} to {b} leaves the floor");
            }
        }
    }

    // ---- links ----

    private static readonly LinkKind[] Kinds = [LinkKind.Jump, LinkKind.Drop, LinkKind.Door, LinkKind.Lift, LinkKind.WalkOver];

    /// <summary>Long walls 9 yalms apart, each with one gap, and boxes between them.</summary>
    private static ZoneScene Walls(int seed)
    {
        var random = new Random(seed);
        var builder = new ZoneScene.Builder().Floor(0, 0, 58, 58, 0);
        for (var x = 9f; x < 55; x += 9)
        {
            var gap = 4 + 48 * random.NextSingle();
            builder.Block(new(x, 0, 0), new(x + 0.7f, 3, gap)).Block(new(x, 0, gap + 2), new(x + 0.7f, 3, 58));
            for (var k = 0; k < 3; k++)
            {
                Vector3 at = new(x + 2 + 4 * random.NextSingle(), 0, 4 + 48 * random.NextSingle());
                builder.Block(at, at + new Vector3(1.4f, 3, 2.3f));
            }
        }
        return builder.Build();
    }

    private static List<GroundLink> DrawLinks(WayReference reference, Random random, int count)
    {
        var links = new List<GroundLink>();
        while (links.Count < count)
        {
            var (a, b) = (reference.Draw(random), reference.Draw(random));
            // One worth taking: the walk is far longer (or there is none).
            if (Vector3.Distance(a, b) is > 3 and < 12 and var length && !(reference.Shortest(a, b) < 2.5 * length)) links.Add(new(a, b, Kinds[random.Next(Kinds.Length)], random.Next(2) == 0, (uint)links.Count + 1));
        }
        return links;
    }

    /// <summary>
    /// The cheapest way with links by the plain rule: walk (as the reference walks) to a link, pay for it, walk on, over any links in any order.
    /// </summary>
    private static double? Cheapest(WayReference reference, GroundMap map, IReadOnlyList<GroundLink> links, Vector3 from, Vector3 to)
    {
        var steps = new List<(Vector3 On, Vector3 Off, double Cost)>();
        foreach (var link in links)
            if (map.JoinedLinkEnds(link) is { } ends)
            {
                var cost = NavFilter.LinkCost(link.Kind, Vector3.Distance(ends.From, ends.To));
                steps.Add((ends.From, ends.To, cost));
                if (link.BothWays) steps.Add((ends.To, ends.From, cost));
            }
        var best = steps.Select(s => (reference.Shortest(from, s.On) ?? double.PositiveInfinity) + s.Cost).ToArray();
        var done = new bool[steps.Count];
        var found = reference.Shortest(from, to) ?? double.PositiveInfinity;
        while (true)
        {
            var at = -1;
            for (var i = 0; i < best.Length; i++) if (!done[i] && double.IsFinite(best[i]) && (at < 0 || best[i] < best[at])) at = i;
            if (at < 0 || best[at] >= found) return double.IsFinite(found) ? found : null;
            done[at] = true;
            found = Math.Min(found, best[at] + (reference.Shortest(steps[at].Off, to) ?? double.PositiveInfinity));
            for (var i = 0; i < best.Length; i++)
                if (!done[i]) best[i] = Math.Min(best[i], best[at] + (reference.Shortest(steps[at].Off, steps[i].On) ?? double.PositiveInfinity) + steps[i].Cost);
        }
    }

    [Theory]
    [InlineData(31, 8), InlineData(32, 8), InlineData(33, 20), InlineData(34, 20)]
    public void WithLinksOfEveryKindTheWayIsTheCheapestThereIs(int seed, int count)
    {
        var scene = Walls(seed);
        var random = new Random(seed);
        List<GroundLink> links;
        using (var bare = Map(scene, Small)) links = DrawLinks(new WayReference(bare, y => y < 1), random, count);
        using var map = Map(scene, Small, links.ToArray());
        var reference = new WayReference(map, y => y < 1);
        var crossed = 0;
        for (var i = 0; i < 30; i++)
        {
            var (from, to) = (reference.Draw(random), reference.Draw(random));

            var path = map.FindPath(from, to, 0.05f, 1f);

            var best = Cheapest(reference, map, links, from, to)!.Value;
            Assert.Equal(best, path.SearchCost!.Value, 0.002);
            crossed += path.Links.Count;
            foreach (var crossing in path.Links)
            {
                // The take-off and the landing are both there, in the order of travel.
                var link = links[(int)crossing.Link - 1];
                var ends = map.JoinedLinkEnds(link)!.Value;
                var (on, off) = (path.Corners[crossing.Corner], path.Corners[crossing.Corner + 1]);
                var there = Vector3.Distance(on, ends.From) + Vector3.Distance(off, ends.To);
                var back = Vector3.Distance(on, ends.To) + Vector3.Distance(off, ends.From);
                Assert.True(there < 1.5f || link.BothWays && back < 1.5f, $"{link}: {on} to {off}");
            }
            // A jump's own points lie up to a yalm off the ground's edge it was joined to; the other links' don't.
            if (path.Links.All(l => l.Kind is not (LinkKind.Jump or LinkKind.Drop))) Assert.Equal(best, path.RoutingCost, 0.05);
        }
        Assert.True(crossed > 8, $"{crossed}");
    }

    /// <summary>A wall across the floor with one gap far off, 16 yalms beside the straight line, and a link through the wall.</summary>
    private static GroundMap Walled(LinkKind kind, bool bothWays, params (float Z, uint Id)[] at)
        => Map(new ZoneScene.Builder().Floor(0, 0, 40, 40, 0).Block(new(19, 0, 0), new(21, 3, 30)).Build(), Small,
            at.Select(l => new GroundLink(new(18, 0, l.Z), new(22, 0, l.Z), kind, bothWays, l.Id)).ToArray());

    [Fact]
    public void ADearJumpIsLeftForTheShortWayRoundAndTakenForALongOne()
    {
        using var map = Walled(LinkKind.Jump, false, (6, 1));

        Assert.Empty(map.FindPath(new(15, 0, 27), new(25, 0, 27)).Links);
        Assert.Equal(1u, Assert.Single(map.FindPath(new(15, 0, 6), new(25, 0, 6)).Links).Link);
        // It leads one way only.
        Assert.Empty(map.FindPath(new(25, 0, 6), new(15, 0, 6)).Links);
    }

    [Fact]
    public void ACheapDoorIsTakenBothWaysAlsoFromTheStartsAndOntoTheGoalsOwnGround()
    {
        using var map = Walled(LinkKind.Door, true, (6, 1));

        foreach (var (from, to) in new[] { (new Vector3(17.6f, 0, 6.2f), new Vector3(22.4f, 0, 5.8f)), (new Vector3(22.4f, 0, 5.8f), new Vector3(17.6f, 0, 6.2f)) })
        {
            var path = map.FindPath(from, to);

            Assert.NotNull(path.SearchCost);
            Assert.Equal(1u, Assert.Single(path.Links).Link);
            Assert.Equal(4, path.Corners.Count);
            Assert.InRange(path.Length, 4.8f, 6f);
        }
    }

    [Fact]
    public void ARefusedLinkIsNotTaken()
    {
        using var map = Walled(LinkKind.Door, true, (6, 1), (12, 2));
        Vector3 from = new(15, 0, 6), to = new(25, 0, 6);

        uint? Taken(NavRules? rules = null) => map.FindPath(from, to, rules: rules).Links is [var only] ? only.Link : null;

        Assert.Equal(1u, Taken());
        Assert.Equal(2u, Taken(new NavRules { BadLinks = new HashSet<uint> { 1 } }));
        Assert.Null(Taken(new NavRules { Links = GroundLinkUse.WalkOver }));
        map.RejectLink(1);
        Assert.Equal(2u, Taken());
        map.RejectLink(2);
        Assert.Null(Taken());
    }

    /// <summary>Many doors through one wall onto the same ground: each landing but the best is one the walk behind the wall reaches as cheaply, and nothing is made of it.</summary>
    [Fact]
    public void ManyLinksToOnePlaceCostTheSearchHardlyMoreThanOne()
    {
        (float, uint)[] doors = Enumerable.Range(0, 24).Select(i => (2 + i * 1.1f, (uint)i + 1)).ToArray();
        using var many = Walled(LinkKind.Door, true, doors);
        using var one = Walled(LinkKind.Door, true, doors[..1]);
        Vector3 from = new(4, 0, 2), to = new(36, 0, 2);

        var (first, all) = (one.FindPath(from, to), many.FindPath(from, to));

        Assert.Equal(first.SearchCost!.Value, all.SearchCost!.Value, 0.001);
        Assert.InRange(all.Searched, 1, first.Searched + doors.Length);
    }

    // ---- answers ----

    /// <summary>The goal stands in the hollow of a block, a pocket with no way in: the ground beside the block stands in for it, for either search.</summary>
    [Fact]
    public void ToAGoalInAClosedPocketTheWayGoesToTheGroundBesideIt()
    {
        using var map = Map(new ZoneScene.Builder().Floor(0, 0, 40, 40, 0).Block(new(18, 0, 18), new(22, 3, 22)).Block(new(8, 0, 10), new(14, 3, 13)).Build(), Small);
        Vector3 from = new(3, 0, 5), to = new(20, 0, 20);
        map.WaySearch = WaySearch.Detour;
        var before = map.FindPath(from, to);
        map.WaySearch = WaySearch.Polyanya;

        var path = map.FindPath(from, to);

        Assert.Equal(PathEnd.Complete, before.End);
        Assert.NotNull(path.SearchCost);
        Assert.Equal((before.End, before.Corners[^1]), (path.End, path.Corners[^1]));
        Assert.InRange(Vector3.Distance(path.Corners[^1], to), 1, 3);
    }

    [Fact]
    public void WhereTheSearchGivesUpDetourAnswersAndItIsSaidOnce()
    {
        using var map = Map(Scattered(5, 58, 60), Small);
        Vector3 from = new(3, 0, 3), to = new(54, 0, 53);
        map.WaySearch = WaySearch.Detour;
        var before = map.FindPath(from, to);
        map.WaySearch = WaySearch.Polyanya;
        map.SearchLimit = 20;
        var reports = new List<string>();

        var path = map.FindPath(from, to, rules: new NavRules { Report = reports.Add });

        Assert.Equal(before.Corners, path.Corners);
        Assert.Null(path.SearchCost);
        Assert.Contains("gave up", Assert.Single(reports));
        map.SearchLimit = 100_000;
        Assert.NotNull(map.FindPath(from, to, rules: new NavRules { Report = reports.Add }).SearchCost);
        Assert.Single(reports);
    }

    // ---- threads, and what was asked before ----

    private static List<(Vector3 From, Vector3 To, NavRules? Rules)> Questions(GroundMap map, int seed, int count)
    {
        var reference = new WayReference(map, y => y < 1);
        var random = new Random(seed);
        var rules = new NavRules { StepCosts = NavFixTable.Read("""
            {"format":1,"builder":1,"zones":{"132":{"entries":[{"id":"rough","kind":"cost","why":"Rough ground","box":{"min":[20,-1,20],"max":[40,1,40]},"factor":3}]}}}
            """).For(132) };
        return Enumerable.Range(0, count).Select(i => (reference.Draw(random), reference.Draw(random), i % 4 == 0 ? rules : null)).ToList();
    }

    private static string Told(GroundPath path) => $"{path.End} {path.SearchCost:R} {path.Searched} {string.Join(" ", path.Corners.Select(c => $"{c.X:R},{c.Y:R},{c.Z:R}"))}";

    [Fact]
    public void EveryThreadGetsTheAnswerAFreshMapGivesWhateverWasAskedBefore()
    {
        var scene = Scattered(6, 58, 60);
        using var shared = Map(scene, Small);
        var questions = Questions(shared, 6, 40);
        // Each asked of a map that was never asked anything.
        var expected = questions.Select(q =>
        {
            using var fresh = Map(scene, Small);
            return Told(fresh.FindPath(q.From, q.To, 0.05f, 1f, q.Rules));
        }).ToList();
        Assert.Contains(expected, e => e.Length > 150);

        var wrong = new ConcurrentQueue<string>();
        var threads = Enumerable.Range(0, 8).Select(t => new Thread(() =>
        {
            var random = new Random(t);
            for (var n = 0; n < 300; n++)
            {
                var i = random.Next(questions.Count);
                var told = Told(shared.FindPath(questions[i].From, questions[i].To, 0.05f, 1f, questions[i].Rules));
                if (told != expected[i]) wrong.Enqueue($"{told}\nwhere a fresh map says\n{expected[i]}");
            }
        })).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());

        Assert.True(wrong.IsEmpty, wrong.FirstOrDefault());
    }

    [Fact]
    public void WhilstTilesChangeEveryAnswerIsThatOfTheMapBeforeOrAfter()
    {
        ZoneScene one = Scattered(7, 58, 60), other = Scattered(8, 58, 60);
        using var map = Map(one, Small);
        using var then = Map(one, Small);
        var builder = new GroundTileBuilder(Small);
        var questions = Questions(map, 7, 20);
        var before = questions.Select(q => Told(then.FindPath(q.From, q.To, 0.5f, 1f, q.Rules))).ToList();
        then.Add(builder.Build(other, new(1, 1)));
        var after = questions.Select(q => Told(then.FindPath(q.From, q.To, 0.5f, 1f, q.Rules))).ToList();
        Assert.NotEqual(before, after);
        var done = false;
        var wrong = new ConcurrentQueue<string>();
        int saw = 0;
        var threads = Enumerable.Range(0, 4).Select(t => new Thread(() =>
        {
            var random = new Random(t);
            while (!Volatile.Read(ref done))
            {
                var i = random.Next(questions.Count);
                var told = Told(map.FindPath(questions[i].From, questions[i].To, 0.5f, 1f, questions[i].Rules));
                if (told != before[i] && told != after[i]) wrong.Enqueue(told);
                else if (told != before[i]) Interlocked.Increment(ref saw);
            }
        })).ToList();
        threads.ForEach(t => t.Start());

        for (var n = 0; n < 100; n++)
        {
            // Replacing takes the old tile out and puts the new one in under one lock: nobody sees the hole.
            map.Add(builder.Build(n % 2 == 0 ? other : one, new(1, 1)));
            Thread.Sleep(1);
        }
        Volatile.Write(ref done, true);
        threads.ForEach(t => t.Join());

        Assert.True(wrong.IsEmpty, wrong.FirstOrDefault());
        Assert.True(saw > 0);
    }
}
