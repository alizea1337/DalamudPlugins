using System;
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
/// off a re-read. Housing interiors (intended use 14) are read with the collision the game has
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
    private YardChanges yard = new();
    private uint intendedUse;
    private SteadyChange steady = new(Settle);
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
        Experience = new NavigationExperience();
        Maps = new NavMaps(new MapEnvironment
        {
            Files = path => Services.Data.GetFile(path)?.Data,
            Fixes = ReadFixes(),
            LearnedCosts = Experience.Costs,
            Store = new FolderMapStore(Path.Combine(Services.PluginInterface.ConfigDirectory.FullName, "maps")),
            Plan = CpuCores.Plan(config.Navigation.BuildSpeed),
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
        if (!nav.UseOwn)
        {
            if (Maps.Enabled || zoneKey != null)
            {
                Maps.Leave();
                Maps.Enabled = false;
                Forget();
            }
            return;
        }
        Maps.Enabled = true;

        // Logged out, or on the way to another zone: that zone's build stops. A trip within the zone (the aethernet,
        // a teleport to another of its aetherytes) keeps it: the zone's layout stays as it was.
        var clientTerritory = Services.ClientState.TerritoryType;
        if (!Services.ClientState.IsLoggedIn || clientTerritory == 0 || (Maps.Territory != 0 && clientTerritory != Maps.Territory))
        {
            if (zoneKey != null || pendingKey != null || Maps.Territory != 0) { Maps.Leave(); Forget(); }
            else layoutWait.Reset(0);
            return;
        }
        var c = Services.Condition;
        if (c[ConditionFlag.BetweenAreas] || c[ConditionFlag.BetweenAreas51])
        {
            // Wards and subdivisions share a territory id. No geometry from this visit may answer in the next.
            if (intendedUse == HousingOutdoor) { Maps.Leave(); Forget(); }
            layoutWait.Reset(0);
            return;
        }

        // The layout is checked four times a second (cheap); a house waiting for its collision once a second.
        if (sinceKey.Elapsed >= TimeSpan.FromMilliseconds(250) && (pendingKey == null || sinceTry.Elapsed >= HouseRetry))
        {
            sinceKey.Restart();
            if (ZoneReader.LayoutKey() is not { } layout)
            {
                if (zoneKey != null || pendingKey != null) { Maps.Leave(); Forget(); }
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
        }

        if (intendedUse == HousingOutdoor && zoneKey is { } wardKey && Services.Objects.LocalPlayer is { } resident)
        {
            var territory = Maps.Territory;
            var snapshot = yardReader.Read(territory, intendedUse);
            if (snapshot != null && yard.Visit is { } prior && prior != snapshot.Visit)
            {
                // The character may move directly to a different ward without changing the layout's territory key.
                Maps.Leave();
                Forget();
                Enter(wardKey, reread: false);
                if (zoneKey != wardKey) return;
            }
            var accepted = yard.Observe(snapshot, clock.Elapsed);
            Maps.YardPending(yard.Pending, visitKnown: snapshot != null);
            if (accepted != null) Maps.RefreshYard(accepted, resident.Position);
        }

        // Within the zone: colliders switched on or off since it was read, a little of the walk each frame.
        if (zoneKey is { } current && (walking || sinceActive.Elapsed >= ActiveEvery))
        {
            walking = true;
            if (walk.Step(current) is { } hash)
            {
                walking = false;
                sinceActive.Restart();
                var changed = steady.Observe(hash, clock.Elapsed) || GateReader.PlotBecameReady(current);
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

    private void Forget()
    {
        zoneKey = pendingKey = null;
        layoutWait.Reset(0);
        houseClock = null;
        if (intendedUse == HousingOutdoor) yard = new YardChanges();
        intendedUse = 0;
        StartWatch();
    }

    /// <summary>A new zone: the switched colliders' first full walk is taken as they are.</summary>
    private void StartWatch()
    {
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
            if (intendedUse == HousingOutdoor) yard = new YardChanges();
            intendedUse = 0;
            zoneKey = null;
            pendingKey = key;
            houseClock = null;
        }
        var use = zone.TerritoryIntendedUse.RowId;
        var flight = FlightRule.HasFlightMap(use, zone.AetherCurrentCompFlgSet.RowId);

        ZoneLayout? layout;
        string? why;
        if (use == HousingIndoor)
        {
            houseClock ??= Stopwatch.StartNew();
            var waited = houseClock.Elapsed >= HouseWait;
            if (ZoneReader.CollisionLoading() && !waited) return;
            var plain = ZoneReader.Read(key, zone.Bg.ExtractText(), flight: false, saved: false, out why);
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
            layout = ZoneReader.Read(key, zone.Bg.ExtractText(), flight, saved: true, out why);
            if (layout != null) DebugLog.Write("map", $"zone {territory}: laid out from memory in {clock.Elapsed.TotalMilliseconds:0} ms (framework thread)");
            if (layout == null)
            {
                if (why != lastProblem) DebugLog.Write("map", $"zone {territory}: not read yet ({why})");
                lastProblem = why;
                return;
            }
        }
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
