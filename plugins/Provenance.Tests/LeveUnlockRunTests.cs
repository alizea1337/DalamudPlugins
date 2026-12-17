using System;
using Provenance.Core.Logic.Quests;
using Provenance.Modules.Levequests.Logic;
using Xunit;

namespace Provenance.Tests;

public sealed class LeveUnlockRunTests
{
    private static CounterStatus Status(UnlockState state)
        => new(new CounterUnlock(1, [new QuestGate(100, 15, UnlockClasses.Any, Array.Empty<uint>(), false)], false), state, 100, 0, 15);

    [Theory]
    [InlineData(UnlockState.Available, UnlockMove.Accept)]
    [InlineData(UnlockState.NeedsBattleTrial, UnlockMove.NeedsBattleTrial)]
    [InlineData(UnlockState.Accepted, UnlockMove.Play)]
    [InlineData(UnlockState.NeedsQuest, UnlockMove.NeedsQuest)]
    [InlineData(UnlockState.NeedsLevel, UnlockMove.NeedsLevel)]
    [InlineData(UnlockState.Unknown, UnlockMove.Unknown)]
    [InlineData(UnlockState.Open, UnlockMove.NothingLocked)]
    public void The_next_counters_state_decides_the_move(UnlockState state, UnlockMove move)
        => Assert.Equal(move, UnlockSteps.For(Status(state)));

    private static CounterStatus Battle(UnlockState state, uint quest = 100)
        => new(new CounterUnlock(1, [new QuestGate(100, 30, UnlockClasses.WarOrMagic, Array.Empty<uint>(), false)], true), state, quest, 0, 30);

    [Theory]
    [InlineData(UnlockState.NeedsBattleTrial, true)]
    [InlineData(UnlockState.NeedsLevel, true)]
    [InlineData(UnlockState.Accepted, false)]
    [InlineData(UnlockState.NeedsQuest, false)]
    [InlineData(UnlockState.Open, false)]
    [InlineData(UnlockState.ProbablyOpen, false)]
    public void A_battle_counters_quest_giver_can_be_visited_while_the_quest_waits_on_the_player(UnlockState state, bool visit)
        => Assert.Equal(visit, UnlockSteps.CanVisitGiver(Battle(state)));

    [Fact]
    public void A_counter_without_a_battle_quest_or_without_a_known_quest_has_no_giver_visit()
    {
        Assert.False(UnlockSteps.CanVisitGiver(Status(UnlockState.NeedsLevel)));
        Assert.False(UnlockSteps.CanVisitGiver(Battle(UnlockState.NeedsLevel, quest: 0)));
    }

    [Fact]
    public void No_locked_counter_leaves_nothing_to_do()
        => Assert.Equal(UnlockMove.NothingLocked, UnlockSteps.For(null));

    [Theory]
    [InlineData(StepKind.Talk, true)]
    [InlineData(StepKind.Go, true)]
    [InlineData(StepKind.Wait, true)]
    [InlineData(StepKind.Dismount, true)]
    [InlineData(StepKind.Done, true)]
    [InlineData(StepKind.Fight, false)]
    [InlineData(StepKind.AskUser, false)]
    [InlineData(StepKind.UseItem, false)]
    [InlineData(StepKind.Emote, false)]
    [InlineData(StepKind.Say, false)]
    [InlineData(StepKind.Craft, false)]
    [InlineData(StepKind.Gather, false)]
    [InlineData(StepKind.SwitchJob, false)]
    [InlineData(StepKind.MountAction, false)]
    public void Only_talk_and_travel_steps_are_played_the_rest_pause_for_the_player(StepKind kind, bool plays)
        => Assert.Equal(plays, UnlockSteps.Plays(kind));

    [Theory]
    [InlineData(15u, 8u, 15u)]   // already a crafter: stays
    [InlineData(17u, 8u, 17u)]   // a gatherer: stays
    [InlineData(19u, 8u, 8u)]    // a battle class: the page's class when it has a gearset
    [InlineData(19u, 18u, 18u)]  // Fisher counts as the page's class
    public void The_unlock_runs_on_a_crafting_or_gathering_class_never_a_battle_one(uint current, uint preferred, uint expected)
        => Assert.Equal(expected, UnlockSteps.JobFor(current, preferred, _ => true));

    [Fact]
    public void Without_the_page_classs_gearset_any_crafting_or_gathering_set_does_and_none_refuses()
    {
        Assert.Equal(10u, UnlockSteps.JobFor(19, 8, j => j == 10));
        Assert.Equal(0u, UnlockSteps.JobFor(19, 8, _ => false));
    }
}
