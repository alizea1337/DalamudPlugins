using System;
using System.Collections.Generic;
using System.Numerics;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// Whether a mount and its rider have room along a line, asked of the game's own collision with thin rays: the flight map's columns are
/// wide, so close to a rock or a wall it can't tell the room there is.
/// </summary>
internal static class BodyRoom
{
    /// <summary>Room to every side of the line, under the feet and over the head, in yalms (the plan's own lines keep about as much).</summary>
    private const float Side = 1f, Under = 0.5f, Over = 0.75f;
    /// <summary>The heights asked at: the feet and the head.</summary>
    private static readonly float[] Heights = [0f, 1.5f];
    private const int Ways = 8;

    /// <param name="feet">The way of the feet.</param>
    /// <param name="crossesSolid">Whether the straight line between two points goes through anything solid.</param>
    public static bool Clear(IReadOnlyList<Vector3> feet, Func<Vector3, Vector3, bool> crossesSolid)
    {
        // The body's outline drawn along every piece, which a few rays tell, then its width once a yalm: a wall beside the line is crossed only sideways.
        for (var i = 1; i < feet.Count; i++)
            if (!Outline(feet[i - 1], feet[i], crossesSolid)) return false;
        for (var i = 1; i < feet.Count; i++)
        {
            Vector3 from = feet[i - 1], along = feet[i] - from;
            var steps = Math.Max(1, (int)MathF.Ceiling(along.Length()));
            for (var step = 0; step <= steps; step++)
            {
                var at = from + along * step / steps;
                if (crossesSolid(at - Under * Vector3.UnitY, at + (Heights[^1] + Over) * Vector3.UnitY)) return false;
                foreach (var height in Heights)
                    for (var way = 0; way < Ways; way++)
                        if (crossesSolid(at + height * Vector3.UnitY, at + height * Vector3.UnitY + Out(way))) return false;
            }
        }
        return true;
    }

    /// <summary>Whether a mount's outline alone, drawn along a straight piece, meets nothing: for the ways a mount may stray from its line by.</summary>
    public static bool Outline(Vector3 from, Vector3 to, Func<Vector3, Vector3, bool> crossesSolid)
    {
        foreach (var height in Heights)
        {
            var up = height * Vector3.UnitY;
            if (crossesSolid(from + up, to + up)) return false;
            for (var way = 0; way < Ways; way++)
                if (crossesSolid(from + up + Out(way), to + up + Out(way))) return false;
        }
        return true;
    }

    /// <summary>
    /// Whether a mount set going from where it stands in the air has room whichever way it faces, were it carried along its nose while it comes
    /// round: its width along every half yalm it may be carried.
    /// </summary>
    public static bool RoomToComeRound(Vector3 from, Vector3 towards, Func<Vector3, Vector3, bool> crossesSolid)
    {
        var asked = from;
        return AirSwing.SetsOffClear(from, towards, (a, at) =>
        {
            if (Vector3.Distance(asked, at) < 0.5f) return true;
            asked = at;
            var (middle, beside) = (Heights[^1] / 2 * Vector3.UnitY, Side * Beside(a, at));
            return !crossesSolid(a + middle, at + middle) && !crossesSolid(a + middle + beside, at + middle + beside) && !crossesSolid(a + middle - beside, at + middle - beside);
        });
    }

    /// <summary>How deep under the line, and how close beside each other, the rays lie that tell there is nothing under it.</summary>
    private const float Deep = 1.4f, Apart = 0.15f;

    /// <summary>Whether nothing reaches up to a body's depth under a line, asked so densely that no rock's narrow tip passes between the rays.</summary>
    public static bool NothingUnder(Vector3 from, Vector3 to, Func<Vector3, Vector3, bool> crossesSolid)
    {
        var beside = Beside(from, to);
        for (var across = -Side; across <= Side + 1e-3f; across += Apart)
            if (crossesSolid(from + across * beside - Deep * Vector3.UnitY, to + across * beside - Deep * Vector3.UnitY)) return false;
        return true;
    }

    /// <summary>One yalm square to the way, level; upwards where it goes straight up.</summary>
    private static Vector3 Beside(Vector3 from, Vector3 to) => Vector3.Normalize(new Vector3(to.Z - from.Z, 1e-4f, from.X - to.X));

    private static Vector3 Out(int way) => Side * Heading.Direction(way * 2 * MathF.PI / Ways);
}
