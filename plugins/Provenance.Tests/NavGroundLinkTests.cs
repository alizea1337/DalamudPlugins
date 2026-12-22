using System;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Ground;
using Xunit;

namespace Provenance.Tests;

/// <summary>Links (drops, lifts, shards...) carried by the tiles of the ground map.</summary>
public class NavGroundLinkTests
{
    private static readonly GroundSettings Small = GroundSettings.Game with { TileCells = 80 };

    /// <summary>Two floors a gap apart: 0..10 and 14..30 along X.</summary>
    private static ZoneScene Gap() => new ZoneScene.Builder().Floor(0, 0, 10, 16, 0).Floor(14, 0, 30, 16, 0).Build();

    private static GroundMap Build(ZoneScene scene, params GroundLink[] links)
    {
        var map = new GroundMap(Small);
        var builder = new GroundTileBuilder(Small);
        foreach (var tile in GroundTileBuilder.TilesToBuild(scene, Small)) map.Add(builder.Build(scene, tile, links));
        return map;
    }

    [Fact]
    public void AOneWayLinkAcrossAGapIsTakenOnlyItsWay()
    {
        var drop = new GroundLink(new Vector3(9, 0, 8), new Vector3(20, 0, 8), LinkKind.Drop, BothWays: false, Id: 42);
        using var map = Build(Gap(), drop);

        var there = map.FindPath(new Vector3(4, 0, 8), new Vector3(24, 0, 8));
        var back = map.FindPath(new Vector3(24, 0, 8), new Vector3(4, 0, 8));

        Assert.Equal(PathEnd.Complete, there.End);
        var (corner, id, kind) = Assert.Single(there.Links);
        Assert.Equal(LinkKind.Drop, kind);
        Assert.Equal(42u, id);
        Assert.True(Vector3.Distance(there.Corners[corner], drop.From) < 1.1f, $"the link starts at its corner, got {there.Corners[corner]}");
        Assert.True(Vector3.Distance(there.Corners[corner + 1], drop.To) < 1.1f, $"and lands at the next, got {there.Corners[corner + 1]}");
        Assert.Equal(PathEnd.Unreachable, back.End);
        Assert.Empty(back.Links);
    }

    [Fact]
    public void ALinkBothWaysIsTakenBothWays()
    {
        var lift = new GroundLink(new Vector3(9, 0, 8), new Vector3(15, 0, 8), LinkKind.Lift, BothWays: true, Id: 7);
        using var map = Build(Gap(), lift);

        Assert.Equal(PathEnd.Complete, map.FindPath(new Vector3(24, 0, 8), new Vector3(4, 0, 8)).End);
    }

    [Theory]
    [InlineData(LinkKind.Door, true, false, true)]
    [InlineData(LinkKind.Door, false, false, false)] // it leads off the patch only
    [InlineData(LinkKind.Door, true, true, false)] // the character missed it
    [InlineData(LinkKind.Lift, true, false, false)] // the trip planner's to take
    public void AClosedPatchADoorLeadsOntoIsNearestGroundOnlyWhereCrossingsCount(LinkKind kind, bool bothWays, bool missed, bool found)
    {
        using var map = Build(Gap(), new GroundLink(new Vector3(20, 0, 8), new Vector3(9, 0, 8), kind, bothWays, Id: 7));
        if (missed) map.RejectLink(7);
        Vector3 from = new(4, 0, 8), beyond = new(24, 0, 8);

        Assert.Null(map.NearestJoined(beyond, 3, 3, from));
        Assert.Equal(found, map.NearestJoined(beyond, 3, 3, from, crossings: true) != null);
    }

    [Fact]
    public void ATileCarriesOnlyLinksStartingInItAndEndingNear()
    {
        var near = new GroundLink(new Vector3(9, 0, 8), new Vector3(20, 0, 8), LinkKind.Drop, false, 1);
        var far = new GroundLink(new Vector3(9, 0, 8), new Vector3(60, 0, 8), LinkKind.Shard, true, 2);

        Assert.True(near.CarriedBy(new TileCoord(0, 0), Small));
        Assert.False(near.CarriedBy(new TileCoord(1, 0), Small));
        Assert.False(far.CarriedBy(new TileCoord(0, 0), Small));
    }

    [Fact]
    public void MovingALinkChangesTheFingerprintOfTheTileThatCarriesItAndNoOther()
    {
        var scene = Gap();
        var link = new GroundLink(new Vector3(9, 0, 8), new Vector3(20, 0, 8), LinkKind.Drop, false, 1);
        var moved = link with { From = new Vector3(9, 0, 9) };
        var far = link with { To = new Vector3(60, 0, 8) };
        TileCoord carrier = new(0, 0), landing = new(1, 0);

        var none = TileFingerprint.Of(scene, carrier, Small);
        Assert.NotEqual(none, TileFingerprint.Of(scene, carrier, Small, new[] { link }));
        Assert.NotEqual(TileFingerprint.Of(scene, carrier, Small, new[] { link }), TileFingerprint.Of(scene, carrier, Small, new[] { moved }));
        Assert.Equal(TileFingerprint.Of(scene, landing, Small), TileFingerprint.Of(scene, landing, Small, new[] { link }));
        // A link too long for a tile is not part of it.
        Assert.Equal(none, TileFingerprint.Of(scene, carrier, Small, new[] { far }));
        // Built with the link, the tile says so in its fingerprint.
        Assert.Equal(TileFingerprint.Of(scene, carrier, Small, new[] { link }), new GroundTileBuilder(Small).Build(scene, carrier, new[] { link }).Fingerprint);
    }

    /// <summary>
    /// A small ledge near a tile's edge (one polygon, four walls) above a floor in the next tile, the shape of Outer La
    /// Noscea's tile (-48, -35) with its fifteen drops. Detour sets aside two links for a connection that ends outside its
    /// tile but uses three, and DotRecast doesn't check for running out, so adding the second tile threw.
    /// </summary>
    private static ZoneScene LedgeOverTheNextTile() => new ZoneScene.Builder().Floor(11, 4, 14, 8, 2).Floor(17, 0, 30, 12, 0).Build();

    private static GroundLink[] EightDrops() => Enumerable.Range(0, 8)
        .Select(i => new GroundLink(new Vector3(12.5f, 2, 4.8f + i * 0.4f), new Vector3(20, 0, 2 + i), LinkKind.Drop, false, (uint)(100 + i)))
        .ToArray();

    [Fact]
    public void ManyDropsFromASmallLedgeIntoTheNextTileAllJoin()
    {
        var drops = EightDrops();
        using var map = Build(LedgeOverTheNextTile(), drops);

        Assert.All(drops, d => Assert.True(map.LinkJoined(d), $"drop {d.Id} joined at both ends"));
        var down = map.FindPath(new Vector3(12.5f, 2, 6), new Vector3(25, 0, 6));
        Assert.Equal(PathEnd.Complete, down.End);
        Assert.Single(down.Links);
    }

    [Fact]
    public void ALedgeSavedWithDetoursOwnLinkCountGetsRoomWhenLoaded()
    {
        var scene = LedgeOverTheNextTile();
        var drops = EightDrops();
        var builder = new GroundTileBuilder(Small);
        using var map = new GroundMap(Small);
        foreach (var coord in GroundTileBuilder.TilesToBuild(scene, Small))
        {
            var tile = builder.Build(scene, coord, drops);
            // As a tile was saved before it had room: Detour's own count, two links per connection that starts in it.
            if (tile.Data is { } data) data.header.maxLinkCount = DetoursOwnLinkCount(data);
            map.Add(GroundTile.FromBytes(tile.ToBytes(Small), Small));
        }

        Assert.All(drops, d => Assert.True(map.LinkJoined(d), $"drop {d.Id} joined at both ends"));
    }

    /// <summary>What DotRecast's builder counts for a tile whose connections all end outside it.</summary>
    private static int DetoursOwnLinkCount(DotRecast.Detour.DtMeshData data)
    {
        var count = 0;
        for (var p = 0; p < data.header.polyCount - data.header.offMeshConCount; p++)
        {
            var poly = data.polys[p];
            for (var i = 0; i < poly.vertCount; i++)
                count += (poly.neis[i] & DotRecast.Detour.DtDetour.DT_EXT_LINK) != 0 ? 3 : 1;
        }
        return count + 2 * data.header.offMeshConCount;
    }

    [Fact]
    public void ManyLinksBothWaysIntoASmallPatchOfTheNextTileAllJoin()
    {
        // A wide floor, and a small patch (one polygon, four walls) in the next tile that eight lifts reach.
        var scene = new ZoneScene.Builder().Floor(1, 1, 14, 14, 0).Floor(18, 4, 21, 8, 0).Build();
        var lifts = Enumerable.Range(0, 8)
            .Select(i => new GroundLink(new Vector3(12, 0, 2 + i * 1.4f), new Vector3(19.5f, 0, 4.8f + i * 0.4f), LinkKind.Lift, true, (uint)(200 + i)))
            .ToArray();
        using var map = Build(scene, lifts);

        Assert.All(lifts, l => Assert.True(map.LinkJoined(l), $"lift {l.Id} joined at both ends"));
        var back = map.FindPath(new Vector3(19.5f, 0, 6), new Vector3(4, 0, 8));
        Assert.Equal(PathEnd.Complete, back.End);
        Assert.Single(back.Links);
    }

    [Fact]
    public void ABothWaysLinkChangesTheFingerprintOfTheTileItLandsIn()
    {
        var scene = Gap();
        var lift = new GroundLink(new Vector3(9, 0, 8), new Vector3(20, 0, 8), LinkKind.Lift, true, 1);
        TileCoord landing = new(1, 0);

        Assert.NotEqual(TileFingerprint.Of(scene, landing, Small), TileFingerprint.Of(scene, landing, Small, new[] { lift }));
        Assert.Equal(TileFingerprint.Of(scene, landing, Small, new[] { lift }), new GroundTileBuilder(Small).Build(scene, landing, new[] { lift }).Fingerprint);
    }

    [Fact]
    public void ATileDetourFailsOnIsLeftOutCleanlyAndItsPlaceCanBeFilledAgain()
    {
        // The patch's tile built without the lifts keeps no room for their ways back (as a tile built before it did): the
        // tile with the lifts makes DotRecast throw halfway through joining it.
        var scene = new ZoneScene.Builder().Floor(1, 1, 14, 14, 0).Floor(18, 4, 21, 8, 0).Build();
        var lifts = Enumerable.Range(0, 8)
            .Select(i => new GroundLink(new Vector3(12, 0, 2 + i * 1.4f), new Vector3(19.5f, 0, 4.8f + i * 0.4f), LinkKind.Lift, true, (uint)(200 + i)))
            .ToArray();
        TileCoord floor = new(0, 0), patch = new(1, 0);
        var builder = new GroundTileBuilder(Small);
        using var map = new GroundMap(Small);
        map.Add(builder.Build(scene, patch));

        Assert.Throws<InvalidOperationException>(() => map.Add(builder.Build(scene, floor, lifts)));

        Assert.False(map.Has(floor));
        Assert.NotNull(map.Nearest(new Vector3(19.5f, 0, 6), 1, 2));
        // Nothing of the failed tile is left in Detour: its place takes a tile again, and the patch still joins nothing to it.
        map.Add(builder.Build(scene, floor));
        Assert.Equal(PathEnd.Complete, map.FindPath(new Vector3(4, 0, 4), new Vector3(10, 0, 10)).End);
        Assert.Equal(PathEnd.Unreachable, map.FindPath(new Vector3(19.5f, 0, 6), new Vector3(4, 0, 8)).End);
    }

    [Fact]
    public void TheLinksAFailedTileTookFromItsNeighbourAreFreeAgain()
    {
        // The patch keeps room for the ways back of eight lifts. A floor with sixteen uses that room up and fails halfway:
        // the floor with the eight joins afterwards only if the links the failed one took from the patch were freed.
        var scene = new ZoneScene.Builder().Floor(1, 1, 14, 14, 0).Floor(18, 4, 21, 8, 0).Build();
        GroundLink[] Lifts(int count) => Enumerable.Range(0, count)
            .Select(i => new GroundLink(new Vector3(12, 0, 1.5f + i * 12f / count), new Vector3(19.5f, 0, 4.6f + i * 3f / count), LinkKind.Lift, true, (uint)(300 + i)))
            .ToArray();
        var eight = Lifts(8);
        TileCoord floor = new(0, 0), patch = new(1, 0);
        var builder = new GroundTileBuilder(Small);
        using var map = new GroundMap(Small);
        map.Add(builder.Build(scene, patch, eight));

        Assert.Throws<InvalidOperationException>(() => map.Add(builder.Build(scene, floor, Lifts(16))));
        map.Add(builder.Build(scene, floor, eight));

        Assert.All(eight, l => Assert.True(map.LinkJoined(l), $"lift {l.Id} joined at both ends"));
        Assert.Equal(PathEnd.Complete, map.FindPath(new Vector3(19.5f, 0, 6), new Vector3(4, 0, 8)).End);
    }
}
