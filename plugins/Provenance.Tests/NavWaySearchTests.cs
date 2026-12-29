using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

/// <summary>Which search a ground map answers with, and that today's answers stay what they are (specification A9).</summary>
public class NavWaySearchTests
{
    private static readonly GroundSettings Small = GroundSettings.Game with { TileCells = 80 };

    /// <summary>Boxes, a pond, a floor out of reach and a drop: every kind of answer a search can give.</summary>
    private static ZoneScene Yard() => new ZoneScene.Builder()
        .Floor(0, 0, 60, 44, 0).Floor(0, 44, 20, 60, 0).Floor(32, 44, 60, 60, 0).Floor(20, 56, 32, 60, 0)
        .Floor(20, 44, 32, 56, -0.2f, Surfaces.Water).Floor(20, 44, 32, 56, -4)
        .Block(new(12, 0, 8), new(20, 3, 11)).Block(new(28, 0, 14), new(31, 3, 34)).Block(new(8, 0, 30), new(22, 3, 33))
        .Block(new(38, 0, 40), new(52, 3, 42)).Block(new(44, 0, 10), new(46, 3, 28))
        .Floor(70, 0, 90, 30, 0)
        .Build();

    private static GroundMap Build(ZoneScene scene)
    {
        var map = new GroundMap(Small) { WaySearch = WaySearch.Detour };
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
    public void AMapAsksWithTheVersionsSearchUnlessToldOtherwise()
    {
        using var map = new GroundMap(Small);

        Assert.Equal(WaySearches.Default, map.WaySearch);
    }

    /// <summary>
    /// A settings file that says nothing follows the version: what a version searches with can be turned for everybody by the next one, but for
    /// those who chose by hand. A number that is no search says nothing either.
    /// </summary>
    [Fact]
    public void WithNothingChosenTheVersionsOwnSearchIsUsed()
    {
        Assert.Equal(WaySearches.Default, WaySearches.For(null));
        Assert.Equal(WaySearches.Default, WaySearches.For((WaySearch)77));
        Assert.All(Enum.GetValues<WaySearch>(), chosen => Assert.Equal(chosen, WaySearches.For(chosen)));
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
        Assert.Contains(PathEnd.StartOffMesh, ends);
        Assert.Contains(PathEnd.Unreachable, ends);
        Assert.Contains(asked, q => today.FindPath(q.From, q.To).Links.Count > 0);
    }

    /// <summary>
    /// The numbers are those of Provenance 0.60.0, before there was another search: the two maps above run the same code, and a slip in what both
    /// searches share would show in neither.
    /// </summary>
    [Theory]
    [InlineData("plain", 102, 3762.16, 386, 0)]
    [InlineData("learned", 102, 4849.13, 586, 2)]
    [InlineData("costs", 91, 3714.32, 383, 0)]
    [InlineData("second", 102, 4393.28, 518, 0)]
    public void DetoursAnswersAreThoseOfBeforeUnderEveryRule(string what, int complete, double cost, int corners, int stuck)
    {
        using var map = Build(Yard());
        var (found, price, turns, crossed) = (0, 0.0, 0, 0);

        foreach (var (from, to) in Questions())
        {
            var first = map.FindPath(from, to);
            if (what != "plain" && first is { IsComplete: true, Corners.Count: > 1 }) first = map.FindPath(from, to, rules: Rules(what, first));
            if (!first.IsComplete) continue;
            found++;
            price += first.RoutingCost;
            turns += first.Corners.Count;
            if (first.CrossesRepeatedSpot) crossed++;
        }

        Assert.Equal((complete, corners, stuck), (found, turns, crossed));
        Assert.Equal(cost, price, 0.05);
    }

    private static NavRules Rules(string what, GroundPath first)
    {
        if (what == "second") return new NavRules { Avoid = new AvoidLine(first.Corners) };
        if (what == "costs")
            return new NavRules
            {
                Links = GroundLinkUse.WalkOver,
                StepCosts = NavFixTable.Read("""
                    {"format":1,"builder":1,"zones":{"132":{"entries":[{"id":"rough","kind":"cost","why":"Rough ground","box":{"min":[20,-1,20],"max":[40,1,40]},"factor":3}]}}}
                    """).For(132),
            };
        // Stuck three times in the middle of the way's first stretch: gone round over other ground or with a bend.
        var store = new LearnedStuck();
        var (a, b) = (first.Corners[0], first.Corners[1]);
        for (var n = 1; n <= 3; n++) store.Fail(132, Vector3.Lerp(a, b, 0.5f), MathF.Atan2(b.X - a.X, b.Z - a.Z), StuckCause.BlockedWhereOpen, n);
        return new NavRules { Learned = new StuckRouteCosts(store.For(132, 4), 4) };
    }
}
