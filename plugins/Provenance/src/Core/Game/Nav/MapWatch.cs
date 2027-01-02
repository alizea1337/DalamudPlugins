using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Dalamud.Game.ClientState.Conditions;
using Provenance.Core.Logic.Diagnostics;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Maps;

namespace Provenance.Core.Game.Nav;

/// <summary>
/// Provenance's own maps in game: watches which zone the character is in and tells the map service (<see cref="NavMaps"/>)
/// when one is entered (read from memory once it has loaded) or left, and where the character is; applies the
/// Navigation page's settings. Maps are saved under Provenance's config folder (<c>maps</c>). Framework thread; the
/// building itself runs on background threads.
/// </summary>
/// <remarks>
/// The zone is the one the layout names (<see cref="MapLayoutKey"/>), so its tiles are always filed under the
/// zone they were read from. Within a zone, colliders switched on or off (quest steps, Cosmic stages, festivals) are
/// noticed by a walk spread over frames (<see cref="ActiveWalk"/>); once a change has held for <see cref="Settle"/>
/// the zone is read again and its map carries on (<see cref="NavMaps.Refresh"/>): the tiles already built go on
/// answering, and only those whose fingerprint changed are built again. A collider that keeps switching never sets
/// off a re-read. A zone whose map failed is read again, twice at most (<see cref="FailedVisitRetry"/>).
/// Housing interiors (intended use 14) are read with the collision the game has
/// loaded, once its loading has settled (tried once a second, at most <see cref="HouseWait"/>), and are not saved:
/// furniture changes. Furniture moved afterwards is not followed (entering again maps the house again).
/// </remarks>
internal sealed class MapWatch : IDisposable, IReportSection
{
    /// <summary>A house is read once the game has loaded its collision, or after this long regardless.</summary>
    private static readonly TimeSpan HouseWait = TimeSpan.FromSeconds(15);
    /// <summary>How often a house waiting for its collision is tried again.</summary>
    private static readonly TimeSpan HouseRetry = TimeSpan.FromSeconds(1);
    /// <summary>A walk over the zone's switched colliders starts this often (each takes a few frames).</summary>
    private static readonly TimeSpan ActiveEvery = TimeSpan.FromSeconds(2);
    /// <summary>A change in the switched colliders is acted on once it has held this long.</summary>
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(10);
    private const uint HousingOutdoor = 13, HousingIndoor = 14;

    private readonly Configuration config;
    private readonly Stopwatch sinceFocus = Stopwatch.StartNew();
    private readonly Stopwatch sinceKey = Stopwatch.StartNew();
    private readonly Stopwatch sinceActive = Stopwatch.StartNew();
    private readonly Stopwatch sinceTry = Stopwatch.StartNew();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly ActiveWalk walk = new();
    private readonly SteadyChange layoutWait = new(TimeSpan.FromSeconds(5));
    private readonly YardReader yardReader = new();
    /// <summary>What stood in the wards visited since Provenance was loaded; never saved.</summary>
    private readonly Dictionary<YardVisit, IReadOnlyList<YardRecord>> lastYards = new();
    private YardChanges yard;
    private WardGateReads wardGates = new();
    private readonly Dictionary<PlotGateSource, ulong> boxCursors = new();
    private uint intendedUse;
    private SteadyChange steady = new(Settle);
    private readonly FailedVisitRetry failed = new();
    private bool walking;
    private MapLayoutKey? zoneKey;
    private MapLayoutKey? pendingKey;
    private Stopwatch? houseClock;
    private MapBuildSpeed? speed;
    private string? lastProblem;

    public MapWatch(Configuration config)
    {
        this.config = config;
        layoutWait.Reset(0);
        yard = new(lastYards);
        Experience = new NavigationExperience();
        Maps = new NavMaps(new MapEnvironment
        {
            Files = path => Services.Data.GetFile(path)?.Data,
            Fixes = ReadFixes(),
            LearnedCosts = Experience.Costs,
            Store = new FolderMapStore(Path.Combine(Services.PluginInterface.ConfigDirectory.FullName, "maps")),
            Plan = CpuCores.Plan(config.Navigation.BuildSpeed),
            WaySearch = WaySearches.For(config.Navigation.WaySearch),
            Log = line => DebugLog.Write("map", line),
            OnWorkerPlan = CpuCores.Apply,
        });
    }

    public NavigationExperience Experience { get; }
    public int Order => 50;
    public string What => "Navigation observations";
    public void Write(ReportWriter report) => Experience.Write(report, Maps);

    internal static NavFixTable ReadFixes()
    {
        try
        {
            using var stream = typeof(MapWatch).Assembly.GetManifestResourceStream("Provenance.Resources.nav-fixes.json")
                ?? throw new FileNotFoundException("Navigation fix table is missing.");
            using var reader = new StreamReader(stream);
            return NavFixTable.Read(reader.ReadToEnd());
        }
        catch (Exception e) when (e is IOException or JsonException)
        {
            DebugLog.Write("map", $"Ignored the navigation fix table ({e.Message}).");
            return NavFixTable.Empty;
        }
    }

    /// <summary>The maps and the questions they answer.</summary>
    public NavMaps Maps { get; }

    /// <summary>Every frame.</summary>
    public void Tick()
    {
        Experience.Tick();
        var nav = config.Navigation;
        if (speed != nav.BuildSpeed)
        {
            speed = nav.BuildSpeed;
            Maps.Plan = CpuCores.Plan(nav.BuildSpeed);
        }
        Maps.WaySearch = WaySearches.For(nav.WaySearch);
        Maps.Enabled = true;

        // Logged out, or on the way to another zone: that zone's build stops. A trip within the zone (the aethernet,
        // a teleport to another of its aetherytes) keeps it: the zone's layout stays as it was.
        var clientTerritory = Services.ClientState.TerritoryType;
        if (!Services.ClientState.IsLoggedIn
            || clientTerritory != 0 && (wardGates.Visit is { } ward && ward.Territory != clientTerritory
                || Maps.Territory != 0 && clientTerritory != Maps.Territory
                || pendingKey is { } pending && clientTerritory != pending.Territory))
        {
            if (zoneKey != null || pendingKey != null || wardGates.Visit.HasValue || Maps.Territory != 0) { Maps.Leave(); Forget(); }
            else layoutWait.Reset(0);
            return;
        }
        if (clientTerritory == 0)
        {
            LayoutGap();
            if (intendedUse == HousingOutdoor) Maps.ObserveWard(wardGates, null);
            return;
        }
        var c = Services.Condition;
        if (c[ConditionFlag.BetweenAreas] || c[ConditionFlag.BetweenAreas51])
        {
            if (intendedUse == HousingOutdoor) UnknownWard();
            layoutWait.Reset(0);
            return;
        }

        if (intendedUse == HousingOutdoor)
        {
            var currentWard = YardReader.Visit(clientTerritory);
            if (currentWard == null) { UnknownWard(); return; }
            ObserveWard(currentWard);
        }

        // The layout is checked four times a second (cheap); a house waiting for its collision once a second.
        if (sinceKey.Elapsed >= TimeSpan.FromMilliseconds(250) && (pendingKey == null || sinceTry.Elapsed >= HouseRetry))
        {
            sinceKey.Restart();
            if (ZoneReader.LayoutKey() is not { } layout)
            {
                LayoutGap();
                if (layoutWait.Observe(clientTerritory, clock.Elapsed))
                    DebugLog.Write("map", $"zone {clientTerritory}: still waiting for its layout ({ZoneReader.DescribeWait()})");
                return;
            }
            layoutWait.Reset(0);
            if (layout != zoneKey)
            {
                sinceTry.Restart();
                Enter(layout, reread: false);
            }
            else if (failed.Due(Maps.Progress.Phase, layout, clock.Elapsed))
            {
                DebugLog.Write("map", $"zone {layout.Territory}: its map failed; reading the zone again");
                Enter(layout, reread: true);
            }
        }

        if (intendedUse == HousingOutdoor && zoneKey.HasValue && Services.Objects.LocalPlayer is { } resident)
        {
            var territory = Maps.Territory;
            var snapshot = yardReader.Read(territory, intendedUse);
            var waited = !yard.Settled;
            var accepted = yard.Observe(snapshot, clock.Elapsed);
            if (waited && yard.Settled)
                DebugLog.Write("map", $"zone {territory}: the ward's {snapshot!.Records.Count} furnishings {(yard.AsLastVisit ? "are the last visit's, no wait" : "have stood still for the full wait")}");
            Maps.YardPending(yard.Pending, visitKnown: snapshot != null && yard.Settled);
            if (accepted != null) Maps.RefreshYard(accepted, resident.Position);
        }

        // A ward with unplaced gates has no published key. Hash its pending layout while speculative reads remain.
        var watchKey = zoneKey ?? (wardGates.WatchHash ? pendingKey : null);
        if (watchKey is { } current && (walking || sinceActive.Elapsed >= ActiveEvery))
        {
            walking = true;
            if (walk.Step(current) is { } hash)
            {
                walking = false;
                sinceActive.Restart();
                if (zoneKey == null)
                {
                    wardGates.ObserveHash(hash);
                    return;
                }
                var changed = steady.Observe(hash, clock.Elapsed) || Services.Objects.LocalPlayer is { } player && GateReader.PlotBecameReady(current, clock.Elapsed, player.Position);
                if (changed && ZoneReader.LayoutKey() == current)
                {
                    DebugLog.Write("map", $"zone {current.Territory}: collision changed; reading the zone again");
                    Enter(current, reread: true);
                }
            }
        }

        if (zoneKey != null && sinceFocus.ElapsedMilliseconds >= 500 && Services.Objects.LocalPlayer is { } me)
        {
            sinceFocus.Restart();
            Maps.Focus(me.Position);
        }
    }

    private void UnknownWard()
    {
        if (sinceKey.Elapsed >= TimeSpan.FromMilliseconds(250))
        {
            sinceKey.Restart();
            if (ZoneReader.LayoutKey() != (zoneKey ?? pendingKey)) LayoutGap();
        }
        Maps.ObserveWard(wardGates, null);
    }

    private bool ObserveWard(YardVisit? current)
    {
        if (!Maps.ObserveWard(wardGates, current)) return false;
        GateReader.Leave();
        yard = new(lastYards);
        pendingKey ??= zoneKey;
        zoneKey = null;
        lastProblem = null;
        StartWatch();
        return true;
    }

    private void LayoutGap()
    {
        if (zoneKey == null && pendingKey == null) return;
        if (intendedUse != HousingOutdoor)
        {
            Maps.Leave();
            Forget();
            return;
        }
        // Geometry belongs to the layout key. The gate history belongs to the ward and division.
        var unavailable = Maps.Progress.Phase == MapPhase.NotMapped && !wardGates.CanRead(clock.Elapsed);
        Maps.Leave(unavailable ? Maps.Territory : 0);
        GateReader.Leave();
        zoneKey = pendingKey = null;
        yard = new(lastYards);
        wardGates.LayoutGap();
        StartWatch();
    }

    private void Forget()
    {
        GateReader.Leave();
        wardGates = new();
        zoneKey = pendingKey = null;
        layoutWait.Reset(0);
        lastProblem = null;
        houseClock = null;
        if (intendedUse == HousingOutdoor) yard = new(lastYards);
        intendedUse = 0;
        StartWatch();
    }

    /// <summary>A new zone: the switched colliders' first full walk is taken as they are.</summary>
    private void StartWatch()
    {
        boxCursors.Clear();
        walk.Restart();
        walking = false;
        steady = new SteadyChange(Settle);
        sinceActive.Restart();
    }

    /// <summary>
    /// The zone as laid out now is new (or its switched colliders changed, <paramref name="reread"/>): read it and hand
    /// it over (a house once its collision has loaded).
    /// </summary>
    private void Enter(MapLayoutKey key, bool reread)
    {
        var territory = key.Territory;
        var row = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(territory);
        if (row is not { } zone || Services.Objects.LocalPlayer is not { } me) return;
        if (!reread && pendingKey != key)
        {
            if (zoneKey != null) Maps.Leave();
            StartWatch();
            if (intendedUse == HousingOutdoor) yard = new(lastYards);
            intendedUse = 0;
            zoneKey = null;
            pendingKey = key;
            houseClock = null;
        }
        var use = zone.TerritoryIntendedUse.RowId;
        intendedUse = use;
        if (use == HousingOutdoor)
        {
            var currentWard = YardReader.Visit(territory);
            if (ObserveWard(currentWard))
            {
                pendingKey = key;
                reread = false;
            }
            if (currentWard == null) return;
            if (!wardGates.CanRead(clock.Elapsed))
            {
                if (Maps.Progress.Phase != MapPhase.NotMapped)
                {
                    Maps.Leave(territory);
                    DebugLog.Write("map", $"zone {territory}: the solid plot gate could not be located; this ward cannot be routed");
                }
                if (!wardGates.Retry(clock.Elapsed, source => GateReader.ProbePlacement(key, source, boxCursors))) return;
            }
        }
        var flight = FlightRule.HasFlightMap(use, zone.AetherCurrentCompFlgSet.RowId);

        ZoneLayout? layout;
        string? why;
        if (use == HousingIndoor)
        {
            houseClock ??= Stopwatch.StartNew();
            var waited = houseClock.Elapsed >= HouseWait;
            if (ZoneReader.CollisionLoading() && !waited) return;
            var plain = ZoneReader.Read(key, zone.Bg.ExtractText(), flight: false, saved: false, out why, wardGates.LoadingPlots, clock.Elapsed);
            layout = plain == null ? null : ZoneReader.WithLive(plain, out why);
            // The collision scene stayed busy: map the house from its layout alone rather than not at all.
            if (layout == null && plain != null && waited)
            {
                DebugLog.Write("map", $"zone {territory}: the loaded collision couldn't be read ({why}); the house is mapped without its furniture");
                layout = plain;
            }
            if (layout == null) return;
        }
        else
        {
            var clock = Stopwatch.StartNew();
            layout = ZoneReader.Read(key, zone.Bg.ExtractText(), flight, saved: true, out why, wardGates.LoadingPlots, this.clock.Elapsed, use == HousingOutdoor ? wardGates : null);
            if (layout != null) DebugLog.Write("map", $"zone {territory}: laid out from memory in {clock.Elapsed.TotalMilliseconds:0} ms (framework thread)");
            if (layout == null)
            {
                if (use == HousingOutdoor && why == ZoneReader.UnknownGate)
                {
                    if (zoneKey != null) { Maps.Leave(); GateReader.Leave(); }
                    zoneKey = null;
                    pendingKey = key;
                    boxCursors.Clear();
                }
                if (why != lastProblem) DebugLog.Write("map", $"zone {territory}: not read yet ({why})");
                lastProblem = why;
                return;
            }
        }
        wardGates.Mapped();
        lastProblem = null;
        intendedUse = use;
        if (use == HousingOutdoor) layout = layout with { OutdoorWard = true, Yard = yard.Accepted };
        pendingKey = null;
        houseClock = null;
        zoneKey = key;
        if (reread)
        {
            // The same zone with colliders switched: its map carries on, ready tiles answering meanwhile.
            Maps.Refresh(layout, me.Position);
            return;
        }
        StartWatch();
        Maps.Enter(layout, me.Position);
    }

    /// <summary>Stops building; nothing is saved after this.</summary>
    public void Dispose()
    {
        Maps.Dispose();
        Experience.Flush();
    }
}
