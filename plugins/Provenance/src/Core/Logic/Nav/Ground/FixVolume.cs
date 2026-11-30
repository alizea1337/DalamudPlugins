using System;
using System.Linq;
using System.Numerics;
using System.Text.Json;

namespace Provenance.Core.Logic.Nav.Ground;

/// <summary>A convex footprint with a bottom and a top, shared by tile building and route costs.</summary>
public sealed class FixVolume
{
    private readonly Vector2[] corners;
    public ReadOnlySpan<Vector2> Corners => corners;
    public readonly Box3 Bounds;

    internal FixVolume(Vector2[] points, float low, float high)
    {
        if (points.Length is < 3 or > 64 || low > high) throw new JsonException("Invalid footprint or height range.");
        corners = (Vector2[])points.Clone();
        var area = 0d;
        for (var i = 0; i < corners.Length; i++)
            area += Cross(corners[i], corners[(i + 1) % corners.Length]);
        if (area < 0) Array.Reverse(corners);
        // All the other vertices must lie strictly inside each edge's half plane.
        for (var i = 0; i < corners.Length; i++)
        {
            var a = corners[i];
            var edge = corners[(i + 1) % corners.Length] - a;
            for (var j = 2; j < corners.Length; j++)
                if (Cross(edge, corners[(i + j) % corners.Length] - a) <= 0)
                    throw new JsonException("The footprint must be a simple convex polygon.");
        }
        Bounds = new(new(corners.Min(p => p.X), low, corners.Min(p => p.Y)),
            new(corners.Max(p => p.X), high, corners.Max(p => p.Y)));
    }

    private static double Cross(Vector2 a, Vector2 b) => (double)a.X * b.Y - (double)a.Y * b.X;

    public bool Contains(Vector3 p)
    {
        if (!Bounds.Holds(p)) return false;
        for (var i = 0; i < Corners.Length; i++)
            if (Cross(Corners[(i + 1) % Corners.Length] - Corners[i], new Vector2(p.X, p.Z) - Corners[i]) < 0) return false;
        return true;
    }

    /// <summary>Whether an upright body reaches this prism, including a slim corner beside its centre line.</summary>
    internal bool TouchesBody(Vector3 feet, float radius, float bottom, float top)
    {
        if (bottom >= Bounds.Max.Y || top <= Bounds.Min.Y || feet.X + radius < Bounds.Min.X || feet.X - radius > Bounds.Max.X
            || feet.Z + radius < Bounds.Min.Z || feet.Z - radius > Bounds.Max.Z) return false;
        var centre = new Vector2(feet.X, feet.Z);
        var inside = true;
        for (var i = 0; i < corners.Length; i++)
        {
            var a = corners[i];
            var edge = corners[(i + 1) % corners.Length] - a;
            var relative = centre - a;
            if (Cross(edge, relative) < 0) inside = false;
            var closest = a + edge * Math.Clamp(Vector2.Dot(relative, edge) / edge.LengthSquared(), 0, 1);
            if (Vector2.DistanceSquared(centre, closest) <= radius * radius) return true;
        }
        return inside;
    }

    /// <summary>Fraction of a segment inside the volume. Clips long steps even when both ends are outside.</summary>
    public float Fraction(Vector3 from, Vector3 to)
    {
        double start = 0, end = 1;
        bool Keep(double a, double b)
        {
            if (a < 0 && b < 0) return false;
            if (a < 0) start = Math.Max(start, a / (a - b));
            else if (b < 0) end = Math.Min(end, a / (a - b));
            return end > start;
        }
        if (!Keep(from.Y - Bounds.Min.Y, to.Y - Bounds.Min.Y) || !Keep(Bounds.Max.Y - from.Y, Bounds.Max.Y - to.Y)) return 0;
        var a = new Vector2(from.X, from.Z);
        var b = new Vector2(to.X, to.Z);
        for (var i = 0; i < Corners.Length; i++)
        {
            var edge = Corners[(i + 1) % Corners.Length] - Corners[i];
            if (!Keep(Cross(edge, a - Corners[i]), Cross(edge, b - Corners[i]))) return 0;
        }
        return (float)(end - start);
    }
}
