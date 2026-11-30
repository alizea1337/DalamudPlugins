using System;
using System.IO;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Ground;
using Xunit;

namespace Provenance.Tests;

/// <summary>The ground map when things go wrong: DotRecast failing, damaged saved tiles, damaged geometry.</summary>
public class NavGroundFaultTests
{
    private static readonly GroundSettings Small = GroundSettings.Game with { TileCells = 80 };

    private static ZoneScene Room() => new ZoneScene.Builder()
        .Floor(0, 0, 16, 16, 0)
        .Block(new Vector3(6, 0, 6), new Vector3(9, 2, 9))
        .Build();

    [Fact]
    public void AWayOfCuttingThatFailsGivesWayToTheNext()
    {
        var builder = new GroundTileBuilder(Small) { FailPartition = p => p == GroundPartition.Watershed };

        var tile = builder.Build(Room(), new TileCoord(0, 0));

        Assert.Equal(GroundPartition.Layers, tile.Partition);
        Assert.True(tile.PolygonCount > 0);
        Assert.Null(tile.Problem);
    }

    [Fact]
    public void WhenEveryWayFailsOnlyThatTileIsLostWithItsReason()
    {
        var builder = new GroundTileBuilder(Small) { FailPartition = _ => true };

        var tile = builder.Build(Room(), new TileCoord(0, 0));

        Assert.True(tile.IsEmpty);
        Assert.NotNull(tile.Problem);
        Assert.Contains("made to fail", tile.Problem);
        using var map = new GroundMap(Small);
        map.Add(tile);
        Assert.True(map.Has(tile.Coord));
        // The builder goes on with the next tile as before.
        builder.FailPartition = null;
        Assert.True(builder.Build(Room(), new TileCoord(0, 0)).PolygonCount > 0);
    }

    [Fact]
    public void ADetailMeshThatFailsKeepsThePolygons()
    {
        var builder = new GroundTileBuilder(Small) { FailDetail = true };

        var tile = builder.Build(Room(), new TileCoord(0, 0));
        using var map = new GroundMap(Small);
        map.Add(tile);

        Assert.True(tile.DetailDropped);
        Assert.True(tile.PolygonCount > 0);
        Assert.Equal(PathEnd.Complete, map.FindPath(new Vector3(2, 0, 2), new Vector3(14, 0, 14)).End);
        builder.FailDetail = false;
        Assert.False(builder.Build(Room(), new TileCoord(0, 0)).DetailDropped);
    }

    [Fact]
    public void ACellarUnderALakeKeepsItsFloorAndOnlyTheLakeBedIsDropped()
    {
        // A cellar floor at 0, a slab from 3 to 4 over it (the lake bed is its top), and water standing at 8.
        var scene = new ZoneScene.Builder()
            .Floor(0, 0, 16, 16, 0)
            .Block(new Vector3(0, 3, 0), new Vector3(16, 4, 16))
            .Floor(0, 0, 16, 16, 8, Surfaces.Water)
            .Build();
        using var map = new GroundMap(Small);
        map.Add(new GroundTileBuilder(Small).Build(scene, new TileCoord(0, 0)));

        Assert.NotNull(map.Nearest(new Vector3(8, 0, 8), 1, 0.5f, walkOnly: true));
        Assert.Null(map.Nearest(new Vector3(8, 4, 8), 1, 0.5f));
        Assert.NotNull(map.Nearest(new Vector3(8, 8, 8), 1, 0.5f));
    }

    private static byte[] SavedTile()
    {
        var scene = Room();
        return new GroundTileBuilder(Small).Build(scene, new TileCoord(0, 0)).ToBytes();
    }

    [Fact]
    public void ACutOffSavedTileIsTurnedAway()
    {
        var bytes = SavedTile();
        Assert.True(GroundTile.FromBytes(bytes, Small).PolygonCount > 0);

        foreach (var keep in new[] { bytes.Length - 1, bytes.Length / 2, 40, 23, 10 })
            Assert.Throws<InvalidDataException>(() => GroundTile.FromBytes(bytes[..keep], Small));
    }

    [Fact]
    public void ADamagedSavedTileIsTurnedAway()
    {
        var bytes = SavedTile();
        var random = new Random(5);
        for (var i = 0; i < 50; i++)
        {
            var damaged = (byte[])bytes.Clone();
            var at = random.Next(23, damaged.Length);
            damaged[at] ^= (byte)(1 << random.Next(8));
            Assert.Throws<InvalidDataException>(() => GroundTile.FromBytes(damaged, Small));
        }
        // A length that claims more than the file holds.
        var lying = (byte[])bytes.Clone();
        BitConverter.GetBytes(int.MaxValue).CopyTo(lying, 23);
        Assert.Throws<InvalidDataException>(() => GroundTile.FromBytes(lying, Small));
    }

    [Fact]
    public void TrianglesThatAreNotNumbersOrReachOutOfTheWorldAreLeftOut()
    {
        var builder = new ZoneScene.Builder().Floor(0, 0, 16, 16, 0);
        builder.Place(builder.Mesh(new[] { new Vector3(2, 0, 2), new Vector3(float.NaN, 0, 4), new Vector3(4, 0, 2) }, new[] { 0, 1, 2 }), Matrix4x4.Identity);
        builder.Place(builder.Mesh(new[] { new Vector3(-1e30f, 0, -1e30f), new Vector3(1e30f, 0, 0), new Vector3(0, 0, 1e30f) }, new[] { 0, 1, 2 }), Matrix4x4.Identity);
        var scene = builder.Build();

        var tiles = GroundTileBuilder.TilesToBuild(scene, Small);

        Assert.Equal(new[] { new TileCoord(0, 0) }, tiles);
        Assert.True(scene.Bounds.Max.X <= ZoneScene.WorldLimit && scene.Bounds.Min.X >= -ZoneScene.WorldLimit);
        var tile = new GroundTileBuilder(Small).Build(scene, new TileCoord(0, 0));
        Assert.True(tile.PolygonCount > 0);
    }

    [Fact]
    public void ATileWithAProblemIsNeverSaved()
    {
        var tile = new GroundTileBuilder(Small) { FailPartition = _ => true }.Build(Room(), new TileCoord(0, 0));

        Assert.NotNull(tile.Problem);
        Assert.Throws<InvalidOperationException>(() => tile.ToBytes());
    }

    [Fact]
    public void TheFingerprintNamesTheBuildOfDotRecastNotItsAssemblyNumber()
    {
        // DotRecast's assemblies all say 1.0.0.0; their informational version names the source they were built from.
        Assert.DoesNotContain("1.0.0.0", TileFingerprint.Library);
        Assert.Contains("+", TileFingerprint.Library);
    }

    [Fact]
    public void AFilledShapeReachingFarBelowTheTileDoesNotSpoilIt()
    {
        // A long tilted box: its end over the tile lies near the floor, its far end dives sixty yalms down well
        // outside the tile. The fill of its columns over the tile may reach below the grid's bottom; that loses
        // nothing walkable and must not make the tile one with a problem.
        var builder = new ZoneScene.Builder().Floor(0, 0, 16, 16, 0);
        var world = Matrix4x4.CreateScale(40, 1, 3) * Matrix4x4.CreateRotationZ(-1.2f) * Matrix4x4.CreateTranslation(12, -30, 8);
        builder.Place(builder.Mesh(UnitShapes.Box), world);
        var tile = new GroundTileBuilder(Small).Build(builder.Build(), new TileCoord(0, 0));

        Assert.Null(tile.Problem);
        Assert.True(tile.PolygonCount > 0);
    }
}
