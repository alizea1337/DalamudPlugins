using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Maps;
using Provenance.Core.Logic.SavedPlaces;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Workers;

/// <summary>
/// Where the character is against the places: in a place, at it, safe from monsters; and what each place comes to from
/// here (reachable or why not, how long the trip takes). Framework thread.
/// </summary>
internal static unsafe class PlaceReach
{
    /// <summary>Within this of an aetheryte counts as safe to craft in a field zone (settlements and camps keep monsters away).</summary>
    public const float AetheryteSafe = 25f;
    /// <summary>A guess at the walk from an estate's gate to its door, and from the door to a corner inside.</summary>
    private const float EstateWalk = 20f;
    /// <summary>A guess at the walk after an aethernet hop, or from a housing ward's landing to a spot in it.</summary>
    private const float UnknownWalk = 35f;

    public static GameCatalog.Inn? InnOf(SavedPlace p, GameCatalog? catalog) => catalog?.Inns.FirstOrDefault(i => i.NpcId == p.InnNpc);

    private static uint UseOf(uint territory)
        => Services.Data.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(territory)?.TerritoryIntendedUse.RowId ?? uint.MaxValue;

    /// <summary>A Cosmic Exploration planet.</summary>
    public static bool IsPlanet(uint territory) => UseOf(territory) == SafeZones.CosmicPlanet;

    /// <summary>A zone that's safe to craft in anywhere (<see cref="SafeZones.IsSafe"/>).</summary>
    public static bool SafeZone(uint territory) => SafeZones.IsSafe(UseOf(territory));

    /// <summary>A field zone: safe only by an aetheryte.</summary>
    public static bool FieldZone(uint territory) => UseOf(territory) == SafeZones.Field;

    /// <summary>In the place's zone, and for a house or apartment inside the right one: what's left is a walk.</summary>
    public static bool InPlace(SavedPlace s)
    {
        if (s.InHousingWard) return OutsideInWard(s);
        if (s.IsHome)
        {
            if (s.HasPoint && Services.ClientState.TerritoryType != s.Territory) return false;
            var hm = HousingManager.Instance();
            if (hm == null || !hm->IsInside()) return false;
            var id = hm->GetCurrentIndoorHouseId();
            if (Teleporter.AddressOf(id) is not { } here) return false;
            var world = EstateWorld(s);
            var apartment = s.Kind == PlaceKind.Apartment;
            if (here.Apartment != apartment || here.Ward != s.Ward || here.District != s.District ||
                world == 0 || world != Services.Objects.LocalPlayer?.CurrentWorld.RowId ||
                (here.World != 0 && world != here.World)) return false;
            if (!apartment) return here.Plot == s.Plot && here.Room == null;
            if (here.Room == null) return false;
            if (s.Room is > 0 && s.ApartmentDivision is { } division) return here.Room == s.Room && here.ApartmentDivision == division;
            // Older places may omit the building or the room. Check the character's own apartment before counting arrival.
            return PlaceCapture.EstateOf(s, Teleporter.Homes()) is { } ticket && PlaceCapture.InsideHome(ticket, id);
        }
        return s.Territory != 0 && Services.ClientState.TerritoryType == s.Territory;
    }

    internal static bool Furnished(SavedPlace place) => place.InHousingWard && place.HasPoint
        && UseOf(place.District) == SafeZones.HousingDistrict;

    internal static YardVisit? WardHere()
    {
        var hm = HousingManager.Instance();
        if (hm == null || !hm->IsOutside()) return null;
        return new YardVisit(Services.ClientState.TerritoryType, hm->GetCurrentWard(), hm->GetCurrentDivision());
    }

    /// <summary>Inside the right place and within reach of its floor. A furnished ward spot uses its checked floor.</summary>
    public static bool IsAt(CoreContext core, SavedPlace s, bool requireFloor = false)
        => AtPlace(core, s, requireFloor, out _) == true;

    internal static bool? AtPlace(CoreContext core, SavedPlace s, bool requireFloor, out DateTime? searchDeadline)
    {
        searchDeadline = null;
        if (!InPlace(s)) return false;
        if (!s.HasPoint) return true;
        if (Services.Objects.LocalPlayer is not { } me) return false;
        var furnished = Furnished(s);
        var reach = furnished ? YardSpot.Radius(s.Radius, SavedPlace.DefaultRadius) + 0.6f : s.Radius + 0.5f;
        if (YardSpot.FlatSquared(me.Position, new(s.X, s.Y, s.Z)) > reach * reach || reach < 0) return false;
        if (!furnished) return !requireFloor || s.OnSavedFloor(me.Position.Y);
        var answer = core.PlaceWatch.Yards.Resolve(s, me.Position, out searchDeadline);
        if (!answer.IsReady)
        {
            // An unavailable map cannot establish that the character left or that the pin is blocked.
            if (answer.Status != NavStatus.NotReady) searchDeadline = DateTime.MinValue;
            return null;
        }
        return answer.Value is { } floor && YardSpot.At(floor, me.Position);
    }

    /// <summary>Outside in the place's housing district, in its ward.</summary>
    public static bool OutsideInWard(SavedPlace s, Teleporter.Destination? estate = null)
    {
        if (s.District == 0 || Services.ClientState.TerritoryType != s.District) return false;
        var world = EstateWorld(s, estate);
        if (world == 0 || Services.Objects.LocalPlayer?.CurrentWorld.RowId != world) return false;
        var hm = HousingManager.Instance();
        return hm != null && hm->IsOutside() && hm->GetCurrentWard() == s.Ward;
    }

    // Older places sometimes have no world. Their current, matching estate ticket can supply it.
    internal static uint EstateWorld(SavedPlace s, Teleporter.Destination? estate = null) =>
        s.World != 0 ? s.World : (estate ?? PlaceCapture.EstateOf(s, Teleporter.Homes()))?.Address?.World ?? 0;

    /// <summary>
    /// Monsters can't interrupt crafting here: a zone safe anywhere (a city, an inn room, a housing district, a house or
    /// apartment, a Cosmic planet), or next to an aetheryte in a field zone. Anything else (the Diadem, Eureka, Bozja, a
    /// duty) isn't.
    /// </summary>
    public static bool SafeHere()
    {
        var territory = Services.ClientState.TerritoryType;
        if (SafeZone(territory)) return true;
        if (!FieldZone(territory) || Services.Objects.LocalPlayer is not { } me) return false;
        return Teleporter.Unlocked().Where(d => d.TerritoryId == territory && d.Estate == null)
            .Any(d => Teleporter.Position(d.AetheryteId) is { } p && Vector2.Distance(new(p.X, p.Z), new(me.Position.X, me.Position.Z)) <= AetheryteSafe);
    }

    /// <summary>
    /// The zone's aetheryte nearest to a point, as a spot to walk to and craft at, away from monsters (not a saved place:
    /// its id is 0). Null when the zone has no unlocked aetheryte.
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
            Zone = L($"the {dest.Name} aetheryte"),
        };
    }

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

    /// <summary>Every place's state, by id. Framework thread (it reads the teleport list, the house and the character).</summary>
    public static Dictionary<int, PlaceState> States(CoreContext core)
    {
        var list = core.Config.Places.List;
        var result = new Dictionary<int, PlaceState>();
        var catalog = core.Plans.Catalog;
        var me = Services.Objects.LocalPlayer;
        if (me == null || !Services.ClientState.IsLoggedIn)
        {
            foreach (var p in list) result[p.Id] = new PlaceState(L("Log in first."), 0, false, false, ZonesOf(p, catalog));
            return result;
        }
        var unlocked = Teleporter.Unlocked();
        var homes = Teleporter.Homes(unlocked);
        var here = HereZones(catalog);
        foreach (var p in list)
        {
            var zones = ZonesOf(p, catalog);
            if (IsAt(core, p))
            {
                result[p.Id] = new PlaceState(null, 0, true, true, zones);
                continue;
            }
            if (Furnished(p) && InPlace(p) && core.PlaceWatch.Yards.KnownBlocked(p, me.Position))
            {
                result[p.Id] = new PlaceState(YardSpot.Blocked, 0, true, false, zones);
                continue;
            }
            var (why, trip) = TripTo(core, p, catalog, me, unlocked, homes);
            result[p.Id] = new PlaceState(why, why == null ? TripTime.Seconds(trip) : 0, zones.Any(here.Contains), false, zones);
        }
        return result;
    }

    /// <summary>The trip to a place from here, or why a run can't make it now.</summary>
    internal static (string? Why, Trip Trip) TripTo(CoreContext core, SavedPlace p, GameCatalog? catalog, IGameObject me,
        List<Teleporter.Destination> unlocked, List<Teleporter.Destination> homes)
    {
        var territory = Services.ClientState.TerritoryType;
        var at = new Vector2(me.Position.X, me.Position.Z);
        var point = new Vector2(p.X, p.Z);
        var world = Services.Objects.LocalPlayer?.CurrentWorld.RowId ?? 0;
        float Walk(Vector2 from, Vector2 to) => Vector2.Distance(from, to);
        switch (p.Kind)
        {
            case PlaceKind.Spot when p.InHousingWard:
                var yardWorld = EstateWorld(p);
                if (yardWorld != 0 && yardWorld != world) return (L("That ward's world isn't your current world."), default);
                if (OutsideInWard(p)) return (null, new Trip(WalkYalms: Walk(at, point)));
                if (PlaceCapture.EstateOf(p, homes) == null) return (PlaceCapture.MissingEstate(p), default);
                return (null, new Trip(Teleport: true, WalkYalms: UnknownWalk));

            case PlaceKind.Spot:
                if (territory == p.Territory) return (null, new Trip(WalkYalms: Walk(at, point)));
                if (IsPlanet(p.Territory)) return (L($"Only while you're on {PlaceWords.ZoneName(p.Territory)}."), default);
                if (AetherytePos(unlocked, p.Territory, point) is { } landing) return (null, new Trip(Teleport: true, WalkYalms: Walk(landing, point)));
                if (Teleporter.AethernetRoute(p.Territory) != null) return (null, new Trip(Teleport: true, Aethernet: true, WalkYalms: UnknownWalk));
                return (L($"No aetheryte you've unlocked leads to {PlaceWords.ZoneName(p.Territory)}."), default);

            case PlaceKind.InnRoom:
                if (InnOf(p, catalog) is not { } inn) return (L("Provenance doesn't know this inn's innkeeper."), default);
                if (core.PlaceWatch.InnClosed(inn.NpcId)) return (L("This inn room isn't open to you yet: the innkeeper didn't offer it."), default);
                if (PlaceDoors.InnRoomEntry(inn) == null) return (L("Provenance couldn't read what the innkeeper offers, so a run couldn't ask for the room."), default);
                var inside = p.HasPoint ? EstateWalk : 0;
                if (territory == inn.RoomTerritory) return (null, new Trip(WalkYalms: p.HasPoint ? Walk(at, point) : 0));
                if (territory == inn.TerritoryId) return (null, new Trip(Doors: 1, WalkYalms: Walk(at, inn.Position) + inside));
                if (AetherytePos(unlocked, inn.TerritoryId, inn.Position) is { } cityLanding)
                    return (null, new Trip(Teleport: true, Doors: 1, WalkYalms: Walk(cityLanding, inn.Position) + inside));
                if (Teleporter.AethernetRoute(inn.TerritoryId) != null) return (null, new Trip(Teleport: true, Aethernet: true, Doors: 1, WalkYalms: UnknownWalk + inside));
                return (L($"No aetheryte you've unlocked leads to {inn.City}."), default);

            default:
                var homeWorld = EstateWorld(p);
                if (homeWorld != 0 && homeWorld != world) return (L("That house's world isn't your current world."), default);
                if (InPlace(p)) return (null, new Trip(WalkYalms: p.HasPoint ? Walk(at, point) : 0));
                var corner = p.HasPoint ? EstateWalk : 0;
                if (PlaceCapture.EstateOf(p, homes) is not { } estate)
                    return (PlaceCapture.MissingEstate(p), default);
                if (PlaceDoors.EntranceFromHere(p, usedEstateTeleport: false, estate) is { } door)
                    return (null, new Trip(Doors: 1, WalkYalms: Interact.Distance(door) + corner));
                return (null, new Trip(Teleport: true, Doors: 1, WalkYalms: EstateWalk + corner));
        }
    }

    /// <summary>Price a trip from another zone, even while the player is still at the gathering point.</summary>
    internal static Trip? ReturnTrip(uint territory, Vector2 point)
    {
        if (AetherytePos(Teleporter.Unlocked(), territory, point) is { } direct)
            return new Trip(Teleport: true, WalkYalms: Vector2.Distance(direct, point));
        if (Teleporter.AethernetRoute(territory) is { } route && Teleporter.Position(route.Shard) is { } shard)
            return new Trip(Teleport: true, Aethernet: true, WalkYalms: Vector2.Distance(new(shard.X, shard.Z), point));
        return null;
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
}
