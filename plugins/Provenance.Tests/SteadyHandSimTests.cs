using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Crafting;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// Stellar Steady Hand and the chance actions it makes certain (Rapid Synthesis, Hasty Touch, Daring Touch) in the
/// simulator, numbers as raphael-sim (raphael-rs 9311b0d, actions.rs) has them, and Raphael's own Steady Hand rotations.
/// </summary>
public sealed class SteadyHandSimTests
{
    private static readonly SimSettings Plain = new(600, 80, 9000, 40000, 100, 100, 100) { SteadyHandCharges = 2 };

    // raphael-cli 0.2.2, recipe 38214 (Captain's Survey Suit), level 100, 5933/5470/676, Manipulation.
    private const string ThreeCharges = "\"[100387, 4574, 19004, 46843, 100355, 100451, 100355, 19004, 46843, 100355, 100451, 100355, 4574, 260, 19004, 100010, 100411, 100010, 100411, 100475, 19004, 100435, 100435, 100435, 100435, 260, 19004, 100299, 100435, 260, 100339, 19297, 46843, 100363, 100363, 100363]\",20702,22100,0,\"Settings { max_cp: 676, max_durability: 45, max_progress: 6900, max_quality: 22100, base_progress: 315, base_quality: 299, job_level: 100, allowed_actions: ActionMask { disallowed_actions: [TrainedEye, HeartAndSoul, QuickInnovation] }, adversarial: false, backload_progress: false, stellar_steady_hand_charges: 3 }\"";
    private const string OneCharge = "\"[100387, 4574, 19004, 100002, 100443, 100227, 100227, 19004, 100002, 100004, 100411, 100475, 260, 19004, 100299, 260, 100010, 100411, 4574, 260, 19004, 100010, 100411, 260, 100339, 19297, 46843, 100363, 100363, 100363]\",18415,22100,0,\"Settings { max_cp: 676, max_durability: 45, max_progress: 6900, max_quality: 22100, base_progress: 315, base_quality: 299, job_level: 100, allowed_actions: ActionMask { disallowed_actions: [TrainedEye, HeartAndSoul, QuickInnovation] }, adversarial: false, backload_progress: false, stellar_steady_hand_charges: 1 }\"";

    private static SimState Use(SimSettings s, SimState st, SimAction a, CraftCondition c = CraftCondition.Normal)
    {
        Assert.True(RaphaelSim.TryUse(st, a, c, s, out var next), $"{a} should be usable");
        return next;
    }

    [Theory]
    [InlineData(ThreeCharges, 3)]
    [InlineData(OneCharge, 1)]
    public void Raphael_s_Steady_Hand_rotations_end_where_raphael_says(string output, int charges)
    {
        var solution = RaphaelCli.ParseSolution(output)!;
        var s = solution.Sim!;
        Assert.Equal(charges, s.SteadyHandCharges);
        var watch = CraftWatch.For(s, solution.InitialQuality, solution.MaxQuality, solution.Actions, solution.FinalQuality, out var why,
            conditionMask: 995, expert: true);
        Assert.True(watch != null, why);
        var end = RaphaelSim.Play(s, SimState.Start(s), RaphaelSim.FromIds(solution.Actions)!)!.Value;
        Assert.Equal(0, end.SteadyHandCharges);
    }

    [Fact]
    public void A_chance_action_is_only_certain_under_Steady_Hand()
    {
        var st = SimState.Start(Plain);
        Assert.False(RaphaelSim.TryUse(st, SimAction.RapidSynthesis, CraftCondition.Normal, Plain, out _));
        Assert.False(RaphaelSim.TryUse(st, SimAction.HastyTouch, CraftCondition.Normal, Plain, out _));
        st = Use(Plain, st, SimAction.StellarSteadyHand);
        Assert.Equal(1, st.SteadyHandCharges);
        Assert.Equal(3, st.SteadyHand);
        // No CP, no durability, but a step: the combo of the first step is gone.
        Assert.Equal(600, st.Cp);
        Assert.Equal(80, st.Durability);
        Assert.False(RaphaelSim.TryUse(st, SimAction.MuscleMemory, CraftCondition.Normal, Plain, out _));

        // Three steps covered, then not.
        st = Use(Plain, st, SimAction.RapidSynthesis);
        Assert.Equal(500, st.Progress);
        Assert.Equal(70, st.Durability);
        Assert.Equal(600, st.Cp);
        st = Use(Plain, st, SimAction.Observe);
        st = Use(Plain, st, SimAction.RapidSynthesis);
        Assert.Equal(1000, st.Progress);
        Assert.Equal(0, st.SteadyHand);
        Assert.False(RaphaelSim.TryUse(st, SimAction.RapidSynthesis, CraftCondition.Normal, Plain, out _));
    }

    [Fact]
    public void Steady_Hand_takes_a_step_and_ticks_the_other_effects()
    {
        var st = Use(Plain, SimState.Start(Plain), SimAction.Innovation);
        st = Use(Plain, st, SimAction.Manipulation);
        var before = st;
        st = Use(Plain, st, SimAction.StellarSteadyHand);
        Assert.Equal(before.Innovation - 1, st.Innovation);
        Assert.Equal(before.Manipulation - 1, st.Manipulation);
    }

    [Fact]
    public void Steady_Hand_needs_a_charge()
    {
        var st = Use(Plain, SimState.Start(Plain), SimAction.StellarSteadyHand);
        st = Use(Plain, st, SimAction.StellarSteadyHand);
        Assert.Equal(0, st.SteadyHandCharges);
        Assert.False(RaphaelSim.TryUse(st, SimAction.StellarSteadyHand, CraftCondition.Normal, Plain, out _));
        Assert.False(RaphaelSim.TryUse(SimState.Start(Plain with { SteadyHandCharges = 0 }), SimAction.StellarSteadyHand, CraftCondition.Normal,
            Plain with { SteadyHandCharges = 0 }, out _));
    }

    [Fact]
    public void Hasty_Touch_opens_Daring_Touch_for_the_next_step_only()
    {
        var st = Use(Plain, SimState.Start(Plain), SimAction.StellarSteadyHand);
        Assert.False(RaphaelSim.TryUse(st, SimAction.DaringTouch, CraftCondition.Normal, Plain, out _));
        st = Use(Plain, st, SimAction.HastyTouch);
        Assert.Equal(100, st.Quality);
        Assert.Equal(70, st.Durability);
        Assert.Equal(600, st.Cp);
        Assert.True(st.Expedience);
        // Hasty Touch turns into Daring Touch while Expedience lasts.
        Assert.False(RaphaelSim.TryUse(st, SimAction.HastyTouch, CraftCondition.Normal, Plain, out _));
        var daring = Use(Plain, st, SimAction.DaringTouch);
        // 150 % with one Inner Quiet: 100 * 1.5 * 1.1.
        Assert.Equal(265, daring.Quality);
        Assert.False(daring.Expedience);
        // A step in between and Expedience is gone.
        var later = Use(Plain, st, SimAction.Observe);
        Assert.False(RaphaelSim.TryUse(later, SimAction.DaringTouch, CraftCondition.Normal, Plain, out _));
    }

    [Fact]
    public void Below_level_96_Hasty_Touch_opens_nothing()
    {
        var s = Plain with { JobLevel = 95 };
        var st = Use(s, Use(s, SimState.Start(s), SimAction.StellarSteadyHand), SimAction.HastyTouch);
        Assert.False(st.Expedience);
        Assert.False(RaphaelSim.TryUse(st, SimAction.DaringTouch, CraftCondition.Normal, s, out _));
    }

    [Fact]
    public void Steady_Hand_needs_level_90_as_raphael_has_it()
    {
        var s = Plain with { JobLevel = 89 };
        Assert.False(RaphaelSim.TryUse(SimState.Start(s), SimAction.StellarSteadyHand, CraftCondition.Normal, s, out _));
    }

    [Fact]
    public void Steady_Hand_and_the_chance_actions_map_to_raphael_s_ids()
    {
        Assert.Equal(SimAction.StellarSteadyHand, RaphaelSim.FromId(46843));
        Assert.Equal(SimAction.RapidSynthesis, RaphaelSim.FromId(100363));
        Assert.Equal(SimAction.HastyTouch, RaphaelSim.FromId(100355));
        Assert.Equal(SimAction.DaringTouch, RaphaelSim.FromId(100451));
    }

    private static (CraftWatch Watch, RaphaelSolution Solution) Watch(string output)
    {
        var solution = RaphaelCli.ParseSolution(output)!;
        var watch = CraftWatch.For(solution.Sim!, solution.InitialQuality, solution.MaxQuality, solution.Actions, solution.FinalQuality, out var why,
            conditionMask: 995, expert: true);
        Assert.True(watch != null, why);
        return (watch, solution);
    }

    [Fact]
    public void The_watch_follows_a_Steady_Hand_rotation_to_raphael_s_quality()
    {
        var (watch, solution) = Watch(ThreeCharges);
        for (var i = 0; i < solution.Actions.Count; i++)
        {
            // Every step can be reacted to, the chance actions under Steady Hand included.
            Assert.True(watch.CanReact(CraftCondition.Normal, solution.Actions.Skip(i).ToList()));
            watch.Used(solution.Actions[i], CraftCondition.Normal);
        }
        Assert.True(watch.Active, watch.Stopped);
        Assert.Equal(20702, watch.PredictedQuality);
    }

    private static CraftReading Read(CraftWatch watch, bool steadyHand)
    {
        var s = watch.Predicted;
        return new(s.Progress, watch.PredictedQuality, s.Durability, s.Cp, 0, s.InnerQuiet, s.Innovation, s.Veneration, s.GreatStrides,
            s.WasteNot, s.Manipulation, s.MuscleMemory, s.HeartAndSoulActive, s.TrainedPerfectionActive, steadyHand);
    }

    [Fact]
    public void The_watch_checks_the_Steady_Hand_effect_against_the_game()
    {
        var (watch, solution) = Watch(ThreeCharges);
        Assert.Null(watch.Compare(Read(watch, steadyHand: false), out _));
        Assert.Contains("Steady Hand on", watch.Compare(Read(watch, steadyHand: true), out _));
        // Reflect, Manipulation, Innovation, Steady Hand: the effect is on now.
        foreach (var id in solution.Actions.Take(4)) watch.Used(id, CraftCondition.Normal);
        Assert.Null(watch.Compare(Read(watch, steadyHand: true), out _));
        Assert.Contains("Steady Hand off", watch.Compare(Read(watch, steadyHand: false), out _));
    }

    [Fact]
    public void A_re_plan_asks_from_the_Steady_Hand_state()
    {
        var (watch, solution) = Watch(ThreeCharges);
        // Reflect, Manipulation, Innovation, Steady Hand, Hasty Touch: two steps of Steady Hand left, Expedience on.
        foreach (var id in solution.Actions.Take(5)) watch.Used(id, CraftCondition.Normal);
        var line = ServeProtocol.Solve(3, watch.Predicted, CraftCondition.Good);
        Assert.EndsWith("combo=none stellar_steady_hand_charges=2 stellar_steady_hand=2 expedience=1", line);
        // Without Steady Hand the line is as before, so a raphael-cli without these keys still answers.
        var plain = RaphaelCli.ParseSolution(OneCharge)!.Sim! with { SteadyHandCharges = 0 };
        Assert.EndsWith("combo=begin", ServeProtocol.Solve(1, SimState.Start(plain), CraftCondition.Good));
    }

    [Fact]
    public void Fewer_charges_than_the_mission_still_lends_unback_the_rest()
    {
        var (watch, solution) = Watch(ThreeCharges);
        Assert.False(watch.LimitSteadyHand(5));
        Assert.True(watch.Backed);
        Assert.Equal(3, watch.Predicted.SteadyHandCharges);
        Assert.True(watch.LimitSteadyHand(2));
        Assert.False(watch.Backed);
        Assert.Equal(2, watch.Predicted.SteadyHandCharges);
        Assert.False(watch.LimitSteadyHand(2));
        // A rest that needs more charges than are left no longer finishes, so a small edit or a re-plan replaces it.
        Assert.True(watch.LimitSteadyHand(0));
        Assert.Equal(0, watch.Predicted.SteadyHandCharges);
        Assert.Equal(-1, Replanning.Quality(watch.Settings, watch.Predicted, RaphaelSim.FromIds(solution.Actions)!, CraftCondition.Normal));
    }

    [Fact]
    public void Mid_craft_only_a_read_duty_slot_takes_charges_from_the_rotation()
    {
        // The slot can't be read: the balance may count a use twice for a moment, so nothing is taken.
        Assert.Null(CosmicCraftActions.SeenMidCraft(3, 1, useLiveCharges: false, live: -1));
        Assert.Equal(1, CosmicCraftActions.SeenMidCraft(3, 1, useLiveCharges: false, live: 1));
        Assert.Equal(0, CosmicCraftActions.SeenMidCraft(3, 1, useLiveCharges: false, live: 0));
        // The job's own allowance still caps it.
        Assert.Equal(2, CosmicCraftActions.SeenMidCraft(3, 1, useLiveCharges: false, live: 4));
        Assert.Equal(3, CosmicCraftActions.SeenMidCraft(3, 1, useLiveCharges: true, live: 4));
        // No allowance at all (a mission without Steady Hand): none.
        Assert.Equal(0, CosmicCraftActions.SeenMidCraft(0, 0, useLiveCharges: false, live: 2));
    }

    [Fact]
    public void A_cheap_reaction_never_spends_a_Steady_Hand_charge_the_plan_didn_t()
    {
        var solution = RaphaelCli.ParseSolution(OneCharge)!;
        var s = solution.Sim!;
        var plan = RaphaelSim.FromIds(solution.Actions)!;
        var st = SimState.Start(s);
        foreach (var c in new[] { CraftCondition.Good, CraftCondition.Pliant, CraftCondition.Sturdy, CraftCondition.Malleable })
            for (var i = 0; i < plan.Count - 1; i++)
            {
                var choice = ConditionReaction.Choose(s, st, plan.Skip(i).ToList(), c, expert: true);
                if (choice != null)
                    Assert.Equal(plan.Skip(i).Count(a => a == SimAction.StellarSteadyHand), choice.Rest.Count(a => a == SimAction.StellarSteadyHand));
                if (!RaphaelSim.TryUse(st, plan[i], CraftCondition.Normal, s, out var next)) break;
                st = next;
            }
    }
}
