using System;
using System.Collections.Generic;
using System.Numerics;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// Rounds ordinary bends during planning into circular arcs that fit the speed the leg is moved at: the radius is the speed
/// over the turn rate Provenance's own steering keeps up in a long turn (<see cref="SteerLimits.Sustained"/>), so a run
/// turns tighter than a ride and a ride tighter than a flight. An arc starts and ends a trim of r tan(theta / 2) from the
/// corner (theta: how far the way turns there), never more than half the shorter leg, so every leg keeps a straight part
/// (a short leg gets a tighter arc). Every chord of an arc must fit the map; on foot a corner whose arc doesn't fit (a wall
/// on the inside) is turned through the corner on the open side instead, and otherwise keeps its corner. The rest of the
/// route stays on its original segments. Arcs are behaviour, not variation: they draw nothing and are the same in exact mode.
/// </summary>
internal static class WaypointTurns
{
    private const float MaxVerticalFraction = 0.85f;
    /// <summary>A turn smaller than this (cosine) is smooth already.</summary>
    private const float Straightish = 0.9962f;
    /// <summary>A turn sharper than about 100 degrees (cosine) is a hairpin: the character lines up for it on purpose.</summary>
    private const float Hairpin = -0.17365f;
    /// <summary>An arc's chords turn at most this much each: on foot a chord of about a yalm at walking radii.</summary>
    private const float GroundStep = 15f * MathF.PI / 180f;
    /// <summary>
    /// In the air at most this much each, so the mount's heading never falls further behind its next corner than the trip's
    /// steering lets it keep flying (it stops to turn beyond 25 degrees).
    /// </summary>
    private const float AirStep = 10f * MathF.PI / 180f;
    /// <summary>An arc trimming less than this from the corner changes nothing worth a corner.</summary>
    private const float LeastGroundTrim = 1f, LeastAirTrim = 4f;
    /// <summary>A flight's corners lie at least this far apart across, or the mount may stop over one and climb or dive to it.</summary>
    private const float FlightGapAcross = 1.8f;
    /// <summary>Corners closer than this are the same corner.</summary>
    private const float Same = 1e-3f;

    /// <summary>The radius of a turn at <paramref name="speed"/> (yalms a second) with the steering's <paramref name="limits"/>.</summary>
    public static float Radius(float speed, SteerLimits limits) => speed / limits.Sustained;

    /// <param name="radius">The turn's radius for the speed the leg is moved at (<see cref="Radius"/>).</param>
    /// <param name="clear">Whether a straight chord fits the map (walkable on the same floor, or free air in the same medium).</param>
    /// <param name="eligible">Which corners (by index) may be rounded; null: every inner corner.</param>
    public static IReadOnlyList<Vector3> Round(IReadOnlyList<Vector3> points, bool flying, float radius, Func<Vector3, Vector3, bool> clear,
        Func<int, bool>? eligible = null)
    {
        if (!(radius > 0) || !float.IsFinite(radius)) return points;
        List<Vector3>? rounded = null;
        var arc = new List<Vector3>();
        for (var i = 1; i < points.Count - 1; i++)
        {
            arc.Clear();
            var previous = rounded?[^1] ?? points[i - 1];
            if (eligible?.Invoke(i) != false) Bend(points[i - 1], points[i], points[i + 1], previous, flying, radius, clear, arc);
            if (arc.Count == 0)
            {
                rounded?.Add(points[i]);
                continue;
            }
            if (rounded == null)
            {
                rounded = new List<Vector3>(points.Count + arc.Count);
                for (var j = 0; j < i; j++) rounded.Add(points[j]);
            }
            // Two arcs sharing a leg meet in its middle: the first one's end is the second one's start.
            var first = Vector3.DistanceSquared(arc[0], rounded[^1]) < Same * Same ? 1 : 0;
            for (var k = first; k < arc.Count; k++) rounded.Add(arc[k]);
        }
        if (rounded == null) return points;
        rounded.Add(points[^1]);
        return rounded;
    }

    private static void Bend(Vector3 before, Vector3 corner, Vector3 after, Vector3 previousTarget, bool flying, float radius,
        Func<Vector3, Vector3, bool> clear, List<Vector3> arc)
    {
        var incoming = corner - before;
        var outgoing = after - corner;
        var approach = incoming.Length();
        var departure = outgoing.Length();
        if (approach < Same || departure < Same) return;
        var along = incoming / approach;
        var away = outgoing / departure;
        var cosine = Math.Clamp(Vector3.Dot(along, away), -1f, 1f);
        if (cosine > Straightish || cosine < Hairpin
            || MathF.Abs(along.Y) > MaxVerticalFraction || MathF.Abs(away.Y) > MaxVerticalFraction) return;

        var turn = MathF.Acos(cosine);
        var half = MathF.Tan(turn / 2);
        var trim = MathF.Min(radius * half, 0.5f * MathF.Min(approach, departure));
        if (trim < (flying ? LeastAirTrim : LeastGroundTrim)) return;
        var enter = corner - along * trim;
        var leave = corner + away * trim;

        if (flying)
        {
            // Flight already eases into a heading. A close target or a steep shortcut through a rising switchback can force a hover.
            var chord = leave - enter;
            if (MathF.Abs(chord.Y) > MaxVerticalFraction * chord.Length()) return;
            var joins = Vector3.DistanceSquared(previousTarget, enter) < Same * Same;
            if (!joins && (Vector3.Dot(enter - previousTarget, along) <= 0 || !FlightGap(previousTarget, enter)) || !FlightGap(leave, after)) return;
            Circle(enter, leave, corner, along, away, turn, trim / half, AirSteps(turn, trim / half), arc);
            if (!Gaps(arc) || !Clear(arc, clear)) arc.Clear();
            return;
        }

        Circle(enter, leave, corner, along, away, turn, trim / half, Steps(turn, GroundStep), arc);
        if (Clear(arc, clear)) return;

        // A pulled path often hugs a wall on the inside. Try meeting the original waypoint on a shared tangent.
        arc.Clear();
        var handle = trim / 3f;
        var tangent = Vector3.Normalize(along + away) * handle;
        arc.Add(enter);
        for (var i = 1; i <= 2; i++) arc.Add(Cubic(enter, enter + along * handle, corner - tangent, corner, i / 3f));
        arc.Add(corner);
        for (var i = 1; i <= 2; i++) arc.Add(Cubic(corner, corner + tangent, leave - away * handle, leave, i / 3f));
        arc.Add(leave);
        if (!Clear(arc, clear)) arc.Clear();
    }

    /// <summary>
    /// The arc of <paramref name="radius"/> from <paramref name="enter"/> to <paramref name="leave"/>, tangent to both legs, as
    /// <paramref name="steps"/> chords (both ends included). Its centre lies on the corner's inner bisector.
    /// </summary>
    private static void Circle(Vector3 enter, Vector3 leave, Vector3 corner, Vector3 along, Vector3 away, float turn, float radius, int steps, List<Vector3> arc)
    {
        arc.Add(enter);
        var inward = away - along;
        if (inward.LengthSquared() < 1e-8f || steps < 2)
        {
            arc.Add(leave);
            return;
        }
        var centre = corner + Vector3.Normalize(inward) * (radius / MathF.Cos(turn / 2));
        var from = (enter - centre) / radius;
        // In the plane of the two legs: a quarter turn on from the start, towards the way out.
        var on = along;
        for (var i = 1; i < steps; i++)
        {
            var angle = turn * i / steps;
            arc.Add(centre + radius * (MathF.Cos(angle) * from + MathF.Sin(angle) * on));
        }
        arc.Add(leave);
    }

    private static int Steps(float turn, float most) => Math.Max(1, (int)MathF.Ceiling(turn / most - 1e-4f));

    /// <summary>In the air: chords of at most <see cref="AirStep"/>, but each still a little more than the flight's gap across.</summary>
    private static int AirSteps(float turn, float radius)
    {
        var steps = Steps(turn, AirStep);
        while (steps > 1 && 2 * radius * MathF.Sin(turn / steps / 2) < FlightGapAcross * 1.25f) steps--;
        return steps;
    }

    private static bool FlightGap(Vector3 a, Vector3 b) =>
        new Vector2(b.X - a.X, b.Z - a.Z).LengthSquared() >= FlightGapAcross * FlightGapAcross;

    private static bool Gaps(List<Vector3> arc)
    {
        for (var i = 1; i < arc.Count; i++)
            if (!FlightGap(arc[i - 1], arc[i])) return false;
        return true;
    }

    private static Vector3 Cubic(Vector3 a, Vector3 b, Vector3 c, Vector3 d, float t)
    {
        var u = 1f - t;
        return u * u * u * a + 3f * u * u * t * b + 3f * u * t * t * c + t * t * t * d;
    }

    private static bool Clear(List<Vector3> arc, Func<Vector3, Vector3, bool> clear)
    {
        for (var i = 1; i < arc.Count; i++)
            if (!clear(arc[i - 1], arc[i])) return false;
        return true;
    }
}
