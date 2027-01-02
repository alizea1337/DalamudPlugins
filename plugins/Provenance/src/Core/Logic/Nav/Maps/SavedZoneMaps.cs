using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Provenance.Core.Logic.Nav.Air;
using Provenance.Core.Logic.Nav.Ground;

namespace Provenance.Core.Logic.Nav.Maps;

/// <summary>A zone's saved map loaded whole (<see cref="SavedZoneMaps"/>): its ground, its flight map (null: none saved), its fixes and its size.</summary>
public sealed class LoadedZone(uint territory, GroundMap ground, AirMap? air, ZoneFixes fixes, long bytes) : IDisposable
{
    public uint Territory { get; } = territory;
    public GroundMap Ground { get; } = ground;
    public AirMap? Air { get; } = air;
    public ZoneFixes Fixes { get; } = fixes;

    /// <summary>What its saved tiles and flight map hold, unpacked (what the budget counts).</summary>
    public long Bytes { get; } = bytes;

    public void Dispose() => Ground.Dispose();
}

/// <summary>
/// Other zones' saved maps, loaded for the teleport choice (<see cref="Move.MapTravelTimes"/>): read from the store, the ground tiles and
/// the flight map unpacked, and kept for the session, the least lately used given way to a new one when the budget is full. The budget
/// counts what the saved maps hold unpacked; a file whose own size, unpacked, would already be over it isn't read at all. A zone not
/// saved gives null (asked again next time: it may be saved by then); a damaged one, or one too big, gives null for the session.
/// Loading takes a second or more for a big zone: <see cref="Get"/> is called off the framework thread, by one caller at a time, which
/// uses what it returns until its next call (nothing it was handed is closed before then). <see cref="Forget"/> may be called from any
/// thread: the zone is let go at the next <see cref="Get"/>.
/// </summary>
public sealed class SavedZoneMaps : IDisposable
{
    /// <summary>A saved map's file unpacks to at most about this many times its size (real maps: two and a half to four, <see cref="ZoneArchive"/>).</summary>
    public const long FileExpands = 4;

    private readonly IMapStore? store;
    private readonly GroundSettings settings;
    private readonly NavFixTable fixes;
    private readonly long budget;
    private readonly Action<string> log;
    private readonly MemoryGuard? guard;
    private readonly object gate = new();
    /// <summary>The zones loaded, most lately used first.</summary>
    private readonly LinkedList<LoadedZone> loaded = new();
    /// <summary>Zones whose saved map can't be used this session (damaged, or too big for the budget).</summary>
    private readonly HashSet<uint> unusable = new();
    private readonly ConcurrentQueue<uint> forgotten = new();
    private long bytes;
    private volatile bool disposed;

    /// <param name="budget">How much the loaded maps may hold in all, unpacked (bytes).</param>
    /// <param name="guard">
    /// The map building's memory budget (<see cref="MemoryGuard"/>), checked before each tile is unpacked as the builders do: unpacking a
    /// big zone leaves garbage of its own.
    /// </param>
    public SavedZoneMaps(IMapStore? store, GroundSettings settings, NavFixTable fixes, long budget, Action<string> log, MemoryGuard? guard = null)
    {
        this.guard = guard;
        this.store = store;
        this.settings = settings;
        this.fixes = fixes;
        this.budget = budget;
        this.log = log;
    }

    private WaySearch waySearch = WaySearches.Default;

    /// <summary>Which search finds the ways over the ground, on the zones loaded and on those still to come.</summary>
    public WaySearch WaySearch
    {
        get { lock (gate) return waySearch; }
        set
        {
            lock (gate)
            {
                waySearch = value;
                foreach (var zone in loaded) zone.Ground.WaySearch = value;
            }
        }
    }

    /// <summary>What the loaded maps hold now, unpacked, with what the search made of the tiles it came to.</summary>
    public long Bytes
    {
        get { lock (gate) return bytes + loaded.Sum(z => z.Ground.ViewBytes); }
    }

    /// <summary>The zones loaded now.</summary>
    public IReadOnlyList<uint> Loaded
    {
        get { lock (gate) return loaded.Select(z => z.Territory).ToList(); }
    }

    /// <summary>The zone's saved map, loaded (or kept from before); null where there is none it can use. Blocking: off the framework thread.</summary>
    public LoadedZone? Get(uint territory)
    {
        if (disposed) return null;
        LetGo();
        lock (gate)
        {
            for (var node = loaded.First; node != null; node = node.Next)
            {
                if (node.Value.Territory != territory) continue;
                loaded.Remove(node);
                loaded.AddFirst(node);
                return node.Value;
            }
            if (unusable.Contains(territory)) return null;
        }
        var clock = Stopwatch.StartNew();
        ZoneArchive archive;
        try
        {
            using var file = store?.Open(territory);
            if (file == null) return null;
            if (file.CanSeek && file.Length * FileExpands > budget)
            {
                Unusable(territory, $"its file ({file.Length >> 10} KB) is too big for the {budget >> 20} MB the loaded maps may take");
                return null;
            }
            archive = ZoneArchive.Read(file);
            if (archive.Territory != territory) throw new InvalidDataException($"it is the map of zone {archive.Territory}");
            // Without the zone's layout its tiles can't be checked one by one: one built by another tile builder could plan where today's
            // wouldn't. It is saved again with today's builder on the next visit.
            if (archive.Builder != TileFingerprint.BuilderVersion)
            {
                Unusable(territory, $"was built by {(archive.Builder is { } v ? $"tile builder {v}" : "an older tile builder")}, not today's {TileFingerprint.BuilderVersion}");
                return null;
            }
            // Nor without its flight map: planned on the ground alone, a zone one flies in would seem far slower than it is, or without a way.
            if (archive.Flight is { } kept && !AirMap.IsCurrent(kept.Bytes))
            {
                Unusable(territory, "has an older flight map than today's");
                return null;
            }
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            Unusable(territory, $"can't be used ({(e is InvalidDataException ? "damaged: " + e.Message : e.GetType().Name)})");
            return null;
        }
        var size = archive.Tiles.Values.Sum(t => (long)t.Bytes.Length) + (archive.Flight?.Bytes.Length ?? 0);
        if (size > budget)
        {
            Unusable(territory, $"holds {size >> 20} MB, more than the {budget >> 20} MB the loaded maps may take");
            return null;
        }
        MakeRoom(size);
        var ground = new GroundMap(settings) { Report = line => log($"zone {territory}: {line}") };
        var skipped = 0;
        AirMap? air = null;
        try
        {
            var unpacked = new Dictionary<TileCoord, GroundTile>();
            foreach (var tile in archive.Tiles.Values)
            {
                guard?.Check();
                try { unpacked[tile.Coord] = MapPacking.Unpack(tile, settings); }
                catch (Exception e) when (e is InvalidDataException or InvalidOperationException or ArgumentException) { skipped++; }
            }
            foreach (var tile in unpacked.Values)
            {
                try
                {
                    // Tiles here aren't checked against today's fingerprints: one saved before tiles kept room for the ways back
                    // of both-ways links landing in them gets it from its neighbours' connections, before any of them goes in.
                    if (tile.Data != null) GroundTile.MakeRoomForLinks(tile.Data, LandingFromNeighbours(unpacked, tile.Coord));
                    ground.Add(tile);
                }
                catch (Exception e) when (e is InvalidDataException or InvalidOperationException or ArgumentException)
                {
                    // A tile the map can't take is left out of it cleanly (GroundMap.Add); the count is in the line below.
                    skipped++;
                }
            }
            if (archive.Flight is { } flight)
            {
                try { air = MapPacking.Unpack(flight); }
                catch (Exception e) when (e is InvalidDataException or IOException or InvalidOperationException) { log($"zone {territory}: the saved flight map can't be used for the teleport choice ({e.GetType().Name})"); }
            }
        }
        catch (Exception e)
        {
            // Anything else would throw on every trip's teleport choice: give up on this zone's saved map for the session.
            ground.Dispose();
            Unusable(territory, $"failed to load ({e.GetType().Name}: {e.Message})");
            return null;
        }
        var zone = new LoadedZone(territory, ground, air, fixes.For(territory), size);
        if (disposed)
        {
            zone.Dispose();
            return null;
        }
        lock (gate)
        {
            ground.WaySearch = waySearch;
            loaded.AddFirst(zone);
            bytes += size;
        }
        log($"zone {territory}: saved map loaded for the teleport choice in {clock.ElapsedMilliseconds} ms: {archive.Tiles.Count - skipped} tiles"
            + $"{(skipped > 0 ? $" ({skipped} left out)" : "")}, flight map {(air != null ? "yes" : "no")}, {size >> 10} KB");
        return zone;
    }

    private static int LandingFromNeighbours(Dictionary<TileCoord, GroundTile> tiles, TileCoord coord)
    {
        var landing = 0;
        for (var dx = -1; dx <= 1; dx++)
            for (var dz = -1; dz <= 1; dz++)
                if ((dx != 0 || dz != 0) && tiles.TryGetValue(new TileCoord(coord.X + dx, coord.Z + dz), out var neighbour))
                    landing += neighbour.BothWaysLandingIn(coord);
        return landing;
    }

    /// <summary>
    /// The zone is let go at the next <see cref="Get"/> (the character has entered it: its live map answers there; or a visit of it has ended:
    /// what it saved is read next time). Any thread.
    /// </summary>
    public void Forget(uint territory) => forgotten.Enqueue(territory);

    /// <summary>Every zone is let go at the next <see cref="Get"/>, and the damaged ones may be tried again (the saved maps were cleared). Any thread.</summary>
    public void ForgetAll()
    {
        List<uint> all;
        lock (gate) all = loaded.Select(z => z.Territory).Concat(unusable).ToList();
        foreach (var territory in all) forgotten.Enqueue(territory);
    }

    private void LetGo()
    {
        while (forgotten.TryDequeue(out var territory))
        {
            LoadedZone? gone = null;
            lock (gate)
            {
                for (var node = loaded.First; node != null; node = node.Next)
                    if (node.Value.Territory == territory)
                    {
                        gone = node.Value;
                        loaded.Remove(node);
                        bytes -= gone.Bytes;
                        break;
                    }
                unusable.Remove(territory);
            }
            gone?.Dispose();
        }
    }

    /// <summary>The least lately used zones give way until <paramref name="size"/> more fits the budget.</summary>
    private void MakeRoom(long size)
    {
        while (true)
        {
            LoadedZone gone;
            lock (gate)
            {
                if (loaded.Last == null || Bytes + size <= budget) return;
                gone = loaded.Last.Value;
                loaded.RemoveLast();
                bytes -= gone.Bytes;
            }
            log($"zone {gone.Territory}: its saved map let go for another zone's (the teleport choice's budget)");
            gone.Dispose();
        }
    }

    private void Unusable(uint territory, string why)
    {
        lock (gate) unusable.Add(territory);
        log($"zone {territory}: the saved map {why}; not used for the teleport choice this session");
    }

    public void Dispose()
    {
        disposed = true;
        List<LoadedZone> all;
        lock (gate)
        {
            all = loaded.ToList();
            loaded.Clear();
            bytes = 0;
        }
        foreach (var zone in all) zone.Dispose();
    }
}
