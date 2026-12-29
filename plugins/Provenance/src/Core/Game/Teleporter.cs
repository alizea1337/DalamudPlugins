using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Config;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Excel.Sheets;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Nav.Move;
using Provenance.Core.Logic.Run;
using Provenance.Core.Logic.SavedPlaces;
using Provenance.Core.Logic.Text;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Game;

/// <summary>
/// Provenance's own teleport: the game's aetheryte list, picking a destination, and the checks the
/// game makes before it lets you cast Teleport. No other plugin involved.
/// </summary>
internal static unsafe class Teleporter
{
    /// <param name="Estate">For houses and apartments: "Mist, ward 5, plot 12 (free company)"; null for aetherytes.</param>
    /// <param name="Ward">For houses and apartments: the ward (0-based).</param>
    /// <param name="Plot">For houses: the plot (0-based).</param>
    /// <param name="House">For houses and apartments: the game's id of the house (a HouseId), 0 for aetherytes.</param>
    /// <param name="Kind">For houses and apartments: what kind of estate it is.</param>
    /// <param name="EstateWorld">The verified world of an estate whose house id omits it.</param>
    public sealed record Destination(uint AetheryteId, byte SubIndex, string Name, uint TerritoryId, uint GilCost, string? Estate = null,
        int Ward = -1, int Plot = -1, bool Apartment = false, ulong House = 0,
        EstateType Kind = EstateType.Unknown3, uint EstateWorld = 0)
    {
        public EstateAddress? Address
        {
            get
            {
                if (Estate == null) return null;
                if (House is 0 or ulong.MaxValue)
                    return Ward >= 0 && Plot >= 0 && !Apartment ? new EstateAddress(TerritoryId, Ward, Plot, EstateWorld) : null;
                if (AddressOf((HouseId)House) is not { } address || address.District != TerritoryId || address.Apartment != Apartment) return null;
                return address.World == 0 ? address with { World = EstateWorld } : address;
            }
        }
    }

    private static List<Destination> lastList = new();
    private static DateTime lastListAt = DateTime.MinValue;
    private static ulong lastListFor;

    /// <summary>
    /// Aetherytes the character can teleport to, with their gil cost. The game's list is refreshed only when that is
    /// safe (see <see cref="CanRefresh"/>), at most once a second; otherwise the last list read is returned (empty for
    /// another character, or before the first read).
    /// </summary>
    public static List<Destination> Unlocked()
    {
        var contentId = Services.ClientState.IsLoggedIn && Services.PlayerState.IsLoaded ? Services.PlayerState.ContentId : 0;
        if (contentId != lastListFor) { lastList = new(); lastListAt = DateTime.MinValue; lastListFor = contentId; }
        if (DateTime.UtcNow - lastListAt < TimeSpan.FromSeconds(1) || !CanRefresh()) return new List<Destination>(lastList);
        var telepo = Telepo.Instance();
        if (telepo == null) return new List<Destination>(lastList);
        telepo->UpdateAetheryteList();
        var result = new List<Destination>();
        var sheet = Services.Data.GetExcelSheet<Aetheryte>();
        foreach (var info in telepo->TeleportList)
        {
            if (info.AetheryteId == 0) continue;
            var row = sheet.GetRowOrDefault(info.AetheryteId);
            var name = row?.PlaceName.ValueNullable?.Name.ExtractText() ?? "Aetheryte " + info.AetheryteId;
            var destination = new Destination(info.AetheryteId, info.SubIndex, name, info.TerritoryId, info.GilCost);
            result.Add(DescribeEstate(destination, info, row?.PlaceName.RowId ?? 0));
        }
        lastList = result;
        lastListAt = DateTime.UtcNow;
        return new List<Destination>(result);
    }

    /// <summary>
    /// The game's own refresh of the teleport list (Telepo.UpdateAetheryteList) reads the character's data and crashes
    /// the game while that isn't fully there (logging in or out, changing areas). It is called only on the framework
    /// thread, logged in, with the character present and not between areas.
    /// </summary>
    private static bool CanRefresh()
    {
        if (!Services.Framework.IsInFrameworkUpdateThread) return false;
        if (!Services.ClientState.IsLoggedIn || !Services.PlayerState.IsLoaded || Services.PlayerState.ContentId == 0 || Services.Objects.LocalPlayer == null) return false;
        var c = Services.Condition;
        return !(c[ConditionFlag.BetweenAreas] || c[ConditionFlag.BetweenAreas51] || c[ConditionFlag.LoggingOut]);
    }

    /// <summary>Estates with an address and an unambiguous (aetheryte, sub-index) pair for the native teleport.</summary>
    public static List<Destination> Homes() => Homes(Unlocked());

    public static List<Destination> Homes(IEnumerable<Destination> destinations) => destinations.Where(d => d.Estate != null)
        .GroupBy(d => (d.AetheryteId, d.SubIndex)).Where(g => g.Count() == 1).Select(g => g.First())
        .Where(d => d.Address != null).ToList();

    // The Aetheryte sheet uses these PlaceName rows across all five districts, independently of client language.
    private const uint FreeCompanyEstateName = 1145, PrivateEstateName = 1160;

    private static Destination DescribeEstate(Destination destination, TeleportInfo info, uint placeName)
    {
        if (placeName is not (0 or FreeCompanyEstateName or PrivateEstateName)) return destination;
        var territory = Services.Data.GetExcelSheet<TerritoryType>().GetRowOrDefault(info.TerritoryId);
        if (placeName == 0 && territory?.TerritoryIntendedUse.RowId != SafeZones.HousingDistrict) return destination;
        var area = territory?.PlaceName.ValueNullable?.Name.ExtractText() ?? "Housing";
        // Keep an unreadable estate out of public-aetheryte routes as well as the picker.
        var unresolved = destination with { Estate = area };
        if (placeName == 0 || territory?.TerritoryIntendedUse.RowId != SafeZones.HousingDistrict || EstateKind(info, placeName) is not { } kind) return unresolved;
        var apartment = kind is EstateType.ApartmentRoom or EstateType.ApartmentBuilding;
        var house = info.HouseId;
        var packed = AddressOf(house);
        if (house.Id is not (0 or ulong.MaxValue) && packed == null) return unresolved;
        if (packed is { } entry && (entry.District != info.TerritoryId || entry.Apartment != apartment)) return unresolved;
        if (kind != EstateType.SharedEstate && (packed == null || (apartment && packed.Value.Room == null)))
        {
            // A building ticket can omit the room. Its owned room must be in that very building.
            if (HousingManager.MemberFunctionPointers.GetOwnedHouseId == null) return unresolved;
            var ownedId = HousingManager.GetOwnedHouseId(apartment ? EstateType.ApartmentRoom : kind);
            if (AddressOf(ownedId) is { } owned)
            {
                if (packed is { } building && !building.SameBuilding(owned)) return unresolved;
                house = ownedId;
                packed = owned;
            }
        }
        // Residence sharing is unavailable on World Visit. A ticket missing its world can identify a home only here.
        var homeWorld = Services.PlayerState.HomeWorld.RowId;
        var verifiedHomeWorld = homeWorld == Services.Objects.LocalPlayer?.CurrentWorld.RowId ? homeWorld : 0;
        var address = EstateAddress.ForTeleport(info.TerritoryId, apartment ? PlaceKind.Apartment : PlaceKind.House, info.Ward, info.Plot,
            packed, verifiedHomeWorld);
        if (address is not { } target || (apartment && target.Room == null) ||
            (!apartment && kind != EstateType.PersonalChambers && target.Room != null)) return unresolved;
        var description = kind switch
        {
            EstateType.FreeCompanyEstate => "free company house",
            EstateType.PersonalChambers => "private chambers",
            EstateType.SharedEstate => "shared house",
            EstateType.ApartmentBuilding or EstateType.ApartmentRoom => "apartment",
            _ => "house",
        };
        return destination with { Estate = target.Label(area, description), Ward = target.Ward, Plot = target.Plot ?? -1,
            Apartment = apartment, House = packed == null ? 0 : house.Id, Kind = kind,
            EstateWorld = target.World };
    }

    private static EstateType? EstateKind(TeleportInfo info, uint placeName)
    {
        var type = info.EstateType;
        var saysApartment = type is EstateType.ApartmentBuilding or EstateType.ApartmentRoom;
        if (placeName == FreeCompanyEstateName)
        {
            if (saysApartment || info.IsApartment || info.Ward != 0 || info.Plot != 0 ||
                type is EstateType.PersonalEstate or EstateType.SharedEstate) return null;
            if (type == EstateType.PersonalChambers) return type;
            return info.SubIndex == 0 ? EstateType.FreeCompanyEstate : null;
        }
        var selector = EstateAddress.PrivateTeleportKind(info.SubIndex, info.Ward, info.Plot);
        if (selector == null) return null;
        if (selector == PlaceKind.Apartment)
        {
            if (type is EstateType.SharedEstate or EstateType.PersonalEstate or EstateType.PersonalChambers) return null;
            return type == EstateType.ApartmentBuilding ? type : EstateType.ApartmentRoom;
        }
        if (saysApartment || type == EstateType.PersonalChambers) return null;
        if (info.IsSharedHouse)
            return type == EstateType.PersonalEstate ? null : EstateType.SharedEstate;
        return type == EstateType.SharedEstate ? null : EstateType.PersonalEstate;
    }

    internal static EstateAddress? AddressOf(HouseId id)
    {
        if (id.Id is 0 or ulong.MaxValue || id.TerritoryTypeId == 0 || id.IsWorkshop || (!id.IsApartment && id.Unit.Value >= 60)) return null;
        return new EstateAddress(id.TerritoryTypeId, id.WardIndex, id.IsApartment ? null : id.PlotIndex, id.WorldId,
            id.RoomNumber > 0 ? id.RoomNumber : null, id.IsApartment ? id.ApartmentDivision : null);
    }

    /// <summary>Best match by name: exact first, then starts-with, then contains.</summary>
    public static Destination? Find(string query)
    {
        var q = query.Trim();
        if (q.Length == 0) return null;
        var all = Unlocked();
        return all.FirstOrDefault(d => d.Name.Equals(q, StringComparison.CurrentCultureIgnoreCase))
               ?? all.FirstOrDefault(d => d.Name.StartsWith(q, StringComparison.CurrentCultureIgnoreCase))
               ?? all.FirstOrDefault(d => d.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase));
    }

    /// <summary>The unlocked aetheryte in a zone closest to a point (or the cheapest one when the point is unknown).</summary>
    public static Destination? NearestTo(uint territoryId, Vector3? point)
    {
        var candidates = Unlocked().Where(d => d.TerritoryId == territoryId).ToList();
        if (candidates.Count == 0) return null;
        if (point is not { } p) return candidates.OrderBy(d => d.GilCost).First();
        return candidates.OrderBy(d => Position(d.AetheryteId) is { } a ? Vector3.DistanceSquared(a, p) : float.MaxValue).First();
    }

    /// <summary>
    /// For an area without its own aetheryte (Limsa Lominsa Upper Decks, Old Gridania, …): the city's main
    /// aetheryte to teleport to and the attuned aethernet shard in that area to take from there: the one nearest to
    /// <paramref name="goal"/> across, or any of them without one.
    /// </summary>
    public static (Destination Main, uint Shard)? AethernetRoute(uint territoryId, Vector2? goal = null)
    {
        (Destination Main, uint Shard)? best = null;
        var bestAway = float.PositiveInfinity;
        var sheet = Services.Data.GetExcelSheet<Aetheryte>();
        var unlocked = Unlocked();
        var ui = UIState.Instance();
        foreach (var shard in sheet.Where(a => !a.IsAetheryte && a.Territory.RowId == territoryId && a.AethernetName.RowId != 0))
        {
            if (ui == null || !ui->IsAetheryteUnlocked(shard.RowId)) continue;
            var main = sheet.FirstOrDefault(a => a.IsAetheryte && a.AethernetGroup == shard.AethernetGroup && a.AethernetGroup != 0);
            if (main.RowId == 0) continue;
            var dest = unlocked.FirstOrDefault(d => d.AetheryteId == main.RowId);
            if (dest == null) continue;
            if (goal is not { } to) return (dest, shard.RowId);
            var away = Position(shard.RowId) is { } at ? Vector2.Distance(new Vector2(at.X, at.Z), to) : float.MaxValue;
            if (away >= bestAway) continue;
            bestAway = away;
            best = (dest, shard.RowId);
        }
        return best;
    }

    /// <summary>
    /// The attuned aethernet stops in an area that are reached from a main aetheryte outside it (a town's gates to the fields, a town's
    /// other half), each with that aetheryte, unlocked.
    /// </summary>
    public static List<(Destination Main, uint Shard)> StopsFromOutside(uint territoryId)
    {
        var found = new List<(Destination, uint)>();
        var ui = UIState.Instance();
        if (ui == null) return found;
        var sheet = Services.Data.GetExcelSheet<Aetheryte>();
        List<Destination>? unlocked = null;
        foreach (var shard in sheet.Where(a => !a.IsAetheryte && a.Territory.RowId == territoryId && a.AethernetName.RowId != 0 && a.AethernetGroup != 0))
        {
            if (!ui->IsAetheryteUnlocked(shard.RowId)) continue;
            var main = sheet.FirstOrDefault(a => a.IsAetheryte && a.AethernetGroup == shard.AethernetGroup);
            if (main.RowId == 0 || main.Territory.RowId == territoryId) continue;
            unlocked ??= Unlocked();
            if (unlocked.FirstOrDefault(d => d.AetheryteId == main.RowId) is { } dest) found.Add((dest, shard.RowId));
        }
        return found;
    }

    /// <summary>
    /// A town's aethernet in a zone, for the hop choice (<see cref="Logic.Nav.Move.AethernetChoice"/>): its main aetheryte and shards whose
    /// crystal's place is known, attuned or not (a quicker hop over one not attuned is named in the log), and its gates to the fields, which
    /// have no crystal (the sheet's <c>Invisible</c>). Empty outside towns.
    /// </summary>
    public static List<Logic.Nav.Move.AethernetStop> AethernetStops(uint territoryId)
    {
        var ui = UIState.Instance();
        if (ui == null) return new();
        var stops = new List<Logic.Nav.Move.AethernetStop>();
        foreach (var a in Services.Data.GetExcelSheet<Aetheryte>())
        {
            if (a.Territory.RowId != territoryId || a.AethernetGroup == 0 || !(a.IsAetheryte || a.AethernetName.RowId != 0)) continue;
            if (Position(a.RowId) is not { } at) continue;
            stops.Add(new Logic.Nav.Move.AethernetStop(a.RowId, AethernetName(a.RowId), at, a.AethernetGroup, a.IsAetheryte, ui->IsAetheryteUnlocked(a.RowId),
                ArrivalOnly: a.Invisible));
        }
        return stops;
    }

    /// <summary>
    /// How a trip gets into an area right now, by the one reach rule (<see cref="ZoneReach.Way"/>) Travel walks by and every check asks:
    /// already there, a teleport to an unlocked aetheryte or estate in it, an attuned shard (with <paramref name="useAethernet"/>), or a walk
    /// across its zone lines (<see cref="Borders"/>; with <paramref name="borders"/>).
    /// </summary>
    /// <param name="fromHere">A trip starting now: a walk across borders may start where the character stands. Off for a check on a later
    /// trip (the run may be elsewhere by then).</param>
    /// <param name="unlocked">The teleport list, when the caller has it already (see <see cref="Unlocked"/>).</param>
    /// <param name="starts">The border walk's starts, when the caller asks about many areas (<see cref="Borders.Starts"/>, made once).</param>
    /// <param name="shut">Zone lines left out: those that didn't open on this trip.</param>
    public static (ReachWay Way, BorderRoute? Border) WayInto(uint territoryId, Vector3? goal = null, bool useAethernet = true, bool fromHere = false,
        bool borders = true, List<Destination>? unlocked = null, IReadOnlyList<BorderStart>? starts = null,
        IReadOnlyCollection<ZoneBorder>? shut = null)
    {
        unlocked ??= Unlocked();
        var zones = unlocked.Select(d => d.TerritoryId).ToHashSet();
        var list = unlocked;
        return ZoneReach.Way(Borders.Table.Without(shut ?? []), territoryId, goal, (uint)Services.ClientState.TerritoryType, zones, zone => AethernetRoute(zone) != null, useAethernet,
            () => starts ?? Borders.Starts(useAethernet, list, fromHere), borders);
    }

    /// <summary>
    /// Whether nothing leads into a zone, unlocked or not (no aetheryte, no aethernet stop, no zone line), or it is a duty's or an instance's:
    /// no trip ever gets there.
    /// </summary>
    public static bool ClosedToTrips(uint territoryId)
        => territoryId != Travel.Firmament
           && (Services.Data.GetExcelSheet<TerritoryType>().GetRowOrDefault(territoryId) is not { ContentFinderCondition.RowId: 0 }
               || !Services.Data.GetExcelSheet<Aetheryte>().Any(a => a.RowId != 0 && a.Territory.RowId == territoryId) && !Borders.Table.Into(territoryId).Any());

    /// <summary>Gil counted on top of the teleport for an area only the city's aethernet reaches (the hop takes a while).</summary>
    private const long AethernetGil = 30;

    /// <summary>
    /// What getting to an area costs right now, in gil, by the reach rule (<see cref="WayInto"/>): nothing when already there or elsewhere in
    /// the same city (the aethernet is free), else the cheapest public aetheryte in it (an estate's when only an estate leads there), or the
    /// city's aetheryte for an area only its aethernet reaches, or what getting to the area a walk across its zone line starts in costs.
    /// Null when the run can't get there. Used to pick the cheapest of several places.
    /// </summary>
    /// <param name="unlocked">The teleport list, when the caller has it already (see <see cref="Unlocked"/>).</param>
    public static long? TripCost(uint territoryId, List<Destination>? unlocked = null)
    {
        var here = Services.ClientState.TerritoryType;
        unlocked ??= Unlocked();
        var (way, border) = WayInto(territoryId, unlocked: unlocked);
        switch (way)
        {
            case ReachWay.Here: return 0;
            case ReachWay.Teleport:
                var inZone = unlocked.Where(d => d.TerritoryId == territoryId).ToList();
                return (inZone.Any(d => d.Estate == null) ? inZone.Where(d => d.Estate == null) : inZone).Min(d => (long)d.GilCost);
            case ReachWay.Aethernet:
                var route = AethernetRoute(territoryId)!.Value;
                return route.Main.TerritoryId == here ? 0 : route.Main.GilCost + AethernetGil;
            case ReachWay.Border:
                // The walk starts in an area a teleport or the aethernet reaches (a check never starts where the character walked in).
                return border!.Start == here ? 0 : TripCost(border.Start, unlocked);
            default: return null;
        }
    }

    /// <summary>Whether the run can get to an area, by the reach rule (<see cref="WayInto"/>).</summary>
    public static bool CanReach(uint territoryId, bool fromHere = false) => WayInto(territoryId, fromHere: fromHere).Way != ReachWay.None;

    /// <summary>
    /// For an area no trip gets into (<see cref="WayInto"/>): what the character still has to attune to for it, as a sentence without its
    /// full stop; null when that isn't it, or can't be told yet (<see cref="ZoneUnlock"/>).
    /// </summary>
    public static string? MissingUnlock(uint territoryId, bool useAethernet = true)
    {
        var ui = UIState.Instance();
        if (ui == null || Services.Data.GetExcelSheet<TerritoryType>().GetRowOrDefault(territoryId) is not { } zone) return null;
        var unlocked = Unlocked();
        var sheet = Services.Data.GetExcelSheet<Aetheryte>();
        var crystals = new List<ZoneCrystal>();
        foreach (var a in sheet.Where(a => a.RowId != 0 && a.Territory.RowId == territoryId))
        {
            var main = a.IsAetheryte || a.AethernetGroup == 0 ? default : sheet.FirstOrDefault(m => m.IsAetheryte && m.AethernetGroup == a.AethernetGroup);
            crystals.Add(new ZoneCrystal((a.IsAetheryte ? a.PlaceName : a.AethernetName).ValueNullable?.Name.ExtractText() ?? "", a.IsAetheryte,
                ui->IsAetheryteUnlocked(a.RowId), a.Invisible, main.RowId == 0 ? null : main.PlaceName.ValueNullable?.Name.ExtractText(),
                main.RowId != 0 && unlocked.Any(d => d.AetheryteId == main.RowId)));
        }
        return ZoneUnlock.Advice(zone.PlaceName.ValueNullable?.Name.ExtractText() ?? "", zone.PlaceNameZone.ValueNullable?.Name.ExtractText() ?? "",
            crystals, listRead: unlocked.Count > 0, useAethernet);
    }

    /// <summary>What picking a destination in the aethernet window came to.</summary>
    public enum AethernetPick
    {
        /// <summary>The window has no list yet.</summary>
        NotReady,
        Taken,
        /// <summary>The list doesn't have the destination.</summary>
        Missing,
        /// <summary>The destination isn't attuned.</summary>
        Locked,
    }

    /// <summary>Whether the open list actually contains this destination, without selecting or closing anything.</summary>
    public static bool AethernetLists(uint destination, bool byPlace)
    {
        var agent = AgentTelepotTown.Instance();
        return agent != null && AethernetEntry(agent->Data, destination, byPlace).HasValue;
    }

    private static byte? AethernetEntry(AgentTelepotTownData* data, uint destination, bool byPlace)
    {
        if (data == null || destination == 0) return null;
        for (byte i = 0; i < data->AetheryteCount && i < 64; i++)
        {
            var e = data->Entries[i];
            if (byPlace ? e.PlaceNameId == destination || e.PlaceNameId2 == destination : e.AetheryteId == destination) return i;
        }
        return null;
    }

    /// <summary>Picks an aethernet destination in the open aethernet window.</summary>
    public static AethernetPick TakeAethernet(uint shardId)
    {
        var agent = AgentTelepotTown.Instance();
        if (agent == null || agent->Data == null) return AethernetPick.NotReady;
        var data = agent->Data;
        if (data->AetheryteCount == 0) return AethernetPick.NotReady;
        if (AethernetEntry(data, shardId, byPlace: false) is not { } i) return AethernetPick.Missing;
        if (data->Entries[i].IsLocked) return AethernetPick.Locked;
        MoveIntent.Expect(30, "aethernet to " + AethernetName(shardId));
        agent->TeleportToAetheryte(i);
        DebugLog.Write("travel", $"aethernet to {AethernetName(shardId)} (shard {shardId}) in zone {Services.ClientState.TerritoryType}");
        return AethernetPick.Taken;
    }

    /// <summary>
    /// Picks an aethernet destination by its place name (the Firmament's: its destinations aren't aetheryte rows, but
    /// the list's entries carry their place name).
    /// </summary>
    public static AethernetPick TakeAethernetPlace(uint placeNameId)
    {
        var agent = AgentTelepotTown.Instance();
        if (agent == null || agent->Data == null) return AethernetPick.NotReady;
        var data = agent->Data;
        if (data->AetheryteCount == 0) return AethernetPick.NotReady;
        if (AethernetEntry(data, placeNameId, byPlace: true) is not { } i) return AethernetPick.Missing;
        var e = data->Entries[i];
        if (e.IsLocked || e.IsUnusable) return AethernetPick.Locked;
        var name = Services.Data.GetExcelSheet<PlaceName>().GetRowOrDefault(placeNameId)?.Name.ExtractText() ?? placeNameId.ToString();
        MoveIntent.Expect(30, "aethernet to " + name);
        agent->TeleportToAetheryte(i);
        DebugLog.Write("travel", $"aethernet to {name} (place {placeNameId}) in zone {Services.ClientState.TerritoryType}");
        return AethernetPick.Taken;
    }

    /// <summary>An aetheryte row is a city's main aetheryte (not an aethernet shard).</summary>
    public static bool IsMainAetheryte(uint aetheryteId)
        => Services.Data.GetExcelSheet<Aetheryte>().GetRowOrDefault(aetheryteId) is { IsAetheryte: true };

    /// <summary>What the aethernet calls a stop ("Gladiators' Guild").</summary>
    public static string AethernetName(uint aetheryteId)
        => Services.Data.GetExcelSheet<Aetheryte>().GetRowOrDefault(aetheryteId)?.AethernetName.ValueNullable?.Name.ExtractText() is { Length: > 0 } name ? name : "that stop";

    private static string? aethernetMenuText;

    /// <summary>
    /// The aetheryte menu's entry for the city's aethernet, in the client's language, from the game's own text
    /// ("Aethernet", "Ätherytennetz", "Réseau de transport urbain éthéré", "都市転送網"). Empty when it can't be read.
    /// </summary>
    public static string AethernetMenuText
    {
        get
        {
            if (aethernetMenuText != null) return aethernetMenuText;
            try
            {
                var sheet = Services.Data.Excel.GetSheet<Lumina.Excel.RawRow>(Dalamud.Utility.ClientLanguageExtensions.ToLumina(Services.Data.Language), "transport/Aetheryte");
                aethernetMenuText = sheet.GetRowOrDefault(1)?.ReadStringColumn(1).ExtractText().Trim().TrimEnd('.') ?? "";
            }
            catch (Exception e)
            {
                Services.Log.Debug("The aetheryte menu's text couldn't be read: {Message}", e.Message);
                aethernetMenuText = "";
            }
            return aethernetMenuText;
        }
    }

    private static readonly Dictionary<uint, Vector3?> positions = new();

    /// <summary>
    /// World position of an aetheryte crystal or aethernet shard: from its Level row when it has one,
    /// otherwise from the zone map's marker for it (height unknown, 0), or the shipped links for one drawn on another
    /// floor's map. Cached.
    /// </summary>
    public static Vector3? Position(uint aetheryteId)
    {
        if (positions.TryGetValue(aetheryteId, out var known)) return known;
        var row = Services.Data.GetExcelSheet<Aetheryte>().GetRowOrDefault(aetheryteId);
        Vector3? result = null;
        if (row is { } a)
        {
            if (a.Level.Count > 0 && a.Level[0].ValueNullable is { } level) result = new Vector3(level.X, level.Y, level.Z);
            else result = FromMapMarker(a) ?? Navigator.CrystalPlace(aetheryteId);
        }
        positions[aetheryteId] = result;
        return result;
    }

    /// <summary>Map markers: type 3 is an aetheryte (keyed by its id), type 4 an aethernet shard (keyed by its name).</summary>
    private static Vector3? FromMapMarker(Aetheryte a)
    {
        if (a.Territory.ValueNullable?.Map.ValueNullable is not { } map) return null;
        var markers = Services.Data.GetSubrowExcelSheet<MapMarker>();
        if (!markers.HasRow(map.MapMarkerRange)) return null;
        foreach (var m in markers.GetRow(map.MapMarkerRange))
        {
            var match = (m.DataType == 3 && m.DataKey.RowId == a.RowId) || (m.DataType == 4 && a.AethernetName.RowId != 0 && m.DataKey.RowId == a.AethernetName.RowId);
            if (!match) continue;
            var c = map.SizeFactor / 100f;
            return new Vector3((m.X - 1024f) / c - map.OffsetX, 0, (m.Y - 1024f) / c - map.OffsetY);
        }
        return null;
    }

    /// <summary>Why a teleport can't start right now, or null when it can.</summary>
    public static string? Blocked()
    {
        var c = Services.Condition;
        if (!Services.ClientState.IsLoggedIn || Services.Objects.LocalPlayer == null) return L("not logged in");
        if (Services.Objects.LocalPlayer.IsDead) return L("you are knocked out");
        if (c[ConditionFlag.BetweenAreas] || c[ConditionFlag.BetweenAreas51]) return L("already changing areas");
        if (c[ConditionFlag.InCombat]) return L("you are in combat");
        if (c[ConditionFlag.Casting]) return L("you are casting");
        if (GameState.InDuty) return L("you are in a duty");
        if (c[ConditionFlag.Crafting] || c[ConditionFlag.Gathering] || c[ConditionFlag.Fishing]) return L("you are crafting or gathering");
        if (GameState.Occupied) return L("you are busy with something else");
        if (c[ConditionFlag.Jumping]) return L("you are jumping");
        // The game takes the teleport but never casts it while seated: the trip would wait for an arrival that never comes.
        if (Seat.Current() != null) return L("you are sitting");
        return null;
    }

    /// <summary>
    /// For the player's one-off command, with no automatic arrival retry; its ticket question is followed by <see cref="WatchTicket"/>. The
    /// teleport stays the player's when a trip that took it over is stopped.
    /// </summary>
    public static string? Teleport(Destination d)
    {
        var why = Teleport(d, out oneOffTicket);
        if (why == null) toCancel.Keep();
        return why;
    }

    private static TeleportTicket? oneOffTicket;

    /// <summary>Every frame: the ticket question of a one-off teleport, answered as a trip's is, until the character leaves or the question's time is up.</summary>
    public static void WatchTicket()
    {
        if (oneOffTicket == null) return;
        if (GameState.AreaLoads.Loading || WaitForTicket(oneOffTicket) is { Failed: true } || oneOffTicket.Finished) oneOffTicket = null;
    }

    /// <summary>Null means the game accepted the request. The cast may still need a decision from the player.</summary>
    public static string? Teleport(Destination d, out TeleportTicket? ticket)
    {
        ticket = null;
        // Asked to stand up first: the trip tries again once the character stands.
        if (Seat.StandFirst("a teleport")) { NoteRefusal(d, "you are sitting"); return L("you are sitting"); }
        if (heldTicket is { Finished: false } held && toCancel.TakeOver((d.AetheryteId, d.SubIndex)))
        {
            ticket = held;
            held.TakenOver(Environment.TickCount64);
            MoveIntent.Expect(40, "teleport to " + (d.Estate ?? d.Name));
            DebugLog.Write("travel", $"teleport to {d.Estate ?? d.Name} (aetheryte {d.AetheryteId}): the game still asks its ticket question for this one; going on with it");
            return null;
        }
        if (Blocked() is { } why) { NoteRefusal(d, why); return why; }
        var telepo = Telepo.Instance();
        if (telepo == null) { NoteRefusal(d, "the teleport menu isn't available"); return L("the teleport menu isn't available"); }
        if (telepo->ActiveTeleportRequest)
        {
            NoteRefusal(d, "a teleport request is already pending");
            return L("a teleport request is already pending");
        }
        if (Interact.IsOpen("SelectYesno"))
        {
            NoteRefusal(d, "a question is already open");
            return L("a question is already open");
        }
        var before = telepo->UseTicketInvoker.AddonId;
        MoveIntent.Expect(40, "teleport to " + (d.Estate ?? d.Name));
        AnswerWatch.Teleporting();
        if (telepo->Teleport(d.AetheryteId, d.SubIndex))
        {
            toCancel.Asked(AsksForTicket(telepo), (d.AetheryteId, d.SubIndex));
            heldTicket = ticket = TeleportTicket.For(Environment.TickCount64, AsksForTicket(telepo), before, telepo->UseTicketInvoker.AddonId);
            DebugLog.Write("travel", $"teleport to {d.Estate ?? d.Name} (aetheryte {d.AetheryteId}, zone {d.TerritoryId}, {d.GilCost} gil) from zone {Services.ClientState.TerritoryType}{(ticket != null ? "; the game asks about a ticket" : "")}");
            return null;
        }
        NoteRefusal(d, "the game refused the teleport");
        return L("the game refused the teleport");
    }

    private static readonly CastToCancel toCancel = new();
    /// <summary>The ticket watch of the last teleport the game took, for a trip that takes it over; null when it asked nothing or the teleport is given up for good.</summary>
    private static TeleportTicket? heldTicket;

    /// <summary>The game holds back the very teleport to <paramref name="d"/> with its ticket question: a trip that asks for it goes on with that one.</summary>
    public static bool HoldsBack(Destination d) => heldTicket is { Finished: false } && toCancel.Holds((d.AetheryteId, d.SubIndex));

    /// <summary>
    /// The teleport the game holds back belongs to a trip that was stopped: it is cancelled once its question is answered. Not one the player
    /// asked for themself, which goes through.
    /// </summary>
    public static bool HeldIsUnwanted => heldTicket is { Finished: false } && toCancel.Unwanted;

    /// <summary>
    /// A trip that wants another teleport has to have this question answered first (<see cref="HeldTeleport"/>): its watch, with its limits started
    /// afresh. The teleport itself stays unwanted.
    /// </summary>
    public static TeleportTicket? WatchHeld()
    {
        heldTicket?.TakenOver(Environment.TickCount64);
        return heldTicket;
    }

    /// <summary>The game would refuse a teleport to <paramref name="d"/>: it still asks its ticket question for another one, or for one given up for good.</summary>
    public static bool Refuses(Destination d) => Asking && !HoldsBack(d);

    /// <summary>The action Teleport casts, to an aetheryte and to an estate (Action sheet).</summary>
    private const uint TeleportAction = 5;

    /// <summary>
    /// Stops the teleport of a trip that is being stopped, as the game's own cancel does: the cast under way, or, when the game took the
    /// teleport and doesn't cast it yet, the cast as soon as it comes up (<see cref="WatchCast"/>).
    /// </summary>
    public static void CancelCast()
    {
        if (toCancel.Held) CancelHeld();
        else if (!CastingTeleport) toCancel.Stop(DateTime.UtcNow);
        else if (toCancel.Ours) StopCasting(); // the trip's own can have been broken off, and the player be on their way elsewhere
    }

    /// <summary>
    /// The trip is stopped, fails or goes on without its teleport while the game's ticket question holds that one back: the window stays the
    /// player's, and the cast that follows the answer is cancelled, unless a trip has taken the teleport over by then
    /// (<see cref="HoldsBack"/>) or it is the player's own (<see cref="Teleport(Destination)"/>). Nothing says neither to the game (its
    /// program, 2026.11.25 client): a No and a closed window both pay gil and teleport, and a window taken away without an answer leaves
    /// the request open, so that no teleport is taken any more.
    /// </summary>
    /// <param name="forGood">No later trip takes it over: its question had its time.</param>
    public static void CancelHeld(bool forGood = false)
    {
        if (forGood) heldTicket = null;
        if (!toCancel.Held || !toCancel.Stop(DateTime.UtcNow)) return;
        Services.Chat.Print("[Provenance] " + (forGood
            ? L("The game still asks how to pay for a teleport. Choose either answer: Provenance then cancels the teleport.")
            : L("The game still asks how to pay for a teleport. Choose either answer: Provenance then cancels the teleport, unless a trip still needs it.")));
        DebugLog.Write("travel", $"the ticket question is still open for a teleport no longer needed: it is cancelled once the player has answered{(forGood ? "" : ", unless a trip takes it over")}");
    }

    /// <summary>The plugin unloads: nobody is left to cancel a cast.</summary>
    public static void Forget() => toCancel.Forget();

    /// <summary>Any other cast (a mount, a potion) isn't a trip's to stop.</summary>
    private static bool CastingTeleport => Services.Objects.LocalPlayer is { IsCasting: true } me
        && me.CastActionType == (byte)ActionType.Action && me.CastActionId == TeleportAction;

    /// <summary>Every frame, after the activities: the cast of a teleport whose trip was stopped before it came up (<see cref="CastToCancel"/>).</summary>
    public static void WatchCast()
    {
        if (!toCancel.Tick(DateTime.UtcNow, Asking, CastingTeleport, GameState.AreaLoads.Loading)) return;
        StopCasting();
        DebugLog.Write("travel", "a teleport no longer needed (its trip was stopped, or went on without it) began its cast; cancelled");
    }

    private static void StopCasting()
    {
        var ui = UIState.Instance();
        if (ui != null) ui->Hotbar.CancelCast();
    }

    // Addon 102686 asks to spend a ticket. Addon 3217 is the ordinary destination and fee confirmation.
    internal const uint TicketRow = 102686;
    private static readonly Lazy<IReadOnlyList<QuestionShape>> ticketTexts = new(() => Questions.Addon(TicketRow));
    private const uint AetheryteTicket = 7569;
    private static readonly Lazy<string?> ticketName = new(() => Services.Data.GetExcelSheet<Item>().GetRowOrDefault(AetheryteTicket)?.Name.ExtractText());

    /// <summary>The player's choice for the ticket question (Navigation settings); null or Ask leaves it to the player.</summary>
    public static Func<TicketUse>? TicketChoice { get; set; }

    /// <summary>How a teleport asked for now would be paid: the tickets in the bags, the game's Teleport Settings and the player's choice above.</summary>
    public static TeleportPayment Payment => new(GameState.BagCount(AetheryteTicket), GameSetting(UiConfigOption.TelepoTicketUseType),
        GameSetting(UiConfigOption.TelepoTicketGilSetting) ?? uint.MaxValue, TicketChoice?.Invoke() ?? TicketUse.Ask);

    private static uint? GameSetting(UiConfigOption option)
    {
        try { return Services.GameConfig.TryGet(option, out uint value) ? value : null; }
        catch (AggregateException) { return null; } // Dalamud's reader of these settings failed to start.
    }

    /// <summary>
    /// The game holds a teleport back to ask whether an Aetheryte Ticket pays for it: its ticket invoker's own flag, the byte five after
    /// ClientStructs' <c>AddonId</c> (found in the game's Telepo.Teleport, 2026.11.25 client; read next to <c>AddonId</c> so it moves with the
    /// struct). Set by the teleport, before the window and its <c>AddonId</c> are there, and cleared by the answer; until then the game takes no
    /// other teleport. <c>ActiveTeleportRequest</c> is something else: a teleport another player offers.
    /// </summary>
    private static bool AsksForTicket(Telepo* telepo) => ((byte*)&telepo->UseTicketInvoker.AddonId)[5] == 1;

    /// <summary>The game holds a teleport back with its ticket question now, whoever asked for it: it takes no other one.</summary>
    public static bool Asking
    {
        get
        {
            var telepo = Telepo.Addresses.Instance.Value == 0 ? null : Telepo.Instance();
            return telepo != null && AsksForTicket(telepo);
        }
    }

    /// <summary>For <c>/prov selfcheck</c>: whether that flag agrees with the ticket window's id; null while the game asks nothing.</summary>
    public static bool? TicketFlagCheck()
    {
        var telepo = Telepo.Addresses.Instance.Value == 0 ? null : Telepo.Instance();
        if (telepo == null || telepo->UseTicketInvoker.AddonId == 0 && !AsksForTicket(telepo)) return null;
        return telepo->UseTicketInvoker.AddonId != 0 && AsksForTicket(telepo);
    }

    // Let the teleport observe its own window while it loads. WaitForTicket checks the fresh
    // invoker, the game text and the player's choice before sending any reply.
    internal static bool TicketWindowOpen(TeleportTicket ticket)
    {
        var telepo = Telepo.Instance();
        var invoker = telepo == null ? 0u : telepo->UseTicketInvoker.AddonId;
        return ticket.OwnsTravelWindow(Environment.TickCount64, invoker, Interact.VisibleWindow("SelectYesno"));
    }

    /// <summary>
    /// Watches the ticket question for our own teleport. With "Use a ticket" or "Pay gil" chosen, the question is answered
    /// once, only when its text fits the game's own ticket question; otherwise both payment choices belong to the player.
    /// </summary>
    public static (string Status, bool Failed)? WaitForTicket(TeleportTicket? ticket, bool? congested = null)
    {
        if (ticket == null || ticket.Finished) return null;
        var telepo = Telepo.Instance();
        var asking = telepo != null && AsksForTicket(telepo);
        var invoker = telepo == null ? 0u : telepo->UseTicketInvoker.AddonId;
        var dialog = invoker == 0 ? 0u : Interact.VisibleWindow("SelectYesno");
        var busy = Scene.Busy;
        var prompt = !busy && !ticket.Asked && invoker != 0 && invoker == dialog ? Questions.Prompt(invoker) : null;
        // The ticket asks for an answer once: not before the game lets go of the Yes that is to be pressed.
        var held = prompt != null && TicketChoice?.Invoke() == TicketUse.UseTicket && Questions.YesHeld();
        var step = ticket.Observe(Environment.TickCount64, asking, Services.Condition[ConditionFlag.Casting],
            busy, invoker, dialog, prompt, prompt == null ? [] : ticketTexts.Value, congested, held);
        switch (step)
        {
            case TicketStep.Ask when TicketChoice?.Invoke() is TicketUse.UseTicket or TicketUse.PayGil:
                var use = TicketChoice!.Invoke() == TicketUse.UseTicket;
                if (Questions.Answer(ticketTexts.Value, yes: use) == QuestionAnswer.Answered)
                {
                    ticket.AnsweredForThePlayer();
                    DebugLog.Write("travel", use ? "ticket question answered: use a ticket" : "ticket question answered: pay gil");
                    return (use ? L("Using an Aetheryte Ticket for the teleport") : L("Paying gil for the teleport"), false);
                }
                goto case TicketStep.Choosing;
            case TicketStep.Ask:
            case TicketStep.Choosing:
                var choice = string.IsNullOrWhiteSpace(ticketName.Value)
                    ? L("Choose how to pay for the teleport in the game's window.")
                    : L($"Choose whether to use your {ticketName.Value} in the game's window.");
                if (step == TicketStep.Ask) Echo.Print(choice);
                return (choice, false);
            case TicketStep.Held:
            case TicketStep.Travelling:
                return (L("Waiting for the teleport to finish"), false);
            case TicketStep.Timeout:
                return (L("The ticket decision or the teleport took too long. Check the game window before trying again."), true);
            case TicketStep.Interrupted:
                return (L("The teleport was interrupted. Check the game window before trying again."), true);
            case TicketStep.Stale:
                return (L("The game still has a pending teleport request. Check the game window before trying again."), true);
            default:
                return null;
        }
    }

    private static (uint Aetheryte, string Why) lastRefusal;
    private static DateTime lastRefusalAt;

    /// <summary>A teleport that can't happen yet goes into the debug log once, not on every retry.</summary>
    private static void NoteRefusal(Destination d, string why)
    {
        if (lastRefusal == (d.AetheryteId, why) && DateTime.UtcNow - lastRefusalAt < TimeSpan.FromSeconds(15)) return;
        lastRefusal = (d.AetheryteId, why);
        lastRefusalAt = DateTime.UtcNow;
        DebugLog.Write("travel", $"teleport to {d.Estate ?? d.Name} not possible yet: {why}");
    }
}
