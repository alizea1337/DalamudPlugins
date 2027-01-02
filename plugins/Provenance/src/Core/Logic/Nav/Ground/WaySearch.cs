using System;

namespace Provenance.Core.Logic.Nav.Ground;

/// <summary>Which search looks for the way over a <see cref="GroundMap"/>'s polygons.</summary>
public enum WaySearch : byte
{
    /// <summary>Detour's A*: from the middle of one shared edge to the next, pulled straight afterwards and mended where it took the wrong side.</summary>
    Detour,
    /// <summary>The shortest any-angle way over the same polygons, with Detour's answer wherever that search has none.</summary>
    Polyanya,
}

public static class WaySearches
{
    /// <summary>What this version searches with. To take every player back to Detour's search, change it here and release: the settings file only holds a choice made by hand.</summary>
    public const WaySearch Default = WaySearch.Polyanya;

    /// <summary>The search to use for what the settings file says; <see cref="Default"/> where it says nothing or something unknown.</summary>
    public static WaySearch For(WaySearch? chosen) => chosen is { } search && Enum.IsDefined(search) ? search : Default;
}
