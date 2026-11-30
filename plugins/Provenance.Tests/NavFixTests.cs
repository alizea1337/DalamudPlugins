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

    [Fact]
    public void CostUsesTheLengthThatActuallyCrossesTheVolume()
    {
        var fixes = Zone(Cost);
        Assert.Equal(18f, fixes.Extra(new(0, 0, 4), new(10, 0, 4)), 3);
        Assert.Equal(0f, fixes.Extra(new(0, 5, 4), new(10, 5, 4)));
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
        Assert.NotEqual(67u, Assert.Single(back.Links).Link);
    }
}
