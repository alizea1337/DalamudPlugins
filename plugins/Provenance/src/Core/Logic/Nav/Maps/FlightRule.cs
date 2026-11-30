namespace Provenance.Core.Logic.Nav.Maps;

/// <summary>Where a flight map is made: where people can fly, as the game's own data says.</summary>
public static class FlightRule
{
    /// <summary>The Diadem's intended use: one flies there though it has no aether currents of its own.</summary>
    public const uint DiademUse = 47;

    /// <summary>
    /// A flight map is made where the zone has aether currents to unlock flying (<c>TerritoryType.AetherCurrentCompFlgSet</c>)
    /// or is the Diadem. Cities, inns, houses and the like have neither, and nor do the zones where one may ride but not
    /// fly (the Cosmic Exploration planets: their set is 0 in the game's data).
    /// </summary>
    public static bool HasFlightMap(uint intendedUse, uint aetherCurrentSet) => aetherCurrentSet != 0 || intendedUse == DiademUse;
}
