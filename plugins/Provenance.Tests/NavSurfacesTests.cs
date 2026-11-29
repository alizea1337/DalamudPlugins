using Provenance.Core.Logic.Nav;
using Xunit;

namespace Provenance.Tests;

/// <summary>The material rules on values the game's files really hold (the most common of each kind).</summary>
public class NavSurfacesTests
{
    [Theory]
    [InlineData(0x7004UL)]   // ordinary ground: by far the most common material
    [InlineData(0x2005UL)]   // a small thing only characters bump into
    [InlineData(0x7401UL)]   // ordinary rubble that happens to carry the "switched" bit
    [InlineData(0x0UL)]
    public void OrdinaryMaterialsArePlainSolid(ulong material) => Assert.Equal(Surface.None, Surfaces.Of(material));

    [Theory]
    [InlineData(0x207004UL, Surface.NoLanding)]
    [InlineData(0x102000UL, Surface.FlyThrough)]                                   // an unseen wall for walkers only
    [InlineData(0x800000UL, Surface.FlyThrough)]                                   // the unseen roof over water one dives in
    [InlineData(0x1202400UL, Surface.FlyThrough | Surface.NoLanding)]              // where flying turns into diving
    [InlineData(0x2007004UL, Surface.NoWalking)]                                   // a hole in an arena floor
    [InlineData(0xB000UL, Surface.Fishable)]                                       // fishable, but not the top of water
    [InlineData(0xB80DUL, Surface.SolidWater | Surface.Fishable)]
    [InlineData(0x20F80DUL, Surface.SolidWater | Surface.Fishable | Surface.NoLanding)]
    [InlineData(0xBC0DUL, Surface.DiveWater | Surface.FlyThrough | Surface.Fishable)]
    [InlineData(0x40BC0DUL, Surface.DiveWater | Surface.FlyThrough | Surface.Fishable)]
    [InlineData(0x2011UL, Surface.ZoneWall | Surface.NoLanding | Surface.NoWalking)]
    [InlineData(0x202411UL, Surface.ZoneWall | Surface.NoLanding | Surface.NoWalking)]
    public void EachBitGivesItsMeaning(ulong material, Surface expected) => Assert.Equal(expected, Surfaces.Of(material));

    [Fact]
    public void TheUpperHalfOfTheMaterialChangesNothingKnown()
        => Assert.Equal(Surfaces.Of(0x207004), Surfaces.Of(0xFFFF_FFFF_0020_7004));

    [Fact]
    public void WaterNeedsAllItsBits()
    {
        Assert.Equal(Surface.Fishable, Surfaces.Of(0xA800));       // one of the water bits missing
        Assert.Equal(Surface.None, Surfaces.Of(0x3800));
        Assert.Equal(Surface.None, Surfaces.Of(0x3C00));           // the diving bit alone doesn't make water
    }

    [Fact]
    public void OnlyInvisibleCollidersAreEverConditional()
    {
        Assert.Equal(Surface.Conditional, Surfaces.Of(0x2400, ColliderOrigin.Invisible));
        Assert.Equal(Surface.Conditional | Surface.NoLanding, Surfaces.Of(0x207400, ColliderOrigin.Invisible));
        // The same materials on the ground and on visible parts are ordinary: whole stretches of terrain carry them.
        Assert.Equal(Surface.NoLanding, Surfaces.Of(0x207400, ColliderOrigin.Terrain));
        Assert.Equal(Surface.None, Surfaces.Of(0x7401, ColliderOrigin.Part));
        Assert.Equal(Surface.None, Surfaces.Of(0x2400));
        // A zone wall carries the bit and is always there; on water the bit means diving.
        Assert.Equal(Surface.ZoneWall | Surface.NoLanding | Surface.NoWalking, Surfaces.Of(0x2411, ColliderOrigin.Invisible));
        Assert.Equal(Surface.DiveWater | Surface.FlyThrough | Surface.Fishable, Surfaces.Of(0xBC0D, ColliderOrigin.Invisible));
    }

    [Theory]
    [InlineData(0x2400UL, true)]
    [InlineData(0x7400UL, true)]
    [InlineData(0x8400UL, true)]     // a fishing spot's volume
    [InlineData(0x2405UL, true)]
    [InlineData(0x2411UL, false)]    // zone wall
    [InlineData(0x202411UL, false)]
    [InlineData(0xBC0DUL, false)]    // water one dives through
    [InlineData(0x7000UL, false)]
    [InlineData(0x2004UL, false)]
    public void SwitchedCollidersAreToldFromZoneWallsAndWater(ulong material, bool switched)
        => Assert.Equal(switched, Surfaces.IsSwitched(material));

    [Fact]
    public void FarSceneryDoesNotStopCharacters()
    {
        Assert.True(Surfaces.StopsCharacters(0x7004));
        Assert.True(Surfaces.StopsCharacters(0x2005));
        Assert.False(Surfaces.StopsCharacters(0x5000)); // sea stacks far off Limsa Lominsa
        Assert.False(Surfaces.StopsCharacters(0x8400));
    }
}
