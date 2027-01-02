using System;
using System.Numerics;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// A space a trip may come down anywhere in (<see cref="TripRequest.LandIn"/>): a box or an upright cylinder turned by
/// <see cref="Yaw"/> about the vertical. <see cref="Half"/> is the half size on each axis.
/// </summary>
public readonly record struct LandingArea(Vector3 Centre, Vector3 Half, float Yaw, bool Cylinder)
{
    public Vector3 ToLocal(Vector3 world)
    {
        var o = world - Centre;
        var (s, c) = MathF.SinCos(Yaw);
        return new Vector3(o.X * c - o.Z * s, o.Y, o.X * s + o.Z * c);
    }

    public Vector3 ToWorld(Vector3 local)
    {
        var (s, c) = MathF.SinCos(Yaw);
        return new Vector3(Centre.X + local.X * c + local.Z * s, Centre.Y + local.Y, Centre.Z - local.X * s + local.Z * c);
    }

    public float Narrowest => MathF.Min(Half.X, Half.Z);

    /// <summary>How far inside the side walls the point is, in yalms (negative outside).</summary>
    public float HorizontalMargin(Vector3 world)
    {
        var l = ToLocal(world);
        if (!Cylinder) return MathF.Min(Half.X - MathF.Abs(l.X), Half.Z - MathF.Abs(l.Z));
        var x = l.X / Half.X;
        var z = l.Z / Half.Z;
        return (1f - MathF.Sqrt(x * x + z * z)) * Narrowest;
    }

    public float VerticalMargin(Vector3 world) => Half.Y - MathF.Abs(world.Y - Centre.Y);

    public bool Contains(Vector3 world) => HorizontalMargin(world) >= 0 && VerticalMargin(world) >= 0;

    /// <summary>The feet may read this far over or under the area and still be down in it, in yalms.</summary>
    private const float FeetSlack = 0.3f;

    /// <summary>Whether a character standing there has come down in the area: what the trip and whoever asked for it both go by.</summary>
    public bool Holds(Vector3 feet) => HorizontalMargin(feet) >= 0 && VerticalMargin(feet) >= -FeetSlack;
}
