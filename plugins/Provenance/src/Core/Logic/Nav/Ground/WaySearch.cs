namespace Provenance.Core.Logic.Nav.Ground;

/// <summary>Which search looks for the way over a <see cref="GroundMap"/>'s polygons.</summary>
public enum WaySearch : byte
{
    /// <summary>Detour's A*: from the middle of one shared edge to the next, pulled straight afterwards and mended where it took the wrong side.</summary>
    Detour,
    /// <summary>The shortest any-angle way over the same polygons, with Detour's answer wherever that search has none.</summary>
    Polyanya,
}
