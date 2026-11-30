using System.Collections.Generic;

namespace Provenance.Core.Logic.Nav.Maps;

/// <summary>Where a flight map is made: where people can fly.</summary>
public static class FlightRule
{
    /// <summary>
    /// The Cosmic Exploration zones (Sinus Ardorum, Phaenna, Oizys, Auxesia): one can ride but not fly there, and
    /// cosmoliners carry you between areas.
    /// </summary>
    public static readonly IReadOnlySet<uint> Cosmic = new HashSet<uint> { 1237, 1291, 1310, 1319 };

    /// <summary>The Diadem's intended use: one flies there though it has no aether currents of its own.</summary>
    public const uint DiademUse = 47;

    /// <summary>
    /// A flight map is made where the zone has aether currents to unlock flying (<c>TerritoryType.AetherCurrentCompFlgSet</c>)
    /// or is the Diadem, never in a Cosmic Exploration zone. Cities, inns, houses and the like get none.
    /// </summary>
    public static bool HasFlightMap(uint territory, uint intendedUse, uint aetherCurrentSet)
        => !Cosmic.Contains(territory) && (aetherCurrentSet != 0 || intendedUse == DiademUse);
}
