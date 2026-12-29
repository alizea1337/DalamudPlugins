using System;
using System.Collections.Generic;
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
}
