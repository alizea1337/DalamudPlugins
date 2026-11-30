using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Numerics;
using System.Threading;
using Provenance.Core.Logic.Nav.Air;
using Provenance.Core.Logic.Nav.Ground;

namespace Provenance.Core.Logic.Nav.Maps;

/// <summary>What map building works with: the game's files, where maps are saved, the settings, and how hard to work.</summary>
public sealed class MapEnvironment
{
    /// <summary>The bytes of a game file by its path, or null (the game's data manager in game). Called from one background thread at a time per zone.</summary>
    public required Func<string, byte[]?> Files { get; init; }

    /// <summary>Where zones' maps are saved; null saves nothing.</summary>
    public IMapStore? Store { get; init; }

    public GroundSettings Ground { get; init; } = GroundSettings.Game;
    public AirSettings Air { get; init; } = new();

    /// <summary>How many threads build, at which priority. Can change while a zone builds.</summary>
    public WorkerPlan Plan { get; set; } = WorkerPlan.For(MapBuildSpeed.Normal, Environment.ProcessorCount, 0);

    /// <summary>For the log: zone numbers and counts only.</summary>
    public Action<string> Log { get; init; } = _ => { };

    /// <summary>
    /// Called on a builder's own thread when it starts and whenever the plan changes, after its priority is set: in
    /// game this keeps it on the efficiency cores for "gentle" (a hint the system may ignore).
    /// </summary>
    public Action<WorkerPlan>? OnWorkerPlan { get; init; }

    /// <summary>Called before each tile is worked on (tests hold the builders here).</summary>
    public Action<TileCoord>? BeforeTile { get; init; }

    /// <summary>The tiles this many tiles round the character count as near: the flight map is made once they are done.</summary>
    public int NearRadius { get; init; } = 2;

    /// <summary>While a zone builds, what is built is saved this often (and always when it ends or is left).</summary>
    public TimeSpan SaveEvery { get; init; } = TimeSpan.FromSeconds(60);
}

/// <summary>
/// One visit to a zone: its map read, built and saved in the background. A coordinating thread puts the scene
/// together (<see cref="SceneAssembler"/>), finds the tiles worth building, reads the saved map and starts the
/// builders; each builder takes the next tile (<see cref="TileQueue"/>: round the character first), takes it from the
/// saved map when its fingerprint still matches or builds it, and adds it to <see cref="Ground"/>. Once the tiles round
/// the character are done, the coordinator makes the flight map (or takes it from the saved map when the zone's scene
/// is unchanged). What is built is saved now and then, at the end, and when the zone is left. Stopping takes effect
/// between tiles: a tile under way is finished.
/// </summary>
internal sealed class MapSession
{
    /// <summary>At most this many lines about single tiles go to the log per visit; the rest are counted.</summary>
    private const int TileLogLines = 10;

    private readonly MapEnvironment env;
    private readonly CancellationTokenSource stop = new();
    private readonly Thread coordinator;
    private readonly List<Thread> workers = new();
    private readonly AutoResetEvent changed = new(false);
    private readonly object planGate = new();
    private readonly ConcurrentDictionary<TileCoord, SavedTile?> fresh = new();
    private readonly ManualResetEventSlim settled = new(false);

    private ZoneScene? scene;
    private HashSet<TileCoord>? zoneTiles;
    private TileQueue? queue;
    private HashSet<TileCoord> near = new();
    private Dictionary<TileCoord, SavedTile> saved = new();
    private SavedFlight? savedFlight, freshFlight;
    private bool flightVisited;
    private volatile AirMap? air;
    private volatile MapPhase phase = MapPhase.Reading;
    private volatile FlightState flight;
    private WorkerPlan plan;
    private WorkerPlan CurrentPlan { get { lock (planGate) return plan; } }
    private volatile bool saveOnStop = true;
    private int dirty;
    private int total, done, built, loaded, problems, failed, nearLeft, tileLines;
    private bool flightLoaded;
    private TileCoord focus;
    private readonly object focusGate = new();

    public MapSession(ZoneLayout layout, MapEnvironment env, Vector3 at)
    {
        Layout = layout;
        this.env = env;
        plan = env.Plan;
        focus = env.Ground.TileOf(at);
        Ground = new GroundMap(env.Ground);
        flight = layout.Flight ? FlightState.Waiting : FlightState.NotHere;
        coordinator = new Thread(Run) { IsBackground = true, Name = $"Provenance map {layout.Territory}", Priority = plan.Priority };
    }

    public ZoneLayout Layout { get; }

    /// <summary>The ground tiles built so far, joined into one map; empty while the zone is read.</summary>
    public GroundMap Ground { get; }

    /// <summary>The flight map once it is made; null before, or where nobody flies.</summary>
    public AirMap? Air => air;

    public MapPhase Phase => phase;

    public MapProgress Progress => new(Layout.Territory, phase, Volatile.Read(ref done), total, flight);

    public MapCounts Counts => new(Volatile.Read(ref built), Volatile.Read(ref loaded), Volatile.Read(ref problems), Volatile.Read(ref failed), flightLoaded);

    /// <summary>Set once the coordinator has finished (built, stopped or failed) and its last save is written.</summary>
    public WaitHandle Settled => settled.WaitHandle;

    public void Start() => coordinator.Start();

    /// <summary>
    /// Stops building: builders end after the tile under way, the flight map in the making is finished first (it can't
    /// be broken off). What was built is saved unless <paramref name="save"/> is false. Doesn't wait.
    /// </summary>
    public void Stop(bool save = true)
    {
        if (!save) saveOnStop = false;
        stop.Cancel();
        changed.Set();
        lock (planGate) Monitor.PulseAll(planGate);
    }

    /// <summary>The character is now here: the tiles left go out nearest to it first.</summary>
    public void Focus(Vector3 at)
    {
        var tile = env.Ground.TileOf(at);
        lock (focusGate)
        {
            focus = tile;
            queue?.Focus(tile);
        }
    }

    /// <summary>Puts these tiles first (those of the zone not yet taken).</summary>
    public void Want(IEnumerable<TileCoord> tiles) => queue?.Urgent(tiles);

    public void SetPlan(WorkerPlan value)
    {
        lock (planGate)
        {
            plan = value;
            Monitor.PulseAll(planGate);
        }
        changed.Set();
    }

    /// <summary>
    /// Whether every tile of the zone under the box (X and Z) is built. False while the zone is still read; the tiles
    /// missing are put in <paramref name="missing"/>.
    /// </summary>
    public bool Covered(float minX, float minZ, float maxX, float maxZ, List<TileCoord> missing)
    {
        missing.Clear();
        var tiles = zoneTiles;
        if (tiles == null) return false;
        var from = env.Ground.TileOf(minX, minZ);
        var to = env.Ground.TileOf(maxX, maxZ);
        // A box far larger than the zone would only loop over nothing.
        if ((long)(to.X - from.X + 1) * (to.Z - from.Z + 1) > 4096) return true;
        for (var z = from.Z; z <= to.Z; z++)
            for (var x = from.X; x <= to.X; x++)
            {
                var tile = new TileCoord(x, z);
                if (tiles.Contains(tile) && !Ground.Has(tile)) missing.Add(tile);
            }
        return missing.Count == 0;
    }

    /// <summary>Whether the tile belongs to the zone and is still to be built.</summary>
    public bool Pending(TileCoord tile) => zoneTiles is { } tiles && tiles.Contains(tile) && !Ground.Has(tile);

    private void Log(string line) => env.Log($"zone {Layout.Territory}: {line}");

    private void TileLog(string line)
    {
        if (Interlocked.Increment(ref tileLines) <= TileLogLines) Log(line);
    }

    private void Run()
    {
        var token = stop.Token;
        var clock = Stopwatch.StartNew();
        try
        {
            Log("reading (" + Layout + ")");
            var notes = new List<string>();
            var built = SceneAssembler.Build(Layout, env.Files, token, notes);
            if (notes.Count > 0) Log($"{notes.Count} collision file(s) missing or broken, first: {string.Join("; ", notes.GetRange(0, Math.Min(3, notes.Count)))}");
            scene = built;
            var tiles = GroundTileBuilder.TilesToBuild(built, env.Ground);
            token.ThrowIfCancellationRequested();
            if (tiles.Count == 0)
            {
                Log($"nothing to stand on ({built.Instances.Count} placed colliders): not mapped");
                flight = FlightState.NotHere;
                phase = MapPhase.NotMapped;
                return;
            }
            total = tiles.Count;
            ReadSaved(new HashSet<TileCoord>(tiles));

            var seeds = Layout.Aetherytes.Count > 0 ? new List<Vector3>(Layout.Aetherytes) : null;
            var flightPrint = Layout.Flight ? MapFingerprints.Flight(built, env.Air, seeds) : 0UL;

            lock (focusGate)
            {
                queue = new TileQueue(tiles, focus);
                near = TileQueue.Near(tiles, focus, env.NearRadius);
                nearLeft = near.Count;
            }
            zoneTiles = new HashSet<TileCoord>(tiles);
            phase = MapPhase.Building;
            Log($"{tiles.Count} tiles, {saved.Count} saved; read in {clock.ElapsedMilliseconds} ms");
            Spawn();
            // The saved flight map is unpacked once the builders are at work: the ground round the character comes first.
            if (Layout.Flight && savedFlight is { } keptFlight && keptFlight.Fingerprint == flightPrint)
            {
                try
                {
                    var map = MapPacking.Unpack(keptFlight);
                    map.Prepare();
                    air = map;
                    freshFlight = keptFlight;
                    flightVisited = true;
                    flightLoaded = true;
                    flight = FlightState.Ready;
                }
                catch (InvalidDataException e)
                {
                    Log("the saved flight map is damaged, making it again: " + e.Message);
                }
            }

            var lastSave = Stopwatch.StartNew();
            while (!token.IsCancellationRequested)
            {
                changed.WaitOne(500);
                if (token.IsCancellationRequested) break;
                if (flight == FlightState.Waiting && Volatile.Read(ref nearLeft) <= 0) MakeFlight(built, seeds, flightPrint);
                Spawn();
                if (Volatile.Read(ref done) >= total && flight is not (FlightState.Waiting or FlightState.Building)) break;
                if (Volatile.Read(ref dirty) != 0 && lastSave.Elapsed >= env.SaveEvery)
                {
                    Save();
                    lastSave.Restart();
                }
            }
            foreach (var worker in workers) worker.Join();
            if (!token.IsCancellationRequested && Volatile.Read(ref done) >= total)
            {
                phase = MapPhase.Ready;
                var c = Counts;
                Log($"ready in {clock.Elapsed.TotalSeconds:0.0} s: {c.Built} built, {c.Loaded} from the saved map, {c.Problems} with a problem, {c.Failed} failed; flight {flight}");
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            phase = MapPhase.Failed;
            Log($"map building failed: {e.GetType().Name}: {e.Message}");
        }
        finally
        {
            foreach (var worker in workers) worker.Join();
            if (saveOnStop && Volatile.Read(ref dirty) != 0) Save();
            // The scene is only needed while building: the questions use the finished maps.
            scene = null;
            // Nor are the tiles' bytes once the last save is written (nothing saves after this).
            fresh.Clear();
            saved = new Dictionary<TileCoord, SavedTile>();
            savedFlight = freshFlight = null;
            settled.Set();
        }
    }

    /// <summary>The zone's saved map: the tiles that are still part of the zone, and the flight map. A damaged file is set aside.</summary>
    private void ReadSaved(HashSet<TileCoord> tiles)
    {
        if (!Layout.Saved || env.Store?.Load(Layout.Territory) is not { } bytes) return;
        try
        {
            var archive = ZoneArchive.FromBytes(bytes);
            if (archive.Territory != Layout.Territory) throw new InvalidDataException($"it is the map of zone {archive.Territory}");
            foreach (var (coord, tile) in archive.Tiles)
                if (tiles.Contains(coord)) saved[coord] = tile;
            savedFlight = archive.Flight;
        }
        catch (InvalidDataException e)
        {
            Log("the saved map is damaged, building it again: " + e.Message);
            // A new file takes its place even if nothing else changes.
            Volatile.Write(ref dirty, 1);
        }
    }

    /// <summary>Starts builders until the plan's number of them exist (a lowered plan parks the extra ones).</summary>
    private void Spawn()
    {
        var wanted = CurrentPlan.Workers;
        // A builder that stopped on an error is replaced while there is work left.
        workers.RemoveAll(t => !t.IsAlive);
        while (workers.Count < wanted && queue is { Count: > 0 } && !stop.IsCancellationRequested)
        {
            var index = workers.Count;
            var thread = new Thread(() => Work(index)) { IsBackground = true, Name = $"Provenance map {Layout.Territory} #{index + 1}", Priority = CurrentPlan.Priority };
            workers.Add(thread);
            thread.Start();
        }
    }

    private void Work(int index)
    {
        var token = stop.Token;
        var builder = new GroundTileBuilder(env.Ground);
        WorkerPlan? applied = null;
        try
        {
            while (!token.IsCancellationRequested)
            {
                var p = CurrentPlan;
                if (index >= p.Workers)
                {
                    // Parked by a lowered plan; when the work runs out it ends like the others.
                    if (queue == null || queue.Count == 0) break;
                    lock (planGate) Monitor.Wait(planGate, 1000);
                    continue;
                }
                if (applied != p)
                {
                    applied = p;
                    try
                    {
                        Thread.CurrentThread.Priority = p.Priority;
                        env.OnWorkerPlan?.Invoke(p);
                    }
                    catch (Exception e)
                    {
                        // A hint the system refused: the builder works on as it is.
                        TileLog($"a builder couldn't take its priority or cores: {e.GetType().Name}: {e.Message}");
                    }
                }
                if (queue == null || !queue.TryTake(out var tile)) break;
                Process(builder, tile);
            }
        }
        catch (Exception e)
        {
            // Nothing may escape a builder's thread: it would end the game. Process counts every tile it takes.
            Log($"a builder stopped: {e.GetType().Name}: {e.Message}");
        }
        finally
        {
            changed.Set();
        }
    }

    private void Process(GroundTileBuilder builder, TileCoord coord)
    {
        try
        {
            env.BeforeTile?.Invoke(coord);
            var world = scene ?? throw new OperationCanceledException();
            var fingerprint = TileFingerprint.Of(world, coord, env.Ground);
            GroundTile? tile = null;
            SavedTile? packed = null;
            if (saved.TryGetValue(coord, out var kept) && kept.Fingerprint == fingerprint)
            {
                try
                {
                    tile = MapPacking.Unpack(kept, env.Ground);
                    packed = kept;
                    Interlocked.Increment(ref loaded);
                }
                catch (InvalidDataException e)
                {
                    TileLog($"saved tile {coord} is damaged, building it again: {e.Message}");
                }
            }
            if (tile == null)
            {
                tile = builder.Build(world, coord);
                Interlocked.Increment(ref built);
                packed = MapPacking.Pack(tile, out var why);
                if (why != null)
                {
                    Interlocked.Increment(ref problems);
                    TileLog(why);
                }
                Volatile.Write(ref dirty, 1);
            }
            Ground.Add(tile);
            fresh[coord] = packed;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            Interlocked.Increment(ref failed);
            TileLog($"tile {coord} failed: {e.GetType().Name}: {e.Message}");
        }
        finally
        {
            Interlocked.Increment(ref done);
            if (near.Contains(coord)) Interlocked.Decrement(ref nearLeft);
            changed.Set();
        }
    }

    private void MakeFlight(ZoneScene world, List<Vector3>? seeds, ulong fingerprint)
    {
        flight = FlightState.Building;
        var clock = Stopwatch.StartNew();
        try
        {
            Thread.CurrentThread.Priority = CurrentPlan.Priority;
            var map = AirMapBuilder.Build(world, env.Air, seeds, out _);
            map.Prepare();
            air = map;
            freshFlight = MapPacking.Pack(map, fingerprint);
            flightVisited = true;
            flight = FlightState.Ready;
            Volatile.Write(ref dirty, 1);
            Log($"flight map made in {clock.ElapsedMilliseconds} ms ({map.PlaceCount} places)");
        }
        catch (Exception e)
        {
            flightVisited = true;
            freshFlight = null;
            flight = FlightState.Failed;
            Log($"the flight map failed: {e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>
    /// Writes the zone's map: the saved tiles not visited yet as they were (they are checked next time), every tile
    /// visited as it is now (a tile with a problem is left out), and the flight map.
    /// </summary>
    private void Save()
    {
        if (!Layout.Saved || env.Store == null) return;
        Volatile.Write(ref dirty, 0);
        try
        {
            var all = new Dictionary<TileCoord, SavedTile>(saved);
            foreach (var (coord, packed) in fresh)
            {
                if (packed == null) all.Remove(coord);
                else all[coord] = packed;
            }
            var bytes = new ZoneArchive(Layout.Territory, all.Values, flightVisited ? freshFlight : savedFlight).ToBytes();
            env.Store.Save(Layout.Territory, bytes);
            Log($"saved {all.Count} tiles ({bytes.Length / 1024} KB)");
        }
        catch (Exception e)
        {
            // Whatever goes wrong, the coordinating thread ends normally (an exception escaping it would end the game).
            Log($"saving the map failed: {e.GetType().Name}: {e.Message}");
        }
    }
}
