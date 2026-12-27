using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Ground;
using Xunit;
using Xunit.Abstractions;

namespace Provenance.Tests;

/// <summary>The any-angle search over the ground map's polygons, asked through the map (<see cref="WaySearch.Polyanya"/>).</summary>
public class NavPolyanyaTests(ITestOutputHelper output)
{
    /// <summary>Tiles of 16 yalms, no jumps looked for.</summary>
    private static readonly GroundSettings Small = GroundSettings.Game with { TileCells = 80, Jumps = new() { JumpAcross = 0, MaxDrop = 0 } };

    private static GroundMap Map(ZoneScene scene, GroundSettings settings, params GroundLink[] links)
    {
        var map = new GroundMap(settings) { WaySearch = WaySearch.Polyanya };
        var builder = new GroundTileBuilder(settings);
        foreach (var tile in GroundTileBuilder.TilesToBuild(scene, settings)) map.Add(builder.Build(scene, tile, links));
        return map;
    }

    /// <summary>A floor with posts and boxes at any angle.</summary>
    private static ZoneScene Scattered(int seed, float size, int things)
    {
        var random = new Random(seed);
        float Between(float a, float b) => a + (b - a) * random.NextSingle();
        var builder = new ZoneScene.Builder().Floor(0, 0, size, size, 0);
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
}
