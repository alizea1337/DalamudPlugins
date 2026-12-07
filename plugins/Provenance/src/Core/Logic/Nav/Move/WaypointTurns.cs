using System;
using System.Collections.Generic;
using System.Numerics;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// Rounds ordinary bends during planning into circular arcs that fit the speed the leg is moved at: the radius is the speed
/// over the turn rate Provenance's own steering keeps up in a long turn (<see cref="SteerLimits.Sustained"/>), so a run
/// turns tighter than a ride and a ride tighter than a flight. An arc starts and ends a trim of r tan(theta / 2) from the
/// corner (theta: how far the way turns there), never more than half the shorter leg (a short leg gets a tighter arc, and two
/// arcs on one short leg meet in its middle). Every chord of an arc must fit the map; on foot a corner whose arc doesn't fit
/// (a wall on the inside) is turned through the corner on the open side instead, and otherwise keeps its corner. A curve
/// tighter than the steering follows at the speed keeps the corner too. The rest of the route stays on its original
/// segments. Arcs are behaviour, not variation: they draw nothing and are the same in exact mode.
/// </summary>
internal static class WaypointTurns
{
    internal const float MaxVerticalFraction = 0.85f;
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
    /// <summary>
    /// An arc trimming less than this from the corner changes nothing worth a corner. Not in the air at a corner turning more than
    /// <see cref="Trip.FlightFacing"/>: kept, the trip slows the mount through it or stops it there to turn, so any shorter arc (a short leg beside it caps the
    /// trim at half that leg) is still worth it. There the arc's own gentle chords bound it instead (<see cref="AirSteps"/>: a radius of
    /// about 13 yalms at least), which is what lets a corner of 25 to about 30 degrees beside a leg under 8 yalms be rounded; a sharper
    /// one needs a longer trim than 4 for its chords anyway.
    /// </summary>
    private const float LeastGroundTrim = 1f, LeastAirTrim = 4f;
    /// <summary>
    /// An air arc at a corner beyond <see cref="Trip.FlightFacing"/> that isn't clear on the map (it cuts too far inside a corner beside
    /// something solid), or starts too near the arc or corner before it, is tried again this much smaller, as long as its chords stay
    /// gentle (<see cref="AirSteps"/>). A starting value; at the least air radius there is no room to shrink.
    /// </summary>
    private const float ArcShrink = 0.75f;
    /// <summary>A flight's corners lie at least this far apart across, or the mount may stop over one and climb or dive to it.</summary>
    private const float FlightGapAcross = 1.8f;
    /// <summary>Corners closer than this are the same corner.</summary>
    private const float Same = 1e-3f;

    /// <summary>
    /// The radii an arc keeps to, on the ground and in the air, whatever speed it is handed: a wrong measured speed must not
    /// give arcs of half a yalm or forty. Starting values: a walk of 4 to 16 yalms a second, a flight of 11 to 31 (a smaller radius in the air has chords too short to fly gently).
    /// </summary>
    public const float LeastGroundRadius = 2.5f, MostGroundRadius = 10f, LeastAirRadius = 14f, MostAirRadius = 40f;

    /// <summary>
    /// The radius of a turn at <paramref name="speed"/> (yalms a second) with the steering's limits in the air or on the ground
    /// (<see cref="SteerLimits.Flying"/>, <see cref="SteerLimits.OnFoot"/>), kept inside that band.
    /// </summary>
    public static float Radius(float speed, bool flying)
    {
        var radius = speed / (flying ? SteerLimits.Flying : SteerLimits.OnFoot).Sustained;
        if (!float.IsFinite(radius)) return flying ? LeastAirRadius : LeastGroundRadius;
        return flying ? Math.Clamp(radius, LeastAirRadius, MostAirRadius) : Math.Clamp(radius, LeastGroundRadius, MostGroundRadius);
    }

    /// <param name="radius">The turn's radius for the speed the leg is moved at (<see cref="Radius"/>).</param>
    /// <param name="clear">Whether a straight chord fits the map (walkable on the same floor, or free air in the same medium).</param>
    /// <param name="eligible">Which corners (by index) may be rounded; null: every inner corner.</param>
    /// <param name="keepsOff">
    /// On the ground, whether a point of the curve at corner i keeps far enough off the wall (a corner moved off a wall must
    /// not have it taken back by its arc); a curve with a point that doesn't is tried once at half the radius, then the corner
    /// stays. Null: no such check. The corners and the legs' points are not asked.
    /// </param>
    /// <param name="where">
    /// When given (as long as <paramref name="points"/>): filled with each point's index in the rounded list, -1 for a corner an
    /// arc replaced, so a caller finds its kept corners again by index (a point may occur twice in a list).
    /// </param>
    public static IReadOnlyList<Vector3> Round(IReadOnlyList<Vector3> points, bool flying, float radius, Func<Vector3, Vector3, bool> clear,
        Func<int, bool>? eligible = null, Func<int, Vector3, bool>? keepsOff = null, int[]? where = null)
    {
        if (where != null)
            for (var i = 0; i < points.Count; i++) where[i] = i;
        if (!(radius > 0) || !float.IsFinite(radius)) return points;
        List<Vector3>? rounded = null;
        var arc = new List<Vector3>();
        for (var i = 1; i < points.Count - 1; i++)
        {
            arc.Clear();
            var previous = rounded?[^1] ?? points[i - 1];
            if (eligible?.Invoke(i) != false)
            {
                var corner = i;
                Func<Vector3, bool>? keeps = keepsOff == null || flying ? null : p => keepsOff(corner, p);
                Bend(points[i - 1], points[i], points[i + 1], previous, flying, radius, radius, clear, keeps, arc);
                // Half the radius cuts in a little over half as far: it may still keep the moved corner's distance.
                if (arc.Count == 0 && keeps != null) Bend(points[i - 1], points[i], points[i + 1], previous, flying, radius / 2, radius, clear, keeps, arc);
            }
            if (arc.Count == 0)
            {
                if (rounded != null)
                {
                    if (where != null) where[i] = rounded.Count;
                    rounded.Add(points[i]);
                }
                continue;
            }
            if (where != null) where[i] = -1;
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
        if (where != null) where[points.Count - 1] = rounded.Count;
        rounded.Add(points[^1]);
        return rounded;
    }

    /// <param name="radius">The arc's radius.</param>
    /// <param name="speedRadius">The radius at the leg's speed: how tight a curve the steering follows (<see cref="TightestFollowed"/>).</param>
    private static void Bend(Vector3 before, Vector3 corner, Vector3 after, Vector3 previousTarget, bool flying, float radius, float speedRadius,
        Func<Vector3, Vector3, bool> clear, Func<Vector3, bool>? keeps, List<Vector3> arc)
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
        var stops = flying && turn > Trip.FlightFacing;
        if (!stops && trim < (flying ? LeastAirTrim : LeastGroundTrim)) return;
        var enter = corner - along * trim;
        var leave = corner + away * trim;

        if (flying)
        {
            // Flight already eases into a heading. A close target or a steep shortcut through a rising switchback can force a hover.
            var chord = leave - enter;
            if (MathF.Abs(chord.Y) > MaxVerticalFraction * chord.Length()) return;
            // A corner the trip would slow or stop the mount at is worth a tighter arc where the full one doesn't fit (ArcShrink): smaller, it
            // starts and ends nearer the corner and keeps closer to it inside. Only what a smaller arc can mend is tried again: room
            // before and after it, and the map. Its chords' steepness and spacing only get worse smaller, and its chords too short to fly
            // at gentle steps end the tries.
            for (var shrunk = false; ; trim *= ArcShrink, shrunk = true)
            {
                enter = corner - along * trim;
                leave = corner + away * trim;
                // Chords too short to fly at gentle steps: fewer, longer ones would turn so far each that the mount stops to turn.
                var steps = Steps(turn, AirStep);
                if (AirSteps(turn, trim / half) < steps) return;
                var joins = Vector3.DistanceSquared(previousTarget, enter) < Same * Same;
                var room = (joins || Vector3.Dot(enter - previousTarget, along) > 0 && FlightGap(previousTarget, enter)) && FlightGap(leave, after);
                if (room)
                {
                    Circle(enter, leave, corner, along, away, turn, trim / half, steps, arc);
                    if (!Gaps(arc) || !Level(arc))
                    {
                        arc.Clear();
                        return;
                    }
                    // The trip passes each point of an arc early (PathFollower's gentle reach) and heads for the next from there, a cut
                    // inside the arc: on a tighter arc, beside something solid, that cut is asked of the map too.
                    if (Clear(arc, clear) && (!shrunk || ClearAsCut(arc, clear))) return;
                    arc.Clear();
                }
                if (!stops) return;
            }
        }

        Circle(enter, leave, corner, along, away, turn, trim / half, Steps(turn, GroundStep), arc);
        if (Followable(arc, speedRadius) && KeepsOff(arc, keeps) && Clear(arc, clear)) return;

        // A pulled path often hugs a wall on the inside. Try meeting the original waypoint on a shared tangent.
        arc.Clear();
        var handle = trim / 3f;
        var tangent = Vector3.Normalize(along + away) * handle;
        arc.Add(enter);
        for (var i = 1; i <= 2; i++) arc.Add(Cubic(enter, enter + along * handle, corner - tangent, corner, i / 3f));
        arc.Add(corner);
        for (var i = 1; i <= 2; i++) arc.Add(Cubic(corner, corner + tangent, leave - away * handle, leave, i / 3f));
        arc.Add(leave);
        if (!Followable(arc, speedRadius) || !KeepsOff(arc, keeps) || !Clear(arc, clear)) arc.Clear();
    }

    /// <summary>Whether every point of a curve between its ends, and the middle of every chord, keeps off the wall as asked.</summary>
    private static bool KeepsOff(List<Vector3> curve, Func<Vector3, bool>? keeps)
    {
        if (keeps == null) return true;
        for (var i = 1; i < curve.Count; i++)
            if (i < curve.Count - 1 && !keeps(curve[i]) || !keeps((curve[i - 1] + curve[i]) / 2)) return false;
        return true;
    }

    /// <summary>
    /// How far, at most, the character may run wide of a curve on the ground. The steering turns at its gain times how far its
    /// heading lags, so at speed v on a bend of radius r it lags by v / (r gain) and runs about v^2 / (r gain^2) wide: a curve
    /// bending tighter than v^2 / (gain^2 this) (an arc capped by short legs, the curve through a corner, when riding) is not
    /// used, the corner stays a corner and, riding, the trip turns in early and fast for it. A starting value, tried in the
    /// simulated character (about the map's half-yalm margin from walls and ledges).
    /// </summary>
    internal const float FollowWide = 0.6f;

    /// <summary>The tightest bend the steering follows on the ground at the speed whose arc radius is <paramref name="radius"/>.</summary>
    internal static float TightestFollowed(float radius)
    {
        var limits = SteerLimits.OnFoot;
        var speed = radius * limits.Sustained;
        return speed * speed / (limits.Gain * limits.Gain * FollowWide);
    }

    /// <summary>Whether no point of a curve bends tighter than the steering follows (<see cref="TightestFollowed"/>).</summary>
    private static bool Followable(List<Vector3> curve, float radius)
    {
        var least = TightestFollowed(radius);
        for (var i = 1; i < curve.Count - 1; i++)
        {
            var a = curve[i] - curve[i - 1];
            var b = curve[i + 1] - curve[i];
            float la = a.Length(), lb = b.Length();
            if (la < Same || lb < Same) continue;
            var bend = MathF.Acos(Math.Clamp(Vector3.Dot(a, b) / (la * lb), -1f, 1f));
            // The circle through the bend: half of both chords over the angle turned.
            if (bend > 1e-4f && (la + lb) / 2 / bend < least) return false;
        }
        return true;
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

    /// <summary>No chord of a flight's arc climbs or dives steeper than <see cref="MaxVerticalFraction"/>.</summary>
    private static bool Level(List<Vector3> arc)
    {
        for (var i = 1; i < arc.Count; i++)
        {
            var chord = arc[i] - arc[i - 1];
            if (MathF.Abs(chord.Y) > MaxVerticalFraction * chord.Length()) return false;
        }
        return true;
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

    /// <summary>
    /// The cuts the trip makes inside a curve are clear: it passes each point within <see cref="PathFollower.GentleReach"/> of it and
    /// heads for the next point from there.
    /// </summary>
    private static bool ClearAsCut(List<Vector3> arc, Func<Vector3, Vector3, bool> clear)
    {
        for (var i = 1; i < arc.Count - 1; i++)
        {
            var back = arc[i - 1] - arc[i];
            var length = back.Length();
            if (length < Same) continue;
            if (!clear(arc[i] + back * (MathF.Min(PathFollower.GentleReach, length) / length), arc[i + 1])) return false;
        }
        return true;
    }
}
