using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.SavedPlaces;

namespace Provenance.Core.Workers;

/// <summary>What a place comes to right now: whether a run can get there (and why not), how long that takes, and whether it's in this zone.</summary>
/// <param name="Why">Why a run can't get there now ("That house's world isn't your current world."); null when it can.</param>
/// <param name="Seconds">About how long the trip takes from here.</param>
/// <param name="InThisZone">In the zone (or on the Cosmic planet) the character is in, or the character is in it.</param>
/// <param name="There">Standing at it already.</param>
/// <param name="Zones">The zones it counts as being in: its own, and for an inn room or house the city or district outside.</param>
internal sealed record PlaceState(string? Why, double Seconds, bool InThisZone, bool There, IReadOnlyList<uint> Zones)
{
    public bool Reachable => Why == null;
}

/// <summary>
/// The Places page's look at the game, kept for drawing: each place's state, the teleport list's estates and the world,
/// as last read on the framework thread (<see cref="Refresh"/>). The window draws outside the framework update, so the
/// page and the plan read only this; inn rooms the innkeeper wouldn't open are remembered here for the session.
/// </summary>
internal sealed class PlaceWatch
{
    private readonly CoreContext core;
    private readonly HashSet<(ulong Character, uint Npc)> closedInns = new();
    private DateTime refreshedAt;

    public PlaceWatch(CoreContext core) => this.core = core;

    internal YardPlaces Yards => yards ??= new YardPlaces(core.Maps, PlaceReach.WardHere,
        e => Services.Log.Warning(e, "Could not check the furnished ground at a saved place"));
    private YardPlaces? yards;
    internal void StopYardSearches() => yards?.Dispose();

    /// <summary>Each place's state as last worked out, by id.</summary>
    public IReadOnlyDictionary<int, PlaceState> Last { get; private set; } = new Dictionary<int, PlaceState>();

    /// <summary>The zone the character was in then.</summary>
    public uint LastTerritory { get; private set; }

    /// <summary>The houses and apartments in the teleport list then.</summary>
    public IReadOnlyList<Teleporter.Destination> Homes { get; private set; } = Array.Empty<Teleporter.Destination>();

    /// <summary>The world the character was on then (0 while logged out).</summary>
    public uint World { get; private set; }

    /// <summary>Picks among places about as near (a fresh pick for each stretch of crafting, each run's end).</summary>
    public Random Chance { get; } = new();

    /// <summary>The last crafting choice (<see cref="PlaceChooser.ForCrafting"/>), held for a second: the gathering loop asks every frame.</summary>
    public (bool ForCosmic, bool Randomise, Logic.SavedPlaces.NoPlaceRule Rule, uint Territory, int? Keep, int Skipped, IReadOnlySet<int>? SkipSet, DateTime Until, Logic.SavedPlaces.CraftAt At, Logic.SavedPlaces.SavedPlace? Place)? CraftCache { get; set; }

    /// <summary>The innkeeper didn't offer the room this session: it isn't open to this character yet (another may have it).</summary>
    public bool InnClosed(uint npc) => closedInns.Contains((Services.PlayerState.ContentId, npc));

    public void MarkInnClosed(uint npc) => closedInns.Add((Services.PlayerState.ContentId, npc));

    private DateTime nextBellCheck;
    private readonly Dictionary<(ulong Character, EstateAddress Address), DateTime> unavailableBells = new();

    internal void DeferBell(EstateAddress address)
        => unavailableBells[(Services.PlayerState.ContentId, address)] = DateTime.UtcNow.AddMinutes(10);

    internal bool BellDeferred(EstateAddress address)
    {
        var key = (Services.PlayerState.ContentId, address);
        if (!unavailableBells.TryGetValue(key, out var until)) return false;
        if (DateTime.UtcNow < until) return true;
        unavailableBells.Remove(key);
        return false;
    }

    /// <summary>Remember a bell after seeing it inside a verified personal estate or apartment.</summary>
    internal unsafe void ObserveBell()
    {
        if (DateTime.UtcNow < nextBellCheck) return;
        nextBellCheck = DateTime.UtcNow.AddSeconds(5);
        var housing = HousingManager.Instance();
        if (housing == null || !housing->IsInside() || Services.PlayerState.ContentId == 0 || core.Plans.Catalog is not { } catalog) return;
        var indoor = housing->GetCurrentIndoorHouseId();
        var home = Teleporter.Homes().FirstOrDefault(t => PersonalHome(t) && PlaceCapture.InsideHome(t, indoor));
        if (home?.Address is not { World: > 0 } address) return;
        var known = core.Config.Places.HomeBells;
        var id = Services.PlayerState.ContentId;
        if (known.TryGetValue(id, out var seen) && seen?.Contains(address) == true && !BellDeferred(address)) return;
        if (!Services.Objects.Any(o => IsFurnishedBell(o, catalog))) return;
        unavailableBells.Remove((id, address));
        if (seen?.Contains(address) == true) return;
        if (seen == null) known[id] = seen = new();
        seen.Add(address);
        core.Config.Save();
    }

    internal static bool IsFurnishedBell(IGameObject o, GameCatalog catalog)
        => o.IsTargetable && o.ObjectKind == ObjectKind.HousingEventObject
           && catalog.SummoningBellName.Length != 0 && o.Name.TextValue.Equals(catalog.SummoningBellName, StringComparison.OrdinalIgnoreCase);

    internal static bool PersonalHome(Teleporter.Destination ticket) => ticket.Kind is
        EstateType.PersonalEstate or EstateType.ApartmentBuilding
        or EstateType.ApartmentRoom;

    /// <summary>Reads it all again, twice a second at most. Framework thread.</summary>
    public void Refresh()
    {
        if (DateTime.UtcNow - refreshedAt < TimeSpan.FromMilliseconds(500)) return;
        refreshedAt = DateTime.UtcNow;
        Last = PlaceReach.States(core);
        LastTerritory = Services.ClientState.TerritoryType;
        Homes = Teleporter.Homes();
        World = Services.Objects.LocalPlayer?.CurrentWorld.RowId ?? 0;
        // Older versions wrote the raw teleport row's default ward and plot into the display text.
        // Refresh that text only when the character's teleport list confirms the saved address.
        var changed = false;
        foreach (var place in core.Config.Places.List)
        {
            if (!place.IsHome || World == 0 || (place.World != 0 && place.World != World)) continue;
            if (PlaceCapture.EstateOf(place, Homes)?.Estate is not { } label || place.Zone == label) continue;
            place.Zone = label;
            changed = true;
        }
        if (changed) core.Config.Save();
    }
}
