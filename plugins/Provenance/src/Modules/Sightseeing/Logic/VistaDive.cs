using System;
using System.Collections.Generic;
using System.Numerics;

namespace Provenance.Modules.Sightseeing.Logic;

/// <summary>
/// The vistas in open water, dived to on the mount. The ground map counts the water's surface as ground, and under some of them a bed far
/// below, so a trip that looks for the ground nearest to one ends there, 20 to 120 yalms away: such a trip heads for the point itself.
/// </summary>
public static class VistaDive
{
    // Every Level point with water and nothing solid over it in the zones' own collision. A vista with
    // floor of its own under the sea (2162880) needs none of this: the ordinary trip dives to it.
    private static readonly HashSet<uint> Ids = [2162856, 2162886, 2162889, 2162891, 2162923, 2163001, 2163008];

    /// <summary>As near as a dive to a spearfishing node ends, in yalms: nearer only where the spot is smaller.</summary>
    private const float Usual = 2.5f;

    public static bool UnderWater(uint vista) => Ids.Contains(vista);

    /// <summary>How near the Level point the dive has to end to be inside the spot whichever side it comes from, in yalms.</summary>
    public static float Within(VistaVolume volume, Vector3 level)
        => MathF.Min(Usual, MathF.Min(volume.HorizontalMargin(level), volume.VerticalMargin(level)));
}
