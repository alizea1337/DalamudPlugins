using System;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Crafting;
using Xunit;

namespace Provenance.Tests;

public class CraftGoalTests
{
    private static readonly RecipeInfo Polish = new(38244, 1, Job.Alchemist, 100, 0, 1, false,
        Array.Empty<Ingredient>(), CanHq: false, RequiredQuality: 14200);

    [Fact]
    public void A_part_that_cannot_be_HQ_needs_the_full_minimum_even_with_HQ_switched_off()
    {
        Assert.Equal(14200, CraftGoal.Target(Polish, false));
    }

    [Fact]
    public void The_game_minimum_and_the_player_goal_are_distinct()
    {
        Assert.Equal(14200, CraftGoal.Target(Polish, true, 0));
        Assert.Equal(14200, CraftGoal.Target(Polish, false, 12000));
        Assert.Equal(14203, CraftGoal.Target(Polish, false, 14203));
        Assert.Null(CraftGoal.Target(Polish, true));
        Assert.Equal(31500, CraftGoal.Target(Polish with { RecipeId = 38252, Expert = true, RequiredQuality = 31500 }, false));
        var ordinary = Polish with { RequiredQuality = 0 };
        Assert.Equal(0, CraftGoal.Target(ordinary, false));
        Assert.Null(CraftGoal.Target(ordinary with { CanHq = true }, true));
        Assert.Equal(0, CraftGoal.Target(ordinary, true, 0));
    }

    [Fact]
    public void The_fixed_plan_must_reach_the_minimum_with_its_starting_quality_counted_once()
    {
        var shortByOne = new RaphaelSolution([100001], 14199, 14204, 1000);
        Assert.False(CraftGoal.CanAttempt(Polish, shortByOne));
        Assert.False(CraftGoal.CanAttempt(Polish, shortByOne with { FinalQuality = -1 }));
        Assert.False(CraftGoal.CanAttempt(Polish, shortByOne with { FinalQuality = 14300, MaxQuality = 14199 }));
        Assert.False(CraftGoal.CanAttempt(Polish, shortByOne with { FinalQuality = 14200, Actions = [] }));
        Assert.True(CraftGoal.CanAttempt(Polish, shortByOne with { FinalQuality = 14200 }));
        Assert.True(CraftGoal.CanAttempt(Polish with { RequiredQuality = 0 }, shortByOne with { FinalQuality = -1 }));
    }

    [Fact]
    public void The_timer_cannot_make_a_failed_finish_beat_a_valid_item()
    {
        var settings = new SimSettings(50, 20, 7200, 20000, 100, 277, 100) { RequiredGain = 20000 };
        var at = SimState.Start(settings);
        at.Progress = 7182;
        at.Quality = 19723;
        SimAction[] safe = [SimAction.BasicTouch, SimAction.BasicSynthesis];
        SimAction[] fast = [SimAction.BasicSynthesis];
        Assert.Equal(19723, Replanning.Quality(settings, at, fast, CraftCondition.Normal));
        Assert.Equal(20000, Replanning.Quality(settings, at, safe, CraftCondition.Normal));
        Assert.Equal(-1, Replanning.Accept(settings, at, safe, fast, CraftCondition.Normal, null, out _, 1));
        Assert.Equal(20000, Replanning.Accept(settings, at, fast, safe, CraftCondition.Normal, null, out _, 1));
        Assert.NotEqual(19723, ConditionReaction.Choose(settings, at, safe, CraftCondition.Normal, true, 1)?.ChosenQuality);
        var refused = Refusal.Settle(settings, at, [100002, 100001],
            new ServeAnswer(1, ServeOutcome.Solved, 1, [100001], ""), false, CraftCondition.Normal, 1);
        Assert.Equal(RefusalStep.Skip, refused.Step);
    }

    [Fact]
    public void With_five_durability_left_only_an_action_reaching_both_bars_is_safe()
    {
        var settings = new SimSettings(50, 20, 7200, 20000, 100, 277, 100) { RequiredGain = 20000 };
        var at = SimState.Start(settings);
        at.Durability = 5;
        at.Progress = 7182;
        at.Quality = 19723;
        at.Cp = 0;
        Assert.False(CraftGoal.CanPlay(settings, at, SimAction.BasicSynthesis, CraftCondition.Normal));
        Assert.False(CraftGoal.CanPlay(settings, at, SimAction.DelicateSynthesis, CraftCondition.Normal));
        at.Cp = 32;
        Assert.True(CraftGoal.CanPlay(settings, at, SimAction.DelicateSynthesis, CraftCondition.Normal));
        Assert.False(CraftGoal.CanPlay(settings, at, SimAction.BasicTouch, CraftCondition.Normal));
        Assert.False(CraftGoal.CanPlay(settings, at, SimAction.DelicateSynthesis, CraftCondition.Poor));
        at.Quality = 20000;
        Assert.True(CraftGoal.CanPlay(settings, at, SimAction.BasicSynthesis, CraftCondition.Normal));
    }

    [Fact]
    public void Risk_belongs_only_to_supported_expert_shortfalls_and_can_be_switched_off()
    {
        var aqueduct = Polish with { Expert = true, RequiredQuality = 31500 };
        var settings = new SimSettings(791, 60, 11250, 31520, 332, 346, 100);
        var plan = new RaphaelSolution([100387, 100323, 19004, 100227, 100002, 100004, 100411, 100467,
            19004, 100227, 100002, 100004, 100411, 260, 19004, 100010, 100411, 260, 100339, 100467, 4631,
            19297, 100403, 100403, 100403, 100203, 100475, 19297, 100403, 100203, 100427, 100203],
            17461, 31520, 0, settings);
        Assert.True(CraftGoal.CanAttempt(aqueduct, plan, true, 1523));
        Assert.False(CraftGoal.CanAttempt(aqueduct, plan, false, 1523));
        Assert.False(CraftGoal.CanAttempt(aqueduct with { Expert = false }, plan, true, 1523));
        Assert.False(CraftGoal.CanAttempt(aqueduct, plan, true, 15));
        Assert.False(CraftGoal.CanAttempt(aqueduct, plan, true, 1523 | 4096));
        Assert.False(CraftGoal.CanAttempt(aqueduct, plan with { Actions = [100001] }, true, 1523));
        Assert.False(CraftGoal.CanAttempt(aqueduct, plan with { Sim = null }, true, 1523));
        Assert.False(CraftGoal.CanAttempt(aqueduct, plan with { Sim = settings with { MaxQuality = 0 } }, true, 1523));
        Assert.False(CraftGoal.CanAttempt(aqueduct, plan with { Sim = settings with { BaseQuality = 1 } }, true, 1523));
        Assert.False(CraftGoal.CanAttempt(aqueduct, plan with { MaxQuality = 31499 }, true, 1523));
        Assert.False(CraftGoal.UseExpert(aqueduct with { RequiredQuality = 17000 }, plan, 1523));
        Assert.False(CraftGoal.UseExpert(aqueduct, plan with { FinalQuality = 31520 }, 1523));
        Assert.True(CraftGoal.UseExpert(aqueduct with { RequiredQuality = 0 }, plan, 1523));
        Assert.False(CraftGoal.UseExpert(aqueduct with { RequiredQuality = 0 },
            plan with { Sim = settings with { SteadyHandCharges = 1 } }, 1523));
    }

    [Fact]
    public void The_last_chance_recovery_requires_a_known_legal_finish_and_includes_initial_quality_once()
    {
        var settings = new SimSettings(50, 20, 7200, 17000, 100, 277, 100) { RequiredGain = 17000 };
        var at = SimState.Start(settings);
        at.Durability = 5;
        at.Progress = 7182;
        at.Quality = 16723;
        Assert.Equal(SimAction.DelicateSynthesis, CraftGoal.Finish(settings, at, CraftCondition.Normal));
        Assert.Null(CraftGoal.Finish(settings, at, CraftCondition.Poor));
        at.Cp = 0;
        Assert.Null(CraftGoal.Finish(settings, at, CraftCondition.Normal));
        at.Quality = 17000;
        Assert.Equal(SimAction.BasicSynthesis, CraftGoal.Finish(settings, at, CraftCondition.Normal));
        at.Progress = 710;
        Assert.Null(CraftGoal.Finish(settings, at, CraftCondition.Normal));
    }
}
