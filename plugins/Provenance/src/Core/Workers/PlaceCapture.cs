using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.SavedPlaces;

namespace Provenance.Core.Workers;

/// <summary>
/// Making places: saving where the character stands, an inn room or estate picked from a list, and telling which
/// teleport entry is a place's estate. Framework thread.
/// </summary>
internal static unsafe class PlaceCapture
{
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
            place.Plot = id.IsApartment ? null : id.PlotIndex;
            place.Room = id.IsApartment ? id.RoomNumber : null;
            place.World = id.WorldId;
            place.Aetheryte = home.AetheryteId;
            place.SubIndex = home.SubIndex;
            place.Zone = home.Estate ?? home.Name;
            return (place, null);
        }

        var row = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(territory);
        var zone = PlaceWords.ZoneName(territory);

        // Out in a housing district: no aetheryte of its own, and each ward is a world apart. A run gets back through
        // the teleport to a house or apartment of yours in this ward.
        if (hm != null && hm->IsOutside())
        {
            var ward = hm->GetCurrentWard();
            var home = Teleporter.Homes().FirstOrDefault(d => d.TerritoryId == territory && WardOf(d) == ward);
            if (home == null)
                return (null, $"Out in {zone}, a run can only come back to a ward with a house or apartment of yours in the teleport list. Stand inside one, or in its ward.");
            place.Kind = PlaceKind.Spot;
            Fill(place, home);
            place.World = me.CurrentWorld.RowId;
            place.Zone = $"{zone}, ward {ward + 1}";
            return (place, null);
        }

        if (row?.TerritoryIntendedUse.RowId == SafeZones.InnRoom)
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
        if (row?.TerritoryIntendedUse.RowId == SafeZones.CosmicPlanet) return (place, null);
        // Reachable from anywhere, not just from here: an aetheryte of the zone, or the aethernet.
        if (!Teleporter.Unlocked().Any(d => d.TerritoryId == territory && d.Estate == null) && Teleporter.AethernetRoute(territory) == null)
            return (null, "A run can't travel back here by itself (a duty, an instance, or somewhere without an aetheryte).");
        return (place, null);
    }

    /// <summary>An inn room picked from the list: getting into the room is enough.</summary>
    public static SavedPlace FromInn(GameCatalog.Inn inn)
        => new() { Kind = PlaceKind.InnRoom, InnNpc = inn.NpcId, Territory = inn.RoomTerritory, Zone = "Inn room in " + inn.City };

    /// <summary>A house or apartment picked from the teleport list (as <see cref="PlaceWatch"/> last read it): getting inside is enough.</summary>
    public static SavedPlace FromHome(Teleporter.Destination d, uint world)
    {
        var place = new SavedPlace
        {
            Kind = d.Apartment ? PlaceKind.Apartment : PlaceKind.House, Zone = d.Estate ?? d.Name, World = world,
        };
        Fill(place, d);
        return place;
    }

    /// <summary>Private chambers in the teleport list: a run can't open them yet (they're inside the free company house).</summary>
    public static bool IsChambers(Teleporter.Destination d) => d.Kind == EstateType.PersonalChambers;

    /// <summary>The teleport entry is the place's estate: the same slot, district, ward and plot (<see cref="SavedPlace.IsEstate"/>).</summary>
    public static bool Matches(SavedPlace p, Teleporter.Destination d)
        => p.IsEstate(d.AetheryteId, d.SubIndex, d.TerritoryId, WardOf(d), p.Kind == PlaceKind.House ? PlotOf(d) : p.Plot);

    /// <summary>The place's estate in a teleport list, or null when none matches (another character's, or moved).</summary>
    public static Teleporter.Destination? EstateOf(SavedPlace p, IEnumerable<Teleporter.Destination> homes) => homes.FirstOrDefault(d => Matches(p, d));

    /// <summary>The slot, district, ward, plot, room and world of an estate in the teleport list, from the game's house id where it has one.</summary>
    private static void Fill(SavedPlace p, Teleporter.Destination d)
    {
        p.Aetheryte = d.AetheryteId;
        p.SubIndex = d.SubIndex;
        p.District = d.TerritoryId;
        p.Ward = WardOf(d);
        if (p.Kind == PlaceKind.Spot) return;
        p.Plot = p.Kind == PlaceKind.House ? PlotOf(d) : null;
        if (HouseIdOf(d) is { } id)
        {
            if (id.IsApartment && id.RoomNumber > 0) p.Room = id.RoomNumber;
            if (id.WorldId != 0) p.World = id.WorldId;
        }
    }

    private static HouseId? HouseIdOf(Teleporter.Destination d) => d.House != 0 && d.House != ulong.MaxValue ? (HouseId)d.House : null;

    /// <summary>The ward of a house or apartment in the teleport list (0-based): from the game's house id, else the list's own ward.</summary>
    public static int WardOf(Teleporter.Destination d) => HouseIdOf(d) is { } id ? id.WardIndex : d.Ward;

    /// <summary>The plot of a house in the teleport list (0-based): from the game's house id, else the list's own plot.</summary>
    private static int PlotOf(Teleporter.Destination d) => HouseIdOf(d) is { IsApartment: false } id ? id.PlotIndex : d.Plot;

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
}
