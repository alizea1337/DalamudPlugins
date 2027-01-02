using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Logic.Gathering;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Air;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Nav.Maps;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// The teleport choice's best source: another zone's saved map, loaded (off the frame) within a memory budget and kept for the session, a
/// real plan made on it from each aetheryte. A zone too big for the budget, damaged or not saved gives no map (the next source answers),
/// the oldest loaded zone gives way to a new one, and a zone the character enters is let go (its live map answers there).
/// </summary>
public class SavedZoneMapsTests
{
    private static readonly GroundSettings Settings = GroundSettings.Game with { TileCells = 200, MaxEdgeLength = 0 };

    /// <summary>A zone's saved map: a floor at height 0 over the given box, with a wall across it when asked (no flight map).</summary>
    private static byte[] Saved(uint territory, float maxX, float maxZ, bool wall = false, int? tileBuilder = TileFingerprint.BuilderVersion,
        bool pen = false)
    {
        var builder = new ZoneScene.Builder().Floor(-10, -10, maxX, maxZ, 0);
        // A wall across the floor from x = -10 to 30 at z = 20: the way from the south to the north goes round its end.
        if (wall) builder.Block(new Vector3(-10, 0, 20), new Vector3(30, 6, 22));
        // A closed pen of walls round x 40 to 56, z 0 to 16: no way out of it on the ground.
        if (pen)
            builder.Block(new Vector3(38, 0, -2), new Vector3(58, 8, 0)).Block(new Vector3(38, 0, 16), new Vector3(58, 8, 18))
                .Block(new Vector3(38, 0, 0), new Vector3(40, 8, 16)).Block(new Vector3(56, 0, 0), new Vector3(58, 8, 16));
        var scene = builder.Build();
        var tiles = new GroundTileBuilder(Settings);
        var built = GroundTileBuilder.TilesToBuild(scene, Settings).Select(t => tiles.Build(scene, t)).ToList();
        return new ZoneArchive(territory, MapPacking.PackAll(built, Settings, out _), null, tileBuilder).ToBytes();
    }

    private static SavedZoneMaps Maps(MemoryStore store, long budget, List<string>? log = null)
        => new(store, Settings, NavFixTable.Empty, budget, line => log?.Add(line));

    [Fact]
    public async Task NodeTourVisitsTheFurtherStandFirstWhenAWallBlocksTheShortcut()
    {
        var store = new MemoryStore();
        store.Files[132] = Saved(132, 60, 60, wall: true);
        using var saved = Maps(store, 64L << 20);
        var zone = saved.Get(132)!;
        var maps = new LoadedTripMaps(zone.Ground, zone.Air, zone.Fixes);
        var start = new Vector3(0, 0, 17);
        Vector3[] stops = [new(0, 0, 25), new(20, 0, 17)];
        var columns = new Dictionary<Vector3, IReadOnlyList<float?>>();
        for (var i = 0; i < stops.Length; i++)
            columns[stops[i]] = await MapTravelTimes.Estimate(maps, p => zone.Ground.Nearest(p, 6, 5, walkOnly: true),
                [start, stops[1 - i]], stops[i], 2f, false, new TripTimeModel(), CancellationToken.None, mayMount: false);

        var ask = new NodeTourAsk(start, stops, DateTime.UnixEpoch,
            (goal, _, _) => Task.FromResult<IReadOnlyList<float?>?>(columns[goal]));
        Assert.True(ask.TryOrder(DateTime.UnixEpoch, start, stops, out var order));
        Assert.Equal(new[] { 1, 0 }, order);
    }

    [Fact]
    public async Task AZonesSavedMapGivesARealPlanTimeFromEachPointAndNoneWhereThePlanFails()
    {
        var store = new MemoryStore();
        store.Files[132] = Saved(132, 60, 60, wall: true);
        using var saved = Maps(store, 64L << 20);
        var zone = saved.Get(132)!;
        Assert.NotNull(zone);
        var maps = new LoadedTripMaps(zone.Ground, zone.Air, zone.Fixes);
        var goal = new Vector3(0, 0, 50);
        // From the south the way goes round the wall's end (longer than the straight line); from the north it is short; off the map, none.
        var froms = new[] { new Vector3(0, 0, 0), new Vector3(0, 0, 40), new Vector3(500, 0, 500) };
        var times = new TripTimeModel();
        var seconds = await MapTravelTimes.Estimate(maps, p => zone.Ground.Nearest(p, 6, 50, walkOnly: true), froms, goal, 2f, mayFly: false, times,
            CancellationToken.None);
        Assert.Equal(3, seconds.Count);
        Assert.NotNull(seconds[0]);
        Assert.NotNull(seconds[1]);
        Assert.Null(seconds[2]);
        // Round the wall: more than the 50 yalms straight, ridden.
        Assert.True(seconds[0] > TravelTimes.Straight(50, times, mayFly: false), $"{seconds[0]:0.0} s round the wall");
        Assert.True(seconds[1] < seconds[0]);
        // In a zone that doesn't allow riding (a town), the same way is walked: slower than ridden, at least the walk's length on foot.
        var walked = await MapTravelTimes.Estimate(maps, p => zone.Ground.Nearest(p, 6, 50, walkOnly: true), froms, goal, 2f, mayFly: false, times,
            CancellationToken.None, mayMount: false);
        Assert.True(walked[0] > seconds[0], $"{walked[0]:0.0} s walked against {seconds[0]:0.0} s ridden");
        Assert.True(walked[0] >= 50 / times.RunSpeed);
        // Asked again: the same zone, kept (not read again).
        Assert.Same(zone, saved.Get(132));
    }

    [Fact]
    public async Task LosingTheMapDuringAnEstimateDoesNotDeclareTheGoalUnreachable()
    {
        using var ground = new GroundMap(Settings);
        var maps = new NoSmallIslands(new LoadedTripMaps(ground, null, ZoneFixes.Empty), NavStatus.NotMapped);

        var times = await MapTravelTimes.Estimate(maps, p => p, [Vector3.Zero], new Vector3(0, 0, 50),
            2f, false, new TripTimeModel(), CancellationToken.None);

        Assert.Null(Assert.Single(times));
    }

    [Fact]
    public void TheMapSaysNoWayApartFromCantTell()
    {
        var store = new MemoryStore();
        store.Files[133] = Saved(133, 60, 60, pen: true);
        using var saved = Maps(store, 64L << 20);
        var zone = saved.Get(133)!;
        var froms = new[] { new Vector3(0, 0, 0), new Vector3(48, 0, 8), new Vector3(500, 0, 500) };
        IReadOnlyList<float?> Ask(ITripMaps maps) => MapTravelTimes.Estimate(maps, p => zone.Ground.Nearest(p, 6, 50, walkOnly: true), froms,
            new Vector3(0, 0, 50), 2f, mayFly: false, new TripTimeModel(), CancellationToken.None, mayMount: false).GetAwaiter().GetResult();
        // The pen is a small island of its own (as the top of a crystal's base is): its failed plan says nothing, null like off the map.
        var small = Ask(new LoadedTripMaps(zone.Ground, zone.Air, zone.Fixes));
        Assert.True(small[0] is { } open && float.IsFinite(open));
        Assert.Null(small[1]);
        Assert.Null(small[2]);
        // On ground the map counts as a zone's main ground (a shard on another level of a town): no way, +infinity.
        var main = Ask(new NoSmallIslands(new LoadedTripMaps(zone.Ground, zone.Air, zone.Fixes)));
        Assert.True(main[0] is { } same && float.IsFinite(same));
        Assert.Equal(float.PositiveInfinity, main[1]);
        Assert.Null(main[2]);
    }

    [Theory]
    [InlineData(LinkTableKind.Lift, true)]
    [InlineData(LinkTableKind.Elevator, true)]
    [InlineData(LinkTableKind.Shard, false)]
    public async Task ASeparatedStopHasATimeViaALiftButNotViaAnotherShard(LinkTableKind kind, bool reachable)
    {
        var store = new MemoryStore();
        store.Files[133] = Saved(133, 60, 60, pen: true);
        using var saved = Maps(store, 64L << 20);
        var zone = saved.Get(133)!;
        var maps = new NoSmallIslands(new LoadedTripMaps(zone.Ground, zone.Air, zone.Fixes));
        var from = new Vector3(48, 0, 8);
        var goal = new Vector3(0, 0, 50);
        var link = new NavLink(1, 133, kind, default, new Vector3(45, 0, 8), new Vector3(0, 0, 12),
            1, 0, 0, 0, [], false, 0, false, 0, "test transfer");

        var seconds = await MapTravelTimes.Estimate(maps, p => zone.Ground.Nearest(p, 6, 50, walkOnly: true), [from],
            goal, 2f, mayFly: false, new TripTimeModel(), CancellationToken.None, mayMount: false, links: [link]);
        Assert.NotNull(seconds[0]);
        Assert.Equal(reachable, float.IsFinite(seconds[0]!.Value));
        if (reachable) Assert.True(seconds[0] > 0);
    }

    [Fact]
    public async Task ATeleportEstimateOnASavedMapIncludesAnAvailableLift()
    {
        var store = new MemoryStore();
        store.Files[133] = Saved(133, 60, 60, pen: true);
        using var maps = new NavMaps(new MapEnvironment { Files = _ => null, Store = store, Ground = Settings });
        var estimates = new ZoneTravelTimes(maps, _ => { });
        var from = new Vector3(48, 0, 8);
        var goal = new Vector3(0, 0, 50);
        var lift = new NavLink(1, 133, LinkTableKind.Lift, default, new Vector3(45, 0, 8), new Vector3(0, 0, 12),
            1, 0, 0, 0, [], false, 0, false, 0, "test lift");

        var seconds = await estimates.Estimate(133, goal, 2, [from], false, new TripTimeModel(), CancellationToken.None,
            mayMount: false, links: [lift]);

        Assert.True(seconds?[0] is > 0 and < float.PositiveInfinity);
    }

    /// <summary>Only a wait that hangs takes this long: a busy machine may keep the thread pool waiting for many seconds.</summary>
    private static readonly TimeSpan Hung = TimeSpan.FromMinutes(1);

    /// <summary>A store that counts the reads of each zone's file, and holds them back while asked to.</summary>
    private sealed class CountingStore : IMapStore
    {
        public readonly Dictionary<uint, byte[]> Files = new();
        public readonly System.Collections.Concurrent.ConcurrentQueue<uint> Opened = new();
        public readonly ManualResetEventSlim Reading = new(true);

        public System.IO.Stream? Open(uint territory)
        {
            Opened.Enqueue(territory);
            Assert.True(Reading.Wait(Hung));
            return Files.TryGetValue(territory, out var b) ? new System.IO.MemoryStream(b, writable: false) : null;
        }

        public void Save(uint territory, Action<System.IO.Stream> write) => throw new NotSupportedException();
        public int Clear() => 0;
        public (int Zones, long Bytes) Size() => default;
        public void Close() { }
    }

    private static Task<IReadOnlyList<float?>?> Ask(ZoneTravelTimes times, uint zone)
        => times.Estimate(zone, new Vector3(0, 0, 40), 2, [new Vector3(0, 0, 0)], false, new TripTimeModel(), CancellationToken.None, mayMount: false);

    [Fact]
    public async Task AMapLoadedAheadIsReadOnceForTheTripThatFollows()
    {
        var store = new CountingStore { Files = { [133] = Saved(133, 60, 60) } };
        using var maps = new NavMaps(new MapEnvironment { Files = _ => null, Store = store, Ground = Settings });
        var times = new ZoneTravelTimes(maps, _ => { });

        await times.LoadAhead(133);
        Assert.Equal([133u], maps.SavedMaps.Loaded);
        Assert.True((await Ask(times, 133))?[0] > 0);
        Assert.Equal([133u], store.Opened);
    }

    [Fact]
    public async Task AQuestionWaitingGoesBeforeAMapToLoadAheadAndOnlyTheLastZoneAskedForIsLoaded()
    {
        var store = new CountingStore { Files = { [133] = Saved(133, 60, 60), [134] = Saved(134, 60, 60), [135] = Saved(135, 60, 60) } };
        using var maps = new NavMaps(new MapEnvironment { Files = _ => null, Store = store, Ground = Settings });
        var times = new ZoneTravelTimes(maps, _ => { });

        // The first question holds the queue; behind it a map to load ahead, then a question about another zone.
        store.Reading.Reset();
        var first = Ask(times, 133);
        Assert.True(SpinWait.SpinUntil(() => store.Opened.Count == 1, Hung));
        var ahead = times.LoadAhead(134);
        await Task.Delay(50);
        var second = Ask(times, 135);
        await Task.Delay(50);
        store.Reading.Set();
        await ahead;
        Assert.True((await first)?[0] > 0);
        Assert.True((await second)?[0] > 0);
        Assert.Equal([133u, 135u], store.Opened);

        // The target changed while the first still waited: only the last one is read.
        store.Reading.Reset();
        store.Files[136] = Saved(136, 60, 60);
        store.Files[137] = Saved(137, 60, 60);
        var question = Ask(times, 136);
        Assert.True(SpinWait.SpinUntil(() => store.Opened.Count == 3, Hung));
        var dropped = times.LoadAhead(134);
        var kept = times.LoadAhead(137);
        store.Reading.Set();
        await Task.WhenAll(question, dropped, kept);
        Assert.Equal([133u, 135u, 136u, 137u], store.Opened);
    }

    [Fact]
    public async Task ADamagedMapAheadOfATripFailsQuietly()
    {
        var store = new CountingStore { Files = { [133] = [1, 2, 3] } };
        using var maps = new NavMaps(new MapEnvironment { Files = _ => null, Store = store, Ground = Settings });
        await new ZoneTravelTimes(maps, _ => { }).LoadAhead(133);
        Assert.Empty(maps.SavedMaps.Loaded);
    }

    /// <summary>A zone left before its flight map was whole is saved without one: a trip that would fly there can't be timed on the ground alone.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ASavedMapWithoutAFlightMapTimesOnlyTripsThatDoNotFly(bool mayFly, bool timed)
    {
        var store = new MemoryStore();
        store.Files[133] = Saved(133, 60, 60);
        using var maps = new NavMaps(new MapEnvironment { Files = _ => null, Store = store, Ground = Settings });
        var estimates = new ZoneTravelTimes(maps, _ => { });

        var seconds = await estimates.Estimate(133, new Vector3(40, 0, 40), 2, [new Vector3(8, 0, 8)], mayFly, new TripTimeModel(), CancellationToken.None);

        Assert.Equal(timed, seconds != null);
    }

    /// <summary>A saved map whose every piece of ground counts as main ground, not a small island.</summary>
    private sealed class NoSmallIslands(LoadedTripMaps inner, NavStatus status = NavStatus.Ready) : ITripMaps
    {
        public bool? SmallIsland(Vector3 point) => false;
        public Task<NavAnswer<GroundPath?>> Walk(Vector3 from, Vector3 to, CancellationToken cancel)
            => status == NavStatus.Ready ? inner.Walk(from, to, cancel) : Task.FromResult(new NavAnswer<GroundPath?>(status, null));
        public Task<NavAnswer<GroundPath?>> WalkOnFloor(Vector3 from, Vector3 to, CancellationToken cancel) => inner.WalkOnFloor(from, to, cancel);
        public Task<NavAnswer<GroundPath?>> WalkAvoiding(Vector3 from, Vector3 to, IReadOnlyList<Vector3> avoid, CancellationToken cancel)
            => inner.WalkAvoiding(from, to, avoid, cancel);
        public Task<NavStatus> FlightReady(CancellationToken cancel) => inner.FlightReady(cancel);
        public Vector3? Lift(Vector3 point, AirMode mode) => inner.Lift(point, mode);
        public Vector3? AirNear(Vector3 point, AirMode mode, Vector3 from) => inner.AirNear(point, mode, from);
        public AirPath Fly(Vector3 from, Vector3 to, AirMode mode) => inner.Fly(from, to, mode);
        public NavAnswer<float?> GroundUnder(Vector3 point, float depth) => inner.GroundUnder(point, depth);
        public bool GroundTurnClear(Vector3 from, Vector3 to) => inner.GroundTurnClear(from, to);
        public bool GroundPathClear(IReadOnlyList<Vector3> points) => inner.GroundPathClear(points);
        public WallRoom? WallDistance(Vector3 point, float reach) => inner.WallDistance(point, reach);
        public SideRoom? FreeWidth(Vector3 from, Vector3 to, float reach) => inner.FreeWidth(from, to, reach);
        public IReadOnlyList<Vector3>? GroundCurve(IReadOnlyList<Vector3> points, float clearance) => inner.GroundCurve(points, clearance);
        public Vector3? RandomPointWithin(Vector3 centre, float radius, float rise, ulong seed) => inner.RandomPointWithin(centre, radius, rise, seed);
        public Vector3? JoinedGroundNear(Vector3 point, float across, float rise, Vector3 from) => inner.JoinedGroundNear(point, across, rise, from);
        public IReadOnlyList<Vector3> StandIns(Vector3 goal, float range, float rise, Vector3 from, Vector3 lean, int most)
            => inner.StandIns(goal, range, rise, from, lean, most);
        public float WallMargin => inner.WallMargin;
        public TimeSpan ExtraTime(RouteKind kind) => inner.ExtraTime(kind);
    }

    [Fact]
    public void NoMapForAZoneNotSavedDamagedOrTooBigForTheBudget()
    {
        var store = new MemoryStore();
        var log = new List<string>();
        using var saved = Maps(store, 64L << 20, log);
        Assert.Null(saved.Get(1));
        store.Files[2] = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31, 32];
        Assert.Null(saved.Get(2));
        Assert.Contains(log, l => l.Contains("zone 2") && l.Contains("can't be used"));
        // A saved map whose file alone, unpacked, would be more than the budget: not read at all.
        store.Files[3] = Saved(3, 60, 60);
        using var tight = Maps(store, store.Files[3].Length);
        Assert.Null(tight.Get(3));
        Assert.Equal(0, tight.Bytes);
        // A zone saved after it was first asked for: found the next time.
        store.Files[1] = Saved(1, 30, 30);
        Assert.NotNull(saved.Get(1));
    }

    [Fact]
    public void TheOldestLoadedZoneGivesWayWhenTheBudgetIsFullAndAZoneEnteredIsLetGo()
    {
        var store = new MemoryStore();
        store.Files[10] = Saved(10, 60, 60);
        store.Files[11] = Saved(11, 60, 60);
        store.Files[12] = Saved(12, 60, 60);
        long one;
        using (var probe = Maps(store, 64L << 20))
        {
            probe.Get(10);
            one = probe.Bytes;
        }
        Assert.True(one > 0);
        // Room for two zones' maps (and the files' own guess at them).
        using var saved = Maps(store, Math.Max(2 * one + one / 2, store.Files[10].Length * SavedZoneMaps.FileExpands + 1));
        var first = saved.Get(10)!;
        saved.Get(11);
        saved.Get(10);
        saved.Get(12);
        // 11 was the least lately used: let go (its map closed), 10 and 12 kept.
        Assert.Equal(new uint[] { 10, 12 }, saved.Loaded.OrderBy(t => t).ToArray());
        Assert.True(saved.Bytes <= 2 * one + one / 2);
        Assert.Same(first, saved.Get(10));
        // The character enters zone 10: let go at the next look (never while a plan may use it).
        saved.Forget(10);
        Assert.Contains(10u, saved.Loaded);
        saved.Get(12);
        Assert.DoesNotContain(10u, saved.Loaded);
    }

    /// <summary>What the any-angle search made of a zone's tiles to find ways there counts in the budget too.</summary>
    [Fact]
    public void WhatTheSearchKeepsOfAZoneTakesRoomInTheBudget()
    {
        var store = new MemoryStore();
        store.Files[10] = Saved(10, 60, 60);
        store.Files[11] = Saved(11, 60, 60);
        long one;
        using (var probe = Maps(store, 64L << 20))
        {
            probe.Get(10);
            one = probe.Bytes;
        }
        using var saved = Maps(store, Math.Max(2 * one, store.Files[10].Length * SavedZoneMaps.FileExpands + 1));
        saved.WaySearch = WaySearch.Polyanya;
        var ground = saved.Get(10)!.Ground;
        Assert.Equal(one, saved.Bytes);

        Assert.NotNull(ground.FindPath(new(0, 0, 0), new(50, 0, 50)).SearchCost);

        Assert.True(saved.Bytes > one);
        saved.Get(11);
        Assert.Equal([11u], saved.Loaded);
    }

    [Fact]
    public void ASavedMapBuiltByAnotherTileBuilderIsNotUsedForTheChoice()
    {
        // Without the zone's layout its tiles can't be checked one by one: a map built by another tile builder (or one whose file doesn't
        // say, written before the version was saved) could plan where today's wouldn't, so the next source answers.
        var store = new MemoryStore();
        var log = new List<string>();
        store.Files[20] = Saved(20, 60, 60, tileBuilder: TileFingerprint.BuilderVersion - 1);
        store.Files[21] = Saved(21, 60, 60, tileBuilder: null);
        store.Files[22] = Saved(22, 60, 60);
        using var saved = Maps(store, 64L << 20, log);
        Assert.Null(saved.Get(20));
        Assert.Null(saved.Get(21));
        Assert.Contains(log, l => l.Contains("zone 20") && l.Contains($"tile builder {TileFingerprint.BuilderVersion - 1}"));
        Assert.NotNull(saved.Get(22));
        Assert.Equal(TileFingerprint.BuilderVersion, ZoneArchive.FromBytes(store.Files[22]).Builder);
        Assert.Null(ZoneArchive.FromBytes(store.Files[21]).Builder);
    }

    /// <summary>A flight map as 0.62.0 saved it (a floor of 30 yalms with a block on it), its bytes packed with Brotli.</summary>
    private const string FlightMapOf0620 =
        "GwckQIzUYC01O8HzdevtdohvYH98L++iMOHwBGu8Jay4wCo48KenLaGWUI4l1DLOOJEC5v94ueihbthfL1nMymYw9ENsFEDI4PJAkCl+b20fecccAwDTA4+ATeFNsr262wIA0gXzl4b4QEREZKMn5ed3qlJWlFuT6nQLADyUdoIC";

    [Fact]
    public void ASavedMapWhoseFlightMapIsOfAnOlderVersionIsNotUsedForTheChoiceAndIsNoFault()
    {
        // The next source answers for the zone: planned without its flight map it would seem to have no way through the air. It is saved
        // again on the next visit, whose own check (the fingerprint) turns the old flight map away by itself.
        using var raw = new System.IO.MemoryStream();
        using (var packed = new System.IO.Compression.BrotliStream(new System.IO.MemoryStream(Convert.FromBase64String(FlightMapOf0620)), System.IO.Compression.CompressionMode.Decompress))
            packed.CopyTo(raw);
        var old = new SavedFlight(1, raw.ToArray());
        var today = MapPacking.Pack(AirMapBuilder.Build(new ZoneScene.Builder().Floor(0, 0, 30, 30, 0).Build()), 1);
        var store = new MemoryStore();
        var log = new List<string>();
        store.Files[40] = WithFlight(40, old);
        store.Files[41] = WithFlight(41, today);
        using var saved = Maps(store, 64L << 20, log);

        Assert.Null(saved.Get(40));
        Assert.Contains(log, l => l.Contains("zone 40") && l.Contains("older flight map"));
        Assert.DoesNotContain(log, l => l.Contains("damaged"));
        Assert.NotNull(saved.Get(41)!.Air);
        // Read all the same it is turned away, as any map in another form is.
        Assert.Throws<System.IO.InvalidDataException>(() => MapPacking.Unpack(old));

        static byte[] WithFlight(uint territory, SavedFlight flight)
            => new ZoneArchive(territory, ZoneArchive.FromBytes(Saved(territory, 20, 20)).Tiles.Values, flight, TileFingerprint.BuilderVersion).ToBytes();
    }

    [Fact]
    public void LoadingASavedMapChecksTheMemoryBudgetAsTheBuildersDo()
    {
        var store = new MemoryStore();
        store.Files[30] = Saved(30, 60, 60);
        // A heap that grows a megabyte with every look: over a budget of one, a collection is asked for while the tiles are unpacked.
        long heap = 0;
        var collections = 0;
        var guard = new MemoryGuard(1L << 20, TimeSpan.Zero, () => heap += 1L << 20, () => collections++, () => collections, () => 0, () => TimeSpan.FromSeconds(collections), _ => { });
        using var saved = new SavedZoneMaps(store, Settings, NavFixTable.Empty, 64L << 20, _ => { }, guard);
        Assert.NotNull(saved.Get(30));
        Assert.True(collections > 0);
    }

    [Fact]
    public void AnOldSavedTileGetsRoomForTheWaysBackOfTheLinksLandingInIt()
    {
        // A floor, and a small patch in the next tile saved without room for the eight lifts' ways back, as tiles were
        // saved before they kept it. Saved maps of other zones aren't checked against today's fingerprints, so the
        // loader counts the landings from the neighbours' connections; without that the floor's tile was left out.
        var scene = new ZoneScene.Builder().Floor(1, 1, 38, 38, 0).Floor(42, 4, 45, 8, 0).Build();
        var lifts = Enumerable.Range(0, 8)
            .Select(i => new GroundLink(new Vector3(36, 0, 2 + i * 1.4f), new Vector3(43.5f, 0, 4.8f + i * 0.4f), LinkKind.Lift, true, (uint)(200 + i)))
            .ToArray();
        var builder = new GroundTileBuilder(Settings);
        var tiles = new[] { builder.Build(scene, new TileCoord(0, 0), lifts), builder.Build(scene, new TileCoord(1, 0)) };
        var store = new MemoryStore();
        store.Files[20] = new ZoneArchive(20, MapPacking.PackAll(tiles, Settings, out _), null).ToBytes();
        var log = new List<string>();
        using var saved = Maps(store, 64L << 20, log);

        var zone = saved.Get(20);

        Assert.NotNull(zone);
        Assert.Equal(2, zone.Ground.Count);
        Assert.DoesNotContain(log, l => l.Contains("left out"));
        Assert.All(lifts, l => Assert.True(zone.Ground.LinkJoined(l), $"lift {l.Id} joined at both ends"));
        Assert.Equal(PathEnd.Complete, zone.Ground.FindPath(new Vector3(43.5f, 0, 6), new Vector3(10, 0, 10)).End);
    }
}
