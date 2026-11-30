using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Logic.Nav.Air;
using Provenance.Core.Logic.Nav.Ground;

namespace Provenance.Core.Logic.Nav.Maps;

/// <summary>
/// Provenance's own maps of the zone the character is in: the game side tells it when a zone is entered (with what
/// it places, read from memory) and left, and where the character is; it builds and saves the zone's map in the
/// background (<see cref="MapSession"/>) and answers the questions of <see cref="INavMaps"/>. Entering, leaving and
/// the settings are for the framework thread; the questions may come from any thread.
/// </summary>
public sealed class NavMaps : INavMaps, IDisposable
{
    /// <summary>No path question waits longer than this for its tiles, whatever it asks for.</summary>
    public static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(100);

    private readonly MapEnvironment env;
    private readonly object gate = new();
    private readonly List<MapSession> stopping = new();
    private volatile MapSession? session;
    private volatile bool enabled;
    private volatile MapPath? lastPath;
    private ZoneLayout? layout;
    private Vector3 at;

    public NavMaps(MapEnvironment env) => this.env = env;

    /// <summary>"Use Provenance's own navigation": off builds nothing and answers <see cref="NavStatus.Off"/>.</summary>
    public bool Enabled
    {
        get => enabled;
        set
        {
            lock (gate)
            {
                if (enabled == value) return;
                enabled = value;
                StopCurrent(save: true);
                if (value && layout != null) StartLocked();
            }
        }
    }

    /// <summary>How hard to work ("Map building"); takes effect at once, also on a zone being built.</summary>
    public WorkerPlan Plan
    {
        get => env.Plan;
        set
        {
            env.Plan = value;
            session?.SetPlan(value);
        }
    }

    public MapProgress Progress
    {
        get
        {
            if (!enabled) return MapProgress.Off;
            return session?.Progress ?? new MapProgress(0, MapPhase.Waiting, 0, 0, FlightState.Waiting);
        }
    }

    /// <summary>What this zone's map counts (zeros with no zone).</summary>
    public MapCounts Counts => session?.Counts ?? default;

    /// <summary>The territory being mapped, 0 with none.</summary>
    public uint Territory => session?.Layout.Territory ?? 0;

    /// <summary>The zone's ground map as built so far, for drawing; null with no zone.</summary>
    public GroundMap? Ground => session?.Ground;

    public MapPath? LastPath => lastPath;

    /// <summary>The character is in a zone that has loaded: its map is built (or taken from the saved one) from here.</summary>
    public void Enter(ZoneLayout zone, Vector3 position)
    {
        lock (gate)
        {
            StopCurrent(save: true);
            layout = zone;
            at = position;
            if (enabled) StartLocked();
        }
    }

    /// <summary>The zone is left (or is loading): its build stops after the tiles under way, and what was built is saved.</summary>
    public void Leave()
    {
        lock (gate)
        {
            StopCurrent(save: true);
            layout = null;
        }
    }

    /// <summary>Where the character is now: the tiles left are built nearest to it first.</summary>
    public void Focus(Vector3 position)
    {
        at = position;
        session?.Focus(position);
    }

    /// <summary>
    /// Deletes every saved map, then builds the current zone again from nothing. In the background: the zone's build
    /// is stopped without saving, and the files go once it has stopped (between tiles; at most a few seconds), so it
    /// can't write its map back afterwards. Doesn't block the caller.
    /// </summary>
    public Task ClearSaved()
    {
        MapSession? old;
        lock (gate)
        {
            old = session;
            StopCurrent(save: false);
            clearing++;
        }
        return Task.Run(() =>
        {
            old?.Settled.WaitOne(TimeSpan.FromSeconds(5));
            try
            {
                env.Store?.Clear();
                env.Log("saved maps cleared");
            }
            catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
            {
                env.Log("clearing the saved maps failed: " + e.Message);
            }
            lock (gate)
            {
                clearing--;
                if (enabled && layout != null && session == null) StartLocked();
            }
        });
    }

    private int clearing;

    /// <summary>Saved maps are being cleared right now.</summary>
    public bool Clearing
    {
        get { lock (gate) return clearing > 0; }
    }

    /// <summary>How many zones are saved and how many bytes they take (reads the folder: not every frame).</summary>
    public (int Zones, long Bytes) SavedSize()
    {
        try { return env.Store?.Size() ?? (0, 0); }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException) { return (0, 0); }
    }

    /// <summary>Waits until every build (the current one and those being stopped) has finished and saved; false on timeout.</summary>
    public bool WaitSettled(TimeSpan timeout)
    {
        var clock = Stopwatch.StartNew();
        List<MapSession> all;
        lock (gate)
        {
            all = new List<MapSession>(stopping);
            if (session != null) all.Add(session);
        }
        foreach (var s in all)
        {
            var left = timeout - clock.Elapsed;
            if (left < TimeSpan.Zero || !s.Settled.WaitOne(left)) return false;
        }
        lock (gate) stopping.RemoveAll(s => s.Settled.WaitOne(0));
        return true;
    }

    private void StartLocked()
    {
        var s = new MapSession(layout!, env, at);
        session = s;
        s.Start();
    }

    private void StopCurrent(bool save)
    {
        var s = session;
        session = null;
        if (s == null) return;
        s.Stop(save);
        stopping.RemoveAll(o => o.Settled.WaitOne(0));
        stopping.Add(s);
    }

    /// <summary>Stops building and waits a few seconds for the last save.</summary>
    public void Dispose()
    {
        lock (gate) StopCurrent(save: true);
        if (!WaitSettled(TimeSpan.FromSeconds(5))) env.Log("a map build was still finishing when Provenance unloaded");
    }

    // ---- Questions ----

    /// <summary>The session to answer from, or why there is none.</summary>
    private NavStatus? Unanswerable(out MapSession? s)
    {
        s = session;
        if (!enabled) return NavStatus.Off;
        if (s == null) return NavStatus.NotReady;
        return s.Phase is MapPhase.NotMapped or MapPhase.Failed ? NavStatus.NotMapped : null;
    }

    /// <summary>Ready when every tile under the box is built; otherwise those tiles go first.</summary>
    private static bool Built(MapSession s, float minX, float minZ, float maxX, float maxZ)
    {
        var missing = new List<TileCoord>();
        if (s.Covered(minX, minZ, maxX, maxZ, missing)) return true;
        s.Want(missing);
        return false;
    }

    public NavAnswer<Vector3?> Nearest(Vector3 point, float halfXz, float halfY, bool walkOnly = false)
    {
        if (Unanswerable(out var s) is { } why) return new(why, null);
        if (!Built(s!, point.X - halfXz, point.Z - halfXz, point.X + halfXz, point.Z + halfXz)) return new(NavStatus.NotReady, null);
        return new(NavStatus.Ready, s!.Ground.Nearest(point, halfXz, halfY, walkOnly));
    }

    public NavAnswer<float?> HeightAt(float x, float z, float nearY, float within = 4f, bool walkOnly = false)
    {
        if (Unanswerable(out var s) is { } why) return new(why, null);
        if (!Built(s!, x, z, x, z)) return new(NavStatus.NotReady, null);
        return new(NavStatus.Ready, s!.Ground.HeightAt(x, z, nearY, within, walkOnly));
    }

    public NavAnswer<bool> Walkable(Vector3 a, Vector3 b)
    {
        if (Unanswerable(out var s) is { } why) return new(why, false);
        if (!Built(s!, MathF.Min(a.X, b.X) - 1, MathF.Min(a.Z, b.Z) - 1, MathF.Max(a.X, b.X) + 1, MathF.Max(a.Z, b.Z) + 1)) return new(NavStatus.NotReady, false);
        return new(NavStatus.Ready, s!.Ground.Walkable(a, b));
    }

    public Task<NavAnswer<GroundPath?>> FindPath(Vector3 from, Vector3 to, TimeSpan wait, CancellationToken cancel = default)
        => Guarded(() => SearchGround(from, to, wait, cancel), "a ground path");

    public Task<NavAnswer<AirPath?>> FlyPath(Vector3 from, Vector3 to, AirMode mode, TimeSpan wait, CancellationToken cancel = default)
        => Guarded(() => SearchAir(from, to, mode, wait, cancel), "a flight path");

    /// <summary>Runs a search on the thread pool; whatever goes wrong in it is logged and answered "not ready", never thrown at the asker.</summary>
    private Task<NavAnswer<T?>> Guarded<T>(Func<Task<NavAnswer<T?>>> search, string what) where T : class
        => Task.Run(async () =>
        {
            try
            {
                return await search().ConfigureAwait(false);
            }
            catch (Exception e)
            {
                env.Log($"{what} search failed: {e.GetType().Name}: {e.Message}");
                return new NavAnswer<T?>(NavStatus.NotReady, null);
            }
        });

    private async Task<NavAnswer<GroundPath?>> SearchGround(Vector3 from, Vector3 to, TimeSpan wait, CancellationToken cancel)
    {
        var deadline = Stopwatch.StartNew();
        var bound = wait < TimeSpan.Zero ? TimeSpan.Zero : wait > LongestWait ? LongestWait : wait;
        GroundPath? last = null;
        while (true)
        {
            if (Unanswerable(out var s) is { } why && why != NavStatus.NotReady) return new NavAnswer<GroundPath?>(why, null);
            if (s != null && s.Phase is MapPhase.Building or MapPhase.Ready)
            {
                var path = s.Ground.FindPath(from, to);
                if (path.End != PathEnd.NeedsTiles) return Answer(path);
                var waiting = path.Needed.Where(s.Pending).ToList();
                // Tiles outside the zone are never built: the search has gone as far as it can.
                if (waiting.Count == 0) return Answer(Settle(s, path, from));
                s.Want(waiting);
                last = path;
            }
            if (deadline.Elapsed >= bound || cancel.IsCancellationRequested) return new NavAnswer<GroundPath?>(NavStatus.NotReady, last);
            try { await Task.Delay(Poll, cancel).ConfigureAwait(false); }
            catch (OperationCanceledException) { return new NavAnswer<GroundPath?>(NavStatus.NotReady, last); }
        }
    }

    private NavAnswer<GroundPath?> Answer(GroundPath path)
    {
        if (path.Corners.Count > 0) lastPath = new MapPath(path.Corners, false, DateTime.UtcNow);
        return new NavAnswer<GroundPath?>(NavStatus.Ready, path);
    }

    /// <summary>A search that wants only tiles outside the zone ends as it would with them built (they hold nothing).</summary>
    private static GroundPath Settle(MapSession s, GroundPath path, Vector3 from)
    {
        if (path.Corners.Count > 0) return new GroundPath(PathEnd.Unreachable, path.Corners, null, path.Polygons, 0, path.Links);
        return new GroundPath(s.Ground.Nearest(from, 3f, 5f) == null ? PathEnd.StartOffMesh : PathEnd.GoalOffMesh);
    }

    private async Task<NavAnswer<AirPath?>> SearchAir(Vector3 from, Vector3 to, AirMode mode, TimeSpan wait, CancellationToken cancel)
    {
        var deadline = Stopwatch.StartNew();
        var bound = wait < TimeSpan.Zero ? TimeSpan.Zero : wait > LongestWait ? LongestWait : wait;
        while (true)
        {
            if (Unanswerable(out var s) is { } why && why != NavStatus.NotReady) return new NavAnswer<AirPath?>(why, null);
            if (s != null)
            {
                if (!s.Layout.Flight || s.Progress.Flight is FlightState.NotHere) return new NavAnswer<AirPath?>(NavStatus.NoFlightHere, null);
                if (s.Progress.Flight == FlightState.Failed) return new NavAnswer<AirPath?>(NavStatus.NotMapped, null);
                if (s.Air is { } map)
                {
                    var path = map.Find(from, to, mode);
                    if (path.Points.Count > 0) lastPath = new MapPath(path.Points.Select(p => p.Position).ToList(), true, DateTime.UtcNow);
                    return new NavAnswer<AirPath?>(NavStatus.Ready, path);
                }
            }
            if (deadline.Elapsed >= bound || cancel.IsCancellationRequested) return new NavAnswer<AirPath?>(NavStatus.NotReady, null);
            try { await Task.Delay(Poll, cancel).ConfigureAwait(false); }
            catch (OperationCanceledException) { return new NavAnswer<AirPath?>(NavStatus.NotReady, null); }
        }
    }
}
