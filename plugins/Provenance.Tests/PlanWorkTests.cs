using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

public class PlanWorkTests
{
    private const uint Sand = 9100, Palate = 9200, Quartz = 9300, Ore = 9400;

    private static FakeCatalog Catalog()
    {
        var catalog = new FakeCatalog();
        catalog.SetSources(Palate, new ItemSources(Obtain.Fish, 0));
        catalog.SetSources(Quartz, new ItemSources(Obtain.Gather, 0));
        catalog.SetReducedFrom(Sand, Quartz, Palate);
        catalog.SetReducedFrom(Ore, Quartz);
        return catalog;
    }

    [Fact]
    public void AFishLineMakesTheRunFish()
        => Assert.Equal(RunWork.Fishing, PlanWork.Of([(Palate, Supply.Fish), (Quartz, Supply.Gather)], Catalog(), false));

    [Fact]
    public void GatheringAndCraftingAloneDoNotFish()
        => Assert.Equal(RunWork.None, PlanWork.Of([(Quartz, Supply.Gather), (Ore, Supply.Craft)], Catalog(), true));

    [Fact]
    public void AReductionFromAFishedCollectableFishesWhileFishingForReductionsIsOn()
    {
        Assert.Equal(RunWork.Fishing, PlanWork.Of([(Sand, Supply.Reduce)], Catalog(), fishForReduction: true));
        Assert.Equal(RunWork.None, PlanWork.Of([(Sand, Supply.Reduce)], Catalog(), fishForReduction: false));
    }

    [Fact]
    public void AReductionFromGatheredCollectablesOnlyDoesNotFish()
        => Assert.Equal(RunWork.None, PlanWork.Of([(Ore, Supply.Reduce)], Catalog(), fishForReduction: true));

    [Fact]
    public void AnEmptyPlanDoesNothingSpecial()
        => Assert.Equal(RunWork.None, PlanWork.Of([], Catalog(), true));
}
