using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Fishing;

namespace Provenance.Modules.Ocean.Logic;

/// <summary>One stop on a particular sailing, with its normal and spectral fishing holes.</summary>
public sealed record OceanStop(uint ZoneId, uint NormalSpotId, uint SpectralSpotId, string Name, VoyageTime TimeOfDay)
{
    /// <summary>The hole fished now: the spectral one during the current (<see cref="VoyageStops.Hole"/>).</summary>
    public uint Hole(bool spectral) => VoyageStops.Hole(NormalSpotId, SpectralSpotId, spectral);
}

/// <summary>A voyage variant: the same destination can have three different times at its stops.</summary>
public sealed record OceanRoute(uint Id, uint DutyId, uint UnlockQuest, string Name, IReadOnlyList<OceanStop> Stops);

/// <summary>The Fish Guide row is the character's catch record. The item and fishing holes identify how to catch it.</summary>
public sealed record OceanFish(uint GuideId, uint ItemId, string Name, int Stars, IReadOnlyList<uint> SpotIds,
    FishInfo? Angling, IReadOnlyList<uint> BonusIds)
{
    /// <summary>The community table's row (per-bait bite windows, multi-hook yields); null when the table has none.</summary>
    public OceanFishFacts? Facts { get; init; }
}

public sealed record OceanMission(uint Id, string Name, int Required);

public sealed record OceanSailing(DateTimeOffset Opens, OceanRoute Indigo, OceanRoute Ruby)
{
    public DateTimeOffset Closes => Opens.AddMinutes(15);
}

public sealed class OceanCatalog
{
    private readonly Dictionary<uint, OceanRoute> routesById;
    private readonly Dictionary<uint, OceanFish> fishByItem;
    private readonly ILookup<uint, OceanFish> bySpot;
    private readonly IReadOnlyList<(uint Indigo, uint Ruby)> timetable;

    public OceanCatalog(IReadOnlyList<OceanRoute> routes, IReadOnlyList<OceanFish> fish,
        IReadOnlyList<OceanMission> missions, IReadOnlyList<(uint Indigo, uint Ruby)> timetable)
    {
        Routes = routes;
        Fish = fish;
        Missions = missions.ToDictionary(m => m.Id);
        this.timetable = timetable;
        routesById = routes.ToDictionary(r => r.Id);
        fishByItem = fish.ToDictionary(f => f.ItemId);
        bySpot = fish.SelectMany(f => f.SpotIds, (f, spot) => (spot, f)).ToLookup(x => x.spot, x => x.f);
    }

    public IReadOnlyList<OceanRoute> Routes { get; }
    public IReadOnlyList<OceanFish> Fish { get; }
    public IReadOnlyDictionary<uint, OceanMission> Missions { get; }
    public OceanRoute? Route(uint routeId) => routesById.GetValueOrDefault(routeId);
    public OceanFish? ByItem(uint itemId) => fishByItem.GetValueOrDefault(itemId);
    public IEnumerable<OceanFish> FishAt(uint spotId) => bySpot[spotId];

    /// <summary>The open or next registration, then later sailings in the order printed by the harbour.</summary>
    public IReadOnlyList<OceanSailing> Sailings(DateTimeOffset now, int count = 3)
    {
        var result = new List<OceanSailing>();
        if (timetable.Count == 0) return result;
        var opens = OceanDepartures.NextRegistration(now);
        for (var n = 0; n < count; n++, opens = opens.AddHours(2))
        {
            var pair = timetable[OceanDepartures.TableIndex(opens, timetable.Count)];
            if (Route(pair.Indigo) is { } indigo && Route(pair.Ruby) is { } ruby)
                result.Add(new OceanSailing(opens, indigo, ruby));
        }
        return result;
    }
}
