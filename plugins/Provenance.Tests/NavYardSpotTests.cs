using System;
using System.Numerics;
using System.Threading.Tasks;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Nav.Maps;
using Xunit;

namespace Provenance.Tests;

public class NavYardSpotTests
{
    private static Task<NavAnswer<bool>> Reachable(Vector3 _) => Task.FromResult(new NavAnswer<bool>(NavStatus.Ready, true));

    [Fact]
    public void An_arrival_check_uses_the_earliest_deadline_across_map_loads_and_search_retries()
    {
        var now = DateTime.UnixEpoch;
        var limit = YardSpot.CheckDeadline(now, null, null);
        Assert.Equal(now.AddSeconds(10), limit);
        Assert.Equal(limit, YardSpot.CheckDeadline(now.AddSeconds(6), limit, now.AddSeconds(16)));
        var sooner = YardSpot.CheckDeadline(now, limit, now.AddSeconds(8));
        Assert.Equal(now.AddSeconds(8), sooner);
        Assert.Equal(sooner, YardSpot.CheckDeadline(now.AddSeconds(2), sooner, null));
    }

    [Fact]
    public void A_walk_failure_keeps_its_reason_unless_only_the_floor_was_missed()
    {
        var failed = YardSpot.WalkFailure(true, "Route interrupted");
        Assert.False(failed.MissedFloor);
        Assert.Equal("Route interrupted", failed.Reason);
        Assert.False(YardSpot.WalkFailure(false, null).MissedFloor);
        var missed = YardSpot.WalkFailure(true, null);
        Assert.True(missed.MissedFloor);
        Assert.Contains("saved spot", missed.Reason);
    }

    [Fact]
    public async Task AFreeSavedSpotUsesTheJoinedFloorAtItsOwnHeight()
    {
        var saved = new Vector3(8, 2, 4);
        var floor = new Vector3(8.2f, 2.1f, 4);
        var result = await YardSpot.Find(saved, 3, _ => new(NavStatus.Ready, floor), Reachable);
        Assert.Equal(floor, result.Value);
    }

    [Fact]
    public async Task APlanterAboveTheSavedFloorUsesTheNearestFreeRingEvenAtAFractionalRadius()
    {
        var saved = new Vector3(0, 5, 0);
        var pick = await YardSpot.Find(saved, 1.25f, at =>
        {
            if (at == saved) return new(NavStatus.Ready, saved + Vector3.UnitY);
            if (at.X > 1.24f && MathF.Abs(at.Z) < 0.01f) return new(NavStatus.Ready, at);
            return new(NavStatus.Ready, null);
        }, Reachable);
        Assert.Equal(new Vector3(1.25f, 5, 0), pick.Value);
    }

    [Fact]
    public async Task ARouteThatSnapsBesideADisconnectedFloorUsesAnotherSpot()
    {
        var saved = new Vector3(4, 0, 4);
        var here = new Vector3(8, 0, 8);
        var pick = await YardSpot.Find(saved, 3, at => new(NavStatus.Ready, at), at =>
        {
            var end = at == saved ? at - Vector3.UnitX : at;
            var path = new GroundPath(PathEnd.Complete, [here, end]);
            return Task.FromResult(YardSpot.Reaches(new(NavStatus.Ready, path), here, at));
        });
        Assert.Equal(new Vector3(4.5f, 0, 4), pick.Value);
    }

    [Fact]
    public async Task WaitingForMissingTilesAndACompletelyBlockedSpotHaveDifferentOutcomes()
    {
        var missing = await YardSpot.Find(Vector3.Zero, 3, at => new(NavStatus.Ready, at),
            _ => Task.FromResult(YardSpot.Reaches(new(NavStatus.Ready, new GroundPath(PathEnd.NeedsTiles)), Vector3.Zero, Vector3.Zero)));
        Assert.Equal(NavStatus.NotReady, missing.Status);
        var blocked = await YardSpot.Find(Vector3.Zero, 3, _ => new(NavStatus.Ready, new Vector3(0, 3, 0)), Reachable);
        Assert.Equal(NavStatus.Ready, blocked.Status);
        Assert.Null(blocked.Value);
    }

    [Fact]
    public void TheOtherHalfOfTheWardIsApproachedAtOneOfItsShards()
    {
        static NetworkStop Stop(float x, int half) => new(default, new(x, 0, 0), new(x, 0, 1), 0, 0, 0, half);
        NetworkStop[] stops = [Stop(-700, 1), Stop(-620, 1), Stop(0, 0), Stop(-60, 0)];
        var goal = new Vector3(-635, 0, 0);
        Assert.Equal(new Vector3(-620, 0, 1), YardSpot.OtherDivision(stops, 1, goal));
        Assert.Null(YardSpot.OtherDivision(stops, 2, goal));
        Assert.Null(YardSpot.OtherDivision(stops, 1, new(-340, 0, 0)));
    }

    [Fact]
    public async Task APlacedObjectOnARealTileLeavesAReachablePlaceWithinThreeYalms()
    {
        var settings = GroundSettings.Game;
        using var map = new GroundMap(settings);
        var scene = new ZoneScene.Builder().Floor(1, 1, 25, 25, 0)
            .Block(new(10, 0, 10), new(14, 3, 14)).Build();
        map.Add(new GroundTileBuilder(settings).Build(scene, new(0, 0)));
        var from = new Vector3(6, 0, 12);
        var saved = new Vector3(12, 0, 12);
        Task<NavAnswer<Vector3?>> Find(float radius) => YardSpot.Find(saved, radius,
            at => new(NavStatus.Ready, map.NearestJoined(at, 0.5f, settings.PlacedClimb, from)),
            floor => Task.FromResult(YardSpot.Reaches(new(NavStatus.Ready, map.FindPath(from, floor)), from, floor)));
        Assert.Null((await Find(1)).Value);
        var floor = Assert.IsType<Vector3>((await Find(3)).Value);
        Assert.InRange(YardSpot.FlatSquared(floor, saved), 4, 9.0001f);
        Assert.True(YardSpot.At(floor, floor + new Vector3(0, -0.2f, 0)));
        Assert.False(YardSpot.At(floor, floor + new Vector3(0, 2, 0)));
        Assert.False(YardSpot.At(floor, saved));
    }

    [Theory]
    [InlineData(LinkKind.Door, true)]
    [InlineData(LinkKind.Drop, false)]
    public async Task APlaceBehindACrossingIsReachedOnlyInItsLegalDirection(LinkKind kind, bool bothWays)
    {
        var settings = GroundSettings.Game with { TileCells = 80 };
        var scene = new ZoneScene.Builder().Floor(0, 0, 10, 16, 0).Floor(14, 0, 30, 16, 0).Build();
        var link = new GroundLink(new(9, 0, 8), new(15, 0, 8), kind, bothWays, 10);
        using var map = new GroundMap(settings);
        var builder = new GroundTileBuilder(settings);
        foreach (var tile in GroundTileBuilder.TilesToBuild(scene, settings)) map.Add(builder.Build(scene, tile, [link]));
        var left = new Vector3(5, 0, 8);
        var right = new Vector3(20, 0, 8);
        Task<NavAnswer<Vector3?>> Find(Vector3 from, Vector3 to) => YardSpot.Find(to, 3,
            probe => new(NavStatus.Ready, map.NearestJoined(probe, 0.5f, settings.PlacedClimb, from)),
            at => Task.FromResult(YardSpot.Reaches(new(NavStatus.Ready, map.FindPath(from, at, rules: new() { Links = GroundLinkUse.Movement })), from, at)),
            floorAcrossCrossing: probe => new(NavStatus.Ready, map.Nearest(probe, 0.5f, settings.PlacedClimb)));
        var forward = await Find(left, right);
        Assert.True(forward.IsReady && forward.Value is { } at && YardSpot.At(at, right));
        var back = await Find(right, left);
        Assert.True(back.IsReady);
        Assert.Equal(bothWays, back.Value.HasValue);
    }
}
