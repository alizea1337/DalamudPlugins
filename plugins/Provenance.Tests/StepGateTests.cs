using System;
using Provenance.Core.Logic.Quests;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// The stepper's one guard where a step starts (Approach and Act): every path that starts a step goes through it, so the
/// enemy that comes into view on the way, the fight back when attacked on the way, and the fight from the settle wait
/// are all handed over when the run doesn't play that kind. Without a gate, nothing changes.
/// </summary>
public sealed class StepGateTests
{
    private static readonly Func<StepKind, bool> TalkAndTravel = k => k is StepKind.Wait or StepKind.Done or StepKind.Talk or StepKind.Go or StepKind.Dismount;

    private static StepPlan Plan(StepKind kind) => new(kind, "x");

    [Theory]
    [InlineData(StepKind.Fight)]
    [InlineData(StepKind.MountAction)]
    [InlineData(StepKind.Talk)]
    [InlineData(StepKind.UseItem)]
    [InlineData(StepKind.Go)]
    public void Without_a_gate_every_step_starts_as_before(StepKind kind)
        => Assert.False(StepGate.HandsOver(null, Plan(kind)));

    [Fact]
    public void An_enemy_coming_into_view_on_the_way_is_handed_over()
        => Assert.True(StepGate.HandsOver(TalkAndTravel, Plan(StepKind.Fight)));

    [Theory]
    [InlineData(StepKind.Fight)]
    [InlineData(StepKind.MountAction)]
    public void Fighting_back_when_attacked_on_the_way_is_handed_over(StepKind kind)
        => Assert.True(StepGate.HandsOver(TalkAndTravel, Plan(kind)));

    [Fact]
    public void A_fight_from_the_settle_wait_is_handed_over()
        => Assert.True(StepGate.HandsOver(TalkAndTravel, Plan(StepKind.Fight)));

    [Fact]
    public void A_talk_or_trip_the_run_plays_still_starts()
    {
        Assert.False(StepGate.HandsOver(TalkAndTravel, Plan(StepKind.Talk)));
        Assert.False(StepGate.HandsOver(TalkAndTravel, Plan(StepKind.Go)));
    }

    [Fact]
    public void Under_a_gate_the_quests_own_questions_are_left_to_the_player()
    {
        // A trial's "Undertake …?" is one of the quest's own Yes/No questions: never answered under a gate.
        Assert.False(StepGate.AnswersOwnQuestions(TalkAndTravel));
        Assert.True(StepGate.AnswersOwnQuestions(null));
    }
}
