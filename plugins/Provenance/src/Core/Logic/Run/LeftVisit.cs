using System;

namespace Provenance.Core.Logic.Run;

/// <summary>
/// The visit to an NPC a run was stopped in the middle of: its windows are closed once the run has ended, for
/// <see cref="WindowLeaving.Within"/> at most. Once one of them was seen, or the time for its menu to come back is up, it is over for
/// good the moment the game lets the character go, so what opens after that (a later visit's, another activity's or the player's own) is
/// never closed. Asked every frame.
/// </summary>
internal sealed class LeftVisit
{
    /// <summary>A close, the one the stop itself sent included, gets this long to land before the next.</summary>
    private static readonly TimeSpan CloseEvery = TimeSpan.FromMilliseconds(300);

    /// <summary>The vendor's menu may still come back this long after a visit whose windows were gone, to a character that is free.</summary>
    private static readonly TimeSpan MenuBackWithin = TimeSpan.FromSeconds(1);

    private readonly WindowLeaving leaving = new();
    private ulong npc;
    private DateTime answerBy, nextClose;

    public bool Active => npc != 0;

    /// <param name="answerBy">A talk was just asked for: until then the game may still open it for a character that is free. Null: only the menu can come back.</param>
    public void Begin(ulong npc, DateTime now, DateTime? answerBy = null)
    {
        this.npc = npc;
        this.answerBy = answerBy ?? now + MenuBackWithin;
        nextClose = now + CloseEvery;
        leaving.Begin(now, WindowLeaving.Within);
    }

    public void End() => npc = 0;

    /// <summary>One look: true when the visit's windows are to be closed now.</summary>
    /// <param name="with">Who the character is with (0: nobody known; nothing is closed, since the window can be anyone's).</param>
    /// <param name="open">One of the visit's windows is open.</param>
    /// <param name="occupied">The game holds the character.</param>
    /// <param name="hold">Nothing may be closed now, but the visit isn't over for that.</param>
    public bool CloseNow(DateTime now, ulong with, bool open, bool occupied, bool hold)
    {
        if (!Active) return false;
        if (with != 0 && with != npc) { End(); return false; }
        if (open || occupied) answerBy = default;
        var step = leaving.Next(now, open, occupied || now < answerBy, hold || with == 0 || now < nextClose);
        if (step is LeavingStep.Done or LeavingStep.TimedOut) End();
        if (step != LeavingStep.Close) return false;
        nextClose = now + CloseEvery;
        return true;
    }
}
