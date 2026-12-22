using System;

namespace Provenance.Core.Logic.Run;

/// <summary>What one look at a counter's windows does.</summary>
public enum LeavingStep
{
    /// <summary>None is open and the game has let the character go.</summary>
    Done,
    /// <summary>The game is between scene steps, or still holds the character: a menu may come back.</summary>
    Wait,
    Close,
    /// <summary>The time is up with a window open, or with the character still held.</summary>
    TimedOut,
}

/// <summary>
/// Leaving a counter's windows, for everyone who does: closed again on each look (nothing closes while the game has scene tasks
/// pending, and a menu can come back after its shop closed) until they are gone, within a bound. Which windows, and what a time
/// that ran out means, is the caller's.
/// </summary>
internal sealed class WindowLeaving
{
    /// <summary>How long leaving may take, unless a caller says otherwise.</summary>
    public static readonly TimeSpan Within = TimeSpan.FromSeconds(5);

    private DateTime by;

    public void Begin(DateTime now, TimeSpan within) => by = now + within;

    /// <summary>The time is up (always, before the first <see cref="Begin"/>).</summary>
    public bool Late(DateTime now) => now > by;

    /// <param name="open">One of the visit's windows is open.</param>
    /// <param name="occupied">The game still holds the character.</param>
    /// <param name="sceneBusy">Nothing may be sent now.</param>
    public LeavingStep Next(DateTime now, bool open, bool occupied, bool sceneBusy)
        => !open && !occupied ? LeavingStep.Done
            : Late(now) ? LeavingStep.TimedOut
            : open && !sceneBusy ? LeavingStep.Close : LeavingStep.Wait;
}
