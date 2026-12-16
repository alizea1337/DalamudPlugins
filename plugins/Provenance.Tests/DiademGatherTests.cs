using System.Collections.Generic;
using System.Numerics;
using Provenance.Modules.Diadem.Logic;
using Xunit;

namespace Provenance.Tests;

public class DiademGatherTests
{
    private static readonly DiademTarget Ore = new(7, "Ore", 16, 10, 0, 0);
    private static DiademNode Node(uint point, uint item, float x, uint job = 16, uint weather = 0, int level = 10)
        => new(point, 786, job, weather, [new DiademSlot(item, level)], [new Vector3(x, 0, 0)]);

    [Fact]
    public void LiveNodesSetThePhaseForSixChainsButOnlyOnTheirOwnPath()
    {
        var route = new DiademNodes(new HashSet<uint>());
        var nodes = new[] { Node(33644, 99, 2), Node(33645, 7, 3), Node(33652, 7, 80), Node(33692, 7, 200) };
        var live = new Dictionary<uint, Vector3> { [33644] = new(2, 0, 0) };
        var choice = route.Choose(nodes, Ore, 10, 0, Vector3.Zero, live);
        Assert.Equal(33652u, choice?.Node.Point);
        Assert.Equal(7u, choice?.Item);
        route.Harvested(33644);
        Assert.Equal(33645u, route.Choose(nodes, Ore, 10, 0, Vector3.Zero, [])?.Node.Point);
    }

    [Fact]
    public void TakesAnAvailableLowerLevelMaterialToAdvanceTheChain()
    {
        var route = new DiademNodes(new HashSet<uint>());
        var node = new DiademNode(33644, 786, 16, 0, [new(99, 80), new(14, 10)], [Vector3.Zero]);
        var nodes = new[] { node, Node(33645, 7, 5), Node(33740, 7, 1, job: 17) };
        var pick = route.Choose(nodes, Ore, 10, 0, Vector3.Zero, new() { [33644] = new(2, 1, 0) });
        Assert.Equal(14u, pick?.Item);
        Assert.Equal(new Vector3(2, 1, 0), pick?.Position);
    }

    [Theory]
    [InlineData(798, 133)]
    [InlineData(799, 135)]
    [InlineData(800, 136)]
    [InlineData(801, 134)]
    public void OnlyTheMatchingUmbralWeatherCanExposeACloudedMaterial(uint group, uint weather)
    {
        Assert.Equal(weather, DiademNodes.CloudedWeather(group));
        var target = Ore with { Weather = weather, Level = 80 };
        var nodes = new[] { Node(33836, 7, 1, weather: weather), Node(33644, 7, 2) };
        var route = new DiademNodes(new HashSet<uint>());
        Assert.Null(route.Choose(nodes, target, 80, 2, Vector3.Zero, []));
        Assert.Equal(33836u, route.Choose(nodes, target, 80, weather, Vector3.Zero, [])?.Node.Point);
        Assert.Null(route.Choose(nodes, target, 70, weather, Vector3.Zero, []));
    }

    [Fact]
    public void AFailedLocationIsSkippedUntilANewNodeIsGathered()
    {
        var route = new DiademNodes(new HashSet<uint>());
        var nodes = new[] { Node(33644, 7, 1), Node(33652, 7, 2) };
        route.Missed(33644);
        Assert.Equal(33652u, route.Choose(nodes, Ore, 10, 0, Vector3.Zero, [])?.Node.Point);
        route.Missed(33652);
        Assert.Null(route.Choose(nodes, Ore, 10, 0, Vector3.Zero, []));
    }
}
