using System;
using System.Collections.Generic;
using System.Numerics;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// Which landing a flight comes down on, where several work: among the spots whose walk to the goal adds at most
/// <see cref="Window"/> yalms over the cheapest, a draw biased to the cheapest (weight 1 there, falling in a straight line to
/// <see cref="EdgeWeight"/> at the window's edge, as the route draw does), so the mount doesn't come down on the same spot every
/// time and never far from the goal. The planner gathers the spots and their walking costs and confirms the spot drawn
/// (<see cref="TripPlanner"/>); exact mode, an exact end and a landing the player saved take the first spot that works, as before.
/// </summary>
public static class LandingChoice
{
    /// <summary>A landing may add at most this much walking to the goal over the cheapest (the owner's "about 5 yalms").</summary>
    public const float Window = 5f;

    /// <summary>The draw's weight at the window's edge (the cheapest has 1).</summary>
    public const float EdgeWeight = 0.25f;

    /// <summary>Spots nearer each other than this (across) are one landing.</summary>
    public const float Same = 1f;

    /// <summary>At most this many spots on the goal's ground are gathered for the draw (besides the flight's own end).</summary>
    public const int MostSpots = 16;

    /// <summary>
    /// A drawn landing the trip had when it got stuck (<see cref="TripVariation.BlockedLanding"/>) keeps every later drawn landing at least
    /// this far from it (across and up: what blocked the way on from it is likely there).
    /// </summary>
    public const float AwayFromBlocked = 2f;

    /// <summary>
    /// A landing the game wouldn't set the mount down on (<see cref="TripVariation.RefusedLanding"/>) keeps every later landing of the
    /// trip at least this far from it, however it is chosen: what refused it (something hanging over the ground there) reaches round
    /// it, and a mount is wide. A starting value.
    /// </summary>
    public const float AwayFromRefused = 4f;

    /// <summary>
    /// A landing keeps at least this far from another player standing near the goal, across (the end spot's rule,
    /// <see cref="EndSpot.AwayFromOthers"/>): the mount comes down on a free spot rather than on someone.
    /// </summary>
    public const float AwayFromOthers = EndSpot.AwayFromOthers;

    /// <summary>Whether another player stands within <see cref="AwayFromOthers"/> of <paramref name="landing"/> (across, on about its level).</summary>
    public static bool Crowded(Vector3 landing, IReadOnlyList<Vector3> others)
    {
        foreach (var other in others)
        {
            var dx = landing.X - other.X;
            var dz = landing.Z - other.Z;
            if (dx * dx + dz * dz < AwayFromOthers * AwayFromOthers && System.MathF.Abs(landing.Y - other.Y) <= TripPlanner.BesideRise) return true;
        }
        return false;
    }

    /// <summary>
    /// Closes the open spots another player stands on (<paramref name="crowded"/>), but only while some other spot stays open: when every
    /// spot left is occupied the choice is as it was (a crowd never fails a trip).
    /// </summary>
    public static void LeaveCrowded(IReadOnlyList<bool> crowded, bool[] open)
    {
        var free = false;
        for (var i = 0; i < open.Length; i++) free |= open[i] && !crowded[i];
        if (!free) return;
        for (var i = 0; i < open.Length; i++) if (crowded[i]) open[i] = false;
    }

    /// <summary>
    /// With no landing under the flight's own end to fall back on (a roof or a ledge there), the draw leaves this many of the plan's
    /// landing checks to the search for the first spot that works.
    /// </summary>
    public const int KeptForFirst = 2;

    /// <summary>
    /// The spot drawn among those still <paramref name="open"/> whose cost lies within <see cref="Window"/> of
    /// <paramref name="cheapest"/>, from <paramref name="draw"/> (0 up to 1); -1 when none is left.
    /// </summary>
    public static int Pick(IReadOnlyList<float> costs, IReadOnlyList<bool> open, float cheapest, double draw)
    {
        var total = 0.0;
        for (var i = 0; i < costs.Count; i++) total += Weight(costs[i], open[i], cheapest);
        if (total <= 0) return -1;
        var left = Math.Clamp(draw, 0, 1 - 1e-12) * total;
        var last = -1;
        for (var i = 0; i < costs.Count; i++)
        {
            var weight = Weight(costs[i], open[i], cheapest);
            if (weight <= 0) continue;
            last = i;
            if (left < weight) return i;
            left -= weight;
        }
        return last;
    }

    /// <summary>A spot's weight in the draw: 1 at the cheapest, <see cref="EdgeWeight"/> at the window's edge, none beyond it.</summary>
    public static double Weight(float cost, bool open, float cheapest)
    {
        if (!open || !float.IsFinite(cost) || cost > cheapest + Window + 1e-4f) return 0;
        var share = Math.Clamp((cost - cheapest) / Window, 0f, 1f);
        return 1 - (1 - EdgeWeight) * share;
    }
}
