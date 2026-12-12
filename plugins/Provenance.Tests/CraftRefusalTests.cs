using System;
using Provenance.Core.Logic.Crafting;
using Xunit;

namespace Provenance.Tests;

/// <summary>A nonessential action the game refuses on a Cosmic craft: Raphael is asked again from the state without it.</summary>
public sealed class CraftRefusalTests
{
    private const uint HeartAndSoul = 100419, QuickInnovation = 100459, TrainedPerfection = 100475, BasicTouch = 100002, BasicSynthesis = 100001,
        Veneration = 19297;

    // A short recipe both specialist actions can be used on.
    private static readonly SimSettings Short = new SimSettings(676, 60, 397, 25100, 331, 338, 100) with { HeartAndSoul = true, QuickInnovation = true };

    private static ServeAnswer Solved(params uint[] actions) => new(1, ServeOutcome.Solved, 40, actions, "");

    [Fact]
    public void Refusal_cannot_spend_the_finish_on_a_longer_rotation()
    {
        var adjusted = Refusal.RuledOut(SimState.Start(Short), SimAction.HeartAndSoul)!.Value;
        var answer = Solved(BasicTouch, BasicSynthesis);
        Assert.Equal(RefusalStep.Skip, Refusal.Settle(Short, adjusted, [BasicSynthesis], answer, false, CraftCondition.Normal, 1).Step);
        Assert.Equal(RefusalStep.Replace, Refusal.Settle(Short, adjusted, [BasicSynthesis], answer, false, CraftCondition.Normal, 2).Step);
    }

    [Fact]
    public void A_refused_specialist_action_rules_out_both_and_Trained_Perfection_only_itself()
    {
        var start = SimState.Start(Short);
        var hs = Refusal.RuledOut(start, SimAction.HeartAndSoul);
        Assert.NotNull(hs);
        Assert.False(hs.Value.HeartAndSoulAvailable);
        Assert.False(hs.Value.QuickInnovationAvailable);
        Assert.True(hs.Value.TrainedPerfectionAvailable);
        var tp = Refusal.RuledOut(start, SimAction.TrainedPerfection);
        Assert.NotNull(tp);
        Assert.False(tp.Value.TrainedPerfectionAvailable);
        Assert.True(tp.Value.HeartAndSoulAvailable);
        // Why the game refused anything else isn't known: the guarded fallback takes it.
        Assert.Null(Refusal.RuledOut(start, SimAction.Veneration));
    }

    [Theory]
    [InlineData(true, true, false, true, true, true)]
    [InlineData(false, true, false, true, true, false)] // an ordinary craft
    [InlineData(true, false, false, true, true, false)] // not watching
    [InlineData(true, true, true, true, true, false)]   // an essential action
    [InlineData(true, true, false, false, true, false)] // a refusal the worker can't model
    [InlineData(true, true, false, true, false, false)] // the solver isn't ready
    public void Only_a_refusal_the_worker_can_model_on_a_watched_Cosmic_craft_asks_Raphael(bool cosmic, bool watching, bool essential, bool modelled,
        bool solverReady, bool replans)
        => Assert.Equal(replans, Refusal.Replans(cosmic, watching, essential, modelled, solverReady));

    [Fact]
    public void After_a_refused_opener_the_settle_waits_without_an_answer_takes_a_valid_one_and_falls_back_once_the_wait_runs_out()
    {
        var adjusted = Refusal.RuledOut(SimState.Start(Short), SimAction.HeartAndSoul)!.Value;
        // Heart and Soul was refused; Quick Innovation, which takes no step either, came next.
        uint[] oldTail = [QuickInnovation, BasicTouch, BasicSynthesis];
        var waiting = Refusal.Settle(Short, adjusted, oldTail, null, expired: false, CraftCondition.Normal);
        Assert.Equal(RefusalStep.Wait, waiting.Step);
        var answered = Refusal.Settle(Short, adjusted, oldTail, Solved(BasicTouch, BasicSynthesis), expired: false, CraftCondition.Normal);
        Assert.Equal(RefusalStep.Replace, answered.Step);
        Assert.Equal([BasicTouch, BasicSynthesis], answered.Actions);
        Assert.Equal(RefusalStep.Skip, Refusal.Settle(Short, adjusted, oldTail, null, expired: true, CraftCondition.Normal).Step);
    }

    [Fact]
    public void A_lower_quality_replacement_is_taken_when_the_old_tail_scores_higher_only_by_crediting_what_the_refusal_ruled_out()
    {
        var start = SimState.Start(Short);
        uint[] oldTail = [QuickInnovation, BasicTouch, BasicSynthesis];
        uint[] replacement = [BasicTouch, BasicSynthesis];
        // Against the state before the refusal the old tail looks better (Quick Innovation still counted).
        Assert.True(Replanning.Quality(Short, start, RaphaelSim.FromIds(oldTail)!, CraftCondition.Normal)
                    > Replanning.Quality(Short, start, RaphaelSim.FromIds(replacement)!, CraftCondition.Normal));
        var adjusted = Refusal.RuledOut(start, SimAction.HeartAndSoul)!.Value;
        var outcome = Refusal.Settle(Short, adjusted, oldTail, Solved(replacement), expired: false, CraftCondition.Normal);
        Assert.Equal(RefusalStep.Replace, outcome.Step);
        Assert.True(outcome.Quality > 0);
    }

    [Fact]
    public void A_replacement_no_better_than_an_old_tail_that_needs_nothing_ruled_out_is_not_taken()
    {
        var adjusted = Refusal.RuledOut(SimState.Start(Short), SimAction.TrainedPerfection)!.Value;
        uint[] oldTail = [Veneration, BasicTouch, BasicSynthesis];
        var outcome = Refusal.Settle(Short, adjusted, oldTail, Solved(Veneration, BasicTouch, BasicSynthesis, BasicSynthesis), expired: false, CraftCondition.Normal);
        Assert.Equal(RefusalStep.Skip, outcome.Step);
        Assert.Equal(RefusalStep.Skip, Refusal.Settle(Short, adjusted, oldTail, new ServeAnswer(1, ServeOutcome.NoSolution, 5, Array.Empty<uint>(), ""),
            expired: false, CraftCondition.Normal).Step);
    }

    [Fact]
    public void A_replacement_that_does_not_finish_is_not_taken()
    {
        var adjusted = Refusal.RuledOut(SimState.Start(Short), SimAction.HeartAndSoul)!.Value;
        var outcome = Refusal.Settle(Short, adjusted, [QuickInnovation, BasicTouch, BasicSynthesis], Solved(BasicTouch), expired: false, CraftCondition.Normal);
        Assert.Equal(RefusalStep.Skip, outcome.Step);
    }
}
