using System;
using System.Collections.Generic;
using System.Numerics;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// How much of a second way runs along the first (the admissibility test of alternative routes, kept simple): the share of the
/// second's length lying within <see cref="Within"/> of the first's line (<see cref="AirWithin"/> for flights). A second way is
/// really different, and kept, only when it shares at most <see cref="MostShared"/>; a bow, a wall offset or a way a yalm beside the
/// first is the same way.
/// </summary>
public static class RouteOverlap
{
    /// <summary>A piece of a second way on the ground this near the first's line (in three dimensions) runs along it.</summary>
    public const float Within = 3f;
    /// <summary>
    /// A piece of a second flight this near the first flight's line runs along it: a flight's bows reach 8 yalms out, so a flight
    /// only that far off, or one whose take-off merely turns aside, is the same flight (starting value).
    /// </summary>
    public const float AirWithin = 10f;
    /// <summary>A second way sharing more than this share of its length with the first is too like it (starting value).</summary>
    public const float MostShared = 0.6f;
    /// <summary>The second way is looked at in pieces at most this long (each judged at its middle).</summary>
    public const float Step = 1f;

    /// <summary>
    /// The share (0 to 1) of <paramref name="second"/>'s length within <paramref name="within"/> of <paramref name="first"/>'s line. A
    /// second way with no length adds nothing: 1; with no first way, nothing is shared: 0.
    /// </summary>
    public static float Shared(IReadOnlyList<Vector3> first, IReadOnlyList<Vector3> second, float within = Within, float step = Step)
    {
        var total = 0f;
        for (var i = 1; i < second.Count; i++) total += Vector3.Distance(second[i - 1], second[i]);
        if (total < 1e-3f) return 1f;
        if (first.Count == 0) return 0f;
        var shared = 0f;
        var withinSquared = within * within;
        for (var i = 1; i < second.Count; i++)
        {
            var (a, b) = (second[i - 1], second[i]);
            var length = Vector3.Distance(a, b);
            if (length < 1e-4f) continue;
            var pieces = Math.Max(1, (int)MathF.Ceiling(length / step));
            var piece = length / pieces;
            for (var k = 0; k < pieces; k++)
                if (DistanceSquared(first, Vector3.Lerp(a, b, (k + 0.5f) / pieces)) <= withinSquared) shared += piece;
        }
        return Math.Clamp(shared / total, 0f, 1f);
    }

    /// <summary>Whether <paramref name="second"/> is really another way than <paramref name="first"/>: it shares at most <see cref="MostShared"/>.</summary>
    public static bool Different(IReadOnlyList<Vector3> first, IReadOnlyList<Vector3> second, float within = Within)
        => Shared(first, second, within) <= MostShared;

    private static float DistanceSquared(IReadOnlyList<Vector3> line, Vector3 p)
    {
        if (line.Count == 1) return Vector3.DistanceSquared(line[0], p);
        var best = float.MaxValue;
        for (var i = 1; i < line.Count; i++)
        {
            var (a, b) = (line[i - 1], line[i]);
            var ab = b - a;
            var lengthSquared = ab.LengthSquared();
            var t = lengthSquared < 1e-8f ? 0 : Math.Clamp(Vector3.Dot(p - a, ab) / lengthSquared, 0, 1);
            best = MathF.Min(best, Vector3.DistanceSquared(a + t * ab, p));
        }
        return best;
    }
}

/// <summary>
/// A second way has corners no search would keep: the join of two searched ways (a via point on the ground, a waypoint in the air),
/// or a bend the search made only to keep away from the first way. Where the map shows the way straight past a corner open, it is a
/// needless kink (a player would cut it), so the line is pulled straight from its start (each corner left out while the way from the
/// last corner kept to the one after it is open): a detour through open ground falls back onto the plain way, and is then not another way.
/// </summary>
public static class RouteJoin
{
    /// <summary>
    /// The corners with every needless one left out, where <paramref name="clear"/> shows the way past it open; the ends and the corners
    /// in <paramref name="keep"/> (a crossing's and its run-up's, by their index) stay. Also where each corner went (its new index, -1 for
    /// one left out).
    /// </summary>
    public static (IReadOnlyList<Vector3> Points, int[] NewIndex) Straighten(IReadOnlyList<Vector3> points, IReadOnlySet<int> keep,
        Func<Vector3, Vector3, bool> clear)
    {
        var index = new int[points.Count];
        Array.Fill(index, -1);
        var kept = new List<Vector3>(points.Count);
        if (points.Count == 0) return (kept, index);
        kept.Add(points[0]);
        index[0] = 0;
        var last = 0;
        for (var i = 1; i < points.Count - 1; i++)
        {
            if (!keep.Contains(i) && clear(points[last], points[i + 1])) continue;
            index[i] = kept.Count;
            kept.Add(points[i]);
            last = i;
        }
        if (points.Count > 1)
        {
            index[^1] = kept.Count;
            kept.Add(points[^1]);
        }
        return (kept, index);
    }
}
