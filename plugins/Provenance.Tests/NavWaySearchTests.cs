using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Ground;
using Xunit;

namespace Provenance.Tests;

/// <summary>Which search a ground map answers with, and that today's answers stay what they are (specification A9).</summary>
public class NavWaySearchTests
{
    private static readonly GroundSettings Small = GroundSettings.Game with { TileCells = 80 };

    /// <summary>Boxes, a pond, a floor out of reach and a drop: every kind of answer a search can give.</summary>
    private static ZoneScene Yard() => new ZoneScene.Builder()
        .Floor(0, 0, 60, 60, 0)
        .Block(new(12, 0, 8), new(20, 3, 11)).Block(new(28, 0, 14), new(31, 3, 34)).Block(new(8, 0, 30), new(22, 3, 33))
        .Block(new(38, 0, 40), new(52, 3, 42)).Block(new(44, 0, 10), new(46, 3, 28))
        .Floor(70, 0, 90, 30, 0)
        .Build();

    private static GroundMap Build(ZoneScene scene)
    {
        var map = new GroundMap(Small);
        var builder = new GroundTileBuilder(Small);
        var drop = new GroundLink(new(59, 0, 12), new(71, 0, 12), LinkKind.Drop, BothWays: false, 5);
        foreach (var tile in GroundTileBuilder.TilesToBuild(scene, Small))
            if (tile != new TileCoord(1, 3)) map.Add(builder.Build(scene, tile, [drop]));
        return map;
    }

    private static List<(Vector3 From, Vector3 To)> Questions()
    {
        var random = new Random(5);
        Vector3 Draw() => new(random.NextSingle() * 92, 0, random.NextSingle() * 60);
        return Enumerable.Range(0, 200).Select(_ => (Draw(), Draw())).ToList();
    }

    private static string Bits(GroundPath p) => string.Join(" ",
        p.End, p.Polygons, p.Searched, BitConverter.SingleToInt32Bits(p.Length), BitConverter.SingleToInt32Bits(p.RoutingCost), p.CrossesRepeatedSpot,
        string.Join(",", p.Corners.SelectMany(c => new[] { c.X, c.Y, c.Z }).Select(BitConverter.SingleToInt32Bits)),
        string.Join(",", p.Needed), string.Join(",", p.Links));

    [Fact]
    public void AMapAsksDetourUnlessToldOtherwise()
    {
        using var map = new GroundMap(Small);

        Assert.Equal(WaySearch.Detour, map.WaySearch);
    }

    [Fact]
    public void BackOnDetourEveryAnswerIsTodaysToTheBit()
    {
        using var today = Build(Yard());
        using var map = Build(Yard());

        var asked = Questions();
        map.WaySearch = WaySearch.Polyanya;
        foreach (var (from, to) in asked) map.FindPath(from, to);
        map.WaySearch = WaySearch.Detour;

        Assert.All(asked, q => Assert.Equal(Bits(today.FindPath(q.From, q.To)), Bits(map.FindPath(q.From, q.To))));
        // The questions reach every kind of answer, so the comparison means something.
        var ends = asked.Select(q => today.FindPath(q.From, q.To).End).Distinct();
        Assert.Contains(PathEnd.Complete, ends);
        Assert.Contains(PathEnd.NeedsTiles, ends);
        Assert.Contains(PathEnd.GoalOffMesh, ends);
        Assert.Contains(asked, q => today.FindPath(q.From, q.To).Links.Count > 0);
    }
}
