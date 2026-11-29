using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Provenance.Core.Data;
using Provenance.Core.Game;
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
/// The Places page's game side: saving where you stand as a place, picking an inn or a house, telling whether a run can
/// get to each place and how long it takes, which one a run goes to, and the door into a house or apartment building on
/// the way. Game memory is read on the framework thread; the page and the plan read <see cref="Last"/>.
/// </summary>
internal static unsafe class PlaceTrips
{
    /// <summary>EObj of every apartment building's entrance.</summary>
    private const uint ApartmentEntrance = 2007402;
    /// <summary>EObjName row of a house's door ("entrance"); every EObj with this name counts as a door.</summary>
    private const uint HouseEntranceName = 2002737;
    /// <summary>Where "Go to your apartment" lives in the game's text (row 0, column 1), in the client language.</summary>
    private const string ApartmentMenuSheet = "custom/003/HouFixMansionEntrance_00359";
    /// <summary>Within this of an aetheryte counts as safe to craft (settlements and camps keep monsters away).</summary>
    public const float AetheryteSafe = 25f;
    /// <summary>A guess at the walk from an estate's gate to its door, and from the door to a corner inside.</summary>
    private const float EstateWalk = 20f;
    /// <summary>A guess at the walk after an aethernet hop, or from a housing ward's landing to a spot in it.</summary>
    private const float UnknownWalk = 35f;
    /// <summary>TerritoryIntendedUse: field zones (monsters), inn rooms, housing districts, Cosmic Exploration's planets.</summary>
    private const uint FieldUse = 1, InnUse = 2, HousingUse = 13, CosmicUse = 60;

    private static HashSet<uint>? houseDoors;
    private static readonly Random Chance = new();
    private static int? lastCraftPick, lastAfterPick;
    private static DateTime refreshedAt;

    /// <summary>Each place's state as last worked out on the framework thread (<see cref="Refresh"/>), by id.</summary>
    public static IReadOnlyDictionary<int, PlaceState> Last { get; private set; } = new Dictionary<int, PlaceState>();

    /// <summary>The zone the character was in when <see cref="Last"/> was worked out.</summary>
    public static uint LastTerritory { get; private set; }

    /// <summary>The innkeepers whose rooms are open to the character, as last read (<see cref="Refresh"/>).</summary>
    public static IReadOnlySet<uint> OpenInns { get; private set; } = new HashSet<uint>();

    // ------------------------------------------------------------------ saving and picking

    /// <summary>
    /// Where you stand, as a place, or why it can't be one: a run has to be able to come back here by itself (a teleport
    /// and a walk, an inn, a house or apartment in the teleport list, or a walk on the Cosmic planet it's on).
    /// </summary>
    public static (SavedPlace? Place, string? Why) Capture(GameCatalog? catalog, string name, float radius)
    {
        var me = Services.Objects.LocalPlayer;
        if (me == null || Services.Condition[ConditionFlag.BetweenAreas]) return (null, "Stand where the place should be first.");
        var territory = Services.ClientState.TerritoryType;
        var place = new SavedPlace
        {
            Name = name.Trim(), Territory = territory, HasPoint = true, X = me.Position.X, Y = me.Position.Y, Z = me.Position.Z,
            Radius = Math.Clamp(radius, 1f, 10f),
        };

        var hm = HousingManager.Instance();
        if (hm != null && hm->IsInside())
        {
            if (hm->IsInWorkshop()) return (null, "That's the workshop. Stand in the house itself.");
            var id = hm->GetCurrentIndoorHouseId();
            if (!id.IsApartment && id.RoomNumber > 0)
                return (null, "A run can't open private chambers yet. Stand in the house's main rooms.");
            var homes = Teleporter.Homes();
            var home = MatchHome(homes, id);
            if (home == null)
            {
                Services.Log.Information("Places: no teleport entry matches the house here (ward {Ward}, plot {Plot}, room {Room}, apartment {Apartment}, district {District}). Estates in the teleport list: {Homes}",
                    id.WardIndex, id.PlotIndex, id.RoomNumber, id.IsApartment, id.TerritoryTypeId,
                    string.Join("; ", homes.Select(d => $"[{d.Kind}, ward {d.Ward}, plot {d.Plot}, district {d.TerritoryId}]")));
                return (null, "This house isn't in your teleport list, so a run couldn't come back to it. Use your own house, your free company's, a shared house or your apartment. (What was compared is in /xllog.)");
            }
            place.Kind = id.IsApartment ? PlaceKind.Apartment : PlaceKind.House;
            place.District = home.TerritoryId;
            place.Ward = id.WardIndex;
            place.Plot = id.PlotIndex;
            place.Room = id.IsApartment ? id.RoomNumber : -1;
            place.World = id.WorldId;
            place.Aetheryte = home.AetheryteId;
            place.SubIndex = home.SubIndex;
            place.Zone = home.Estate ?? home.Name;
            return (place, null);
        }

        var row = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(territory);
        var zone = ZoneName(territory);

        // Out in a housing district: no aetheryte of its own, and each ward is a world apart. A run gets back through
        // the teleport to a house or apartment of yours in this ward.
        if (hm != null && hm->IsOutside())
        {
            var ward = hm->GetCurrentWard();
            var home = Teleporter.Homes().FirstOrDefault(d => d.TerritoryId == territory && WardOf(d) == ward);
            if (home == null)
                return (null, $"Out in {zone}, a run can only come back to a ward with a house or apartment of yours in the teleport list. Stand inside one, or in its ward.");
            place.Kind = PlaceKind.Spot;
            place.District = territory;
            place.Ward = ward;
            place.World = me.CurrentWorld.RowId;
            place.Aetheryte = home.AetheryteId;
            place.SubIndex = home.SubIndex;
            place.Zone = $"{zone}, ward {ward + 1}";
            return (place, null);
        }

        if (row?.TerritoryIntendedUse.RowId == InnUse)
        {
            var inn = catalog?.Inns.FirstOrDefault(i => i.RoomTerritory == territory);
            if (inn == null) return (null, "Provenance doesn't know the innkeeper for this inn room, so a run couldn't come back to it.");
            place.Kind = PlaceKind.InnRoom;
            place.InnNpc = inn.NpcId;
            place.Zone = "Inn room in " + inn.City;
            return (place, null);
        }
        place.Kind = PlaceKind.Spot;
        place.Zone = zone;
        // On a Cosmic planet a run is already there whenever it would craft: the walk is all it needs.
        if (row?.TerritoryIntendedUse.RowId == CosmicUse) return (place, null);
        // Reachable from anywhere, not just from here: an aetheryte of the zone, or the aethernet.
        if (!Teleporter.Unlocked().Any(d => d.TerritoryId == territory && d.Estate == null) && Teleporter.AethernetRoute(territory) == null)
            return (null, "A run can't travel back here by itself (a duty, an instance, or somewhere without an aetheryte).");
        return (place, null);
    }

    /// <summary>An inn room picked from the list: getting into the room is enough.</summary>
    public static SavedPlace FromInn(GameCatalog.Inn inn)
        => new() { Kind = PlaceKind.InnRoom, InnNpc = inn.NpcId, Territory = inn.RoomTerritory, Zone = "Inn room in " + inn.City };

    /// <summary>A house or apartment picked from the teleport list: getting inside is enough.</summary>
    public static SavedPlace FromHome(Teleporter.Destination d)
    {
        var place = new SavedPlace
        {
            Kind = d.Apartment ? PlaceKind.Apartment : PlaceKind.House, Aetheryte = d.AetheryteId, SubIndex = d.SubIndex,
            Zone = d.Estate ?? d.Name, World = Services.Objects.LocalPlayer?.CurrentWorld.RowId ?? 0,
        };
        Fill(place, d);
        return place;
    }

    /// <summary>The innkeeper offers the room: the quest that opens it is done (or none is known).</summary>
    public static bool InnOpen(GameCatalog.Inn inn) => inn.UnlockQuest == 0 || QuestManager.IsQuestComplete(inn.UnlockQuest);

    /// <summary>Private chambers in the teleport list: a run can't open them yet (they're inside the free company house).</summary>
    public static bool IsChambers(Teleporter.Destination d) => d.Kind == EstateType.PersonalChambers;

    /// <summary>
    /// Fills in what a place picked from a list (or carried over from before the Places page) doesn't say yet: an inn
    /// room's zone and innkeeper, a house's district, ward, plot and world from the teleport list. True when it changed.
    /// </summary>
    public static bool Resolve(SavedPlace p, GameCatalog? catalog, List<Teleporter.Destination>? homes)
    {
        var before = (p.Territory, p.InnNpc, p.Zone, p.District, p.Ward, p.Plot, p.Room, p.World);
        if (p.Kind == PlaceKind.InnRoom && InnOf(p, catalog) is { } inn)
        {
            p.InnNpc = inn.NpcId;
            if (p.Territory == 0) p.Territory = inn.RoomTerritory;
            if (p.Zone.Length == 0) p.Zone = "Inn room in " + inn.City;
        }
        if (p.IsHome && (p.District == 0 || p.Ward < 0 || (p.Kind == PlaceKind.House && p.Plot < 0))
            && homes?.FirstOrDefault(d => d.AetheryteId == p.Aetheryte && d.SubIndex == p.SubIndex) is { } home)
        {
            Fill(p, home);
            if (p.Zone.Length == 0) p.Zone = home.Estate ?? home.Name;
        }
        return before != (p.Territory, p.InnNpc, p.Zone, p.District, p.Ward, p.Plot, p.Room, p.World);
    }

    /// <summary>The district, ward, plot, room and world of an estate in the teleport list, from the game's house id where it has one.</summary>
    private static void Fill(SavedPlace p, Teleporter.Destination d)
    {
        p.District = d.TerritoryId;
        p.Ward = WardOf(d);
        if (d.House != 0 && d.House != ulong.MaxValue)
        {
            var id = (HouseId)d.House;
            p.Plot = id.IsApartment ? -1 : id.PlotIndex;
            if (id.IsApartment && id.RoomNumber > 0) p.Room = id.RoomNumber;
            if (id.WorldId != 0) p.World = id.WorldId;
        }
        else if (!d.Apartment) p.Plot = d.Plot;
    }

    public static GameCatalog.Inn? InnOf(SavedPlace p, GameCatalog? catalog)
        => catalog?.Inns.FirstOrDefault(i => (p.InnNpc != 0 && i.NpcId == p.InnNpc) || (p.InnNpc == 0 && p.Territory != 0 && i.RoomTerritory == p.Territory));

    /// <summary>The ward of a house or apartment in the teleport list (0-based): from the game's house id, else the list's own ward.</summary>
    private static int WardOf(Teleporter.Destination d)
    {
        if (d.House != 0 && d.House != ulong.MaxValue) return ((HouseId)d.House).WardIndex;
        return d.Ward;
    }

    /// <summary>
    /// The teleport list's entry for the house you're in. The game's own id of each entry first; then which of
    /// your estates (free company, personal, shared, apartment) this is; then ward and plot.
    /// </summary>
    private static Teleporter.Destination? MatchHome(List<Teleporter.Destination> homes, HouseId here)
    {
        if (homes.FirstOrDefault(d => d.House != 0 && SameHouse(d.House, here)) is { } byId) return byId;

        var kinds = new (EstateType Kind, int Index)[]
        {
            (EstateType.FreeCompanyEstate, 0), (EstateType.PersonalEstate, 0), (EstateType.SharedEstate, 0),
            (EstateType.SharedEstate, 1), (EstateType.ApartmentRoom, 0),
        };
        foreach (var (kind, index) in kinds)
        {
            HouseId owned;
            try { owned = HousingManager.GetOwnedHouseId(kind, index); }
            catch (Exception) { continue; }
            if (owned.Id == 0 || owned.Id == ulong.MaxValue || !SameHouse(owned, here)) continue;
            var ofKind = homes.Where(d => d.Kind == kind || (kind == EstateType.ApartmentRoom && d.Apartment)).ToList();
            if (ofKind.Count == 1 || (ofKind.Count > 1 && kind != EstateType.SharedEstate)) return ofKind[0];
            if (ofKind.Count > index) return ofKind[index];
        }

        var byPlot = homes.Where(d => d.Apartment == here.IsApartment && d.Ward == here.WardIndex && (here.IsApartment || d.Plot == here.PlotIndex)).ToList();
        return byPlot.FirstOrDefault(d => d.TerritoryId == here.TerritoryTypeId) ?? (byPlot.Count == 1 ? byPlot[0] : null);
    }

    /// <summary>The same house (or apartment): ward, plot or room, district and world, where both ids say.</summary>
    private static bool SameHouse(HouseId a, HouseId b)
    {
        if (a.IsApartment != b.IsApartment || a.WardIndex != b.WardIndex) return false;
        if (a.IsApartment ? a.ApartmentDivision != b.ApartmentDivision || (a.RoomNumber != b.RoomNumber && a.RoomNumber > 0 && b.RoomNumber > 0)
                          : a.PlotIndex != b.PlotIndex) return false;
        if (a.TerritoryTypeId != 0 && b.TerritoryTypeId != 0 && a.TerritoryTypeId != b.TerritoryTypeId) return false;
        return a.WorldId == 0 || b.WorldId == 0 || a.WorldId == b.WorldId;
    }

    // ------------------------------------------------------------------ where the character is

    /// <summary>In the place's zone, and for a house or apartment inside the right one: what's left is a walk.</summary>
    public static bool InPlace(SavedPlace s)
    {
        if (s.InHousingWard) return OutsideInWard(s);
        if (s.IsHome)
        {
            if (s.Territory != 0 && Services.ClientState.TerritoryType != s.Territory) return false;
            var hm = HousingManager.Instance();
            if (hm == null || !hm->IsInside()) return false;
            var id = hm->GetCurrentIndoorHouseId();
            var apartment = s.Kind == PlaceKind.Apartment;
            return id.IsApartment == apartment && id.WardIndex == s.Ward
                   && (apartment ? s.Room < 0 || id.RoomNumber == s.Room : id.PlotIndex == s.Plot && id.RoomNumber == 0)
                   && (s.District == 0 || id.TerritoryTypeId == 0 || id.TerritoryTypeId == s.District)
                   && (s.World == 0 || id.WorldId == s.World);
        }
        return s.Territory != 0 && Services.ClientState.TerritoryType == s.Territory;
    }

    /// <summary>At the place: inside it (an inn room or house without a point), or within its radius of the point.</summary>
    public static bool IsAt(SavedPlace s)
    {
        if (!InPlace(s)) return false;
        if (!s.HasPoint) return true;
        return Services.Objects.LocalPlayer is { } me && Vector2.Distance(new Vector2(me.Position.X, me.Position.Z), new Vector2(s.X, s.Z)) <= s.Radius + 0.5f;
    }

    /// <summary>Outside in the place's housing district, in its ward.</summary>
    public static bool OutsideInWard(SavedPlace s)
    {
        if (s.District == 0 || Services.ClientState.TerritoryType != s.District) return false;
        var hm = HousingManager.Instance();
        return hm != null && hm->IsOutside() && hm->GetCurrentWard() == s.Ward;
    }

    /// <summary>Inside some house or apartment (after a door whose inside zone isn't known yet).</summary>
    public static bool InsideAHouse()
    {
        var hm = HousingManager.Instance();
        return hm != null && hm->IsInside();
    }

    /// <summary>
    /// Monsters can't interrupt crafting here: anywhere but a field zone (a city, an inn room, a housing district, a house,
    /// a Cosmic planet), or next to an aetheryte in a field zone.
    /// </summary>
    public static bool SafeHere()
    {
        var territory = Services.ClientState.TerritoryType;
        if (UseOf(territory) != FieldUse) return true;
        if (Services.Objects.LocalPlayer is not { } me) return false;
        return Teleporter.Unlocked().Where(d => d.TerritoryId == territory && d.Estate == null)
            .Any(d => Teleporter.Position(d.AetheryteId) is { } p && Vector2.Distance(new(p.X, p.Z), new(me.Position.X, me.Position.Z)) <= AetheryteSafe);
    }

    /// <summary>
    /// The zone's aetheryte nearest to a point, as a place to walk to and craft at, away from monsters. Null when the zone
    /// has no unlocked aetheryte.
    /// </summary>
    public static SavedPlace? AetheryteSpot(uint territory, Vector2 near)
    {
        var best = Teleporter.Unlocked().Where(d => d.TerritoryId == territory && d.Estate == null)
            .Select(d => (Dest: d, At: Teleporter.Position(d.AetheryteId)))
            .Where(x => x.At != null)
            .OrderBy(x => Vector2.Distance(new(x.At!.Value.X, x.At.Value.Z), near))
            .FirstOrDefault();
        if (best.Dest is not { } dest || best.At is not { } at) return null;
        return new SavedPlace
        {
            Kind = PlaceKind.Spot, Territory = territory, HasPoint = true, X = at.X, Y = at.Y, Z = at.Z, Radius = 8f,
            Zone = $"the {dest.Name} aetheryte",
        };
    }

    private static uint UseOf(uint territory)
        => Services.Data.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(territory)?.TerritoryIntendedUse.RowId ?? 0;

    /// <summary>A Cosmic Exploration planet.</summary>
    public static bool IsPlanet(uint territory) => UseOf(territory) == CosmicUse;

    /// <summary>Where the character is: the zone, and for an inn room or a house the city or district outside it.</summary>
    private static HashSet<uint> HereZones(GameCatalog? catalog)
    {
        var territory = Services.ClientState.TerritoryType;
        var here = new HashSet<uint> { territory };
        if (catalog?.Inns.FirstOrDefault(i => i.RoomTerritory == territory) is { } inn) here.Add(inn.TerritoryId);
        var hm = HousingManager.Instance();
        if (hm != null && hm->IsInside() && hm->GetCurrentIndoorHouseId().TerritoryTypeId is var district and not 0) here.Add(district);
        return here;
    }

    /// <summary>The zones a place counts as being in: its own, and for an inn room or house the city or district outside.</summary>
    private static List<uint> ZonesOf(SavedPlace p, GameCatalog? catalog)
    {
        var zones = new List<uint>();
        void Add(uint z) { if (z != 0 && !zones.Contains(z)) zones.Add(z); }
        switch (p.Kind)
        {
            case PlaceKind.Spot:
                Add(p.InHousingWard ? p.District : p.Territory);
                break;
            case PlaceKind.InnRoom:
                Add(p.Territory);
                if (InnOf(p, catalog) is { } inn) { Add(inn.TerritoryId); Add(inn.RoomTerritory); }
                break;
            default:
                Add(p.District);
                Add(p.Territory);
                break;
        }
        return zones;
    }

    // ------------------------------------------------------------------ what each place comes to

    /// <summary>Works out <see cref="Last"/> again, twice a second at most. Framework thread.</summary>
    public static void Refresh(CoreContext core)
    {
        if (DateTime.UtcNow - refreshedAt < TimeSpan.FromMilliseconds(500)) return;
        refreshedAt = DateTime.UtcNow;
        Last = States(core);
        LastTerritory = Services.ClientState.TerritoryType;
        if (core.Plans.Catalog is { } catalog) OpenInns = catalog.Inns.Where(InnOpen).Select(i => i.NpcId).ToHashSet();
    }

    /// <summary>Every place's state, by id. Framework thread (it reads the teleport list, the house and the character).</summary>
    public static Dictionary<int, PlaceState> States(CoreContext core)
    {
        var list = core.Config.Places.List;
        var result = new Dictionary<int, PlaceState>();
        var catalog = core.Plans.Catalog;
        var me = Services.Objects.LocalPlayer;
        if (me == null || !Services.ClientState.IsLoggedIn)
        {
            foreach (var p in list) result[p.Id] = new PlaceState("Log in first.", 0, false, false, ZonesOf(p, catalog));
            return result;
        }
        var unlocked = Teleporter.Unlocked();
        var homes = unlocked.Where(d => d.Estate != null).ToList();
        var here = HereZones(catalog);
        var changed = false;
        foreach (var p in list)
        {
            changed |= Resolve(p, catalog, homes);
            var zones = ZonesOf(p, catalog);
            var inZone = zones.Any(here.Contains);
            if (IsAt(p))
            {
                result[p.Id] = new PlaceState(null, 0, true, true, zones);
                continue;
            }
            var (why, trip) = TripTo(p, catalog, me, unlocked, homes);
            result[p.Id] = new PlaceState(why, why == null ? TripTime.Seconds(trip) : 0, inZone, false, zones);
        }
        if (changed) core.Config.Save();
        return result;
    }

    /// <summary>The trip to a place from here, or why a run can't make it now.</summary>
    private static (string? Why, Trip Trip) TripTo(SavedPlace p, GameCatalog? catalog, IGameObject me, List<Teleporter.Destination> unlocked,
        List<Teleporter.Destination> homes)
    {
        var territory = Services.ClientState.TerritoryType;
        var at = new Vector2(me.Position.X, me.Position.Z);
        var point = new Vector2(p.X, p.Z);
        var world = Services.Objects.LocalPlayer?.CurrentWorld.RowId ?? 0;
        float Walk(Vector2 from, Vector2 to) => Vector2.Distance(from, to);
        switch (p.Kind)
        {
            case PlaceKind.Spot when p.InHousingWard:
                if (p.World != 0 && p.World != world) return ("That ward's world isn't your current world.", default);
                if (OutsideInWard(p)) return (null, new Trip(WalkYalms: Walk(at, point)));
                if (!homes.Any(d => d.AetheryteId == p.Aetheryte && d.SubIndex == p.SubIndex))
                    return ("The house that leads to that ward isn't in your teleport list.", default);
                return (null, new Trip(Teleport: true, WalkYalms: UnknownWalk));

            case PlaceKind.Spot:
                if (territory == p.Territory) return (null, new Trip(WalkYalms: Walk(at, point)));
                if (IsPlanet(p.Territory)) return ($"Only while you're on {ZoneName(p.Territory)}.", default);
                if (AetherytePos(unlocked, p.Territory, point) is { } landing) return (null, new Trip(Teleport: true, WalkYalms: Walk(landing, point)));
                if (Teleporter.AethernetRoute(p.Territory) != null) return (null, new Trip(Teleport: true, Aethernet: true, WalkYalms: UnknownWalk));
                return ($"No aetheryte you've unlocked leads to {ZoneName(p.Territory)}.", default);

            case PlaceKind.InnRoom:
                if (InnOf(p, catalog) is not { } inn) return ("Provenance doesn't know this inn's innkeeper.", default);
                if (!InnOpen(inn)) return ("This inn room isn't open to you yet.", default);
                var inside = p.HasPoint ? EstateWalk : 0;
                if (territory == inn.RoomTerritory) return (null, new Trip(WalkYalms: p.HasPoint ? Walk(at, point) : 0));
                if (territory == inn.TerritoryId) return (null, new Trip(Doors: 1, WalkYalms: Walk(at, inn.Position) + inside));
                if (AetherytePos(unlocked, inn.TerritoryId, inn.Position) is { } cityLanding)
                    return (null, new Trip(Teleport: true, Doors: 1, WalkYalms: Walk(cityLanding, inn.Position) + inside));
                if (Teleporter.AethernetRoute(inn.TerritoryId) != null) return (null, new Trip(Teleport: true, Aethernet: true, Doors: 1, WalkYalms: UnknownWalk + inside));
                return ($"No aetheryte you've unlocked leads to {inn.City}.", default);

            default:
                if (p.World != 0 && p.World != world) return ("That house's world isn't your current world.", default);
                if (InPlace(p)) return (null, new Trip(WalkYalms: p.HasPoint ? Walk(at, point) : 0));
                var corner = p.HasPoint ? EstateWalk : 0;
                if (OutsideInWard(p)) return (null, new Trip(Doors: 1, WalkYalms: EstateWalk + corner));
                if (!homes.Any(d => d.AetheryteId == p.Aetheryte && d.SubIndex == p.SubIndex))
                    return (p.Kind == PlaceKind.Apartment ? "That apartment isn't in this character's teleport list." : "That house isn't in this character's teleport list.", default);
                return (null, new Trip(Teleport: true, Doors: 1, WalkYalms: EstateWalk + corner));
        }
    }

    /// <summary>Where a teleport into the zone lands: its unlocked aetheryte nearest to a point.</summary>
    private static Vector2? AetherytePos(List<Teleporter.Destination> unlocked, uint territory, Vector2 near)
        => unlocked.Where(d => d.TerritoryId == territory && d.Estate == null)
            .Select(d => Teleporter.Position(d.AetheryteId))
            .Where(p => p != null)
            .Select(p => new Vector2(p!.Value.X, p.Value.Z))
            .OrderBy(p => Vector2.Distance(p, near))
            .Cast<Vector2?>()
            .FirstOrDefault();

    // ------------------------------------------------------------------ which place a run goes to

    /// <summary>
    /// Where the run crafts (<see cref="PlaceChoice.ForCrafting"/>): a place ticked "Craft here", right here, or the zone's
    /// nearest aetheryte (then the place is a spot by it). Cosmic Exploration never leaves the planet. Framework thread.
    /// </summary>
    public static (CraftAt At, SavedPlace? Place) ForCrafting(CoreContext core, bool cosmic)
    {
        // The gathering loop asks every frame while it waits: the answer holds for a second, in the same zone.
        var territoryNow = Services.ClientState.TerritoryType;
        if (craftCache is { } c && c.Cosmic == cosmic && c.Territory == territoryNow && DateTime.UtcNow < c.Until
            && (c.Place == null || c.Place.Id == 0 || core.Config.Places.List.Contains(c.Place)))
            return (c.At, c.Place);
        var answer = WorkOutCrafting(core, cosmic);
        craftCache = (cosmic, territoryNow, DateTime.UtcNow.AddSeconds(1), answer.At, answer.Place);
        return answer;
    }

    private static (bool Cosmic, uint Territory, DateTime Until, CraftAt At, SavedPlace? Place)? craftCache;

    private static (CraftAt At, SavedPlace? Place) WorkOutCrafting(CoreContext core, bool cosmic)
    {
        var states = States(core);
        var list = core.Config.Places.List;
        var options = list.Where(p => p.CraftHere && states.TryGetValue(p.Id, out var st) && st.Reachable)
            .Select(p => new PlaceOption(p.Id, states[p.Id].Seconds, states[p.Id].InThisZone || states[p.Id].There)).ToList();
        var territory = Services.ClientState.TerritoryType;
        var me = Services.Objects.LocalPlayer;
        var near = me != null ? new Vector2(me.Position.X, me.Position.Z) : Vector2.Zero;
        var aetheryte = AetheryteSpot(territory, near);
        var d = PlaceChoice.ForCrafting(options, core.Config.Places.WhenNoPlace, cosmic, SafeHere(), aetheryte != null, Chance, lastCraftPick);
        if (d.At == CraftAt.Place) lastCraftPick = d.Place;
        return d.At switch
        {
            CraftAt.Place => (CraftAt.Place, list.FirstOrDefault(p => p.Id == d.Place)),
            CraftAt.Aetheryte => (CraftAt.Aetheryte, aetheryte),
            _ => (CraftAt.Here, null),
        };
    }

    /// <summary>Where a run goes when it ends: the nearest place ticked "Go here when a run ends", this zone's first. Framework thread.</summary>
    public static SavedPlace? ForAfterRun(CoreContext core)
    {
        var states = States(core);
        var list = core.Config.Places.List;
        var options = list.Where(p => p.AfterRun && states.TryGetValue(p.Id, out var st) && st.Reachable)
            .Select(p => new PlaceOption(p.Id, states[p.Id].Seconds, states[p.Id].InThisZone || states[p.Id].There)).ToList();
        var pick = PlaceChoice.Pick(options, Chance, lastAfterPick);
        lastAfterPick = pick;
        return list.FirstOrDefault(p => p.Id == pick);
    }

    /// <summary>
    /// For the plan: a short note when the run will craft in a zone with no crafting place (null when it has one, or
    /// there's nothing worth saying). Reads <see cref="Last"/>, so it's safe while drawing.
    /// </summary>
    /// <param name="territory">The zone (or planet) the crafting happens in; null when that isn't known yet (gathering first).</param>
    public static string? CraftNote(CoreContext core, uint? territory, bool cosmic)
    {
        var places = core.Config.Places;
        var crafting = places.List.Where(p => p.CraftHere).ToList();
        var ticked = crafting.Where(p => !Last.TryGetValue(p.Id, out var st) || st.Reachable).ToList();
        if (territory is not { } t)
            return crafting.Count == 0 ? "No crafting place set: the run will craft where it's safe from monsters, at an aetheryte when it's out in the field." : null;
        // A place in that zone counts even when it can't be reached from where the character is now (a planet's, seen from
        // elsewhere): the Places page says why when that matters.
        bool Covers(SavedPlace p) => Last.TryGetValue(p.Id, out var st) ? st.Zones.Contains(t) : p.Territory == t || p.District == t;
        if (crafting.Any(Covers)) return null;
        var zone = ZoneName(t);
        if (cosmic) return $"No crafting place on {zone}: missions are crafted where the character stands.";
        if (places.WhenNoPlace == NoPlaceRule.TravelToNearest && ticked.Count > 0) return $"No crafting place in {zone}: the run will travel to the nearest one to craft.";
        return UseOf(t) == FieldUse
            ? $"No crafting place in {zone}: the run will craft at the aetheryte."
            : $"No crafting place in {zone}: the run will craft right there.";
    }

    // ------------------------------------------------------------------ doors

    /// <summary>
    /// The door to go through: the apartment building's entrance, or the nearest house door. A teleport to an
    /// estate lands at its gate, so the nearest door is the house's own.
    /// </summary>
    public static IGameObject? Door(SavedPlace s)
    {
        IGameObject? door;
        if (s.Kind == PlaceKind.Apartment) door = Interact.Nearest(ObjectKind.EventObj, id => id == ApartmentEntrance);
        else
        {
            houseDoors ??= HouseDoors();
            door = Interact.Nearest(ObjectKind.EventObj, houseDoors.Contains);
        }
        return door != null && Interact.Distance(door) < 60f ? door : null;
    }

    /// <summary>Every EObj named like a house's door, in the client language.</summary>
    private static HashSet<uint> HouseDoors()
    {
        var names = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.EObjName>();
        var door = names.GetRowOrDefault(HouseEntranceName)?.Singular.ExtractText() ?? "";
        if (door.Length == 0) return new HashSet<uint> { HouseEntranceName };
        return names.Where(r => string.Equals(r.Singular.ExtractText(), door, StringComparison.OrdinalIgnoreCase)).Select(r => r.RowId).ToHashSet();
    }

    /// <summary>"Go to your apartment" in the client language (and in English as a fallback).</summary>
    public static string[] ApartmentEntry()
    {
        var labels = new List<string>();
        try
        {
            var sheet = Services.Data.GetExcelSheet<Lumina.Excel.RawRow>(name: ApartmentMenuSheet);
            if (sheet.GetRowOrDefault(0) is { } row && row.ReadStringColumn(1).ExtractText() is { Length: > 0 } text) labels.Add(text);
        }
        catch (Exception e)
        {
            Services.Log.Warning(e, "Couldn't read the apartment entrance menu text");
        }
        labels.Add("Go to your apartment");
        return labels.ToArray();
    }

    // ------------------------------------------------------------------ words

    /// <summary>A zone's name ("Limsa Lominsa Lower Decks", "Sinus Ardorum").</summary>
    public static string ZoneName(uint territory)
        => Services.Data.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(territory)?.PlaceName.ValueNullable?.Name.ExtractText() is { Length: > 0 } n
            ? n : "zone " + territory;

    /// <summary>The kind in words: "Inn room", "House", "Apartment", "Spot".</summary>
    public static string KindName(PlaceKind kind) => kind switch
    {
        PlaceKind.InnRoom => "Inn room",
        PlaceKind.House => "House",
        PlaceKind.Apartment => "Apartment",
        _ => "Spot",
    };

    /// <summary>What the page calls it: the name the player gave, else its kind.</summary>
    public static string Title(SavedPlace p) => p.Name.Trim().Length > 0 ? p.Name.Trim() : KindName(p.Kind);

    /// <summary>
    /// Where it is, for the run's log: the zone text, never the player's own name for it ("Inn room in Limsa Lominsa",
    /// "Mist, ward 5, plot 12 (free company house)", "Sinus Ardorum"). No world: the zone text has none.
    /// </summary>
    public static string Describe(SavedPlace p) => p.Zone.Length > 0 ? p.Zone : p.Territory != 0 ? ZoneName(p.Territory) : KindName(p.Kind).ToLowerInvariant();

    /// <summary>For the debug log: the kind and zone ids only.</summary>
    public static string Trace(SavedPlace p) => $"{p.Kind} (zone {p.Territory}, district {p.District}, point {p.HasPoint}, radius {p.Radius:0.#})";
}
