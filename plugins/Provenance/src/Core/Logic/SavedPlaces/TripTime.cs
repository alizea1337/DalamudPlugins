namespace Provenance.Core.Logic.SavedPlaces;

/// <summary>What a trip to a place takes from here: the loading screens on the way and the walk at the end.</summary>
/// <param name="Teleport">A teleport first.</param>
/// <param name="Aethernet">An aethernet hop after it (an area only the city's aethernet reaches).</param>
/// <param name="Doors">Loading screens through a door or an innkeeper (into a house, an apartment, an inn room).</param>
/// <param name="WalkYalms">The walk (or ride) across the ground, all legs together.</param>
public readonly record struct Trip(bool Teleport = false, bool Aethernet = false, int Doors = 0, float WalkYalms = 0);

/// <summary>About how long a trip takes, to rank places by travel time. Rough on purpose: only the order matters.</summary>
public static class TripTime
{
    /// <summary>The cast, the loading screen and the moment after it.</summary>
    public const double TeleportSeconds = 14;
    /// <summary>Walking to the crystal, the menu, the loading screen.</summary>
    public const double AethernetSeconds = 30;
    /// <summary>Talking to the innkeeper or using the door, and the loading screen.</summary>
    public const double DoorSeconds = 12;
    /// <summary>On foot, mounted or sprinting: about this many yalms a second on the way.</summary>
    public const double YalmsPerSecond = 8;

    public static double Seconds(Trip t)
        => (t.Teleport ? TeleportSeconds : 0) + (t.Aethernet ? AethernetSeconds : 0) + t.Doors * DoorSeconds + t.WalkYalms / YalmsPerSecond;
}
