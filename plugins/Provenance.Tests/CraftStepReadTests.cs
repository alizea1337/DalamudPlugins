using System;
using Provenance.Core.Logic.Crafting;
using Xunit;

namespace Provenance.Tests;

/// <summary>The synthesis step a re-plan was asked for, read at dispatch and again when the answer comes.</summary>
public sealed class CraftStepReadTests
{
    private static readonly CraftReading Seen = default(CraftReading) with { Progress = 800, Quality = 200, Cp = 540, ConditionCode = 1 };
    private static readonly TimeSpan Moment = TimeSpan.FromMilliseconds(300);

    [Fact]
    public void A_previous_action_cannot_be_confirmed_by_an_older_or_missing_step()
    {
        Assert.Equal(ReplanValidity.Unreadable, Replanning.AfterAction(5, -1, false));
        Assert.Equal(ReplanValidity.Unreadable, Replanning.AfterAction(5, 4, false));
        Assert.Equal(ReplanValidity.Unreadable, Replanning.AfterAction(5, 5, false));
        Assert.Equal(ReplanValidity.Current, Replanning.AfterAction(5, 6, false));
        Assert.Equal(ReplanValidity.Current, Replanning.AfterAction(5, 5, true)); // non-step actions
        Assert.Equal(ReplanValidity.StepChanged, Replanning.AfterAction(5, 4, true));
        Assert.Equal(ReplanValidity.Current, Replanning.AfterAction(5, -1, true)); // unreadable to the end: unknown, go on
        Assert.Equal(ReplanValidity.Unreadable, Replanning.GuardStep(5, -1, TimeSpan.Zero));
        Assert.Equal(ReplanValidity.Current, Replanning.GuardStep(5, -1, Replanning.StepReread));
        Assert.Equal(ReplanValidity.StepChanged, Replanning.GuardStep(5, 6, TimeSpan.Zero));
        Assert.Equal(ReplanValidity.StepChanged, Replanning.GuardStep(5, 4, Replanning.StepReread));
    }

    [Fact]
    public void A_lagging_display_gets_one_bounded_reread_but_a_manual_advance_invalidates_the_plan()
    {
        Assert.Equal(ReplanValidity.Unreadable, Replanning.CheckStep(5, Seen, 4, Seen, Moment));
        Assert.Equal(ReplanValidity.Current, Replanning.CheckStep(5, Seen, 5, Seen, TimeSpan.Zero));
        Assert.Equal(ReplanValidity.StepChanged, Replanning.CheckStep(5, Seen, 4, Seen, Replanning.StepReread));
        Assert.Equal(ReplanValidity.StepChanged, Replanning.CheckStep(5, Seen, 6, Seen, TimeSpan.Zero));
    }


    [Fact]
    public void Unreadable_step_data_on_return_is_read_again_for_a_moment()
    {
        Assert.Equal(ReplanValidity.Unreadable, Replanning.CheckStep(5, Seen, -1, default, TimeSpan.Zero));
        Assert.Equal(ReplanValidity.Unreadable, Replanning.CheckStep(5, Seen, -1, default, Moment));
        // Still unreadable after about a second: taken as changed (the craft is finished by hand).
        Assert.Equal(ReplanValidity.StepChanged, Replanning.CheckStep(5, Seen, -1, default, Replanning.StepReread));
    }

    [Fact]
    public void A_readable_step_that_moved_on_is_a_change_and_the_same_step_is_current()
    {
        Assert.Equal(ReplanValidity.StepChanged, Replanning.CheckStep(5, Seen, 6, Seen, TimeSpan.Zero));
        Assert.Equal(ReplanValidity.Current, Replanning.CheckStep(5, Seen, 5, Seen, TimeSpan.Zero));
    }

    [Fact]
    public void An_unreadable_step_at_dispatch_sends_no_solve_until_it_is_read_and_one_that_recovers_to_the_same_step_is_current()
    {
        Assert.Equal(StepDispatch.Wait, Replanning.DispatchStep(-1, TimeSpan.Zero));
        Assert.Equal(StepDispatch.Wait, Replanning.DispatchStep(-1, Moment));
        Assert.Equal(StepDispatch.Send, Replanning.DispatchStep(5, Moment));
        Assert.Equal(ReplanValidity.Current, Replanning.CheckStep(5, Seen, 5, Seen, TimeSpan.Zero));
    }

    [Fact]
    public void A_step_that_stays_unreadable_at_dispatch_sends_no_solve_at_all()
        => Assert.Equal(StepDispatch.Skip, Replanning.DispatchStep(-1, Replanning.StepReread));
}
