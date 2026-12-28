using System;

namespace Provenance.Core.Logic.Diagnostics;

/// <summary>
/// Measures how soon the game would take Mount after something that holds the character (a loading screen, a gathering node), whether or
/// not anybody presses it: one line each time, or none where the moment passes unmeasured.
/// </summary>
public sealed class MountWait
{
    /// <summary>Looked for this long (seconds): longer than any wait of the travel code's.</summary>
    public const double Longest = 15;

    private string? after;
    private double since;
    private uint refusal;

    public bool Waiting => after != null;

    /// <param name="what">What just ended, as it follows "after".</param>
    public void Begin(string what, double now) => (after, since, refusal) = (what, now, 0);

    /// <summary>One frame: the line once the game would take Mount, or once it was looked for long enough.</summary>
    /// <param name="applies">Still a character on foot, in the open, with nothing new holding it.</param>
    /// <param name="status">The game's own answer for the Mount action (0: it would take it, else a message row).</param>
    public string? Frame(double now, bool applies, uint status)
    {
        if (after is not { } what) return null;
        var took = now - since;
        if (!applies) after = null;
        if (after == null || status != 0 && took <= Longest)
        {
            refusal = status;
            return null;
        }
        after = null;
        var before = refusal != 0 ? $" (until then message row {refusal})" : "";
        return status == 0
            ? FormattableString.Invariant($"the game would take Mount {took:0.00} s after {what}{before}")
            : FormattableString.Invariant($"the game wouldn't take Mount within {Longest:0} s after {what} (message row {status})");
    }
}
