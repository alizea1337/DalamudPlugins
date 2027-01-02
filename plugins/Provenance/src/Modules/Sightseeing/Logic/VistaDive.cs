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

public enum SwimDo { Go, Wait, Stopped, Done }

/// <summary>
/// The last yalms of a dive, swum after the trip has arrived: at most <see cref="MostGoes"/> goes, each over before the next. The trip
/// that arrived doesn't know of these walks, so <see cref="UnderWay"/> says when one has to be stopped with the vista.
/// </summary>
public sealed class LastSwim
{
    public const int MostGoes = 2;
    private int goes;

    public bool UnderWay { get; private set; }

    /// <param name="moving">Our navigation is planning or moving.</param>
    /// <param name="stoppedByPlayer">Its last walk ended by the player's own movement.</param>
    /// <param name="canSwim">On the mount under water in the vista's zone, and still outside the spot.</param>
    public SwimDo Next(bool moving, bool stoppedByPlayer, bool canSwim)
    {
        if (UnderWay && moving) return SwimDo.Wait;
        var swam = UnderWay;
        UnderWay = false;
        if (swam && stoppedByPlayer) return SwimDo.Stopped;
        if (goes >= MostGoes || !canSwim) return SwimDo.Done;
        goes++;
        UnderWay = true;
        return SwimDo.Go;
    }
}
