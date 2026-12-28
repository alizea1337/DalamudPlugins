using System;
using System.Globalization;

namespace Provenance.Core.Logic.Run;

/// <summary>
/// For the log only: whether a Yes clicked while the game still had it greyed out (<see cref="YesHold"/>) closed its question. It
/// decides whether such a click is worth keeping. The question's text is only compared, never given out: it can name a player.
/// </summary>
internal sealed class GreyedYes
{
    /// <summary>A window still open this long after the click took no notice of it. Shorter than the wait before the next such click.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(1.5);

    private (DateTime At, uint Window, string? Text)? click;
    private int more;

    public bool Watching => click != null;

    /// <summary>A Yes was clicked on this window.</summary>
    public void Clicked(DateTime now, uint window, string? text, bool greyed)
    {
        if (greyed)
        {
            click = (now, window, text);
            more = 0;
        }
        else if (click != null) more++;
    }

    /// <summary>What became of the window, once; null while that is open or nothing is watched.</summary>
    /// <param name="window">The Yes/No that's up now, 0 for none.</param>
    public string? Outcome(DateTime now, uint window, string? text)
    {
        if (click is not { } c) return null;
        var closed = window != c.Window || text != c.Text;
        var since = now - c.At;
        if (!closed && since < Patience) return null;
        click = null;
        return string.Create(CultureInfo.InvariantCulture, $"{(closed ? "closed" : "still open")} {since.TotalSeconds:0.0} s after the click")
               + (more > 0 ? $", {more} more click{(more == 1 ? "" : "s")} in between" : "");
    }
}
