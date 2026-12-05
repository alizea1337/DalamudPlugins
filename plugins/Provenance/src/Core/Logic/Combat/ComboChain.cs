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

/// <summary>A monster of the kind being farmed, as the hunter sees it while searching.</summary>
/// <param name="Attackable">A hostile combatant, alive and targetable.</param>
/// <param name="FromSpot">How far it is from the spawn area's centre (on the ground).</param>
/// <param name="FromMe">How far it is from the character.</param>
public readonly record struct MobSeen(bool Attackable, bool InCombat, bool GivenUp, float FromSpot, float FromMe);

/// <summary>Which monsters of the farmed kind the hunter goes for, and why it went for none.</summary>
public static class MobPick
{
    /// <summary>How far past the spawn area's edge a monster still counts.</summary>
    public const float AreaMargin = 60;
    /// <summary>A monster this close to the character counts wherever the saved spawn area is.</summary>
    public const float NearMe = 50;

    public static bool Takes(MobSeen m, float radius)
        => m.Attackable && !m.InCombat && !m.GivenUp && (m.FromSpot <= radius + AreaMargin || m.FromMe <= NearMe);

    /// <summary>"16 seen: 4 fighting someone, 12 too far from the spawn area" (for the debug log); "" when there were none.</summary>
    public static string Why(IReadOnlyCollection<MobSeen> seen, float radius)
    {
        if (seen.Count == 0) return "";
        int fighting = 0, given = 0, far = 0, not = 0, taken = 0;
        foreach (var m in seen)
        {
            if (Takes(m, radius)) taken++;
            else if (!m.Attackable) not++;
            else if (m.InCombat) fighting++;
            else if (m.GivenUp) given++;
            else far++;
        }
        var parts = new List<string>();
        if (taken > 0) parts.Add($"{taken} to fight");
        if (fighting > 0) parts.Add($"{fighting} in a fight");
        if (given > 0) parts.Add($"{given} given up");
        if (far > 0) parts.Add($"{far} too far from the spawn area");
        if (not > 0) parts.Add($"{not} not attackable");
        return $"{seen.Count} seen: {string.Join(", ", parts)}";
    }
}
