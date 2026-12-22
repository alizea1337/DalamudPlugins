using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Nav.Maps;
using Provenance.Core.Logic.Nav.Move;
using Provenance.Core.Logic.Quests;
using Xunit;

namespace Provenance.Tests;

[Collection("Map building")]
public class NavQuestGateRefreshTests
{
    [Fact]
    public void AFailedRouteTileIsSettledWhileOtherTilesAndTheFlightMapArePending()
    {
        var wait = TimeSpan.FromSeconds(10);
        var floor = NavTestFiles.FloorPcb(0, 0, 96, 32, 0);
        using var firstTile = new ManualResetEventSlim();
        using var finishFirst = new ManualResetEventSlim();
        using var otherTile = new ManualResetEventSlim();
        using var finishOthers = new ManualResetEventSlim();
        var fail = true;
        using var maps = new NavMaps(new MapEnvironment
        {
            Files = _ => floor,
            Plan = new WorkerPlan(1, ThreadPriority.Normal, false),
            BeforeTile = tile =>
            {
                if (tile == default)
                {
                    firstTile.Set();
                    finishFirst.Wait(wait);
                    if (Volatile.Read(ref fail)) throw new InvalidOperationException("Tile build failed");
                }
                else { otherTile.Set(); finishOthers.Wait(wait); }
            },
        }) { Enabled = true };
        var here = new Vector3(8, 0, 8);
        var zone = new ZoneLayout
        {
            Territory = 128, Flight = true,
            Pieces = [new(PieceShape.Mesh, "floor.pcb", Matrix4x4.Identity, 0, 0, ColliderOrigin.Terrain, 1)],
        };
        try
        {
            maps.Enter(zone, here);
            Assert.True(firstTile.Wait(wait));
            Assert.Equal(RouteCoverage.MissingTiles, maps.RouteCoverageFor(128, here, here));
            finishFirst.Set();
            Assert.True(otherTile.Wait(wait));
            Assert.Equal(1, maps.Counts.Failed);
            Assert.Equal(MapPhase.Building, maps.Progress.Phase);
            Assert.Equal(RouteCoverage.Covered, maps.RouteCoverageFor(128, here, here));
            Assert.False(maps.Ground!.Has(default));
            Assert.Equal(new NavAnswer<Vector3?>(NavStatus.Ready, null), NavTripMaps.ResolveFloor(maps, RouteFloor.Flag, here, here, mayFly: true));

            finishOthers.Set();
            Assert.True(maps.WaitSettled(wait));
            firstTile.Reset();
            finishFirst.Reset();
            Volatile.Write(ref fail, false);
            maps.Refresh(zone, here);
            Assert.True(firstTile.Wait(wait));
            Assert.Equal(RouteCoverage.MissingTiles, maps.RouteCoverageFor(128, here, here));
            finishFirst.Set();
            Assert.True(maps.WaitSettled(wait));
            Assert.True(maps.Ground!.Has(default));
        }
        finally { finishFirst.Set(); finishOthers.Set(); }
    }

    [Fact]
    public async Task AnActiveWalkWaitsForARefreshToCompareItsRemovedRouteTileThenSteersAgain()
    {
        var wait = TimeSpan.FromSeconds(10);
        var floor = NavTestFiles.FloorPcb(0, 0, 96, 32, 0);
        using var building = new ManualResetEventSlim();
        using var build = new ManualResetEventSlim();
        using var reading = new ManualResetEventSlim();
        using var compare = new ManualResetEventSlim();
        var holdBuild = false;
        var holdRead = false;
        using var maps = new NavMaps(new MapEnvironment
        {
            Files = _ => { if (Volatile.Read(ref holdRead)) { reading.Set(); compare.Wait(wait); } return floor; },
            BeforeTile = _ => { if (Volatile.Read(ref holdBuild)) { building.Set(); build.Wait(wait); } },
            Plan = new WorkerPlan(1, ThreadPriority.Normal, false),
        }) { Enabled = true };
        var from = new Vector3(8, 0, 8);
        var goal = new Vector3(88, 0, 8);
        var zone = new ZoneLayout
        {
            Territory = 128, Pieces = [new(PieceShape.Mesh, "floor.pcb", Matrix4x4.Identity, 0, 0, ColliderOrigin.Terrain, 1)],
        };
        var changed = zone with
        {
            Pieces = [.. zone.Pieces, new(PieceShape.Box, "", Matrix4x4.CreateTranslation(48, 1, 21), 0, 0, ColliderOrigin.Part, 7)],
        };
        maps.Enter(zone, from);
        Assert.True(maps.WaitSettled(wait));
        var ground = maps.Ground!;
        var revision = ground.Revision;
        var request = new TripRequest(from, goal, 1, false, false, false, false, false);
        var driver = new TripDriver();
        driver.Go(request, 128, 0);
        var trip = driver.Trip!;
        driver.Planned(await TripPlanner.Plan(new NavTripMaps(maps), request, CancellationToken.None), 1);
        var world = new NavWorld(new TripSense(1.1, from, 0, false, false, false, false), 128);
        Assert.True(driver.Tick(world).Move);
        Volatile.Write(ref holdBuild, true);
        try
        {
            maps.Refresh(changed, from);
            Assert.True(building.Wait(wait));
            Assert.False(ground.Has(new(1, 0)));
            // A second refresh is still comparing when the framework observes the changed ground revision.
            Volatile.Write(ref holdRead, true);
            maps.Refresh(changed, from);
            Assert.True(reading.Wait(wait));
            Assert.True(trip.UsesChangedTile(ground.ChangesSince(ref revision), ground.Settings, from));
            Assert.True(trip.MapChanged(2));
            var stopped = driver.Tick(world with { Character = world.Character with { Time = 2 } });
            Assert.False(stopped.Move);
            var replan = Assert.IsType<TripRequest>(stopped.Plan);
            var window = RoutePlanWindow.ForTrip(trip, 2);
            var checking = maps.RouteCoverageFor(128, from, goal);
            Assert.Equal(RouteCoverage.Unverified, checking);
            Assert.Equal(RoutePlanStep.Wait, window.Decide(checking, 2));
            Assert.Equal(RoutePlanStep.MapExpired, window.Decide(checking, 22));
            Assert.Equal(RoutePlanStep.TimedOut, window.Decide(RouteCoverage.MissingTiles, 37));
            Assert.False(driver.Tick(world with { Character = world.Character with { Time = 3 } }).Move);

            compare.Set();
            build.Set();
            Assert.True(maps.WaitSettled(wait));
            var verified = new NavTripMaps(maps, window.QueryTime(4, retry: false));
            Assert.True(verified.Current);
            Assert.Equal(RoutePlanStep.Plan, window.Decide(RouteCoverage.MissingTiles, 4));
            var plan = await TripPlanner.Plan(verified, replan, CancellationToken.None);
            Assert.Null(plan.Failure);
            Assert.True(driver.PlannedFor(trip.Request, plan, window, 5, out _, inAir: false));
            Assert.Equal(TripPhase.Walk, trip.Phase);
            Assert.True(driver.Tick(world with { Character = world.Character with { Time = 5.1 } }).Move);
        }
        finally { compare.Set(); build.Set(); }
    }

    [Fact]
    public void FlagsAndApproximateNodesKeepTheirFloorPendingUntilTheDestinationTileIsBuilt()
    {
        var wait = TimeSpan.FromSeconds(10);
        var ramp = NavTestFiles.Pcb(0x7004,
            (new(0, 0, 0), new(32, 10, 16), new(32, 10, 0)),
            (new(0, 0, 0), new(0, 0, 16), new(32, 10, 16)),
            (new(32, 10, 0), new(64, 10, 16), new(64, 10, 0)),
            (new(32, 10, 0), new(32, 10, 16), new(64, 10, 16)));
        using var building = new ManualResetEventSlim();
        using var build = new ManualResetEventSlim();
        using var maps = new NavMaps(new MapEnvironment
        {
            Files = _ => ramp,
            BeforeTile = tile => { if (tile.X == 1) { building.Set(); build.Wait(wait); } },
            Plan = new WorkerPlan(1, ThreadPriority.Normal, false),
        }) { Enabled = true };
        var from = new Vector3(3, 1, 8);
        var goal = new Vector3(56, from.Y, 8);
        var overVoid = goal with { Z = 26 };
        maps.Enter(new ZoneLayout
        {
            Territory = 128, Pieces = [new(PieceShape.Mesh, "ramp.pcb", Matrix4x4.Identity, 0, 0, ColliderOrigin.Terrain, 1)],
        }, from);
        try
        {
            Assert.True(building.Wait(wait));
            Assert.Equal(NavStatus.NotReady, NavTripMaps.ResolveFloor(maps, RouteFloor.Nearby, from, goal, mayFly: true).Status);
            Assert.Equal(NavStatus.NotReady, NavTripMaps.ResolveFloor(maps, RouteFloor.Flag, from, overVoid, mayFly: true).Status);
        }
        finally { build.Set(); }
        Assert.True(maps.WaitSettled(wait));
        var node = NavTripMaps.ResolveFloor(maps, RouteFloor.Nearby, from, goal, mayFly: true);
        Assert.True(node.IsReady);
        var floor = Assert.IsType<Vector3>(node.Value);
        Assert.InRange(floor.Y, 9.8f, 10.3f);
        Assert.InRange(Vector2.Distance(new(floor.X, floor.Z), new(goal.X, goal.Z)), 0, 0.1f);
        Assert.Equal(node, NavTripMaps.ResolveFloor(maps, RouteFloor.Flag, from, goal, mayFly: true));
        Assert.Equal(new NavAnswer<Vector3?>(NavStatus.Ready, null), NavTripMaps.ResolveFloor(maps, RouteFloor.Flag, from, overVoid, mayFly: true));
        Assert.NotNull(NavTripMaps.ResolveFloor(maps, RouteFloor.Nearby, from, overVoid, mayFly: true).Value);
    }

    /// <summary>A wide floor at height 0 with a small roof of its own, joined to nothing, from (28, 28) to (36, 36) at <paramref name="roof"/>.</summary>
    private static NavMaps GroundWithRoof(float roof, Vector3 from)
    {
        var mesh = NavTestFiles.Pcb(0x7004,
            (new(0, 0, 0), new(64, 0, 64), new(64, 0, 0)),
            (new(0, 0, 0), new(0, 0, 64), new(64, 0, 64)),
            (new(28, roof, 28), new(36, roof, 36), new(36, roof, 28)),
            (new(28, roof, 28), new(28, roof, 36), new(36, roof, 36)));
        var maps = new NavMaps(new MapEnvironment { Files = _ => mesh, Plan = new WorkerPlan(1, ThreadPriority.Normal, false) }) { Enabled = true };
        maps.Enter(new ZoneLayout
        {
            Territory = 128, Pieces = [new(PieceShape.Mesh, "roof.pcb", Matrix4x4.Identity, 0, 0, ColliderOrigin.Terrain, 1)],
        }, from);
        Assert.True(maps.WaitSettled(TimeSpan.FromSeconds(10)));
        return maps;
    }

    [Fact]
    public void ASahaginSiteUsesItsOwnFloorEvenWhenItIsNotJoinedToTheStart()
    {
        var start = new Vector3(4, 0, 4);
        using var maps = GroundWithRoof(30, start);
        var row = new Vector3(32, 25, 32);
        Assert.Equal(new NavAnswer<Vector3?>(NavStatus.Ready, null), maps.NearestJoined(row, 1, 6, start));

        float? cached = null;
        var height = SahaginSearch.TripFloor(row, ref cached, maps);
        Assert.InRange(height, 29.7f, 30.5f);
    }

    [Fact]
    public void AGoalOnARoofReachedOnlyByAirKeepsTheRoofAsItsFloor()
    {
        // Falcon's Nest: the vista stands on a roof high over the ground; the ground under it is not where it is.
        var from = new Vector3(4, 0, 4);
        using var maps = GroundWithRoof(30, from);
        var floor = Assert.IsType<Vector3>(NavTripMaps.ResolveFloor(maps, RouteFloor.Nearby, from, new Vector3(32, 30.1f, 32), mayFly: true).Value);
        Assert.InRange(floor.Y, 29.7f, 30.5f);
    }

    [Fact]
    public void OnFootAGoalOnARoofKeepsTheGroundBelowIt()
    {
        // Without flight the roof can't be reached over the map; a way up it doesn't join (a door, a lift) may lead from below.
        var from = new Vector3(4, 0, 4);
        using var maps = GroundWithRoof(30, from);
        var floor = Assert.IsType<Vector3>(NavTripMaps.ResolveFloor(maps, RouteFloor.Nearby, from, new Vector3(32, 30.1f, 32), mayFly: false).Value);
        Assert.InRange(floor.Y, -0.3f, 0.5f);
    }

    [Fact]
    public void AGoalFloatingOverItsRoofStillFindsTheRoof()
    {
        var from = new Vector3(4, 0, 4);
        using var maps = GroundWithRoof(30, from);
        var floor = Assert.IsType<Vector3>(NavTripMaps.ResolveFloor(maps, RouteFloor.Nearby, from, new Vector3(32, 31.7f, 32), mayFly: true).Value);
        Assert.InRange(floor.Y, 29.7f, 30.5f);
    }

    [Fact]
    public void ARaisedFloorLessThanTheDropOverTheGroundIsLeftForTheJoinedGround()
    {
        var from = new Vector3(4, 0, 4);
        using var maps = GroundWithRoof(9, from);
        var floor = Assert.IsType<Vector3>(NavTripMaps.ResolveFloor(maps, RouteFloor.Nearby, from, new Vector3(32, 9.1f, 32), mayFly: true).Value);
        Assert.InRange(floor.Y, -0.3f, 0.5f);
    }

    [Fact]
    public void AGoalOnALowLedgeBesideTheGroundTakesTheGroundJoinedToTheCharacter()
    {
        // A closed hollow or ledge right by the ground the character walks on: the joined ground beside it is the floor.
        var from = new Vector3(4, 0, 4);
        using var maps = GroundWithRoof(1.5f, from);
        var floor = Assert.IsType<Vector3>(NavTripMaps.ResolveFloor(maps, RouteFloor.Nearby, from, new Vector3(32, 1.6f, 32), mayFly: true).Value);
        Assert.InRange(floor.Y, -0.3f, 0.5f);
    }

    /// <summary>Wide ground at 0, and beyond its edge at x 64 two platforms at 30 joined to nothing: at z 26 to 38, and at z 46 to 58.</summary>
    private static NavMaps GroundWithPlatformsBeside(Vector3 from) => GroundWithPlatforms(from, (26, 38, 30), (46, 58, 30));

    /// <summary>Wide ground at 0, and beyond its edge at x 64 platforms joined to nothing, x 74 to 90.</summary>
    private static NavMaps GroundWithPlatforms(Vector3 from, params (float ZFrom, float ZTo, float Y)[] platforms)
        => GroundWithSlabs(from, [.. platforms.Select(p => (74f, 90f, p.ZFrom, p.ZTo, p.Y))]);

    /// <summary>Wide ground at 0 up to its edge at x 64, and slabs of ground of their own beyond it.</summary>
    private static NavMaps GroundWithSlabs(Vector3 from, params (float XFrom, float XTo, float ZFrom, float ZTo, float Y)[] slabs)
    {
        var mesh = NavTestFiles.Pcb(0x7004,
        [
            (new(0, 0, 0), new(64, 0, 64), new(64, 0, 0)),
            (new(0, 0, 0), new(0, 0, 64), new(64, 0, 64)),
            .. slabs.SelectMany(p => new (Vector3, Vector3, Vector3)[]
            {
                (new(p.XFrom, p.Y, p.ZFrom), new(p.XTo, p.Y, p.ZTo), new(p.XTo, p.Y, p.ZFrom)),
                (new(p.XFrom, p.Y, p.ZFrom), new(p.XFrom, p.Y, p.ZTo), new(p.XTo, p.Y, p.ZTo)),
            }),
        ]);
        var maps = new NavMaps(new MapEnvironment { Files = _ => mesh, Plan = new WorkerPlan(1, ThreadPriority.Normal, false) }) { Enabled = true };
        maps.Enter(new ZoneLayout
        {
            Territory = 128, Pieces = [new(PieceShape.Mesh, "platforms.pcb", Matrix4x4.Identity, 0, 0, ColliderOrigin.Terrain, 1)],
        }, from);
        Assert.True(maps.WaitSettled(TimeSpan.FromSeconds(10)));
        return maps;
    }

    private static NavLink TransporterTo(Vector3 landing) => Transporter(new(60, 0, 60), landing);

    private static NavLink Transporter(Vector3 entrance, Vector3 landing)
        => new(131483, 128, LinkTableKind.Teleporter, new LinkHolder(LinkTrigger.Object, 2013072), entrance, landing, 131483, 0, 0, 0, [], false, 0, false, 0, "");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AGoalOnGroundOnlyATransporterLeadsToIsAimedAtThere(bool mayFly)
    {
        // A-4 Research in Ultima Thule: its vendor stands on ground nothing joins, and the zone's transporter sets the character down on it.
        var from = new Vector3(4, 0, 4);
        using var maps = GroundWithPlatformsBeside(from);
        var goal = new Vector3(82, 30, 32);

        var floor = Assert.IsType<Vector3>(NavTripMaps.ResolveFloor(maps, RouteFloor.Nearby, from, goal, mayFly, () => [TransporterTo(new(87, 30, 29))]).Value);

        Assert.InRange(floor.Y, 29.7f, 30.5f);
        Assert.InRange(Vector2.Distance(new(floor.X, floor.Z), new(goal.X, goal.Z)), 0, 0.1f);
    }

    [Theory]
    [InlineData(82, 30, 52)] // the other platform
    [InlineData(60, 0, 32)] // the character's own ground
    [InlineData(70, 0, 32)] // no ground there
    public void ATransporterThatLandsElsewhereLeavesTheAimOnTheGroundTheCharacterCanWalkTo(float x, float y, float z)
    {
        var from = new Vector3(4, 0, 4);
        using var maps = GroundWithPlatformsBeside(from);

        var floor = Assert.IsType<Vector3>(NavTripMaps.ResolveFloor(maps, RouteFloor.Nearby, from, new Vector3(82, 30, 32), mayFly: false,
            () => [TransporterTo(new(x, y, z))]).Value);

        Assert.InRange(floor.Y, -0.3f, 0.5f);
        Assert.InRange(floor.X, 60, 64.5f);
    }

    [Fact]
    public void ATransporterWhoseEntranceCantBeReachedLeavesTheAimOnTheGroundTheCharacterCanWalkTo()
    {
        // It leaves from the other platform, which nothing leads to.
        var from = new Vector3(4, 0, 4);
        using var maps = GroundWithPlatformsBeside(from);
        var goal = new Vector3(82, 30, 32);
        var across = Transporter(new(82, 30, 52), new(87, 30, 29));

        var floor = Assert.IsType<Vector3>(NavTripMaps.ResolveFloor(maps, RouteFloor.Nearby, from, goal, mayFly: false, () => [across]).Value);

        Assert.InRange(floor.Y, -0.3f, 0.5f);
        Assert.InRange(floor.X, 60, 64.5f);
        // A flight gets to the goal's own ground without it.
        Assert.InRange(NavTripMaps.ResolveFloor(maps, RouteFloor.Nearby, from, goal, mayFly: true, () => [across]).Value!.Value.Y, 29.7f, 30.5f);
    }

    [Theory]
    [InlineData(2, 0, true, true)] // a jump away
    [InlineData(6, 0, false, false)] // too far to jump
    [InlineData(1, -4, true, false)] // dropped down to
    [InlineData(1, 4, false, true)] // dropped down from
    public async Task ATransporterOnASmallPatchIsReachedOnlyOverAJumpOrDropOntoIt(float gap, float height, bool reached, bool wayBack)
    {
        var from = new Vector3(4, 0, 4);
        using var maps = GroundWithSlabs(from, (64 + gap, 76 + gap, 46, 58, height), (74, 90, 26, 38, 30));
        var goal = new Vector3(82, 30, 32);
        var entrance = new Vector3(70 + gap, height, 52);

        var floor = Assert.IsType<Vector3>(NavTripMaps.ResolveFloor(maps, RouteFloor.Nearby, from, goal, mayFly: false,
            () => [Transporter(entrance, new(87, 30, 29))]).Value);

        Assert.InRange(floor.Y, reached ? 29.7f : -0.3f, reached ? 30.5f : 0.5f);
        async Task<bool> Way(Vector3 a, Vector3 b)
            => (await TripPlanner.Plan(new NavTripMaps(maps), new TripRequest(a, b, 1, false, false, false, false, false), CancellationToken.None)).Failure == null;
        Assert.Equal((reached, wayBack), (await Way(from, entrance), await Way(entrance, from)));
    }

    [Theory]
    [InlineData(2, true)]
    [InlineData(6, false)]
    public void ATransporterTwoJumpsAwayIsReachedOnlyWhenTheFirstIs(float gap, bool reached)
    {
        // Two small patches a jump apart, the transporter on the further one.
        var from = new Vector3(4, 0, 4);
        using var maps = GroundWithSlabs(from, (64 + gap, 70 + gap, 46, 58, 0), (72 + gap, 78 + gap, 46, 58, 0), (74, 90, 26, 38, 30));

        var floor = Assert.IsType<Vector3>(NavTripMaps.ResolveFloor(maps, RouteFloor.Nearby, from, new Vector3(82, 30, 32), mayFly: false,
            () => [Transporter(new(75 + gap, 0, 52), new(87, 30, 29))]).Value);

        Assert.InRange(floor.Y, reached ? 29.7f : -0.3f, reached ? 30.5f : 0.5f);
    }

    [Theory]
    [InlineData(60)]
    [InlineData(-60)]
    public void AGoalLevelWithTheCharactersGroundIsNotAimedAtAPlatformFarOverOrUnderIt(float platform)
    {
        // Eight yalms past the ground's edge, in the water: a lift's platform lies two yalms from it across, but far over or under it.
        var from = new Vector3(4, 0, 4);
        using var maps = GroundWithPlatforms(from, (20, 44, platform));
        Vector3 Aim(bool knownHeight) => Assert.IsType<Vector3>(NavTripMaps.ResolveFloor(maps, RouteFloor.Nearby, from, new Vector3(72, 0, 32), mayFly: false,
            () => [TransporterTo(new(86, platform, 32))], knownHeight).Value);

        Assert.InRange(Aim(knownHeight: true).Y, -0.3f, 0.5f);
        // The character's own height stands in for one nobody knows: it says nothing about the goal's.
        Assert.InRange(Aim(knownHeight: false).Y, platform - 0.3f, platform + 0.5f);
    }

    [Fact]
    public void APlatformNearerAGoalsHeightThanTheCharactersGroundIsAimedAtThoughTheHeightIsOff()
    {
        var from = new Vector3(4, 0, 4);
        using var maps = GroundWithPlatforms(from, (20, 44, 60));

        var floor = Assert.IsType<Vector3>(NavTripMaps.ResolveFloor(maps, RouteFloor.Nearby, from, new Vector3(72, 45, 32), mayFly: false,
            () => [TransporterTo(new(86, 60, 32))], knownHeight: true).Value);

        Assert.InRange(floor.Y, 59.7f, 60.5f);
    }

    [Theory]
    [InlineData(30, 60)]
    [InlineData(60, 30)]
    public void OfTwoPlatformsOverEachOtherTheOneAtTheGoalsHeightIsAimedAt(float first, float second)
    {
        var from = new Vector3(4, 0, 4);
        using var maps = GroundWithPlatforms(from, (20, 44, 30), (20, 44, 60));

        var floor = Assert.IsType<Vector3>(NavTripMaps.ResolveFloor(maps, RouteFloor.Nearby, from, new Vector3(82, 60, 32), mayFly: false,
            () => [TransporterTo(new(86, first, 24)), TransporterTo(new(86, second, 24))], knownHeight: true).Value);

        Assert.InRange(floor.Y, 59.7f, 60.5f);
    }

    [Fact]
    public void AGoalTwoTransportersAwayIsAimedAtWhereTheSecondLands()
    {
        // The Last Dregs in Ultima Thule: the transporter onto its ground leaves from A-4 Research, which another one leads to.
        var from = new Vector3(4, 0, 4);
        using var maps = GroundWithPlatformsBeside(from);
        var across = Transporter(new(82, 30, 52), new(87, 30, 29));

        var floor = Assert.IsType<Vector3>(NavTripMaps.ResolveFloor(maps, RouteFloor.Nearby, from, new Vector3(82, 30, 32), mayFly: false,
            () => [across, TransporterTo(new(76, 30, 48))]).Value);

        Assert.InRange(floor.Y, 29.7f, 30.5f);
    }

    [Fact]
    public void OnAPartBuiltMapNoEntranceIsRuledOutAsOutOfReach()
    {
        // One ground from the start to the transporter's entrance, with the tile between them (x 32 to 64) still to be built: the entrance's
        // part looks like a closed patch.
        var wait = TimeSpan.FromSeconds(10);
        var mesh = NavTestFiles.Pcb(0x7004,
            (new(0, 0, 0), new(96, 0, 30), new(96, 0, 0)),
            (new(0, 0, 0), new(0, 0, 30), new(96, 0, 30)),
            (new(106, 30, 2), new(122, 30, 28), new(122, 30, 2)),
            (new(106, 30, 2), new(106, 30, 28), new(122, 30, 28)));
        using var building = new ManualResetEventSlim();
        using var build = new ManualResetEventSlim();
        using var maps = new NavMaps(new MapEnvironment
        {
            Files = _ => mesh,
            BeforeTile = tile => { if (tile.X == 1) { building.Set(); build.Wait(wait); } },
            Plan = new WorkerPlan(2, ThreadPriority.Normal, false),
        }) { Enabled = true };
        var from = new Vector3(8, 0, 8);
        var entrance = new Vector3(80, 0, 15);
        var landing = new Vector3(118, 30, 15);
        maps.Enter(new ZoneLayout
        {
            Territory = 128, Pieces = [new(PieceShape.Mesh, "platform.pcb", Matrix4x4.Identity, 0, 0, ColliderOrigin.Terrain, 1)],
        }, from);
        try
        {
            Assert.True(building.Wait(wait));
            // Built and joined to nothing yet: exactly what a whole map would call out of reach.
            Assert.True(SpinWait.SpinUntil(() => maps.NearestJoined(entrance, 3, 3, from).IsReady && maps.NearestJoined(landing, 5, 5, from).IsReady, wait));
            Assert.Equal(new NavAnswer<Vector3?>(NavStatus.Ready, null), maps.NearestJoined(entrance, 3, 3, from));
            Assert.NotEqual(MapPhase.Ready, maps.Progress.Phase);

            var floor = Assert.IsType<Vector3>(NavTripMaps.ResolveFloor(maps, RouteFloor.Nearby, from, new Vector3(112, 30, 15), mayFly: false,
                () => [Transporter(entrance, landing)]).Value);

            Assert.InRange(floor.Y, 29.7f, 30.5f);
        }
        finally { build.Set(); }
    }

    /// <summary>
    /// Wide ground at <paramref name="ground"/> over the whole square, and a small walkable sheet of its own at 0 under it, from (40, 40)
    /// to (56, 56): the invisible sheet under the ground at the Kobold dailies' marker in Outer La Noscea.
    /// </summary>
    private static NavMaps GroundOverSheet(float ground, Vector3 from)
    {
        var mesh = NavTestFiles.Pcb(0x7004,
            (new(0, ground, 0), new(96, ground, 96), new(96, ground, 0)),
            (new(0, ground, 0), new(0, ground, 96), new(96, ground, 96)),
            (new(40, 0, 40), new(56, 0, 56), new(56, 0, 40)),
            (new(40, 0, 40), new(40, 0, 56), new(56, 0, 56)));
        var maps = new NavMaps(new MapEnvironment { Files = _ => mesh, Plan = new WorkerPlan(1, ThreadPriority.Normal, false) }) { Enabled = true };
        maps.Enter(new ZoneLayout
        {
            Territory = 128, Pieces = [new(PieceShape.Mesh, "sheet.pcb", Matrix4x4.Identity, 0, 0, ColliderOrigin.Terrain, 1)],
        }, from);
        Assert.True(maps.WaitSettled(TimeSpan.FromSeconds(10)));
        return maps;
    }

    [Fact]
    public void FromTheAirAMarkerJustUnderTheGroundTakesTheGroundNotTheSheetBelowIt()
    {
        // Rubbish for Refuse (0.52.2): the marker at 46.3 lies nearer a closed sheet at 44.5 than the ground at 48.3 over it. The flight
        // lands on the ground, and the sheet is joined to nothing, so planned from the air the ground is the goal's floor.
        var from = new Vector3(8, 40, 8);
        using var maps = GroundOverSheet(3.8f, from);
        var goal = new Vector3(48, 1.8f, 48);
        Assert.InRange(Assert.IsType<Vector3>(maps.Nearest(goal, 5f, 200f, walkOnly: true).Value).Y, -0.3f, 0.5f);
        var floor = Assert.IsType<Vector3>(NavTripMaps.ResolveFloor(maps, RouteFloor.Nearby, from, goal, mayFly: true).Value);
        Assert.InRange(floor.Y, 3.5f, 4.3f);
        Assert.InRange(Vector2.Distance(new(floor.X, floor.Z), new(goal.X, goal.Z)), 0, 0.1f);
    }

    [Fact]
    public void FromTheAirAMarkerOnTheGroundUnderALowRoofKeepsTheGround()
    {
        // The roof is a small island of its own over open ground: the marker stands on the ground, not under the roof's top.
        var from = new Vector3(4, 40, 4);
        using var maps = GroundWithRoof(2.6f, from);
        var floor = Assert.IsType<Vector3>(NavTripMaps.ResolveFloor(maps, RouteFloor.Nearby, from, new Vector3(32, 0.3f, 32), mayFly: true).Value);
        Assert.InRange(floor.Y, -0.3f, 0.5f);
    }

    [Fact]
    public void FromTheGroundAMarkerOverASheetTakesTheGroundTheCharacterStandsOn()
    {
        // From the ground too (a vista's trip, which has no quest spot's height allowance): the sheet is joined to nothing, the ground
        // over the marker is the character's own. (The real sheet has 703 polygons, too many for the pocket rule; this one is asked directly.)
        var from = new Vector3(8, 3.8f, 8);
        using var maps = GroundOverSheet(3.8f, from);
        var goal = new Vector3(48, 1.8f, 48);
        var sheet = Assert.IsType<Vector3>(maps.Nearest(goal, 5f, 200f, walkOnly: true).Value);
        var over = Assert.IsType<Vector3>(maps.GroundOverSheet(goal, sheet, from, 3f).Value);
        Assert.InRange(over.Y, 3.5f, 4.3f);
        Assert.InRange(Vector2.Distance(new(over.X, over.Z), new(goal.X, goal.Z)), 0, 0.1f);
    }

    [Fact]
    public void ADeckOverALowerFloorJoinedToTheCharacterKeepsTheLowerFloor()
    {
        // The character stands on the lower floor: it is no sheet, whatever larger ground lies a few yalms over the marker.
        var from = new Vector3(48, 0, 44);
        using var maps = GroundOverSheet(3.8f, from);
        var goal = new Vector3(48, 1.8f, 48);
        var lower = Assert.IsType<Vector3>(maps.Nearest(goal, 5f, 200f, walkOnly: true).Value);
        Assert.Equal(new NavAnswer<Vector3?>(NavStatus.Ready, null), maps.GroundOverSheet(goal, lower, from, 3f));
        var floor = Assert.IsType<Vector3>(NavTripMaps.ResolveFloor(maps, RouteFloor.Nearby, from, goal, mayFly: true).Value);
        Assert.InRange(floor.Y, -0.3f, 0.5f);
    }

    [Fact]
    public async Task ATripCanPlanAndWalkOnThePartialMapWhenTheCorridorWaitExpires()
    {
        var wait = TimeSpan.FromSeconds(10);
        var floor = NavTestFiles.FloorPcb(0, 0, 32, 64, 0);
        using var building = new ManualResetEventSlim();
        using var build = new ManualResetEventSlim();
        using var maps = new NavMaps(new MapEnvironment
        {
            Files = _ => floor,
            BeforeTile = tile => { if (tile.Z == 1) { building.Set(); build.Wait(wait); } },
            Plan = new WorkerPlan(1, ThreadPriority.Normal, false),
        }) { Enabled = true };
        var from = new Vector3(8, 0, 29);
        var goal = new Vector3(24, 0, 29);
        var request = new TripRequest(from, goal, 1, false, false, false, false, false);
        maps.Enter(new ZoneLayout
        {
            Territory = 128, Pieces = [new(PieceShape.Mesh, "floor.pcb", Matrix4x4.Identity, 0, 0, ColliderOrigin.Terrain, 1)],
        }, from);
        try
        {
            Assert.True(building.Wait(wait));
            var window = new RoutePlanWindow(0);
            var trip = new Trip(request, 5, null);
            var sense = new TripSense(0, from, 0, false, false, false, false);
            var coverage = maps.RouteCoverageFor(128, from, goal);
            Assert.Equal(RouteCoverage.MissingTiles, coverage);
            Assert.Equal(RoutePlanStep.Wait, window.Decide(coverage, 0));
            Assert.False(trip.Tick(sense).Move);
            Assert.Equal(RoutePlanStep.Plan, window.Decide(coverage, 20));
            Assert.Equal(TimeSpan.FromSeconds(15), window.Remaining(20));
            var route = new NavTripMaps(maps, window.QueryTime(20, retry: false));
            var plan = await TripPlanner.Plan(route, request, CancellationToken.None);
            Assert.Null(plan.Failure);
            Assert.True(route.Current);
            trip.Planned(plan, 21);
            Assert.Equal(TripPhase.Walk, trip.Phase);
            Assert.True(trip.Tick(sense with { Time = 21.1 }).Move);
        }
        finally { build.Set(); }
    }

    [Fact]
    public async Task ARouteAcrossAClosingGateWaitsForComparisonAndItsMiddleTile()
    {
        var wait = TimeSpan.FromSeconds(10);
        var floor = NavTestFiles.FloorPcb(0, 0, 96, 16, 0);
        using var reading = new ManualResetEventSlim();
        using var compare = new ManualResetEventSlim();
        using var building = new ManualResetEventSlim();
        using var build = new ManualResetEventSlim();
        var holding = false;
        using var maps = new NavMaps(new MapEnvironment
        {
            Files = _ => { if (Volatile.Read(ref holding)) { reading.Set(); compare.Wait(wait); } return floor; },
            BeforeTile = _ => { if (Volatile.Read(ref holding)) { building.Set(); build.Wait(wait); } },
            Plan = new WorkerPlan(1, ThreadPriority.Normal, false),
        }) { Enabled = true };
        var from = new Vector3(8, 0, 8);
        var goal = new Vector3(88, 0, 8);
        var open = new ZoneLayout
        {
            Territory = 128, Pieces = [new(PieceShape.Mesh, "floor.pcb", Matrix4x4.Identity, 0, 0, ColliderOrigin.Terrain, 1)],
        };
        maps.Enter(open, from);
        Assert.True(maps.WaitSettled(wait));
        var original = new NavTripMaps(maps);
        Assert.Equal(RouteCoverage.Covered, maps.RouteCoverageFor(128, from, goal));
        Assert.True((await original.Walk(from, goal, CancellationToken.None)).Value!.IsComplete);
        Volatile.Write(ref holding, true);
        try
        {
            maps.Refresh(open with
            {
                QuestGatePieces = new HashSet<ulong> { 7 },
                Pieces = [.. open.Pieces, new(PieceShape.Box, "", Matrix4x4.CreateScale(1, 4, 20)
                    * Matrix4x4.CreateTranslation(48, 1, 8), 0, 0, ColliderOrigin.Part, 7)],
            }, from);
            Assert.True(reading.Wait(wait));
            Assert.Equal(RouteCoverage.Unverified, maps.RouteCoverageFor(128, from, goal));
            Assert.Equal(RoutePlanStep.MapExpired, new RoutePlanWindow(0).Decide(maps.RouteCoverageFor(128, from, goal), 20));
            Assert.False(original.Current);
            compare.Set();
            Assert.True(building.Wait(wait));
            Assert.Equal(RouteCoverage.Covered, maps.RouteCoverageFor(128, from, from));
            Assert.Equal(RouteCoverage.Covered, maps.RouteCoverageFor(128, goal, goal));
            Assert.Equal(RouteCoverage.MissingTiles, maps.RouteCoverageFor(128, from, goal));
        }
        finally { compare.Set(); build.Set(); }
        Assert.True(maps.WaitSettled(wait));
        Assert.Equal(RouteCoverage.Covered, maps.RouteCoverageFor(128, from, goal));
        Assert.False(original.Current);
        var closed = new NavTripMaps(maps);
        Assert.True(closed.Current);
        Assert.False((await closed.Walk(from, goal, CancellationToken.None)).Value!.IsComplete);
        Assert.True(maps.QuestGateAhead(new(46, 0, 8), goal));
        Assert.Equal(RouteCoverage.Unverified, maps.RouteCoverageFor(999, from, goal));
    }

    [Fact]
    public void AClosedGateStaysKnownWhileTheSameZoneIsReadAgain()
    {
        var wait = TimeSpan.FromSeconds(10);
        var floor = NavTestFiles.FloorPcb(0, 0, 32, 16, 0);
        using var reading = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var hold = false;
        using var maps = new NavMaps(new MapEnvironment
        {
            Files = _ => { if (Volatile.Read(ref hold)) { reading.Set(); release.Wait(wait); } return floor; },
            Plan = new WorkerPlan(1, ThreadPriority.Normal, false),
        }) { Enabled = true };
        var zone = new ZoneLayout
        {
            Territory = 128, QuestGatePieces = new HashSet<ulong> { 7 },
            Pieces =
            [
                new(PieceShape.Mesh, "floor.pcb", Matrix4x4.Identity, 0, 0, ColliderOrigin.Terrain, 1),
                new(PieceShape.Box, "", Matrix4x4.CreateScale(1, 4, 4) * Matrix4x4.CreateTranslation(8, 1, 8), 0, 0, ColliderOrigin.Part, 7),
            ],
        };
        var near = new Vector3(6, 0, 8);
        var goal = new Vector3(12, 0, 8);
        maps.Enter(zone, near);
        Assert.True(maps.WaitSettled(wait));
        Assert.True(maps.QuestGateAhead(near, goal));
        var before = new NavTripMaps(maps);
        var side = Vector3.UnitZ * 5;
        Assert.True(before.GroundTurnClear(near + side, goal + side));
        Volatile.Write(ref hold, true);
        try
        {
            maps.Refresh(zone, near);
            Assert.True(reading.Wait(wait));
            Assert.True(maps.QuestGateAhead(near, goal));
            Assert.False(before.GroundTurnClear(near + side, goal + side));
            Assert.False(new NavTripMaps(maps).GroundTurnClear(near + side, goal + side));
        }
        finally { release.Set(); }
        Assert.True(maps.WaitSettled(wait));
        Assert.True(maps.QuestGateAhead(near, goal));
        Assert.True(new NavTripMaps(maps).GroundTurnClear(near + side, goal + side));
    }
}
