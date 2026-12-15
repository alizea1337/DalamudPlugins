using System;
using System.Collections.Generic;

namespace Provenance.Modules.Levequests.Logic;

/// <summary>
/// The bounds of one step of a run: a hard deadline set once on entry and never pushed out, and a budget of presses per
/// action ("open slot 0", "menu", "talk"), two by default. A press counts only once it was fired (<see cref="Pressed"/>):
/// the caller asks <see cref="CanPress"/>, checks the window is ready, fires, then counts; a frame where nothing could be
/// fired costs nothing. After a fired press the next one of that action waits for its gap (a press still in flight is
/// never fired again at once). When the deadline or a budget runs out the run stops with a reason.
/// </summary>
internal sealed class PhaseGuard
{
    private readonly Dictionary<string, int> presses = new();
    private readonly Dictionary<string, DateTime> last = new();
    private DateTime deadline;

    /// <summary>The action whose budget ran out last in this phase, or null.</summary>
    public string? Exhausted { get; private set; }

    public void Enter(DateTime now, TimeSpan limit)
    {
        deadline = now + limit;
        presses.Clear();
        last.Clear();
        Exhausted = null;
    }

    public bool Expired(DateTime now) => now >= deadline;

    /// <summary>
    /// Whether <paramref name="action"/> may be fired now: false while its last press is younger than
    /// <paramref name="gap"/> (still in flight), and false once it was fired <paramref name="max"/> times and the last
    /// press had its time (then <see cref="Exhausted"/> names it).
    /// </summary>
    public bool CanPress(string action, DateTime now, int max = 2, TimeSpan gap = default)
    {
        if (last.TryGetValue(action, out var at) && now - at < gap) return false;
        if (presses.GetValueOrDefault(action) < max) return true;
        Exhausted = action;
        return false;
    }

    /// <summary>A press of <paramref name="action"/> was fired: it counts.</summary>
    public void Pressed(string action, DateTime now)
    {
        presses[action] = presses.GetValueOrDefault(action) + 1;
        last[action] = now;
    }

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
