using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Air;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Maps;
using Xunit;

namespace Provenance.Tests;

/// <summary>A zone's saved map: its tiles with their fingerprints and the flight map, in one file that a damage turns away.</summary>
public class NavZoneArchiveTests
{
    private static readonly GroundSettings Small = GroundSettings.Game with { TileCells = 80 };

    private static ZoneScene Floor() => new ZoneScene.Builder().Floor(0, 0, 32, 32, 0).Build();

    private static GroundTile Tile(int x, int z, ZoneScene? scene = null) => new GroundTileBuilder(Small).Build(scene ?? Floor(), new TileCoord(x, z));

    private static GroundTile ProblemTile() => new GroundTileBuilder(Small) { FailPartition = _ => true }.Build(Floor(), new TileCoord(0, 0));

    private static ZoneArchive TwoTiles()
    {
        var a = MapPacking.Pack(Tile(0, 0), Small, out _)!;
        var b = MapPacking.Pack(Tile(1, 0), Small, out _)!;
        return new ZoneArchive(129, new[] { a, b }, null);
    }

    [Fact]
    public void TilesComeBackAsTheyWereSaved()
    {
        var built = Tile(0, 0);
        var archive = ZoneArchive.FromBytes(new ZoneArchive(129, new[] { MapPacking.Pack(built, Small, out _)! }, null).ToBytes());
        Assert.Equal(129u, archive.Territory);
        var saved = Assert.Single(archive.Tiles).Value;
        Assert.Equal(built.Fingerprint, saved.Fingerprint);
        var back = MapPacking.Unpack(saved, Small);
        Assert.Equal(built.Coord, back.Coord);
        Assert.Equal(built.Fingerprint, back.Fingerprint);
        Assert.Equal(built.PolygonCount, back.PolygonCount);
        Assert.True(back.PolygonCount > 0);
    }

    [Fact]
    public void AProblemTileIsNotPackedAndSaysWhy()
    {
        var tile = ProblemTile();
        Assert.NotNull(tile.Problem);
        Assert.Null(MapPacking.Pack(tile, Small, out var why));
        Assert.Contains("problem", why);
    }

    [Fact]
    public void OneBadTileDoesNotEndABatch()
    {
        var tiles = new[] { Tile(0, 0), ProblemTile(), Tile(1, 0) };
        var packed = MapPacking.PackAll(tiles, Small, out var skipped);
        Assert.Equal(new[] { new TileCoord(0, 0), new TileCoord(1, 0) }, packed.Select(p => p.Coord));
        Assert.Equal(1, skipped);
    }

    [Fact]
    public void TheFlightMapComesBackWithItsFingerprint()
    {
        var scene = new ZoneScene.Builder().Floor(0, 0, 60, 60, 0).Build();
        var map = AirMapBuilder.Build(scene);
        var bytes = new ZoneArchive(1, Array.Empty<SavedTile>(), MapPacking.Pack(map, 0xABCDEF)).ToBytes();
        var archive = ZoneArchive.FromBytes(bytes);
        Assert.NotNull(archive.Flight);
        Assert.Equal(0xABCDEFUL, archive.Flight!.Fingerprint);
        var back = MapPacking.Unpack(archive.Flight);
        Assert.Equal(map.PlaceCount, back.PlaceCount);
        var path = back.Find(new Vector3(10, 10, 10), new Vector3(50, 10, 50));
        Assert.True(path.Complete);
    }

    [Fact]
    public void AMapFromBeforeJumpLinksCanStillBeRead()
    {
        // A format 3 archive of territory 129 with no tiles or flight map.
        var saved = Convert.FromBase64String("UE5NMwMAgQAAAAUAAAALBoAAAAAAADTRz6qwMiCXAxEAAAAAAAAAUE5NMw==");
        var archive = ZoneArchive.FromBytes(saved);
        Assert.Equal(129u, archive.Territory);
        Assert.Empty(archive.Tiles);
        Assert.Null(archive.Flight);
    }

    [Fact]
    public void AMapFromBeforeTheBuildersStampReadsWithNoBuilder()
    {
        // A format 4 archive of territory 129 with no tiles or flight map, written by the code before format 5 (no builder's version).
        var saved = Convert.FromBase64String("UE5NMwQAgQAAAAUAAAALAgAAJABClQAMOAAI2YurThOPXuEDvpCMJue8ibJQTk0z");
        var archive = ZoneArchive.FromBytes(saved);
        Assert.Equal(129u, archive.Territory);
        Assert.Empty(archive.Tiles);
        Assert.Null(archive.Flight);
        Assert.Null(archive.Builder);
    }

    [Fact]
    public void ADamagedFileIsTurnedAway()
    {
        var bytes = TwoTiles().ToBytes();
        for (var i = 0; i < bytes.Length; i += Math.Max(1, bytes.Length / 40))
        {
            var damaged = (byte[])bytes.Clone();
            damaged[i] ^= 0x10;
            Assert.Throws<InvalidDataException>(() => ZoneArchive.FromBytes(damaged));
        }
    }

    [Fact]
    public void ACutOffFileIsTurnedAway()
    {
        var bytes = TwoTiles().ToBytes();
        foreach (var length in new[] { 0, 3, 10, bytes.Length / 2, bytes.Length - 1 })
            Assert.Throws<InvalidDataException>(() => ZoneArchive.FromBytes(bytes.AsSpan(0, length)));
    }

    [Fact]
    public void ATileWhoseInsidesDisagreeWithItsEntryIsNotUsed()
    {
        // An entry that names another tile than the one packed in it (a hand-edited or mixed-up file).
        var real = MapPacking.Pack(Tile(0, 0), Small, out _)!;
        var wrong = real with { Coord = new TileCoord(5, 5) };
        Assert.Throws<InvalidDataException>(() => MapPacking.Unpack(wrong, Small));
        var otherPrint = real with { Fingerprint = real.Fingerprint + 1 };
        Assert.Throws<InvalidDataException>(() => MapPacking.Unpack(otherPrint, Small));
    }

    [Fact]
    public void TheSameMapGivesTheSameBytes()
        => Assert.Equal(TwoTiles().ToBytes(), TwoTiles().ToBytes());
}

/// <summary>The fingerprint of a zone's flight map: one change anywhere in the zone, and it is built again.</summary>
public class NavFlightFingerprintTests
{
    private static ZoneScene Scene(bool swapped = false, float blockX = 10)
    {
        var b = new ZoneScene.Builder();
        if (!swapped)
        {
            b.Floor(0, 0, 60, 60, 0);
            b.Block(new Vector3(blockX, 0, 10), new Vector3(blockX + 4, 4, 14));
        }
        else
        {
            b.Block(new Vector3(blockX, 0, 10), new Vector3(blockX + 4, 4, 14));
            b.Floor(0, 0, 60, 60, 0);
        }
        return b.Build();
    }

    private static readonly Vector3[] Seeds = { new(5, 2, 5) };

    [Fact]
    public void TheOrderTheZoneListsThingsInDoesNotMatter()
        => Assert.Equal(MapFingerprints.Flight(Scene(), new AirSettings(), Seeds), MapFingerprints.Flight(Scene(swapped: true), new AirSettings(), Seeds));

    [Fact]
    public void MovingOneThingChangesIt()
        => Assert.NotEqual(MapFingerprints.Flight(Scene(), new AirSettings(), Seeds), MapFingerprints.Flight(Scene(blockX: 11), new AirSettings(), Seeds));

    [Fact]
    public void OtherSettingsOrOtherSeedsChangeIt()
    {
        var plain = MapFingerprints.Flight(Scene(), new AirSettings(), Seeds);
        Assert.NotEqual(plain, MapFingerprints.Flight(Scene(), new AirSettings { Margin = 2f }, Seeds));
        foreach (var other in new[] { new AirSettings { Fine = 0.5f }, new() { HalfWidth = 0.6f }, new() { FineMargin = 1f }, new() { FineGap = 5f }, new() { FineGain = 2f }, new() { FineReach = 8f } })
            Assert.NotEqual(plain, MapFingerprints.Flight(Scene(), other, Seeds));
        Assert.NotEqual(plain, MapFingerprints.Flight(Scene(), new AirSettings(), new[] { new Vector3(6, 2, 5) }));
        Assert.NotEqual(plain, MapFingerprints.Flight(Scene(), new AirSettings(), null));
    }
}
