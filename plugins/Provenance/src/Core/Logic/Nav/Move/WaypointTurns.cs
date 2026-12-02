using System;
using System.Collections.Generic;
using System.Numerics;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>Rounds ordinary bends during planning. Every new chord must fit the map; the rest of the route stays on its original segments.</summary>
internal static class WaypointTurns
{
    private const float MaxVerticalFraction = 0.85f;

    public static IReadOnlyList<Vector3> Round(IReadOnlyList<Vector3> points, bool flying, Func<Vector3, Vector3, bool> clear,
        Func<int, bool>? eligible = null)
    {
        List<Vector3>? rounded = null;
        Span<Vector3> arc = stackalloc Vector3[7];
        for (var i = 1; i < points.Count - 1; i++)
        {
            var count = eligible?.Invoke(i) == false ? 0 :
                Bend(points[i - 1], points[i], points[i + 1], rounded?[^1] ?? points[i - 1], flying, clear, arc);
            if (count == 0)
            {
                rounded?.Add(points[i]);
                continue;
            }
            if (rounded == null)
            {
                rounded = new List<Vector3>(points.Count + arc.Length);
                for (var j = 0; j < i; j++) rounded.Add(points[j]);
            }
            foreach (var point in arc[..count]) rounded.Add(point);
        }
        if (rounded == null) return points;
        rounded.Add(points[^1]);
        return rounded;
    }

    private static int Bend(Vector3 before, Vector3 corner, Vector3 after, Vector3 previousTarget,
        bool flying, Func<Vector3, Vector3, bool> clear, Span<Vector3> arc)
    {
        var incoming = corner - before;
        var outgoing = after - corner;
        var approach = incoming.Length();
        var departure = outgoing.Length();
        // On foot, adjacent curves always leave a straight section. In flight we check the remaining run-up below.
        var trim = MathF.Min(flying ? 14f : 5f, (flying ? 0.75f : 0.4f) * MathF.Min(approach, departure));
        if (trim < (flying ? 6f : 1.6f)) return 0;
        var along = incoming / approach;
        var away = outgoing / departure;
        var cosine = Vector3.Dot(along, away);
        // Below five degrees the original way is already smooth. Hairpins and steep ascents need deliberate alignment.
        if (cosine > 0.9962f || cosine < -0.17365f
            || MathF.Abs(along.Y) > MaxVerticalFraction || MathF.Abs(away.Y) > MaxVerticalFraction) return 0;

        var enter = corner - along * trim;
        var leave = corner + away * trim;
        if (flying)
        {
            // Flight already eases into a heading. A close target or a steep shortcut through a rising switchback can force a hover.
            var chord = leave - enter;
            if (MathF.Abs(chord.Y) > MaxVerticalFraction * chord.Length()
                || Vector3.Dot(enter - previousTarget, along) <= 0 || !FlightGap(previousTarget, enter)
                || !FlightGap(enter, leave) || !FlightGap(leave, after) || !clear(enter, leave)) return 0;
            arc[0] = enter;
            arc[1] = leave;
            return 2;
        }

        var inside = arc[..5];
        inside[0] = enter;
        inside[^1] = leave;
        for (var i = 1; i < inside.Length - 1; i++)
        {
            var t = (float)i / (inside.Length - 1);
            inside[i] = Vector3.Lerp(Vector3.Lerp(enter, corner, t), Vector3.Lerp(corner, leave, t), t);
        }
        if (Clear(inside, clear)) return inside.Length;

        // A pulled path often hugs a wall on the inside. Try meeting the original waypoint on a shared tangent.
        var handle = trim / 3f;
        var tangent = Vector3.Normalize(along + away) * handle;
        arc[3] = corner;
        arc[^1] = leave;
        for (var i = 1; i <= 2; i++)
        {
            var t = i / 3f;
            arc[i] = Cubic(enter, enter + along * handle, corner - tangent, corner, t);
            arc[3 + i] = Cubic(corner, corner + tangent, leave - away * handle, leave, t);
        }
        return Clear(arc, clear) ? arc.Length : 0;
    }

    private static bool FlightGap(Vector3 a, Vector3 b) =>
        new Vector2(b.X - a.X, b.Z - a.Z).LengthSquared() >= 1.8f * 1.8f;

    private static Vector3 Cubic(Vector3 a, Vector3 b, Vector3 c, Vector3 d, float t)
    {
        var u = 1f - t;
        return u * u * u * a + 3f * u * u * t * b + 3f * u * t * t * c + t * t * t * d;
    }

    private static bool Clear(ReadOnlySpan<Vector3> arc, Func<Vector3, Vector3, bool> clear)
    {
        for (var i = 1; i < arc.Length; i++)
            if (!clear(arc[i - 1], arc[i])) return false;
        return true;
    }
}
