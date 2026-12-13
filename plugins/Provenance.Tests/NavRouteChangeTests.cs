using System.Numerics;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

public class NavRouteChangeTests
{
    [Fact]
    public void RebuildingDuringAPlanCannotCancelItsOnlyOutstandingRequest()
    {
        var driver = new TripDriver();
        var start = Vector3.Zero;
        var goal = new Vector3(100, 0, 0);
        driver.Go(new TripRequest(start, goal, 1, false, false, false, false, false), 7, 0);
        var trip = driver.Trip!;
        Assert.False(trip.MapChanged(1));
        driver.Planned(new TripPlan([new TripLeg(LegKind.Walk, [start, goal])], false, "", null), 2);
        Assert.True(trip.MapChanged(3));
        var order = driver.Tick(new NavWorld(new TripSense(3, start, 0, false, false, false, false), 7));
        Assert.NotNull(order.Plan);
        Assert.False(trip.MapChanged(4));
    }

    [Fact]
    public void AReplyThatPredatesTheMapChangeCannotLeaveAPhantomRequest()
    {
        var start = Vector3.Zero;
        var goal = 10 * Vector3.UnitZ;
        var trip = new Trip(new TripRequest(start, goal, 1, false, false, false, false, false), 1, null);
        var plan = new TripPlan([new TripLeg(LegKind.Walk, [start, goal])], false, "", null);
        trip.Planned(plan, 0);
        Assert.True(trip.MapChanged(1));
        trip.QueueQuery();
        trip.ReleaseQuery(1.1);
        trip.Planned(plan, 1.2);
        Assert.False(trip.QueryPending);
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        Assert.True(trip.Tick(new TripSense { Time = 1.3, Position = start }).Replan);
        Assert.False(trip.Tick(new TripSense { Time = 1.4, Position = start }).Replan);
    }

    [Fact]
    public void AChangedTileHalfwayAlongTheRemainingWalkReplansFromTheCurrentPosition()
    {
        var from = new Vector3(5, 0, 5);
        var here = new Vector3(40, 0, 5);
        var goal = new Vector3(136, 0, 5);
        var driver = new TripDriver();
        driver.Go(new TripRequest(from, goal, 1, false, false, false, false, false), 7, 0);
        driver.Planned(new TripPlan([new TripLeg(LegKind.Walk, [from, goal])], false, "", null), 0);
        var trip = driver.Trip!;
        Assert.False(trip.UsesChangedTile([new(0, 0), new(1, 1)], GroundSettings.Game, here));
        Assert.True(trip.UsesChangedTile([new(2, 0)], GroundSettings.Game, here));
        trip.MapChanged(2);
        var order = driver.Tick(new NavWorld(new TripSense(2, here, 0, false, false, false, false), 7));
        Assert.False(order.Move);
        Assert.Equal(here, order.Plan?.From);
    }

    [Fact]
    public void ATileChangeIsVisibleThroughRemovalAndReplacementButInitialTilesDoNotInvalidateTrips()
    {
        var settings = GroundSettings.Game;
        var tile = new TileCoord(0, 0);
        using var map = new GroundMap(settings);
        var builder = new GroundTileBuilder(settings);
        var scene = new ZoneScene.Builder().Floor(0, 0, 32, 32, 0).Build();
        map.Add(builder.Build(scene, tile));
        long since = 0;
        Assert.Empty(map.ChangesSince(ref since));
        map.Remove(tile);
        map.Add(builder.Build(scene, tile));
        Assert.Equal([tile], map.ChangesSince(ref since));
        Assert.Empty(map.ChangesSince(ref since));
    }

    [Fact]
    public void Ordinary_retargets_do_not_spend_the_map_change_budget()
    {
        var here = Vector3.Zero;
        var goal = Vector3.UnitZ * 40;
        var trip = new Trip(new(here, goal, 1, false, false, false, false, false), 7, null);
        var plan = new TripPlan([new TripLeg(LegKind.Walk, [here, goal])], false, "", null);
        trip.Planned(plan, 0);
        for (var t = 1; t <= 6; t++)
        {
            Assert.True(trip.Retarget(goal + Vector3.UnitX * t, 1));
            trip.Planned(plan, t);
        }
        trip.MapChanged(7);
        Assert.Equal(TripPhase.Replanning, trip.Phase);
    }
}
