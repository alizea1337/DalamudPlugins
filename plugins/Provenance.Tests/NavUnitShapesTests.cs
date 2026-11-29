using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Nav;
using Xunit;

namespace Provenance.Tests;

public class NavUnitShapesTests
{
    public static IEnumerable<object[]> Solids => new[]
    {
        new object[] { "box", UnitShapes.Box },
        new object[] { "sphere", UnitShapes.Sphere },
        new object[] { "cylinder", UnitShapes.Cylinder },
    };

    private static void Close(Vector3 expected, Vector3 actual)
        => Assert.True((expected - actual).Length() < 1e-5f, $"expected {expected}, got {actual}");

    private static Vector3 Corner(ColliderMesh mesh, int triangle, int corner) => mesh.Vertices[mesh.Indices[triangle * 3 + corner]];

    [Theory]
    [MemberData(nameof(Solids))]
    public void ASolidFillsTheCubeFromMinusOneToOne(string name, ColliderMesh mesh)
    {
        Assert.NotEmpty(name);
        Close(new Vector3(-1), mesh.Bounds.Min);
        Close(new Vector3(1), mesh.Bounds.Max);
        Assert.All(mesh.Materials, m => Assert.Equal(0UL, m)); // the placement gives the material
        Assert.Equal(ZoneScene.ContentHash(mesh.Vertices, mesh.Indices, mesh.Materials), mesh.Hash);
    }

    [Theory]
    [MemberData(nameof(Solids))]
    public void ASolidIsClosedAndFacesOutEverywhere(string name, ColliderMesh mesh)
    {
        // Closed: every edge is shared by exactly two triangles, which run along it in opposite directions.
        var edges = new Dictionary<(int, int), int>();
        for (var t = 0; t < mesh.TriangleCount; t++)
            for (var c = 0; c < 3; c++)
            {
                var edge = (mesh.Indices[t * 3 + c], mesh.Indices[t * 3 + (c + 1) % 3]);
                Assert.NotEqual(edge.Item1, edge.Item2);
                edges[edge] = edges.GetValueOrDefault(edge) + 1;
            }
        Assert.All(edges, e => Assert.True(e.Value == 1 && edges.GetValueOrDefault((e.Key.Item2, e.Key.Item1)) == 1, $"{name}: edge {e.Key} is not shared by two triangles"));

        // Facing out: the shape is round the origin, so each triangle faces away from it.
        for (var t = 0; t < mesh.TriangleCount; t++)
        {
            Vector3 a = Corner(mesh, t, 0), b = Corner(mesh, t, 1), c = Corner(mesh, t, 2);
            var facing = Vector3.Cross(b - a, c - a);
            Assert.True(facing.Length() > 1e-6f, $"{name}: triangle {t} has no area");
            Assert.True(Vector3.Dot(facing, (a + b + c) / 3) > 0, $"{name}: triangle {t} faces inwards");
        }
    }

    [Fact]
    public void TheBoxHasTwelveTrianglesOnEightCorners()
    {
        Assert.Equal(12, UnitShapes.Box.TriangleCount);
        Assert.Equal(8, UnitShapes.Box.Vertices.Length);
        Assert.All(UnitShapes.Box.Vertices, v => Assert.Equal(new Vector3(1), Vector3.Abs(v)));
    }

    [Fact]
    public void TheSpheresPointsLieOnTheBall()
    {
        Assert.All(UnitShapes.Sphere.Vertices, v => Assert.Equal(1f, v.Length(), 5));
        Assert.Contains(UnitShapes.Sphere.Vertices, v => (v - Vector3.UnitY).Length() < 1e-6f);
        Assert.Contains(UnitShapes.Sphere.Vertices, v => (v + Vector3.UnitY).Length() < 1e-6f);
    }

    [Fact]
    public void TheCylinderStandsAlongYWithFlatEnds()
    {
        var mesh = UnitShapes.Cylinder;
        // Every point is on the top or the bottom, either on the rim or in the middle of the end.
        Assert.All(mesh.Vertices, v =>
        {
            Assert.Equal(1f, MathF.Abs(v.Y), 5);
            var fromAxis = new Vector2(v.X, v.Z).Length();
            Assert.True(MathF.Abs(fromAxis - 1) < 1e-5f || fromAxis < 1e-6f);
        });
        Assert.Equal(UnitShapes.Sides * 4, mesh.TriangleCount);
        // The ends face straight up and down.
        var ends = Enumerable.Range(0, mesh.TriangleCount)
            .Select(t => Vector3.Normalize(Vector3.Cross(Corner(mesh, t, 1) - Corner(mesh, t, 0), Corner(mesh, t, 2) - Corner(mesh, t, 0))))
            .Where(n => MathF.Abs(n.Y) > 0.5f).ToList();
        Assert.Equal(UnitShapes.Sides * 2, ends.Count);
        Assert.All(ends, n => Assert.Equal(1f, MathF.Abs(n.Y), 5));
    }

    [Fact]
    public void ThePlaneFacesPlusZAndTheTwoSidedOneBothWays()
    {
        var plane = UnitShapes.Plane;
        Close(new Vector3(-1, -1, 0), plane.Bounds.Min);
        Close(new Vector3(1, 1, 0), plane.Bounds.Max);
        Assert.Equal(2, plane.TriangleCount);
        for (var t = 0; t < 2; t++)
            Close(Vector3.UnitZ, Vector3.Normalize(Vector3.Cross(Corner(plane, t, 1) - Corner(plane, t, 0), Corner(plane, t, 2) - Corner(plane, t, 0))));

        var both = UnitShapes.PlaneTwoSided;
        Assert.Equal(4, both.TriangleCount);
        Assert.Equal(plane.Bounds, both.Bounds);
        var facings = Enumerable.Range(0, 4)
            .Select(t => Vector3.Normalize(Vector3.Cross(Corner(both, t, 1) - Corner(both, t, 0), Corner(both, t, 2) - Corner(both, t, 0))).Z)
            .OrderBy(z => z).ToArray();
        Assert.Equal(new[] { -1f, -1f, 1f, 1f }, facings);
    }

    [Fact]
    public void AShapeIsMadeOnceAndShared()
    {
        Assert.Same(UnitShapes.Box, UnitShapes.Box);
        Assert.Same(UnitShapes.Cylinder, UnitShapes.Cylinder);
        Assert.NotEqual(UnitShapes.Box.Hash, UnitShapes.Cylinder.Hash);
        Assert.NotEqual(UnitShapes.Plane.Hash, UnitShapes.PlaneTwoSided.Hash);
    }

    [Fact]
    public void APlacedBoxIsJustTheShapeWithATransform()
    {
        var builder = new ZoneScene.Builder();
        builder.Place(builder.Mesh(UnitShapes.Box), Matrix4x4.CreateScale(3, 0.5f, 2) * Matrix4x4.CreateTranslation(0, 10, 0),
            key: 0x4C95E8, materialId: 0x6011, materialMask: ulong.MaxValue, origin: ColliderOrigin.Invisible);
        var scene = builder.Build();
        Assert.Equal(new Box3(new Vector3(-3, 9.5f, -2), new Vector3(3, 10.5f, 2)), scene.Instances[0].Bounds);
        var materials = new HashSet<ulong>();
        scene.Triangles(0, (in Vector3 a, in Vector3 b, in Vector3 c, ulong material) => materials.Add(material));
        Assert.Equal(new[] { 0x6011UL }, materials);
        Assert.Equal(0x4C95E8UL, scene.Instances[0].Key);
    }
}
