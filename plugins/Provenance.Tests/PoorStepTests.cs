using System.Linq;
using Provenance.Core.Logic.Crafting;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// Ordinary crafts react to Poor steps (they only follow an Excellent one) as they do to Good and Excellent ones: a small
/// edit or Raphael's re-plan, taken only when the simulator says it ends with more quality than the plan.
/// </summary>
public sealed class PoorStepTests
{
    // G4 Gemdraught of Dexterity, no specialist actions: Muscle Memory, Trained Perfection, Veneration, Groundwork, then
    // Delicate Synthesis, which adds quality too, so half of it is lost on a Poor step.
    private static (SimSettings S, SimAction[] Plan, SimState At) BeforeDelicateSynthesis()
    {
        var (s, plan, _) = RaphaelSimTests.Rotations[0];
        return (s, plan, RaphaelSim.Play(s, SimState.Start(s), plan.Take(4))!.Value);
    }

    [Fact]
    public void A_Poor_step_is_one_an_ordinary_craft_reacts_to()
    {
        Assert.True(ConditionReaction.IsSpecial(CraftCondition.Poor));
        Assert.False(ConditionReaction.IsSpecial(CraftCondition.Normal));
        var (s, plan, _) = RaphaelSimTests.Rotations[0];
        Assert.True(new CraftWatch(s, 0, s.MaxQuality).Special(CraftCondition.Poor));
        Assert.True(new CraftWatch(s, 0, s.MaxQuality).CanReact(CraftCondition.Poor, plan.Select(RaphaelSim.Id).ToList()));
    }

    [Fact]
    public void On_a_Poor_step_a_planned_synthesis_comes_first_when_that_ends_with_more_quality()
    {
        var (s, plan, at) = BeforeDelicateSynthesis();
        var choice = ConditionReaction.Choose(s, at, plan.Skip(4).ToList(), CraftCondition.Poor);
        Assert.NotNull(choice);
        Assert.Equal(14146, choice!.KeptQuality);
        // The plan's own quality under Normal steps: the Poor step costs nothing any more.
        Assert.Equal(14286, choice.ChosenQuality);
        Assert.Equal(SimAction.CarefulSynthesis, choice.Rest[0]);
        Assert.Equal("Careful Synthesis pulled forward from 2 actions ahead, before Delicate Synthesis", choice.Edit);
    }

    [Fact]
    public void On_a_Poor_step_the_plan_stays_when_nothing_beats_it()
    {
        var (s, plan, _) = RaphaelSimTests.Rotations[0];
        // Byregot's Blessing under Great Strides and Innovation: anything put first lets those run out.
        var at = RaphaelSim.Play(s, SimState.Start(s), plan.Take(25))!.Value;
        Assert.Equal(SimAction.ByregotsBlessing, plan[25]);
        Assert.Null(ConditionReaction.Choose(s, at, plan.Skip(25).ToList(), CraftCondition.Poor));
    }

    [Fact]
    public void The_watch_reacts_to_a_Poor_step_and_counts_it()
    {
        var (s, plan, quality) = RaphaelSimTests.Rotations[0];
        var ids = plan.Select(RaphaelSim.Id).ToList();
        var watch = CraftWatch.For(s, 0, s.MaxQuality, ids, quality, out _)!;
        foreach (var id in ids.Take(4)) watch.Used(id, CraftCondition.Normal);
        var edit = watch.React(CraftCondition.Poor, ids.Skip(4).ToList());
        Assert.NotNull(edit);
        Assert.Equal(1, watch.PoorReactions);
        Assert.Equal(0, watch.OtherReactions);
        Assert.Equal(1, watch.Reactions);
    }

    [Fact]
    public void The_run_log_names_Poor_steps()
    {
        Assert.Equal("Reacted to 1 Excellent step and 1 Poor step: quality 14,286 instead of the planned 14,146.",
            ConditionReaction.Summary(0, 1, 14286, 14146, poor: 1));
        Assert.Equal("Reacted to 2 Poor steps (1 re-planned).", ConditionReaction.Summary(0, 0, -1, 14146, 1, poor: 2));
    }
}
