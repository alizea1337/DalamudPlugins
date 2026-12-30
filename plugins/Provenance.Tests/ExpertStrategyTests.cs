using System;
using Provenance.Core.Logic.Crafting;
using Xunit;
using static Provenance.Core.Logic.Crafting.CraftCondition;
using static Provenance.Core.Logic.Crafting.SimAction;

namespace Provenance.Tests;

public class ExpertStrategyTests
{
    private static readonly SimSettings Settings = new(791, 60, 11250, 31500, 332, 346, 100) { RequiredGain = 31500 };

    [Fact]
    public void Build_stacks_first_and_use_a_discount_when_the_bar_needs_a_full_repair()
    {
        var policy = new ExpertStrategy(Settings, 1523);
        var at = SimState.Start(Settings);
        Assert.Equal(Reflect, policy.Choose(at, Normal, 0, 100));
        Assert.True(RaphaelSim.TryUse(at, Reflect, Normal, Settings, out at));
        at.Durability = 10;
        at.Cp = 645;
        Assert.Equal(ImmaculateMend, policy.Choose(at, Pliant, 9, 91));
    }

    [Fact]
    public void A_certain_finish_beats_a_gamble_on_either_bar()
    {
        var policy = new ExpertStrategy(Settings, 1523);
        var at = SimState.Start(Settings);
        at.Combo = SimCombo.None;
        at.Progress = 11000;
        at.Durability = 5;
        at.Quality = 31500;
        Assert.Equal(BasicSynthesis, policy.Choose(at, Centered, 52, 1));
        at.Quality = 31400;
        Assert.Equal(DelicateSynthesis, policy.Choose(at, Centered, 52, 1));
        at.Cp = 0;
        Assert.Null(policy.Choose(at, Centered, 52, 1));
    }

    [Fact]
    public void A_miss_must_not_break_the_item_and_the_limit_must_stop_waiting()
    {
        var policy = new ExpertStrategy(Settings, 1523);
        var at = SimState.Start(Settings);
        at.Combo = SimCombo.None;
        at.Durability = 5;
        at.Cp = 0;
        at.TrainedPerfectionAvailable = false;
        Assert.Null(policy.Choose(at, Centered, 52, 50));
        Assert.Null(policy.Choose(at, Centered, 110, int.MaxValue));
        Assert.Null(policy.Choose(SimState.Start(Settings), Normal, 0, 0));
    }

    [Fact]
    public void The_closer_saves_durability_for_progress_and_checks_every_action()
    {
        var at = SimState.Start(Settings);
        at.Combo = SimCombo.None;
        at.Progress = 11000;
        at.Durability = 15;
        at.InnerQuiet = 10;
        at.Cp = 106;
        at.Quality = 31500 - 5190 - 1038;
        at.TrainedPerfectionAvailable = false;
        // Innovation, Trained Finesse, Great Strides, Byregot, Basic Synthesis.
        var plan = new SimAction[16];
        var count = ExpertFinish.Plan(Settings, at, Normal, plan);
        Assert.Equal(5, count);
        Assert.Contains(TrainedFinesse, plan[..count]);
        Assert.Equal(BasicSynthesis, plan[count - 1]);
        Assert.Equal(Settings.RequiredGain, Replanning.Quality(Settings, at, plan[..count], Normal));
        Assert.Equal(0, ExpertFinish.Plan(Settings, at, Normal, plan.AsSpan(0, 4)));
        at.Cp = 105;
        Assert.Equal(0, ExpertFinish.Plan(Settings, at, Normal, plan));
    }

    [Fact]
    public void Good_omen_lets_the_closer_spend_a_single_step_before_a_guaranteed_good()
    {
        var at = SimState.Start(Settings);
        at.Combo = SimCombo.None;
        at.Progress = 11000;
        at.Durability = 15;
        at.InnerQuiet = 10;
        at.Cp = 56;
        at.Innovation = 2;
        at.Quality = 31500 - 7785;
        var plan = new SimAction[8];
        Assert.Equal(3, ExpertFinish.Plan(Settings, at, GoodOmen, plan));
        Assert.Equal(GreatStrides, plan[0]);
        Assert.Equal(ByregotsBlessing, plan[1]);
        Assert.Equal(0, ExpertFinish.Plan(Settings, at, Normal, plan));
    }

    [Fact]
    public void Budget_a_longer_rotation_when_the_normal_plan_does_not_clear_the_floor()
    {
        Assert.Equal(65, ExpertStrategy.EstimatedActions(Settings));
        Assert.False(ExpertStrategy.CanStart(Settings, 32));
        Assert.True(ExpertStrategy.CanStart(Settings, 65));
        Assert.False(ExpertStrategy.CanStart(Settings with { BaseProgress = 0 }, int.MaxValue));
        Assert.False(ExpertStrategy.CanStart(Settings with { BaseQuality = 0 }, int.MaxValue));
    }

    [Fact]
    public void An_opt_out_after_a_suggestion_prevents_dispatch_even_when_it_would_succeed()
    {
        var policy = new ExpertStrategy(Settings, 1523);
        var at = SimState.Start(Settings);
        at.Combo = SimCombo.None;
        Assert.True(policy.CanSend(at, RapidSynthesis, Centered, true, 55));
        Assert.False(policy.CanSend(at, RapidSynthesis, Centered, false, 55));
        Assert.False(policy.CanSend(at, RapidSynthesis, Centered, true, 1));
        Assert.False(policy.CanSend(at, RapidSynthesis, Centered, true, 0));
        at.Quality = Settings.RequiredGain;
        at.Progress = 11000;
        Assert.True(policy.CanSend(at, BasicSynthesis, Normal, true, 1));
    }

    [Fact]
    public void Optional_quality_must_leave_a_real_finish_after_either_outcome()
    {
        var settings = Settings with { RequiredGain = 0 };
        var policy = new ExpertStrategy(settings, 1523);
        var at = SimState.Start(settings);
        at.TrainedPerfectionAvailable = false;
        at.Combo = SimCombo.None;
        at.Cp = 0;
        at.Durability = 45;
        at.Progress = settings.MaxProgress - 1800;
        // A hit would leave one synthesis, a miss would leave just four moves for five actions.
        Assert.False(policy.CanSend(at, RapidSynthesis, Centered, true, 6));
        Assert.Equal(BasicSynthesis, policy.Choose(at, Centered, 36, 6));
        at.Durability = 55;
        Assert.True(policy.CanSend(at, RapidSynthesis, Centered, true, 6));
        Assert.False(policy.CanSend(at, RapidSynthesis, Centered, true, 5));
        Assert.Equal(BasicSynthesis, policy.Choose(at, Centered, 36, 5));
    }

    [Fact]
    public void The_last_seven_CP_are_reserved_for_Careful_Synthesis()
    {
        var s = Settings with { RequiredGain = 0 };
        var at = SimState.Start(s);
        at.TrainedPerfectionAvailable = false;
        at.Combo = SimCombo.None;
        at.Cp = 7;
        at.Durability = 15;
        at.Progress = s.MaxProgress - 550;
        Assert.False(new ExpertStrategy(s, 1523).CanSend(at, Observe, Normal, true, 2));
        Assert.Equal(CarefulSynthesis, new ExpertStrategy(s, 1523).Choose(at, Normal, 62, 2));
    }

    [Fact]
    public void The_expert_uses_only_charges_still_available_for_this_craft()
    {
        var settings = Settings with { SteadyHandCharges = 1 };
        var policy = new ExpertStrategy(settings, 1523);
        var watch = new CraftWatch(settings, 0, settings.MaxQuality, 1523, true);
        watch.Used(RaphaelSim.Id(Reflect), Normal);
        watch.Used(RaphaelSim.Id(Veneration), Normal);
        Assert.Equal(StellarSteadyHand, policy.Choose(watch.Predicted, Normal, 2, 70));
        Assert.True(watch.LimitSteadyHand(0));
        Assert.False(policy.CanSend(watch.Predicted, StellarSteadyHand, Normal, true, 70));
        Assert.Equal(RapidSynthesis, policy.Choose(watch.Predicted, Centered, 2, 70));
    }

    [Fact]
    public void Discount_hunting_leaves_time_for_the_finish_and_stops_after_four_waits()
    {
        var policy = new ExpertStrategy(Settings, 1523);
        var at = SimState.Start(Settings);
        at.Combo = SimCombo.None;
        at.TrainedPerfectionAvailable = false;
        at.Durability = 5;
        at.Cp = 451;
        at.InnerQuiet = 3;
        for (var i = 0; i < 4; i++)
            Assert.Equal(Observe, policy.Choose(at, Normal, i + 10, 70 - i));
        Assert.Equal(ImmaculateMend, policy.Choose(at, Normal, 14, 66));
        Assert.Equal(ImmaculateMend, new ExpertStrategy(Settings, 1523).Choose(at, Normal, 14, 22));
    }

    [Fact]
    public void Missing_mission_time_never_authorises_a_long_rescue()
    {
        Assert.Null(CosmicCraftActions.SecondsLeft(0, 100, 100));
        Assert.Null(CosmicCraftActions.SecondsLeft(350, 100, 100));
        Assert.Equal(0, CosmicCraftActions.SecondsLeft(97, 100, 100));
        var seconds = CosmicCraftActions.SecondsLeft(200, 100, 100) - CosmicCraftActions.ReportMarginSeconds;
        Assert.Equal(85, seconds);
        Assert.Equal(0, Replanning.ActionBudget(null, 3, requireClock: true));
        Assert.Equal(0, Replanning.ActionBudget(double.NaN, 3, requireClock: true));
        Assert.Equal(0, Replanning.ActionBudget(100, double.NaN, requireClock: true));
        Assert.Equal(int.MaxValue, Replanning.ActionBudget(double.MaxValue, 3, requireClock: true));
        Assert.Equal(28, Replanning.ActionBudget(seconds, 3, requireClock: true));
        Assert.Equal(int.MaxValue, Replanning.ActionBudget(null, 3));
    }


    [Fact]
    public void The_estimate_reserves_the_longer_expert_route_only_when_that_route_can_run()
    {
        var shortPlan = new RaphaelSolution(new uint[32], 19800, 31500, 0, Settings);
        Assert.Equal(32, ExpertStrategy.PlannedActions(shortPlan, false));
        Assert.Equal(65, ExpertStrategy.PlannedActions(shortPlan, true));
        Assert.Equal(70, ExpertStrategy.PlannedActions(shortPlan with { Actions = new uint[70] }, true));
        Assert.Equal(32, ExpertStrategy.PlannedActions(shortPlan with { Sim = null }, true));
        Assert.Equal(32, ExpertStrategy.PlannedActions(shortPlan with { Sim = Settings with { BaseProgress = 0 } }, true));
    }


    [Fact]
    public void Reaching_the_required_minimum_protects_two_certain_steps_even_if_the_cap_is_higher()
    {
        var settings = Settings with { MaxQuality = 31520 };
        var strategy = new ExpertStrategy(settings, 1523);
        var at = SimState.Start(settings);
        at.Combo = SimCombo.None;
        at.Progress = 10700;
        at.Quality = 31500;
        at.Durability = 15;
        at.Cp = 0;
        at.TrainedPerfectionAvailable = false;

        Assert.Equal(BasicSynthesis, strategy.Choose(at, Normal, 50, 2));
        Assert.False(strategy.CanSend(at, HastyTouch, Normal, true, 2));
        Assert.True(strategy.CanSend(at, BasicSynthesis, Normal, true, 2));
        Assert.True(RaphaelSim.TryUse(at, BasicSynthesis, Normal, settings, out at));
        Assert.Equal(BasicSynthesis, strategy.Choose(at, Normal, 51, 1));
        Assert.True(RaphaelSim.TryUse(at, BasicSynthesis, Normal, settings, out at));
        Assert.True(at.Progress >= settings.MaxProgress);
    }


    [Fact]
    public void Take_a_certain_Delicate_finish_before_Good_expires()
    {
        var strategy = new ExpertStrategy(Settings, 1523);
        var at = SimState.Start(Settings);
        at.Combo = SimCombo.None;
        at.Progress = Settings.MaxProgress - 490;
        at.Quality = 31000;
        at.Durability = 5;
        at.Cp = 32;
        at.TrainedPerfectionAvailable = false;

        Assert.Equal(DelicateSynthesis, CraftGoal.Finish(Settings, at, Good));
        Assert.Null(CraftGoal.Finish(Settings, at, Normal));
        Assert.Equal(DelicateSynthesis, strategy.Choose(at, Good, 53, 2));
        Assert.True(strategy.CanSend(at, DelicateSynthesis, Good, true, 2));
        Assert.False(strategy.CanSend(at, TricksOfTheTrade, Good, true, 2));
    }
}
