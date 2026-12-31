using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Diadem.Logic;
using Xunit;

namespace Provenance.Tests;

public sealed class SkysteelRouteTests
{
    private static DiademNode[] Points(uint item, uint job, uint group, uint first) =>
        Enumerable.Range(0, 3).Select(i => new DiademNode(first + (uint)i, group, job, 0,
            [new(item, 80)], [new Vector3(i + 10, 0, 0)], Territory: 901)).ToArray();

    [Theory]
    [InlineData(31769, 30302, 16, 803, 33843)]
    [InlineData(31767, 30301, 17, 806, 33852)]
    public void Only_the_matching_relic_order_can_visit_the_three_points(uint item, uint tool, uint job, uint group, uint first)
    {
        var candidates = Points(item, job, group, first);
        var request = new DiademRequest(item, 583, MainHand: tool);
        var route = SkysteelRoute.For(request, candidates, i => i.ToString());
        Assert.NotNull(route);
        Assert.Equal(job, route.Target.Job);
        Assert.Equal(item, route.Target.ItemId);
        Assert.Equal(80, route.Target.Level);
        Assert.Null(SkysteelRoute.For(null, candidates, _ => ""));
        Assert.Null(SkysteelRoute.For(request with { MainHand = 0 }, candidates, _ => ""));
        Assert.Null(SkysteelRoute.For(request with { MainHand = tool + 1 }, candidates, _ => ""));
        Assert.Null(SkysteelRoute.For(request with { Inspected = true }, candidates, _ => ""));
        Assert.Null(SkysteelRoute.For(request with { Stay = true }, candidates, _ => ""));
        Assert.True(route.CanGather(939, job, job, wearingTool: true));
        Assert.False(route.CanGather(901, job, job, true));
        Assert.False(route.CanGather(939, job + 1, job, true));
        Assert.False(route.CanGather(939, job, job + 1, true));
        Assert.False(route.CanGather(939, job, 0, true));
        Assert.False(route.CanGather(939, job, job, false));

        var blocked = new HashSet<uint> { item };
        var live = new Dictionary<uint, Vector3> { [first + 1] = new(0, 2, 0) };
        Assert.Null(new DiademNodes(blocked).Choose(candidates, route.Target, 100, 0, default, live));
        var rotation = new DiademNodes(blocked, route);
        var pick = rotation.Choose([], route.Target, 100, 0, default, live);
        Assert.NotNull(pick);
        Assert.Equal(first + 1, pick.Node.Point);
        Assert.Equal(live[first + 1], pick.Position);
        Assert.Equal(item, pick.Item);
        rotation.Harvested(pick.Node.Point);
        Assert.Equal(first, rotation.Choose([], route.Target, 100, 0, default, live)?.Node.Point);
        rotation.Harvested(first);
        Assert.Equal(first + 2, rotation.Choose([], route.Target, 100, 0, default, live)?.Node.Point);
        Assert.Null(rotation.Choose(candidates, route.Target with { ItemId = 1 }, 100, 0, default, live));
        Assert.Null(rotation.Choose([], route.Target, 79, 0, default, live));
    }

    [Fact]
    public void An_unverified_point_set_cannot_enable_the_special_route()
    {
        var request = new DiademRequest(31769, 750, MainHand: 30302);
        var points = Points(31769, 16, 803, 33843);
        var point = points[0];
        foreach (var bad in new[]
        {
            point with { Point = 33844 }, point with { Base = 806 }, point with { Job = 17 },
            point with { Territory = 929 }, point with { Positions = [] }, point with { Slots = [new(31767, 80)] },
        })
            Assert.Null(SkysteelRoute.For(request, [bad, points[1], points[2]], _ => ""));
        Assert.Null(SkysteelRoute.For(request, points[..2], _ => ""));
    }
}
