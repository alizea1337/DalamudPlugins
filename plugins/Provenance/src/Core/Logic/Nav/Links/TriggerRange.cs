using System;
using System.Collections.Generic;
using System.Linq;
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

    /// <summary>The same space reaching <paramref name="by"/> yalms further out on every side; one that is flat still holds nothing.</summary>
    public TriggerRange Grown(float by)
    {
        var half = Size / 2;
        if (MathF.Min(half.X, MathF.Min(half.Y, half.Z)) < 1e-3f) return this;
        return this with { World = Matrix4x4.CreateScale(Vector3.One + new Vector3(by) / half) * World };
    }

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
    /// The shipped table of zone lines has this one too, at the same place and to the same zone (<see cref="Compared"/>): the game's box is
    /// read right. One that isn't listed may be read wrong, or be no line at all.
    /// </summary>
    public bool Listed { get; init; }

    /// <summary>The middle of a listed exit lies at most this far from the table's.</summary>
    private const float SameMiddle = 2f;

    /// <summary>
    /// The exits read in <paramref name="zone"/> against the shipped table (<see cref="Listed"/>). A box that holds a spot where characters
    /// coming into the zone are set down is read too large, or isn't what it looks like: they would be taken straight out again. Those that lead
    /// back into the zone itself are left out: nobody leaves by them.
    /// </summary>
    public static List<ZoneExit> Compared(IEnumerable<ZoneExit> exits, uint zone, ZoneBorders lines)
        => [.. exits.Where(e => e.To != zone).Select(e => e with
        {
            Listed = lines.From(zone).Any(l => l.To == e.To && Vector3.Distance(l.At, e.Space.Middle) <= SameMiddle)
                && !lines.Into(zone).Any(l => e.Space.Contains(l.Arrival)),
        })];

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
