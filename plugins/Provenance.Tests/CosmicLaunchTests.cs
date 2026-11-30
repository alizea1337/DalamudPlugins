using Provenance.Modules.Cosmic.Logic;
using Xunit;

namespace Provenance.Tests;

public class CosmicLaunchTests
{
    [Fact]
    public void OnlyAnEnabledMissionForSelectedClassesCanBeAdoptedAtLaunch()
    {
        var m = CosmicGatherTests.Gatherer(1, GatherGoal.Items, classJob: 17);
        Assert.Null(CosmicGoals.AdoptionProblem(m, [17], true, true));
        Assert.NotNull(CosmicGoals.AdoptionProblem(m, [18], true, true));
        Assert.NotNull(CosmicGoals.AdoptionProblem(m, [17], false, true));
        Assert.NotNull(CosmicGoals.AdoptionProblem(m, [17], true, false));
        var pair = m with { SecondClassJob = 12, Kinds = MissionKind.TwoClass };
        Assert.NotNull(CosmicGoals.AdoptionProblem(pair, [17], true, true));
    }

    [Fact]
    public void AManuallyAcceptedReplacementDoesNotBecomeTheRunsMission()
    {
        Assert.True(CosmicGoals.OwnsMission(27, 27, 0));
        Assert.True(CosmicGoals.OwnsMission(28, 0, 28));
        Assert.False(CosmicGoals.OwnsMission(30, 27, 28));
        Assert.False(CosmicGoals.OwnsMission(30, 0, 0));
    }

    [Fact]
    public void TakingAnActiveMissionRequiresExpBelowTheTargetOrTheCurrencyStillOwed()
    {
        var m = CosmicGatherTests.Gatherer(1, GatherGoal.Items, classJob: 17) with
        {
            Planet = Planet.Oizys,
            Reward = new(50, 0, 0, Planet.Oizys.ExplorationToken(), 3) { ExperienceModifiers = [5, 6, 7] },
        };
        Assert.True(CosmicGoals.AdvancesLevel(m, 89, 90));
        Assert.False(CosmicGoals.AdvancesLevel(m, 90, 90));
        Assert.False(CosmicGoals.AdvancesLevel(m with { Reward = new(0, 0, 0) }, 89, 90));
        Assert.True(CosmicGoals.FundsPurchase(m, Planet.Oizys.ExplorationToken(), 4, 3));
        Assert.False(CosmicGoals.FundsPurchase(m, Planet.Oizys.ExplorationToken(), 4, 4));
        Assert.False(CosmicGoals.FundsPurchase(m, Planet.Auxesia.ExplorationToken(), 4, 0));
        Assert.True(CosmicGoals.FundsPurchase(m, Planets.Cosmocredit, 4, 0));
        Assert.False(CosmicGoals.FundsPurchase(m, Planet.Oizys.Dronebit(), 4, 0));
    }
}
