using System;
using System.Collections.Generic;
using System.Numerics;

namespace Provenance.Core.Logic.Gathering;

/// <summary>
/// The order to visit gathering points in for the least travel: from where the character is, through every point not
/// used up, without coming back. Exact (every order weighed, by dynamic programming) up to <see cref="ExactLimit"/>
/// points; above that nearest neighbour, then 2-opt until no swap shortens it. Use planned seconds when known, otherwise straight lines in 3D.
/// </summary>
public static class NodeTour
{
    /// <summary>Points up to which the order is exact (2^n·n² steps: about 100,000 at 10).</summary>
    public const int ExactLimit = 10;

    /// <summary>
    /// Indexes into <paramref name="points"/> in visiting order, leaving out <paramref name="skip"/> (points used up or
    /// out of reach). Ties keep the listed order.
    /// </summary>
    public static int[] Order(Vector3 start, IReadOnlyList<Vector3> points, IReadOnlyCollection<int>? skip = null)
    {
        var left = new List<int>(points.Count);
        for (var i = 0; i < points.Count; i++)
            if (skip == null || !Contains(skip, i)) left.Add(i);
        if (left.Count <= 1) return left.ToArray();
        if (left.Count > ExactLimit) return TwoOpt(start, points, NearestNeighbour(start, points, left));
        return Exact(left, (i, j) => Vector3.Distance(i < 0 ? start : points[i], points[j])) ?? left.ToArray();
    }

    /// <summary>
    /// Directed travel seconds to each point. Row zero starts at the player, row i + 1 at point i.
    /// Infinity blocks a leg. No complete tour or more than ten points leaves the caller's order in place.
    /// </summary>
    public static int[]? ByTime(float[,] seconds) => ByTime(seconds, null);

    // Keep the original indices when the caller can rule out a subset of destinations.
    internal static int[]? ByTime(float[,] seconds, IReadOnlyList<bool>? possible)
    {
        var count = seconds.GetLength(1);
        if (count is 0 or > ExactLimit || seconds.GetLength(0) != count + 1 || possible != null && possible.Count != count) return null;
        var left = new List<int>(count);
        for (var i = 0; i < count; i++)
            if (possible == null || possible[i]) left.Add(i);
        return left.Count == 0 ? null : Exact(left, (i, j) => seconds[i + 1, j]);
    }

    /// <summary>Length of the path from <paramref name="start"/> through <paramref name="order"/>.</summary>
    public static float Length(Vector3 start, IReadOnlyList<Vector3> points, IReadOnlyList<int> order)
    {
        var length = 0f;
        var at = start;
        foreach (var i in order)
        {
            length += Vector3.Distance(at, points[i]);
            at = points[i];
        }
        return length;
    }

    /// <summary>
    /// Rough seconds from one point to the next on a route: the shortest round through all its points (back to the first,
    /// as a run goes round again), per point, at <paramref name="speed"/> yalms a second, plus <paramref name="overhead"/>
    /// for taking off and landing.
    /// </summary>
    public static double HopSeconds(IReadOnlyList<Vector3> points, double speed = 20, double overhead = 4)
    {
        if (points.Count < 2 || speed <= 0) return overhead;
        var order = Order(points[0], points);
        var round = Length(points[0], points, order) + Vector3.Distance(points[order[^1]], points[0]);
        return round / points.Count / speed + overhead;
    }

    private static bool Contains(IReadOnlyCollection<int> set, int i)
    {
        if (set is ISet<int> s) return s.Contains(i);
        foreach (var x in set)
            if (x == i) return true;
        return false;
    }

    /// <summary>Held-Karp over the open path: best[mask, last] = shortest path from start through mask ending at last.</summary>
    private static int[]? Exact(List<int> left, Func<int, int, float> cost)
    {
        var n = left.Count;
        var full = (1 << n) - 1;
        var best = new float[1 << n, n];
        var from = new int[1 << n, n];
        for (var m = 0; m <= full; m++)
            for (var j = 0; j < n; j++)
                best[m, j] = float.PositiveInfinity;
        for (var j = 0; j < n; j++)
        {
            best[1 << j, j] = cost(-1, left[j]);
            from[1 << j, j] = -1;
        }
        for (var m = 1; m <= full; m++)
            for (var j = 0; j < n; j++)
            {
                if ((m & (1 << j)) == 0 || float.IsPositiveInfinity(best[m, j])) continue;
                for (var k = 0; k < n; k++)
                {
                    if ((m & (1 << k)) != 0) continue;
                    var next = m | (1 << k);
                    var d = best[m, j] + cost(left[j], left[k]);
                    if (d < best[next, k] - 1e-4f)
                    {
                        best[next, k] = d;
                        from[next, k] = j;
                    }
                }
            }
        var last = 0;
        for (var j = 1; j < n; j++)
            if (best[full, j] < best[full, last] - 1e-4f) last = j;
        if (!float.IsFinite(best[full, last])) return null;
        var order = new int[n];
        var mask = full;
        for (var pos = n - 1; pos >= 0; pos--)
        {
            order[pos] = left[last];
            var prev = from[mask, last];
            mask &= ~(1 << last);
            last = prev;
        }
        return order;
    }

    private static int[] NearestNeighbour(Vector3 start, IReadOnlyList<Vector3> points, List<int> left)
    {
        var rest = new List<int>(left);
        var order = new int[left.Count];
        var at = start;
        for (var pos = 0; pos < order.Length; pos++)
        {
            var bestAt = 0;
            for (var i = 1; i < rest.Count; i++)
                if (Vector3.DistanceSquared(at, points[rest[i]]) < Vector3.DistanceSquared(at, points[rest[bestAt]])) bestAt = i;
            order[pos] = rest[bestAt];
            at = points[rest[bestAt]];
            rest.RemoveAt(bestAt);
        }
        return order;
    }

    /// <summary>Reverses stretches of the open path while that shortens it (the start stays fixed, the end is free).</summary>
    private static int[] TwoOpt(Vector3 start, IReadOnlyList<Vector3> points, int[] order)
    {
        Vector3 P(int pos) => pos < 0 ? start : points[order[pos]];
        var n = order.Length;
        for (var improved = true; improved;)
        {
            improved = false;
            for (var i = 0; i < n - 1; i++)
                for (var j = i + 1; j < n; j++)
                {
                    // Edges (i-1, i) and (j, j+1) become (i-1, j) and (i, j+1); past the end there's no edge.
                    var before = Vector3.Distance(P(i - 1), P(i)) + (j + 1 < n ? Vector3.Distance(P(j), P(j + 1)) : 0);
                    var after = Vector3.Distance(P(i - 1), P(j)) + (j + 1 < n ? Vector3.Distance(P(i), P(j + 1)) : 0);
                    if (after >= before - 1e-3f) continue;
                    Array.Reverse(order, i, j - i + 1);
                    improved = true;
                }
        }
        return order;
    }
}
