using System;
using System.Numerics;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// Headings as the game counts a character's rotation: radians, 0 facing +Z, a quarter turn (π/2) facing +X. The
/// movement input is a direction seen from a reference heading: "forward" along it, "left" a quarter turn towards +X
/// from it (facing +Z, +X is on the character's left).
/// </summary>
public static class Heading
{
    /// <summary>The heading of a direction on the ground (its height is ignored).</summary>
    public static float Of(Vector3 direction) => MathF.Atan2(direction.X, direction.Z);

    /// <summary>The angle of a direction above the ground: positive climbs.</summary>
    public static float Pitch(Vector3 direction)
        => MathF.Atan2(direction.Y, MathF.Sqrt(direction.X * direction.X + direction.Z * direction.Z));

    /// <summary>An angle brought into (-π, π].</summary>
    public static float Wrap(float angle)
    {
        var a = MathF.IEEERemainder(angle, MathF.Tau);
        return a <= -MathF.PI ? a + MathF.Tau : a;
    }

    /// <summary>The unit direction on the ground of a heading.</summary>
    public static Vector3 Direction(float heading) => new(MathF.Sin(heading), 0, MathF.Cos(heading));

    /// <summary>The unit direction of a heading and pitch in flight.</summary>
    public static Vector3 Direction(float heading, float pitch)
        => Direction(heading) * MathF.Cos(pitch) + Vector3.UnitY * MathF.Sin(pitch);

    /// <summary>The game's movement input (left, forward) that goes towards <paramref name="desired"/> seen from <paramref name="reference"/>.</summary>
    public static (float Left, float Forward) Input(float desired, float reference)
    {
        var d = Wrap(desired - reference);
        return (MathF.Sin(d), MathF.Cos(d));
    }
}
