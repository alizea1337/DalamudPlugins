using System;

namespace Provenance.Core.Logic.Nav.Ground.Search;

/// <summary>
/// A point of the ground seen from above, in double precision: the any-angle search decides sides and crossings by tiny differences, and a
/// zone reaches over a thousand yalms from its middle, where a single-precision number is good to a tenth of a millimetre only.
/// </summary>
internal readonly record struct Flat(double X, double Z)
{
    public static Flat operator +(Flat a, Flat b) => new(a.X + b.X, a.Z + b.Z);
    public static Flat operator -(Flat a, Flat b) => new(a.X - b.X, a.Z - b.Z);
    public static Flat operator *(Flat a, double by) => new(a.X * by, a.Z * by);

    public double Length => Math.Sqrt(X * X + Z * Z);

    /// <summary>The same direction, one yalm long.</summary>
    public Flat Unit => this * (1 / Length);

    /// <summary>Above 0 where <paramref name="b"/> lies to the left of <paramref name="a"/>, both seen as directions.</summary>
    public static double Cross(Flat a, Flat b) => a.X * b.Z - a.Z * b.X;

    public static double Dot(Flat a, Flat b) => a.X * b.X + a.Z * b.Z;

    public static double Distance(Flat a, Flat b) => (a - b).Length;

    /// <summary>Written out by hand: a record would print <see cref="Unit"/> too, which has a unit of its own, and so on.</summary>
    public override string ToString() => FormattableString.Invariant($"<{X}, {Z}>");

    public static Flat Lerp(Flat a, Flat b, double t) => new(a.X + (b.X - a.X) * t, a.Z + (b.Z - a.Z) * t);
}
