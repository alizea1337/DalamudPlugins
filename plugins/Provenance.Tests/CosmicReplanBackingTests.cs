using System.Linq;
using Provenance.Core.Logic.Crafting;
using Xunit;

namespace Provenance.Tests;

/// <summary>Raphael is asked again on a Normal step only when the rest of the rotation isn't backed by a solve.</summary>
public sealed class CosmicReplanBackingTests
{
    private static readonly SimSettings Suit = new(676, 60, 7800, 25100, 331, 338, 100);
    private const int SuitMask = 1523;

    // The reported Survey Crew Suit rotation (Muscle Memory, Manipulation, Veneration, …).
    private static readonly uint[] Rotation = [100379, 100475, 19297, 100403, 100203, 100403, 100203, 19004, 100227, 100467,
        100002, 100443, 19004, 100227, 100002, 100004, 100411, 100467, 19004, 100227, 100002, 100004,
        100411, 19004, 100010, 100411, 260, 100339, 100001];

    [Fact]
    public void Ordinary_crafts_check_Normal_after_a_change_and_keep_the_retry_limit()
    {
        var watch = new CraftWatch(Suit, 0, Suit.MaxQuality);
        Assert.True(watch.CanReact(CraftCondition.Normal, Rotation));
        Assert.False(watch.CanReact(CraftCondition.Normal, [100419])); // Heart and Soul takes no step
        ReplanStep Decision() => Replanning.ForStep(CraftCondition.Normal, watch.Backed, watch.FailedSolves);
        Assert.Equal(ReplanStep.Follow, Decision());
        watch.Used(100002, CraftCondition.Good); // Basic Touch gained more quality than planned
        Assert.Equal(ReplanStep.Ask, Decision());
        watch.SolveFailed(CraftCondition.Normal);
        Assert.Equal(ReplanStep.Ask, Decision());
        watch.SolveFailed(CraftCondition.Normal);
        Assert.Equal(ReplanStep.Cheap, Decision());
    }

    [Fact]
    public void Progress_only_crafts_can_be_watched_without_adding_quality_actions()
    {
        var settings = Suit with { MaxProgress = 397, MaxQuality = 0 };
        uint[] rotation = [100001];
        var watch = CraftWatch.For(settings, 0, 25100, rotation, 0, out var why);
        Assert.True(watch != null, why);
        Assert.True(watch.CanReact(CraftCondition.Good, rotation));
        Assert.True(watch.RestReachesCap(CraftCondition.Good, rotation));
        Assert.Null(watch.React(CraftCondition.Good, rotation));
    }

    private static CraftWatch Watch()
    {
        var watch = CraftWatch.For(Suit, 0, 25100, Rotation, 16701, out var why, conditionMask: SuitMask, expert: true);
        Assert.True(watch != null, why);
        return watch;
    }

    [Fact]
    public void A_Normal_step_follows_the_rotation_Raphael_solved_without_asking_again()
    {
        var watch = Watch();
        Assert.True(watch.Backed);
        Assert.Equal(ReplanStep.Follow, Replanning.ForStep(CraftCondition.Normal, watch.Backed, watch.FailedSolves));
        watch.Used(Rotation[0], CraftCondition.Normal);
        Assert.True(watch.Backed);
        Assert.Equal(ReplanStep.Follow, Replanning.ForStep(CraftCondition.Normal, watch.Backed, watch.FailedSolves));
    }

    [Fact]
    public void A_Pliant_step_played_with_the_planned_action_leaves_the_rest_unbacked_and_the_next_Normal_step_asks()
    {
        var watch = Watch();
        // Muscle Memory on Pliant costs half the CP: the rest no longer starts where Raphael worked it out from,
        // though its actions are unchanged.
        watch.Used(Rotation[0], CraftCondition.Pliant);
        Assert.False(watch.Backed);
        Assert.Equal(ReplanStep.Ask, Replanning.ForStep(CraftCondition.Normal, watch.Backed, watch.FailedSolves));
    }

    [Fact]
    public void A_condition_that_changes_nothing_about_the_action_keeps_the_rest_backed()
    {
        var watch = Watch();
        // Centered only raises the success rate, and Muscle Memory always succeeds.
        watch.Used(Rotation[0], CraftCondition.Centered);
        Assert.True(watch.Backed);
    }

    [Fact]
    public void An_accepted_solve_backs_the_rest_again_including_its_first_action_on_the_condition_it_was_priced_for()
    {
        var watch = Watch();
        foreach (var id in Rotation.Take(2)) watch.Used(id, CraftCondition.Normal);
        watch.Used(Rotation[2], CraftCondition.Pliant);
        Assert.False(watch.Backed);
        uint[] proposed = [100403, 100323, 19004, 100323, 100002, 100443, 100227, 100467, 19004, 100323,
            100227, 100010, 100411, 260, 19004, 100010, 100411, 100435, 100435, 260, 19004, 100010,
            100411, 260, 100339, 100001];
        // Asked on a Malleable step from the state as it stands.
        var accepted = watch.Replan(CraftCondition.Malleable, Rotation[3..], proposed, out _, out _, out var why);
        Assert.True(accepted != null, why);
        Assert.True(watch.Backed);
        watch.Used(proposed[0], CraftCondition.Malleable);
        Assert.True(watch.Backed);
    }

    [Fact]
    public void A_cheap_edit_leaves_the_rest_unbacked()
    {
        var watch = Watch();
        foreach (var id in Rotation.Take(3)) watch.Used(id, CraftCondition.Normal);
        Assert.NotNull(watch.React(CraftCondition.Malleable, Rotation[3..]));
        Assert.False(watch.Backed);
    }

    [Fact]
    public void After_two_failed_solves_in_a_row_Normal_steps_stop_asking_but_other_conditions_still_ask()
    {
        var watch = Watch();
        watch.Unback();
        watch.SolveFailed(CraftCondition.Normal);
        Assert.Equal(ReplanStep.Ask, Replanning.ForStep(CraftCondition.Normal, watch.Backed, watch.FailedSolves));
        watch.SolveFailed(CraftCondition.Good); // not a Normal step's: not counted
        Assert.Equal(ReplanStep.Ask, Replanning.ForStep(CraftCondition.Normal, watch.Backed, watch.FailedSolves));
        watch.SolveFailed(CraftCondition.Normal);
        Assert.Equal(ReplanStep.Cheap, Replanning.ForStep(CraftCondition.Normal, watch.Backed, watch.FailedSolves));
        Assert.Equal(ReplanStep.Ask, Replanning.ForStep(CraftCondition.Good, watch.Backed, watch.FailedSolves));
        Assert.Equal(ReplanStep.Ask, Replanning.ForStep(CraftCondition.Malleable, watch.Backed, watch.FailedSolves));
    }

    [Fact]
    public void A_Material_Miracle_leaves_the_rest_unbacked()
    {
        var watch = Watch();
        watch.ConditionRerolled();
        Assert.False(watch.Backed);
    }

    [Theory]
    [InlineData(CraftCondition.Good)]
    [InlineData(CraftCondition.Excellent)]
    public void Ordinary_special_steps_ask_even_after_Normal_retries_run_out(CraftCondition condition)
        => Assert.Equal(ReplanStep.Ask, Replanning.ForStep(condition, backed: true, failedSolves: 5));

    [Theory]
    [InlineData(CraftCondition.Good)]
    [InlineData(CraftCondition.Pliant)]
    [InlineData(CraftCondition.Poor)]
    public void Non_Normal_steps_ask_even_when_backed(CraftCondition condition)
        => Assert.Equal(ReplanStep.Ask, Replanning.ForStep(condition, backed: true, failedSolves: 0));
}
