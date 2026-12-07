using Provenance.Core.Logic.Crafting;
using Xunit;

namespace Provenance.Tests;

/// <summary>Right before Synthesize: the Steady Hand charges the rotation was solved for against the balance now.</summary>
public sealed class SteadyHandOpeningTests
{
    [Fact]
    public void An_unchanged_balance_starts_the_craft()
        => Assert.Equal(OpeningStep.Proceed, SteadyHandOpening.Decide(plannedWith: 2, balance: 2, resolves: 0, zeroChosen: false));

    [Fact]
    public void A_changed_balance_is_solved_for_once_and_the_new_rotation_starts_the_craft()
    {
        Assert.Equal(OpeningStep.SolveForBalance, SteadyHandOpening.Decide(2, 1, 0, false));
        Assert.Equal(OpeningStep.Proceed, SteadyHandOpening.Decide(1, 1, 1, false));
    }

    [Fact]
    public void A_failed_resolve_falls_back_to_one_solve_without_charges_which_starts_the_craft_though_the_balance_is_higher()
    {
        Assert.Equal(OpeningStep.SolveWithout, SteadyHandOpening.Decide(plannedWith: -1, balance: 1, resolves: 1, zeroChosen: false));
        Assert.Equal(OpeningStep.Proceed, SteadyHandOpening.Decide(plannedWith: 0, balance: 1, resolves: 2, zeroChosen: true));
    }

    [Fact]
    public void A_balance_that_changes_again_after_the_resolve_falls_back_to_no_charges()
        => Assert.Equal(OpeningStep.SolveWithout, SteadyHandOpening.Decide(plannedWith: 1, balance: 0, resolves: 1, zeroChosen: false));

    [Fact]
    public void Nothing_valid_by_the_end_stops_before_Synthesize()
    {
        Assert.Equal(OpeningStep.Stop, SteadyHandOpening.Decide(plannedWith: -1, balance: 1, resolves: 2, zeroChosen: false));
        // Only a rotation explicitly chosen without charges may start on a higher balance.
        Assert.Equal(OpeningStep.Stop, SteadyHandOpening.Decide(plannedWith: 0, balance: 1, resolves: 2, zeroChosen: false));
    }
}
