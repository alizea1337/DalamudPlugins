using System;
using System.Collections.Generic;

namespace Provenance.Core.Logic.Combat;

/// <summary>One step of a job's basic combo as the game has it now.</summary>
/// <param name="Base">The action id in the kit (Split Shot).</param>
/// <param name="Adjusted">What the game turns it into at the character's level (Heated Split Shot).</param>
/// <param name="ComboFrom">The action the adjusted one continues (the Action sheet's ActionCombo); 0 for an opener.</param>
/// <param name="Ready">It can be used on the target right now.</param>
public readonly record struct ComboStep(uint Base, uint Adjusted, uint ComboFrom, bool Ready);

/// <summary>
/// Picks the next weaponskill of a basic 1-2-3 combo from the game's own combo data, so upgraded actions (Heated Slug
/// Shot continues Heated Split Shot) keep the chain going.
/// </summary>
public static class ComboChain
{
    /// <summary>
    /// The action to use now: the step that continues <paramref name="last"/> (the combo action the game remembers, or
    /// the one this plugin used last while the combo window is open), else the opener. 0 while the step it should be
    /// isn't ready (the global cooldown): pressing the opener then would break the combo.
    /// </summary>
    /// <param name="steps">The kit's steps the character has learned, opener first.</param>
    public static uint Next(IReadOnlyList<ComboStep> steps, uint last)
    {
        if (steps.Count == 0) return 0;
        if (last != 0)
        {
            foreach (var step in steps)
                if (step.ComboFrom != 0 && (step.ComboFrom == last || Continues(steps, step.ComboFrom, last)))
                    return step.Ready ? step.Adjusted : 0;
        }
        return steps[0].Ready ? steps[0].Adjusted : 0;
    }

    /// <summary>
    /// The combo action a step continues may be named by its base id while the game reports the upgraded one (or the
    /// other way round): the same kit step either way.
    /// </summary>
    private static bool Continues(IReadOnlyList<ComboStep> steps, uint comboFrom, uint last)
    {
        foreach (var s in steps)
            if ((s.Base == comboFrom || s.Adjusted == comboFrom) && (s.Base == last || s.Adjusted == last)) return true;
        return false;
    }

    /// <summary>
    /// The combo action to continue from: the game's while its combo timer runs; otherwise the weaponskill this plugin
    /// used last, while it is recent enough to still be in the combo window (should the game's combo memory not read).
    /// </summary>
    public static uint Last(uint gameCombo, bool gameTimerRunning, uint ownLast, TimeSpan sinceOwnLast, TimeSpan window)
        => gameTimerRunning && gameCombo != 0 ? gameCombo : ownLast != 0 && sinceOwnLast < window ? ownLast : 0;
}

/// <summary>Waits for the character to be out of combat for a while before the run changes jobs.</summary>
public sealed class CombatCalm(TimeSpan calm, TimeSpan limit)
{
    private DateTime? since, started;

    /// <summary>Starts waiting.</summary>
    public void Begin(DateTime now)
    {
        started = now;
        since = null;
    }

    /// <summary>
    /// True once the character has been out of combat for the whole calm time, or the wait has gone on for its limit
    /// (the run moves on either way).
    /// </summary>
    public bool Settled(bool inCombat, DateTime now)
    {
        started ??= now;
        if (now - started >= limit) return true;
        if (inCombat) { since = null; return false; }
        since ??= now;
        return now - since >= calm;
    }
}
