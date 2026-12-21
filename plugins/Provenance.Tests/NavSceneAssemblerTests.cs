using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Maps;
using Xunit;

namespace Provenance.Tests;

/// <summary>Collision files made by hand, byte by byte, for tests that read a zone without the game.</summary>
internal static class NavTestFiles
{
    /// <summary>A collision file of one node holding the given triangles (corners as plain numbers), all with one material.</summary>
    public static byte[] Pcb(ulong material, params (Vector3 A, Vector3 B, Vector3 C)[] triangles)
    {
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        w.Write(0);
        w.Write(1);
        w.Write(0);
        w.Write(triangles.Length);
        // The node.
        w.Write(0UL);
        w.Write(0);
        w.Write(0);
        var all = triangles.SelectMany(t => new[] { t.A, t.B, t.C }).ToArray();
        var min = all.Aggregate(new Vector3(float.MaxValue), Vector3.Min);
        var max = all.Aggregate(new Vector3(float.MinValue), Vector3.Max);
        foreach (var v in new[] { min, max }) { w.Write(v.X); w.Write(v.Y); w.Write(v.Z); }
        w.Write((ushort)0);
        w.Write((ushort)triangles.Length);
        w.Write((ushort)all.Length);
        w.Write((ushort)0);
        foreach (var v in all) { w.Write(v.X); w.Write(v.Y); w.Write(v.Z); }
        for (var t = 0; t < triangles.Length; t++)
        {
            w.Write((byte)(t * 3));
            w.Write((byte)(t * 3 + 1));
            w.Write((byte)(t * 3 + 2));
            w.Write((byte)0);
            w.Write(material);
        }
        return stream.ToArray();
    }

    /// <summary>A square floor from (x0, z0) to (x1, z1) at height y, facing up, as two triangles.</summary>
    public static byte[] FloorPcb(float x0, float z0, float x1, float z1, float y, ulong material = 0x7004)
        => Pcb(material,
            (new Vector3(x0, y, z0), new Vector3(x1, y, z1), new Vector3(x1, y, z0)),
            (new Vector3(x0, y, z0), new Vector3(x0, y, z1), new Vector3(x1, y, z1)));

    /// <summary>A terrain list naming the given pieces.</summary>
    public static byte[] TerrainList(params int[] ids)
    {
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        w.Write(ids.Length);
        for (var i = 0; i < 6; i++) w.Write(0f);
        w.Write(0);
        foreach (var id in ids)
        {
            w.Write(id);
            for (var i = 0; i < 6; i++) w.Write(0f);
            w.Write(0);
        }
        return stream.ToArray();
    }
}

/// <summary>A zone as read in game (what it places, from memory; the triangles, from the files) put together into a scene.</summary>
public class NavSceneAssemblerTests
{
    private const string Folder = "bg/test/zone";

    private static Dictionary<string, byte[]> Files() => new()
    {
        [Folder + "/collision/list.pcb"] = NavTestFiles.TerrainList(3, 4),
        [Folder + "/collision/tr0003.pcb"] = NavTestFiles.FloorPcb(0, 0, 32, 32, 0),
        [Folder + "/collision/tr0004.pcb"] = NavTestFiles.FloorPcb(32, 0, 64, 32, 0),
        ["bg/test/rock.pcb"] = NavTestFiles.FloorPcb(-1, -1, 1, 1, 0, 0x2005),
        ["bg/test/broken.pcb"] = new byte[] { 1, 2, 3 },
    };

    private static ZoneLayout Layout(params LayoutPiece[] pieces) => new()
    {
        Territory = 9999,
        TerrainFolders = new[] { Folder },
        Pieces = pieces,
    };

    private static LayoutPiece Rock(Vector3 at, ulong key = 0)
        => new(PieceShape.Mesh, "bg/test/rock.pcb", Matrix4x4.CreateTranslation(at), 0, 0, ColliderOrigin.Part, key);

    private static ZoneScene Assemble(ZoneLayout layout, List<string>? notes = null, Dictionary<string, byte[]>? files = null)
    {
        var all = files ?? Files();
        return SceneAssembler.Build(layout, path => all.TryGetValue(path, out var b) ? b : null, CancellationToken.None, notes ?? new List<string>());
    }

    [Fact]
    public void TheGroundComesFromTheTerrainListAndItsPieces()
    {
        var scene = Assemble(Layout());
        Assert.Equal(2, scene.Instances.Count);
        Assert.All(scene.Instances, i => Assert.Equal(ColliderOrigin.Terrain, i.Origin));
        Assert.Equal(4, scene.TriangleCount);
        Assert.Equal(64, scene.Bounds.Max.X);
    }

    [Fact]
    public void AMeshPlacedTwiceIsReadOnce()
    {
        var scene = Assemble(Layout(Rock(new Vector3(5, 1, 5), 11), Rock(new Vector3(9, 1, 9), 12)));
        Assert.Equal(4, scene.Instances.Count);
        Assert.Equal(3, scene.Meshes.Count); // two terrain pieces and the rock
        var rocks = scene.Instances.Where(i => i.Origin == ColliderOrigin.Part).ToList();
        Assert.Equal(new ulong[] { 11, 12 }, rocks.Select(r => r.Key));
        Assert.Equal(rocks[0].Mesh, rocks[1].Mesh);
        Assert.Equal(new Vector3(9, 1, 9), rocks[1].World.Translation);
    }

    [Fact]
    public void AMissingOrBrokenFileIsNotedAndTheRestStillComesIn()
    {
        var notes = new List<string>();
        var missing = Rock(Vector3.Zero) with { Path = "bg/test/gone.pcb" };
        var broken = Rock(Vector3.Zero) with { Path = "bg/test/broken.pcb" };
        var scene = Assemble(Layout(missing, broken, missing, Rock(Vector3.One)), notes);
        Assert.Equal(3, scene.Instances.Count);
        Assert.Equal(2, notes.Count); // each file once
        Assert.Contains(notes, n => n.Contains("gone.pcb") && n.Contains("missing"));
        Assert.Contains(notes, n => n.Contains("broken.pcb"));
    }

    [Fact]
    public void AFileTheReaderFailsOnIsNotedAndTheRestStillComesIn()
    {
        var files = Files();
        var notes = new List<string>();
        var damaged = Rock(Vector3.Zero) with { Path = "bg/test/damaged.pcb" };
        var scene = SceneAssembler.Build(Layout(damaged, damaged, Rock(Vector3.One)),
            path => path == "bg/test/damaged.pcb" ? throw new IOException("C:/Users/someone/game: failed to inflate block") : files[path], CancellationToken.None, notes);
        Assert.Equal(3, scene.Instances.Count);
        // Once, by its game path and the kind of error only: the message can carry a folder with the Windows user name.
        Assert.Equal("bg/test/damaged.pcb: IOException", Assert.Single(notes));
    }

    [Fact]
    public void AReadThatIsCalledOffIsNotTakenForADamagedFile()
        => Assert.Throws<OperationCanceledException>(() => SceneAssembler.Build(Layout(), path => path.EndsWith("list.pcb", StringComparison.Ordinal)
            ? NavTestFiles.TerrainList(3) : throw new OperationCanceledException(), CancellationToken.None, new List<string>()));

    [Fact]
    public void AZoneWithoutTerrainFilesStillHasItsParts()
    {
        var files = Files();
        files.Remove(Folder + "/collision/list.pcb");
        var notes = new List<string>();
        var scene = Assemble(Layout(Rock(Vector3.Zero)), notes, files);
        Assert.Single(scene.Instances);
        Assert.Single(notes);
    }

    [Fact]
    public void ASimpleShapeIsTheUnitShapeWithThePlacementsMaterialAlone()
    {
        var box = new LayoutPiece(PieceShape.Box, "", Matrix4x4.CreateScale(2) * Matrix4x4.CreateTranslation(10, 2, 10), 0x6011, 0xFF, ColliderOrigin.Invisible, 5);
        var scene = Assemble(Layout(box));
        var placed = scene.Instances.Single(i => i.Origin == ColliderOrigin.Invisible);
        Assert.Same(UnitShapes.Box, scene.Meshes[placed.Mesh]);
        var materials = new List<ulong>();
        scene.Triangles(scene.Instances.ToList().IndexOf(placed), (in Vector3 a, in Vector3 b, in Vector3 c, ulong m) => materials.Add(m));
        Assert.Equal(12, materials.Count);
        Assert.All(materials, m => Assert.Equal(0x6011UL, m));
        Assert.Equal(new Box3(new Vector3(8, 0, 8), new Vector3(12, 4, 12)), placed.Bounds);
    }

    [Fact]
    public void LiveCollisionComesInAsItsOwnMeshes()
    {
        var layout = new ZoneLayout
        {
            Territory = 1,
            LiveMeshes = new[]
            {
                new LiveMesh(new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitZ }, new[] { 0, 1, 2 }, new ulong[] { 0x7004 },
                    Matrix4x4.CreateTranslation(3, 0, 3), 0x100, 0xF00, 77),
            },
        };
        var scene = Assemble(layout);
        var placed = Assert.Single(scene.Instances);
        Assert.Equal(ColliderOrigin.Live, placed.Origin);
        Assert.Equal(77UL, placed.Key);
        Assert.Equal(0x7104UL, placed.Material(0x7004));
    }

    [Fact]
    public void LeavingTheZoneStopsTheReading()
    {
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            SceneAssembler.Build(Layout(Rock(Vector3.Zero)), _ => null, stop.Token, new List<string>()));
    }
}

/// <summary>The game's rules for its simple shapes, one place for the bench and the plugin.</summary>
public class NavLayoutShapesTests
{
    [Fact]
    public void ACylinderIsRoundAndABallHasOneRadius()
    {
        Assert.Equal(new Vector3(2, 5, 2), LayoutShapes.Round(PieceShape.Cylinder, new Vector3(2, 5, 9)));
        Assert.Equal(new Vector3(3), LayoutShapes.Round(PieceShape.Sphere, new Vector3(3, 1, 7)));
        Assert.Equal(new Vector3(3, 1, 7), LayoutShapes.Round(PieceShape.Box, new Vector3(3, 1, 7)));
    }

    [Fact]
    public void AShapeOnAPartFillsTheBoxTheFileGives()
    {
        // A box shape over the part's box from (0, 0, 0) to (2, 4, 2), unturned and unscaled: the unit box's corner
        // (1, 1, 1) lands on the box's far corner, (-1, -1, -1) on its near one.
        var place = LayoutShapes.OnPart(PieceShape.Box, new Box3(Vector3.Zero, new Vector3(2, 4, 2)), Vector3.One, Matrix4x4.Identity);
        Assert.Equal(new Vector3(2, 4, 2), Vector3.Transform(Vector3.One, place));
        Assert.Equal(Vector3.Zero, Vector3.Transform(-Vector3.One, place));
    }

    [Fact]
    public void TheShapesOwnScalePullsItTowardsThePartsOrigin()
    {
        // Half scale: the box from (0, 0, 0) to (2, 4, 2) becomes the one from (0, 0, 0) to (1, 2, 1).
        var place = LayoutShapes.OnPart(PieceShape.Box, new Box3(Vector3.Zero, new Vector3(2, 4, 2)), new Vector3(0.5f), Matrix4x4.CreateTranslation(10, 0, 0));
        Assert.Equal(new Vector3(11, 2, 1), Vector3.Transform(Vector3.One, place));
        Assert.Equal(new Vector3(10, 0, 0), Vector3.Transform(-Vector3.One, place));
    }
}
