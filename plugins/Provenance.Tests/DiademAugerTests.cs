using Provenance.Modules.Diadem.Logic;
using Xunit;

namespace Provenance.Tests;

public class DiademAugerTests
{
    [Theory]
    [InlineData(9885, 16, 32040, 32034)] [InlineData(9886, 16, 32044, 32030)]
    [InlineData(9887, 16, 32042, 32031)] [InlineData(9888, 16, 32043, 32032)]
    [InlineData(9889, 16, 32041, 32033)] [InlineData(9890, 17, 32039, 32025)]
    [InlineData(9891, 17, 32035, 32029)] [InlineData(9892, 17, 32037, 32026)]
    [InlineData(9893, 17, 32038, 32027)] [InlineData(9894, 17, 32036, 32028)]
    public void EachLevelEightyCreatureReplacesOneOfItsFiveMaterials(uint name, uint job, uint artisanal, uint excluded)
    {
        var drops = DiademAugerDrops.For(name, job, 80);
        Assert.Equal(5, drops.Count);
        Assert.Contains(artisanal, drops);
        Assert.DoesNotContain(excluded, drops);
        Assert.Empty(DiademAugerDrops.For(name, job, 79));
        Assert.Empty(DiademAugerDrops.For(name, job == 16 ? 17u : 16u, 100));
    }

    [Fact]
    public void OldDiademCreaturesSpritesAndFishingJobsHaveNoEligibleDrop()
    {
        Assert.Empty(DiademAugerDrops.For(9306, 16, 100));
        Assert.Empty(DiademAugerDrops.For(9895, 17, 100));
        Assert.Empty(DiademAugerDrops.For(9885, 18, 100));
    }

    [Fact]
    public void TheFullDropFitsWithoutSpendingTheReservedBagSpace()
    {
        var drops = DiademAugerDrops.For(9885, 16, 100);
        Assert.False(DiademAugerDrops.Fits(drops, _ => 0, 6, 2));
        Assert.True(DiademAugerDrops.Fits(drops, _ => 0, 7, 2));
        Assert.True(DiademAugerDrops.Fits(drops, id => id == 32040 ? 984 : 0, 6, 2));
        Assert.False(DiademAugerDrops.Fits(drops, id => id == 32040 ? 1984 : 0, 6, 2));
        Assert.False(DiademAugerDrops.Fits(drops, _ => 200, 2, 2));
    }
}
