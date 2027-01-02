using System;
using System.Collections.Generic;
using System.Numerics;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// The rules for where a flight comes down. It lands under its own end, straight ahead (<see cref="TripPlanner"/>). A spot can be barred
/// (the game refused it) or only better left (another player stands there, the trip got stuck after landing there): a spot better left
/// gives way to the nearest good one by the goal, and is still taken where there is none.
/// </summary>
public static class LandingChoice
{
    /// <summary>
    /// A landing taken instead of one better left lies at most this much further from the goal, across, in yalms (the owner's "about 5
    /// yalms"): beyond that the walk back costs more than the better spot is worth.
    /// </summary>
    public const float Further = 5f;

    /// <summary>Spots nearer each other than this (across) are one landing.</summary>
    public const float Same = 1f;

    /// <summary>
    /// The landing the trip came down on when it got stuck (<see cref="TripVariation.BlockedLanding"/>) keeps every later landing at least
    /// this far from it where one is near (across and up: what blocked the way on from it is likely there).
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

    /// <summary>Eight points round <paramref name="landing"/>, this far from it.</summary>
    internal static IEnumerable<Vector3> Round(Vector3 landing, float away)
    {
        for (var i = 0; i < 8; i++)
        {
            var (sin, cos) = MathF.SinCos(i * MathF.PI / 4);
            yield return landing + new Vector3(sin * away, 0, cos * away);
        }
    }

    /// <summary>Whether another player stands within <see cref="AwayFromOthers"/> of <paramref name="landing"/> (across, on about its level).</summary>
    public static bool Crowded(Vector3 landing, IReadOnlyList<Vector3> others)
    {
        foreach (var other in others)
        {
            var dx = landing.X - other.X;
            var dz = landing.Z - other.Z;
            if (dx * dx + dz * dz < AwayFromOthers * AwayFromOthers && MathF.Abs(landing.Y - other.Y) <= TripPlanner.BesideRise) return true;
        }
        return false;
    }

    /// <summary>
    /// Whether <paramref name="landing"/> is better left while another good spot is near: another player stands on it, or the trip got
    /// stuck after coming down there.
    /// </summary>
    public static bool BetterLeft(Vector3 landing, IReadOnlyList<Vector3> others, TripVariation variation)
        => Crowded(landing, others) || variation.BlockedLanding is { } blocked && Vector3.Distance(landing, blocked) < AwayFromBlocked;
}
