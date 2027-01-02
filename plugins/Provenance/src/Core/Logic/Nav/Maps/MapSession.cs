using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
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
    public NavFixTable Fixes { get; init; } = NavFixTable.Empty;
    /// <summary>Immutable observations for one ground search, obtained on its worker thread.</summary>
    public Func<uint, StuckRouteCosts?>? LearnedCosts { get; init; }
    public AirSettings Air { get; init; } = new();

    /// <summary>How many threads build, at which priority. Can change while a zone builds.</summary>
    public WorkerPlan Plan { get; set; } = WorkerPlan.For(MapBuildSpeed.Normal, Environment.ProcessorCount, Environment.ProcessorCount, 0);

    /// <summary>Which search finds the ways over the ground (<see cref="NavMaps.WaySearch"/>).</summary>
    public WaySearch WaySearch { get; set; } = WaySearches.Default;

    /// <summary>For the log: zone numbers, counts and kinds of error only (no paths: they carry the Windows user name).</summary>
    public Action<string> Log { get; init; } = _ => { };

    /// <summary>
    /// Called on each map-building thread (the builders and the coordinator) when it starts and whenever the plan
    /// changes, after its priority is set: in game this keeps it on the efficiency cores for "gentle" (a hint the
    /// system may ignore).
    /// </summary>
    public Action<WorkerPlan>? OnWorkerPlan { get; init; }

    /// <summary>Called before each tile is worked on (tests hold the builders here).</summary>
    public Action<TileCoord>? BeforeTile { get; init; }

    /// <summary>Called once the flight map is there to fly on and before its small columns are made (tests hold or fail them here).</summary>
    public Action? BeforeSmallColumns { get; init; }

    /// <summary>The tiles this many tiles round the character count as near: the flight map is made once they are done.</summary>
    public int NearRadius { get; init; } = 2;

    /// <summary>While a zone builds, what is built is saved this often (and always when it ends or is left).</summary>
    public TimeSpan SaveEvery { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// The builders wait while the flight map is made: the two together are the memory peak of a big zone (the flight
    /// builder's few hundred megabytes on top of every builder's garbage).
    /// </summary>
    public bool HoldBuildersForFlight { get; init; } = true;

    /// <summary>
    /// How far the managed heap may grow over what it held when the visit began, in bytes, before the builders stop for
    /// the garbage collector: DotRecast makes a few megabytes of garbage per tile, much of it big arrays that the collector
    /// only takes back now and then, so without a limit the heap of a big zone's build climbs past 1.5 GB. 0: no limit.
    /// </summary>
    public long MemoryBudget { get; init; } = 512L << 20;

    /// <summary>At least this long between two collections asked for by the budget, however many tiles go by.</summary>
    public TimeSpan MemoryGap { get; init; } = TimeSpan.FromSeconds(10);
}

/// <summary>
/// One visit to a zone: its map read, built and saved in the background. A coordinating thread puts the scene
/// together (<see cref="SceneAssembler"/>), finds the tiles worth building, reads the saved map (after the zone's
/// previous visit has saved, so the newer map never loses tiles the older one wrote) and starts the builders; each
/// builder takes the next tile (<see cref="TileQueue"/>: round the character first), takes it from the saved map when
/// its fingerprint still matches or builds it, and adds it to <see cref="Ground"/>. Once the tiles round the character
/// are done, the coordinator makes the flight map (or takes it from the saved map when the zone's scene is unchanged).
/// What is built is saved now and then, at the end, and when the zone is left. Stopping takes effect between tiles (a
/// tile under way is finished) and between the flight builder's steps.
/// </summary>
/// <remarks>
/// Nothing may escape one of its threads (it would end the game): every thread's body catches everything and logs it,
/// a thread is only counted once it has started, and only started threads are waited for.
/// </remarks>
internal sealed class MapSession
{
    /// <summary>At most this many lines about single tiles go to the log per visit; the rest are counted.</summary>
    private const int TileLogLines = 10;
    /// <summary>A new visit waits at most this long for the previous visit of the zone to save.</summary>
    private static readonly TimeSpan PreviousWait = TimeSpan.FromSeconds(15);
    /// <summary>A visit's last save that failed is tried once more after this pause (another program held the file, say).</summary>
    private static readonly TimeSpan SaveAgainAfter = TimeSpan.FromMilliseconds(500);
    /// <summary>A change of the ground map tries this long to find it free of questions, then waits in line for it.</summary>
    private static readonly TimeSpan TryChangeFor = TimeSpan.FromSeconds(3);

    private readonly MapEnvironment env;
    private MapSession? previous;
    private readonly Action<MapSession>? onSettled;
    private readonly CancellationTokenSource stop = new();
    private readonly Thread coordinator;
    /// <summary>The builders by their slot: a slot is reused once its builder has ended.</summary>
    private readonly List<Thread?> slots = new();
    private readonly AutoResetEvent changed = new(false);
    private readonly object planGate = new();
    private readonly ConcurrentDictionary<TileCoord, SavedTile?> fresh = new();
    private readonly ManualResetEventSlim settled = new(false);
    private readonly ManualResetEventSlim building = new(true);
    private readonly MemoryGuard guard;
    private MapSession? inherit;
    private volatile WardGround? wardGround;
    /// <summary>
    /// A piece of the zone couldn't be read this time. What was read is mapped, but the saved map stays as it is: it may hold the piece
    /// (<see cref="Save"/>).
    /// </summary>
    private bool incomplete;
    private Dictionary<TileCoord, GroundSettings> furnished = [];
    private readonly ConcurrentQueue<TileCoord> busyGates = new();
    private volatile bool comparedYard;
    /// <summary>
    /// Held for each change of the ground map and to stop the visit, so nothing changes the map after <see cref="Stop"/> (a refresh hands it
    /// on to the next visit). Locks are taken in this order only: the map's owner's (<see cref="NavMaps"/>), this one, the ground map's
    /// own. Questions hold the ground map's alone and take neither of the others under it.
    /// </summary>
    private readonly object publishGate;
    /// <summary>
    /// The fingerprint of the scene for the air, once the zone is read (a later visit compares with it); until then that of the flight map
    /// taken over from the visit before.
    /// </summary>
    private ulong flightPrint;

    /// <summary>The fingerprint the zone's flight map is built for (0 before it is known, or with no flying here).</summary>
    public ulong FlightPrint => Volatile.Read(ref flightPrint);

    private ZoneScene? scene;
    private HashSet<TileCoord>? zoneTiles;
    // A refresh gets a new set because it queues absent tiles for another build.
    private readonly ConcurrentDictionary<TileCoord, byte> settledAbsent = new();
    private TileQueue? queue;
    private HashSet<TileCoord> near = new();
    private Dictionary<TileCoord, SavedTile> saved = new();
    private SavedFlight? savedFlight, freshFlight;
    /// <summary>The tile builder the saved map says built it (<see cref="ZoneArchive.Builder"/>; today's when there was none to read).</summary>
    private int? savedBuilder = TileFingerprint.BuilderVersion;
    private bool flightVisited;
    private volatile AirMap? air;
    /// <summary>
    /// <see cref="air"/> has its small columns: it is the zone's whole flight map. Written after it and read before it, so that a visit
    /// carrying on from this one never takes the map alone for the whole.
    /// </summary>
    private volatile bool airWhole;
    /// <summary>The flight map, or its small columns, are still to be made (the coordinating thread's own).</summary>
    private bool flightDue;
    private volatile MapPhase phase = MapPhase.Reading;
    private volatile FlightState flight;
    private WorkerPlan plan;
    private volatile bool saveOnStop = true;
    private int dirty;
    private int total, done, built, loaded, problems, failed, nearLeft, tileLines;
    private bool flightLoaded;
    private TileCoord focus;
    /// <summary>Where the character stood when the visit began.</summary>
    private readonly Vector3 startedAt;
    private readonly object focusGate = new();

    /// <param name="previous">The zone's visit before this one, still stopping: its save is waited for before the saved map is read.</param>
    /// <param name="onSettled">Called (on the coordinating thread) once the visit has ended and saved.</param>
    /// <param name="inherit">
    /// The same zone's visit this one carries on from (colliders were switched within the zone): its ground map and
    /// flight map go on answering while this visit reads the zone again, and only the tiles whose fingerprint changed
    /// are built again. It is also the previous visit whose save is waited for.
    /// </param>
    public MapSession(ZoneLayout layout, MapEnvironment env, Vector3 at, MapSession? previous = null, Action<MapSession>? onSettled = null,
        MapSession? inherit = null, bool yardOnly = false)
    {
        Layout = layout;
        Fixes = env.Fixes.For(layout.Territory);
        this.env = env;
        this.previous = inherit ?? previous;
        this.onSettled = onSettled;
        this.inherit = inherit;
        publishGate = inherit?.publishGate ?? new object();
        if (yardOnly) wardGround = inherit?.wardGround;
        plan = env.Plan;
        guard = Guard(env);
        focus = env.Ground.TileOf(at);
        startedAt = at;
        var territory = layout.Territory; // the map outlives this visit and must not keep its layout
        Ground = inherit?.Ground ?? new GroundMap(env.Ground) { WaySearch = env.WaySearch, Report = line => env.Log($"zone {territory}: {line}") };
        flight = layout.Flight ? FlightState.Waiting : FlightState.NotHere;
        flightDue = layout.Flight;
        if (inherit != null)
        {
            // Answers go on from the inherited maps until this visit knows what changed.
            zoneTiles = inherit.zoneTiles;
            closedQuestGates = inherit.closedQuestGates;
            airWhole = inherit.airWhole;
            air = inherit.air;
            flightPrint = inherit.flightPrint;
            if (layout.Flight && air != null) flight = FlightState.Ready;
            total = inherit.total;
            done = inherit.done;
            if (inherit.phase is MapPhase.Ready or MapPhase.Building) phase = inherit.phase;
        }
        coordinator = new Thread(Run) { IsBackground = true, Name = $"Provenance map {layout.Territory}", Priority = plan.Priority };
    }

    public ZoneLayout Layout { get; }
    public bool YardCompared => comparedYard;
    public ZoneFixes Fixes { get; }
    public IReadOnlyList<Box3> ClosedQuestGates => closedQuestGates;
    private volatile IReadOnlyList<Box3> closedQuestGates = Array.Empty<Box3>();
    private volatile (NavFix Fix, TileCoord[] Tiles)[] mappedFixes = [];
    public IReadOnlyList<string> AppliedFixIds => mappedFixes
        .Where(f => f.Fix.Link is { } link ? Ground.LinkJoined(link) : f.Tiles.Any(t => Ground.Tile(t) is { Problem: null }))
        .Select(f => f.Fix.Id).ToArray();

    /// <summary>The ground tiles built so far, joined into one map; empty while the zone is read.</summary>
    public GroundMap Ground { get; }

    /// <summary>The flight map once it is made; null before, or where nobody flies.</summary>
    public AirMap? Air => air;

    public MapPhase Phase => phase;

    public MapProgress Progress => new(Layout.Territory, phase, Volatile.Read(ref done), total, flight);

    public MapCounts Counts => new(Volatile.Read(ref built), Volatile.Read(ref loaded), Volatile.Read(ref problems), Volatile.Read(ref failed), flightLoaded);

    /// <summary>Set once the coordinator has finished (built, stopped or failed) and its last save is written.</summary>
    public WaitHandle Settled => settled.WaitHandle;

    public bool IsSettled => settled.IsSet;

    private WorkerPlan CurrentPlan
    {
        get { lock (planGate) return plan; }
    }

    /// <summary>Starts the coordinating thread; a thread that can't be started fails the visit (no exception).</summary>
    public void Start()
    {
        try
        {
            coordinator.Start();
        }
        catch (Exception e)
        {
            phase = MapPhase.Failed;
            Log($"map building couldn't start: {e.GetType().Name}");
            Settle();
        }
    }

    /// <summary>
    /// Stops building: builders end after the tile under way, the flight map in the making at its next step. What was
    /// built is saved unless <paramref name="save"/> is false. Doesn't wait.
    /// </summary>
    public void Stop(bool save = true)
    {
        if (!save) saveOnStop = false;
        lock (publishGate) stop.Cancel();
        changed.Set();
        building.Set();
        lock (planGate) Monitor.PulseAll(planGate);
    }

    /// <summary>The character is now here: the tiles left go out nearest to it first.</summary>
    public void Focus(Vector3 at)
    {
        var tile = env.Ground.TileOf(at);
        TileQueue? q;
        lock (focusGate)
        {
            focus = tile;
            q = queue;
        }
        q?.Focus(tile);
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
    /// Whether every tile of the zone under the area is built. False while the zone is still read; the tiles missing
    /// are put in <paramref name="missing"/>.
    /// </summary>
    public bool Covered(Area area, List<TileCoord> missing)
    {
        missing.Clear();
        var tiles = zoneTiles;
        if (tiles == null) return false;
        var from = env.Ground.TileOf(area.MinX, area.MinZ);
        var to = env.Ground.TileOf(area.MaxX, area.MaxZ);
        // An area far larger than the zone would only loop over nothing.
        if ((long)(to.X - from.X + 1) * (to.Z - from.Z + 1) > 4096) return true;
        for (var z = from.Z; z <= to.Z; z++)
            for (var x = from.X; x <= to.X; x++)
            {
                var tile = new TileCoord(x, z);
                if (tiles.Contains(tile) && AwaitingGround(tile)) missing.Add(tile);
            }
        return missing.Count == 0;
    }

    /// <summary>Whether the tile belongs to the zone and is still to be built.</summary>
    public bool Pending(TileCoord tile) => zoneTiles is { } tiles && tiles.Contains(tile) && AwaitingGround(tile);

    private bool AwaitingGround(TileCoord tile) => !Ground.Has(tile) && !settledAbsent.ContainsKey(tile);

    /// <summary>Prioritise unbuilt tiles in a band along the trip, including its endpoints. Only actual zone tiles matter.</summary>
    public bool RouteBuilt(Vector3 from, Vector3 to)
    {
        if (phase == MapPhase.Ready) return true;
        if (zoneTiles is not { } tiles) return false;
        var start = new Vector2(from.X, from.Z);
        var line = new Vector2(to.X, to.Z) - start;
        var lengthSq = line.LengthSquared();
        var size = env.Ground.TileSize;
        // Any tile touched by the line has its centre within half a tile diagonal.
        // Include another three yalms for snapping the endpoints to walkable ground.
        var radius = size * MathF.Sqrt(0.5f) + 3;
        var radiusSq = radius * radius;
        List<TileCoord>? missing = null;
        foreach (var tile in tiles)
        {
            var centre = new Vector2((tile.X + 0.5f) * size, (tile.Z + 0.5f) * size);
            var along = lengthSq == 0 ? 0 : Math.Clamp(Vector2.Dot(centre - start, line) / lengthSq, 0, 1);
            if (Vector2.DistanceSquared(centre, start + along * line) <= radiusSq && AwaitingGround(tile))
                (missing ??= []).Add(tile);
        }
        if (missing == null) return true;
        Want(missing);
        return false;
    }

    private void Log(string line) => env.Log($"zone {Layout.Territory}: {line}");

    private void TileLog(string line)
    {
        if (Interlocked.Increment(ref tileLines) <= TileLogLines) Log(line);
    }

    /// <summary>The plan's priority and cores for the calling thread; a refusal is logged, the thread works on as it is.</summary>
    private void Apply(WorkerPlan p)
    {
        try
        {
            Thread.CurrentThread.Priority = p.Priority;
            env.OnWorkerPlan?.Invoke(p);
        }
        catch (Exception e)
        {
            TileLog($"a map thread couldn't take its priority or cores: {e.GetType().Name}");
        }
    }

    private void Run()
    {
        var token = stop.Token;
        var clock = Stopwatch.StartNew();
        try
        {
            Apply(CurrentPlan);
            Log("reading (" + Layout + ")");
            var notes = new List<string>();
            incomplete = wardGround?.Incomplete == true;
            var fixedWorld = wardGround?.Scene ?? SceneAssembler.Build(Layout, env.Files, token, notes, unread: () => incomplete = true);
            closedQuestGates = Layout.ClosedGates(fixedWorld);
            var world = fixedWorld;
            List<TileCoord> tiles;
            if (Layout.OutdoorWard)
            {
                wardGround ??= new WardGround(fixedWorld, GroundTileBuilder.TilesToBuild(fixedWorld, env.Ground, Fixes), env.Ground, incomplete);
                world = wardGround.Furnish(Layout.Yard, env, token, notes, out tiles, out furnished);
            }
            else tiles = GroundTileBuilder.TilesToBuild(fixedWorld, env.Ground, Fixes);
            if (incomplete) Log("a collision file couldn't be read: this visit's map isn't saved");
            if (notes.Count > 0) Log($"{notes.Count} collision file(s) missing or broken, first: {string.Join("; ", notes.GetRange(0, Math.Min(3, notes.Count)))}");
            scene = world;
            // A house's inside takes in the collision the game has loaded (its furniture), which the test bench can't read: what
            // stands where the character stood goes to the log, for a map with no ground there (0.35.3 report).
            if (!Layout.Saved) Log("colliders " + SceneSpot.Describe(world, startedAt));
            if (Fixes.Entries.Count != 0)
            {
                var candidates = new List<(NavFix, TileCoord[])>();
                foreach (var fix in Fixes.Entries)
                {
                    var touches = tiles.Where(t => fix.Link is { } link
                        ? link.CarriedBy(t, env.Ground)
                        : GroundTileBuilder.SourceBox(world, t, env.Ground).Touches(fix.Bounds)).ToArray();
                    if (touches.Length != 0) candidates.Add((fix, touches));
                    else Log($"navigation fix {fix.Id} touches no mapped tile");
                }
                mappedFixes = candidates.ToArray();
            }
            token.ThrowIfCancellationRequested();
            if (tiles.Count == 0)
            {
                Log($"nothing to stand on ({world.Instances.Count} placed colliders): not mapped");
                flight = FlightState.NotHere;
                phase = MapPhase.NotMapped;
                return;
            }
            // The zone's previous visit may still be saving: wait for it, so this visit reads what it wrote.
            if (previous is { IsSettled: false } before) WaitHandle.WaitAny(new[] { before.Settled, token.WaitHandle }, PreviousWait);
            token.ThrowIfCancellationRequested();
            var zone = new HashSet<TileCoord>(tiles);
            ReadSaved(wardGround?.Tiles ?? zone);

            var seeds = Layout.Aetherytes.Count > 0 ? new List<Vector3>(Layout.Aetherytes) : null;
            flightPrint = Layout.Flight ? MapFingerprints.Flight(world, env.Air, seeds) : 0UL;
            if (Layout.Flight && inherit != null && inherit.flightPrint != flightPrint)
            {
                air = null;
                airWhole = false;
                flight = FlightState.Waiting;
            }

            // Carrying on from a visit of the same zone: its tiles that are still the same stay as they are (and go on
            // answering); only the rest is queued. Tiles no longer in the zone leave the map.
            var queued = tiles;
            var kept = 0;
            if (inherit != null)
            {
                foreach (var coord in Ground.Tiles())
                    if (!zone.Contains(coord)) RemoveOldTile(coord);
                queued = new List<TileCoord>();
                foreach (var coord in tiles)
                {
                    token.ThrowIfCancellationRequested();
                    var print = furnished.TryGetValue(coord, out var liveSettings)
                        ? TileFingerprint.Of(world, coord, liveSettings, Layout.Doors, Fixes)
                        : wardGround?.Fingerprint(coord, env.Ground, Layout.Doors, Fixes)
                          ?? TileFingerprint.Of(world, coord, env.Ground, Layout.Doors, Fixes);
                    if (Ground.Tile(coord) is { Problem: null } have
                        && (have.Fingerprint == print || have.FailedGateFingerprint == print
                            && have.Fingerprint == TileFingerprint.Of(world, coord, env.Ground, Layout.Doors, Fixes)))
                    {
                        kept++;
                        // Checked all the same: it counts towards today's builder stamp, as a tile this visit builds would.
                        if (saved.TryGetValue(coord, out var same) && same.Fingerprint == have.Fingerprint) fresh[coord] = same;
                        // The file lacks it (the last visit's save failed, or came after this one read the file): packed again. Never in a
                        // ward, whose tiles can hold the yards' furniture.
                        else if (Layout.Saved && env.Store != null && !incomplete && wardGround == null
                                 && MapPacking.Pack(have, env.Ground, out _) is { } again)
                        {
                            fresh[coord] = again;
                            Volatile.Write(ref dirty, 1);
                        }
                    }
                    else
                    {
                        // A route made before the switch must not continue through the old collider while rebuilding.
                        RemoveOldTile(coord);
                        queued.Add(coord);
                    }
                }
            }

            lock (focusGate)
            {
                queue = new TileQueue(queued, focus);
                near = TileQueue.Near(queued, focus, env.NearRadius);
                nearLeft = near.Count;
            }
            zoneTiles = zone;
            Interlocked.Exchange(ref loaded, kept);
            total = tiles.Count;
            Volatile.Write(ref done, kept);
            var whole = inherit is { airWhole: true };
            if (Layout.Flight && inherit is { air: { } inherited } && inherit.flightPrint == flightPrint)
            {
                // The zone's scene is the same for the air: the flight map stays (with its saved bytes, or packed again). One without its
                // small columns yet is flown on until the whole of it is made.
                air = inherited;
                flight = FlightState.Ready;
                if (whole)
                {
                    freshFlight = savedFlight?.Fingerprint == flightPrint ? savedFlight : MapPacking.Pack(inherited, flightPrint);
                    flightVisited = airWhole = true;
                    flightDue = false;
                }
            }
            else if (Layout.Flight) flight = FlightState.Waiting;
            phase = queued.Count == 0 && !flightDue ? MapPhase.Ready : MapPhase.Building;
            comparedYard = true; // Publish the phase and coverage of this visit together, after replacing inherited geometry.
            Log(inherit != null
                ? $"read again: {queued.Count} of {tiles.Count} tiles changed, flight map {(flightDue ? "to make again" : "unchanged")}; in {clock.ElapsedMilliseconds} ms"
                : $"{tiles.Count} tiles, {saved.Count} saved; read in {clock.ElapsedMilliseconds} ms");
            Spawn();
            // The saved flight map is unpacked once the builders are at work: the ground round the character comes first.
            if (flightDue && savedFlight is { } keptFlight && keptFlight.Fingerprint == flightPrint) UnpackFlight(keptFlight);

            var lastSave = Stopwatch.StartNew();
            while (!token.IsCancellationRequested)
            {
                changed.WaitOne(500);
                if (token.IsCancellationRequested) break;
                if (flightDue && Volatile.Read(ref nearLeft) <= 0) MakeFlight(world, seeds, flightPrint, token);
                Spawn();
                if (Volatile.Read(ref done) >= total && !flightDue) break;
                if (Volatile.Read(ref dirty) != 0 && lastSave.Elapsed >= env.SaveEvery)
                {
                    Save();
                    lastSave.Restart();
                }
            }
            JoinBuilders();
            if (!token.IsCancellationRequested && Volatile.Read(ref done) >= total)
            {
                RetryBusyGates(world, token);
                phase = MapPhase.Ready;
                var c = Counts;
                Log($"ready in {clock.Elapsed.TotalSeconds:0.0} s: {c.Built} built, {c.Loaded} from the saved map, {c.Problems} with a problem, {c.Failed} failed; flight {flight}; {BudgetStops} collection(s) asked for memory"
                    + (longestChangeWait >= 50 ? $"; longest wait for a search {longestChangeWait} ms" : ""));
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            phase = MapPhase.Failed;
            // A file of the zone that can't be read is named by its game path; of anything else only the kind of error.
            Log($"map building failed: {(e is InvalidDataException ? e.Message : e.GetType().Name)}");
        }
        finally
        {
            try
            {
                JoinBuilders();
                if (saveOnStop && Volatile.Read(ref dirty) != 0 && !Save())
                {
                    // Nothing saves after this, and what was built is let go below.
                    Thread.Sleep(SaveAgainAfter);
                    if (saveOnStop) Save();
                }
            }
            catch (Exception e)
            {
                Log($"ending the map building went wrong: {e.GetType().Name}");
            }
            Settle();
        }
    }

    /// <summary>Lets go of what only building needs, marks the visit settled and says so. Never throws.</summary>
    private void Settle()
    {
        // The scene is only needed while building, and the tiles' bytes only for saving: the questions use the maps.
        scene = null;
        previous = inherit = null;
        fresh.Clear();
        saved = new Dictionary<TileCoord, SavedTile>();
        savedFlight = freshFlight = null;
        savedBuilder = TileFingerprint.BuilderVersion;
        settled.Set();
        try { onSettled?.Invoke(this); }
        catch (Exception e) { Log($"a map visit's end couldn't be reported: {e.GetType().Name}"); }
    }

    /// <summary>Waits for every builder that was started (only those).</summary>
    private void JoinBuilders()
    {
        Thread?[] started;
        lock (slots) started = slots.ToArray();
        foreach (var thread in started)
            if (thread != null && thread.ThreadState != System.Threading.ThreadState.Unstarted) thread.Join();
    }

    /// <summary>The zone's saved map: the tiles that are still part of the zone, and the flight map. A damaged file is set aside.</summary>
    private void ReadSaved(HashSet<TileCoord> tiles)
    {
        if (!Layout.Saved || env.Store == null) return;
        try
        {
            using var file = env.Store.Open(Layout.Territory);
            if (file == null) return;
            var archive = ZoneArchive.Read(file);
            if (archive.Territory != Layout.Territory) throw new InvalidDataException($"it is the map of zone {archive.Territory}");
            foreach (var (coord, tile) in archive.Tiles)
                if (tiles.Contains(coord)) saved[coord] = tile;
            savedFlight = archive.Flight;
            savedBuilder = archive.Builder;
            // Saved again, even if nothing changes, with today's builder once every tile was checked: the teleport choice reads
            // other zones' maps by it.
            if (archive.Builder != TileFingerprint.BuilderVersion) Volatile.Write(ref dirty, 1);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            Log($"the saved map can't be used ({(e is InvalidDataException ? "damaged: " + e.Message : e.GetType().Name)}), building it again");
            // A new file takes its place even if nothing else changes.
            Volatile.Write(ref dirty, 1);
        }
    }

    /// <summary>Starts builders until the plan's number of them run, each in a free slot. A builder is counted once it has started.</summary>
    private void Spawn()
    {
        var wanted = CurrentPlan.Workers;
        lock (slots)
        {
            while (slots.Count < wanted) slots.Add(null);
            for (var slot = 0; slot < wanted && queue is { Count: > 0 } && !stop.IsCancellationRequested; slot++)
            {
                if (slots[slot] is { IsAlive: true }) continue;
                var index = slot;
                var thread = new Thread(() => Work(index)) { IsBackground = true, Name = $"Provenance map {Layout.Territory} #{slot + 1}", Priority = CurrentPlan.Priority };
                try
                {
                    thread.Start();
                    slots[slot] = thread;
                }
                catch (Exception e)
                {
                    Log($"a map builder couldn't start: {e.GetType().Name}");
                    return;
                }
            }
        }
    }

    private void Work(int index)
    {
        var token = stop.Token;
        try
        {
            var builder = new GroundTileBuilder(env.Ground);
            WorkerPlan? applied = null;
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
                    Apply(p);
                }
                guard.Check();
                // Held while the flight map is made (the memory peak); a stop lets go at once.
                building.Wait(token);
                if (queue == null || !queue.TryTake(out var tile)) break;
                Process(builder, tile);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            // Nothing may escape a builder's thread: it would end the game. Process counts every tile it takes.
            Log($"a builder stopped: {e.GetType().Name}");
        }
        finally
        {
            changed.Set();
        }
    }

    /// <summary>
    /// The memory budget (<see cref="MemoryGuard"/>): a background collection now and then, at most one per
    /// <see cref="MapEnvironment.MemoryGap"/>. Where the runtime has no background collector (concurrent collection
    /// off), a collection would stop the game's frame, so none is asked for.
    /// </summary>
    internal static MemoryGuard Guard(MapEnvironment env)
    {
        var clock = Stopwatch.StartNew();
        var background = System.Runtime.GCSettings.LatencyMode != System.Runtime.GCLatencyMode.Batch;
        return new MemoryGuard(background ? env.MemoryBudget : 0, env.MemoryGap, () => GC.GetTotalMemory(false),
            () => GC.Collect(2, GCCollectionMode.Forced, blocking: false), () => GC.CollectionCount(2), () => GC.GetGCMemoryInfo().HeapSizeBytes,
            () => clock.Elapsed, Thread.Sleep);
    }

    /// <summary>How often a collection was asked for (for the log).</summary>
    public int BudgetStops => guard.Collections;

    /// <summary>The longest a change to the ground map had to wait for searches so far, in milliseconds (written under <see cref="publishGate"/>).</summary>
    private long longestChangeWait;

    private void RemoveOldTile(TileCoord coord) => ChangeGround(wait => Ground.TryRemove(coord, wait));

    private void AddTile(GroundTile tile) => ChangeGround(wait => Ground.TryAdd(tile, wait));

    /// <summary>
    /// Changes the ground map unless the visit was stopped, checked together with each try under <see cref="publishGate"/>. Trying again and
    /// again, letting go of that gate in between, keeps a long search from holding up the game's frame: neither its small questions
    /// (a change waiting in line lets no new one in) nor <see cref="Stop"/> wait for it. Searches that follow each other without a gap
    /// could keep a tile out for good that way, so after <see cref="TryChangeFor"/> the change waits in line: for the searches running
    /// then, no longer.
    /// </summary>
    /// <param name="change">Makes the change, waiting at most the given milliseconds for the map; false when it was still in use.</param>
    private void ChangeGround(Func<int, bool> change)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            lock (publishGate)
            {
                stop.Token.ThrowIfCancellationRequested();
                if (change(clock.Elapsed < TryChangeFor ? 0 : Timeout.Infinite))
                {
                    longestChangeWait = Math.Max(longestChangeWait, clock.ElapsedMilliseconds);
                    return;
                }
            }
            Thread.Sleep(1);
        }
    }

    private void Process(GroundTileBuilder builder, TileCoord coord)
    {
        // Only the fixed ward tile can reach the archive, even on a cold first visit to a furnished plot. It is kept once
        // the map has taken the tile (or the visit stopped first): one the map turns away would fail again on every visit.
        SavedTile? packed = null;
        bool needsBase = false, ready = false;
        void Keep()
        {
            fresh[coord] = packed;
            if (needsBase) Volatile.Write(ref dirty, 1);
        }
        try
        {
            env.BeforeTile?.Invoke(coord);
            var combined = scene ?? throw new OperationCanceledException();
            var world = wardGround?.Scene ?? combined;
            var fingerprint = wardGround?.Fingerprint(coord, env.Ground, Layout.Doors, Fixes)
                ?? TileFingerprint.Of(world, coord, env.Ground, Layout.Doors, Fixes);
            GroundTile? tile = null;
            if (saved.TryGetValue(coord, out var kept) && kept.Fingerprint == fingerprint)
            {
                try
                {
                    tile = MapPacking.Unpack(kept, env.Ground);
                    packed = kept;
                }
                catch (InvalidDataException e)
                {
                    TileLog($"saved tile {coord} is damaged, building it again: {e.Message}");
                }
            }
            needsBase = tile == null && (wardGround == null || wardGround.Tiles.Contains(coord));
            if (needsBase)
            {
                tile = builder.Build(world, coord, Layout.Doors, Fixes);
                packed = MapPacking.Pack(tile, env.Ground, out var why);
                if (why != null)
                {
                    Interlocked.Increment(ref problems);
                    TileLog(why);
                }
            }
            ready = true;
            var liveSettings = furnished.GetValueOrDefault(coord);
            if (liveSettings != null)
            {
                stop.Token.ThrowIfCancellationRequested();
                var refine = liveSettings != env.Ground;
                var gateTile = refine
                    ? wardGround!.BuildGate(combined, coord, Layout.Doors, Fixes, stop.Token) : null;
                if (refine && gateTile == null) busyGates.Enqueue(coord);
                if (refine && (gateTile == null || gateTile.Problem != null))
                    TileLog($"garden gate tile {coord}: {gateTile?.Problem ?? "the fine builder is busy"}; using the usual resolution");
                tile = gateTile is { Problem: null } ? gateTile : builder.Build(combined, coord, Layout.Doors, Fixes);
                if (gateTile?.Problem != null) tile.FailedGateFingerprint = gateTile.Fingerprint;
                if (tile.Problem != null) { Interlocked.Increment(ref problems); TileLog(tile.Problem); }
            }
            if (tile == null)
            {
                Keep();
                settledAbsent.TryAdd(coord, 0);
                return;
            }
            if (needsBase || liveSettings != null) Interlocked.Increment(ref built);
            else Interlocked.Increment(ref loaded);
            AddTile(tile);
            Keep();
        }
        catch (OperationCanceledException)
        {
            if (ready) Keep();
        }
        catch (Exception e)
        {
            // Not saved, and any saved copy dropped: the next visit builds it again.
            fresh[coord] = null;
            Volatile.Write(ref dirty, 1);
            settledAbsent.TryAdd(coord, 0);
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

    // Competition for the fine builder can pass during this visit. Keep the ordinary tiles usable while retrying.
    private void RetryBusyGates(ZoneScene combined, CancellationToken token)
    {
        while (busyGates.TryDequeue(out var coord))
        {
            token.ThrowIfCancellationRequested();
            guard.Check();
            var tile = wardGround!.BuildGate(combined, coord, Layout.Doors, Fixes, token);
            if (tile == null) break; // The slot is still held after the bounded retry.
            if (tile.Problem == null)
            {
                AddTile(tile);
                continue;
            }
            lock (publishGate)
            {
                token.ThrowIfCancellationRequested();
                if (Ground.Tile(coord) is { } fallback) fallback.FailedGateFingerprint = tile.Fingerprint;
            }
        }
    }

    private void UnpackFlight(SavedFlight kept)
    {
        try
        {
            var map = MapPacking.Unpack(kept);
            map.Prepare();
            air = map;
            freshFlight = kept;
            flightVisited = airWhole = true;
            flightLoaded = true;
            flightDue = false;
            flight = FlightState.Ready;
        }
        catch (InvalidDataException e)
        {
            Log("the saved flight map is damaged, making it again: " + e.Message);
        }
    }

    /// <summary>
    /// Makes the zone's flight map in two steps: the map alone, which is flown on as soon as it is there and lets the tile builders go on, then the
    /// whole of it with its small columns, which takes its place and is the one saved.
    /// </summary>
    private void MakeFlight(ZoneScene world, List<Vector3>? seeds, ulong fingerprint, CancellationToken token)
    {
        if (air == null) flight = FlightState.Building;
        var clock = Stopwatch.StartNew();
        if (env.HoldBuildersForFlight) building.Reset();
        // The flight builder's own few hundred megabytes come on top of whatever the tiles left: clear that first.
        guard.Check();
        try
        {
            Apply(CurrentPlan);
            var map = AirMapBuilder.Build(world, env.Air, seeds, out _, cancel: token, aetheryteSeeds: true, alone: map =>
            {
                // The visit this one carries on from had it already.
                if (air == null)
                {
                    map.Prepare();
                    air = map;
                    flight = FlightState.Ready;
                    Log($"flight map ready after {clock.ElapsedMilliseconds} ms ({map.PlaceCount} places), its small columns follow");
                }
                building.Set();
                env.BeforeSmallColumns?.Invoke();
            });
            map.Prepare();
            air = map;
            freshFlight = MapPacking.Pack(map, fingerprint);
            flightVisited = airWhole = true;
            flightDue = false;
            flight = FlightState.Ready;
            Volatile.Write(ref dirty, 1);
            Log($"flight map made in {clock.ElapsedMilliseconds} ms ({map.PlaceCount} places, {map.FineCount} in small columns)");
        }
        catch (OperationCanceledException)
        {
            // Left before it was done: made again on the next visit.
            flight = air != null ? FlightState.Ready : FlightState.Waiting;
        }
        catch (Exception e)
        {
            // Without its small columns it is still flown on; it isn't saved, so the next visit makes the whole of it.
            flightVisited = true;
            freshFlight = null;
            flightDue = false;
            flight = air != null ? FlightState.Ready : FlightState.Failed;
            Log($"the flight map{(air != null ? "'s small columns" : "")} failed: {e.GetType().Name}: {e.Message}");
        }
        finally
        {
            building.Set();
        }
    }

    /// <summary>
    /// Writes the zone's map: the saved tiles not visited yet as they were (they are checked next time), every tile
    /// visited as it is now (a tile with a problem is left out), and the flight map. Never throws.
    /// </summary>
    /// <returns>False when writing failed: there is still something to save.</returns>
    private bool Save()
    {
        if (!Layout.Saved || env.Store == null || incomplete) return true;
        Volatile.Write(ref dirty, 0);
        try
        {
            var all = new Dictionary<TileCoord, SavedTile>(saved);
            foreach (var (coord, packed) in fresh)
            {
                if (packed == null) all.Remove(coord);
                else all[coord] = packed;
            }
            // Today's builder's stamp only once every saved tile was checked on this visit: the teleport choice trusts another zone's map
            // by the stamp alone, and the tiles not come to yet are kept as the older builder made them.
            var builder = saved.Keys.All(fresh.ContainsKey) ? TileFingerprint.BuilderVersion : savedBuilder;
            var archive = new ZoneArchive(Layout.Territory, all.Values, flightVisited ? freshFlight : savedFlight, builder);
            var clock = Stopwatch.StartNew();
            env.Store.Save(Layout.Territory, archive.Write);
            Log($"saved {all.Count} tiles in {clock.ElapsedMilliseconds} ms");
            return true;
        }
        catch (Exception e)
        {
            // Only the kind of error: an IO message carries the folder's path, and with it the Windows user name.
            Log($"saving the map failed: {e.GetType().Name}");
            Volatile.Write(ref dirty, 1);
            return false;
        }
    }
}

/// <summary>A stretch of the ground seen from above: X and Z, in yalms.</summary>
public readonly record struct Area(float MinX, float MinZ, float MaxX, float MaxZ)
{
    /// <summary>The area round a point, <paramref name="half"/> yalms each way.</summary>
    public static Area Round(Vector3 centre, float half) => new(centre.X - half, centre.Z - half, centre.X + half, centre.Z + half);

    /// <summary>The area holding both points, widened by <paramref name="margin"/>.</summary>
    public static Area Spanning(Vector3 a, Vector3 b, float margin)
        => new(MathF.Min(a.X, b.X) - margin, MathF.Min(a.Z, b.Z) - margin, MathF.Max(a.X, b.X) + margin, MathF.Max(a.Z, b.Z) + margin);
}
