using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Ground;
using Xunit;

namespace Provenance.Tests;

public class NavJumpGeometryTests
{
    private static readonly GroundSettings Settings = GroundSettings.Game with { TileCells = 80 };

    private static GroundLink[] Links(ZoneScene scene, GroundSettings? settings = null, ZoneFixes? fixes = null)
    {
        settings ??= Settings;
        var builder = new GroundTileBuilder(settings);
        return GroundTileBuilder.TilesToBuild(scene, settings).SelectMany(c => builder.Build(scene, c, fixes: fixes).Links()).ToArray();
    }

    [Fact]
    public void ARunningJumpConnectsTwoFloorsAcrossATileBoundary()
    {
        var scene = new ZoneScene.Builder().Floor(1, 2, 15, 14, 0).Floor(17, 2, 31, 14, 0).Build();
        using var map = new GroundMap(Settings);
        var builder = new GroundTileBuilder(Settings);
        foreach (var coord in GroundTileBuilder.TilesToBuild(scene, Settings)) map.Add(builder.Build(scene, coord));

        var route = map.FindPath(new Vector3(5, 0, 8), new Vector3(25, 0, 8));

        Assert.Equal(PathEnd.Complete, route.End);
        Assert.Equal(LinkKind.Jump, Assert.Single(route.Links).Kind);
    }

    [Theory]
    [InlineData(1.2f, true, true)]
    [InlineData(2.4f, true, false)]
    [InlineData(6.5f, false, false)]
    public void OnlyMeasuredClimbsAndBoundedWalkOffsConnectTerraces(float rise, bool drop, bool jump)
    {
        var scene = new ZoneScene.Builder().Floor(1, 2, 15, 14, 0)
            .Block(new(15, -1, 2), new(31, rise, 14)).Build();
        var links = Links(scene);
        Assert.Equal(drop, links.Any(l => l.Kind == LinkKind.Drop && l.From.Y > l.To.Y));
        Assert.Equal(jump, links.Any(l => l.Kind == LinkKind.Jump && l.From.Y < l.To.Y));
        Assert.All(links, link => Assert.False(link.BothWays));
    }

    [Fact]
    public void ATooWideGapAndALowRoofBothPreventJumping()
    {
        var wide = new ZoneScene.Builder().Floor(1, 2, 15, 14, 0).Floor(19.2f, 2, 31, 14, 0).Build();
        Assert.Empty(Links(wide));
        var roof = new ZoneScene.Builder().Floor(1, 2, 15, 14, 0).Floor(17, 2, 31, 14, 0)
            .Block(new(9, 2.8f, 1), new(23, 3, 15)).Build();
        Assert.DoesNotContain(Links(roof), l => l.From.Y < 1 && l.To.Y < 1);
    }

    [Fact]
    public void AContinuousFloorHasNoJumpsAtTheSeams()
        => Assert.Empty(Links(new ZoneScene.Builder().Floor(-30, -3, 32, 20, 0).Build()));

    [Fact]
    public void TheSourceOwnsStableDirectionalIdsAndPersistsTheOriginalEnds()
    {
        var scene = new ZoneScene.Builder().Floor(1, 2, 15, 14, 0).Floor(17, 2, 31, 14, 0).Build();
        var builder = new GroundTileBuilder(Settings);
        var coord = new TileCoord(0, 0);
        var tile = builder.Build(scene, coord);
        var links = tile.Links().ToArray();
        Assert.NotEmpty(links);
        Assert.All(links, l => { Assert.Equal(coord, Settings.TileOf(l.From)); Assert.True(l.To.X > 16); });
        Assert.Equal(links.Length, links.Select(l => l.Id).Distinct().Count());
        Assert.Equal(links, builder.Build(scene, coord).Links().ToArray());
        Assert.Equal(links, GroundTile.FromBytes(tile.ToBytes(Settings), Settings).Links().ToArray());
    }

    [Fact]
    public void TheCacheCoversTheLandingBankAndAShippedSuppressionRemovesTheCrossing()
    {
        var coord = new TileCoord(0, 0);
        var scene = new ZoneScene.Builder().Floor(1, 2, 15, 14, 0).Floor(17, 2, 31, 14, 0).Build();
        var changed = new ZoneScene.Builder().Floor(1, 2, 15, 14, 0).Floor(17, 2, 31, 14, 0)
            .Block(new(19, 0, 4), new(20, 4, 11)).Build();
        var old = TileFingerprint.Of(scene, coord, Settings);
        Assert.NotEqual(old, TileFingerprint.Of(changed, coord, Settings));
        Assert.NotEqual(old, TileFingerprint.Of(scene, coord, Settings with { Jumps = new() { MaxDrop = 4 } }));
        var fixes = NavFixTable.Read("""{"format":1,"builder":7,"zones":{"1":{"entries":[{"id":"bad-gap","kind":"suppress","what":"link","box":{"min":[15,-1,0],"max":[17,2,16]},"why":"No crossing"}]}}}""").For(1);
        var tile = new GroundTileBuilder(Settings).Build(scene, coord, fixes: fixes);
        Assert.NotEqual(old, tile.Fingerprint);
        Assert.Empty(tile.Links());
    }

    [Fact]
    public void TheDropLimitAndFeetUseTheTriangleHeightsBetweenVoxelBoundaries()
    {
        var scene = new ZoneScene.Builder().Floor(1, 2, 13, 14, 0.03f).Floor(13, 2, 29, 14, 6.12f).Build();
        Assert.DoesNotContain(Links(scene), l => l.Kind == LinkKind.Drop);
        var safe = new ZoneScene.Builder().Floor(1, 2, 13, 14, 0.03f).Floor(13, 2, 29, 14, 5.92f).Build();
        var drops = Links(safe).Where(l => l.Kind == LinkKind.Drop).ToArray();
        Assert.NotEmpty(drops);
        Assert.All(drops, l =>
        {
            Assert.InRange(l.From.Y, 5.919f, 5.921f);
            Assert.InRange(l.To.Y, 0.029f, 0.031f);
            Assert.InRange(l.To.X, 10.3f, 13);
        });
    }

    [Fact]
    public void OnlyACrossingWithRoomForTheMountedArcAndItsFullLandingIsMarkedForRiding()
    {
        var wide = new ZoneScene.Builder().Floor(1, 2, 15, 14, 0).Floor(17, 2, 31, 14, 0).Build();
        var safe = Links(wide);
        Assert.Contains(safe, l => l.To.X > l.From.X && l.MountedSafe);
        var shortBank = new ZoneScene.Builder().Floor(1, 2, 15, 14, 0).Floor(17, 2, 20, 14, 0).Build();
        var shortLinks = Links(shortBank).Where(l => l.To.X > l.From.X).ToArray();
        Assert.NotEmpty(shortLinks);
        Assert.All(shortLinks, l => Assert.False(l.MountedSafe));
        var highFace = new ZoneScene.Builder().Floor(1, 2, 15, 14, 0).Block(new(15, -1, 2), new(31, 1.4f, 14)).Build();
        var up = Links(highFace).Where(l => l.To.Y > l.From.Y).ToArray();
        Assert.NotEmpty(up);
        Assert.All(up, l => Assert.False(l.MountedSafe));
        Assert.False(GroundLink.IsMountedSafe(0x60000034)); // generated before the mounted proof
        Assert.False(GroundLink.IsMountedSafe(0x80000034)); // authored
    }

    private static ZoneFixes Barrier(float bottom, float top)
    {
        var volume = new FixVolume([new(14, 0), new(16, 0), new(16, 16), new(14, 16)], bottom, top);
        return new([new NavFix("barrier", FixKind.Block, "Closed", volume.Bounds, volume)]);
    }

    [Fact]
    public void JumpsCannotBridgeABlockedVolumeButCanPassBelowOrAboveIt()
    {
        var pavement = new ZoneScene.Builder().Floor(1, 2, 30, 14, 0).Build();
        Assert.Empty(Links(pavement, fixes: Barrier(-1, 5)));
        var gap = new ZoneScene.Builder().Floor(1, 2, 14, 14, 0).Floor(16, 2, 30, 14, 0).Build();
        Assert.NotEmpty(Links(gap, fixes: Barrier(6, 7)));
        Assert.NotEmpty(Links(gap, fixes: Barrier(-3, -2)));
        Assert.Empty(Links(gap, fixes: Barrier(2.4f, 3))); // only head and shoulders pass through the fix
    }

    [Fact]
    public void ADropChecksItsBodyAndTheExtraGroundAMountCanCover()
    {
        var wide = new ZoneScene.Builder().Floor(1, 2, 15, 14, 0).Block(new(15, -1, 2), new(31, 2.4f, 14)).Build();
        Assert.Contains(Links(wide), l => l.Kind == LinkKind.Drop && l.MountedSafe);
        Assert.DoesNotContain(Links(wide, fixes: Barrier(1, 1.5f)), l => l.Kind == LinkKind.Drop);
        var shortBank = new ZoneScene.Builder().Floor(12.5f, 2, 15, 14, 0).Block(new(15, -1, 2), new(31, 2.4f, 14)).Build();
        var drops = Links(shortBank).Where(l => l.Kind == LinkKind.Drop).ToArray();
        Assert.NotEmpty(drops);
        Assert.All(drops, l => Assert.False(l.MountedSafe));
    }

    [Fact]
    public void ARoofOverTheMountedLandingChangesTheSourceTileAndLeavesAFootCrossing()
    {
        var clear = new ZoneScene.Builder().Floor(1, 2, 15, 14, 0).Floor(17, 2, 35, 14, 0).Build();
        var roof = new ZoneScene.Builder().Floor(1, 2, 15, 14, 0).Floor(17, 2, 35, 14, 0)
            .Block(new(21.5f, 2.2f, 1), new(23.5f, 2.6f, 15)).Build();
        var coord = new TileCoord(0, 0);
        Assert.NotEqual(TileFingerprint.Of(clear, coord, Settings), TileFingerprint.Of(roof, coord, Settings));
        var foot = new GroundTileBuilder(Settings).Build(roof, coord).Links().Where(l => l.Kind == LinkKind.Jump && l.To.X > l.From.X
            && System.MathF.Abs(l.To.Z - l.From.Z) < 0.1f).ToArray();
        Assert.NotEmpty(foot);
        Assert.All(foot, l => Assert.False(l.MountedSafe));
    }
}
