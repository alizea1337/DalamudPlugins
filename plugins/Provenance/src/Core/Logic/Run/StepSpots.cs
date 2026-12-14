using System;
using System.Collections.Generic;
using System.Numerics;

namespace Provenance.Core.Logic.Run;

/// <summary>
/// Where a step goes after the game refused an interaction from where the character stands (<see cref="TalkTries"/>): a spot on the
/// map's ground by the target, walked to exactly. The nearer step takes the ground nearest the target, if it is really nearer than
/// where the click was refused; the step to another side takes the ground nearest the target at another bearing from every spot a
/// click was refused from (round a rock, along a cliff face, to the other end of a counter). The ground comes from the map, asked
/// round the target (<see cref="Around"/>): this only chooses among it.
/// </summary>
public static class StepSpots
{
    /// <summary>
    /// The nearer step's spot is at least this much nearer the target than the spot refused from (yalms, straight): more than the
    /// guard's same spot (<see cref="TalkTries.SameSpot"/>), or the step would count as getting nowhere.
    /// </summary>
    public const float NearerBy = 0.4f;

    /// <summary>A spot keeps at least this far from the target across: the character stops in front of an NPC, not inside it.</summary>
    public const float LeastAcross = 0.6f;

    /// <summary>
    /// No spot further from the target than this, straight (the game opens nodes from further; its reach check passed NPCs at
    /// 3.5, and a stall's open corner can be 3 off, as Gerulf's in Limsa Lominsa Lower Decks).
    /// </summary>
    public const float MostFrom = 3.2f;

    /// <summary>
    /// No spot further above or below the target than this (yalms): the gatherer opens a node from under 2.7 up or down, and a step
    /// to ground further off would only be walked back from.
    /// </summary>
    public const float MostRise = 2.5f;

    /// <summary>Another side is at least this far round from every spot refused from, seen from the target (degrees).</summary>
    public const float OtherSideTurn = 45f;

    /// <summary>Ground within this of the latest refused spot's height counts as the floor the character stands on (yalms).</summary>
    public const float SameFloor = 0.5f;

    /// <summary>The ring the map is asked for ground at, round the target (yalms across), and how many points on each.</summary>
    private static readonly float[] Rings = { 1f, 1.8f, 2.6f, 3f };
    private const int Bearings = 16;

    /// <summary>
    /// The points to ask the map for its nearest ground at: the target itself first (the nearest ground overall), then rings round it on
    /// every side, all within <see cref="MostFrom"/> across.
    /// </summary>
    public static IReadOnlyList<Vector3> Around(Vector3 target)
    {
        var points = new List<Vector3>(1 + Rings.Length * Bearings) { target };
        foreach (var ring in Rings)
            for (var k = 0; k < Bearings; k++)
            {
                var angle = k * 2 * MathF.PI / Bearings;
                points.Add(target + new Vector3(MathF.Cos(angle) * ring, 0, MathF.Sin(angle) * ring));
            }
        return points;
    }

    /// <summary>
    /// The spot the step goes to among the map's <paramref name="ground"/>, or null when none fits (no step: see
    /// <see cref="TalkTries"/>). <paramref name="refusedFrom"/>: every spot a click on this target was refused from, the latest last.
    /// <paramref name="sees"/>, after the game said "unable from this location" (something stands between): whether the target can
    /// be seen from a spot. Then the nearest spot that sees it and wasn't refused from is taken, nearer or not and on any side: a
    /// stall open only at its corners is talked to across a corner. Ground on the floor refused from (within <see cref="SameFloor"/>
    /// of the latest refused spot's height) goes before ground higher or lower, such as a counter's top.
    /// </summary>
    public static Vector3? Pick(Vector3 target, IEnumerable<Vector3> ground, IReadOnlyList<Vector3> refusedFrom, bool otherSide,
        Func<Vector3, bool>? sees = null)
    {
        Vector3? best = null;
        var bestDistance = float.MaxValue;
        var bestOnFloor = false;
        var latest = refusedFrom.Count > 0 ? Vector3.Distance(refusedFrom[^1], target) : float.MaxValue;
        foreach (var spot in ground)
        {
            var distance = Vector3.Distance(spot, target);
            if (distance > MostFrom || MathF.Abs(spot.Y - target.Y) > MostRise || Across(spot, target) < LeastAcross) continue;
            var onFloor = sees != null && refusedFrom.Count > 0 && MathF.Abs(spot.Y - refusedFrom[^1].Y) <= SameFloor;
            if (bestOnFloor && !onFloor || onFloor == bestOnFloor && distance >= bestDistance) continue;
            if (sees != null)
            {
                if (Tried(spot, refusedFrom) || !sees(spot)) continue;
            }
            else if (otherSide ? !OtherSide(spot, target, refusedFrom) : distance > latest - NearerBy) continue;
            best = spot;
            bestDistance = distance;
            bestOnFloor = onFloor;
        }
        return best;
    }

    private static bool Tried(Vector3 spot, IReadOnlyList<Vector3> refusedFrom)
    {
        foreach (var refused in refusedFrom)
            if (Vector3.Distance(spot, refused) < NearerBy) return true;
        return false;
    }

    private static bool OtherSide(Vector3 spot, Vector3 target, IReadOnlyList<Vector3> refusedFrom)
    {
        var bearing = Bearing(spot, target);
        foreach (var refused in refusedFrom)
        {
            if (Across(refused, target) < 1e-3f) continue;
            var turn = MathF.Abs(bearing - Bearing(refused, target)) * 180f / MathF.PI;
            if (turn > 180f) turn = 360f - turn;
            if (turn < OtherSideTurn) return false;
        }
        return true;
    }

    private static float Bearing(Vector3 spot, Vector3 target) => MathF.Atan2(spot.Z - target.Z, spot.X - target.X);

    private static float Across(Vector3 a, Vector3 b) => Vector2.Distance(new Vector2(a.X, a.Z), new Vector2(b.X, b.Z));
}
