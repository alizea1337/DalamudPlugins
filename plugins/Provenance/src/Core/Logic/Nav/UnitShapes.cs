using System;
using System.Collections.Generic;
using System.Numerics;

namespace Provenance.Core.Logic.Nav;

/// <summary>
/// The game's simple colliders (box, ball, cylinder, flat sheet) as meshes of size one, so that a placed box is a
/// mesh with a transform like everything else. Sizes as the game defines them: each fills the cube from -1 to 1;
/// the cylinder stands along Y; the sheet lies in the X/Y plane and faces +Z. Triangles face outwards (counter-clockwise
/// seen from outside) and carry material 0: the placement gives the material.
/// </summary>
public static class UnitShapes
{
    /// <summary>Sides of the round shapes. The game's own are true curves; sixteen flat sides stay within 2% of them.</summary>
    public const int Sides = 16;

    private static readonly Lazy<ColliderMesh> box = new(MakeBox);
    private static readonly Lazy<ColliderMesh> sphere = new(MakeSphere);
    private static readonly Lazy<ColliderMesh> cylinder = new(MakeCylinder);
    private static readonly Lazy<ColliderMesh> plane = new(() => MakePlane(false));
    private static readonly Lazy<ColliderMesh> planeTwoSided = new(() => MakePlane(true));

    /// <summary>The cube from -1 to 1.</summary>
    public static ColliderMesh Box => box.Value;
    /// <summary>The ball of radius 1 round the origin.</summary>
    public static ColliderMesh Sphere => sphere.Value;
    /// <summary>Radius 1 round the Y axis, from Y -1 to 1, closed at both ends.</summary>
    public static ColliderMesh Cylinder => cylinder.Value;
    /// <summary>The square from -1 to 1 in X and Y at Z 0, solid from the +Z side only.</summary>
    public static ColliderMesh Plane => plane.Value;
    /// <summary>The same square, solid from both sides.</summary>
    public static ColliderMesh PlaneTwoSided => planeTwoSided.Value;

    private static ColliderMesh Mesh(List<Vector3> vertices, List<int> indices)
    {
        var v = vertices.ToArray();
        var i = indices.ToArray();
        var m = new ulong[i.Length / 3];
        return new ColliderMesh(v, i, m, ZoneScene.ContentHash(v, i, m));
    }

    private static ColliderMesh MakeBox()
    {
        var v = new List<Vector3>(8);
        for (var n = 0; n < 8; n++) v.Add(new Vector3((n & 1) == 0 ? -1 : 1, (n & 2) == 0 ? -1 : 1, (n & 4) == 0 ? -1 : 1));
        var i = new List<int>
        {
            0, 1, 5, 0, 5, 4, // bottom (-Y)
            2, 6, 7, 2, 7, 3, // top (+Y)
            0, 2, 3, 0, 3, 1, // -Z
            4, 5, 7, 4, 7, 6, // +Z
            0, 4, 6, 0, 6, 2, // -X
            1, 3, 7, 1, 7, 5, // +X
        };
        return Mesh(v, i);
    }

    private static ColliderMesh MakeSphere()
    {
        const int rings = Sides / 2;
        var v = new List<Vector3> { new(0, 1, 0) };
        for (var r = 1; r < rings; r++)
        {
            var (sin, cos) = MathF.SinCos(MathF.PI * r / rings);
            for (var s = 0; s < Sides; s++)
            {
                var (z, x) = MathF.SinCos(MathF.Tau * s / Sides);
                v.Add(new Vector3(x * sin, cos, z * sin));
            }
        }
        v.Add(new Vector3(0, -1, 0));
        var bottom = v.Count - 1;

        var i = new List<int>();
        int At(int ring, int side) => 1 + (ring - 1) * Sides + side % Sides;
        for (var s = 0; s < Sides; s++)
        {
            i.AddRange(new[] { 0, At(1, s + 1), At(1, s) });
            for (var r = 1; r < rings - 1; r++)
            {
                i.AddRange(new[] { At(r, s), At(r, s + 1), At(r + 1, s + 1) });
                i.AddRange(new[] { At(r, s), At(r + 1, s + 1), At(r + 1, s) });
            }
            i.AddRange(new[] { bottom, At(rings - 1, s), At(rings - 1, s + 1) });
        }
        return Mesh(v, i);
    }

    private static ColliderMesh MakeCylinder()
    {
        var v = new List<Vector3>();
        for (var s = 0; s < Sides; s++)
        {
            var (z, x) = MathF.SinCos(MathF.Tau * s / Sides);
            v.Add(new Vector3(x, 1, z));
            v.Add(new Vector3(x, -1, z));
        }
        v.Add(new Vector3(0, 1, 0));
        v.Add(new Vector3(0, -1, 0));
        int top = Sides * 2, bottom = top + 1;

        var i = new List<int>();
        for (var s = 0; s < Sides; s++)
        {
            int a = s * 2, b = (s + 1) % Sides * 2; // upper points of this side; the lower ones follow them
            i.AddRange(new[] { a, b, b + 1 });
            i.AddRange(new[] { a, b + 1, a + 1 });
            i.AddRange(new[] { top, b, a });
            i.AddRange(new[] { bottom, a + 1, b + 1 });
        }
        return Mesh(v, i);
    }

    private static ColliderMesh MakePlane(bool twoSided)
    {
        var v = new List<Vector3> { new(-1, -1, 0), new(1, -1, 0), new(1, 1, 0), new(-1, 1, 0) };
        var i = new List<int> { 0, 1, 2, 0, 2, 3 };
        if (twoSided) i.AddRange(new[] { 0, 2, 1, 0, 3, 2 });
        return Mesh(v, i);
    }
}
