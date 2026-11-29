namespace Provenance.Core.Logic.SavedPlaces;

/// <summary>Where monsters can't interrupt crafting, by the zone's kind (the game's TerritoryIntendedUse).</summary>
public static class SafeZones
{
    /// <summary>Cities, inn rooms, housing districts, house and apartment insides, Cosmic Exploration's planets.</summary>
    public const uint City = 0, Field = 1, InnRoom = 2, HousingDistrict = 13, HousingInside = 14, CosmicPlanet = 60;

    /// <summary>
    /// A zone of this kind is safe to craft in anywhere. A field zone is safe only by an aetheryte; everything else (the
    /// Diadem, Eureka, Bozja, duties) isn't.
    /// </summary>
    public static bool IsSafe(uint intendedUse) => intendedUse is City or InnRoom or HousingDistrict or HousingInside or CosmicPlanet;
}
