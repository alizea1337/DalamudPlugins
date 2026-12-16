using System;

namespace Provenance.Core.Logic.Quests;

/// <summary>
/// A run that plays only some kinds of quest step (<c>StepOptions.Plays</c>): the stepper checks this where any step
/// starts, before it moves or acts, and hands the rest to the player. Under such a gate the quest's own Yes/No questions
/// (a trial's "Undertake …?", a ride) are the player's too. No gate (null): every step and question as before.
/// </summary>
public static class StepGate
{
    public static bool HandsOver(Func<StepKind, bool>? plays, StepPlan step) => plays != null && !plays(step.Kind);

    public static bool AnswersOwnQuestions(Func<StepKind, bool>? plays) => plays == null;
}
