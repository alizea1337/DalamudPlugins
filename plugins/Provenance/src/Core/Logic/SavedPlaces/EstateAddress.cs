namespace Provenance.Core.Logic.SavedPlaces;

/// <summary>One housing address. Wards, plots and apartment divisions are zero-based; a room keeps its in-game number.</summary>
public readonly record struct EstateAddress(uint District, int Ward, int? Plot, uint World = 0, int? Room = null, int? ApartmentDivision = null)
{
    public bool Apartment => Plot == null;

    public bool SameBuilding(EstateAddress other) => District == other.District && Ward == other.Ward && Plot == other.Plot
        && ApartmentDivision == other.ApartmentDivision && (World == 0 || other.World == 0 || World == other.World);

    public string Label(string area, string kind)
        => Plot is { } plot ? $"{area}, ward {Ward + 1}, plot {plot + 1} ({kind})" : $"{area}, ward {Ward + 1} ({kind})";

    /// <summary>The private estate aetheryte serves personal houses, shared houses and apartments through different selectors.</summary>
    public static PlaceKind? PrivateTeleportKind(byte subIndex, int sharedWard, int sharedPlot)
    {
        if (sharedWard == 0 && sharedPlot == 0)
            return subIndex switch { 0 => PlaceKind.House, 128 => PlaceKind.Apartment, _ => null };
        return sharedWard is >= 1 and <= 64 && sharedPlot is >= 1 and <= 60 ? PlaceKind.House : null;
    }

    /// <summary>Private teleports leave the two shared-estate fields empty. Shared estates number them from one.</summary>
    public static EstateAddress? ForTeleport(uint district, PlaceKind expected, int sharedWard, int sharedPlot, EstateAddress? house,
        uint verifiedHomeWorld = 0)
    {
        if (district == 0 || expected is not (PlaceKind.House or PlaceKind.Apartment)) return null;
        if (house is { } id && (id.District != district || id.Apartment != (expected == PlaceKind.Apartment))) return null;
        if (sharedWard != 0 || sharedPlot != 0)
        {
            if (expected != PlaceKind.House || sharedWard is < 1 or > 64 || sharedPlot is < 1 or > 60) return null;
            if (house is { } packed && (packed.Ward != sharedWard - 1 || packed.Plot != sharedPlot - 1)) return null;
            house ??= new EstateAddress(district, sharedWard - 1, sharedPlot - 1);
        }
        if (house is not { } address || address.World != 0) return house;
        return verifiedHomeWorld != 0 ? address with { World = verifiedHomeWorld } : null;
    }
}
