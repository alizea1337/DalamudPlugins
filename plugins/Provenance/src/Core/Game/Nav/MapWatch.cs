using System;
using System.Diagnostics;
using System.IO;
using Dalamud.Game.ClientState.Conditions;
using Provenance.Core.Logic.Nav.Maps;

namespace Provenance.Core.Game.Nav;

/// <summary>
/// Provenance's own maps in game: watches which zone the character is in and tells the map service (<see cref="NavMaps"/>)
/// when one is entered (read from memory once it has loaded) or left, and where the character is; applies the
/// Navigation page's settings. Maps are saved under Provenance's config folder (<c>maps</c>). Framework thread; the
/// building itself runs on background threads.
/// </summary>
/// <remarks>
/// The zone is the one the layout names (<see cref="ZoneReader.LayoutKey"/>), so its tiles are always filed under the
/// zone they were read from. Within a zone, colliders switched on or off (quest steps, Cosmic stages, festivals) are
/// noticed every few seconds (<see cref="ZoneReader.ActiveHash"/>): the zone is read again and only the tiles whose
/// fingerprint changed are built again. Housing interiors (intended use 14) are read with the collision the game has
/// loaded, once its loading has settled (tried once a second, at most <see cref="HouseWait"/>), and are not saved:
/// furniture changes. Furniture moved afterwards is not followed (entering again maps the house again).
/// </remarks>
internal sealed class MapWatch : IDisposable
{
    /// <summary>A house is read once the game has loaded its collision, or after this long regardless.</summary>
    private static readonly TimeSpan HouseWait = TimeSpan.FromSeconds(15);
    /// <summary>How often a house waiting for its collision is tried again.</summary>
    private static readonly TimeSpan HouseRetry = TimeSpan.FromSeconds(1);
    /// <summary>How often the zone's switched colliders are looked at.</summary>
    private static readonly TimeSpan ActiveEvery = TimeSpan.FromSeconds(4);
    private const uint HousingIndoor = 14;

    private readonly Configuration config;
    private readonly Stopwatch sinceFocus = Stopwatch.StartNew();
    private readonly Stopwatch sinceKey = Stopwatch.StartNew();
    private readonly Stopwatch sinceActive = Stopwatch.StartNew();
    private readonly Stopwatch sinceTry = Stopwatch.StartNew();
    private ulong? zoneKey;
    private ulong? pendingKey;
    private ulong? activeHash;
    private Stopwatch? houseClock;
    private MapBuildSpeed? speed;
    private string? lastProblem;

    public MapWatch(Configuration config)
    {
        this.config = config;
        Maps = new NavMaps(new MapEnvironment
        {
            Files = path => Services.Data.GetFile(path)?.Data,
            Store = new FolderMapStore(Path.Combine(Services.PluginInterface.ConfigDirectory.FullName, "maps")),
            Plan = CpuCores.Plan(config.Navigation.BuildSpeed),
            Log = line => DebugLog.Write("map", line),
            OnWorkerPlan = CpuCores.Apply,
        });
    }

    /// <summary>The maps and the questions they answer.</summary>
    public NavMaps Maps { get; }

    /// <summary>Every frame.</summary>
    public void Tick()
    {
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
            }
            Forget();
            return;
        }
        Maps.Enabled = true;

        // Logged out, or on the way to another zone: that zone's build stops. A trip within the zone (the aethernet,
        // a teleport to another of its aetherytes) keeps it: the zone's layout stays as it was.
        if (!Services.ClientState.IsLoggedIn || (Maps.Territory != 0 && Services.ClientState.TerritoryType != Maps.Territory))
        {
            if (zoneKey != null || pendingKey != null || Maps.Territory != 0) Maps.Leave();
            Forget();
            return;
        }
        var c = Services.Condition;
        if (c[ConditionFlag.BetweenAreas] || c[ConditionFlag.BetweenAreas51]) return;

        // The layout is checked four times a second (cheap); a house waiting for its collision once a second.
        if (sinceKey.Elapsed >= TimeSpan.FromMilliseconds(250) && (pendingKey == null || sinceTry.Elapsed >= HouseRetry))
        {
            sinceKey.Restart();
            if (ZoneReader.LayoutKey() is { } layout && layout.Key != zoneKey)
            {
                sinceTry.Restart();
                Enter(layout.Key, layout.Territory, reread: false);
            }
        }

        // Within the zone: colliders switched on or off since it was read.
        if (zoneKey is { } current && sinceActive.Elapsed >= ActiveEvery)
        {
            sinceActive.Restart();
            var now = ZoneReader.ActiveHash();
            if (now != null && activeHash != null && now != activeHash && ZoneReader.LayoutKey() is { } layout && layout.Key == current)
            {
                DebugLog.Write("map", $"zone {layout.Territory}: colliders were switched on or off; reading the zone again");
                Enter(layout.Key, layout.Territory, reread: true);
            }
            else if (now != null) activeHash = now;
        }

        if (zoneKey != null && sinceFocus.ElapsedMilliseconds >= 500 && Services.Objects.LocalPlayer is { } me)
        {
            sinceFocus.Restart();
            Maps.Focus(me.Position);
        }
    }

    private void Forget()
    {
        zoneKey = pendingKey = activeHash = null;
        houseClock = null;
    }

    /// <summary>
    /// The zone as laid out now is new (or its switched colliders changed, <paramref name="reread"/>): read it and hand
    /// it over (a house once its collision has loaded).
    /// </summary>
    private void Enter(ulong key, uint territory, bool reread)
    {
        var row = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(territory);
        if (row is not { } zone || Services.Objects.LocalPlayer is not { } me) return;
        if (!reread && pendingKey != key)
        {
            if (zoneKey != null) Maps.Leave();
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
            var plain = ZoneReader.Read(territory, zone.Bg.ExtractText(), flight: false, saved: false, out why);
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
            layout = ZoneReader.Read(territory, zone.Bg.ExtractText(), flight, saved: true, out why);
            if (layout == null)
            {
                if (why != lastProblem) DebugLog.Write("map", $"zone {territory}: not read yet ({why})");
                lastProblem = why;
                return;
            }
        }
        lastProblem = null;
        pendingKey = null;
        houseClock = null;
        zoneKey = key;
        activeHash = ZoneReader.ActiveHash();
        sinceActive.Restart();
        Maps.Enter(layout, me.Position);
    }

    /// <summary>Stops building; nothing is saved after this.</summary>
    public void Dispose() => Maps.Dispose();
}
