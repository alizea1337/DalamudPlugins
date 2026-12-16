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
    [InlineData(UnlockState.NeedsBattleTrial, UnlockMove.Accept)]
    [InlineData(UnlockState.Accepted, UnlockMove.Play)]
    [InlineData(UnlockState.NeedsQuest, UnlockMove.NeedsQuest)]
    [InlineData(UnlockState.NeedsLevel, UnlockMove.NeedsLevel)]
    [InlineData(UnlockState.Unknown, UnlockMove.Unknown)]
    [InlineData(UnlockState.Open, UnlockMove.NothingLocked)]
    public void The_next_counters_state_decides_the_move(UnlockState state, UnlockMove move)
        => Assert.Equal(move, UnlockSteps.For(Status(state)));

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
}
