using System;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Crafting;
using Xunit;

namespace Provenance.Tests;

public class HybridForecastTests
{
    private static readonly RecipeInfo Ordinary = new(7, 42, Job.Carpenter, 100, 0, 1, false, [], CanHq: true);
    private static readonly RaphaelSolution Plan = new([100002, 100001], 500, 500, 100, new(80, 20, 120, 400, 100, 400, 100));

    [Fact]
    public void The_fixed_forecast_counts_ingredients_once_and_never_uses_an_extra_action()
    {
        var forecast = CraftForecast.Prepare(Ordinary, Plan, 15, false, true, false);
        Assert.NotNull(forecast);
        Assert.Equal(ForecastMethod.Fixed, forecast.Method);
        var trial = forecast.Sample(new Random(5));
        Assert.Equal(500, trial.Quality);
        Assert.Equal(100, trial.HqPercent);
        Assert.True(trial.Made);
        Assert.Equal(2, trial.Actions);
        Assert.Equal(0, trial.Risks);
    }

    [Fact]
    public void Finished_below_the_floor_and_unfinished_both_count_against_completion()
    {
        var plan = Plan with { MaxQuality = 1000 };
        var below = CraftForecast.Prepare(Ordinary with { RequiredQuality = 501 }, plan, 15, false, false, false)!;
        Assert.False(below.Sample(new Random(23)).Made);
        var attempts = new CraftSample[]
        {
            new(true, 1000, 100, 3, 0, 0),
            new(true, 500, 15, 5, 2, 1),
            new(false, 500, 0, 4, 0, 0),
            new(false, 1000, 0, 4, 1, 0),
        };
        var result = CraftSummary.From(attempts, 1000, 500);
        Assert.Equal(2, result.Made);
        Assert.Equal(2, result.MetTarget);
        Assert.Equal(1, result.Capped);
        Assert.Equal(750, result.MeanQuality);
        Assert.Equal(28.75, result.HqPercent);
        Assert.Equal(4, result.MeanActions);
        Assert.Equal(3, result.Risks);
        Assert.Equal(1, result.Misses);
        Assert.Null(CraftSummary.From([], 1000, 500).MeanQuality);
        Assert.Null(CraftSummary.From(attempts.AsSpan(2), 1000, 500).MeanQuality);
    }

    [Fact]
    public void The_offline_trial_refuses_unknown_rules_and_does_not_mutate_shared_settings()
    {
        Assert.Null(CraftForecast.Prepare(Ordinary, Plan, 0, true, false, false));
        Assert.Null(CraftForecast.Prepare(Ordinary, Plan with { Sim = null }, 15, true, false, false));
        Assert.Null(CraftForecast.Prepare(Ordinary, Plan with { Actions = [0] }, 15, true, false, false));
        Assert.Null(CraftForecast.Prepare(Ordinary, Plan with { FinalQuality = 72 }, 15, true, false, false));
        var forecast = CraftForecast.Prepare(Ordinary, Plan, 15, true, true, true)!;
        Assert.Equal(ForecastMethod.Adaptive, forecast.Method);
        Assert.Equal(forecast.Sample(new Random(27)), forecast.Sample(new Random(27)));
        Assert.False(Plan.Sim!.EnhancedGood);
    }

    [Fact]
    public void The_remaining_plan_can_need_an_edit_on_Normal_after_a_condition_changed_the_resources()
    {
        var water = Ordinary with { RecipeId = 35127, ItemId = 37699, Level = 90, Expert = true, CanHq = false, RequiredQuality = 13500 };
        var solution = new RaphaelSolution([100379, 4574, 19297, 4639, 100403, 100323, 100403, 19004, 100299,
            100299, 100299, 100299, 260, 19004, 100323, 260, 100339, 100323], 13509, 13620, 0,
            new(791, 60, 7480, 13500, 332, 346, 100));
        var forecast = CraftForecast.Prepare(water, solution, 435, true, false, true)!;
        var trial = forecast.Sample(new Random(40740003));
        Assert.True(trial.Made);
        Assert.Equal(13620, trial.Quality);
        Assert.Equal(0, trial.Risks);
    }

    private sealed class TentConditions : Random
    {
        private readonly double[] rolls = [.217, .673, .032, .461, .253, .273, .033, .083, .657];
        private int index;
        public override double NextDouble() => index < rolls.Length ? rolls[index++] : .80;
    }

    [Fact]
    public void The_cosmic_tent_uses_mission_reactions_even_with_the_ordinary_condition_set()
    {
        var tent = Ordinary with { RecipeId = 37510, ItemId = 49935 };
        var solution = new RaphaelSolution([100379, 4639, 4574, 260, 19297, 100403, 100299, 100403, 100403],
            1224, 960, 0, new(791, 25, 7128, 960, 316, 306, 100));
        var forecast = CraftForecast.Prepare(tent, solution, 15, true, false, true, cosmic: true)!;
        var trial = forecast.Sample(new TentConditions());
        Assert.True(trial.Made);
        Assert.Equal(960, trial.Quality);
        Assert.Equal(0, trial.Risks);
    }

    [Theory]
    [InlineData(SimAction.Observe, 2500)]
    [InlineData(SimAction.TrainedPerfection, 2500)]
    [InlineData(SimAction.RapidSynthesis, 2500)]
    [InlineData(SimAction.Innovation, 1250)]
    [InlineData(SimAction.StellarSteadyHand, 1250)]
    [InlineData(SimAction.FinalAppraisal, 1250)]
    public void The_estimated_miracle_clock_uses_the_same_move_durations_as_the_replay(SimAction action, int milliseconds)
        => Assert.Equal(milliseconds, CraftForecast.DurationMs(action));
}
