using System.Numerics;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Maps;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// What stands where the character stands, for the debug log of a house's map: in the 0.35.3 report the house's map had no ground
/// where the character stood after entering, and the log could not say which of the 754 colliders took it away.
/// </summary>
public class SceneSpotTests
{
    private static readonly Vector3 Entrance = new(0.02f, 0f, 4.18f);

    [Fact]
    public void ItCountsTheCollidersByOriginAndNamesTheOnesRoundTheCharacter()
    {
        var builder = new ZoneScene.Builder().Floor(-12, -8, 12, 8, 0);
        var box = builder.Mesh(UnitShapes.Box);
        // Furniture by the door, read live: it covers the spot.
        builder.Place(box, Matrix4x4.CreateScale(1, 1, 1) * Matrix4x4.CreateTranslation(0, 1, 4), key: 0x1234_5678, materialId: 0x2005,
            materialMask: ulong.MaxValue, origin: ColliderOrigin.Live);
        // A cupboard at the far wall: not round the spot.
        builder.Place(box, Matrix4x4.CreateTranslation(10, 1, -6), key: 0x99, origin: ColliderOrigin.Live);
        var text = SceneSpot.Describe(builder.Build(), Entrance);
        Assert.Contains("3 placed colliders (1 ground, 0 parts, 0 invisible, 2 live)", text);
        Assert.Contains("12345678", text);
        Assert.Contains("live", text);
        Assert.DoesNotContain("99 ", text);
    }

    [Fact]
    public void NothingRoundTheSpotSaysSo()
    {
        var builder = new ZoneScene.Builder().Floor(20, 20, 30, 30, 0);
        Assert.Contains("nothing round the spot", SceneSpot.Describe(builder.Build(), Entrance));
    }

    [Fact]
    public void AtMostAFewAreNamedTheBiggestFirst()
    {
        var builder = new ZoneScene.Builder();
        var box = builder.Mesh(UnitShapes.Box);
        for (var i = 1; i <= 12; i++) builder.Place(box, Matrix4x4.CreateScale(i) * Matrix4x4.CreateTranslation(Entrance), key: (ulong)i, origin: ColliderOrigin.Live);
        var text = SceneSpot.Describe(builder.Build(), Entrance);
        Assert.Contains("key C ", text);
        Assert.DoesNotContain("key 1 ", text);
        Assert.Contains($"and {12 - SceneSpot.Most} more", text);
    }
}
