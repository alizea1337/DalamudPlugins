using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using DotRecast.Core.Numerics;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

public class StuckRouteTests
{
    protected virtual WaySearch Search => WaySearches.Default;

    private static StuckRouteCosts Evidence(Vector3 position, float heading, int failures)
    {
        var store = new LearnedStuck();
        for (var i = 1; i <= failures; i++)
            store.Fail(132, position, heading, StuckCause.BlockedWhereOpen, i);
        return new StuckRouteCosts(store.For(132, failures), failures);
    }

    [Fact]
    public void FailureCostsTheStepThatCrossesItInTheSameDirectionAndAtItsHeight()
    {
        var a = new Vector3(1, 0, 6);
        var b = new Vector3(27, 0, 6);
        var costs = Evidence(new(18, 0, 6), MathF.PI / 2, 2);
        Assert.Equal(30, costs.Extra(a, b));
        Assert.Equal(0, costs.Extra(b, a));
        Assert.Equal(0, costs.Extra(a + 5 * Vector3.UnitY, b + 5 * Vector3.UnitY));
        Assert.Equal(0, costs.Extra(a, a + Vector3.UnitX));
        Assert.Equal(150, Evidence(new(18, 0, 6), MathF.PI / 2, 34).Extra(a, b));
    }

    private GroundMap Build(ZoneScene scene, params GroundLink[] links)
    {
        var settings = GroundSettings.Game with { TileCells = 100, MaxEdgeLength = 0 };
        var map = new GroundMap(settings) { WaySearch = Search };
        var builder = new GroundTileBuilder(settings);
        foreach (var tile in GroundTileBuilder.TilesToBuild(scene, settings)) map.Add(builder.Build(scene, tile, links));
        return map;
    }

    [Theory]
    [InlineData(LinkKind.WalkOver, 45)]
    [InlineData(LinkKind.Jump, 0)]
    public void AFailureOnFootCountsWhilstWalkingAcrossALink(LinkKind kind, int expected)
    {
        var crossing = new GroundLink(new(7, 0, 8), new(18, 0, 8), kind, true, 17);
        using var map = Build(new ZoneScene.Builder().Floor(0, 0, 8, 16, 0).Floor(17, 0, 27, 16, 0).Build(), crossing);
        var reports = new List<string>();
        var costs = Evidence(new(13, 0, 8), MathF.PI / 2, 3);
        var rules = new NavRules { Learned = costs, Report = reports.Add };
        var path = map.FindPath(new(4, 0, 8), new(23, 0, 8), rules: rules);
        Assert.True(path.IsComplete);
        Assert.Equal(17u, Assert.Single(path.Links).Link);
        var step = map.Steps().First(s => GroundTileBuilder.KindOfArea(s.Poly.GetArea()) == kind);
        var filter = new NavFilter(map.Settings, rules: rules);
        float Cost(RcVec3f a, RcVec3f b) =>
            filter.GetCost(a, b, 0, step.Tile, step.Poly, step.Ref, step.Tile, step.Poly, step.NextRef, step.NextTile, step.NextPoly);
        var a = new RcVec3f(7, 0, 8);
        var b = new RcVec3f(18, 0, 8);
        Assert.Equal(expected, Cost(a, b) - Cost(b, a));
        Assert.Equal(kind == LinkKind.WalkOver ? 1 : 0, reports.Count);
    }

    [Fact]
    public void AFailureOnALinkMatchesItsIdAndDirectionOnTheNextTrip()
    {
        var learned = new LearnedStuck();
        for (uint id = 1; id <= 6; id++)
            learned.Fail(132, new(200 * id, 0, 10), MathF.PI / 2, StuckCause.BlockedWhereOpen, id, link: id);
        var costs = new StuckRouteCosts(learned.For(132, 6), 6);
        var a = new Vector3(0, 0, 1);
        var b = new Vector3(3, 0, 1);
        Assert.Equal(15f, costs.Extra(a, b, 1, walked: false));
        Assert.Equal(15f, costs.Extra(a, b, 1, walked: true));
        Assert.Equal(0f, costs.Extra(b, a, 1, walked: true));
        Assert.Equal(0f, costs.Extra(a, b));
        Assert.Equal(0f, costs.Extra(a, b, 7, walked: false));
    }

    [Fact]
    public void ARepeatedFootFailureOnAWalkOverTakesTheLongerWalkInThatDirection()
    {
        var ramp = new GroundLink(new(2, 0, 3), new(18, 0, 3), LinkKind.WalkOver, true, 27);
        var road = new ZoneScene.Builder().Floor(0, 0, 4, 80, 0).Floor(16, 0, 20, 80, 0).Floor(4, 76, 16, 80, 0).Build();
        using var map = Build(road, ramp);
        var start = new Vector3(2, 0, 5);
        var goal = new Vector3(18, 0, 5);
        var reports = new List<string>();
        var rules = new NavRules { Learned = Evidence(new(10, 0, 3), MathF.PI / 2, 3), Report = reports.Add };
        Assert.Single(map.FindPath(start, goal).Links);
        var detour = map.FindPath(start, goal, rules: rules);
        Assert.True(detour.IsComplete);
        Assert.Empty(detour.Links);
        Assert.Contains(detour.Corners, point => point.Z >= 76);
        Assert.Equal(27u, Assert.Single(map.FindPath(goal, start, rules: rules).Links).Link);
        Assert.Empty(reports);
    }

    [Fact]
    public void AShippedCostAndALearnedFailureBothContributeToTheSameSearchStep()
    {
        const string table = """
            {"format":1,"builder":1,"zones":{"132":{"entries":[
            {"id":"rough","kind":"cost","why":"Rough ground","box":{"min":[4,-1,4],"max":[6,1,8]},"factor":4}
            ]}}}
            """;
        using var map = Build(new ZoneScene.Builder().Floor(0, 0, 45, 15, 0).Build());
        var s = map.Steps().First();
        var rules = new NavRules { StepCosts = NavFixTable.Read(table).For(132), Learned = Evidence(new(5, 0, 6), MathF.PI / 2, 2) };
        var filter = new NavFilter(map.Settings, rules: rules);
        var a = new RcVec3f(0, 0, 6);
        var b = new RcVec3f(10, 0, 6);
        float Cost(RcVec3f from, RcVec3f to) =>
            filter.GetCost(from, to, 0, s.Tile, s.Poly, s.Ref, s.Tile, s.Poly, s.NextRef, s.NextTile, s.NextPoly);
        Assert.Equal(46, Cost(a, b));
        Assert.Equal(16, Cost(b, a));
    }

    [Fact]
    public void ThreeFailuresTakeALongerReachableDetourOnlyInTheFailedDirection()
    {
        var scene = new ZoneScene.Builder().Floor(0, 4, 58, 8, 0).Floor(0, 8, 4, 76, 0)
            .Floor(54, 8, 58, 76, 0).Floor(4, 72, 54, 76, 0).Build();
        using var map = Build(scene);
        var from = new Vector3(2, 0, 6);
        var to = new Vector3(56, 0, 6);
        var costs = Evidence(new(28, 0, 6), MathF.PI / 2, 3);
        var soft = map.FindPath(from, to, rules: new NavRules { StepCosts = costs });
        Assert.All(soft.Corners, c => Assert.InRange(c.Z, 4, 8));

        var messages = new List<string>();
        var rules = new NavRules { Learned = costs, Report = messages.Add };
        var detour = map.FindPath(from, to, rules: rules);
        Assert.True(detour.IsComplete);
        Assert.Contains(detour.Corners, c => c.Z >= 72);
        Assert.All(map.FindPath(to, from, rules: rules).Corners, c => Assert.InRange(c.Z, 4, 8));
        Assert.Empty(messages);
    }

    [Fact]
    public void ARepeatedSpotInAnOpenSinglePolygonCanBeWalkedRoundInsideIt()
    {
        using var map = Build(new ZoneScene.Builder().Floor(0, 0, 19, 16, 0).Build());
        var from = new Vector3(3, 0, 8);
        var to = new Vector3(17, 0, 8);
        var costs = Evidence(new(10, 0, 8), MathF.PI / 2, 3);
        Assert.Equal(1, map.FindPath(from, to).Polygons);
        var messages = new List<string>();
        var detour = map.FindPath(from, to, rules: new NavRules { Learned = costs, Report = messages.Add });
        Assert.True(detour.IsComplete);
        Assert.True(detour.Length > 14);
        Assert.Empty(messages);
        for (var i = 1; i < detour.Corners.Count; i++)
        {
            Assert.True(map.Walkable(detour.Corners[i - 1], detour.Corners[i]));
            Assert.Equal(0, costs.Extra(detour.Corners[i - 1], detour.Corners[i]));
        }
    }

    [Fact]
    public void ARepeatedSpotOnAWideRoadAcrossTilesAllowsAShortLateralWalk()
    {
        using var map = Build(new ZoneScene.Builder().Floor(0, 0, 90, 16, 0).Build());
        var from = new Vector3(4, 0, 8);
        var to = new Vector3(86, 0, 8);
        var costs = Evidence(new(40, 0, 8), MathF.PI / 2, 3);
        var plain = map.FindPath(from, to);
        Assert.True(plain.Polygons > 1);
        var reports = new List<string>();
        var detour = map.FindPath(from, to, rules: new NavRules { Learned = costs, Report = reports.Add });
        Assert.True(detour.IsComplete);
        Assert.Equal(plain.Polygons, detour.Polygons);
        Assert.InRange(detour.Length, plain.Length + 0.01f, plain.Length + 4);
        Assert.Empty(reports);
        for (var i = 1; i < detour.Corners.Count; i++)
        {
            Assert.True(map.Walkable(detour.Corners[i - 1], detour.Corners[i]));
            Assert.Equal(0, costs.Extra(detour.Corners[i - 1], detour.Corners[i]));
        }
    }

    [Fact]
    public void AReachablePartialWalkWithinArrivalRangeAlsoAvoidsRepeatedFailures()
    {
        using var map = Build(new ZoneScene.Builder().Floor(1, 2, 88, 16, 0).Floor(93, 2, 101, 16, 0).Build());
        var from = new Vector3(4, 0, 8);
        var goal = new Vector3(94, 0, 8);
        var plain = map.FindPath(from, goal);
        Assert.Equal(PathEnd.Unreachable, plain.End);
        Assert.True(TripPlanner.WalkGetsThere(plain, goal, 10));
        var costs = Evidence(new(40, 0, 8), MathF.PI / 2, 3);
        var detour = map.FindPath(from, goal, rules: new NavRules { Learned = costs });
        Assert.Equal(plain.End, detour.End);
        Assert.Equal(plain.Needed, detour.Needed);
        Assert.Equal(plain.Corners[^1], detour.Corners[^1]);
        Assert.True(TripPlanner.WalkGetsThere(detour, goal, 10));
        Assert.Empty(costs.Crossings(detour));
    }

    [Fact]
    public void TheSoftPathIsKeptWhenTheOppositeFloorAndTheOnlyCorridorOfferNoWayRound()
    {
        var scene = new ZoneScene.Builder().Floor(0, 4, 19, 8, 0).Floor(0, 4, 19, 8, 7).Build();
        using var map = Build(scene);
        var from = new Vector3(3, 0, 6);
        var to = new Vector3(17, 0, 6);
        var messages = new List<string>();
        var rules = new NavRules { Learned = Evidence(new(10, 0, 6), MathF.PI / 2, 3), Report = messages.Add };
        var normal = map.FindPath(from, to);
        var path = map.FindPath(from, to, rules: rules);
        Assert.Equal(1, normal.Polygons);
        Assert.Equal(PathEnd.Complete, path.End);
        Assert.Equal(normal.Corners, path.Corners);
        var message = Assert.Single(messages);
        Assert.Contains("10, 0, 6", message);
        Assert.Contains("BlockedWhereOpen", message);

        messages.Clear();
        Assert.True(map.FindPath(to, from, rules: rules).IsComplete);
        Assert.True(map.FindPath(from + 7 * Vector3.UnitY, to + 7 * Vector3.UnitY, rules: rules).IsComplete);
        Assert.Empty(messages);
    }
}

/// <summary>The same with Detour's search, which answers where the any-angle one has no way.</summary>
public class StuckRouteByDetourTests : StuckRouteTests
{
    protected override WaySearch Search => WaySearch.Detour;
}
