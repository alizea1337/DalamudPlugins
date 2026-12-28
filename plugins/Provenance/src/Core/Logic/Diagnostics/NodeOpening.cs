using System;

namespace Provenance.Core.Logic.Diagnostics;

/// <summary>
/// How long a gathering node takes from Provenance's click to its window and on to the first action in it: one line per node opened. Seen
/// frame by frame, so the pauses the gatherer keeps between its looks don't blur it.
/// </summary>
public sealed class NodeOpening
{
    /// <summary>A click nothing came of is forgotten after this long (seconds), and so is an open node left alone.</summary>
    public const double Longest = 60;

    private int clicks;
    private ulong clicked;
    private double clickedAt, openedAt = double.NaN;

    public bool Watching => clicks > 0;

    public void Clicked(ulong node, double now)
    {
        if (node != clicked) Forget(); // the clicks on one that never opened aren't this one's
        if (!double.IsNaN(openedAt)) return;
        clicked = node;
        clicks++;
        clickedAt = now;
    }

    /// <param name="window">The node's window can be used.</param>
    /// <param name="acting">A gathering action runs.</param>
    public string? Frame(double now, bool window, bool acting)
    {
        if (clicks == 0) return null;
        if (now - (double.IsNaN(openedAt) ? clickedAt : openedAt) > Longest || !window && !acting && !double.IsNaN(openedAt)) { Forget(); return null; }
        if (double.IsNaN(openedAt) && window) openedAt = now;
        if (!acting || double.IsNaN(openedAt)) return null;
        var line = FormattableString.Invariant($"node opened: its window was ready {openedAt - clickedAt:0.00} s after the click")
            + (clicks > 1 ? $" (the {clicks}{(clicks == 2 ? "nd" : clicks == 3 ? "rd" : "th")})" : "")
            + FormattableString.Invariant($", the first action ran {now - openedAt:0.00} s later");
        Forget();
        return line;
    }

    private void Forget() => (clicks, openedAt) = (0, double.NaN);
}
