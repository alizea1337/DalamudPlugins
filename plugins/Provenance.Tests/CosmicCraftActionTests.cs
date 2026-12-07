using System;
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

    [Fact]
    public void RefilledDutySlotCanServeTheThirdCraftOfTheSameWorkbenchBatch()
    {
        Assert.Equal(0, CosmicCraftActions.Allowance(2, 2, useLiveCharges: false));
        var allowance = CosmicCraftActions.Allowance(2, 2, useLiveCharges: true);
        Assert.Equal(0, CosmicCraftActions.Remaining(allowance, 0));
        Assert.Equal(2, CosmicCraftActions.Remaining(allowance, 2));
        Assert.Equal(0, CosmicCraftActions.Allowance(0, 0, useLiveCharges: true));
    }

    [Theory]
    [InlineData(2, 2, false, false, SteadyHandConfirmation.Wait)]
    [InlineData(2, 2, true, true, SteadyHandConfirmation.Unconfirmed)]
    [InlineData(2, 3, false, false, SteadyHandConfirmation.Wait)]
    [InlineData(2, 3, false, true, SteadyHandConfirmation.Unconfirmed)]
    [InlineData(2, 3, true, true, SteadyHandConfirmation.Applied)]
    [InlineData(2, 4, true, true, SteadyHandConfirmation.Unconfirmed)]
    public void SteadyHandRequiresItsSynthesisStepAndStatus(int before, int step, bool effect, bool expired, SteadyHandConfirmation expected)
        => Assert.Equal(expected, CosmicCraftActions.ConfirmSteadyHand(before, step, effect, expired));

    [Theory]
    [InlineData(100363u)] // Rapid Synthesis
    [InlineData(100355u)] // Hasty Touch
    [InlineData(100451u)] // Daring Touch
    public void ChanceActionsNeedTheEffectOnTheirOwnStepEvenAfterAConfirmedOpener(uint action)
    {
        Assert.Equal(SteadyHandConfirmation.Applied, CosmicCraftActions.ConfirmSteadyHand(2, 3, true, false));
        Assert.True(CosmicCraftActions.CanUseAtCurrentStep(action, steadyHandActive: true));
        Assert.False(CosmicCraftActions.CanUseAtCurrentStep(action, steadyHandActive: false));
        Assert.True(CosmicCraftActions.CanUseAtCurrentStep(100001, steadyHandActive: false)); // Basic Synthesis
    }

    [Fact]
    public void UseASolverAnswerOnlyForTheStepAndReadingItWasRequestedFor()
    {
        var start = default(CraftReading) with { Quality = 200, Cp = 540, ConditionCode = 1 };
        Assert.Equal(ReplanValidity.Current, Replanning.CheckStep(3, start, 3, start, TimeSpan.Zero));
        Assert.Equal(ReplanValidity.ReadAgain, Replanning.CheckStep(3, start, 3, start with { ConditionCode = 5 }, TimeSpan.Zero));
        Assert.Equal(ReplanValidity.ReadAgain, Replanning.CheckStep(3, start, 3, start with { Cp = 510 }, TimeSpan.Zero));
        Assert.Equal(ReplanValidity.StepChanged, Replanning.CheckStep(3, start, 4, start, TimeSpan.Zero));
        // Unreadable step data is read again for a moment before it counts as a change (CraftStepReadTests).
        Assert.Equal(ReplanValidity.StepChanged, Replanning.CheckStep(3, start, -1, default, Replanning.StepReread));
    }
}
