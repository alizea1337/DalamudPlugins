using System.Numerics;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Ground;
using Xunit;

namespace Provenance.Tests;

public class NavGroundTraversalTests
{
    [Fact]
    public void AOneWayDropDoesNotTurnTheTakeoffPlatformIntoTheSameFloorAsTheStreet()
    {
        var settings = GroundSettings.Game with { TileCells = 80, Jumps = new() { JumpAcross = 0, MaxDrop = 0 } };
        var scene = new ZoneScene.Builder().Floor(0, 0, 6, 10, 3).Floor(8, 0, 40, 20, 0).Build();
        var link = new GroundLink(new(5, 3, 5), new(9, 0, 5), LinkKind.Drop, false, 45);
        var builder = new GroundTileBuilder(settings);
        using var floor = new GroundMap(settings);
        using var trip = new GroundMap(settings);
        foreach (var tile in GroundTileBuilder.TilesToBuild(scene, settings))
        {
            floor.Add(builder.Build(scene, tile));
            trip.Add(builder.Build(scene, tile, [link]));
        }
        Assert.True(trip.FindPath(new(3, 3, 5), new(24, 0, 5)).IsComplete);
        Assert.Equal(floor.Reachable(new(3, 3, 5)), trip.Reachable(new(3, 3, 5)));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void APathKeepsTheMeasuredEndpointsInTravelOrderEvenWhenItStartsAtTheJump(bool reverse, bool atJump)
    {
        var settings = GroundSettings.Game with { TileCells = 80 };
        var scene = new ZoneScene.Builder().Floor(0, 0, 10, 10, 0).Floor(17, 0, 28, 10, 0).Build();
        // Both points are above Recast's floor. Steering needs the measured triggers even after Detour snaps its vertices.
        var link = new GroundLink(new(8.5f, 0.26f, 5), new(18.2f, 0.32f, 5), LinkKind.Jump, true, 0x41000023u);
        using var map = new GroundMap(settings);
        var builder = new GroundTileBuilder(settings);
        foreach (var tile in GroundTileBuilder.TilesToBuild(scene, settings)) map.Add(builder.Build(scene, tile, [link]));
        var (from, to) = reverse ? (link.To, link.From) : (link.From, link.To);
        var dir = reverse ? -Vector3.UnitX : Vector3.UnitX;
        var path = map.FindPath(atJump ? from : from - dir * 3, atJump ? to : to + dir * 3);

        Assert.Equal(PathEnd.Complete, path.End);
        var crossing = Assert.Single(path.Links);
        Assert.Equal(link.Id, crossing.Link);
        Assert.Equal(from, path.Corners[crossing.Corner]);
        Assert.Equal(to, path.Corners[crossing.Corner + 1]);
        Assert.Equal(path.Length + 15, path.RoutingCost, 3);
    }
}
