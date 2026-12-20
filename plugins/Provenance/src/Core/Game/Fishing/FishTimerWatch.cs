using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using ECommons;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using Lumina.Excel.Sheets;
using Provenance.Core.Data;
using Provenance.Core.Logic.Fishing;
using AddonSpearFishing = FFXIVClientStructs.FFXIV.Client.UI.AddonSpearFishing;

namespace Provenance.Core.Game.Fishing;

/// <summary>What the fish timer shows.</summary>
internal enum FishTimerMode { Hidden, Rod, Spear }

/// <summary>One frame of the fish timer, copied out of the game: nothing in it points into game memory.</summary>
/// <param name="Bait">The bait on the line, or on a mooch the fish on the line (0 when unknown).</param>
/// <param name="BaitCount">How many of the bait are in the bags (rod fishing with tackle).</param>
/// <param name="Mooching">The line is out with a fish (Mooch or a swimbait).</param>
/// <param name="SpotName">The fishing hole or spearfishing spot in the client's language; "" while unknown.</param>
/// <param name="Lanes">Spearfishing: the size and speed of each fish swimming in a lane now.</param>
internal sealed record FishTimerSnapshot(FishTimerMode Mode, uint Bait, int BaitCount, bool Mooching, string SpotName,
    FishTimerBoard Board, CastClockReading Clock, IReadOnlyList<(int Size, int Speed)> Lanes)
{
    public static readonly FishTimerSnapshot Hidden = new(FishTimerMode.Hidden, 0, 0, false, "", FishTimerBoard.Empty,
        new CastClockReading(CastClockState.None, 0), Array.Empty<(int, int)>());
}

/// <summary>
/// The fish timer's look at the game, every frame on the framework thread, whether a run fishes or the player does. It
/// only reads: no hooks, no actions, no callbacks.
/// <list type="bullet">
/// <item>The rod: the fishing handler's state (<see cref="RodGame.Read"/>) feeds the <see cref="CastClock"/>; the cast's
/// bait flags (<c>FishingEventHandler.CurrentCastBaitFlags</c>, ClientStructs) say whether a fish went out on the line;
/// the bait is <c>PlayerState.FishingBait</c>.</item>
/// <item>The hole: Dalamud's <c>IChatGui.LogMessage</c> row 1110 ("You cast your line at …", lnum1 a PlaceName row, the
/// same id in every client language). Rows 3512 and 3559 ("You land …", lnum1 the item) give the fish a mooch goes out
/// with. Only the local player's lines count (other anglers' casts show in the log too). The parameter's index isn't
/// documented, so every int parameter is tried.</item>
/// <item>Spearfishing: the SpearFishing window's three lanes (<c>AddonSpearFishing.Fish</c>), and the spot from the
/// gathering point being worked (its GatheringPointBase).</item>
/// <item>Ocean fishing: the voyage's stop time of day and weather (<c>InstanceContentOceanFishing</c>); the spectral
/// current has its own place name, so the cast line tells it apart.</item>
/// </list>
/// The rows are rebuilt when the hole, bait or buffs change, and once a second for the windows' countdowns.
/// Logs carry ids only, never a name.
/// </summary>
internal sealed unsafe class FishTimerWatch : IDisposable
{
    private const uint CastLine = 1110, LandedOne = 3512, LandedSeveral = 3559;
    private static readonly TimeSpan RebuildEvery = TimeSpan.FromSeconds(1), SlowEvery = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan SpearSearchEvery = TimeSpan.FromMilliseconds(500);
    /// <summary>A cast line without a readable caster counts when it comes this close (seconds) to this client's own cast.</summary>
    private const double CastLineWindow = 3;

    private readonly Func<GatherData?> data;
    private readonly Stopwatch steady = Stopwatch.StartNew();
    private CastClock clock = new();
    private bool attached;

    // Set by the log message handler (framework thread), used by Tick.
    private int[] castPlaces = Array.Empty<int>();
    private bool castLineNew, castLineSourced;
    private double castLineAt;
    private uint landed;

    // This cast, read once at its edge: what went out on the line.
    private int castsSeen;
    private double castStartedAt = double.NegativeInfinity;
    private bool castRead, castWithFish;
    private uint castFish, readySwimbait;
    private int lineUsedForCast = -1;
    private bool forgotten;

    private uint territory;
    private FishingSpotInfo? spot;
    private bool spotSearched;
    private ulong spearNode;
    private DateTime spearSearchAt;

    // Built from one GatherData; dropped when the catalogue is rebuilt.
    private GatherData? cachesFor;
    private Dictionary<uint, List<uint>>? holesByPlace;
    private Dictionary<uint, FishingSpotInfo>? spearByBase;
    private readonly Dictionary<uint, List<FishingSpotInfo>> holesByZone = new();

    // Read a few times a second rather than every frame.
    private DateTime slowAt;
    private bool intuition;
    private VoyageRead voyage;
    private int baitCount;
    private uint countedBait;

    private (uint, uint, bool, bool, VoyageTime?, uint?)? boardKey;
    private DateTime boardAt;
    private FishTimerBoard board = FishTimerBoard.Empty;
    private bool loggedPlaceMiss, loggedNoSource, loggedReadFailure, loggedNoLine;

    public FishTimerWatch(Func<GatherData?> data) => this.data = data;

    public FishTimerSnapshot Now { get; private set; } = FishTimerSnapshot.Hidden;

    /// <summary>The player closed the window: it stays hidden until the rod is put away or the spearfishing window closes.</summary>
    public bool Dismissed { get; set; }

    /// <summary>Framework thread, every frame. <paramref name="enabled"/>: the setting; off, nothing is read or listened to.</summary>
    public void Tick(bool enabled)
    {
        if (!enabled)
        {
            Detach();
            Forget();
            return;
        }
        Attach();
        if (!Services.ClientState.IsLoggedIn || Services.Objects.LocalPlayer is not { } me || data() is not { } gather)
        {
            Forget();
            return;
        }
        var c = Services.Condition;
        if (c[ConditionFlag.BetweenAreas] || c[ConditionFlag.BetweenAreas51] || c[ConditionFlag.LoggingOut])
        {
            // Zoning: the directors and handlers may be stale; nothing to show until it's over.
            Now = FishTimerSnapshot.Hidden;
            return;
        }
        forgotten = false;
        if (!ReferenceEquals(gather, cachesFor))
        {
            cachesFor = gather;
            holesByPlace = null;
            spearByBase = null;
            holesByZone.Clear();
            spot = null;
            spotSearched = false;
        }
        if (Services.ClientState.TerritoryType != territory)
        {
            territory = Services.ClientState.TerritoryType;
            landed = 0;
            ForgetSpot();
        }

        var now = steady.Elapsed.TotalSeconds;
        var rod = RodGame.Read();
        var phase = RodGame.Phase(rod.State);
        if (phase == RodPhase.Ready) readySwimbait = rod.Swimbait;
        clock.Observe(phase, now);
        if (clock.Casts != castsSeen)
        {
            castsSeen = clock.Casts;
            castStartedAt = now;
            castRead = castWithFish = false;
            castFish = 0;
        }
        if (!castRead && phase == RodPhase.LineOut) ReadCast();
        WatchVoyage();

        var lanes = Lanes(out var spearOpen);
        if (spearOpen)
        {
            ReadSlow(0);
            SpearSpot(gather, me.Position);
            Show(FishTimerMode.Spear, gather, 0, false, lanes);
            return;
        }
        spearNode = 0;
        if (phase == RodPhase.Idle)
        {
            // The next time the rod comes out may be at another hole: pick again then (a cast line on its way stays).
            Dismissed = false;
            spot = null;
            spotSearched = false;
            landed = 0;
            if (!castLineNew) castPlaces = Array.Empty<int>();
            Now = FishTimerSnapshot.Hidden;
            return;
        }
        ReadSlow(rod.Bait);
        PickSpot(gather, me.Position, now);
        // Between casts the rows are for the next cast, made with the bait on the line.
        var withFish = phase is not (RodPhase.Ready or RodPhase.Idle) && castWithFish;
        Show(FishTimerMode.Rod, gather, withFish ? castFish : rod.Bait, withFish, Array.Empty<(int, int)>());
    }

    /// <summary>Nothing to show and nothing kept that could be stale when it shows again (once, not every frame).</summary>
    private void Forget()
    {
        Now = FishTimerSnapshot.Hidden;
        if (forgotten) return;
        forgotten = true;
        clock = new CastClock();
        castsSeen = 0;
        lineUsedForCast = -1;
        castRead = castWithFish = false;
        landed = 0;
        voyage = default;
        ForgetSpot();
    }

    private void ForgetSpot()
    {
        spot = null;
        spotSearched = false;
        spearNode = 0;
        castPlaces = Array.Empty<int>();
        castLineNew = false;
    }

    /// <summary>
    /// A new cast line, or no hole yet, picks the hole; a mooch's line names no place and keeps it. A cast line without a
    /// readable caster counts only within a few seconds of this client's own cast, and only once per cast. A cast line
    /// naming no hole in the data leaves it unknown rather than guessing by position.
    /// </summary>
    private void PickSpot(GatherData gather, Vector3 me, double now)
    {
        if (voyage.Hole != 0)
        {
            // On the boat the voyage names the hole (every stop shares one zone, so neither the cast line nor the deck
            // position is needed).
            if (spot?.Id != voyage.Hole) spot = gather.Spot(voyage.Hole);
            spotSearched = true;
            castLineNew = false;
            return;
        }
        var line = false;
        if (castLineNew)
        {
            if (castLineSourced) line = true;
            else if (lineUsedForCast != castsSeen && Math.Abs(castLineAt - castStartedAt) <= CastLineWindow) line = true;
            else if (now - castLineAt > CastLineWindow) { castLineNew = false; castPlaces = Array.Empty<int>(); }
        }
        if (!line && (spot != null || spotSearched) && spot is not { Spear: true }) return;
        var named = line ? Named(gather) : new List<FishingSpotInfo>();
        spot = FishTimerSpot.Pick(named, line ? Array.Empty<FishingSpotInfo>() : Zone(gather), territory, me);
        spotSearched = true;
        if (line && spot == null && castPlaces.Length > 0 && !loggedPlaceMiss)
        {
            loggedPlaceMiss = true;
            Services.Log.Debug($"[FishTimer] cast line with no known hole: territory {territory}, place ids {string.Join(",", castPlaces)}");
        }
        if (line)
        {
            castLineNew = false;
            lineUsedForCast = castsSeen;
        }
        else if (spot == null && castsSeen > 0 && lineUsedForCast != castsSeen && now - castStartedAt > CastLineWindow && !loggedNoLine)
        {
            loggedNoLine = true;
            Services.Log.Debug($"[FishTimer] no cast line counted within {CastLineWindow} s of a cast: territory {territory}");
        }
    }

    /// <summary>Whether this cast went out with a fish, read once on its first frame with the line in the water.</summary>
    private void ReadCast()
    {
        castRead = true;
        if (!CastWithFish(out var swimbait)) return;
        castWithFish = true;
        // The swimbait chosen before the cast first (the slot may empty as it goes out), else the fish just landed (0: unknown).
        castFish = swimbait != 0 ? swimbait : SwimbaitCast ? readySwimbait : landed;
        // A mooch only ever goes out with a catch made since the last cast.
        if (!SwimbaitCast) landed = 0;
    }

    /// <summary>
    /// The voyage's stop, every frame while on the boat (three fields): another stop, or the spectral current coming or going,
    /// changes the hole. Its time of day is looked up only when the stop changes.
    /// </summary>
    private void WatchVoyage()
    {
        var stop = VoyageStop();
        if (stop == voyage.Stop) return;
        spot = null;
        spotSearched = false;
        voyage = stop == null ? default : Voyage(stop.Value);
    }

    /// <summary>Statuses, the boat's weather and the bait count, four times a second while fishing (at once when the bait changes).</summary>
    private void ReadSlow(uint bait)
    {
        var now = DateTime.UtcNow;
        if (now < slowAt && bait == countedBait) return;
        slowAt = now + SlowEvery;
        intuition = HasStatus(FishingIds.IntuitionStatus);
        if (voyage is { Stop: not null, Time: not null }) voyage = voyage with { Weather = VoyageWeather() ?? voyage.Weather };
        countedBait = bait;
        baitCount = bait != 0 ? GameState.BagCount(bait) : 0;
    }

    private void Show(FishTimerMode mode, GatherData gather, uint bait, bool mooching, IReadOnlyList<(int, int)> lanes)
    {
        var key = (spot?.Id ?? 0, bait, mooching, intuition, voyage.Time, voyage.Weather);
        var now = DateTime.UtcNow;
        if (boardKey != key || now - boardAt >= RebuildEvery)
        {
            boardKey = key;
            boardAt = now;
            board = spot == null ? FishTimerBoard.Empty
                : FishTimer.Build(gather.FishAt(spot.Id), new FishTimerConditions(bait, mooching, intuition, DateTimeOffset.UtcNow,
                    gather.WeatherTable(spot.TerritoryId), voyage.Time, voyage.Weather));
        }
        var count = mode == FishTimerMode.Rod && !mooching && bait == countedBait ? baitCount : 0;
        Now = new FishTimerSnapshot(mode, bait, count, mooching, spot?.Name ?? "", board, clock.Read(steady.Elapsed.TotalSeconds), lanes);
    }

    // ------------------------------------------------------------------ the rod

    /// <summary>The cast in the water went out with a fish; <paramref name="swimbait"/> is the swimbait's fish when it was one.</summary>
    private bool CastWithFish(out uint swimbait)
    {
        swimbait = 0;
        SwimbaitCast = false;
        var framework = EventFramework.Instance();
        var handler = framework != null ? framework->EventHandlerModule.FishingEventHandler : null;
        if (handler == null) return false;
        var flags = handler->CurrentCastBaitFlags;
        if ((flags & FishingBaitFlags.Swimbait) != 0)
        {
            SwimbaitCast = true;
            var slot = handler->CurrentSelectedSwimBait;
            if (slot is >= 0 and < 3) swimbait = handler->SwimBaitItemIds[slot];
            return true;
        }
        return (flags & FishingBaitFlags.Mooch) != 0;
    }

    /// <summary>The last <see cref="CastWithFish"/> saw a swimbait cast.</summary>
    private bool SwimbaitCast;

    private static bool HasStatus(uint id)
    {
        if (Services.Objects.LocalPlayer is not { } me) return false;
        foreach (var s in me.StatusList)
            if (s.StatusId == id) return true;
        return false;
    }

    /// <summary>On an ocean fishing voyage: which stop (route, stop, spectral current), its time of day and the weather.</summary>
    private readonly record struct VoyageRead((uint Route, uint Zone, bool Spectral)? Stop, VoyageTime? Time, uint? Weather, uint Hole = 0);

    /// <summary>The voyage's stop now; null off the boat or between stops.</summary>
    private static (uint Route, uint Zone, bool Spectral)? VoyageStop()
    {
        var events = EventFramework.Instance();
        var ship = events == null ? null : events->GetInstanceContentOceanFishing();
        if (ship == null || ship->CurrentZone >= 3) return null;
        return (ship->CurrentRoute, ship->CurrentZone, ship->SpectralCurrentActive);
    }

    /// <summary>The weather on the boat now; null off it.</summary>
    private static uint? VoyageWeather()
    {
        var events = EventFramework.Instance();
        var ship = events == null ? null : events->GetInstanceContentOceanFishing();
        return ship == null ? null : Known(ship->WeatherId);
    }

    /// <summary>
    /// A stop's fishing hole (IKDRoute.Spot → IKDSpot: SpotSub during the spectral current, else SpotMain, as the Ocean
    /// module's run picks it), its time of day (IKDRoute.Time) and the weather on the boat now (0 reads as unknown).
    /// </summary>
    private static VoyageRead Voyage((uint Route, uint Zone, bool Spectral) stop)
    {
        var events = EventFramework.Instance();
        var ship = events == null ? null : events->GetInstanceContentOceanFishing();
        var route = Services.Data.GetExcelSheet<IKDRoute>().GetRowOrDefault(stop.Route);
        if (ship == null || route is not { } r || r.Time.Count <= stop.Zone || r.Spot.Count <= stop.Zone) return new VoyageRead(stop, null, null);
        var ikd = r.Spot[(int)stop.Zone].ValueNullable;
        var hole = ikd is { } k ? (stop.Spectral ? k.SpotSub.RowId : k.SpotMain.RowId) : 0;
        // The same mapping as Modules/Ocean/Data/OceanData.cs (IKDTimeDefine.TimeOfDay).
        VoyageTime? time = r.Time[(int)stop.Zone].ValueNullable?.TimeOfDay switch
        {
            1 => VoyageTime.Night, 2 => VoyageTime.Day, 3 => VoyageTime.Sunset, _ => null,
        };
        return new VoyageRead(stop, time, time == null ? null : Known(ship->WeatherId), hole);
    }

    private static uint? Known(uint weather) => weather == 0 ? null : weather;

    /// <summary>The holes the last cast line named (empty when none was seen in this zone).</summary>
    private List<FishingSpotInfo> Named(GatherData gather)
    {
        if (castPlaces.Length == 0) return new List<FishingSpotInfo>();
        holesByPlace ??= Services.Data.GetExcelSheet<FishingSpot>().Where(s => s.PlaceName.RowId != 0)
            .GroupBy(s => s.PlaceName.RowId).ToDictionary(g => g.Key, g => g.Select(s => s.RowId).ToList());
        // Every int parameter is tried (its index isn't documented); a place with a hole in this zone beats one elsewhere.
        List<FishingSpotInfo>? elsewhere = null;
        foreach (var place in castPlaces)
            if (place > 0 && holesByPlace.TryGetValue((uint)place, out var ids))
            {
                var holes = ids.Select(gather.Spot).OfType<FishingSpotInfo>().ToList();
                if (holes.Any(h => h.TerritoryId == territory)) return holes;
                if (holes.Count > 0) elsewhere ??= holes;
            }
        if (elsewhere != null) return elsewhere;
        return new List<FishingSpotInfo>();
    }

    /// <summary>The rod fishing holes of the data in this zone (for the fallback by position).</summary>
    private List<FishingSpotInfo> Zone(GatherData gather)
    {
        if (holesByZone.TryGetValue(territory, out var known)) return known;
        var list = gather.AllFish.SelectMany(f => f.Spots).Distinct().Select(gather.Spot).OfType<FishingSpotInfo>()
            .Where(s => !s.Spear && s.TerritoryId == territory).ToList();
        holesByZone[territory] = list;
        return list;
    }

    // ------------------------------------------------------------------ spearfishing

    /// <summary>The SpearFishing window's lanes with a fish in them (size, speed); <paramref name="open"/> false when it isn't open.</summary>
    private static IReadOnlyList<(int Size, int Speed)> Lanes(out bool open)
    {
        open = false;
        if (!GenericHelpers.TryGetAddonByName<AddonSpearFishing>("SpearFishing", out var addon) || addon == null
            || addon->AtkUnitBase.WindowNode == null || !addon->AtkUnitBase.IsVisible)
            return Array.Empty<(int, int)>();
        open = true;
        var lanes = new List<(int, int)>(3);
        for (var i = 0; i < 3; i++)
        {
            var fish = addon->Fish[i];
            if (fish.Available) lanes.Add(((sbyte)fish.Size, fish.Speed));
        }
        return lanes;
    }

    /// <summary>The spearfishing spot of the node being worked: the target, else the nearest node within reach.</summary>
    private void SpearSpot(GatherData gather, Vector3 me)
    {
        if (spearNode != 0 && spot is { Spear: true }) return;
        var now = DateTime.UtcNow;
        if (now < spearSearchAt) return;
        spearSearchAt = now + SpearSearchEvery;
        spearByBase ??= gather.AllFish.Where(f => f.Spear).SelectMany(f => f.Spots).Distinct().Select(gather.Spot)
            .OfType<FishingSpotInfo>().Where(s => s.Spear && s.PointBase != 0)
            .GroupBy(s => s.PointBase).ToDictionary(g => g.Key, g => g.First());
        // The target is the node being worked; without one the nearest node is a guess, kept only until a target shows.
        var targeted = Services.Targets.Target is { ObjectKind: ObjectKind.GatheringPoint } t ? t : null;
        var node = targeted ?? Services.Objects.Where(o => o.ObjectKind == ObjectKind.GatheringPoint && Vector3.Distance(o.Position, me) < 8f)
            .OrderBy(o => Vector3.Distance(o.Position, me)).FirstOrDefault();
        if (node == null) return;
        var pointBase = Services.Data.GetExcelSheet<GatheringPoint>().GetRowOrDefault(node.BaseId)?.GatheringPointBase.RowId ?? 0;
        if (spearByBase.TryGetValue(pointBase, out var found))
        {
            spot = found;
            spearNode = targeted != null ? node.GameObjectId : 0;
        }
    }

    // ------------------------------------------------------------------ the log

    private void Attach()
    {
        if (attached) return;
        attached = true;
        Services.Chat.LogMessage += OnLogMessage;
    }

    private void Detach()
    {
        if (!attached) return;
        attached = false;
        Services.Chat.LogMessage -= OnLogMessage;
    }

    private void OnLogMessage(ILogMessage message)
    {
        try
        {
            if (message.LogMessageId is not (CastLine or LandedOne or LandedSeveral)) return;
            var source = Source(message);
            if (source == false) return;
            var ints = new List<int>(message.ParameterCount);
            for (var i = 0; i < message.ParameterCount; i++)
                if (message.TryGetIntParameter(i, out var v)) ints.Add(v);
            if (message.LogMessageId == CastLine)
            {
                // The player's own line still waiting for the next frame wins over one with no caster.
                if (source == null && castLineNew && castLineSourced) return;
                castPlaces = ints.ToArray();
                castLineNew = true;
                castLineSourced = source == true;
                castLineAt = steady.Elapsed.TotalSeconds;
                return;
            }
            // A catch without a readable caster may be someone else's: it only makes the mooch's fish unknown.
            landed = 0;
            if (source != true) return;
            foreach (var v in ints)
                if (v > 0 && RodHooks.BaseId((uint)v) is ({ } id and not 0, _) && data()?.Fish(id) != null)
                {
                    landed = id;
                    return;
                }
        }
        catch (Exception e)
        {
            if (!loggedReadFailure) Services.Log.Warning(e, "[FishTimer] reading a log message failed");
            loggedReadFailure = true;
        }
    }

    /// <summary>
    /// Whose line it is: true for the local player, false for someone else (other anglers' casts and catches show in the
    /// log too), null when the line carries no caster to compare (then the caller decides by timing).
    /// </summary>
    private bool? Source(ILogMessage message)
    {
        if (Services.Objects.LocalPlayer is not { } me) return false;
        if (message.SourceEntity is not { } source)
        {
            if (!loggedNoSource) Services.Log.Debug($"[FishTimer] log message {message.LogMessageId} without a source entity");
            loggedNoSource = true;
            return null;
        }
        return source.IsPlayer && source.HomeWorldId == me.HomeWorld.RowId && source.Name.ExtractText() == me.Name.TextValue;
    }

    public void Dispose()
    {
        Detach();
        Forget();
    }
}
