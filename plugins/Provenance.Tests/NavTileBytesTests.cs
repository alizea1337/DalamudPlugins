using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using DotRecast.Core;
using DotRecast.Detour.Io;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Ground;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// A saved tile leaves out the search tree over its polygons (a third of its bytes) and builds it again when read:
/// the tree that comes back must be the very one DotRecast built.
/// </summary>
public class NavTileBytesTests
{
    private static readonly GroundSettings Small = GroundSettings.Game with { TileCells = 80 };

    /// <summary>Floors, ramps, blocks and steps at odd angles: tiles with many polygons of many shapes.</summary>
    private static ZoneScene Clutter(int seed)
    {
        var random = new Random(seed);
        var b = new ZoneScene.Builder().Floor(0, 0, 48, 48, 0);
        for (var i = 0; i < 30; i++)
        {
            var at = new Vector3((float)random.NextDouble() * 44, 0, (float)random.NextDouble() * 44);
            var size = new Vector3(0.5f + (float)random.NextDouble() * 4, 0.2f + (float)random.NextDouble() * 3, 0.5f + (float)random.NextDouble() * 4);
            b.Block(at, at + size);
        }
        for (var i = 0; i < 6; i++)
        {
            var y = (float)random.NextDouble() * 6;
            var x = (float)random.NextDouble() * 40;
            var z = (float)random.NextDouble() * 40;
            var mesh = b.Mesh(new[] { new Vector3(x, 0, z), new Vector3(x + 6, y, z), new Vector3(x + 6, y, z + 4), new Vector3(x, 0, z + 4) }, new[] { 0, 2, 1, 0, 3, 2 });
            b.Place(mesh, Matrix4x4.Identity, origin: ColliderOrigin.Terrain);
        }
        return b.Build();
    }

    private static IEnumerable<GroundTile> Tiles(int seed)
    {
        var scene = Clutter(seed);
        var builder = new GroundTileBuilder(Small);
        foreach (var coord in GroundTileBuilder.TilesToBuild(scene, Small))
            yield return builder.Build(scene, coord);
    }

    private static void SameTree(GroundTile expected, GroundTile actual)
    {
        var a = expected.Data!;
        var b = actual.Data!;
        Assert.Equal(a.header.bvNodeCount, b.header.bvNodeCount);
        for (var i = 0; i < a.header.bvNodeCount; i++)
        {
            Assert.Equal(a.bvTree[i].bmin, b.bvTree[i].bmin);
            Assert.Equal(a.bvTree[i].bmax, b.bvTree[i].bmax);
            Assert.Equal(a.bvTree[i].i, b.bvTree[i].i);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void TheTreeBuiltAgainFromThePolygonsIsDotRecastsOwn(int seed)
    {
        var checkedTiles = 0;
        foreach (var tile in Tiles(seed))
        {
            if (tile.Data == null) continue;
            var rebuilt = GroundSearchTree.Build(tile.Data, Small.CellHeight);
            Assert.NotNull(rebuilt);
            Assert.Equal(tile.Data.header.bvNodeCount, rebuilt!.Length);
            for (var i = 0; i < rebuilt.Length; i++)
            {
                Assert.Equal(tile.Data.bvTree[i].bmin, rebuilt[i].bmin);
                Assert.Equal(tile.Data.bvTree[i].bmax, rebuilt[i].bmax);
                Assert.Equal(tile.Data.bvTree[i].i, rebuilt[i].i);
            }
            checkedTiles++;
        }
        Assert.True(checkedTiles >= 4);
    }

    [Fact]
    public void ASavedTileComesBackWithTheSameTreeAndIsSmaller()
    {
        foreach (var tile in Tiles(4))
        {
            if (tile.Data == null) continue;
            var bytes = tile.ToBytes(Small);
            var back = GroundTile.FromBytes(bytes, Small);
            SameTree(tile, back);
            Assert.Equal(tile.Data.verts, back.Data!.verts);
            Assert.Equal(tile.Data.detailVerts, back.Data.detailVerts);
            Assert.Equal(tile.Data.detailTris, back.Data.detailTris);

            using var whole = new MemoryStream();
            using (var w = new BinaryWriter(whole)) new DtMeshDataWriter().Write(w, tile.Data, RcByteOrder.LITTLE_ENDIAN, false);
            if (tile.Data.header.bvNodeCount > 4) Assert.True(bytes.Length < whole.ToArray().Length, $"tile {tile.Coord}: {bytes.Length} bytes saved, {whole.ToArray().Length} with the tree");
        }
    }

    [Fact]
    public void ATileReadBackAnswersAsTheBuiltOne()
    {
        var scene = Clutter(5);
        var built = new GroundMap(Small);
        var read = new GroundMap(Small);
        var builder = new GroundTileBuilder(Small);
        foreach (var coord in GroundTileBuilder.TilesToBuild(scene, Small))
        {
            var tile = builder.Build(scene, coord);
            built.Add(tile);
            read.Add(GroundTile.FromBytes(tile.ToBytes(Small), Small));
        }
        var random = new Random(7);
        for (var i = 0; i < 200; i++)
        {
            var p = new Vector3((float)random.NextDouble() * 48, (float)random.NextDouble() * 4, (float)random.NextDouble() * 48);
            Assert.Equal(built.Nearest(p, 2, 3), read.Nearest(p, 2, 3));
            var q = new Vector3((float)random.NextDouble() * 48, 0, (float)random.NextDouble() * 48);
            Assert.Equal(built.FindPath(p, q).Corners, read.FindPath(p, q).Corners);
        }
    }
}
