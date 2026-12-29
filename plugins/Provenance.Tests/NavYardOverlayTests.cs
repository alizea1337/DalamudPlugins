using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Maps;
using Provenance.Core.Logic.SavedPlaces;
using Xunit;

namespace Provenance.Tests;

[Collection("Map building")]
public class NavYardOverlayTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);
    private static readonly Vector3 Spot = new(8, 0, 8);
    private static readonly YardVisit Visit = new(340, 0, 2);
    private const float GateRadius = 0.5f;
    private static readonly GroundSettings Settings = GroundSettings.Game with { TileCells = 80 };

    private static YardSnapshot Yard(YardVisit visit, params YardRecord[] records)
    {
        var table = new YardTable();
        table.Rows.Add(218, 204);
        table.Models.Add(204, [YardPart.Create(PieceShape.Box, "", Matrix4x4.CreateScale(4, 4, 4), 0, ulong.MaxValue)]);
        return new(visit, YardSnapshot.Fingerprint(visit, records), records, table);
    }

    [Fact]
    public void YardPlaces_reports_the_search_deadline_only_while_checking_the_floor()
    {
        var street = NavTestFiles.FloorPcb(0, 0, 32, 32, 0);
        using var maps = new NavMaps(new MapEnvironment
        {
            Files = _ => street, Ground = Settings, Store = new MemoryStore(),
            Plan = new WorkerPlan(2, ThreadPriority.Normal, false),
        }) { Enabled = true };
        var visit = Visit;
        using var yards = new YardPlaces(maps, () => visit, error => throw error);
        var pin = new SavedPlace { Id = 1, X = Spot.X, Y = Spot.Y, Z = Spot.Z };
        maps.Enter(new ZoneLayout
        {
            Territory = 340, OutdoorWard = true, Yard = Yard(Visit),
            Pieces = [new(PieceShape.Mesh, "street.pcb", Matrix4x4.Identity, 0, 0, ColliderOrigin.Terrain, 1)],
        }, Spot);
        Assert.True(maps.WaitSettled(Wait));
        visit = Visit with { Ward = 1 };
        Assert.False(yards.Resolve(pin, Spot, out var deadline).IsReady);
        Assert.Null(deadline);

        visit = Visit;
        var before = DateTime.UtcNow;
        Assert.Equal(NavStatus.NotReady, yards.Resolve(pin, Spot, out deadline).Status);
        Assert.NotNull(deadline);
        Assert.InRange(deadline.Value, before.AddSeconds(10), DateTime.UtcNow.AddSeconds(10));
        Assert.True(SpinWait.SpinUntil(() =>
        {
            var answer = yards.Resolve(pin, Spot, out var next);
            if (!answer.IsReady) Assert.Equal(deadline, next);
            else Assert.Null(next);
            return answer.IsReady && answer.Value != null;
        }, Wait));

        // A completed miss must never override an unknown reading from a different ward.
        pin.Y += 5;
        Assert.True(SpinWait.SpinUntil(() => yards.Resolve(pin, Spot, out _).IsReady, Wait));
        Assert.True(yards.KnownBlocked(pin, Spot));
        visit = Visit with { Ward = 1 };
        Assert.False(yards.KnownBlocked(pin, Spot));
    }

    [Fact]
    public void ALoadedYardHoldsForThreeSecondsAndRepeatedEditsRefreshAtMostOnceInFive()
    {
        var changes = new YardChanges();
        var first = Yard(Visit);
        var moved = Yard(Visit, new YardRecord(218, Spot, 0));
        YardSnapshot? At(double seconds, YardSnapshot? snapshot) => changes.Observe(snapshot, TimeSpan.FromSeconds(seconds));
        Assert.Null(At(0, null));
        // Built from the first complete list on, held back until that has stood for three seconds.
        Assert.Same(first, At(1, first));
        Assert.Null(At(3.99, first));
        Assert.True(changes.Pending);
        Assert.False(changes.Settled);
        Assert.Null(At(4, first));
        Assert.False(changes.Pending);
        Assert.True(changes.Settled);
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
    public void AYardStillGrowingIsBuiltFromItsFirstListAndOnceMoreFromTheOneThatStands()
    {
        var changes = new YardChanges();
        var part = Yard(Visit, new YardRecord(218, Spot, 0));
        var more = Yard(Visit, new YardRecord(218, Spot, 0), new YardRecord(286, Spot, 0));
        var full = Yard(Visit, new YardRecord(218, Spot, 0), new YardRecord(286, Spot, 0), new YardRecord(287, Spot, 0));
        YardSnapshot? At(double seconds, YardSnapshot? snapshot) => changes.Observe(snapshot, TimeSpan.FromSeconds(seconds));

        Assert.Same(part, At(0, part));
        Assert.Null(At(0.5, more));
        Assert.Null(At(1, full));
        Assert.Null(At(3.9, full));
        Assert.True(changes.Pending);
        Assert.False(changes.Settled);
        // No five-second gap after a list that was only a start.
        Assert.Same(full, At(4, full));
        Assert.False(changes.Pending);
        Assert.True(changes.Settled);
    }

    [Fact]
    public void AYardExactlyAsOnTheLastVisitCountsAtOnce()
    {
        var last = new Dictionary<YardVisit, IReadOnlyList<YardRecord>>();
        YardRecord lamp = new(218, Spot, 0), hedge = new(286, Spot + Vector3.UnitX, 1), seat = new(287, Spot, 2);
        YardChanges Seen(params YardRecord[] records)
        {
            var visit = new YardChanges(last);
            visit.Observe(Yard(Visit, records), TimeSpan.Zero);
            return visit;
        }
        var before = Seen(lamp, hedge);
        Assert.True(before.Pending);
        before.Observe(Yard(Visit, lamp, hedge), TimeSpan.FromSeconds(3));
        Assert.True(before.Settled);

        // The game lists them by distance from the character.
        var again = Seen(hedge, lamp);
        Assert.False(again.Pending);
        Assert.True(again.Settled);
        // One thing less, one more, another thing or one moved: the full wait.
        Assert.True(Seen(lamp).Pending);
        Assert.True(Seen(lamp, hedge, seat).Pending);
        Assert.True(Seen(lamp, lamp).Pending);
        Assert.True(Seen(lamp, hedge with { Position = Spot }).Pending);
        // Another ward is not that one.
        var elsewhere = new YardChanges(last);
        elsewhere.Observe(Yard(Visit with { Ward = 5 }, lamp, hedge), TimeSpan.Zero);
        Assert.True(elsewhere.Pending);
    }

    [Fact]
    public void AnEmptyYardTakesTheFullWaitOnEveryVisit()
    {
        var last = new Dictionary<YardVisit, IReadOnlyList<YardRecord>>();
        for (var visit = 0; visit < 2; visit++)
        {
            var changes = new YardChanges(last);
            changes.Observe(Yard(Visit), TimeSpan.Zero);
            Assert.True(changes.Pending);
            changes.Observe(Yard(Visit), TimeSpan.FromSeconds(3));
            Assert.False(changes.Pending);
        }
    }

    [Fact]
    public void AListThatGrowsPastTheLastVisitsIsBuiltAgain()
    {
        YardRecord lamp = new(218, Spot, 0), hedge = new(286, Spot, 0), added = new(287, Spot, 0);
        var last = new Dictionary<YardVisit, IReadOnlyList<YardRecord>> { [Visit] = [lamp, hedge] };
        var changes = new YardChanges(last);
        YardSnapshot? At(double seconds, YardSnapshot? snapshot) => changes.Observe(snapshot, TimeSpan.FromSeconds(seconds));

        var part = Yard(Visit, lamp);
        var known = Yard(Visit, lamp, hedge);
        var grown = Yard(Visit, lamp, hedge, added);
        Assert.Same(part, At(0, part));
        Assert.True(changes.Pending);
        Assert.Same(known, At(0.2, known));
        Assert.False(changes.Pending);
        Assert.Null(At(0.4, grown));
        Assert.True(changes.Pending);
        Assert.Same(grown, At(3.4, grown));
        // The next visit compares with what stood last.
        Assert.Equal(3, last[Visit].Count);
        // Out of sight for a moment within the visit: the full wait, as ever.
        At(5, null);
        At(6, grown);
        Assert.True(changes.Pending);
    }

    [Fact]
    public void AWardBuiltFromAListThatMayStillGrowAnswersNoTripUntilItStands()
    {
        var floor = NavTestFiles.FloorPcb(0, 0, 64, 32, 0);
        using var maps = new NavMaps(new MapEnvironment
        {
            Files = _ => floor, Ground = Settings, Plan = new WorkerPlan(1, ThreadPriority.Normal, false),
        }) { Enabled = true };
        maps.Enter(new ZoneLayout
        {
            Territory = 340, OutdoorWard = true,
            Pieces = [new(PieceShape.Mesh, "street.pcb", Matrix4x4.Identity, 0, 0, ColliderOrigin.Terrain, 1)],
        }, Spot);
        maps.YardPending(true, visitKnown: false);
        maps.RefreshYard(Yard(Visit), Spot);
        Assert.True(maps.WaitSettled(Wait));
        Assert.Equal(NavStatus.NotReady, maps.Walkable(Spot, Spot + Vector3.UnitX).Status);
        Assert.Equal(NavStatus.NotReady, maps.YardReady(340, Spot, 1));

        maps.YardPending(false);
        Assert.Equal(NavStatus.Ready, maps.Walkable(Spot, Spot + Vector3.UnitX).Status);
        Assert.Equal(NavStatus.Ready, maps.YardReady(340, Spot, 1));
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

    [Theory]
    [InlineData(1.12f, 0f, 8f, true)]
    [InlineData(1.12f, 0f, 16f, true)]
    [InlineData(1.12f, 1.571f, 16f, true)]
    [InlineData(1.12f, 0.785f, 16f, true)]
    [InlineData(1.12f, 0.413f, 16f, true)]
    [InlineData(1.12f, 0.6f, 16.03125f, true)]
    [InlineData(1.12f, 2.410f, 15.828125f, true, 15.6875f)]
    [InlineData(1.8f, 0.413f, 16f, true)]
    [InlineData(0.90f, 0f, 16f, false)]
    [InlineData(0.95f, 0.785f, 16f, false)]
    [InlineData(0f, 0f, 8f, false)]
    public void WalkingThroughAGardenGateRequiresRoomForTheCharacter(float opening, float yaw, float z, bool passable, float x = 7.96875f)
    {
        var gate = new Vector3(x, 0, z);
        var world = Matrix4x4.CreateRotationY(yaw) * Matrix4x4.CreateTranslation(gate);
        var floor = NavTestFiles.FloorPcb(-2.25f, -32, 2.25f, 32, 0);
        using var maps = new NavMaps(new MapEnvironment
        {
            Files = _ => floor, Ground = Settings, Plan = new WorkerPlan(2, ThreadPriority.Normal, false),
        }) { Enabled = true };
        maps.Enter(new ZoneLayout
        {
            Territory = 340, OutdoorWard = true, Yard = GardenGate(opening, new YardRecord(342, gate, yaw)),
            Pieces = [new(PieceShape.Mesh, "street.pcb", world, 0, 0, ColliderOrigin.Terrain, 1)],
        }, gate);
        Assert.True(maps.WaitSettled(Wait));
        var outside = Vector3.Transform(new Vector3(1, 0, -20), world);
        var inside = Vector3.Transform(new Vector3(0, 0, 20), world);
        var walking = new NavRules { Links = GroundLinkUse.WalkOver };
        Assert.Equal(passable, maps.Ground!.FindPath(outside, inside, rules: walking).End == PathEnd.Complete);
        Assert.Equal(passable, maps.Ground.FindPath(inside, outside, rules: walking).End == PathEnd.Complete);
        if (!passable) return;

        Assert.True(Matrix4x4.Invert(world, out var local));
        foreach (var (outsideX, insideX) in new[] { (1f, 0f), (1.4f, 1.4f), (-1.4f, -1.4f), (1.6f, -1.6f) })
        {
            var a = Vector3.Transform(new Vector3(outsideX, 0, -5), world);
            var b = Vector3.Transform(new Vector3(insideX, 0, 5), world);
            CheckClearance(maps.Ground.FindPath(a, b, rules: walking));
            CheckClearance(maps.Ground.FindPath(b, a, rules: walking));
        }

        void CheckClearance(GroundPath path)
        {
            Assert.Equal(PathEnd.Complete, path.End);
            Assert.Empty(path.Links);
            for (var i = 1; i < path.Corners.Count; i++)
            {
                var a = Vector3.Transform(path.Corners[i - 1], local);
                var b = Vector3.Transform(path.Corners[i], local);
                // In this corridor the nearest jamb starts at half the opening and extends 0.25 either side in Z.
                var samples = Math.Max(1, (int)MathF.Ceiling(Vector3.Distance(a, b) / 0.01f));
                for (var n = 0; n <= samples; n++)
                {
                    var p = Vector3.Lerp(a, b, (float)n / samples);
                    var distance = new Vector2(MathF.Max(0, opening / 2 - MathF.Abs(p.X)),
                        MathF.Max(0, MathF.Abs(p.Z) - 0.25f)).Length();
                    Assert.True(distance >= GateRadius - 0.0001f, $"Only {distance:F4} yalms of clearance beside the gatepost.");
                }
            }
        }
    }

    [Theory]
    [InlineData(0f, 8.0625f, 1.55f)]
    [InlineData(0.413f, 16.03125f, 1.55f)]
    [InlineData(0f, 8.0625f, 1.425f)]
    public void WalkingAlongTheFrontOfAGatePreservesTheSidePassage(float yaw, float z, float width)
    {
        var gate = new Vector3(8, 0, z);
        var world = Matrix4x4.CreateRotationY(yaw) * Matrix4x4.CreateTranslation(gate);
        const float postEnd = 0.25f;
        var passage = NavTestFiles.FloorPcb(-4, -0.625f, 4, postEnd + width, 0);
        var room = NavTestFiles.FloorPcb(-2, -3, 2, 4, 0);
        LayoutPiece Floor(string file, float x, ulong key) => new(PieceShape.Mesh, file,
            Matrix4x4.CreateTranslation(x, 0, 0) * world, 0, 0, ColliderOrigin.Terrain, key);
        using var maps = new NavMaps(new MapEnvironment
        {
            Files = file => file == "passage.pcb" ? passage : room,
            Ground = Settings, Plan = new WorkerPlan(1, ThreadPriority.Normal, false),
        }) { Enabled = true };
        maps.Enter(new ZoneLayout
        {
            Territory = 340, OutdoorWard = true, Yard = GardenGate(1.12f, new YardRecord(342, gate, yaw)),
            Pieces = [Floor("room.pcb", -6, 1), Floor("passage.pcb", 0, 2), Floor("room.pcb", 6, 3)],
        }, gate);
        Assert.True(maps.WaitSettled(Wait));
        var middle = postEnd + width / 2;
        var a = Vector3.Transform(new Vector3(-6, 0, middle), world);
        var b = Vector3.Transform(new Vector3(6, 0, middle), world);
        var walking = new NavRules { Links = GroundLinkUse.WalkOver };
        foreach (var path in new[] { maps.Ground!.FindPath(a, b, rules: walking), maps.Ground.FindPath(b, a, rules: walking) })
        {
            Assert.Equal(PathEnd.Complete, path.End);
            Assert.Empty(path.Links);
        }
    }

    [Fact]
    public void ABlockedGateStillAllowsAWalkAroundItsPosts()
    {
        var floor = NavTestFiles.FloorPcb(0, 0, 16, 16, 0);
        using var maps = new NavMaps(new MapEnvironment
        {
            Files = _ => floor, Ground = Settings, Plan = new WorkerPlan(1, ThreadPriority.Normal, false),
        }) { Enabled = true };
        maps.Enter(new ZoneLayout
        {
            Territory = 340, OutdoorWard = true, Yard = GardenGate(0, new YardRecord(342, Spot, 0)),
            Pieces = [new(PieceShape.Mesh, "street.pcb", Matrix4x4.Identity, 0, 0, ColliderOrigin.Terrain, 1)],
        }, Spot);
        Assert.True(maps.WaitSettled(Wait));
        var path = maps.Ground!.FindPath(Spot - 4 * Vector3.UnitZ, Spot + 4 * Vector3.UnitZ,
            rules: new NavRules { Links = GroundLinkUse.WalkOver });
        Assert.Equal(PathEnd.Complete, path.End);
        Assert.Empty(path.Links);
        Assert.Contains(path.Corners, p => MathF.Abs(p.X - Spot.X) >= 2.5f + GateRadius - 0.01f);
        Assert.Null(maps.Ground.HeightAt(Spot.X + 1.25f, Spot.Z + 0.65f, 3f, within: 0.2f));
    }

    [Fact]
    public void MovingAnOverhangIntoTheGateClosesItAndRemovingTheGateRestoresTheSavedGround()
    {
        var store = new MemoryStore();
        var gate = new YardRecord(342, Spot, 0);
        var overhang = new YardRecord(218, Spot, 0);
        var floor = NavTestFiles.FloorPcb(5.75f, -32, 10.25f, 96, 0);
        using var maps = new NavMaps(new MapEnvironment
        {
            Files = _ => floor, Ground = Settings, Store = store, Plan = new WorkerPlan(2, ThreadPriority.Normal, false),
        }) { Enabled = true };
        maps.Enter(new ZoneLayout
        {
            Territory = 340, OutdoorWard = true, Yard = GardenGate(1.12f, gate),
            Pieces = [new(PieceShape.Mesh, "street.pcb", Matrix4x4.Identity, 0, 0, ColliderOrigin.Terrain, 1)],
        }, Spot);
        Assert.True(maps.WaitSettled(Wait));
        var ground = maps.Ground!;
        var coord = Settings.TileOf(Spot);
        var openTile = ground.Tile(coord)!;
        var saved = ZoneArchive.FromBytes(store.Files[340]).Tiles[coord].Fingerprint;
        Assert.NotEqual(saved, openTile.Fingerprint);
        var walking = new NavRules { Links = GroundLinkUse.WalkOver };
        bool CanCross() => ground.FindPath(Spot - 6 * Vector3.UnitZ, Spot + 6 * Vector3.UnitZ, rules: walking).End == PathEnd.Complete;
        Assert.True(CanCross());

        maps.RefreshYard(GardenGate(1.12f, gate, overhang with { Position = Spot + 64 * Vector3.UnitZ }), Spot);
        Assert.True(maps.WaitSettled(Wait));
        Assert.Same(openTile, ground.Tile(coord));
        maps.RefreshYard(GardenGate(1.12f, gate, overhang), Spot);
        Assert.True(maps.WaitSettled(Wait));
        Assert.False(CanCross());
        maps.RefreshYard(GardenGate(1.12f), Spot);
        Assert.True(maps.WaitSettled(Wait));
        Assert.True(CanCross());
        Assert.Equal(saved, ground.Tile(coord)!.Fingerprint);
        Assert.Equal(saved, ZoneArchive.FromBytes(store.Files[340]).Tiles[coord].Fingerprint);
    }

    private static YardSnapshot GardenGate(float opening, params YardRecord[] records)
    {
        var table = new YardTable();
        table.Rows.Add(342, 320); // Wooden Garden Gate
        YardPart Jamb(float side) => YardPart.Create(PieceShape.Box, "",
            Matrix4x4.CreateScale(1.25f, 1.5f, 0.25f) *
            Matrix4x4.CreateTranslation(side * (1.25f + opening / 2), 1.5f, 0), 0, ulong.MaxValue);
        table.Models.Add(320, [Jamb(-1), Jamb(1)]);
        table.Rows.Add(218, 204);
        table.Models.Add(204, [YardPart.Create(PieceShape.Box, "", Matrix4x4.CreateScale(2.6f, 0.25f, 0.5f) *
            Matrix4x4.CreateTranslation(0, 1.9f, 0), 0, ulong.MaxValue)]);
        return new(Visit, YardSnapshot.Fingerprint(Visit, records), records, table);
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
            // Building doesn't make it certain: the list may still be growing.
            Assert.Equal(NavStatus.NotReady, maps.YardReady(340, far, 1));
            maps.YardPending(false);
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
