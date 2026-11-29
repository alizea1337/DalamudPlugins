using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Nav;
using Xunit;

namespace Provenance.Tests;

public class NavZoneSceneTests
{
    private readonly record struct Placed(Vector3 A, Vector3 B, Vector3 C, ulong Material)
    {
        public Vector3 Facing => Vector3.Normalize(Vector3.Cross(B - A, C - A));
    }

    private static List<Placed> Collect(Action<TriangleSink> run)
    {
        var all = new List<Placed>();
        run((in Vector3 a, in Vector3 b, in Vector3 c, ulong material) => all.Add(new Placed(a, b, c, material)));
        return all;
    }

    /// <summary>A flat triangle at height 0 that faces up, one yalm along X and Z.</summary>
    private static readonly Vector3[] Flat = { new(0, 0, 0), new(0, 0, 1), new(1, 0, 0) };

    private static void Close(Vector3 expected, Vector3 actual)
        => Assert.True((expected - actual).Length() < 1e-4f, $"expected {expected}, got {actual}");

    [Fact]
    public void APlacementsBoundsFollowItsTransform()
    {
        var builder = new ZoneScene.Builder();
        var cube = builder.Mesh(UnitShapes.Box);
        builder.Place(cube, Matrix4x4.CreateScale(2, 1, 3) * Matrix4x4.CreateTranslation(10, 5, -20));
        builder.Place(cube, Matrix4x4.CreateScale(4, 1, 1) * Matrix4x4.CreateRotationY(MathF.PI / 2));
        var scene = builder.Build();

        Close(new Vector3(8, 4, -23), scene.Instances[0].Bounds.Min);
        Close(new Vector3(12, 6, -17), scene.Instances[0].Bounds.Max);
        // Turned a quarter round Y, the long side lies along Z.
        Close(new Vector3(-1, -1, -4), scene.Instances[1].Bounds.Min);
        Close(new Vector3(1, 1, 4), scene.Instances[1].Bounds.Max);
        Close(new Vector3(-1, -1, -23), scene.Bounds.Min);
        Close(new Vector3(12, 6, 4), scene.Bounds.Max);
        Assert.Equal(24, scene.TriangleCount); // the one mesh counts once per placement
        Assert.Single(scene.Meshes);
    }

    [Fact]
    public void InstancesTouchingFindsEachOnceInRisingOrder()
    {
        var builder = new ZoneScene.Builder();
        builder.Block(new Vector3(500, 0, 500), new Vector3(510, 10, 510));    // 0: far away
        builder.Block(new Vector3(-300, 0, -300), new Vector3(300, 5, 300));   // 1: spans many cells of the lookup grid
        builder.Block(new Vector3(0, 0, 0), new Vector3(1, 1, 1));             // 2
        builder.Block(new Vector3(0, 50, 0), new Vector3(1, 51, 1));           // 3: same spot, higher up
        builder.Block(new Vector3(-70, 0, -70), new Vector3(-65, 1, -65));     // 4: across a cell border from the origin
        var scene = builder.Build();
        var hits = new List<int> { 99 };

        scene.InstancesTouching(new Box3(new Vector3(-100, -1, -100), new Vector3(100, 2, 100)), hits);
        Assert.Equal(new[] { 1, 2, 4 }, hits); // the big one once, although it lies in every cell asked for

        scene.InstancesTouching(new Box3(new Vector3(0.5f, 40, 0.5f), new Vector3(0.6f, 60, 0.6f)), hits);
        Assert.Equal(new[] { 3 }, hits);

        scene.InstancesTouching(new Box3(new Vector3(505, 5, 505), new Vector3(505, 5, 505)), hits);
        Assert.Equal(new[] { 0 }, hits);

        scene.InstancesTouching(new Box3(new Vector3(-5000, 0, -5000), new Vector3(5000, 100, 5000)), hits);
        Assert.Equal(new[] { 0, 1, 2, 3, 4 }, hits);

        scene.InstancesTouching(new Box3(new Vector3(2000, 0, 2000), new Vector3(2100, 10, 2100)), hits);
        Assert.Empty(hits);
        scene.InstancesTouching(new Box3(new Vector3(400, 0, 400), new Vector3(450, 10, 450)), hits);
        Assert.Empty(hits); // inside the scene's bounds, but nothing stands there
        scene.InstancesTouching(Box3.Empty, hits);
        Assert.Empty(hits);
    }

    [Fact]
    public void AnEmptySceneAnswersWithNothing()
    {
        var scene = new ZoneScene.Builder().Build();
        var hits = new List<int>();
        scene.InstancesTouching(new Box3(new Vector3(-1), new Vector3(1)), hits);
        Assert.Empty(hits);
        Assert.True(scene.Bounds.IsEmpty);
        Assert.Equal(0, scene.TriangleCount);
        Assert.Empty(Collect(sink => scene.Triangles(new Box3(new Vector3(-1), new Vector3(1)), sink)));
    }

    [Fact]
    public void TrianglesComeOutInTheZonesSpace()
    {
        var builder = new ZoneScene.Builder();
        var mesh = builder.Mesh(Flat, new[] { 0, 1, 2 }, 0x7004);
        builder.Place(mesh, Matrix4x4.CreateScale(2) * Matrix4x4.CreateTranslation(100, 7, 200));
        builder.Place(mesh, Matrix4x4.CreateTranslation(-900, 0, 0));
        var scene = builder.Build();

        var near = Collect(sink => scene.Triangles(new Box3(new Vector3(90, 0, 190), new Vector3(110, 10, 210)), sink));
        var one = Assert.Single(near); // the far placement is not asked for
        Close(new Vector3(100, 7, 200), one.A);
        Close(new Vector3(100, 7, 202), one.B);
        Close(new Vector3(102, 7, 200), one.C);
        Assert.Equal(0x7004UL, one.Material);
        Close(Vector3.UnitY, one.Facing);

        var far = Assert.Single(Collect(sink => scene.Triangles(1, sink)));
        Close(new Vector3(-900, 0, 0), far.A);
    }

    [Fact]
    public void APlacementsMaterialIsLaidOverItsTrianglesByTheGamesRule()
    {
        var builder = new ZoneScene.Builder();
        var vertices = new[] { new Vector3(0, 0, 0), new Vector3(0, 0, 1), new Vector3(1, 0, 0), new Vector3(1, 0, 1) };
        var indices = new[] { 0, 1, 2, 2, 1, 3 };
        var materials = new ulong[] { 0x7004, 0x2005 };
        var mesh = builder.Mesh(new ColliderMesh(vertices, indices, materials, ZoneScene.ContentHash(vertices, indices, materials)));
        builder.Place(mesh, Matrix4x4.Identity);                                                        // 0: no mask, the triangles keep their own
        builder.Place(mesh, Matrix4x4.Identity, materialId: 0x200000, materialMask: 0x200000);          // 1: one bit set on all
        builder.Place(mesh, Matrix4x4.Identity, materialId: 0x6011, materialMask: 0x1FFFFFFFFF);        // 2: everything replaced
        builder.Place(mesh, Matrix4x4.Identity, materialId: 0x207004, materialMask: 0x200000);          // 3: bits outside the mask are laid over too
        builder.Place(mesh, Matrix4x4.Identity, materialId: 0x5000, materialMask: 0);                   // 4: no mask, so the id counts for nothing
        builder.Place(mesh, Matrix4x4.Identity, materialId: 0, materialMask: 0xF);                      // 5: masked bits cleared
        var scene = builder.Build();

        ulong[] At(int instance) => Collect(sink => scene.Triangles(instance, sink)).Select(t => t.Material).ToArray();
        Assert.Equal(new ulong[] { 0x7004, 0x2005 }, At(0));
        Assert.Equal(new ulong[] { 0x207004, 0x202005 }, At(1));
        Assert.Equal(new ulong[] { 0x6011, 0x6011 }, At(2));
        Assert.Equal(new ulong[] { 0x207004, 0x207005 }, At(3));
        Assert.Equal(new ulong[] { 0x7004, 0x2005 }, At(4));
        Assert.Equal(new ulong[] { 0x7000, 0x2000 }, At(5));

        // A simple shape has no materials of its own: a full mask gives the placement's material alone.
        Assert.Equal(0x2400UL, new ColliderInstance(0, Matrix4x4.Identity, Box3.Empty, 0, 0x2400, ulong.MaxValue, ColliderOrigin.Invisible).Material(0));
    }

    [Fact]
    public void AMirroredPlacementStillFacesTheRightWay()
    {
        var builder = new ZoneScene.Builder();
        var mesh = builder.Mesh(Flat, new[] { 0, 1, 2 });
        builder.Place(mesh, Matrix4x4.Identity);
        builder.Place(mesh, Matrix4x4.CreateScale(-1, 1, 1));                 // mirrored: left and right swapped
        builder.Place(mesh, Matrix4x4.CreateScale(-1, 1, -1));                // twice mirrored is a half turn, not a mirror
        builder.Place(mesh, Matrix4x4.CreateScale(1, -1, 1));                 // upside down: now it faces down, as it should
        var scene = builder.Build();

        Assert.False(scene.Instances[0].Mirrored);
        Assert.True(scene.Instances[1].Mirrored);
        Assert.False(scene.Instances[2].Mirrored);
        Assert.True(scene.Instances[3].Mirrored);
        Vector3 Facing(int instance) => Assert.Single(Collect(sink => scene.Triangles(instance, sink))).Facing;
        Close(Vector3.UnitY, Facing(0));
        Close(Vector3.UnitY, Facing(1));
        Close(Vector3.UnitY, Facing(2));
        // Flipped over, the top of the mesh points down; had the corners not been swapped it would wrongly point up.
        Close(-Vector3.UnitY, Facing(3));
    }

    [Fact]
    public void TheBuildersFloorFacesUpAndItsBlockFacesOut()
    {
        var floor = new ZoneScene.Builder().Floor(-5, -5, 5, 5, 3, 0x7004).Build();
        var top = Collect(sink => floor.Triangles(0, sink));
        Assert.Equal(2, top.Count);
        Assert.All(top, t => Close(Vector3.UnitY, t.Facing));
        Assert.All(top, t => Assert.Equal(3f, t.A.Y));
        Assert.Equal(ColliderOrigin.Terrain, floor.Instances[0].Origin);

        var min = new Vector3(10, 0, 10);
        var max = new Vector3(12, 4, 16);
        var block = new ZoneScene.Builder().Block(min, max).Build();
        var sides = Collect(sink => block.Triangles(0, sink));
        Assert.Equal(12, sides.Count);
        var centre = (min + max) / 2;
        Assert.All(sides, t => Assert.True(Vector3.Dot(t.Facing, (t.A + t.B + t.C) / 3 - centre) > 0));
        Assert.Equal(new Box3(min, max), block.Bounds);
    }

    [Fact]
    public void TheContentHashTellsMeshesApart()
    {
        var vertices = new[] { new Vector3(0, 0, 0), new Vector3(0, 0, 1), new Vector3(1, 0, 0) };
        var hash = ZoneScene.ContentHash(vertices, new[] { 0, 1, 2 }, new ulong[] { 0x7004 });
        Assert.Equal(hash, ZoneScene.ContentHash(vertices.ToArray(), new[] { 0, 1, 2 }, new ulong[] { 0x7004 }));
        Assert.NotEqual(hash, ZoneScene.ContentHash(vertices, new[] { 0, 2, 1 }, new ulong[] { 0x7004 }));
        Assert.NotEqual(hash, ZoneScene.ContentHash(vertices, new[] { 0, 1, 2 }, new ulong[] { 0x7005 }));
        Assert.NotEqual(hash, ZoneScene.ContentHash(vertices, new[] { 0, 1, 2 }, new ulong[] { 0x1_0000_7004 })); // the upper half counts too
        vertices[2].X = 1.5f;
        Assert.NotEqual(hash, ZoneScene.ContentHash(vertices, new[] { 0, 1, 2 }, new ulong[] { 0x7004 }));
    }

    [Fact]
    public void AMeshNeedsOneMaterialPerTriangle()
        => Assert.Throws<ArgumentException>(() => new ColliderMesh(Flat, new[] { 0, 1, 2 }, new ulong[2], 0));

    [Fact]
    public void ABoxGrowsAndTouches()
    {
        var box = Box3.Empty.With(new Vector3(1, 2, 3)).With(new Vector3(-1, 5, 0));
        Assert.Equal(new Box3(new Vector3(-1, 2, 0), new Vector3(1, 5, 3)), box);
        Assert.Equal(new Vector3(2, 3, 3), box.Size);
        Assert.Equal(new Vector3(0, 3.5f, 1.5f), box.Centre);
        Assert.True(box.Holds(new Vector3(0, 3, 1)));
        Assert.False(box.Holds(new Vector3(0, 6, 1)));
        Assert.True(box.Touches(new Box3(new Vector3(1, 5, 3), new Vector3(9, 9, 9)))); // a shared corner touches
        Assert.False(box.Touches(new Box3(new Vector3(1.1f, 0, 0), new Vector3(9, 9, 9))));
        Assert.True(Box3.Empty.IsEmpty);
        Assert.Equal(Vector3.Zero, Box3.Empty.Size);
        Assert.Equal(box, box.With(Box3.Empty));
        Assert.Equal(new Box3(new Vector3(-2, 1, -1), new Vector3(2, 6, 4)), box.Grown(1));
    }
}
