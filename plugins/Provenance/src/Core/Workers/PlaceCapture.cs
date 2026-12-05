using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.SavedPlaces;
using static Provenance.Core.Logic.Text.Loc;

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
        if (me == null || Services.Condition[ConditionFlag.BetweenAreas]) return (null, L("Stand where the place should be first."));
        var territory = Services.ClientState.TerritoryType;
        var place = new SavedPlace
        {
            Name = name.Trim(), Territory = territory, HasPoint = true, X = me.Position.X, Y = me.Position.Y, Z = me.Position.Z,
            Radius = Math.Clamp(radius, 1f, 10f),
        };

        var hm = HousingManager.Instance();
        if (hm != null && hm->IsInside())
        {
            if (hm->IsInWorkshop()) return (null, L("That's the workshop. Stand in the house itself."));
            var id = hm->GetCurrentIndoorHouseId();
            if (id.IsApartment && id.RoomNumber == 0) return (null, L("Stand inside your apartment to save a spot in it."));
            if (!id.IsApartment && id.RoomNumber > 0)
                return (null, L("A run can't open private chambers yet. Stand in the house's main rooms."));
            var homes = Teleporter.Homes();
            var home = MatchHome(homes, id);
            if (home?.Address is not { } address)
            {
                Services.Log.Information("Places: no teleport entry matches the house here (ward {Ward}, plot {Plot}, room {Room}, apartment {Apartment}, district {District}). Estates in the teleport list: {Homes}",
                    id.WardIndex, id.PlotIndex, id.RoomNumber, id.IsApartment, id.TerritoryTypeId,
                    string.Join("; ", homes.Select(d => $"[{d.Kind}, ward {d.Ward}, plot {d.Plot}, district {d.TerritoryId}]")));
                return (null, L("This house isn't in your teleport list, so a run couldn't come back to it. Use your own house, your free company's, a shared house or your apartment. (What was compared is in /xllog.)"));
            }
            place.Kind = id.IsApartment ? PlaceKind.Apartment : PlaceKind.House;
            place.World = id.WorldId != 0 ? id.WorldId : me.CurrentWorld.RowId;
            Fill(place, home, address);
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
            var home = Teleporter.Homes().FirstOrDefault(d => !IsChambers(d) && d.Address is { } a && a.District == territory &&
                a.Ward == ward && (a.World == 0 || a.World == me.CurrentWorld.RowId));
            if (home?.Address is not { } address)
                return (null, L($"Out in {zone}, a run can only come back to a ward with a house or apartment of yours in the teleport list. Stand inside one, or in its ward."));
            place.Kind = PlaceKind.Spot;
            Fill(place, home, address);
            place.World = me.CurrentWorld.RowId;
            place.Zone = $"{zone}, ward {ward + 1}";
            return (place, null);
        }

        if (row?.TerritoryIntendedUse.RowId == SafeZones.InnRoom)
        {
            var inn = catalog?.Inns.FirstOrDefault(i => i.RoomTerritory == territory);
            if (inn == null) return (null, L("Provenance doesn't know the innkeeper for this inn room, so a run couldn't come back to it."));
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
            return (null, L("A run can't travel back here by itself (a duty, an instance, or somewhere without an aetheryte)."));
        return (place, null);
    }

    /// <summary>An inn room picked from the list: getting into the room is enough.</summary>
    public static SavedPlace FromInn(GameCatalog.Inn inn)
        => new() { Kind = PlaceKind.InnRoom, InnNpc = inn.NpcId, Territory = inn.RoomTerritory, Zone = "Inn room in " + inn.City };

    /// <summary>A house or apartment picked from the teleport list (as <see cref="PlaceWatch"/> last read it): getting inside is enough.</summary>
    public static SavedPlace FromHome(Teleporter.Destination d, uint world)
    {
        if (d.Address is not { } address || IsChambers(d)) throw new ArgumentException("The teleport has no usable estate address.", nameof(d));
        var place = new SavedPlace
        {
            Kind = address.Apartment ? PlaceKind.Apartment : PlaceKind.House, Zone = d.Estate ?? d.Name, World = world,
        };
        Fill(place, d, address);
        return place;
    }

    /// <summary>Private chambers in the teleport list: a run can't open them yet (they're inside the free company house).</summary>
    public static bool IsChambers(Teleporter.Destination d) => d.Kind == EstateType.PersonalChambers;

    /// <summary>The teleport still leads to the saved property or the saved spot's ward.</summary>
    public static bool Matches(SavedPlace p, Teleporter.Destination d)
        => !IsChambers(d) && d.Address is { } a && p.IsEstate(d.AetheryteId, d.SubIndex, a);

    public static string MissingEstate(SavedPlace p) => p.InHousingWard
        ? L("The estate teleport saved for this ward is no longer available.")
        : L("This saved address doesn't match a current estate teleport. If the home is still listed under Add a place, select it again.");

    /// <summary>The native teleport only takes a slot. Two rows sharing it cannot be selected separately.</summary>
    public static Teleporter.Destination? EstateOf(SavedPlace p, IEnumerable<Teleporter.Destination> homes)
    {
        var slot = homes.Where(d => d.AetheryteId == p.Aetheryte && d.SubIndex == p.SubIndex).Take(2).ToList();
        return slot.Count == 1 && Matches(p, slot[0]) ? slot[0] : null;
    }

    /// <summary>The slot, district, ward, plot, room and world of an estate in the teleport list, from the game's house id where it has one.</summary>
    private static void Fill(SavedPlace p, Teleporter.Destination d, EstateAddress address)
    {
        p.Aetheryte = d.AetheryteId;
        p.SubIndex = d.SubIndex;
        p.District = d.TerritoryId;
        p.Ward = address.Ward;
        if (p.Kind == PlaceKind.Spot) return;
        p.Plot = address.Plot;
        p.Room = address.Room;
        p.ApartmentDivision = address.ApartmentDivision;
        if (address.World != 0) p.World = address.World;
    }

    /// <summary>The teleport list's entry for the property you're standing in. Its position in the list can change.</summary>
    private static Teleporter.Destination? MatchHome(List<Teleporter.Destination> homes, HouseId here)
    {
        var matches = homes.Where(d => InsideHome(d, here)).Take(2).ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    /// <summary>Inside the house itself or the exact apartment room, including its building division.</summary>
    public static bool InsideHome(Teleporter.Destination ticket, HouseId here)
    {
        var world = Services.Objects.LocalPlayer?.CurrentWorld.RowId ?? 0;
        if (world == 0 || IsChambers(ticket) || ticket.Address is not { } target || Teleporter.AddressOf(here) is not { } current) return false;
        if ((target.World != 0 && target.World != world) || (current.World != 0 && current.World != world)) return false;
        return target.SameBuilding(current) && (target.Apartment ? target.Room != null && target.Room == current.Room : current.Room == null);
    }
}
