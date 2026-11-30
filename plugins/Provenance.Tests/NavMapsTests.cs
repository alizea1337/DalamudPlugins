using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Air;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Maps;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

/// <summary>A store that keeps saved maps in memory.</summary>
internal sealed class MemoryStore : IMapStore
{
    public readonly ConcurrentDictionary<uint, byte[]> Files = new();
    public int Saves;

    public volatile bool Closed;

    public Stream? Open(uint territory) => Files.TryGetValue(territory, out var b) ? new MemoryStream(b, writable: false) : null;
    public void Save(uint territory, Action<Stream> write)
    {
        if (Closed) return;
        using var stream = new MemoryStream();
        write(stream);
        Files[territory] = stream.ToArray();
        Interlocked.Increment(ref Saves);
    }
    public void Clear() => Files.Clear();
    public (int Zones, long Bytes) Size() => (Files.Count, Files.Values.Sum(b => (long)b.Length));
    public void Close() => Closed = true;
}

/// <summary>
/// The map-building tests start builder threads of their own: they run alone, so they neither slow nor are slowed by
/// the tests that measure time or garbage.
/// </summary>
[CollectionDefinition("Map building", DisableParallelization = true)]
public sealed class MapBuildingCollection { }

/// <summary>
/// The zone's maps in game, without the game: a zone is entered (what it places, the files it reads), its tiles are
/// built round the character and then everywhere, saved, taken back from the saved file next time, and questions are
/// answered "not ready" until the tiles they need are built.
/// </summary>
[Collection("Map building")]
public class NavMapsTests
{
    private static readonly GroundSettings Small = GroundSettings.Game with { TileCells = 80 }; // tiles of 16 yalms
    private const string Folder = "bg/test/zone";
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(60);

    /// <summary>A floor of 64 by 64 yalms (16 tiles) and a rock file.</summary>
    private static Dictionary<string, byte[]> Files() => new()
    {
        [Folder + "/collision/list.pcb"] = NavTestFiles.TerrainList(1),
        [Folder + "/collision/tr0001.pcb"] = NavTestFiles.FloorPcb(0, 0, 64, 64, 0),
        ["bg/test/rock.pcb"] = NavTestFiles.Pcb(0x7004,
            (new Vector3(-1, 0, -1), new Vector3(1, 3, 1), new Vector3(1, 0, -1)),
            (new Vector3(-1, 0, -1), new Vector3(-1, 3, 1), new Vector3(1, 3, 1))),
    };

    private static ZoneLayout Zone(Vector3? rock = null, bool flight = false, bool saved = true, uint territory = 500) => new()
    {
        Territory = territory,
        TerrainFolders = new[] { Folder },
        Pieces = rock is { } at ? new[] { new LayoutPiece(PieceShape.Mesh, "bg/test/rock.pcb", Matrix4x4.CreateTranslation(at), 0, 0, ColliderOrigin.Part, 1) } : Array.Empty<LayoutPiece>(),
        Aetherytes = new[] { new Vector3(8, 0, 8) },
        Flight = flight,
        Saved = saved,
    };

    private sealed class Setup
    {
        public readonly MemoryStore Store = new();
        public readonly ConcurrentQueue<string> Log = new();
        public readonly ConcurrentQueue<TileCoord> Order = new();
        public ManualResetEventSlim? Gate;
        /// <summary>How many tiles a worker has come to (before the gate).</summary>
        public int Arrived;
        public Dictionary<string, byte[]> Files = NavMapsTests.Files();
        public AirSettings Air = new();
        /// <summary>How long each tile takes at least (to catch a visit half-way).</summary>
        public int TileMs;

        public NavMaps Maps(int workers = 2, NavFixTable? fixes = null)
        {
            // Each NavMaps closes its store when it is done (as the plugin does when it unloads); a reloaded plugin
            // gets a new one, as this one is opened again here.
            Store.Closed = false;
            var maps = new NavMaps(new MapEnvironment
            {
                Files = path => Files.TryGetValue(path, out var b) ? b : null,
                Store = Store,
                Fixes = fixes ?? NavFixTable.Empty,
                Ground = Small,
                Plan = new WorkerPlan(workers, ThreadPriority.Normal, false),
                Air = Air,
                Log = Log.Enqueue,
                BeforeTile = tile =>
                {
                    Interlocked.Increment(ref Arrived);
                    Gate?.Wait(Long);
                    if (TileMs > 0) Thread.Sleep(TileMs);
                    Order.Enqueue(tile);
                },
            });
            maps.Enabled = true;
            return maps;
        }
    }

    [Fact]
    public void AFreshZoneIsBuiltWholeSavedAndReady()
    {
        var setup = new Setup();
        using var maps = setup.Maps();
        maps.Enter(Zone(flight: true), new Vector3(8, 0, 8));
        Assert.True(maps.WaitSettled(Long));
        var progress = maps.Progress;
        Assert.Equal(MapPhase.Ready, progress.Phase);
        Assert.Equal(progress.TilesTotal, progress.TilesDone);
        Assert.True(progress.TilesTotal >= 16);
        Assert.Equal(FlightState.Ready, progress.Flight);
        Assert.Equal(progress.TilesTotal, maps.Counts.Built);
        Assert.Equal(0, maps.Counts.Loaded);
        var archive = ZoneArchive.FromBytes(setup.Store.Files[500]);
        Assert.Equal(progress.TilesTotal, archive.Tiles.Count);
        Assert.NotNull(archive.Flight);
    }

    [Fact]
    public void EnteringWithAFixReusesUnaffectedTilesAndRepairsTheSavedMap()
    {
        var setup = new Setup();
        var at = new Vector3(7, 0, 7);
        using (var before = setup.Maps())
        {
            before.Enter(Zone(), at);
            Assert.True(before.WaitSettled(Long));
            Assert.NotNull(before.Ground!.HeightAt(7, 7, 0));
        }
        const string table = """{"format":1,"builder":6,"zones":{"500":{"entries":[{"id":"closed","kind":"block","why":"The passage is closed","box":{"min":[3,-1,3],"max":[11,1,11]}}]}}}""";
        using var gate = new ManualResetEventSlim();
        setup.Gate = gate;
        setup.Arrived = 0;
        using var after = setup.Maps(fixes: NavFixTable.Read(table));
        after.Enter(Zone(), at);
        try
        {
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref setup.Arrived) > 0, Long));
            Assert.Empty(after.AppliedFixIds);
        }
        finally { gate.Set(); }
        Assert.True(after.WaitSettled(Long));
        Assert.True(after.Counts.Loaded > 0);
        Assert.True(after.Counts.Built > 0);
        Assert.Null(after.Ground!.HeightAt(7, 7, 0));
        Assert.Contains("closed", after.AppliedFixIds);
    }

    [Fact]
    public void TheTilesRoundTheCharacterAreBuiltFirst()
    {
        var setup = new Setup();
        using var maps = setup.Maps(workers: 1);
        maps.Enter(Zone(), new Vector3(56, 0, 56));
        Assert.True(maps.WaitSettled(Long));
        Assert.Equal(new TileCoord(3, 3), setup.Order.First());
    }

    [Theory]
    [InlineData("walk-over", true)]
    [InlineData("jump", false)]
    [InlineData("drop", false)]
    public async Task MountedTripsCanTakeTheCrossingWhileAPointOnlyWalkStillNeedsTheRamp(string type, bool usesRamp)
    {
        var table = NavFixTable.Read("""
            {"format":1,"builder":6,"zones":{"500":{"entries":[
            {"id":"gap","kind":"block","why":"Gap on this floor","box":{"min":[12,-1,-1],"max":[16,1,42]}},
            {"id":"across","kind":"link","why":"Verified crossing","type":"TYPE","from":[10,0.2,8],"to":[18,0,8],"both":false}
            ]}}}
            """.Replace("TYPE", type));
        var start = new Vector3(6, 0, 8);
        var goal = new Vector3(23, 0, 8);
        using var maps = new Setup().Maps(fixes: table);
        maps.Enter(Zone(), start);
        Assert.True(maps.WaitSettled(Long));
        var allLinks = await maps.FindPath(start, goal, Long);
        Assert.Single(allLinks.Value!.Links);
        var walk = await maps.FindWalkingPath(start, goal, Long);
        Assert.True(walk.Value!.IsComplete);
        Assert.Equal(usesRamp, walk.Value.Links.Count == 1);
        var plan = await TripPlanner.Plan(new NavTripMaps(maps),
            new(start, goal, 1, false, false, true, false, false), CancellationToken.None);
        Assert.Null(plan.Failure);
        Assert.All(plan.Legs.SelectMany(l => l.Points), p => Assert.True(p.Z < 12));
        if (usesRamp) Assert.Equal(LegKind.Walk, Assert.Single(plan.Legs).Kind);
        else
        {
            var crossing = Assert.Single(plan.Legs, l => l.Kind == LegKind.Crossing);
            Assert.Equal(type == "jump" ? LinkKind.Jump : LinkKind.Drop, crossing.Crossing!.Value.Kind);
            Assert.Equal(Assert.Single(allLinks.Value.Links).Link, crossing.Crossing.Value.Id);
        }
    }

    [Fact]
    public void TheSecondVisitTakesEveryTileFromTheSavedMap()
    {
        var setup = new Setup();
        using (var first = setup.Maps())
        {
            first.Enter(Zone(flight: true), new Vector3(8, 0, 8));
            Assert.True(first.WaitSettled(Long));
        }
        using var maps = setup.Maps();
        maps.Enter(Zone(flight: true), new Vector3(8, 0, 8));
        Assert.True(maps.WaitSettled(Long));
        Assert.Equal(MapPhase.Ready, maps.Progress.Phase);
        Assert.Equal(0, maps.Counts.Built);
        Assert.Equal(maps.Progress.TilesTotal, maps.Counts.Loaded);
        Assert.True(maps.Counts.FlightLoaded);
    }

    [Fact]
    public void AChangeInTheZoneRebuildsOnlyTheTilesItTouchesAndTheFlightMap()
    {
        var setup = new Setup();
        using (var first = setup.Maps())
        {
            first.Enter(Zone(rock: new Vector3(40, 0, 40), flight: true), new Vector3(8, 0, 8));
            Assert.True(first.WaitSettled(Long));
        }
        // The rock moves a little, as a patch might move it: only the tiles round it change.
        using var maps = setup.Maps();
        maps.Enter(Zone(rock: new Vector3(41, 0, 40), flight: true), new Vector3(8, 0, 8));
        Assert.True(maps.WaitSettled(Long));
        Assert.Equal(MapPhase.Ready, maps.Progress.Phase);
        Assert.InRange(maps.Counts.Built, 1, 9);
        Assert.Equal(maps.Progress.TilesTotal, maps.Counts.Built + maps.Counts.Loaded);
        Assert.False(maps.Counts.FlightLoaded);
        Assert.Equal(FlightState.Ready, maps.Progress.Flight);
    }

    [Fact]
    public void ADamagedSavedMapIsTurnedAwayAndBuiltAgain()
    {
        var setup = new Setup();
        using (var first = setup.Maps())
        {
            first.Enter(Zone(), new Vector3(8, 0, 8));
            Assert.True(first.WaitSettled(Long));
        }
        var bytes = setup.Store.Files[500];
        bytes[bytes.Length / 2] ^= 0x40;
        using var maps = setup.Maps();
        maps.Enter(Zone(), new Vector3(8, 0, 8));
        Assert.True(maps.WaitSettled(Long));
        Assert.Equal(MapPhase.Ready, maps.Progress.Phase);
        Assert.Equal(0, maps.Counts.Loaded);
        Assert.Contains(setup.Log, l => l.Contains("damaged") && l.Contains("500"));
        // And the new file is whole again.
        ZoneArchive.FromBytes(setup.Store.Files[500]);
    }

    [Fact]
    public void AHouseInsideIsNeverSaved()
    {
        var setup = new Setup();
        using var maps = setup.Maps();
        maps.Enter(Zone(saved: false), new Vector3(8, 0, 8));
        Assert.True(maps.WaitSettled(Long));
        Assert.Equal(MapPhase.Ready, maps.Progress.Phase);
        Assert.Empty(setup.Store.Files);
    }

    [Fact]
    public void AZoneWithNothingToStandOnIsNotMapped()
    {
        var setup = new Setup();
        setup.Files.Remove(Folder + "/collision/list.pcb");
        using var maps = setup.Maps();
        maps.Enter(Zone(), new Vector3(8, 0, 8));
        Assert.True(maps.WaitSettled(Long));
        Assert.Equal(MapPhase.NotMapped, maps.Progress.Phase);
        Assert.Equal(NavStatus.NotMapped, maps.Nearest(new Vector3(8, 0, 8), 2, 2).Status);
    }

    [Fact]
    public void AQuestionBeforeItsTilesAreBuiltIsNotReadyAndThoseTilesGoFirst()
    {
        var setup = new Setup { Gate = new ManualResetEventSlim(false) };
        using var maps = setup.Maps(workers: 1);
        maps.Enter(Zone(), new Vector3(8, 0, 8));
        // Wait until the zone is read and the one worker waits at the gate with its first tile.
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref setup.Arrived) == 1, Long));
        var far = new Vector3(56, 0, 56);
        Assert.Equal(NavStatus.NotReady, maps.Nearest(far, 1, 2).Status);
        setup.Gate.Set();
        Assert.True(maps.WaitSettled(Long));
        // The first tile was already taken; the one the question needed came next.
        Assert.Equal(new TileCoord(3, 3), setup.Order.Skip(1).First());
        var answer = maps.Nearest(far, 1, 2);
        Assert.Equal(NavStatus.Ready, answer.Status);
        Assert.NotNull(answer.Value);
    }

    [Fact]
    public async Task APathWaitsForItsTilesWithinTheBound()
    {
        var setup = new Setup();
        using var maps = setup.Maps();
        maps.Enter(Zone(), new Vector3(8, 0, 8));
        var answer = await maps.FindPath(new Vector3(8, 0, 8), new Vector3(56, 0, 56), Long);
        Assert.Equal(NavStatus.Ready, answer.Status);
        Assert.True(answer.Value!.IsComplete);
        Assert.Same(answer.Value.Corners, maps.LastPath!.Points);
    }

    [Fact]
    public async Task AWaitThatRunsOutAnswersNotReady()
    {
        var setup = new Setup { Gate = new ManualResetEventSlim(false) };
        using var maps = setup.Maps(workers: 1);
        maps.Enter(Zone(), new Vector3(8, 0, 8));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var answer = await maps.FindPath(new Vector3(8, 0, 8), new Vector3(56, 0, 56), TimeSpan.FromMilliseconds(300));
        Assert.Equal(NavStatus.NotReady, answer.Status);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10));
        setup.Gate.Set();
    }

    [Fact]
    public async Task FlyingWhereNobodyFliesSaysSo()
    {
        var setup = new Setup();
        using var maps = setup.Maps();
        maps.Enter(Zone(flight: false), new Vector3(8, 0, 8));
        Assert.True(maps.WaitSettled(Long));
        Assert.Equal(FlightState.NotHere, maps.Progress.Flight);
        var answer = await maps.FlyPath(new Vector3(8, 5, 8), new Vector3(50, 5, 50), AirMode.Fly, Long);
        Assert.Equal(NavStatus.NoFlightHere, answer.Status);
    }

    [Fact]
    public async Task AFlightPathComesFromTheFlightMap()
    {
        var setup = new Setup();
        using var maps = setup.Maps();
        maps.Enter(Zone(flight: true), new Vector3(8, 0, 8));
        var answer = await maps.FlyPath(new Vector3(8, 5, 8), new Vector3(50, 5, 50), AirMode.Fly, Long);
        Assert.Equal(NavStatus.Ready, answer.Status);
        Assert.True(answer.Value!.Complete);
    }

    [Fact]
    public async Task AnAetheryteOnADeckKeepsTheAirAboveIt()
    {
        // The crystal stands on the roof of a closed room. From inside the crystal the room is
        // closer than the clear air beside it, but reaching the room would cross the deck.
        static LayoutPiece Box(Vector3 centre, Vector3 halfSize) => new(PieceShape.Box, "",
            Matrix4x4.CreateScale(halfSize) * Matrix4x4.CreateTranslation(centre), 0, 0, ColliderOrigin.Part, 0);
        var layout = new ZoneLayout
        {
            Territory = 500,
            Flight = true,
            TerrainFolders = new[] { Folder },
            Pieces = new[]
            {
                Box(new(32, 10, 32), new(20, 0.25f, 20)),
                Box(new(12, 5, 32), new(1, 5, 20)), Box(new(52, 5, 32), new(1, 5, 20)),
                Box(new(32, 5, 12), new(20, 5, 1)), Box(new(32, 5, 52), new(20, 5, 1)),
                Box(new(32, 18, 32), new(2, 7.75f, 2)),
            },
            Aetherytes = new[] { new Vector3(32, 10.8f, 32) },
        };
        using var maps = new Setup().Maps();
        maps.Enter(layout, new Vector3(20, 14, 22));
        Assert.True(maps.WaitSettled(Long));

        var above = await maps.FlyPath(new(20, 14, 22), new(44, 14, 22), AirMode.Fly, Long);
        var below = await maps.FlyPath(new(20, 5, 22), new(44, 5, 22), AirMode.Fly, Long);
        Assert.True(above.Value!.Complete, above.Value.Reason.ToString());
        Assert.Equal(AirReason.StartNotFree, below.Value!.Reason);
    }

    [Fact]
    public void LeavingTheZoneStopsTheBuildAndSavesWhatWasBuilt()
    {
        var setup = new Setup { Gate = new ManualResetEventSlim(false) };
        using var maps = setup.Maps(workers: 1);
        maps.Enter(Zone(), new Vector3(8, 0, 8));
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref setup.Arrived) == 1, Long));
        maps.Leave();
        setup.Gate.Set();
        Assert.True(maps.WaitSettled(Long));
        Assert.Equal(MapPhase.Waiting, maps.Progress.Phase);
        // The tile under way was finished and saved; nothing after it was started.
        Assert.Single(setup.Order);
        Assert.Single(ZoneArchive.FromBytes(setup.Store.Files[500]).Tiles);
    }

    [Fact]
    public void SwitchedOffNothingIsBuiltAndQuestionsSaySo()
    {
        var setup = new Setup();
        using var maps = setup.Maps();
        maps.Enabled = false;
        maps.Enter(Zone(), new Vector3(8, 0, 8));
        Assert.True(maps.WaitSettled(Long));
        Assert.Equal(MapPhase.Off, maps.Progress.Phase);
        Assert.Equal(NavStatus.Off, maps.Nearest(new Vector3(8, 0, 8), 2, 2).Status);
        Assert.Empty(setup.Order);
    }

    [Fact]
    public void ASwitchedColliderKeepsTheReadyTilesAnsweringWhileTheChangedOnesAreBuilt()
    {
        var setup = new Setup();
        using var maps = setup.Maps(workers: 1);
        maps.Enter(Zone(rock: new Vector3(40, 0, 40), flight: true), new Vector3(8, 0, 8));
        Assert.True(maps.WaitSettled(Long));
        Assert.Equal(MapPhase.Ready, maps.Progress.Phase);

        // The rock moves (a quest step switched it): the builder is held, yet the rest of the map answers.
        setup.Gate = new ManualResetEventSlim(false);
        maps.Refresh(Zone(rock: new Vector3(41, 0, 40), flight: true), new Vector3(8, 0, 8));
        for (var i = 0; i < 20; i++)
        {
            Assert.Equal(NavStatus.Ready, maps.Nearest(new Vector3(8, 0, 8), 1, 2).Status);
            Assert.NotEqual(MapPhase.Reading, maps.Progress.Phase);
            Thread.Sleep(10);
        }
        setup.Gate.Set();
        Assert.True(maps.WaitSettled(Long));
        Assert.Equal(MapPhase.Ready, maps.Progress.Phase);
        Assert.InRange(maps.Counts.Built, 1, 9);
        Assert.Equal(FlightState.Ready, maps.Progress.Flight);
        Assert.Equal(maps.Progress.TilesTotal, ZoneArchive.FromBytes(setup.Store.Files[500]).Tiles.Count);
    }

    [Fact]
    public void ARefreshWithNothingChangedBuildsNothing()
    {
        var setup = new Setup();
        using var maps = setup.Maps();
        maps.Enter(Zone(flight: true), new Vector3(8, 0, 8));
        Assert.True(maps.WaitSettled(Long));
        var worked = setup.Order.Count;
        maps.Refresh(Zone(flight: true), new Vector3(8, 0, 8));
        Assert.True(maps.WaitSettled(Long));
        Assert.Equal(MapPhase.Ready, maps.Progress.Phase);
        Assert.Equal(0, maps.Counts.Built);
        Assert.Equal(worked, setup.Order.Count);
        Assert.Equal(FlightState.Ready, maps.Progress.Flight);
    }

    [Fact]
    public void UnloadingSavesNothingAndWaitsAtMostASecond()
    {
        var setup = new Setup { Gate = new ManualResetEventSlim(false) };
        var maps = setup.Maps(workers: 1);
        maps.Enter(Zone(), new Vector3(8, 0, 8));
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref setup.Arrived) == 1, Long));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        // A builder is stuck at the gate: unloading doesn't wait for it beyond its second.
        maps.Dispose();
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"unloading took {clock.Elapsed}");
        setup.Gate.Set();
        Thread.Sleep(300);
        Assert.Empty(setup.Store.Files);
        Assert.Equal(0, setup.Store.Saves);
    }

    [Fact]
    public void AVisitThatHasSavedIsLetGo()
    {
        var setup = new Setup();
        using var maps = setup.Maps();
        maps.Enter(Zone(territory: 500), new Vector3(8, 0, 8));
        maps.Enter(Zone(territory: 501), new Vector3(8, 0, 8));
        maps.Enter(Zone(territory: 502), new Vector3(8, 0, 8));
        Assert.True(maps.WaitSettled(Long));
        Assert.True(SpinWait.SpinUntil(() => maps.Stopping == 0, Long), $"{maps.Stopping} visits still held");
        // Switched off, the zone left: nothing is held either.
        maps.Enabled = false;
        Assert.True(maps.WaitSettled(Long));
        Assert.True(SpinWait.SpinUntil(() => maps.Stopping == 0, Long));
    }

    [Fact]
    public async Task AJumpOnSavedTilesIsUsableAgainOnTheNextVisit()
    {
        var setup = new Setup();
        setup.Files[Folder + "/collision/list.pcb"] = NavTestFiles.TerrainList(1, 2);
        setup.Files[Folder + "/collision/tr0001.pcb"] = NavTestFiles.FloorPcb(1, 2, 15, 14, 0);
        setup.Files[Folder + "/collision/tr0002.pcb"] = NavTestFiles.FloorPcb(17, 2, 31, 14, 0);
        var from = new Vector3(5, 0, 8);
        var to = new Vector3(25, 0, 8);
        var request = new TripRequest(from, to, 1, false, false, false, false, false);
        using var maps = setup.Maps();
        Task<TripPlan> Plan() => TripPlanner.Plan(new NavTripMaps(maps), request, CancellationToken.None);
        maps.Enter(Zone(), from);
        Assert.True(maps.WaitSettled(Long));
        var cold = await Plan();
        Assert.Null(cold.Failure);
        var crossing = Assert.Single(cold.Legs, leg => leg.Kind == LegKind.Crossing).Crossing!.Value;
        Assert.Equal(LinkKind.Jump, crossing.Kind);

        var pointsOnly = await maps.FindWalkingPath(from, to, Long);
        Assert.False(pointsOnly.Value!.IsComplete);
        maps.RejectGroundLink(500, crossing.Id);
        Assert.DoesNotContain((await Plan()).Legs, leg => leg.Crossing?.Id == crossing.Id);

        maps.Leave();
        maps.Enter(Zone(), from);
        Assert.True(maps.WaitSettled(Long));
        Assert.Equal(0, maps.Counts.Built);
        var warm = await Plan();
        Assert.Null(warm.Failure);
        Assert.Equal(crossing, Assert.Single(warm.Legs, leg => leg.Kind == LegKind.Crossing).Crossing);
    }

    [Fact]
    public void AZoneEnteredAgainReadsWhatThePreviousVisitSaved()
    {
        var setup = new Setup { TileMs = 20 };
        using var maps = setup.Maps(workers: 1);
        maps.Enter(Zone(), new Vector3(8, 0, 8));
        Assert.True(SpinWait.SpinUntil(() => maps.Progress.TilesDone >= 4, Long));
        // Read again right away (colliders switched, say): the previous visit is still saving what it built.
        maps.Enter(Zone(), new Vector3(8, 0, 8));
        setup.TileMs = 0;
        Assert.True(maps.WaitSettled(Long));
        Assert.Equal(MapPhase.Ready, maps.Progress.Phase);
        Assert.True(maps.Counts.Loaded >= 4, $"only {maps.Counts.Loaded} tiles came from the first visit");
        Assert.Equal(maps.Progress.TilesTotal, ZoneArchive.FromBytes(setup.Store.Files[500]).Tiles.Count);
    }

    [Fact]
    public async Task AFlightMapThatFailedSaysSoApartFromNobodyFliesHere()
    {
        // Settings the flight builder turns away: the flight map fails, the ground doesn't.
        var setup = new Setup { Air = new AirSettings { Cell = 0 } };
        using var maps = setup.Maps();
        maps.Enter(Zone(flight: true), new Vector3(8, 0, 8));
        Assert.True(maps.WaitSettled(Long));
        Assert.Equal(FlightState.Failed, maps.Progress.Flight);
        var answer = await maps.FlyPath(new Vector3(8, 5, 8), new Vector3(50, 5, 50), AirMode.Fly, Long);
        Assert.Equal(NavStatus.NoFlightMap, answer.Status);
    }

    [Fact]
    public void AFlightBuildThatIsNoLongerWantedStops()
    {
        var scene = new ZoneScene.Builder().Floor(0, 0, 60, 60, 0).Build();
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => AirMapBuilder.Build(scene, null, null, out _, cancel: stop.Token));
    }

    [Fact]
    public async Task ClearingTheSavedMapsBuildsTheZoneAgain()
    {
        var setup = new Setup();
        using var maps = setup.Maps();
        maps.Enter(Zone(), new Vector3(8, 0, 8));
        Assert.True(maps.WaitSettled(Long));
        setup.Store.Files[777] = new byte[] { 1 };
        await maps.ClearSaved().WaitAsync(Long);
        Assert.True(maps.WaitSettled(Long));
        Assert.False(setup.Store.Files.ContainsKey(777));
        Assert.Equal(MapPhase.Ready, maps.Progress.Phase);
        Assert.Equal(maps.Progress.TilesTotal, maps.Counts.Built);
        Assert.Equal(0, maps.Counts.Loaded);
    }

    [Fact]
    public void AnswersAreReadyOnceTheMapIs()
    {
        var setup = new Setup();
        using var maps = setup.Maps();
        maps.Enter(Zone(), new Vector3(8, 0, 8));
        Assert.True(maps.WaitSettled(Long));
        Assert.Equal(NavStatus.Ready, maps.Walkable(new Vector3(4, 0, 4), new Vector3(60, 0, 60)).Status);
        Assert.True(maps.Walkable(new Vector3(4, 0, 4), new Vector3(60, 0, 60)).Value);
        var height = maps.HeightAt(30, 30, 1);
        Assert.Equal(NavStatus.Ready, height.Status);
        Assert.NotNull(height.Value);
        Assert.InRange(height.Value!.Value, -0.3f, 0.3f);
    }
}

/// <summary>Where saved maps live on disk: one file per zone, written whole or not at all.</summary>
public class NavFolderStoreTests
{
    private static byte[] Read(Stream? stream)
    {
        Assert.NotNull(stream);
        using (stream) { using var copy = new MemoryStream(); stream!.CopyTo(copy); return copy.ToArray(); }
    }

    [Fact]
    public void SavedReadSizedAndCleared()
    {
        var folder = Path.Combine(Path.GetTempPath(), "prov-maps-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new FolderMapStore(folder);
            Assert.Null(store.Open(1));
            store.Save(1, s => s.Write(new byte[] { 1, 2, 3 }));
            store.Save(2, s => s.Write(new byte[10]));
            store.Save(1, s => s.Write(new byte[] { 4, 5 }));
            Assert.Equal(new byte[] { 4, 5 }, Read(store.Open(1)));
            Assert.Equal((2, 12L), store.Size());
            Assert.Empty(Directory.GetFiles(folder, "*.tmp"));
            // Sizes are kept, not read from the disk each time: a store opened on the same folder finds them too.
            Assert.Equal((2, 12L), new FolderMapStore(folder).Size());
            store.Clear();
            Assert.Equal((0, 0L), store.Size());
            Assert.Empty(Directory.GetFiles(folder));
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void ASaveThatFailsLeavesTheOldFileAndNoTemporaryOne()
    {
        var folder = Path.Combine(Path.GetTempPath(), "prov-maps-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new FolderMapStore(folder);
            store.Save(1, s => s.Write(new byte[] { 7 }));
            Assert.Throws<InvalidOperationException>(() => store.Save(1, s => { s.Write(new byte[] { 8, 8 }); throw new InvalidOperationException("cut short"); }));
            Assert.Equal(new byte[] { 7 }, Read(store.Open(1)));
            Assert.Empty(Directory.GetFiles(folder, "*.tmp"));
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void AfterClosingNothingIsSaved()
    {
        var folder = Path.Combine(Path.GetTempPath(), "prov-maps-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new FolderMapStore(folder);
            store.Close();
            store.Save(1, s => s.Write(new byte[] { 1 }));
            Assert.Null(store.Open(1));
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void TwoStoresOnOneFolderNeverWriteTheSameTemporaryFile()
    {
        var folder = Path.Combine(Path.GetTempPath(), "prov-maps-" + Guid.NewGuid().ToString("N"));
        try
        {
            var a = new FolderMapStore(folder);
            var b = new FolderMapStore(folder);
            var names = new List<string>();
            a.Save(1, s => { names.Add(((FileStream)s).Name); b.Save(1, t => { names.Add(((FileStream)t).Name); t.Write(new byte[] { 2 }); }); s.Write(new byte[] { 1 }); });
            Assert.Equal(2, names.Distinct().Count());
            Assert.Single(Read(a.Open(1)));
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }
}

/// <summary>Where a flight map is made: where people can fly, never in the Cosmic Exploration zones.</summary>
public class NavFlightRuleTests
{
    [Theory]
    [InlineData(1237u, 60u, 0u, false)] // Sinus Ardorum
    [InlineData(1291u, 60u, 0u, false)] // Phaenna
    [InlineData(1310u, 60u, 0u, false)] // Oizys
    [InlineData(1319u, 60u, 0u, false)] // Auxesia
    [InlineData(398u, 1u, 21u, true)]   // the Dravanian Forelands: aether currents
    [InlineData(129u, 0u, 0u, false)]   // Limsa Lominsa Lower Decks: a city
    [InlineData(901u, 47u, 0u, true)]   // the Diadem
    public void FlightMapsOnlyWherePeopleFly(uint territory, uint intendedUse, uint aetherCurrents, bool flight)
    {
        Assert.True(territory > 0);
        Assert.Equal(flight, FlightRule.HasFlightMap(intendedUse, aetherCurrents));
    }
}
