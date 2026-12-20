using System.Collections.Generic;
using Provenance.Core.Logic.Crafting;
using Xunit;

namespace Provenance.Tests;

public class CraftResultTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_unfinished_rotation_has_no_HQ_chance_even_with_starting_quality(bool react)
    {
        var s = RaphaelSimTests.Rotations[0].Item1;
        var estimate = HqChance.Estimate(s, s.MaxQuality / 2, s.MaxQuality, [SimAction.BasicTouch], react, 10);
        Assert.Equal(0, estimate.HqPercent);
        Assert.Equal(0, estimate.MeanQuality);
    }

    [Fact]
    public void Only_required_HQ_or_applicable_reservations_need_a_selection_check()
    {
        var kept = new Dictionary<uint, int> { [42] = 2, [7] = 0 };
        Assert.False(CraftStartCheck.CheckSelection(false, false, [new(7, 1), new(8, 2)], kept));
        Assert.False(CraftStartCheck.CheckSelection(false, false, [new(42, 1)], null));
        Assert.True(CraftStartCheck.CheckSelection(false, false, [new(42, 1)], kept));
        Assert.True(CraftStartCheck.CheckSelection(true, false, [], null));
        Assert.True(CraftStartCheck.CheckSelection(false, true, [], null));
    }

    [Fact]
    public void Required_HQ_selection_must_match_the_actual_solver_input()
    {
        Assert.True(CraftStartCheck.IngredientsFit(3, (1, 2), (5, 5), plannedHq: 2));
        Assert.False(CraftStartCheck.IngredientsFit(3, (2, 1), (5, 5), plannedHq: 2));
        Assert.False(CraftStartCheck.IngredientsFit(3, (0, 3), (5, 5), plannedHq: 2));
        Assert.True(CraftStartCheck.IngredientsFit(3, (3, 0), (5, 5)));
    }

    [Fact]
    public void Required_output_waits_for_the_whole_new_yield_and_the_success_message()
    {
        var attempt = new CraftResult(42, 123, requiredCount: 8); // five in stock, yield three
        Assert.Equal(ResultStep.Wait, attempt.Resolve(false, true, false, 8));
        attempt.Observe(1158, 42, CraftSource.None);
        Assert.Equal(ResultStep.Wait, attempt.Resolve(false, true, false, 5));
        Assert.Equal(ResultStep.Wait, attempt.Resolve(false, true, false, 7));
        Assert.Equal(ResultStep.Wait, attempt.Resolve(true, true, false, 8));
        Assert.Equal(ResultStep.Count, attempt.Resolve(false, true, false, 8));
        Assert.Equal(ResultStep.QualityMiss, attempt.Resolve(false, true, true, 5));
        Assert.Equal(ResultStep.Unconfirmed, attempt.Resolve(false, true, true, null));
        attempt.Observe(5914, 42, CraftSource.None);
        Assert.Equal(ResultStep.Failed, attempt.Resolve(false, true, true, 8));
    }

    [Fact]
    public void An_attempt_only_accepts_its_dispatched_recipe_even_for_the_same_product()
    {
        var attempt = new CraftResult(42, 123);
        Assert.False(attempt.MatchesRecipe(0));
        Assert.False(attempt.MatchesRecipe(124));
        Assert.True(attempt.MatchesRecipe(123));
    }

    [Theory]
    [InlineData(1156, 42, CraftSource.Self, CraftOutcome.Created)]
    [InlineData(1157, 42, CraftSource.Other, CraftOutcome.Unknown)]
    [InlineData(1156, 42, CraftSource.None, CraftOutcome.Unknown)]
    [InlineData(1158, 42, CraftSource.None, CraftOutcome.Created)]
    [InlineData(1159, 42, CraftSource.Self, CraftOutcome.Created)]
    [InlineData(1159, 43, CraftSource.Self, CraftOutcome.Unknown)]
    [InlineData(1159, 0, CraftSource.Self, CraftOutcome.Unknown)]
    [InlineData(1154, 42, CraftSource.Self, CraftOutcome.Unknown)] // an action succeeded
    [InlineData(5902, 42, CraftSource.Self, CraftOutcome.Unknown)] // a trial, no item
    [InlineData(1160, 0, CraftSource.Self, CraftOutcome.Failed)]
    [InlineData(1161, 0, CraftSource.Self, CraftOutcome.Failed)]
    [InlineData(1177, 0, CraftSource.None, CraftOutcome.Failed)]
    [InlineData(5914, 42, CraftSource.None, CraftOutcome.Failed)]
    [InlineData(5915, 42, CraftSource.Other, CraftOutcome.Unknown)]
    public void Only_this_crafters_result_for_the_expected_product_counts(uint row, uint item, CraftSource source, CraftOutcome expected)
    {
        var attempt = new CraftResult(42, 123);
        attempt.Observe(row, item, source);
        Assert.Equal(expected, attempt.Outcome);
    }

    [Theory]
    [InlineData(0, false, true, false, ResultStep.Wait)] // notebook is back, result may still arrive
    [InlineData(0, false, true, true, ResultStep.Unconfirmed)]
    [InlineData(1158, true, true, false, ResultStep.Wait)]
    [InlineData(1158, true, true, true, ResultStep.Unconfirmed)] // never credit an unsettled craft
    [InlineData(1158, false, false, false, ResultStep.Wait)]
    [InlineData(1158, false, true, false, ResultStep.Count)]
    [InlineData(1177, false, true, false, ResultStep.Failed)]
    public void Closing_the_window_is_not_a_result(uint row, bool busy, bool notebookSettled, bool timedOut, ResultStep expected)
    {
        var attempt = new CraftResult(42, 123);
        attempt.Observe(row, 42, CraftSource.None);
        Assert.Equal(expected, attempt.Resolve(busy, notebookSettled, timedOut));
    }

    [Fact]
    public void A_duplicate_success_does_not_override_failure_or_carry_to_the_next_attempt()
    {
        var attempt = new CraftResult(42, 123);
        attempt.Observe(1158, 42, CraftSource.None);
        attempt.Observe(5914, 42, CraftSource.None);
        attempt.Observe(1158, 42, CraftSource.None);
        Assert.Equal(ResultStep.Failed, attempt.Resolve(false, true, false));
        Assert.Equal(ResultStep.Unconfirmed, new CraftResult(42, 123).Resolve(false, true, true));
    }

    [Fact]
    public void The_result_says_whether_the_crafted_item_came_out_HQ()
    {
        var hq = new CraftResult(42, 123);
        hq.Observe(1158, 42, CraftSource.None, highQuality: true);
        Assert.True(hq.Hq);

        var nq = new CraftResult(42, 123);
        nq.Observe(1158, 42, CraftSource.None);
        Assert.False(nq.Hq);
    }
}
