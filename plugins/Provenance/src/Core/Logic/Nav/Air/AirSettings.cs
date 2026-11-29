namespace Provenance.Core.Logic.Nav.Air;

/// <summary>
/// The numbers a flight map is built and searched with. A saved map carries its own, so a map read back answers
/// exactly as the one that was written.
/// </summary>
public sealed record AirSettings
{
    /// <summary>Side of a column (X and Z), in yalms.</summary>
    public float Cell { get; init; } = 2f;

    /// <summary>
    /// How many columns solid is widened by sideways: free space of a column is only what is free in every column
    /// this near, so a path stays at least this many cells away from anything it passes beside.
    /// </summary>
    public int Widen { get; init; } = 1;

    /// <summary>How far a path keeps above a floor (or water) and below a ceiling, in yalms.</summary>
    public float Margin { get; init; } = 1.5f;

    /// <summary>A gap lower than this is not flown through, in yalms.</summary>
    public float MinGap { get; init; } = 3f;

    /// <summary>
    /// How far free space reaches above the highest and below the lowest solid of the zone, in yalms. The files
    /// don't say how high the game lets one fly; where a zone has a lid of its own, that lid is solid and ends it.
    /// </summary>
    public float Headroom { get; init; } = 20f;

    /// <summary>Heights are stored in steps of this, in yalms (coarser only where a zone is too tall for it).</summary>
    public float HeightStep { get; init; } = 0.05f;

    /// <summary>A search gives up after settling this many places, so that no request takes long.</summary>
    public int SearchLimit { get; init; } = 300_000;

    /// <summary>How far <see cref="AirMap.Snap(System.Numerics.Vector3, AirMode, out System.Numerics.Vector3)"/> looks for free space, in yalms.</summary>
    public float SnapReach { get; init; } = 16f;

    /// <summary>
    /// A point is not snapped into a region of fewer places than this unless that region is asked for: such
    /// regions are pockets (the hollow of a rock, a gap between two roofs), not somewhere one flies.
    /// </summary>
    public int SnapRegion { get; init; } = 64;
}
