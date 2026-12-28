using System;
using System.Collections.Generic;
using System.Numerics;
using Provenance.Core.Logic.Nav.Move;

namespace Provenance.Core.Logic.Nav.Links;

/// <summary>
/// The space of one of the game's trigger ranges (a zone exit, a map range), turned and sized as placed: a unit shape (from -1 to 1 along
/// each of its own axes) under <paramref name="World"/>. A shape that is no ball or cylinder counts as its box.
/// </summary>
public readonly record struct TriggerRange(PieceShape Shape, Matrix4x4 World)
{
    public Vector3 Middle => World.Translation;

    /// <summary>Its full lengths along its own axes.</summary>
    public Vector3 Size => 2 * new Vector3(new Vector3(World.M11, World.M12, World.M13).Length(), new Vector3(World.M21, World.M22, World.M23).Length(),
        new Vector3(World.M31, World.M32, World.M33).Length());

    public bool Contains(Vector3 at) => Meets(at, at);

    /// <summary>Whether the straight line from <paramref name="from"/> to <paramref name="to"/> has a point inside, both ends included.</summary>
    public bool Meets(Vector3 from, Vector3 to)
    {
        if (!Matrix4x4.Invert(World, out var inverse)) return false; // flat: it holds nothing
        var a = Vector3.Transform(from, inverse);
        var along = Vector3.Transform(to, inverse) - a;
        float start = 0, end = 1;
        bool Between(float at, float step)
        {
            if (MathF.Abs(step) < 1e-9f) return MathF.Abs(at) <= 1;
            var (enter, leave) = ((-1 - at) / step, (1 - at) / step);
            if (enter > leave) (enter, leave) = (leave, enter);
            start = MathF.Max(start, enter);
            end = MathF.Min(end, leave);
            return start <= end;
        }
        // The part of the line nearest the middle (of a cylinder: its axis) lies within one radius of it.
        bool Round(Vector3 across)
        {
            var from0 = a * across;
            var step = along * across;
            var at = step.LengthSquared() > 0 ? Math.Clamp(-Vector3.Dot(from0, step) / step.LengthSquared(), start, end) : start;
            return (from0 + step * at).LengthSquared() <= 1;
        }
        return Shape switch
        {
            PieceShape.Sphere => Round(Vector3.One),
            PieceShape.Cylinder => Between(a.Y, along.Y) && Round(new Vector3(1, 0, 1)),
            _ => Between(a.X, along.X) && Between(a.Y, along.Y) && Between(a.Z, along.Z),
        };
    }
}

/// <summary>A zone exit as the game has it now: its kind (1 a zone line), the zone it leads to, its space, and whether it is on.</summary>
public readonly record struct ZoneExit(int Kind, uint To, TriggerRange Space, bool Active)
{
    /// <summary>
    /// The first active exit a way enters, and the leg it does so on; null when it enters none. A leg taken by a link (a lift, a ferry)
    /// isn't moved along, so its line means nothing.
    /// </summary>
    public static (int Leg, ZoneExit Exit)? Entered(IReadOnlyList<TripLeg> legs, IReadOnlyList<ZoneExit> exits)
    {
        for (var l = 0; l < legs.Count; l++)
        {
            if (legs[l].Kind == LegKind.Link) continue;
            var points = legs[l].Points;
            for (var i = 0; i < points.Count; i++)
                foreach (var exit in exits)
                    if (exit.Active && exit.Space.Meets(points[Math.Max(0, i - 1)], points[i])) return (l, exit);
        }
        return null;
    }
}
