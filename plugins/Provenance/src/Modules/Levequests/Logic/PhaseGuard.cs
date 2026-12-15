using System;
using System.Collections.Generic;

namespace Provenance.Modules.Levequests.Logic;

/// <summary>
/// The bounds of one step of a run: a hard deadline set once on entry and never pushed out, and a budget of presses per
/// action ("open slot 0", "menu", "talk"), two by default. When either runs out the run stops with a reason, so a dropped
/// callback is never pressed again and again.
/// </summary>
internal sealed class PhaseGuard
{
    private readonly Dictionary<string, int> presses = new();
    private DateTime deadline;

    /// <summary>The action whose budget ran out last in this phase, or null.</summary>
    public string? Exhausted { get; private set; }

    public void Enter(DateTime now, TimeSpan limit)
    {
        deadline = now + limit;
        presses.Clear();
        Exhausted = null;
    }

    public bool Expired(DateTime now) => now >= deadline;

    /// <summary>Counts a press of <paramref name="action"/>; false (and nothing to press) once it had <paramref name="max"/> already.</summary>
    public bool TryPress(string action, int max = 2)
    {
        var done = presses.GetValueOrDefault(action);
        if (done >= max)
        {
            Exhausted = action;
            return false;
        }
        presses[action] = done + 1;
        return true;
    }
}
