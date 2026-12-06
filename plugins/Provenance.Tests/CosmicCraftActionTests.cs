using Provenance.Core.Logic.Crafting;
using Xunit;

namespace Provenance.Tests;

public class CosmicCraftActionTests
{
    [Fact]
    public void ScoreTiersShareOneMissionAllowanceAndOtherRecipesCannotUseIt()
    {
        (uint, int)[] tiers = [(41269, 2), (41269, 2), (41269, 2), (99, 7)];
        var actions = CosmicCraftActions.ForRecipe(38213, [38213u], tiers);
        Assert.Equal(2, actions.MaterialMiracle);
        Assert.Equal(0, actions.SteadyHand);
        Assert.Equal(default, CosmicCraftActions.ForRecipe(38214, [38213u], tiers));
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(9, 4)]
    public void RemainingBudgetRespectsBothTheMissionAndTheLiveSlot(int live, int expected)
    {
        var actions = CosmicCraftActions.ForRecipe(38213, [38213u], [(46843u, 4)]);
        Assert.Equal(expected, CosmicCraftActions.Remaining(actions.SteadyHand, live));
    }

    [Fact]
    public void ASubmittedMiracleWaitsForAnEffectOrARealChargeDropAndIsNeverSubmittedTwice()
    {
        Assert.Equal(MiracleDecision.Use, MiracleOpening.Decide(null, 2, false, true, false));
        Assert.Equal(MiracleDecision.Wait, MiracleOpening.Decide(2, 2, false, true, false));
        Assert.Equal(MiracleDecision.Wait, MiracleOpening.Decide(2, -1, false, false, false));
        Assert.Equal(MiracleDecision.Confirmed, MiracleOpening.Decide(2, 1, false, false, false));
        Assert.Equal(MiracleDecision.Confirmed, MiracleOpening.Decide(2, -1, true, false, false));
        Assert.Equal(MiracleDecision.Skip, MiracleOpening.Decide(2, 2, false, true, true));
    }

    [Fact]
    public void AnExistingEffectOrAnUnavailableSlotCannotSpendACharge()
    {
        Assert.Equal(MiracleDecision.Skip, MiracleOpening.Decide(null, 2, true, true, false));
        Assert.Equal(MiracleDecision.Skip, MiracleOpening.Decide(null, 0, false, true, false));
        Assert.Equal(MiracleDecision.Wait, MiracleOpening.Decide(null, -1, false, false, false));
        Assert.Equal(MiracleDecision.Skip, MiracleOpening.Decide(null, -1, false, false, true));
    }
}
