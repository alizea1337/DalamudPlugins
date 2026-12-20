using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Nav.Ground;

namespace Provenance.Core.Logic.SavedPlaces;

/// <summary>What kind of place it is, which decides how a run gets there. Same numbers as the old crafting spot's kinds.</summary>
public enum PlaceKind
{
    /// <summary>A spot out in the world (or out in a housing ward), saved where the character stood.</summary>
    Spot,
    /// <summary>An inn room, through its innkeeper.</summary>
    InnRoom,
    /// <summary>A house (your own, your free company's, a shared one), through its door.</summary>
    House,
    /// <summary>An apartment, through its building's entrance.</summary>
    Apartment,
}

/// <summary>
/// A place on the Places page: an inn room, a house or apartment from the teleport list, or a spot saved where the
/// character stood, with what it's for (crafting, the end of a run). Houses and apartments are found again through the
/// teleport list.
/// </summary>
[Serializable]
public sealed class SavedPlace
{
    /// <summary>Its own number in the list.</summary>
    public int Id { get; set; }
    public PlaceKind Kind { get; set; }
    /// <summary>The name the player gave it; empty: it goes by its kind.</summary>
    public string Name { get; set; } = "";
    /// <summary>Where it is: "Mist, ward 5, plot 12 (free company house)", "Inn room in Limsa Lominsa", "Sinus Ardorum".</summary>
    public string Zone { get; set; } = "";
    /// <summary>The zone the spot is in (an inn room's, a house's inside); 0 while that isn't known (picked from a list).</summary>
    public uint Territory { get; set; }
    /// <summary>A point to walk to once there; false: getting into the room or house is enough.</summary>
    public bool HasPoint { get; set; }
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    /// <summary>How far from the point the run may stop, in yalms, so it doesn't stand on the same spot every time.</summary>
    public float Radius { get; set; } = DefaultRadius;
    /// <summary>House or apartment (or a spot out in a housing ward): the district outside, the ward and plot (0-based; null for none or not known), the apartment's room (null: not known), the world.</summary>
    public uint District { get; set; }
    public int? Ward { get; set; }
    public int? Plot { get; set; }
    public int? Room { get; set; }
    /// <summary>The apartment's building: 0 in the main division, 1 in the subdivision, null for older places.</summary>
    public int? ApartmentDivision { get; set; }
    public uint World { get; set; }
    /// <summary>House or apartment (or a spot out in a housing ward): its entry in the teleport list.</summary>
    public uint Aetheryte { get; set; }
    public byte SubIndex { get; set; }
    /// <summary>Inn room: its innkeeper (ENpcBase row).</summary>
    public uint InnNpc { get; set; }
    /// <summary>The run crafts here. Both ticks are per character (<c>Configuration.PerCharacter</c>); saved here as the last one's.</summary>
    public bool CraftHere { get; set; }
    /// <summary>The run goes here when it ends ("After the order": a saved place).</summary>
    public bool AfterRun { get; set; }

    public const float DefaultRadius = 3f;

    internal bool OnSavedFloor(float height) => !HasPoint || MathF.Abs(Y - height) <= GroundSettings.Game.PlacedClimb;

    /// <summary>A house or an apartment.</summary>
    public bool IsHome => Kind is PlaceKind.House or PlaceKind.Apartment;

    /// <summary>
    /// Inside it is as good as at its point: a house, an apartment or an inn room is safe to craft in anywhere, so when the walk
    /// inside to the saved point fails, the run stays where it stands instead of leaving the place out. A spot out in the world
    /// (or out in a housing ward) needs the spot itself.
    /// </summary>
    public bool InsideIsEnough => Kind is PlaceKind.House or PlaceKind.Apartment or PlaceKind.InnRoom;

    /// <summary>
    /// The walk inside to the saved point failed: whether the trip ends where the character stands instead (<see cref="InsideIsEnough"/>).
    /// Only inside the right place, never when the player stopped the walk themselves, and only for a trip that may settle for inside
    /// (<paramref name="insideAllowed"/>: the Places page's "Go" checks that the spot itself is reached).
    /// </summary>
    public bool StaysInsideAfterFailedWalk(bool inside, bool stoppedByPlayer, bool insideAllowed)
        => insideAllowed && InsideIsEnough && inside && !stoppedByPlayer;

    /// <summary>Out in a housing ward (saved there, reached through an estate's teleport), not inside a house.</summary>
    public bool InHousingWard => Kind == PlaceKind.Spot && Aetheryte != 0;

    /// <summary>The same inn room (its innkeeper) or the same estate (teleport entry, district, ward and plot).</summary>
    public bool SameVenue(SavedPlace other)
    {
        if (Kind != other.Kind) return false;
        return Kind switch
        {
            PlaceKind.InnRoom => (InnNpc != 0 && InnNpc == other.InnNpc) || (Territory != 0 && Territory == other.Territory),
            PlaceKind.House or PlaceKind.Apartment => Aetheryte != 0 && other.IsEstate(Aetheryte, SubIndex, District, Ward, Plot)
                && (World == 0 || other.World == 0 || World == other.World)
                && (Kind != PlaceKind.Apartment || ((Room == null || other.Room == null || Room == other.Room)
                    && (ApartmentDivision == null || other.ApartmentDivision == null || ApartmentDivision == other.ApartmentDivision))),
            _ => false,
        };
    }

    /// <summary>
    /// This place's estate is the teleport list's entry with these: its slot (aetheryte and sub index) and where it is
    /// (district, ward, plot for a house). The slot alone isn't enough: another character's estate, or a free company
    /// that moved, sits in the same slot somewhere else.
    /// </summary>
    public bool IsEstate(uint aetheryte, byte subIndex, uint district, int? ward, int? plot)
        => aetheryte == Aetheryte && subIndex == SubIndex && district == District && ward == Ward
           && (Kind != PlaceKind.House || plot == Plot);

    /// <summary>Whether this teleport still leads to the saved property, or to the ward of an outdoor spot.</summary>
    public bool IsEstate(uint aetheryte, byte subIndex, EstateAddress address)
    {
        if (!IsEstate(aetheryte, subIndex, address.District, address.Ward, address.Plot)) return false;
        if (World != 0 && address.World != 0 && World != address.World) return false;
        if (InHousingWard) return true;
        if (!IsHome || address.Apartment != (Kind == PlaceKind.Apartment)) return false;
        return !address.Apartment || ((Room == null || Room == address.Room)
            && (ApartmentDivision == null || ApartmentDivision == address.ApartmentDivision));
    }
}

/// <summary>The list of places: adding to it, and its ticks (kept per character, by id).</summary>
public static class PlaceList
{
    /// <summary>The ids of the places with this tick.</summary>
    public static HashSet<int> Ticked(List<SavedPlace> list, Func<SavedPlace, bool> tick) => list.Where(tick).Select(p => p.Id).ToHashSet();

    /// <summary>Ticks the places with these ids and unticks the rest.</summary>
    public static void Tick(List<SavedPlace> list, IReadOnlySet<int> ids, Action<SavedPlace, bool> tick)
    {
        foreach (var p in list) tick(p, ids.Contains(p.Id));
    }

    /// <summary>
    /// Adds a place with an id of its own. An inn room or house without a point that's already listed isn't added twice:
    /// the listed one gains its ticks, and is returned.
    /// </summary>
    public static SavedPlace Add(List<SavedPlace> list, SavedPlace place)
    {
        if (!place.HasPoint && list.Where(p => p.SameVenue(place)).OrderBy(p => p.HasPoint).FirstOrDefault() is { } listed)
        {
            listed.CraftHere |= place.CraftHere;
            listed.AfterRun |= place.AfterRun;
            return listed;
        }
        place.Id = list.Count == 0 ? 1 : list.Max(p => p.Id) + 1;
        list.Add(place);
        return place;
    }
}
