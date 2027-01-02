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

internal enum RouteCoverage { Unverified, MissingTiles, Covered, Unavailable }

/// <summary>
/// Provenance's own maps of the zone the character is in: the game side tells it when a zone is entered (with what
/// it places, read from memory) and left, and where the character is; it builds and saves the zone's map in the
/// background (<see cref="MapSession"/>) and answers the questions of <see cref="INavMaps"/>. Entering, leaving and
/// the settings are for the framework thread and never wait long; the questions may come from any thread.
/// </summary>
public sealed class NavMaps : INavMaps, IDisposable
{
    /// <summary>No path question waits longer than this for its tiles, whatever it asks for.</summary>
    public static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(100);
    /// <summary>Unloading waits at most this long for the map threads to end.</summary>
    private static readonly TimeSpan UnloadWait = TimeSpan.FromSeconds(1);

    private readonly MapEnvironment env;
    private readonly object gate = new();
    /// <summary>Visits being stopped, until they have saved: then they are let go (their maps with them).</summary>
    private readonly List<MapSession> stopping = new();
    private volatile MapSession? session;
    private volatile bool enabled;
    private volatile bool yardPending;
    private volatile bool wardUnavailable;
    private volatile uint unmappedWard;
    private volatile bool wardIdentityUnknown;
    private long yardRevision;
    private volatile MapPath? lastPath;
    private ZoneLayout? layout;
    private Vector3 at;
    private int clearing;
    private bool disposed;

    public NavMaps(MapEnvironment env) => this.env = env;

    private SavedZoneMaps? saved;

    /// <summary>
    /// Other zones' saved maps, loaded for the teleport choice (<see cref="Move.ZoneTravelTimes"/>), within a quarter of the map building's
    /// memory budget (<see cref="MapEnvironment.MemoryBudget"/>): 128 MB, about two big zones' maps. A zone the character enters is let go
    /// (its live map answers there), and again once a visit has ended (what it saved is read next time).
    /// </summary>
    public SavedZoneMaps SavedMaps
    {
        get
        {
            lock (gate) return saved ??= new SavedZoneMaps(env.Store, env.Ground, env.Fixes, env.MemoryBudget / 4, line => env.Log(line), MapSession.Guard(env)) { WaySearch = env.WaySearch };
        }
    }

    /// <summary>Off builds nothing and answers <see cref="NavStatus.Off"/>; the game side switches it on, the lab tool and tests as they need.</summary>
    public bool Enabled
    {
        get => enabled;
        set
        {
            lock (gate)
            {
                if (enabled == value || disposed) return;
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

    /// <summary>Which search finds the ways over the ground, from the next question on: in this zone, in the next ones and in the saved maps loaded.</summary>
    public WaySearch WaySearch
    {
        get => env.WaySearch;
        set
        {
            if (env.WaySearch == value) return;
            lock (gate)
            {
                env.WaySearch = value;
                if (session is { } visit) visit.Ground.WaySearch = value;
                if (saved is { } others) others.WaySearch = value;
            }
        }
    }

    public MapProgress Progress
    {
        get
        {
            if (!enabled) return MapProgress.Off;
            if (unmappedWard != 0) return new MapProgress(unmappedWard, MapPhase.NotMapped, 0, 0, FlightState.NotHere);
            return session?.Progress ?? new MapProgress(0, MapPhase.Waiting, 0, 0, FlightState.Waiting);
        }
    }

    internal NavStatus? BlockingStatus => Unanswerable(out _);
    internal string? RouteProblemFor(uint territory) => !enabled || Territory == territory
        ? MapReadiness.Reason(BlockingStatus ?? NavStatus.Ready) : null;
    internal string? ReadinessProblem => MapReadiness.Reason(enabled && unmappedWard != 0
        ? NavStatus.WardUnavailable : BlockingStatus ?? NavStatus.Ready);

    /// <summary>What this zone's map counts (zeros with no zone).</summary>
    public MapCounts Counts => session?.Counts ?? default;

    /// <summary>The territory being mapped, 0 with none.</summary>
    public uint Territory => session?.Layout.Territory ?? unmappedWard;
    public IReadOnlyList<string> AppliedFixIds => session?.AppliedFixIds ?? Array.Empty<string>();

    /// <summary>
    /// The map a plan is made on, as <see cref="MapFingerprints.Line"/> writes it: the ground tiles in a box (the one the lab
    /// tool builds for the trip's replay), and the flight map. Reads only what is built, of the map the plan was made on (its
    /// snapshot, not the session now: a ward refreshed meanwhile is another map).
    /// </summary>
    internal string MapPrint(TripSnapshot trip, Func<GroundSettings, (TileCoord Low, TileCoord High)> box)
    {
        if (trip.Visit is not { } visit) return "no map";
        var (low, high) = box(visit.Ground.Settings);
        var (tiles, print) = MapFingerprints.Ground(visit.Ground, low, high);
        return MapFingerprints.Line(tiles, print, visit.FlightPrint);
    }

    /// <summary>The zone's ground map as built so far, for drawing; null with no zone.</summary>
    public GroundMap? Ground => session?.Ground;

    /// <summary>Changes when the ward or its observed arrangement changes. A Place adjustment belongs to this revision.</summary>
    public long YardRevision => Interlocked.Read(ref yardRevision);

    /// <summary>The ward and division whose current arrangement has been accepted and compared to the fixed layout.</summary>
    public YardVisit? CurrentYard => !wardIdentityUnknown && !yardPending && session is { YardCompared: true } visit ? visit.Layout.Yard?.Visit : null;

    /// <summary>The accepted ward and the ground around the requested spot are both ready. A missing tile is brought forward.</summary>
    public NavStatus YardReady(uint territory, Vector3 point, float radius)
    {
        if (Unanswerable(out var visit) is { } why) return why;
        if (visit!.Layout.Territory != territory || !visit.Layout.OutdoorWard || yardPending
            || visit.Layout.Yard == null || !visit.YardCompared) return NavStatus.NotReady;
        return Built(visit, Area.Round(point, radius)) ? NavStatus.Ready : NavStatus.NotReady;
    }

    /// <summary>A missing ward identity suspends queries. Only a confirmed new visit retires the map and its gate budget.</summary>
    internal bool ObserveWard(WardGateReads gates, YardVisit? current)
    {
        if (current is { } ward && gates.Enter(ward))
        {
            Leave();
            return true;
        }
        var unknown = current == null;
        if (wardIdentityUnknown != unknown)
        {
            wardIdentityUnknown = unknown;
            Interlocked.Increment(ref yardRevision);
        }
        return false;
    }

    internal void YardPending(bool pending, bool visitKnown = true)
    {
        if (yardPending == pending && wardUnavailable == !visitKnown) return;
        wardUnavailable = !visitKnown;
        yardPending = pending;
        Interlocked.Increment(ref yardRevision);
    }

    internal bool QuestGateAhead(Vector3 from, Vector3 to)
        => session is { } s && QuestGates.BlocksExit(s.ClosedQuestGates, from, to);

    internal sealed class TripSnapshot(MapSession? visit, Lazy<NavRules> rules)
    {
        public MapSession? Visit { get; } = visit;
        public Lazy<NavRules> Rules { get; } = rules;
        // The query worker records an actual wait for this plan; the movement thread reads it at the old route's end.
        public volatile bool WaitedForMap;
        /// <summary>The flight map its questions began on (<see cref="AirFor"/>).</summary>
        public volatile AirMap? Air;
        /// <summary>Told how long each wait for the map took (seconds), on the query's own worker: where the plan's time went.</summary>
        public Action<double>? Waited;
    }

    /// <param name="leftOut">The jumps and drops its paths may not take.</param>
    internal TripSnapshot SnapshotTrip(IReadOnlySet<uint>? leftOut = null)
    {
        var visit = session;
        // The adapter is created on the framework thread. Read learned costs once on the planning worker.
        return new(visit, new(() =>
        {
            var rules = visit == null ? NavRules.None : GroundRules(visit);
            return leftOut == null ? rules : rules with { BadLinks = leftOut };
        }));
    }

    // On a refresh both maps can initially describe the previous layout. The coordinator publishes
    // YardCompared for every zone after comparing its inherited tiles and reading the active gates.
    private bool TurnReady(MapSession visit) => !yardPending && visit.YardCompared && visit.Phase is MapPhase.Building or MapPhase.Ready
        && Unanswerable(out var current) == null && current == visit;

    internal bool Current(TripSnapshot trip) => trip.Visit is { } visit && TurnReady(visit);

    internal RouteCoverage RouteCoverageFor(uint territory, Vector3 from, Vector3 to)
    {
        var visit = session;
        if (visit != null && visit.Layout.Territory == territory && TurnReady(visit))
        {
            var covered = visit.RouteBuilt(from, to);
            if (TurnReady(visit)) return covered ? RouteCoverage.Covered : RouteCoverage.MissingTiles;
        }
        return RouteProblemFor(territory) == null ? RouteCoverage.Unverified : RouteCoverage.Unavailable;
    }

    internal bool GroundTurnClear(TripSnapshot trip, Vector3 from, Vector3 to)
        => trip.Visit is { } visit && TurnReady(visit)
            && !QuestGates.BlocksGroundTurn(visit.ClosedQuestGates, from, to, visit.Ground.Settings)
            && !visit.Fixes.TurnCrossesCost(from, to) && trip.Rules.Value.Learned?.TurnCrossesCost(from, to) != true
            && visit.Ground.GroundTurnClear(from, to) && TurnReady(visit);

    /// <summary>
    /// A walk on built ground from <paramref name="from"/> to <paramref name="to"/>, searched now on the caller's thread (a short
    /// way near the character): its corners when it reaches the goal, otherwise null, also while the map can't be asked.
    /// </summary>
    internal IReadOnlyList<Vector3>? WalkNow(TripSnapshot trip, Vector3 from, Vector3 to)
    {
        if (trip.Visit is not { } visit || !TurnReady(visit) || !visit.RouteBuilt(from, to)) return null;
        var path = visit.Ground.FindPath(from, to, 1f, 2f, trip.Rules.Value with { Links = GroundLinkUse.WalkOver });
        return path.End == PathEnd.Complete && TurnReady(visit) ? path.Corners : null;
    }

    /// <summary>
    /// A whole line of corners as <see cref="GroundTurnClear"/> answers each piece (closed quest gates, shipped fixes and
    /// learned stuck spots included), with the ground map asked once for all of them.
    /// </summary>
    internal bool GroundPathClear(TripSnapshot trip, IReadOnlyList<Vector3> points)
    {
        if (points.Count < 2 || trip.Visit is not { } visit || !TurnReady(visit)) return false;
        for (var i = 1; i < points.Count; i++)
        {
            var (from, to) = (points[i - 1], points[i]);
            if (QuestGates.BlocksGroundTurn(visit.ClosedQuestGates, from, to, visit.Ground.Settings)
                || visit.Fixes.TurnCrossesCost(from, to) || trip.Rules.Value.Learned?.TurnCrossesCost(from, to) == true) return false;
        }
        return visit.Ground.GroundPathClear(points) && TurnReady(visit);
    }

    /// <summary>
    /// The ground map's <see cref="GroundMap.GroundCurve"/> for a trip's plan, each piece of the placed line also held to what
    /// <see cref="GroundTurnClear"/> adds (closed quest gates, shipped fixes, learned stuck spots); null while the map can't be asked.
    /// </summary>
    internal IReadOnlyList<Vector3>? GroundCurve(TripSnapshot trip, IReadOnlyList<Vector3> points, float clearance)
    {
        if (trip.Visit is not { } visit || !TurnReady(visit) || visit.Ground.GroundCurve(points, clearance) is not { } placed) return null;
        for (var i = 1; i < placed.Count; i++)
        {
            var (from, to) = (placed[i - 1], placed[i]);
            if (QuestGates.BlocksGroundTurn(visit.ClosedQuestGates, from, to, visit.Ground.Settings)
                || visit.Fixes.TurnCrossesCost(from, to) || trip.Rules.Value.Learned?.TurnCrossesCost(from, to) == true) return null;
        }
        return TurnReady(visit) ? placed : null;
    }

    /// <summary>The ground map's <see cref="GroundMap.RandomPointWithin"/> for a trip's plan; null while the map can't be asked.</summary>
    internal Vector3? RandomPointWithin(TripSnapshot trip, Vector3 centre, float radius, float rise, ulong seed)
        => trip.Visit is { } visit && TurnReady(visit) && visit.Ground.RandomPointWithin(centre, radius, rise, seed) is { } point && TurnReady(visit) ? point : null;

    /// <summary>The ground map's <see cref="GroundMap.WallDistance"/> for a trip's plan; null while the map can't be asked.</summary>
    internal WallRoom? WallDistance(TripSnapshot trip, Vector3 point, float reach)
        => trip.Visit is { } visit && TurnReady(visit) && visit.Ground.WallDistance(point, reach) is { } room && TurnReady(visit) ? room : null;

    internal float? WalkHeight(TripSnapshot trip, Vector3 from, Vector3 to)
        => trip.Visit is { } visit && TurnReady(visit) && visit.Ground.WalkHeight(from, to) is { } y && TurnReady(visit) ? y : null;

    /// <summary>The ground map's <see cref="GroundMap.FreeWidth"/> for a trip's plan; null while the map can't be asked.</summary>
    internal SideRoom? FreeWidth(TripSnapshot trip, Vector3 from, Vector3 to, float reach)
        => trip.Visit is { } visit && TurnReady(visit) && visit.Ground.FreeWidth(from, to, reach) is { } room && TurnReady(visit) ? room : null;

    internal bool AirTurnClear(TripSnapshot trip, Vector3 from, Vector3 to)
        => trip.Visit is { } visit && TurnReady(visit) && AirFor(trip) is { } air
            && !QuestGates.BlocksAirTurn(visit.ClosedQuestGates, from, to, air.Settings) && air.Clear(from, to) && TurnReady(visit);

    /// <summary>The flight map's <see cref="AirMap.FreeAbove"/> for a trip's plan; null while the map can't be asked.</summary>
    internal float? AirFreeHeight(TripSnapshot trip, Vector3 from, Vector3 to)
        => trip.Visit is { } visit && TurnReady(visit) && AirFor(trip) is { } air && air.FreeAbove(from, to) is { } room && TurnReady(visit) ? room : null;

    /// <summary>A whole line of flight corners as <see cref="AirTurnClear"/> answers each piece, with the map's state looked at once.</summary>
    internal bool AirPathClear(TripSnapshot trip, IReadOnlyList<Vector3> points)
    {
        if (points.Count < 2 || trip.Visit is not { } visit || !TurnReady(visit) || AirFor(trip) is not { } air) return false;
        for (var i = 1; i < points.Count; i++)
        {
            var (from, to) = (points[i - 1], points[i]);
            if (QuestGates.BlocksAirTurn(visit.ClosedQuestGates, from, to, air.Settings) || !air.Clear(from, to)) return false;
        }
        return TurnReady(visit);
    }

    /// <summary>The zone's flight map once it is built (null before, with none, or with no zone); for planning trips.</summary>
    public AirMap? Air
    {
        get
        {
            var s = session;
            return enabled && s != null && s.Phase is MapPhase.Building or MapPhase.Ready ? s.Air : null;
        }
    }

    /// <summary>
    /// The flight map a trip's plan asks: the one its first question found, also once that map's small columns are there, so that all the
    /// plan's answers fit together. Another one (a collider was switched, another zone) takes its place at once.
    /// </summary>
    internal AirMap? AirFor(TripSnapshot trip)
    {
        if (Air is not { } now) return null;
        if (trip.Air is { } begun && begun.IsPartOf(now)) return begun;
        return trip.Air = now;
    }

    /// <summary>What the map holds over a goal no way was found to, for the debug log (<see cref="GoalColumn"/>); null with no zone mapped.</summary>
    public string? DescribeColumn(Vector3 goal) => session is { } s && enabled ? GoalColumn.Describe(Air, s.Layout.Pieces, goal) : null;

    public MapPath? LastPath => lastPath;

    /// <summary>Replace the displayed path with the chosen trip. A transfer with no drawable leg
    /// passes null to clear the previous trip, so a stale route cannot appear during the ride.</summary>
    public void Show(MapPath? path) => lastPath = path;

    /// <summary>Visits still stopping (for tests and the bug report).</summary>
    internal int Stopping
    {
        get { lock (gate) return stopping.Count; }
    }

    /// <summary>The character is in a zone that has loaded: its map is built (or taken from the saved one) from here.</summary>
    public void Enter(ZoneLayout zone, Vector3 position)
    {
        lock (gate)
        {
            StopCurrent(save: true);
            layout = zone;
            saved?.Forget(zone.Territory);
            unmappedWard = 0;
            wardIdentityUnknown = false;
            yardPending = zone.OutdoorWard && zone.Yard == null;
            wardUnavailable = yardPending;
            Interlocked.Increment(ref yardRevision);
            at = position;
            if (enabled && !disposed) StartLocked();
        }
    }

    /// <summary>
    /// The zone the character is in has switched colliders on or off (a quest step, a stage, a festival): read again
    /// as <paramref name="zone"/>, its map carries on. The tiles already built go on answering while the zone is read,
    /// and only those whose fingerprint changed are built again; the flight map is made again only when the zone's
    /// scene changed for it, the old one answering meanwhile. With no visit of that zone under way it is entered.
    /// </summary>
    public void Refresh(ZoneLayout zone, Vector3 position) => Refresh(zone, position, yardOnly: false);

    /// <summary>Only the ward's placed objects changed. Reuse its frozen base scene and check tiles by their new collision.</summary>
    public void RefreshYard(YardSnapshot yard, Vector3 position)
    {
        lock (gate)
        {
            if (layout is not { OutdoorWard: true } ward || ward.Territory != yard.Visit.Territory) return;
            var furnished = ward with { Yard = yard };
            // A new ward needs its own fixed plot exteriors. MapWatch supplies a fresh layout when it sees that move.
            if (ward.Yard is { } old && old.Visit != yard.Visit) { Leave(); return; }
            // Whether it counts yet is said by YardPending: the first list is built while it may still grow.
            Refresh(furnished, position, yardOnly: true);
        }
    }

    private void Refresh(ZoneLayout zone, Vector3 position, bool yardOnly)
    {
        lock (gate)
        {
            if (zone.OutdoorWard) Interlocked.Increment(ref yardRevision);
            var old = session;
            if (old == null || old.Layout.Territory != zone.Territory || !enabled || disposed)
            {
                StopCurrent(save: true);
                layout = zone;
                at = position;
                if (enabled && !disposed) StartLocked();
                return;
            }
            StopCurrent(save: true);
            layout = zone;
            at = position;
            var s = new MapSession(zone, env, position, onSettled: Settled, inherit: old, yardOnly: yardOnly);
            session = s;
            s.Start();
        }
    }

    /// <summary>The zone is left (or is loading): its build stops after the tiles under way, and what was built is saved.</summary>
    public void Leave() => Leave(0);

    internal void Leave(uint unavailableTerritory)
    {
        lock (gate)
        {
            StopCurrent(save: true);
            layout = null;
            unmappedWard = unavailableTerritory;
            wardIdentityUnknown = false;
            yardPending = false;
            wardUnavailable = false;
            Interlocked.Increment(ref yardRevision);
        }
    }

    /// <summary>Where the character is now: the tiles left are built nearest to it first.</summary>
    public void Focus(Vector3 position)
    {
        at = position;
        session?.Focus(position);
    }

    /// <summary>
    /// Deletes every saved map, then builds the current zone again from nothing. In the background: every visit is
    /// stopped without saving, and the files go once they have all ended (between tiles; at most a few seconds), so none
    /// can write its map back afterwards. Doesn't block the caller.
    /// </summary>
    /// <returns>True when every saved map is gone; false when some couldn't be deleted or clearing failed.</returns>
    public Task<bool> ClearSaved()
    {
        List<MapSession> ending;
        lock (gate)
        {
            StopCurrent(save: false);
            ending = new List<MapSession>(stopping);
            foreach (var s in ending) s.Stop(save: false);
            clearing++;
        }
        return Task.Run(() =>
        {
            var cleared = false;
            try
            {
                foreach (var s in ending) s.Settled.WaitOne(TimeSpan.FromSeconds(5));
                var left = env.Store?.Clear() ?? 0;
                saved?.ForgetAll();
                env.Log(left == 0 ? "saved maps cleared" : $"saved maps cleared but {left} file(s) couldn't be deleted");
                cleared = left == 0;
            }
            catch (Exception e)
            {
                env.Log("clearing the saved maps failed: " + e.GetType().Name);
            }
            lock (gate)
            {
                clearing--;
                if (enabled && !disposed && layout != null && session == null) StartLocked();
            }
            return cleared;
        });
    }

    /// <summary>Saved maps are being cleared right now.</summary>
    public bool Clearing
    {
        get { lock (gate) return clearing > 0; }
    }

    /// <summary>How many zones are saved and how many bytes they take, as last known (never touches the disk while it saves).</summary>
    public (int Zones, long Bytes) SavedSize()
    {
        try { return env.Store?.Size() ?? (0, 0); }
        catch (Exception) { return (0, 0); }
    }

    /// <summary>Waits until every visit (the current one and those being stopped) has finished and saved; false on timeout.</summary>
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
        return true;
    }

    /// <summary>One line on the maps for the bug report: the zone, its state and counts, the threads and the saved maps.</summary>
    public string Report(MapBuildSpeed speed, bool shown)
    {
        var p = Progress;
        var c = Counts;
        var (zones, bytes) = SavedSize();
        var plan = Plan;
        return $"Own navigation: building {speed} ({plan.Workers} threads, {plan.Priority}{(plan.EfficiencyCoresOnly ? ", efficiency cores" : "")}), "
               + $"ground search {WaySearch}, show path and map {(shown ? "on" : "off")}; map of zone {Territory}: {p.Words} ({p.TilesDone}/{p.TilesTotal} tiles, {c.Built} built, "
               + $"{c.Loaded} saved, {c.Problems} problems, {c.Failed} failed, flight {p.Flight}{(c.FlightLoaded ? " saved" : "")}); "
               + $"{Stopping} visit(s) still stopping; saved maps {zones} zones, {bytes / 1024} KB";
    }

    private void StartLocked()
    {
        // Saved maps being cleared: a visit now would read a file about to go (and could write it back). The clear starts
        // the visit when it is done, with the zone and place recorded here.
        if (clearing > 0) return;
        // The zone's previous visit, if it is still saving: the new one reads its map after it.
        var previous = stopping.LastOrDefault(s => s.Layout.Territory == layout!.Territory);
        var s = new MapSession(layout!, env, at, previous, Settled);
        session = s;
        s.Start();
    }

    /// <summary>A visit has ended and saved: it is let go, unless it is still the current one (a finished zone keeps its map).</summary>
    private void Settled(MapSession ended)
    {
        lock (gate)
        {
            stopping.Remove(ended);
            // The teleport choice may have loaded the zone's saved map after it was left and before this visit saved the newer one.
            saved?.Forget(ended.Layout.Territory);
        }
    }

    private void StopCurrent(bool save)
    {
        var s = session;
        session = null;
        if (s == null) return;
        s.Stop(save);
        if (!s.IsSettled) stopping.Add(s);
    }

    /// <summary>
    /// Provenance is unloading: nothing is saved from now on (what was saved last stays; at most a minute of building
    /// is lost), every visit is stopped, and their threads are given a second to end.
    /// </summary>
    public void Dispose()
    {
        List<MapSession> all;
        lock (gate)
        {
            disposed = true;
            env.Store?.Close();
            StopCurrent(save: false);
            all = new List<MapSession>(stopping);
        }
        saved?.Dispose();
        foreach (var s in all) s.Stop(save: false);
        if (!WaitSettled(UnloadWait)) env.Log("a map thread was still ending when Provenance unloaded");
    }

    // ---- Questions ----

    /// <summary>The visit to answer from, or why there is none.</summary>
    private NavStatus? Unanswerable(out MapSession? s)
    {
        s = session;
        if (!enabled) return NavStatus.Off;
        if (wardIdentityUnknown) return NavStatus.NotReady;
        if (s == null) return unmappedWard == 0 ? NavStatus.NotReady : NavStatus.WardUnavailable;
        if (s.Phase is MapPhase.NotMapped or MapPhase.Failed) return NavStatus.NotMapped;
        // Between edits, trips can still use the last accepted ward. Places wait for the settled arrangement.
        if (s.Layout.OutdoorWard && (wardUnavailable || s.Layout.Yard == null || !s.YardCompared)) return NavStatus.NotReady;
        return null;
    }

    /// <summary>Ready when every tile under the area is built; otherwise those tiles go first (not for <see cref="AskBuiltTilesOnly"/>).</summary>
    private static bool Built(MapSession s, Area area)
    {
        var missing = new List<TileCoord>();
        if (s.Covered(area, missing)) return true;
        if (!builtOnly.Value) s.Want(missing);
        return false;
    }

    private static readonly AsyncLocal<bool> builtOnly = new();

    /// <summary>
    /// From here on, the questions this flow asks (this task and those it awaits or starts, not its caller's) answer from the tiles already
    /// built: their missing tiles aren't put first, and a path search answers with what it reached instead of waiting for more. For the
    /// teleport choice's plans on the live map, which ask about far aetherytes and must not hold up the trip's own tiles.
    /// </summary>
    public static void AskBuiltTilesOnly() => builtOnly.Value = true;

    public NavAnswer<Vector3?> Nearest(Vector3 point, float halfXz, float halfY, bool walkOnly = false)
    {
        if (Unanswerable(out var s) is { } why) return new(why, null);
        if (!Built(s!, Area.Round(point, halfXz))) return new(NavStatus.NotReady, null);
        return new(NavStatus.Ready, s!.Ground.Nearest(point, halfXz, halfY, walkOnly));
    }

    /// <summary>
    /// The walkable point nearest <paramref name="point"/> within the box, of ground joined to where the character stands
    /// at <paramref name="from"/> (a closed pocket, such as the hollow inside a rock, is passed over; with <paramref name="crossings"/> not
    /// one that jumps, drops or doors lead onto).
    /// </summary>
    public NavAnswer<Vector3?> NearestJoined(Vector3 point, float halfXz, float halfY, Vector3 from, bool noPockets = false, bool crossings = false)
    {
        if (Unanswerable(out var s) is { } why) return new(why, null);
        var here = Built(s!, Area.Round(point, halfXz));
        if (!Built(s!, Area.Round(from, 1)) || !here) return new(NavStatus.NotReady, null);
        return new(NavStatus.Ready, s!.Ground.NearestJoined(point, halfXz, halfY, from, noPockets: noPockets, crossings: crossings));
    }

    /// <summary>
    /// The character's ground over a goal whose nearest floor is a sheet under it (<see cref="GroundMap.GroundOverSheet"/>); not ready
    /// where the ground round the goal or the character isn't built yet.
    /// </summary>
    public NavAnswer<Vector3?> GroundOverSheet(Vector3 goal, Vector3 floor, Vector3 from, float rise)
    {
        if (Unanswerable(out var s) is { } why) return new(why, null);
        var here = Built(s!, Area.Round(goal, 1));
        if (!Built(s!, Area.Round(from, 1)) || !here) return new(NavStatus.NotReady, null);
        return new(NavStatus.Ready, s!.Ground.GroundOverSheet(goal, floor, from, rise, complete: s.Phase == MapPhase.Ready));
    }

    /// <summary>
    /// Ground to stand on near a goal that stands on none (<see cref="GroundMap.StandIns"/>); empty where the ground round the goal or the
    /// character isn't built yet.
    /// </summary>
    public IReadOnlyList<Vector3> StandIns(Vector3 goal, float range, float rise, Vector3 from, Vector3 lean, int most)
    {
        if (Unanswerable(out var s) is not null || !Built(s!, Area.Round(goal, range)) || !Built(s!, Area.Round(from, 1))) return Array.Empty<Vector3>();
        return s!.Ground.StandIns(goal, range, rise, from, lean, most);
    }

    /// <summary>Whether the ground round a point is built (those tiles go first when not).</summary>
    public bool BuiltAround(Vector3 point, float half)
        => Unanswerable(out var s) == null && Built(s!, Area.Round(point, half));

    /// <summary>Whether the ground at a point is marked "no landing" (<see cref="GroundMap.NoLanding"/>); false while the map can't be asked.</summary>
    public bool NoLanding(Vector3 point) => Unanswerable(out var s) == null && s!.Ground.NoLanding(point);

    /// <summary>
    /// Whether the ground at a point is a small island of its own (a roof, a ledge, the top of a crate), counted over the
    /// tiles built round it.
    /// </summary>
    public NavAnswer<bool> SmallIsland(Vector3 point, float maxSpan = float.PositiveInfinity)
    {
        if (Unanswerable(out var s) is { } why) return new(why, false);
        if (!Built(s!, Area.Round(point, SmallIslandAround))) return new(NavStatus.NotReady, false);
        return new(NavStatus.Ready, s!.Ground.SmallIsland(point, maxSpan));
    }

    /// <summary>The tiles this far round a point are built before its island is counted (a small island lies within them).</summary>
    private const float SmallIslandAround = 16f;

    public NavAnswer<float?> HeightAt(float x, float z, float nearY, float within = 4f, bool walkOnly = false)
    {
        if (Unanswerable(out var s) is { } why) return new(why, null);
        if (!Built(s!, new Area(x, z, x, z))) return new(NavStatus.NotReady, null);
        return new(NavStatus.Ready, s!.Ground.HeightAt(x, z, nearY, within, walkOnly));
    }

    public NavAnswer<bool> Walkable(Vector3 a, Vector3 b)
    {
        if (Unanswerable(out var s) is { } why) return new(why, false);
        if (!Built(s!, Area.Spanning(a, b, 1))) return new(NavStatus.NotReady, false);
        return new(NavStatus.Ready, s!.Ground.Walkable(a, b));
    }

    public NavAnswer<bool> WalkableTo(Vector3 a, Vector3 b)
    {
        if (Unanswerable(out var s) is { } why) return new(why, false);
        if (!Built(s!, Area.Spanning(a, b, 1))) return new(NavStatus.NotReady, false);
        return new(NavStatus.Ready, s!.Ground.WalkableTo(a, b));
    }

    public Task<NavAnswer<GroundPath?>> FindPath(Vector3 from, Vector3 to, TimeSpan wait, CancellationToken cancel = default)
        => QueryGroundPath(from, to, wait, cancel, GroundLinkUse.All);

    /// <summary>A walk whose corners can be followed directly. Also used to prove a flight landing is on the goal's floor.</summary>
    internal Task<NavAnswer<GroundPath?>> FindWalkingPath(Vector3 from, Vector3 to, TimeSpan wait, CancellationToken cancel = default, TripSnapshot? trip = null)
        => QueryGroundPath(from, to, wait, cancel, GroundLinkUse.WalkOver, trip);

    /// <summary>The trip driver can take distinct jump and drop legs, both on foot and on a ground mount.</summary>
    internal Task<NavAnswer<GroundPath?>> FindTripPath(Vector3 from, Vector3 to, TimeSpan wait, CancellationToken cancel, TripSnapshot? trip = null)
        => QueryGroundPath(from, to, wait, cancel, GroundLinkUse.Movement, trip);

    /// <summary>A trip's path (<see cref="FindTripPath"/>) searched keeping away from <paramref name="avoid"/> (a second way for the trip).</summary>
    internal Task<NavAnswer<GroundPath?>> FindTripPathAvoiding(Vector3 from, Vector3 to, IReadOnlyList<Vector3> avoid, TimeSpan wait, CancellationToken cancel,
        TripSnapshot? trip = null)
        => QueryGroundPath(from, to, wait, cancel, GroundLinkUse.Movement, trip, new AvoidLine(avoid));

    internal void RejectGroundLink(uint territory, uint link)
    {
        var visit = session;
        if (visit?.Layout.Territory == territory) visit.Ground.RejectLink(link);
    }

    private NavRules GroundRules(MapSession visit)
    {
        var learned = env.LearnedCosts?.Invoke(visit.Layout.Territory);
        return learned == null && !visit.Fixes.HasCosts ? NavRules.None : new NavRules
        {
            StepCosts = visit.Fixes.HasCosts ? visit.Fixes : null, Learned = learned,
            Report = line => env.Log($"zone {visit.Layout.Territory}: {line}"),
        };
    }

    /// <param name="avoid">A line the search keeps away from; its paths aren't shown as the map's last path (they may never be walked).</param>
    private Task<NavAnswer<GroundPath?>> QueryGroundPath(Vector3 from, Vector3 to, TimeSpan wait, CancellationToken cancel, GroundLinkUse links, TripSnapshot? trip = null,
        AvoidLine? avoid = null)
    {
        NavAnswer<GroundPath?> Answer(GroundPath path)
        {
            // Only standalone queries publish their result. A trip publishes its chosen legs together,
            // even if an alternative or a landing check finishes later.
            if (trip == null && avoid == null && path.Corners.Count > 0)
                lastPath = new MapPath(path.Corners, false, DateTime.UtcNow);
            return new NavAnswer<GroundPath?>(NavStatus.Ready, path);
        }

        GroundPath? last = null;
        NavRules? rules = null;
        MapSession? visited = null;
        return Ask<GroundPath>("a ground path", wait, cancel, s =>
        {
            if (s.Phase is not (MapPhase.Building or MapPhase.Ready)) return null;
            if (visited != s)
            {
                visited = s;
                var costs = trip?.Visit == s ? trip.Rules.Value : GroundRules(s);
                rules = links == GroundLinkUse.All ? costs : costs with { Links = links };
                if (avoid != null) rules = rules with { Avoid = avoid };
            }
            // An end over a tile still to be built is put on the ground of a built neighbour up to three yalms away, which may lie behind a
            // wall or on another floor: a path found that way waits for the tile. Looked at before the search, so a tile added during it
            // only has the path searched again.
            var unbuilt = builtOnly.Value ? new List<TileCoord>() : new[] { to, from }.Select(s.Ground.Settings.TileOf).Where(s.Pending).ToList();
            var path = s.Ground.FindPath(from, to, rules: rules);
            if (path.End == PathEnd.Complete && unbuilt.Count > 0)
            {
                s.Want(unbuilt);
                last = path;
                return null;
            }
            if (path.End != PathEnd.NeedsTiles) return Answer(path);
            var waiting = path.Needed.Where(s.Pending).ToList();
            // Tiles outside the zone are never built: the search has gone as far as it can (as it has for a question on built tiles only).
            if (waiting.Count == 0 || builtOnly.Value) return Answer(Settle(s, path, from));
            s.Want(waiting);
            last = path;
            return null;
        }, () => visited is { Layout.OutdoorWard: true } && (Unanswerable(out var current) != null || current != visited) ? null : last, trip);
    }

    public Task<NavAnswer<AirPath?>> FlyPath(Vector3 from, Vector3 to, AirMode mode, TimeSpan wait, CancellationToken cancel = default)
        => Ask<AirPath>("a flight path", wait, cancel, s =>
        {
            if (!s.Layout.Flight) return new NavAnswer<AirPath?>(NavStatus.NoFlightHere, null);
            if (s.Progress.Flight == FlightState.Failed) return new NavAnswer<AirPath?>(NavStatus.NoFlightMap, null);
            if (s.Air is not { } map) return null;
            var path = map.Find(from, to, mode);
            if (path.Points.Count > 0) lastPath = new MapPath(path.Points.Select(p => p.Position).ToList(), true, DateTime.UtcNow);
            return new NavAnswer<AirPath?>(NavStatus.Ready, path);
        }, () => null);

    /// <summary>
    /// Asks <paramref name="step"/> again every <see cref="Poll"/> on the thread pool until it answers, the wait (at most
    /// <see cref="LongestWait"/>) runs out or the asker gives up (then "not ready", with <paramref name="sofar"/>).
    /// Whatever goes wrong is logged and answered "not ready", never thrown at the asker.
    /// </summary>
    private Task<NavAnswer<T?>> Ask<T>(string what, TimeSpan wait, CancellationToken cancel, Func<MapSession, NavAnswer<T?>?> step, Func<T?> sofar,
        TripSnapshot? trip = null) where T : class
    {
        var clock = Stopwatch.StartNew();
        var bound = wait < TimeSpan.Zero ? TimeSpan.Zero : wait > LongestWait ? LongestWait : wait;
        return Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    var why = Unanswerable(out var s);
                    if (why is { } no && no != NavStatus.NotReady) return new NavAnswer<T?>(no, null);
                    if (why == null && s != null && step(s) is { } answer)
                    {
                        if (s.Layout.OutdoorWard && (Unanswerable(out var current) != null || current != s))
                            return new NavAnswer<T?>(NavStatus.NotReady, null);
                        return answer;
                    }
                    var left = bound - clock.Elapsed;
                    if (left <= TimeSpan.Zero || cancel.IsCancellationRequested) return new NavAnswer<T?>(NavStatus.NotReady, sofar());
                    if (trip != null) trip.WaitedForMap = true;
                    var from = clock.Elapsed;
                    try { await Task.Delay(left < Poll ? left : Poll, cancel).ConfigureAwait(false); }
                    finally { trip?.Waited?.Invoke((clock.Elapsed - from).TotalSeconds); }
                }
            }
            catch (OperationCanceledException)
            {
                return new NavAnswer<T?>(NavStatus.NotReady, sofar());
            }
            catch (Exception e)
            {
                env.Log($"{what} search failed: {e.GetType().Name}");
                return new NavAnswer<T?>(NavStatus.NotReady, null);
            }
        });
    }

    /// <summary>A search that wants only tiles outside the zone ends as it would with them built (they hold nothing).</summary>
    private static GroundPath Settle(MapSession s, GroundPath path, Vector3 from)
    {
        if (path.Corners.Count > 0) return new GroundPath(PathEnd.Unreachable, path.Corners, null, path.Polygons, 0, path.Links)
        {
            RoutingCost = path.RoutingCost, CrossesRepeatedSpot = path.CrossesRepeatedSpot,
        };
        return new GroundPath(s.Ground.Nearest(from, 3f, 5f) == null ? PathEnd.StartOffMesh : PathEnd.GoalOffMesh);
    }
}
