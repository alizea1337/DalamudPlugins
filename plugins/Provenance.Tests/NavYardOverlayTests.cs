using System;
using System.Numerics;
using System.Threading;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Maps;
using Xunit;

namespace Provenance.Tests;

[Collection("Map building")]
public class NavYardOverlayTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);
    private static readonly Vector3 Spot = new(8, 0, 8);
    private static readonly YardVisit Visit = new(340, 0, 2);
    private static readonly GroundSettings Settings = GroundSettings.Game with { TileCells = 80 };

    private static YardSnapshot Yard(YardVisit visit, params YardRecord[] records)
    {
        var table = new YardTable();
        table.Rows.Add(218, 204);
        table.Models.Add(204, [YardPart.Create(PieceShape.Box, "", Matrix4x4.CreateScale(4, 4, 4), 0, ulong.MaxValue)]);
        return new(visit, YardSnapshot.Fingerprint(visit, records), records, table);
    }

    [Fact]
    public void ALoadedYardHoldsForThreeSecondsAndRepeatedEditsRefreshAtMostOnceInFive()
    {
        var changes = new YardChanges();
        var first = Yard(Visit);
        var moved = Yard(Visit, new YardRecord(218, Spot, 0));
        YardSnapshot? At(double seconds, YardSnapshot? snapshot) => changes.Observe(snapshot, TimeSpan.FromSeconds(seconds));
        Assert.Null(At(0, null));
        Assert.Null(At(1, first));
        Assert.Null(At(3.99, first));
        Assert.True(changes.Pending);
        Assert.Same(first, At(4, first));
        Assert.False(changes.Pending);
        Assert.Null(At(4.1, moved));
        Assert.Null(At(7.2, moved));
        Assert.True(changes.Pending);
        Assert.Same(moved, At(9, moved));
        Assert.Null(At(10, first));
        Assert.Null(At(12, moved));
        Assert.False(changes.Pending);
        Assert.Null(At(14, null));
        Assert.True(changes.Pending);
        Assert.Null(At(15, moved));
        Assert.True(changes.Pending);
        Assert.Null(At(18, moved));
        Assert.False(changes.Pending);
    }

    [Fact]
    public void AFurnishedTileIsLiveOnlyAndRemovingTheObjectRestoresTheOriginalSavedFloor()
    {
        var store = new MemoryStore();
        var baseReads = 0;
        byte[] floor = NavTestFiles.FloorPcb(0, 0, 64, 32, 0);
        using var maps = new NavMaps(new MapEnvironment
        {
            Files = _ => { Interlocked.Increment(ref baseReads); return floor; },
            Ground = Settings, Store = store, Plan = new WorkerPlan(2, ThreadPriority.Normal, false),
        }) { Enabled = true };
        var ward = new ZoneLayout
        {
            Territory = 340, OutdoorWard = true, Yard = Yard(Visit, new YardRecord(218, Spot, 0)),
            Pieces = [new(PieceShape.Mesh, "street.pcb", Matrix4x4.Identity, 0, 0, ColliderOrigin.Terrain, 1)],
        };
        maps.Enter(ward, Spot);
        Assert.True(maps.WaitSettled(Wait));
        var coord = Settings.TileOf(Spot);
        var occupied = maps.Ground!.Tile(coord)!.Fingerprint;
        var stored = ZoneArchive.FromBytes(store.Files[340]).Tiles[coord];
        Assert.NotEqual(occupied, stored.Fingerprint);
        Assert.Null(maps.Ground.HeightAt(8, 8, 0, within: 0.6f));
        Assert.Equal(NavStatus.Ready, maps.YardReady(340, Spot, 3));

        maps.RefreshYard(Yard(Visit), Spot);
        Assert.True(maps.WaitSettled(Wait));
        Assert.Equal(1, baseReads);
        Assert.Equal(stored.Fingerprint, maps.Ground.Tile(coord)!.Fingerprint);
        Assert.NotNull(maps.Ground.HeightAt(8, 8, 0, within: 0.6f));
        Assert.Equal(stored.Fingerprint, ZoneArchive.FromBytes(store.Files[340]).Tiles[coord].Fingerprint);
    }

    [Fact]
    public void APlaceWaitsThroughTheRebuildAndAnEditKeepsTheFarGround()
    {
        var floor = NavTestFiles.FloorPcb(0, 0, 96, 32, 0);
        using var started = new ManualResetEventSlim();
        using var finish = new ManualResetEventSlim();
        var hold = false;
        using var maps = new NavMaps(new MapEnvironment
        {
            Files = _ => floor, Ground = Settings, Plan = new WorkerPlan(1, ThreadPriority.Normal, false),
            BeforeTile = _ => { if (Volatile.Read(ref hold)) { started.Set(); finish.Wait(Wait); } },
        }) { Enabled = true };
        maps.Enter(new ZoneLayout
        {
            Territory = 340, OutdoorWard = true, Yard = Yard(Visit),
            Pieces = [new(PieceShape.Mesh, "street.pcb", Matrix4x4.Identity, 0, 0, ColliderOrigin.Terrain, 1)],
        }, Spot);
        Assert.True(maps.WaitSettled(Wait));
        var far = new Vector3(84, 0, 8);
        var farTile = maps.Ground!.Tile(Settings.TileOf(far));
        var first = maps.YardRevision;
        Volatile.Write(ref hold, true);
        // One yalm beyond a tile boundary: its neighbouring tile's jump source halo changes too.
        var edge = new Vector3(17, 0, 8);
        try
        {
            maps.YardPending(true, visitKnown: false);
            Assert.Equal(NavStatus.NotReady, maps.Walkable(far, far + Vector3.UnitX).Status);
            maps.YardPending(true);
            Assert.Equal(NavStatus.NotReady, maps.YardReady(340, edge, 3));
            Assert.Equal(NavStatus.Ready, maps.Walkable(far, far + Vector3.UnitX).Status);
            maps.RefreshYard(Yard(Visit, new YardRecord(218, edge, 0)), edge);
            Assert.True(started.Wait(Wait));
            Assert.Equal(NavStatus.NotReady, maps.YardReady(340, edge, 3));
            Assert.Equal(NavStatus.NotReady, maps.YardReady(340, Spot, 1));
            Assert.Equal(NavStatus.Ready, maps.YardReady(340, far, 1));
            Assert.Same(farTile, maps.Ground.Tile(Settings.TileOf(far)));
            Assert.NotEqual(first, maps.YardRevision);
        }
        finally { finish.Set(); }
        Assert.True(maps.WaitSettled(Wait));
        Assert.Equal(NavStatus.Ready, maps.YardReady(340, edge, 3));
        // A different ward must bring its own exterior layout before any Place or path can use it.
        maps.RefreshYard(Yard(Visit with { Ward = 1 }), Spot);
        Assert.Equal(NavStatus.NotReady, maps.YardReady(340, Spot, 3));
        Assert.Null(maps.Ground);
    }

    [Fact]
    public void AnEditThatSupersedesAnotherBuildRemovesFurnitureFromTheActuallyPublishedGround()
    {
        var floor = NavTestFiles.FloorPcb(0, 0, 96, 32, 0);
        using var reading = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var maps = new NavMaps(new MapEnvironment
        {
            Files = path =>
            {
                if (path == "moving.pcb") { reading.Set(); release.Wait(Wait); }
                return floor;
            },
            Ground = Settings, Plan = new WorkerPlan(1, ThreadPriority.Normal, false),
        }) { Enabled = true };
        maps.Enter(new ZoneLayout
        {
            Territory = 340, OutdoorWard = true, Yard = Yard(Visit, new YardRecord(218, Spot, 0)),
            Pieces = [new(PieceShape.Mesh, "street.pcb", Matrix4x4.Identity, 0, 0, ColliderOrigin.Terrain, 1)],
        }, Spot);
        Assert.True(maps.WaitSettled(Wait));
        Assert.Null(maps.Ground!.HeightAt(8, 8, 0, within: 0.6f));
        var slow = new YardTable();
        slow.Rows.Add(1, 1);
        slow.Models.Add(1, [YardPart.Create(PieceShape.Mesh, "moving.pcb", Matrix4x4.Identity, 0, 0)]);
        YardRecord[] records = [new(1, new(70, 0, 7), 0)];
        try
        {
            maps.RefreshYard(new(Visit, YardSnapshot.Fingerprint(Visit, records), records, slow), Spot);
            Assert.True(reading.Wait(Wait));
            maps.RefreshYard(Yard(Visit), Spot);
        }
        finally { release.Set(); }
        Assert.True(maps.WaitSettled(Wait));
        Assert.NotNull(maps.Ground.HeightAt(8, 8, 0, within: 0.6f));
    }
}
