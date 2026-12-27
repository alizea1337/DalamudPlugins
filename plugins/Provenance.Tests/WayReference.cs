using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Nav.Ground;

namespace Provenance.Tests;

/// <summary>
/// The shortest way over a flat map's polygons found another way than any search of the plugin does: the polygons' common outline (every
/// edge no other polygon lies against, by place alone, so nothing of Detour's links goes in), its inward corners, and Dijkstra over all
/// pairs of corners that see each other. Slow and for one floor only.
/// </summary>
internal sealed class WayReference
{
    internal readonly record struct P(double X, double Z)
    {
        public static P operator +(P a, P b) => new(a.X + b.X, a.Z + b.Z);
        public static P operator -(P a, P b) => new(a.X - b.X, a.Z - b.Z);
        public static P operator *(P a, double k) => new(a.X * k, a.Z * k);
        public double Length => Math.Sqrt(X * X + Z * Z);
        public P Unit => this * (1 / Length);
    }

    private static double Cross(P a, P b) => a.X * b.Z - a.Z * b.X;
    private static double Dot(P a, P b) => a.X * b.X + a.Z * b.Z;

    /// <summary>A corner stands this far off the outline while lines of sight are tested, so that touching it is not crossing it.</summary>
    private const double Off = 0.002;

    private readonly List<P[]> polygons = new();
    private readonly List<(P A, P B)> outline = new();
    private readonly List<(P On, P Beside)> corners = new();
    private readonly List<(int To, double Length)>[] seen;

    public WayReference(GroundMap map, Func<float, bool>? floor = null)
    {
        foreach (var coord in map.Tiles())
            map.Tile(coord)!.Polygons((c, _) =>
            {
                if (floor != null && !floor(c[0].Y)) return;
                var ring = new P[c.Length];
                for (var i = 0; i < c.Length; i++) ring[i] = new(Grid(c[i].X), Grid(c[i].Z));
                var area = ring.Select((p, i) => Cross(p, ring[(i + 1) % ring.Length])).Sum();
                if (area < 0) Array.Reverse(ring);
                polygons.Add(ring);
            });
        Trace();
        FindCorners();
        seen = corners.Select(_ => new List<(int, double)>()).ToArray();
        for (var i = 0; i < corners.Count; i++)
            for (var j = i + 1; j < corners.Count; j++)
                if (Clear(corners[i].Beside, corners[j].Beside))
                {
                    var length = (corners[i].On - corners[j].On).Length;
                    seen[i].Add((j, length));
                    seen[j].Add((i, length));
                }
    }

    public int Corners => corners.Count;

    private static double Grid(float v) => Math.Round(v / 0.05) * 0.05;

    /// <summary>Every edge less the stretches where another polygon's edge runs along it the other way.</summary>
    private void Trace()
    {
        var edges = polygons.SelectMany(r => r.Select((p, i) => (A: p, B: r[(i + 1) % r.Length]))).ToArray();
        foreach (var (a, b) in edges)
        {
            var whole = (b - a).Length;
            var e = (b - a).Unit;
            var covered = new List<(double Lo, double Hi)>();
            foreach (var (c, d) in edges)
            {
                if (Dot(d - c, e) >= 0 || Math.Abs(Cross(e, c - a)) > 1e-6 || Math.Abs(Cross(e, d - a)) > 1e-6) continue;
                double lo = Math.Max(0, Dot(d - a, e)), hi = Math.Min(whole, Dot(c - a, e));
                if (hi > lo + 1e-6) covered.Add((lo, hi));
            }
            covered.Sort();
            double done = 0;
            foreach (var (lo, hi) in covered)
            {
                if (lo > done + 1e-6) outline.Add((a + e * done, a + e * lo));
                done = Math.Max(done, hi);
            }
            if (done < whole - 1e-6) outline.Add((a + e * done, b));
        }
    }

    private static (long, long) Key(P p) => ((long)Math.Round(p.X * 1000), (long)Math.Round(p.Z * 1000));

    /// <summary>Where the ground on the outline's left is more than a half turn wide.</summary>
    private void FindCorners()
    {
        var leaving = outline.ToLookup(x => Key(x.A), x => x.B);
        foreach (var (a, v) in outline)
        {
            var back = (a - v).Unit;
            var least = double.PositiveInfinity;
            P on = default;
            foreach (var b in leaving[Key(v)])
            {
                var way = (b - v).Unit;
                var angle = Math.Atan2(Cross(way, back), Dot(way, back));
                if (angle <= 1e-9) angle += 2 * Math.PI;
                if (angle < least) (least, on) = (angle, way);
            }
            if (!double.IsFinite(least) || least <= Math.PI + 1e-6) continue;
            var (sin, cos) = Math.SinCos(least / 2);
            corners.Add((v, v + new P(on.X * cos - on.Z * sin, on.X * sin + on.Z * cos) * Off));
        }
    }

    private bool Clear(P a, P b)
    {
        foreach (var (c, d) in outline)
        {
            double s1 = Cross(b - a, c - a), s2 = Cross(b - a, d - a), s3 = Cross(d - c, a - c), s4 = Cross(d - c, b - c);
            if (s1 * s2 <= 0 && s3 * s4 <= 0 && !(s1 == 0 && s2 == 0)) return false;
        }
        return true;
    }

    /// <summary>The length of the shortest way between two points inside the outline; null when there is none.</summary>
    public double? Shortest(Vector3 from, Vector3 to)
    {
        P start = new(from.X, from.Z), goal = new(to.X, to.Z);
        if (Clear(start, goal)) return (goal - start).Length;
        var best = corners.Select(c => Clear(start, c.Beside) ? (c.On - start).Length : double.PositiveInfinity).ToArray();
        var done = new bool[corners.Count];
        double? found = null;
        while (true)
        {
            var at = -1;
            for (var i = 0; i < best.Length; i++) if (!done[i] && double.IsFinite(best[i]) && (at < 0 || best[i] < best[at])) at = i;
            if (at < 0 || found <= best[at]) return found;
            done[at] = true;
            if (Clear(corners[at].Beside, goal)) found = Math.Min(found ?? double.PositiveInfinity, best[at] + (goal - corners[at].On).Length);
            foreach (var (next, length) in seen[at]) best[next] = Math.Min(best[next], best[at] + length);
        }
    }

    /// <summary>A point well inside one of the polygons.</summary>
    public Vector3 Draw(Random random)
    {
        var ring = polygons[random.Next(polygons.Count)];
        var weights = ring.Select(_ => 0.05 + random.NextDouble()).ToArray();
        var sum = weights.Sum();
        var p = ring.Select((c, i) => c * (weights[i] / sum)).Aggregate((a, b) => a + b);
        return new((float)p.X, 0.1f, (float)p.Z);
    }

    /// <summary>How far a point lies off all the polygons (0 on one).</summary>
    public double Outside(P p)
        => polygons.Min(ring => ring.Select((a, i) => Math.Max(0, -Cross((ring[(i + 1) % ring.Length] - a).Unit, p - a))).Max());

    /// <summary>The most any point of a line lies off the polygons, looked at every tenth of a yalm.</summary>
    public double MostOutside(IReadOnlyList<Vector3> line)
    {
        var most = 0.0;
        for (var i = 1; i < line.Count; i++)
        {
            P a = new(line[i - 1].X, line[i - 1].Z), b = new(line[i].X, line[i].Z);
            var steps = Math.Max(1, (int)((b - a).Length / 0.1));
            for (var k = 0; k <= steps; k++) most = Math.Max(most, Outside(a + (b - a) * ((double)k / steps)));
        }
        return most;
    }
}
