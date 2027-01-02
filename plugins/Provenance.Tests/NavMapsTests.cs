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

    /// <summary>Called before each map is written, with the zone: a test holds the write here or makes it fail.</summary>
    public Action<uint>? Saving;

    public Stream? Open(uint territory) => Files.TryGetValue(territory, out var b) ? new MemoryStream(b, writable: false) : null;
    public void Save(uint territory, Action<Stream> write)
    {
        if (Closed) return;
        Saving?.Invoke(territory);
        using var stream = new MemoryStream();
        write(stream);
        Files[territory] = stream.ToArray();
        Interlocked.Increment(ref Saves);
    }
    /// <summary>Holds <see cref="Clear"/> until set (to catch a visit started while the maps are being cleared).</summary>
    public ManualResetEventSlim? ClearGate;
    public int Clear()
    {
        ClearGate?.Wait(TimeSpan.FromSeconds(10));
        Files.Clear();
        return 0;
    }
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
        /// <summary>A tile whose work throws (as when the map can't take it).</summary>
        public TileCoord? Fail;
        /// <summary>Called with each game file's path before it is read: a test holds the read here or makes it fail.</summary>
        public Action<string>? Reading;
        /// <summary>Called between the flight map and its small columns.</summary>
        public Action? SmallColumns;
        /// <summary>Only this tile waits at <see cref="Gate"/> (null: every tile does).</summary>
        public TileCoord? Held;

        public NavMaps Maps(int workers = 2, NavFixTable? fixes = null, Func<uint, StuckRouteCosts?>? learned = null)
        {
            // Each NavMaps closes its store when it is done (as the plugin does when it unloads); a reloaded plugin
            // gets a new one, as this one is opened again here.
            Store.Closed = false;
            var maps = new NavMaps(new MapEnvironment
            {
                Files = path =>
                {
                    Reading?.Invoke(path);
                    return Files.TryGetValue(path, out var b) ? b : null;
                },
                Store = Store,
                Fixes = fixes ?? NavFixTable.Empty,
                LearnedCosts = learned,
                Ground = Small,
                Plan = new WorkerPlan(workers, ThreadPriority.Normal, false),
                Air = Air,
                Log = Log.Enqueue,
                BeforeSmallColumns = () => SmallColumns?.Invoke(),
                BeforeTile = tile =>
                {
                    Interlocked.Increment(ref Arrived);
                    if (Held == null || Held == tile) Gate?.Wait(Long);
                    if (TileMs > 0) Thread.Sleep(TileMs);
                    if (tile == Fail) throw new InvalidOperationException("made to fail");
                    Order.Enqueue(tile);
                },
            });
            maps.Enabled = true;
            return maps;
        }
    }

    [Fact]
    public async Task ATurnRespectsShippedCostsAndLearnedHeadingsFromTheTripsGroundSearch()
    {
        var fixes = NavFixTable.Read("""
            {"format":1,"builder":6,"zones":{"500":{"entries":[
            {"id":"rough","kind":"cost","why":"Difficult ground","factor":2,"box":{"min":[8,-1,6],"max":[10,1,10]}}
            ]}}}
            """);
        var observations = new LearnedStuck();
        observations.Fail(500, new(26, 0, 8), MathF.PI / 2, StuckCause.BlockedWhereOpen, 1);
        var snapshots = 0;
        using var maps = new Setup().Maps(fixes: fixes, learned: zone =>
        {
            Interlocked.Increment(ref snapshots);
            return new StuckRouteCosts(observations.For(zone, 1), 1);
        });
        var from = new Vector3(20, 0, 8);
        var to = new Vector3(30, 0, 8);
        maps.Enter(Zone(), from);
        Assert.True(maps.WaitSettled(Long));
        var trip = new NavTripMaps(maps);
        Assert.Equal(0, snapshots); // Constructed on the framework thread.
        Assert.True((await trip.Walk(from, to, CancellationToken.None)).Value!.IsComplete);
        Assert.True((await trip.WalkOnFloor(from, to, CancellationToken.None)).Value!.IsComplete);

        Assert.False(trip.GroundTurnClear(from, to));
        Assert.True(trip.GroundTurnClear(to, from));
        Assert.False(trip.GroundTurnClear(new(6, 0, 8), new(12, 0, 8)));
        Assert.True(trip.GroundTurnClear(new(6, 0, 12), new(12, 0, 12)));
        Assert.Equal(1, snapshots);
    }

    [Fact]
    public void ATurnCanOnlyUseTheMapsFromItsOwnVisit()
    {
        var from = new Vector3(8, 0, 8);
        var to = new Vector3(24, 0, 8);
        var up = Vector3.UnitY * 6;
        using var maps = new Setup().Maps();
        maps.Enter(Zone(flight: true), from);
        Assert.True(maps.WaitSettled(Long));
        var trip = new NavTripMaps(maps);
        Assert.True(trip.GroundTurnClear(from, to));
        var height = trip.WalkHeight(from, to + up);
        Assert.NotNull(height);
        Assert.InRange(height.Value, -.5f, .5f);
        Assert.Equal(height, new LoadedTripMaps(maps.Ground!, null, ZoneFixes.Empty).WalkHeight(from, to + up));
        Assert.False(trip.GroundTurnClear(from, to + up));
        Assert.True(trip.AirTurnClear(from + up, to + up));
        Assert.False(trip.AirTurnClear(from, to + up)); // Starts below the free air.

        maps.Leave();
        Assert.Null(trip.WalkHeight(from, to));
        Assert.False(trip.GroundTurnClear(from, to));
        Assert.False(trip.AirTurnClear(from + up, to + up));
        maps.Enter(Zone(flight: true), from);
        Assert.True(maps.WaitSettled(Long));
        Assert.False(trip.GroundTurnClear(from, to));
        Assert.False(trip.AirTurnClear(from + up, to + up));
        var next = new NavTripMaps(maps);
        Assert.Null(trip.WalkHeight(from, to));
        Assert.Equal(height, next.WalkHeight(from, to));
        Assert.True(next.GroundTurnClear(from, to));
        Assert.True(next.AirTurnClear(from + up, to + up));
    }

    [Fact]
    public void ATurnChecksTheWholeClosedGateAtGroundAndFlightClearance()
    {
        var setup = new Setup();
        const string gateMesh = "bg/test/gate.pcb";
        // The posts leave a gap in both maps. The active quest gate spans that gap, above the walker's feet.
        setup.Files[gateMesh] = NavTestFiles.Pcb(0x7004,
            (new(16, 1.75f, 4), new(16, 4, 4), new(16, 1.75f, 6)),
            (new(16, 1.75f, 20), new(16, 4, 20), new(16, 1.75f, 22)));
        var zone = Zone(flight: true) with
        {
            Pieces = [new(PieceShape.Mesh, gateMesh, Matrix4x4.Identity, 0, 0, ColliderOrigin.Part, 7)],
            QuestGatePieces = new HashSet<ulong> { 7 },
        };
        var from = new Vector3(6, 0, 14);
        var to = new Vector3(26, 0, 14);
        var low = Vector3.UnitY * 5;
        using var maps = setup.Maps();
        maps.Enter(zone, from);
        Assert.True(maps.WaitSettled(Long));
        Assert.True(maps.Ground!.GroundTurnClear(from, to));
        Assert.True(maps.Air!.Clear(from + low, to + low));

        var trip = new NavTripMaps(maps);
        Assert.False(trip.GroundTurnClear(from, to));
        var floor = Assert.IsType<float>(maps.Ground.HeightAt(from.X, from.Z, from.Y));
        var below = new Vector3(from.X, floor - 0.55f, from.Z);
        var endBelow = to with { Y = below.Y };
        Assert.True(maps.Ground.GroundTurnClear(below, endBelow));
        Assert.False(trip.GroundTurnClear(below, endBelow));
        Assert.False(trip.AirTurnClear(from + low, to + low));
        Assert.True(trip.GroundTurnClear(from + Vector3.UnitZ * 14, to + Vector3.UnitZ * 14));
        Assert.True(trip.AirTurnClear(from + Vector3.UnitY * 8, to + Vector3.UnitY * 8));
    }

    [Theory]
    [InlineData(8, false, false)]  // Gate, above the line between the feet.
    [InlineData(18, false, false)] // Shipped cost at the crest.
    [InlineData(28, false, true)]  // Learned failure going east.
    [InlineData(35, true, true)]   // Open in both directions.
    public void AGroundTurnChecksGatesAndCostsOnTheCrestBetweenItsEndpoints(int z, bool east, bool west)
    {
        var setup = new Setup();
        var terrain = new List<(Vector3, Vector3, Vector3)>();
        var profile = new (float X, float Y)[] { (0, 0), (8, 0), (16, 3), (24, 0), (32, 0) };
        for (var i = 1; i < profile.Length; i++)
        {
            var (x0, y0) = profile[i - 1];
            var (x1, y1) = profile[i];
            terrain.Add((new(x0, y0, 0), new(x1, y1, 40), new(x1, y1, 0)));
            terrain.Add((new(x0, y0, 0), new(x0, y0, 40), new(x1, y1, 40)));
        }
        setup.Files[Folder + "/collision/tr0001.pcb"] = NavTestFiles.Pcb(0x7004, terrain.ToArray());
        const string gateMesh = "bg/test/crest-gate.pcb";
        setup.Files[gateMesh] = NavTestFiles.Pcb(0x7004,
            (new(16, 4.5f, 4), new(16, 6, 4), new(16, 4.5f, 5)),
            (new(16, 4.5f, 11), new(16, 6, 11), new(16, 4.5f, 12)));
        var zone = Zone() with
        {
            Pieces = [new(PieceShape.Mesh, gateMesh, Matrix4x4.Identity, 0, 0, ColliderOrigin.Part, 7)],
            QuestGatePieces = new HashSet<ulong> { 7 },
        };
        var fixes = NavFixTable.Read("""
            {"format":1,"builder":6,"zones":{"500":{"entries":[
            {"id":"crest","kind":"cost","why":"Difficult ground","factor":2,"box":{"min":[15,2.5,17],"max":[17,3.8,19]}}
            ]}}}
            """);
        var observations = new LearnedStuck();
        observations.Fail(500, new(16, 3, 28), MathF.PI / 2, StuckCause.BlockedWhereOpen, 1);
        using var maps = setup.Maps(fixes: fixes, learned: id => new StuckRouteCosts(observations.For(id, 1), 1));
        maps.Enter(zone, new(6, 0, 8));
        Assert.True(maps.WaitSettled(Long));
        var trip = new NavTripMaps(maps);
        var start = new Vector3(6, 0.2f, z);
        var end = new Vector3(26, 0.2f, z);
        Assert.True(maps.Ground!.GroundTurnClear(start, end));
        Assert.InRange(maps.Ground.HeightAt(16, z, 3) ?? float.NaN, 2.5f, 3.8f);
        Assert.Equal(east, trip.GroundTurnClear(start, end));
        Assert.Equal(west, trip.GroundTurnClear(end, start));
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

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task A_late_gate_resolution_or_replacement_validates_the_ward_after_ten_reads(bool global, bool replaced)
    {
        using var maps = new Setup().Maps();
        var reads = new WardGateReads();
        var ward = new YardVisit(500, 1, 1);
        var source = new PlotGateSource(global, 77, "old plot");
        maps.ObserveWard(reads, ward);
        reads.Missing(TimeSpan.Zero, source);
        maps.Leave(ward.Territory);
        reads.ObserveHash(42);
        for (int i = 0; i < 10; i++)
            Assert.True(reads.Retry(TimeSpan.FromSeconds(45 + i * 30), _ => throw new Exception()));
        Assert.False(reads.Retry(TimeSpan.FromSeconds(345), _ => GateLookup.Unreadable));
        var from = new Vector3(8, 0, 8);
        var to = new Vector3(20, 0, 8);
        const string reason = "The map for this ward is unavailable: a plot gate couldn't be located.";
        Assert.Equal(reason, maps.ReadinessProblem);
        Assert.Equal(RouteCoverage.Unavailable, maps.RouteCoverageFor(ward.Territory, from, to));
        maps.ObserveWard(reads, null);
        Assert.Equal(NavStatus.NotReady, maps.Nearest(from, 2, 2).Status);
        Assert.Equal(RouteCoverage.Unverified, maps.RouteCoverageFor(ward.Territory, from, to));
        Assert.Equal(reason, maps.ReadinessProblem);
        maps.ObserveWard(reads, ward);
        var plan = await TripPlanner.Plan(new NavTripMaps(maps), new(from, to, 1, false, false, false, false, false), default);
        Assert.Equal(reason, plan.Failure);
        Assert.False(reads.Retry(TimeSpan.FromSeconds(346), _ => throw new Exception()));
        Assert.True(reads.Retry(TimeSpan.FromSeconds(350), gate =>
        {
            Assert.Equal(source, gate);
            return replaced ? GateLookup.Changed : GateLookup.Placed;
        }));
        Assert.Equal(NavStatus.WardUnavailable, maps.Nearest(from, 2, 2).Status);
        var next = new PlotGateSource(!global, 88, "another plot");
        reads.Missing(TimeSpan.FromSeconds(350), next);
        Assert.True(reads.Retry(TimeSpan.FromSeconds(355), gate =>
        {
            Assert.Equal(next, gate);
            return GateLookup.Placed;
        }));
        reads.Mapped();
        maps.Enter(Zone() with { OutdoorWard = true, Yard = new YardSnapshot(ward, 1, [], new YardTable()) }, from);
        Assert.True(maps.WaitSettled(Long));
        Assert.Null(maps.ReadinessProblem);
        Assert.True((await maps.FindPath(from, to, Long)).Value!.IsComplete);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_gate_without_a_location_withholds_routes_until_another_ward_is_read(bool refresh)
    {
        using var maps = new Setup().Maps();
        var gates = new WardGateReads();
        var ward = new YardVisit(500, 1, 1);
        var from = new Vector3(8, 0, 8);
        var to = new Vector3(20, 0, 8);
        ZoneLayout Ward(YardVisit visit) => Zone() with { OutdoorWard = true, Yard = new YardSnapshot(visit, 1, [], new YardTable()) };
        gates.Enter(ward);
        if (refresh)
        {
            maps.Enter(Ward(ward), from);
            Assert.True(maps.WaitSettled(Long));
        }
        gates.Missing(TimeSpan.Zero);
        maps.Leave();
        Assert.Null(maps.Ground);
        Assert.False(gates.CanRead(TimeSpan.FromSeconds(15)));
        maps.Leave(ward.Territory);
        Assert.Equal(NavStatus.WardUnavailable, (await maps.FindPath(from, to, TimeSpan.Zero)).Status);
        var otherWard = ward with { Ward = 2 };
        Assert.True(maps.ObserveWard(gates, otherWard));
        Assert.Null(maps.ReadinessProblem);
        Assert.True(gates.CanRead(TimeSpan.FromSeconds(16)));
        maps.Enter(Ward(otherWard), from);
        Assert.True(maps.WaitSettled(Long));
        Assert.True((await maps.FindPath(from, to, Long)).Value!.IsComplete);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_unreadable_visit_keeps_the_map_until_the_ward_is_identified(bool changeWard)
    {
        using var maps = new Setup().Maps();
        var gates = new WardGateReads();
        var ward = new YardVisit(500, 1, 1);
        var from = new Vector3(8, 0, 8);
        var to = new Vector3(20, 0, 8);
        Assert.True(maps.ObserveWard(gates, ward));
        maps.Enter(Zone() with { OutdoorWard = true, Yard = new YardSnapshot(ward, 1, [], new YardTable()) }, from);
        Assert.True(maps.WaitSettled(Long));
        var ground = maps.Ground;
        Assert.NotNull(ground);
        gates.Missing(TimeSpan.Zero);

        Assert.False(maps.ObserveWard(gates, null));
        Assert.Same(ground, maps.Ground);
        Assert.Null(maps.CurrentYard);
        Assert.Equal(NavStatus.NotReady, (await maps.FindPath(from, to, TimeSpan.Zero)).Status);
        Assert.False(gates.CanRead(TimeSpan.FromSeconds(16)));

        var observed = changeWard ? ward with { Ward = 2 } : ward;
        Assert.Equal(changeWard, maps.ObserveWard(gates, observed));
        Assert.Equal(changeWard, gates.CanRead(TimeSpan.FromSeconds(17)));
        if (changeWard)
        {
            Assert.Null(maps.Ground);
            Assert.Equal(NavStatus.NotReady, (await maps.FindPath(from, to, TimeSpan.Zero)).Status);
        }
        else
        {
            Assert.Same(ground, maps.Ground);
            Assert.Equal(ward, maps.CurrentYard);
            Assert.True((await maps.FindPath(from, to, Long)).Value!.IsComplete);
        }
    }

    [Theory]
    [InlineData(false, MapPhase.NotMapped)]
    [InlineData(true, MapPhase.Failed)]
    public void AnUnmappedZoneOrFailedMapReadEndsTheTripOnItsFirstCheck(bool readFailed, MapPhase phase)
    {
        using var maps = new NavMaps(new MapEnvironment
        {
            Files = _ => readFailed ? throw new IOException("Map read failed") : null,
        }) { Enabled = true };
        maps.Enter(Zone(), new Vector3(8, 0, 8));
        Assert.True(maps.WaitSettled(Long));
        Assert.Equal(phase, maps.Progress.Phase);
        Assert.Equal(NavStatus.NotMapped, maps.Nearest(new Vector3(8, 0, 8), 2, 2).Status);
        Assert.Equal("This zone has no map (Provenance's navigation doesn't cover it).", maps.ReadinessProblem);
        var from = new Vector3(8, 0, 8);
        var to = from + 10 * Vector3.UnitZ;
        var driver = new TripDriver();
        driver.Go(new(from, to, 1, false, false, false, false, false), 500, 0);
        var window = driver.Trip!.InitialPlanWindow;
        var coverage = maps.RouteCoverageFor(500, from, to);
        Assert.Equal(RouteCoverage.Unavailable, coverage);
        Assert.Equal(RouteCoverage.Unverified, maps.RouteCoverageFor(501, from, to));
        Assert.Equal(RoutePlanStep.Unavailable, driver.CheckPlanWindow(ref window, coverage, 0, maps.ReadinessProblem, 0, out var waiting));
        Assert.Null(waiting);
        Assert.False(driver.Busy);
        Assert.Equal(new NavFailure(maps.ReadinessProblem!), driver.Failure);
        maps.Enabled = false;
        Assert.Equal(RouteCoverage.Unavailable, maps.RouteCoverageFor(501, from, to));
        Assert.Equal("Provenance's own navigation is switched off.", maps.ReadinessProblem);
    }

    [Fact]
    public void OneDamagedFileLeavesTheZoneMapped()
    {
        var setup = new Setup { Reading = path => { if (path == "bg/test/rock.pcb") throw new IOException("C:/Users/someone/game: bad block"); } };
        using var maps = setup.Maps();
        maps.Enter(Zone(rock: new Vector3(40, 0, 40)), new Vector3(8, 0, 8));
        Assert.True(maps.WaitSettled(Long));
        Assert.Equal(MapPhase.Ready, maps.Progress.Phase);
        Assert.Contains(setup.Log, l => l.Contains("bg/test/rock.pcb: IOException"));
        Assert.DoesNotContain(setup.Log, l => l.Contains("someone"));
    }

    /// <summary>The zone with a second ground piece, 64 yalms further along X.</summary>
    private static Dictionary<string, byte[]> TwoPieces()
    {
        var files = Files();
        files[Folder + "/collision/list.pcb"] = NavTestFiles.TerrainList(1, 2);
        files[Folder + "/collision/tr0002.pcb"] = NavTestFiles.FloorPcb(64, 0, 128, 64, 0);
        return files;
    }

    [Fact]
    public void AVisitThatCouldntReadAPieceLeavesTheSavedMapAlone()
    {
        var setup = new Setup { Files = TwoPieces() };
        var at = new Vector3(8, 0, 8);
        using (var good = setup.Maps())
        {
            good.Enter(Zone(), at);
            Assert.True(good.WaitSettled(Long));
        }
        var whole = setup.Store.Files[500];
        var saves = setup.Store.Saves;

        setup.Reading = path => { if (path.EndsWith("tr0002.pcb", StringComparison.Ordinal)) throw new IOException("bad block"); };
        using (var bad = setup.Maps())
        {
            bad.Enter(Zone(), at);
            Assert.True(bad.WaitSettled(Long));
            // What could be read is mapped and answers.
            Assert.Equal(MapPhase.Ready, bad.Progress.Phase);
            Assert.True(bad.Progress.TilesTotal < ZoneArchive.FromBytes(whole).Tiles.Count);
        }
        Assert.Equal(saves, setup.Store.Saves);
        Assert.Same(whole, setup.Store.Files[500]);

        setup.Reading = null;
        using var again = setup.Maps();
        again.Enter(Zone(), at);
        Assert.True(again.WaitSettled(Long));
        Assert.Equal(ZoneArchive.FromBytes(whole).Tiles.Count, again.Progress.TilesTotal);
        Assert.Equal(0, again.Counts.Built);
    }

    [Fact]
    public void AWardThatCouldntBeReadWholeIsntSavedByAYardsRefreshEither()
    {
        // A yard's change reuses the ward's fixed collision without reading a file again: it is still the one that lacks the piece.
        var visit = new YardVisit(500, 0, 0);
        ZoneLayout Ward(ulong print) => Zone() with { OutdoorWard = true, Yard = new YardSnapshot(visit, print, [], new YardTable()) };
        var setup = new Setup { Files = TwoPieces() };
        var at = new Vector3(8, 0, 8);
        using (var good = setup.Maps())
        {
            good.Enter(Ward(1), at);
            Assert.True(good.WaitSettled(Long));
        }
        var whole = setup.Store.Files[500];

        setup.Reading = path => { if (path.EndsWith("tr0002.pcb", StringComparison.Ordinal)) throw new IOException("bad block"); };
        setup.Held = new TileCoord(3, 0); // It touches the piece that is missing: built again on this visit.
        using var gate = new ManualResetEventSlim(false);
        setup.Gate = gate;
        setup.Arrived = 0;
        using var bad = setup.Maps();
        bad.Enter(Ward(1), at);
        Assert.True(SpinWait.SpinUntil(() => setup.Log.Any(l => l.Contains("isn't saved")) && bad.Progress.Phase == MapPhase.Building, Long));
        bad.RefreshYard(Ward(2).Yard!, at);
        gate.Set();
        Assert.True(bad.WaitSettled(Long));
        Assert.Contains(setup.Log, l => l.Contains("read again"));
        Assert.Same(whole, setup.Store.Files[500]);
    }

    [Fact]
    public void AZoneThatAlwaysLacksAFileIsStillSaved()
    {
        // The game names files that don't exist: that is how the zone is, not a failed read.
        var setup = new Setup { Files = TwoPieces() };
        setup.Files.Remove(Folder + "/collision/tr0002.pcb");
        using var maps = setup.Maps();
        maps.Enter(Zone(), new Vector3(8, 0, 8));
        Assert.True(maps.WaitSettled(Long));
        Assert.Equal(maps.Progress.TilesTotal, ZoneArchive.FromBytes(setup.Store.Files[500]).Tiles.Count);
    }

    [Fact]
    public void ARefreshSavesTheTilesItKeptWhenTheFileLacksThem()
    {
        // Both tries of the first visit's last save fail. The zone's map stays in memory, and a refresh keeps most of it.
        var setup = new Setup();
        var at = new Vector3(8, 0, 8);
        setup.Store.Saving = _ => throw new IOException("The file is in use");
        using (var maps = setup.Maps())
        {
            maps.Enter(Zone(rock: new Vector3(40, 0, 40)), at);
            Assert.True(maps.WaitSettled(Long));
            Assert.Empty(setup.Store.Files);
            setup.Store.Saving = null;
            maps.Refresh(Zone(rock: new Vector3(41, 0, 40)), at);
            Assert.True(maps.WaitSettled(Long));
            Assert.Equal(maps.Progress.TilesTotal, ZoneArchive.FromBytes(setup.Store.Files[500]).Tiles.Count);
        }
        using var next = setup.Maps();
        next.Enter(Zone(rock: new Vector3(41, 0, 40)), at);
        Assert.True(next.WaitSettled(Long));
        Assert.Equal(0, next.Counts.Built);
        Assert.Equal(next.Progress.TilesTotal, next.Counts.Loaded);
    }

    [Fact]
    public void ATerrainListThatCantBeReadFailsTheVisitAndTheLogSaysWhichFile()
    {
        var setup = new Setup { Reading = _ => throw new IOException("C:/Users/someone/game: bad block") };
        using var maps = setup.Maps();
        maps.Enter(Zone(), new Vector3(8, 0, 8));
        Assert.True(maps.WaitSettled(Long));
        Assert.Equal(MapPhase.Failed, maps.Progress.Phase);
        Assert.Contains(setup.Log, l => l.Contains("map building failed") && l.Contains(Folder + "/collision/list.pcb") && l.Contains("IOException"));
        Assert.DoesNotContain(setup.Log, l => l.Contains("someone"));
    }

    [Fact]
    public void AFailedVisitIsMappedOnceItsFilesCanBeReadAgain()
    {
        var shut = true;
        var setup = new Setup { Reading = _ => { if (shut) throw new IOException("in use"); } };
        using var maps = setup.Maps();
        var at = new Vector3(8, 0, 8);
        maps.Enter(Zone(), at);
        Assert.True(maps.WaitSettled(Long));
        Assert.Equal(MapPhase.Failed, maps.Progress.Phase);
        shut = false;
        maps.Refresh(Zone(), at);
        Assert.True(maps.WaitSettled(Long));
        Assert.Equal(MapPhase.Ready, maps.Progress.Phase);
        Assert.Equal(NavStatus.Ready, maps.Walkable(new Vector3(4, 0, 4), new Vector3(60, 0, 60)).Status);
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
    public async Task TheTeleportChoicesQuestionsAnswerFromBuiltTilesAndPutNoneFirst()
    {
        // The teleport choice asks about far aetherytes on the live map: its questions must not put their tiles before the ones the trip
        // itself waits for, nor wait for them.
        using var gate = new ManualResetEventSlim(false);
        var setup = new Setup { Gate = gate };
        using var maps = setup.Maps(workers: 1);
        maps.Enter(Zone(), new Vector3(8, 0, 8));
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref setup.Arrived) == 1, Long));
        var far = new Vector3(56, 0, 56);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var (near, path) = await Task.Run(async () =>
        {
            NavMaps.AskBuiltTilesOnly();
            return (maps.Nearest(far, 1, 2), await maps.FindPath(new Vector3(8, 0, 8), far, Long));
        });
        Assert.Equal(NavStatus.NotReady, near.Status);
        // The path answered at once with what was built (nothing yet), never waiting for the tiles it needed.
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10));
        Assert.False(path.Value?.IsComplete ?? false);
        gate.Set();
        Assert.True(maps.WaitSettled(Long));
        // The far tile kept its place in the order (round the character first): last, not next.
        Assert.Equal(new TileCoord(3, 3), setup.Order.Last());
    }

    [Fact]
    public async Task OnlyThePlanWhoseQueryWaitedReportsAMapDelay()
    {
        using var gate = new ManualResetEventSlim(false);
        var setup = new Setup { Gate = gate };
        using var maps = setup.Maps(workers: 1);
        var from = new Vector3(8, 0, 8);
        var to = new Vector3(56, 0, 56);
        maps.Enter(Zone(flight: true), from);
        var ground = new NavTripMaps(maps);
        var flight = new NavTripMaps(maps);
        var path = ground.Walk(from, to, default);
        var ready = flight.FlightReady(default);
        try
        {
            Assert.True(SpinWait.SpinUntil(() => ground.WaitedForMap && flight.WaitedForMap, Long));
        }
        finally { gate.Set(); }
        Assert.True((await path).IsReady);
        Assert.Equal(NavStatus.Ready, await ready);
        var next = new NavTripMaps(maps);
        Assert.True((await next.Walk(from, to, default)).IsReady);
        Assert.False(next.WaitedForMap);
        // The waits are counted as tiles in the plan's times, for the walk and for the flight map.
        Assert.DoesNotContain("tiles 0.00", ground.TimesLine);
        Assert.DoesNotContain("tiles 0.00", flight.TimesLine);
        Assert.Contains("tiles 0.00", next.TimesLine);
    }

    [Fact]
    public void TheOverlayNeverDrawsAcrossTransportAndKeepsEachLegsColour()
    {
        using var maps = new Setup().Maps();
        var walk = new TripLeg(LegKind.Walk, [Vector3.Zero, Vector3.UnitX]);
        var lift = new TripLeg(LegKind.Link, [Vector3.UnitX, new Vector3(40, 20, 10)]);
        var flight = new TripLeg(LegKind.Fly, [lift.Points[^1], new Vector3(45, 28, 12)]);
        var plan = new TripPlan([walk, lift, flight], false, "", null);
        maps.Show(plan.OverlayPath());
        var first = Assert.IsType<MapPath>(maps.LastPath);
        Assert.Same(walk.Points, first.Points);
        Assert.False(first.Flying);
        var second = Assert.IsType<MapPath>(first.Next);
        Assert.Same(flight.Points, second.Points);
        Assert.True(second.Flying);
        Assert.Null(second.Next);

        maps.Show((plan with { Legs = [lift] }).OverlayPath());
        Assert.Null(maps.LastPath);
    }

    [Fact]
    public async Task PlanningAnotherCandidateCannotReplaceTheDisplayedTrip()
    {
        using var maps = new Setup().Maps();
        var from = new Vector3(8, 0, 8);
        var to = new Vector3(56, 0, 56);
        maps.Enter(Zone(), from);
        Assert.True((await maps.FindPath(from, to, Long)).IsReady);
        var chosen = new MapPath([from, to], false, DateTime.UtcNow);
        maps.Show(chosen);
        var search = new NavTripMaps(maps);
        Assert.True((await search.Walk(to, from, default)).IsReady);
        Assert.Same(chosen, maps.LastPath);
        Assert.True((await search.WalkOnFloor(to, from, default)).IsReady);
        Assert.Same(chosen, maps.LastPath);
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task APathWhoseEndLiesInATileStillToBeBuiltWaitsForThatTile(bool leaving)
    {
        // One end stands a yalm inside a tile still to be built, the tile beside it has ground within reach: that ground isn't the end asked for.
        using var gate = new ManualResetEventSlim(false);
        var setup = new Setup { Gate = gate, Held = new TileCoord(1, 0) };
        using var maps = setup.Maps();
        var inside = new Vector3(8, 0, 8);
        var across = new Vector3(17, 0, 8);
        var (from, to) = leaving ? (across, inside) : (inside, across);
        maps.Enter(Zone(), inside);
        Assert.True(SpinWait.SpinUntil(() => maps.Ground?.Has(new TileCoord(0, 0)) == true, Long));

        Assert.Equal(NavStatus.NotReady, (await maps.FindPath(from, to, TimeSpan.FromMilliseconds(300))).Status);
        Assert.Null(maps.LastPath);
        var waiting = maps.FindPath(from, to, Long);
        // The teleport choice's questions never wait: they take what is built, as before.
        var now = await Task.Run(() =>
        {
            NavMaps.AskBuiltTilesOnly();
            return maps.FindPath(from, to, Long);
        });
        Assert.True(now.IsReady);
        gate.Set();
        var path = (await waiting).Value!;
        Assert.True(path.IsComplete);
        Assert.InRange(Vector3.Distance(path.Corners[0], from), 0, 0.5f);
        Assert.InRange(Vector3.Distance(path.Corners[^1], to), 0, 0.5f);
    }

    [Fact]
    public async Task APathToAGoalJustOutsideTheZoneEndsBesideItWithoutWaiting()
    {
        // No tile is ever built under the goal: the zone's ground ends 1.5 yalms before it. The rest of the zone is still being built.
        using var gate = new ManualResetEventSlim(false);
        var setup = new Setup { Gate = gate, Held = new TileCoord(0, 3) };
        using var maps = setup.Maps();
        var from = new Vector3(56, 0, 8);
        var goal = new Vector3(65.5f, 0, 8);
        maps.Enter(Zone(), from);
        Assert.True(SpinWait.SpinUntil(() => maps.Ground?.Has(new TileCoord(3, 0)) == true, Long));
        var answer = await maps.FindPath(from, goal, Long);
        Assert.Equal(MapPhase.Building, maps.Progress.Phase);
        Assert.False(maps.Ground!.Has(new TileCoord(4, 0)));
        Assert.True(answer.IsReady);
        Assert.True(answer.Value!.IsComplete);
        Assert.InRange(goal.X - answer.Value.Corners[^1].X, 1, 3);
        gate.Set();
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
        var shown = Assert.IsType<MapPath>(maps.LastPath);
        Assert.True(shown.Flying);
        Assert.Equal(answer.Value.Points.Select(p => p.Position), shown.Points);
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

    [Theory]
    [InlineData(1, true)]             // Another program held the file for a moment.
    [InlineData(int.MaxValue, false)] // The disk is full: the visit still ends.
    public void AVisitsLastSaveThatFailsIsTriedOnceMore(int failures, bool saved)
    {
        var setup = new Setup();
        var tries = 0;
        setup.Store.Saving = _ =>
        {
            if (Interlocked.Increment(ref tries) <= failures) throw new IOException("The file is in use");
        };
        using var maps = setup.Maps();
        maps.Enter(Zone(), new Vector3(8, 0, 8));
        Assert.True(maps.WaitSettled(Long));
        Assert.Equal(MapPhase.Ready, maps.Progress.Phase);
        Assert.Equal(2, tries);
        Assert.Equal(saved, setup.Store.Files.TryGetValue(500, out var file));
        if (saved) Assert.Equal(maps.Progress.TilesTotal, ZoneArchive.FromBytes(file!).Tiles.Count);
    }

    [Fact]
    public void ASavedMapIsStampedWithTodaysTileBuilderOnlyOnceEveryTileInItWasChecked()
    {
        // The teleport choice trusts another zone's saved map by its builder's stamp alone. A short visit to a map an older builder made
        // checks only the tiles it comes to; the rest are saved as they were, so the old stamp stays until a visit has checked them all.
        var setup = new Setup();
        var at = new Vector3(8, 0, 8);
        using (var first = setup.Maps())
        {
            first.Enter(Zone(), at);
            Assert.True(first.WaitSettled(Long));
        }
        var made = ZoneArchive.FromBytes(setup.Store.Files[500]);
        Assert.True(made.Tiles.Count > 1);
        setup.Store.Files[500] = new ZoneArchive(500, made.Tiles.Values, made.Flight, TileFingerprint.BuilderVersion - 1).ToBytes();

        setup.Gate = new ManualResetEventSlim(false);
        setup.Arrived = 0;
        using (var brief = setup.Maps(workers: 1))
        {
            brief.Enter(Zone(), at);
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref setup.Arrived) == 1, Long));
            brief.Leave();
            setup.Gate.Set();
            Assert.True(brief.WaitSettled(Long));
        }
        var afterBrief = ZoneArchive.FromBytes(setup.Store.Files[500]);
        Assert.Equal(made.Tiles.Count, afterBrief.Tiles.Count);
        Assert.Equal(TileFingerprint.BuilderVersion - 1, afterBrief.Builder);

        setup.Gate = null;
        using (var whole = setup.Maps())
        {
            whole.Enter(Zone(), at);
            Assert.True(whole.WaitSettled(Long));
        }
        Assert.Equal(TileFingerprint.BuilderVersion, ZoneArchive.FromBytes(setup.Store.Files[500]).Builder);
    }

    [Fact]
    public void AVisitCarriedOnAfterARefreshCountsTheTilesItKeptAsCheckedForTodaysStamp()
    {
        // A map an older builder stamped; the visit checking it is refreshed (a quest step switched a collider) after one
        // tile. The visit carrying on keeps that tile as it was: it was checked all the same, so once the rest are, the map
        // carries today's stamp.
        var setup = new Setup();
        var at = new Vector3(8, 0, 8);
        using (var first = setup.Maps())
        {
            first.Enter(Zone(rock: new Vector3(40, 0, 40)), at);
            Assert.True(first.WaitSettled(Long));
        }
        var made = ZoneArchive.FromBytes(setup.Store.Files[500]);
        setup.Store.Files[500] = new ZoneArchive(500, made.Tiles.Values, made.Flight, TileFingerprint.BuilderVersion - 1).ToBytes();

        setup.TileMs = 40;
        var before = setup.Order.Count;
        using (var maps = setup.Maps(workers: 1))
        {
            maps.Enter(Zone(rock: new Vector3(40, 0, 40)), at);
            // Two tiles done and answering, a third under way.
            Assert.True(SpinWait.SpinUntil(() => setup.Order.Count >= before + 3, Long));
            maps.Refresh(Zone(rock: new Vector3(41, 0, 40)), at);
            Assert.True(maps.WaitSettled(Long));
        }
        Assert.Equal(TileFingerprint.BuilderVersion, ZoneArchive.FromBytes(setup.Store.Files[500]).Builder);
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
    public void EnteringElysionReadsAndSavesTheMapForItsActiveStage()
    {
        const uint elysion = 1073;
        var setup = new Setup();
        using var maps = setup.Maps();
        var start = new Vector3(8, 0, 8);

        // Elysion's level lists these two stage filters against territory 1073.
        // The layout can identify a stage by its filter and leave the direct territory at zero.
        var stage = MapLayoutKey.For(elysion, layoutTerritory: 0, filterTerritory: elysion, content: 0, layerFilter: 0x4161E, festivals: 0);
        Assert.True(stage.HasValue);
        maps.Enter(Zone(territory: stage.Value.Territory), start);
        Assert.True(maps.WaitSettled(Long));
        Assert.Equal(elysion, maps.Progress.Territory);
        Assert.Equal(NavStatus.Ready, maps.Nearest(start, 1, 2).Status);
        Assert.Equal(elysion, Assert.Single(setup.Store.Files).Key);
        var next = MapLayoutKey.For(elysion, layoutTerritory: 0, filterTerritory: elysion, content: 0, layerFilter: 0x4161F, festivals: 0);
        Assert.True(next.HasValue);
        Assert.NotEqual(stage, next);
    }

    [Theory]
    [InlineData(1073, 960, 0x4161E, 1073)] // The old layout still names Ultima Thule.
    [InlineData(960, 0, 0x4161E, 1073)]    // The old Elysion stage is still visible on the return trip.
    [InlineData(1073, 0, 0x41EDC, 0)]      // This Elysion filter has no territory of its own.
    [InlineData(1073, 0, 0, 1073)]         // No active filter to identify the layout.
    [InlineData(0, 1073, 0, 0)]            // The client is between zones.
    public void LoadingOrUnidentifiedLayoutsCannotBecomeTheClientsMap(uint client, uint direct, uint filter, uint filteredTerritory)
        => Assert.Null(MapLayoutKey.For(client, direct, filteredTerritory, content: 0, layerFilter: filter, festivals: 0));

    [Fact]
    public void ALayoutNamingTheCurrentZoneNeedsNoFilter()
        => Assert.Equal(960u, MapLayoutKey.For(960, 960, filterTerritory: 0, content: 0, layerFilter: 0, festivals: 0)?.Territory);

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
    public void ASecondRefreshBeforeTheFirstHasReadTheZoneKeepsTheFlightMap()
    {
        var setup = new Setup();
        using var maps = setup.Maps();
        var at = new Vector3(8, 0, 8);
        maps.Enter(Zone(flight: true), at);
        Assert.True(maps.WaitSettled(Long));
        var air = maps.Air;
        Assert.NotNull(air);

        // The first refreshed visit is still at its first file when the colliders switch again; nothing changed for the air.
        using var reading = new ManualResetEventSlim();
        using var goOn = new ManualResetEventSlim();
        var first = 1;
        setup.Reading = _ =>
        {
            if (Interlocked.Exchange(ref first, 0) != 1) return;
            reading.Set();
            goOn.Wait(Long);
        };
        try
        {
            maps.Refresh(Zone(flight: true), at);
            Assert.True(reading.Wait(Long));
            maps.Refresh(Zone(flight: true), at);
        }
        finally { goOn.Set(); }
        Assert.True(maps.WaitSettled(Long));
        Assert.Equal(FlightState.Ready, maps.Progress.Flight);
        Assert.Same(air, maps.Air);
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
    public void TheTeleportChoiceTakesTheMapALeftVisitSavesNotTheOneItReadBefore()
    {
        var setup = new Setup();
        var at = new Vector3(8, 0, 8);
        using (var before = setup.Maps())
        {
            before.Enter(Zone(), at);
            Assert.True(before.WaitSettled(Long));
        }
        // The saved map holds one tile only, as after a short visit.
        var made = ZoneArchive.FromBytes(setup.Store.Files[500]);
        setup.Store.Files[500] = new ZoneArchive(500, made.Tiles.Values.Take(1), null, TileFingerprint.BuilderVersion).ToBytes();

        using var saving = new ManualResetEventSlim();
        using var write = new ManualResetEventSlim();
        setup.Store.Saving = _ =>
        {
            saving.Set();
            write.Wait(Long);
        };
        using var maps = setup.Maps();
        try
        {
            maps.Enter(Zone(), at);
            Assert.True(saving.Wait(Long));
            maps.Leave();
            // The zone is left, its last save still under way: the choice reads the old file.
            Assert.Equal(1, maps.SavedMaps.Get(500)!.Ground.Count);
        }
        finally { write.Set(); }
        Assert.True(maps.WaitSettled(Long));
        Assert.True(SpinWait.SpinUntil(() => maps.Stopping == 0, Long));
        Assert.Equal(made.Tiles.Count, maps.SavedMaps.Get(500)!.Ground.Count);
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
        // Left out for one trip: its own ways go without it, any other trip's may take it.
        var without = await TripPlanner.Plan(new NavTripMaps(maps, Long, new HashSet<uint> { crossing.Id }), request, CancellationToken.None);
        Assert.DoesNotContain(without.Legs, leg => leg.Crossing?.Id == crossing.Id);
        Assert.Contains((await Plan()).Legs, leg => leg.Crossing?.Id == crossing.Id);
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
    public void ATileThatFailsIsNotKeptInTheSavedMapAndIsBuiltAgainNextVisit()
    {
        var setup = new Setup();
        var at = new Vector3(8, 0, 8);
        using var maps = setup.Maps();
        maps.Enter(Zone(), at);
        Assert.True(maps.WaitSettled(Long));
        maps.Leave();
        Assert.True(SpinWait.SpinUntil(() => setup.Store.Saves >= 1, Long));
        var whole = ZoneArchive.FromBytes(setup.Store.Files[500]).Tiles.Count;
        var failing = new TileCoord(1, 1);
        Assert.Contains(failing, ZoneArchive.FromBytes(setup.Store.Files[500]).Tiles.Keys);

        setup.Fail = failing;
        var saves = setup.Store.Saves;
        maps.Enter(Zone(), at);
        Assert.True(maps.WaitSettled(Long));
        maps.Leave();
        Assert.True(SpinWait.SpinUntil(() => setup.Store.Saves > saves, Long));
        var kept = ZoneArchive.FromBytes(setup.Store.Files[500]).Tiles;
        Assert.DoesNotContain(failing, kept.Keys);
        Assert.Equal(whole - 1, kept.Count);

        setup.Fail = null;
        maps.Enter(Zone(), at);
        Assert.True(maps.WaitSettled(Long));
        Assert.Equal(1, maps.Counts.Built);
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

    /// <summary>A spot beside the rock at 40, 40 that only small columns make free.</summary>
    private static readonly Vector3 BesideTheRock = new(42, 1.6f, 40);

    [Fact]
    public async Task TheFlightMapIsFlownOnBeforeItsSmallColumnsAreMade()
    {
        using var held = new ManualResetEventSlim();
        var setup = new Setup { SmallColumns = () => held.Wait(Long) };
        using var maps = setup.Maps();
        try
        {
            maps.Enter(Zone(rock: new Vector3(40, 0, 40), flight: true), new Vector3(8, 0, 8));
            Assert.True(SpinWait.SpinUntil(() => maps.Progress.Flight == FlightState.Ready, Long));
            // The tiles further off are built meanwhile, and the zone counts as being built until the whole flight map is there.
            Assert.True(SpinWait.SpinUntil(() => maps.Progress.TilesDone == maps.Progress.TilesTotal, Long));
            Assert.Equal(MapPhase.Building, maps.Progress.Phase);
            // To the player it is ready all the same: trips set off on it, so no card says that it still loads.
            Assert.Null(maps.Progress.LoadingLabel);
            Assert.Equal("Map: Ready", maps.Progress.ServerBarText);

            var plan = new NavTripMaps(maps);
            Assert.Equal(NavStatus.Ready, await plan.FlightReady(default));
            Assert.False(plan.WaitedForMap);
            Assert.Equal(0, maps.Air!.FineCount);
            Assert.True(Moved(plan) > 0.3f);
            held.Set();
            Assert.True(maps.WaitSettled(Long));

            Assert.True(maps.Air!.FineCount > 0);
            Assert.True(Moved(new NavTripMaps(maps)) < 0.1f);
            // A plan keeps to the map it began on, so that all its answers fit together.
            Assert.True(Moved(plan) > 0.3f);
            Assert.False(plan.AirTurnClear(BesideTheRock, BesideTheRock with { Y = 5 }));
        }
        finally { held.Set(); }
        Assert.Equal(MapPhase.Ready, maps.Progress.Phase);
        Assert.True(MapPacking.Unpack(ZoneArchive.FromBytes(setup.Store.Files[500]).Flight!).FineCount > 0);

        static float Moved(NavTripMaps plan) => Vector3.Distance(BesideTheRock, plan.Lift(BesideTheRock, AirMode.Fly)!.Value);
    }

    [Fact]
    public void AZoneLeftBeforeTheSmallColumnsAreMadeSavesNoFlightMap()
    {
        using var held = new ManualResetEventSlim();
        var setup = new Setup { SmallColumns = () => held.Wait(Long) };
        using var maps = setup.Maps();
        maps.Enter(Zone(rock: new Vector3(40, 0, 40), flight: true), new Vector3(8, 0, 8));
        Assert.True(SpinWait.SpinUntil(() => maps.Progress is { Flight: FlightState.Ready } p && p.TilesDone == p.TilesTotal, Long));
        maps.Leave();
        held.Set();
        Assert.True(SpinWait.SpinUntil(() => maps.Stopping == 0, Long));
        Assert.Null(ZoneArchive.FromBytes(setup.Store.Files[500]).Flight);
    }

    [Fact]
    public void ARefreshBeforeTheSmallColumnsAreMadeFliesOnAndMakesThemAllTheSame()
    {
        using var held = new ManualResetEventSlim();
        var setup = new Setup { SmallColumns = () => held.Wait(Long) };
        using var maps = setup.Maps();
        var zone = Zone(rock: new Vector3(40, 0, 40), flight: true);
        maps.Enter(zone, new Vector3(8, 0, 8));
        Assert.True(SpinWait.SpinUntil(() => maps.Progress.Flight == FlightState.Ready, Long));
        // Colliders switched, none of them in the way of a mount: the flight map of the visit before goes on answering.
        maps.Refresh(zone, new Vector3(8, 0, 8));
        Assert.Equal(FlightState.Ready, maps.Progress.Flight);
        held.Set();
        Assert.True(SpinWait.SpinUntil(() =>
        {
            Assert.NotNull(maps.Air);
            return maps.WaitSettled(TimeSpan.FromMilliseconds(20));
        }, Long));
        Assert.True(maps.Air!.FineCount > 0);
        Assert.True(MapPacking.Unpack(ZoneArchive.FromBytes(setup.Store.Files[500]).Flight!).FineCount > 0);
    }

    [Fact]
    public void SmallColumnsThatFailLeaveTheFlightMapWithoutThem()
    {
        var setup = new Setup { SmallColumns = () => throw new InvalidOperationException("made to fail") };
        using var maps = setup.Maps();
        maps.Enter(Zone(rock: new Vector3(40, 0, 40), flight: true), new Vector3(8, 0, 8));
        Assert.True(maps.WaitSettled(Long));
        Assert.Equal((MapPhase.Ready, FlightState.Ready), (maps.Progress.Phase, maps.Progress.Flight));
        Assert.Equal(0, maps.Air!.FineCount);
        Assert.Null(ZoneArchive.FromBytes(setup.Store.Files[500]).Flight);
        // The next visit tries again.
        setup.SmallColumns = null;
        maps.Refresh(Zone(rock: new Vector3(40, 0, 40), flight: true), new Vector3(8, 0, 8));
        Assert.True(maps.WaitSettled(Long));
        Assert.True(maps.Air!.FineCount > 0);
    }

    [Theory]
    // Being made, with the time a plan's first search is given: about twice as long as before, and time left to find a flight on it.
    [InlineData(true, false, 31.5, 23)]
    // Its walk waited for tiles as long as it may: what is left but the search's share.
    [InlineData(true, false, 21.5, 13.5)]
    // Never less than before, but no more than the plan has.
    [InlineData(true, false, 14, 12)]
    [InlineData(true, false, 3, 3)]
    [InlineData(true, false, 0, 0)]
    // Nothing is being made, or a fight: as before.
    [InlineData(false, false, 31.5, 12)]
    [InlineData(true, true, 31.5, 12)]
    public void AFlightWaitsForItsMapAsLongAsThePlanHasTimeToFlyOnIt(bool beingMade, bool fighting, double left, double wait)
        => Assert.Equal(wait, NavTripMaps.FlightPatience(beingMade, fighting, TimeSpan.FromSeconds(left)).TotalSeconds);

    [Fact]
    public void APlansTimeHoldsTheWholeWaitForTheFlightMapAndASearchAfterIt()
    {
        var search = new RoutePlanWindow(0).QueryTime(0, retry: false);
        Assert.Equal(NavTripMaps.FlightWait, NavTripMaps.FlightPatience(true, false, search));
        Assert.True(search - NavTripMaps.FlightWait >= TimeSpan.FromSeconds(8));
    }

    [Fact]
    public async Task APlanSaysThatItWaitsForTheFlightMapOnlyWhileItDoes()
    {
        using var gate = new ManualResetEventSlim(false);
        var setup = new Setup { Gate = gate };
        using var maps = setup.Maps(workers: 1);
        var at = new Vector3(8, 0, 8);
        maps.Enter(Zone(flight: true), at);
        var plan = new NavTripMaps(maps);
        using var stop = new CancellationTokenSource();
        var stopped = new NavTripMaps(maps);
        Assert.False(plan.WaitingForFlight);
        var ready = plan.FlightReady(default);
        var dropped = stopped.FlightReady(stop.Token);
        try
        {
            Assert.True(SpinWait.SpinUntil(() => plan.WaitingForFlight && stopped.WaitingForFlight, Long));
            stop.Cancel();
            Assert.Equal(NavStatus.NotReady, await dropped.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.False(stopped.WaitingForFlight);
        }
        finally { gate.Set(); }
        Assert.Equal(NavStatus.Ready, await ready);
        Assert.False(plan.WaitingForFlight);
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
    public async Task AVisitStartedWhileTheSavedMapsAreClearedNeverReadsTheOldMap()
    {
        var setup = new Setup();
        var at = new Vector3(8, 0, 8);
        using var maps = setup.Maps();
        maps.Enter(Zone(), at);
        Assert.True(maps.WaitSettled(Long));
        Assert.True(setup.Store.Files.ContainsKey(500));

        using var gate = new ManualResetEventSlim();
        setup.Store.ClearGate = gate;
        var clear = maps.ClearSaved();
        // A teleport back into the zone before the files are gone.
        maps.Enter(Zone(), at);
        Assert.True(maps.WaitSettled(Long));
        gate.Set();
        await clear.WaitAsync(Long);
        Assert.True(maps.WaitSettled(Long));

        Assert.Equal(MapPhase.Ready, maps.Progress.Phase);
        Assert.Equal(0, maps.Counts.Loaded);
        Assert.Equal(maps.Progress.TilesTotal, maps.Counts.Built);
    }

    /// <summary>A zone whose tiles all come from the saved map (quickly), one of them held until <paramref name="gate"/> opens and the rest in.</summary>
    private static NavMaps WithOneTileToAdd(Setup setup, ZoneLayout zone, Vector3 at, TileCoord held, ManualResetEventSlim gate)
    {
        using (var before = setup.Maps())
        {
            before.Enter(zone, at);
            Assert.True(before.WaitSettled(Long));
        }
        setup.Gate = gate;
        setup.Held = held;
        var maps = setup.Maps();
        maps.Enter(zone, at);
        Assert.True(SpinWait.SpinUntil(() => maps.Progress is { Phase: MapPhase.Building } p && p.TilesDone == p.TilesTotal - 1, Long));
        return maps;
    }

    [Theory]
    [InlineData(false)] // A builder has a tile to add.
    [InlineData(true)]  // A refresh has a changed tile to take out.
    public async Task ALongQuestionHoldsUpNeitherOtherQuestionsNorLeavingWhileATileWaitsForIt(bool refresh)
    {
        var at = new Vector3(8, 0, 8);
        var changing = new TileCoord(2, 2);
        using var gate = new ManualResetEventSlim();
        using var asked = new ManualResetEventSlim();
        using var answered = new ManualResetEventSlim();
        using var maps = WithOneTileToAdd(new Setup(), Zone(rock: new Vector3(40, 0, 40)), at, changing, gate);
        if (refresh)
        {
            gate.Set();
            Assert.True(maps.WaitSettled(Long));
        }
        var ground = maps.Ground!;
        // A search across a big zone, say: it has the map until it is answered.
        var question = Task.Factory.StartNew(() => ground.JoinedAround(at, 20, 1, (_, _) =>
        {
            asked.Set();
            answered.Wait(Long);
        }), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            Assert.True(asked.Wait(Long));
            if (refresh) maps.Refresh(Zone(rock: new Vector3(41, 0, 40)), at);
            else gate.Set();

            // The frame's small questions, while the tile waits for the map.
            var others = Task.Run(() =>
            {
                for (var clock = System.Diagnostics.Stopwatch.StartNew(); clock.Elapsed < TimeSpan.FromSeconds(1); Thread.Sleep(1)) ground.Has(changing);
            });
            Assert.Same(others, await Task.WhenAny(others, Task.Delay(TimeSpan.FromSeconds(10))));
            var leaving = Task.Run(maps.Leave);
            Assert.Same(leaving, await Task.WhenAny(leaving, Task.Delay(TimeSpan.FromSeconds(10))));
            // The visit ends too, and once stopped it leaves the map as it was.
            Assert.True(maps.WaitSettled(Long));
            Assert.False(question.IsCompleted);
            Assert.Equal(refresh, ground.Has(changing));
        }
        finally
        {
            gate.Set();
            answered.Set();
        }
        await question;
        Assert.Equal(refresh, ground.Has(changing));
    }

    [Fact]
    public async Task QuestionsThatFollowEachOtherWithoutAGapDontHoldATileBackForGood()
    {
        var at = new Vector3(8, 0, 8);
        var last = new TileCoord(2, 2);
        using var gate = new ManualResetEventSlim();
        var setup = new Setup();
        using var maps = WithOneTileToAdd(setup, Zone(), at, last, gate);
        var ground = maps.Ground!;
        var asked = 0;
        var over = false;
        // Two askers: while one question is answered, the other's is in already.
        var asking = Enumerable.Range(0, 2).Select(_ => Task.Factory.StartNew(() =>
        {
            while (!Volatile.Read(ref over))
                ground.JoinedAround(at, 20, 1, (_, _) =>
                {
                    Interlocked.Increment(ref asked);
                    Thread.Sleep(50);
                });
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
        try
        {
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref asked) >= 2, Long));
            gate.Set();
            Assert.True(maps.WaitSettled(TimeSpan.FromSeconds(30)));
            Assert.True(ground.Has(last));
            Assert.Equal(MapPhase.Ready, maps.Progress.Phase);
            // How long the tile was kept out is in the log, so a hitch from here can be seen in a report.
            var waited = System.Text.RegularExpressions.Regex.Match(setup.Log.Last(l => l.Contains("ready in ")), @"; longest wait for a search (\d+) ms");
            Assert.True(waited.Success);
            Assert.InRange(int.Parse(waited.Groups[1].Value), 50, 30000);
        }
        finally
        {
            gate.Set();
            Volatile.Write(ref over, true);
        }
        await Task.WhenAll(asking);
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

    /// <summary>In the zone one is in and on a saved map: an error in the any-angle search leaves the trip Detour's way, not "still being built".</summary>
    [Fact]
    public async Task AnErrorInTheAnyAngleSearchLeavesTheTripDetoursWay()
    {
        var setup = new Setup();
        using var maps = setup.Maps();
        maps.Enter(Zone(territory: 501), new Vector3(8, 0, 8));
        Assert.True(maps.WaitSettled(Long));
        maps.Enter(Zone(), new Vector3(8, 0, 8));
        Assert.True(maps.WaitSettled(Long));
        var saved = maps.SavedMaps.Get(501)!;
        maps.WaySearch = WaySearch.Polyanya;
        maps.Ground!.FailAnyAngle = saved.Ground.FailAnyAngle = true;
        Vector3 from = new(4, 0, 4), to = new(40, 0, 40);

        var trip = await maps.FindTripPath(from, to, Long, default);
        await maps.FindTripPath(to, from, Long, default);

        Assert.Equal(NavStatus.Ready, trip.Status);
        Assert.Equal(PathEnd.Complete, trip.Value!.End);
        Assert.Null(trip.Value.SearchCost);
        Assert.True(saved.Ground.FindPath(from, to).IsComplete);
        Assert.Single(setup.Log, line => line.StartsWith("zone 500: The any-angle search failed", StringComparison.Ordinal));
        Assert.Single(setup.Log, line => line.StartsWith("zone 501: The any-angle search failed", StringComparison.Ordinal));
    }

    [Fact]
    public void TheChosenGroundSearchIsUsedByTheZoneEnteredTheOneAtHandAndSavedOnes()
    {
        var setup = new Setup();
        using var maps = setup.Maps();
        maps.Enter(Zone(territory: 501), new Vector3(8, 0, 8));
        Assert.True(maps.WaitSettled(Long));
        Assert.Equal(WaySearches.Default, maps.Ground!.WaySearch);
        Assert.Contains($"ground search {WaySearches.Default}", maps.Report(MapBuildSpeed.Normal, false));
        maps.WaySearch = WaySearch.Detour;
        Assert.Equal(WaySearch.Detour, maps.Ground!.WaySearch);
        Assert.Contains("ground search Detour", maps.Report(MapBuildSpeed.Normal, false));

        maps.Enter(Zone(), new Vector3(8, 0, 8));
        var saved = maps.SavedMaps.Get(501)!;

        Assert.Equal(WaySearch.Detour, maps.Ground!.WaySearch);
        Assert.Equal(WaySearch.Detour, saved.Ground.WaySearch);
        maps.WaySearch = WaySearch.Polyanya;
        Assert.Equal(WaySearch.Polyanya, maps.Ground!.WaySearch);
        Assert.Equal(WaySearch.Polyanya, saved.Ground.WaySearch);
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
