using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>What is done to a flight's finished line before the mount flies it, every piece moved asked of the flight map again.</summary>
internal static class AirLine
{
    /// <summary>
    /// The line keeps this much more below whatever hangs over it than the flight map asks for, in yalms. The map's own margin there is
    /// the height of a rider, so on its bound a lintel or a branch brushes their head.
    /// </summary>
    private const float HeadRoom = 0.7f;
    private const float LeastMove = 0.1f;

    /// <summary>The corners either side of a piece close under something, let down where there is room below.</summary>
    /// <param name="pinned">Corners (by index) that stay where they are.</param>
    /// <param name="above">How far a straight piece could be lifted and still be free; null when that can't be told.</param>
    /// <param name="clear">Whether a straight piece lies in free air.</param>
    public static IReadOnlyList<Vector3> UnderCeilings(IReadOnlyList<Vector3> points, IReadOnlySet<int> pinned, Func<Vector3, Vector3, float?> above,
        Func<Vector3, Vector3, bool> clear)
    {
        Vector3[]? moved = null;
        for (var i = 1; i < points.Count; i++)
        {
            var line = moved ?? points;
            if (above(line[i - 1], line[i]) is not { } room || HeadRoom - room < LeastMove) continue;
            bool first = i - 1 > 0 && !pinned.Contains(i - 1), second = i < points.Count - 1 && !pinned.Contains(i);
            foreach (var (a, b) in Lowered(line[i - 1], line[i], first, second, HeadRoom - room))
            {
                if (!clear(a, b) || a != line[i - 1] && !clear(line[i - 2], a) || b != line[i] && !clear(b, line[i + 1])) continue;
                moved ??= [.. points];
                (moved[i - 1], moved[i]) = (a, b);
                break;
            }
        }
        return moved ?? points;
    }

    /// <summary>A piece let down at both ends, or at the one that can be, from all it needs to a quarter of it.</summary>
    private static IEnumerable<(Vector3 A, Vector3 B)> Lowered(Vector3 a, Vector3 b, bool first, bool second, float need)
    {
        foreach (var share in new[] { 1f, 0.5f, 0.25f })
        {
            var down = need * share * Vector3.UnitY;
            if (first && second) yield return (a - down, b - down);
            if (first) yield return (a - down, b);
            if (second) yield return (a, b - down);
        }
    }

    /// <summary>A line pulled straighter keeps this much more free air beside and over it than the flight map asks for, in yalms.</summary>
    private const float SideRoom = 0.75f;
    /// <summary>What a turn is worth against length, in yalms per radian: about the circle a mount turns on.</summary>
    private const float TurnWorth = 5f;
    /// <summary>A change that saves less than this isn't made, in yalms.</summary>
    private const float LeastSaved = 0.1f, LeastSavedByBend = 1f;
    private const int Rounds = 12;
    /// <summary>A changed piece climbs or falls no steeper than this (the share of its length that is height), or than what it replaces.</summary>
    internal const float Steepest = 0.5f;
    private static readonly float[] Shares = [1f, 0.5f, 0.25f, 0.125f];

    /// <summary>
    /// The flight map's line pulled straighter: its corners come from a grid, so a way straight over a hill has more of them than it needs.
    /// A corner is left out, or drawn towards the middle of its neighbours, and at last one bend is tried instead of them all, wherever that
    /// makes the way shorter with less turning and leaves <see cref="SideRoom"/> beside every piece changed. What doesn't fit stays as found.
    /// </summary>
    /// <param name="clear">Whether a straight piece lies in free air.</param>
    /// <param name="leaves">Whether the mount can set off along a first piece that ends there (where it really hangs after the take-off).</param>
    public static IReadOnlyList<Vector3> Straighten(IReadOnlyList<Vector3> points, Func<Vector3, Vector3, bool> clear, Func<Vector3, bool>? leaves = null)
    {
        if (points.Count < 3) return points;
        var way = new List<Vector3>(points);
        for (var round = 0; round < Rounds && way.Count > 2; round++)
        {
            var before = Cost(way);
            for (var i = way.Count - 2; i > 0; i--)
            {
                if (i >= way.Count - 1) continue;
                if (Try(way, i, 1, null)) continue;
                // Over an edge and back to a landing just behind it: straight to over the landing instead, as high as the edge asks for.
                if (i + 2 < way.Count && TurnsBack(way, i) && Try(way, i, 2, way[i + 1] with { Y = MathF.Max(way[i - 1].Y, way[i].Y) })) continue;
                var (at, middle) = (way[i], (way[i - 1] + way[i + 1]) / 2);
                foreach (var share in Shares)
                    if (Try(way, i, 1, Vector3.Lerp(at, middle, share))) break;
            }
            if (before - Cost(way) < LeastSaved) break;
        }
        if (way.Count > 3) OneBend(way);
        return way.Count == points.Count && way.TrueForAll(p => points.Contains(p)) ? points : way;

        // The corners from first on (count of them) replaced by one, or by none, where that is worth it and fits.
        bool Try(List<Vector3> line, int first, int count, Vector3? corner, float least = LeastSaved)
        {
            var changed = new List<Vector3>(line.Take(first));
            if (corner is { } at) changed.Add(at);
            changed.AddRange(line.Skip(first + count));
            if (Cost(line) - Cost(changed) < least) return false;
            var steepest = Steepest;
            for (var i = first; i <= first + count; i++) steepest = MathF.Max(steepest, Steepness(line[i - 1], line[i]));
            // Past a corner that turns it back, free air is enough: the mount would stop there and go back the way it came.
            var turnsBack = (corner == null || count == 2) && TurnsBack(line, first);
            for (var i = first; i <= (corner != null ? first + 1 : first); i++)
            {
                var (a, b) = (changed[i - 1], changed[i]);
                if (Steepness(a, b) > steepest + 1e-3f || !(turnsBack ? clear(a, b) : Roomy(a, b, i - 1 == 0, i == changed.Count - 1))
                    || i == 1 && leaves?.Invoke(b) == false) return false;
            }
            line.Clear();
            line.AddRange(changed);
            return true;
        }

        void OneBend(List<Vector3> line)
        {
            var (a, b) = (line[0], line[^1]);
            var top = line.Max(p => p.Y);
            List<Vector3>? best = null;
            for (var step = 1; step <= 9; step++)
            {
                var trial = new List<Vector3>(line);
                if (Try(trial, 1, line.Count - 2, Vector3.Lerp(a, b, step / 10f) with { Y = top }, LeastSavedByBend) && (best == null || Cost(trial) < Cost(best)))
                    best = trial;
            }
            if (best == null) return;
            line.Clear();
            line.AddRange(best);
        }

        // Free, and free beside and over it too (narrowing to nothing at the line's own ends, which lie where they lie).
        bool Roomy(Vector3 a, Vector3 b, bool atStart, bool atEnd)
        {
            if (!clear(a, b)) return false;
            var side = Vector3.Cross(b - a, Vector3.UnitY);
            side = side.LengthSquared() < 1e-6f ? Vector3.UnitX : Vector3.Normalize(side);
            foreach (var off in new[] { side * SideRoom, -side * SideRoom, Vector3.UnitY * SideRoom })
                if (!clear(atStart ? a : a + off, atEnd ? b : b + off)) return false;
            return true;
        }
    }

    private static bool TurnsBack(IReadOnlyList<Vector3> line, int at) => Vector3.Dot(line[at] - line[at - 1], line[at + 1] - line[at]) < 0;

    internal static float Steepness(Vector3 a, Vector3 b) => MathF.Abs(b.Y - a.Y) / MathF.Max(Vector3.Distance(a, b), 1e-3f);

    /// <summary>A line's length and its turning, the turning as <see cref="TurnWorth"/> says.</summary>
    internal static float Cost(IReadOnlyList<Vector3> line)
    {
        var cost = 0f;
        for (var i = 1; i < line.Count; i++)
        {
            var piece = line[i] - line[i - 1];
            cost += piece.Length();
            if (i < 2 || piece.LengthSquared() < 1e-6f || line[i - 1] == line[i - 2]) continue;
            cost += TurnWorth * MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(line[i - 1] - line[i - 2]), Vector3.Normalize(piece)), -1f, 1f));
        }
        return cost;
    }
}
