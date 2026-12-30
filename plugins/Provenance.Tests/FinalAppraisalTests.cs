using System;
using Provenance.Core.Logic.Crafting;
using Xunit;

namespace Provenance.Tests;

public sealed class FinalAppraisalTests
{
    private static readonly SimSettings Settings = new(420, 60, 400, 1000, 100, 100, 100);
    private const uint Appraisal = 19012;

    [Fact]
    public void Final_appraisal_is_available_from_level_42_and_keeps_the_current_step()
    {
        var action = Assert.IsType<SimAction>(RaphaelSim.FromId(Appraisal));
        Assert.Equal("Final Appraisal", ConditionReaction.Name(action));
        Assert.Equal(Appraisal, RaphaelSim.Id(action));
        Assert.Equal(42, RaphaelSim.LevelRequirement(action));
        Assert.False(RaphaelSim.UsesStep(action));
        Assert.False(RaphaelSim.TryUse(SimState.Start(Settings), action, CraftCondition.Normal, Settings with { JobLevel = 41 }, out _));
        Assert.True(RaphaelSim.TryUse(SimState.Start(Settings), action, CraftCondition.Normal, Settings with { JobLevel = 42 }, out _));
    }

    [Theory]
    [InlineData(CraftCondition.Normal, 5)]
    [InlineData(CraftCondition.Pliant, 5)]
    [InlineData(CraftCondition.Primed, 7)]
    public void One_CP_sets_the_duration_without_ticking_other_buffs_or_using_the_opener(CraftCondition condition, int duration)
    {
        var at = SimState.Start(Settings) with
        {
            Durability = 40, Cp = 1, WasteNot = 1, Manipulation = 2, Veneration = 3, SteadyHand = 1, Expedience = true
        };
        Assert.True(RaphaelSim.TryUse(at, SimAction.FinalAppraisal, condition, Settings, out var next));
        Assert.Equal(at with { Cp = 0, FinalAppraisal = duration }, next);
        Assert.False(RaphaelSim.TryUse(next, SimAction.FinalAppraisal, condition, Settings, out var refused));
        Assert.Equal(next, refused);
    }

    [Theory]
    [InlineData(SimCombo.BasicTouch)]
    [InlineData(SimCombo.StandardTouch)]
    public void Appraisal_breaks_the_touch_combo(SimCombo combo)
    {
        var at = SimState.Start(Settings) with { Combo = combo };
        Assert.True(RaphaelSim.TryUse(at, SimAction.FinalAppraisal, CraftCondition.Normal, Settings, out var next));
        Assert.Equal(SimCombo.None, next.Combo);
        Assert.False(RaphaelSim.TryUse(next, SimAction.RefinedTouch, CraftCondition.Normal, Settings, out _));
    }

    [Fact]
    public void Only_advancing_moves_spend_the_five_steps_and_the_last_one_is_still_protected()
    {
        var settings = Settings with { HeartAndSoul = true, QuickInnovation = true };
        var start = SimState.Start(settings) with { Progress = 280 };
        SimAction[] setup = [SimAction.FinalAppraisal, SimAction.HeartAndSoul, SimAction.QuickInnovation, SimAction.Observe,
            SimAction.Observe, SimAction.Observe, SimAction.Observe];
        Assert.Equal(3, Replanning.LeadingNonSteps(setup));
        var at = Assert.IsType<SimState>(RaphaelSim.Play(settings, start, setup));
        Assert.Equal(1, at.FinalAppraisal);
        Assert.True(RaphaelSim.TryUse(at, SimAction.BasicSynthesis, CraftCondition.Normal, settings, out var protectedHit));
        Assert.Equal(399, protectedHit.Progress);
        Assert.Equal(0, protectedHit.FinalAppraisal);
        Assert.False(protectedHit.IsFinal(settings));
        Assert.True(RaphaelSim.TryUse(at, SimAction.Observe, CraftCondition.Normal, settings, out var expired));
        Assert.Equal(0, expired.FinalAppraisal);
        Assert.True(RaphaelSim.TryUse(expired, SimAction.BasicSynthesis, CraftCondition.Normal, settings, out var unprotected));
        Assert.Equal(400, unprotected.Progress);
    }

    [Fact]
    public void A_rapid_hit_consumes_appraisal_while_a_miss_only_ticks_it()
    {
        var at = SimState.Start(Settings) with { FinalAppraisal = 5 };
        Assert.True(RaphaelSim.TryRisk(at, SimAction.RapidSynthesis, CraftCondition.Malleable, Settings, out var hit, out var miss));
        Assert.Equal((399, 0, 50), (hit.Progress, hit.FinalAppraisal, hit.Durability));
        Assert.Equal((0, 4, 50), (miss.Progress, miss.FinalAppraisal, miss.Durability));
        Assert.True(RaphaelSim.TryUse(hit, SimAction.BasicSynthesis, CraftCondition.Normal, Settings, out var finished));
        Assert.True(finished.Progress >= Settings.MaxProgress);
    }

    [Fact]
    public void Leaving_one_point_is_never_a_finish_and_does_not_save_a_broken_craft()
    {
        var settings = Settings with { RequiredGain = 200 };
        var at = SimState.Start(settings) with { FinalAppraisal = 1, Progress = 280, Quality = 200 };
        Assert.Null(CraftGoal.Finish(settings, at, CraftCondition.Normal));
        Assert.Equal(-1, Replanning.Quality(settings, at, [SimAction.BasicSynthesis], CraftCondition.Normal));
        var last = at with { Durability = 10, Manipulation = 1 };
        Assert.False(CraftGoal.CanPlay(settings, last, SimAction.BasicSynthesis, CraftCondition.Normal));
        Assert.True(RaphaelSim.TryUse(last, SimAction.BasicSynthesis, CraftCondition.Normal, settings, out var broken));
        Assert.Equal((399, 0, 0), (broken.Progress, broken.Durability, broken.FinalAppraisal));
        Assert.True(broken.IsFinal(settings));
        Assert.False(CraftGoal.CanPlay(settings, at with { FinalAppraisal = 0, Quality = 199 }, SimAction.BasicSynthesis, CraftCondition.Normal));
    }

    [Fact]
    public void The_server_cannot_model_active_appraisal()
    {
        var state = SimState.Start(Settings);
        Assert.Null(Replanning.Blocked(state, null));
        state.FinalAppraisal = 1;
        Assert.Contains("Final Appraisal", Replanning.Blocked(state, null));
        Assert.Contains("Final Appraisal", Replanning.Summary(state, Settings));
    }

    [Fact]
    public void A_fixed_plan_cannot_promise_a_finish_while_primed_appraisal_might_still_be_active()
    {
        var settings = Settings with { MaxProgress = 120 };
        var plan = new RaphaelSolution([100002, Appraisal, 100010, 100010, 100010, 100010, 100010, 100001], -1, 1000, 0, settings);
        var proof = RotationSafety.Check(plan, 1 | (1 << (int)CraftCondition.Primed), 100);
        Assert.Equal(100, proof.NormalQuality);
        Assert.Equal(RotationVerdict.Unknown, proof.Verdict);
    }

    [Fact]
    public void The_watch_rejects_a_missing_appraisal_effect_even_if_CP_is_current()
    {
        var watch = new CraftWatch(Settings, 0, 1000);
        watch.Used(Appraisal, CraftCondition.Normal);
        var incomplete = new CraftReading(0, 0, 60, 419, 0, 0, 0, 0, 0, 0, 0, 0, false, false);
        Assert.Contains("Final Appraisal", watch.Compare(incomplete, out _));
    }

    [Theory]
    [InlineData(5)]
    [InlineData(7)]
    public void Same_step_confirmation_requires_the_matching_effect_and_exactly_one_CP(int turns)
    {
        var gate = new CraftActionGate(new CraftResult(90, 99), openingStep: 4);
        var now = DateTime.UnixEpoch;
        Assert.Equal(CraftActionDecision.Ready, gate.Observe(99, 4, now));
        var condition = turns == 7 ? CraftCondition.Primed : CraftCondition.Pliant;
        Assert.False(gate.Begin(Appraisal, now, default, condition));
        Assert.False(gate.Begin(Appraisal, now, new CraftSignal(Cp: 0), condition));
        Assert.False(gate.Begin(Appraisal, now, new CraftSignal(Cp: 2)));
        Assert.True(gate.Begin(Appraisal, now, new CraftSignal(Cp: 2), condition));
        Assert.Equal(CraftActionDecision.Wait, gate.Observe(99, 4, now, seen: new CraftSignal(2190, turns == 5 ? 7 : 5, Cp: 1)));
        Assert.Equal(CraftActionDecision.Wait, gate.Observe(99, 4, now, seen: new CraftSignal(2190, turns, Cp: 2)));
        Assert.Equal(CraftActionDecision.Wait, gate.Observe(99, 4, now, seen: new CraftSignal(2190, turns, Cp: 0)));
        Assert.Equal(CraftActionDecision.Wait, gate.Observe(99, 4, now, seen: new CraftSignal(2190, 2, Cp: 1)));
        Assert.Equal(CraftActionDecision.Wait, gate.Observe(99, 4, now, seen: new CraftSignal(2191, turns, Cp: 1)));
        Assert.Equal(CraftActionDecision.Wait, gate.Observe(99, 4, now, seen: new CraftSignal(Cp: 1)));
        Assert.Equal(CraftActionDecision.Ready, gate.Observe(99, 4, now, seen: new CraftSignal(2190, turns, Cp: 1)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_effect_identifies_a_rapid_hit_or_miss_even_when_neither_changes_the_progress_bar(bool hit)
    {
        var settings = Settings with { MaxProgress = 121 };
        var watch = new CraftWatch(settings, 0, 1000, conditionMask: 257, expert: true);
        watch.Used(RaphaelSim.Id(SimAction.BasicSynthesis), CraftCondition.Normal);
        watch.Used(Appraisal, CraftCondition.Primed);
        var reading = new CraftReading(120, 0, 50, 419, (int)CraftCondition.Primed, 0, 0, 0, 0, 0, 0, 0, false, false, FinalAppraisal: 7);
        Assert.False(watch.Backed);
        Assert.Null(watch.Compare(reading, out _));
        watch.Used(RaphaelSim.Id(SimAction.RapidSynthesis), CraftCondition.Primed, allowRisk: true);
        var result = reading with { Durability = 40, ConditionCode = 0, FinalAppraisal = hit ? 0 : 6 };
        Assert.Null(watch.Compare(result, out _));
        Assert.Equal(result.FinalAppraisal, watch.Predicted.FinalAppraisal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Appraisal_preserves_the_condition_even_under_material_miracle(bool miracle)
    {
        var watch = new CraftWatch(Settings, 0, 1000, conditionMask: 257, expert: true) { Miracle = miracle };
        watch.Used(RaphaelSim.Id(SimAction.BasicSynthesis), CraftCondition.Normal);
        watch.Used(Appraisal, CraftCondition.Primed);
        var live = new CraftReading(120, 0, 50, 419, 0, 0, 0, 0, 0, 0, 0, 0, false, false, FinalAppraisal: 7);
        Assert.Contains("condition", watch.Compare(live, out _));
        Assert.Null(watch.Compare(live with { ConditionCode = (int)CraftCondition.Primed }, out _));
    }
}
