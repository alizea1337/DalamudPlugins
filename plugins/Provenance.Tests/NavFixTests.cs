using System;
using System.Numerics;
using System.Text.Json;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Ground;
using Xunit;

namespace Provenance.Tests;

public class NavFixTests
{
    internal static ZoneFixes Zone(string entries) =>
        NavFixTable.Read("""{"format":1,"builder":6,"zones":{"132":{"entries":[""" + entries + "]}}}").For(132);
    private const string Block = """{"id":"wall","kind":"block","box":{"min":[3,-1,3],"max":[7,1,7]},"why":"Closed passage"}""";
    private const string Cost = """{"id":"road","kind":"cost","poly":{"y":[-1,1],"xz":[[1,1],[7,1],[7,7],[1,7]]},"factor":4,"why":"Prefer the road"}""";

    [Fact]
    public void OnlyBuildInputsTouchingTheTileChangeItsFingerprint()
    {
        var scene = new ZoneScene.Builder().Floor(0, 0, 80, 16, 0).Build();
        var settings = GroundSettings.Game with { TileCells = 80 };
        var here = settings.TileOf(new(5, 0, 5));
        var away = settings.TileOf(new(75, 0, 5));
        ulong Print(TileCoord tile, string entries) => TileFingerprint.Of(scene, tile, settings, fixes: Zone(entries));
        Assert.NotEqual(Print(here, ""), Print(here, Block));
        Assert.Equal(Print(away, ""), Print(away, Block));
        Assert.Equal(Print(here, Block), Print(here, Cost + "," + Block.Replace("Closed passage", "Edited reason")));
        Assert.Equal(Print(here, Cost), Print(here, ""));
    }

    [Fact]
    public void InvalidTablesCannotSilentlyChangeTheMap()
    {
        Assert.Throws<JsonException>(() => NavFixTable.Read("""{"format":2,"builder":6,"zones":{}}"""));
        Assert.Throws<JsonException>(() => Zone(Block + "," + Block));
        Assert.Throws<JsonException>(() => Zone(Cost.Replace("[7,7]", "[2,2]")));
        Assert.Throws<JsonException>(() => Zone(Cost.Replace("[7,7]", "[7,7,7]")));
    }

    [Theory]
    [InlineData(4, false, true)]
    [InlineData(0, false, true)]
    [InlineData(-1, false, false)]
    [InlineData(7, false, false)]
    [InlineData(4, true, false)]
    public void AuthoredDropsAreOneWayDownAtMostSixYalms(int landingHeight, bool both, bool valid)
    {
        var entry = $$"""{"id":"ledge","kind":"link","type":"drop","from":[0,6,0],"to":[1,{{landingHeight}},0],"both":{{(both ? "true" : "false")}},"why":"Measured landing"}""";
        if (valid) Assert.Single(Zone(entry).Entries);
        else Assert.Throws<JsonException>(() => Zone(entry));
    }

    [Theory]
    [InlineData(6.2f, 0.2f, 6.4f, 0f, false)]
    [InlineData(0.3f, 0.2f, 0f, 0.4f, false)]
    [InlineData(6.2f, 0.2f, 5.8f, 0.2f, true)]
    public void AJoinedDropUsesThePlatformsActualHeights(float fromY, float toY, float upperFloor, float landingFloor, bool safe)
    {
        var fixes = Zone(JsonSerializer.Serialize(new
        {
            id = "ledge", kind = "link", type = "drop", from = new[] { 5f, fromY, 5f }, to = new[] { 17f, toY, 5f },
            both = false, why = "Measured ledge",
        }));
        var link = Assert.Single(fixes.Entries).Link!.Value;
        var scene = new ZoneScene.Builder().Floor(0, 0, 8, 12, upperFloor).Floor(12, 0, 21, 12, landingFloor).Build();
        var settings = GroundSettings.Game with { TileCells = 80 };
        using var map = new GroundMap(settings);
        foreach (var coord in GroundTileBuilder.TilesToBuild(scene, settings, fixes))
            map.Add(new GroundTileBuilder(settings).Build(scene, coord, fixes: fixes));

        var ends = map.JoinedLinkEnds(link);
        Assert.True(ends.HasValue);
        Assert.Equal(safe, NavFixTable.ValidDropHeight(ends.Value.From, ends.Value.To));
    }

    [Fact]
    public void CostUsesTheLengthThatActuallyCrossesTheVolume()
    {
        var fixes = Zone(Cost);
        Assert.Equal(18f, fixes.Extra(new(0, 0, 4), new(10, 0, 4)), 3);
        Assert.Equal(0f, fixes.Extra(new(0, 5, 4), new(10, 5, 4)));
    }

    [Fact]
    public void AValidatedFootprintIsIndependentOfItsSourceArray()
    {
        Vector2[] points = [new(0, 0), new(0, 4), new(4, 4), new(4, 0)];
        var volume = new FixVolume(points, -1, 1);
        Assert.Equal(Vector2.Zero, points[0]);
        Array.Fill(points, new Vector2(100));
        Assert.True(volume.Contains(new(2, 0, 2)));
    }

    [Fact]
    public void ABlockRemovesJustItsFloorAndAnAuthoredFloorBridgesAGap()
    {
        var scene = new ZoneScene.Builder().Floor(0, 0, 10, 16, 0).Floor(16, 0, 32, 16, 0).Build();
        var settings = GroundSettings.Game with { TileCells = 80 };
        const string floor = """{"id":"bridge","kind":"floor","box":{"min":[8,-0.2,8],"max":[18,0,14]},"why":"Missing crossing"}""";
        using var map = new GroundMap(settings);
        var builder = new GroundTileBuilder(settings);
        var fixes = Zone(Block + "," + floor);
        foreach (var coord in GroundTileBuilder.TilesToBuild(scene, settings, fixes))
        {
            var tile = builder.Build(scene, coord, fixes: fixes);
            Assert.Equal(TileFingerprint.Of(scene, coord, settings, fixes: fixes), tile.Fingerprint);
            map.Add(tile);
        }
        Assert.Null(map.HeightAt(5, 5, 0, 1));
        Assert.NotNull(map.HeightAt(5, 12, 0, 1));
        Assert.True(map.FindPath(new(4, 0, 10), new(22, 0, 10)).IsComplete);
    }

    [Fact]
    public void SuppressionRemovesGeneratedLinkWhileExplicitReplacementStays()
    {
        var scene = new ZoneScene.Builder().Floor(0, 0, 8, 10, 0).Floor(12, 0, 20, 10, 0).Build();
        var settings = GroundSettings.Game with { TileCells = 80 };
        var from = new Vector3(7, 0, 6);
        var to = new Vector3(13, 0, 6);
        GroundLink[] generated = [new(from, to, LinkKind.Drop, false, 67)];
        const string suppress = """{"id":"bad-drop","kind":"suppress","what":"link","box":{"min":[6,-1,4],"max":[8,1,8]},"why":"Landing is blocked"}""";
        const string link = """{"id":"known-step","kind":"link","type":"walk-over","from":[7,0,6],"to":[13,0,6],"both":true,"why":"Verified ramp"}""";
        GroundMap Build(string entries)
        {
            var map = new GroundMap(settings);
            var fixes = Zone(entries);
            foreach (var tile in GroundTileBuilder.TilesToBuild(scene, settings))
                map.Add(new GroundTileBuilder(settings).Build(scene, tile, generated, fixes));
            return map;
        }
        using var original = Build("");
        using var blocked = Build(suppress);
        using var corrected = Build(suppress + "," + link);
        var west = new Vector3(3, 0, 6);
        var east = new Vector3(17, 0, 6);
        Assert.Equal(67u, Assert.Single(original.FindPath(west, east).Links).Link);
        Assert.False(blocked.FindPath(west, east).IsComplete);
        var back = corrected.FindPath(east, west);
        Assert.True(back.IsComplete);
        var replacement = Zone(link).Entries[0].Link!.Value;
        Assert.Equal(replacement.Id, Assert.Single(back.Links).Link);
        Assert.True(corrected.LinkJoined(replacement));
    }

    [Fact]
    public void NearbyGroundOnAnotherTileCannotValidateADetachedStart()
    {
        var settings = GroundSettings.Game with { TileCells = 80 };
        var scene = new ZoneScene.Builder().Floor(1, 0, 6, 12, 0).Floor(16, 0, 29, 12, 0).Build();
        var link = new GroundLink(new(15.98f, 0, 6), new(24, 0, 6), LinkKind.WalkOver, false, 42);
        using var map = new GroundMap(settings);
        foreach (var tile in GroundTileBuilder.TilesToBuild(scene, settings))
            map.Add(new GroundTileBuilder(settings).Build(scene, tile, [link]));
        Assert.NotNull(map.Nearest(link.From, GroundLink.Reach, GroundLink.Reach, walkOnly: true));
        Assert.False(map.LinkJoined(link));
    }

    [Fact]
    public void AnAuthoredFloorCanSupplyAnEntireMissingTileInsideTheZone()
    {
        var settings = GroundSettings.Game with { TileCells = 80 };
        var scene = new ZoneScene.Builder().Floor(0, 0, 8, 10, 0).Floor(46, 0, 54, 10, 0).Build();
        var middle = settings.TileOf(new(22, 0, 4));
        const string floor = """{"id":"floor","kind":"floor","box":{"min":[18,-0.2,1],"max":[29,0,9]},"why":"Missing ground"}""";
        var fixes = Zone(floor);
        Assert.DoesNotContain(middle, GroundTileBuilder.TilesToBuild(scene, settings));
        Assert.Contains(middle, GroundTileBuilder.TilesToBuild(scene, settings, fixes));
        using var map = new GroundMap(settings);
        map.Add(new GroundTileBuilder(settings).Build(scene, middle, fixes: fixes));
        Assert.NotNull(map.HeightAt(22, 4, 0, 1));
    }
}
