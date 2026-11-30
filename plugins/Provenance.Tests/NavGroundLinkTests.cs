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
}
