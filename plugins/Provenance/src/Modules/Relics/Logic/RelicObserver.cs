using System;

namespace Provenance.Modules.Relics.Logic;

internal sealed class RelicObserver(Func<ulong> currentCharacter, Func<RelicSnapshot?> read, Action<Exception> onFailure)
{
    private ulong character;
    private int? lastVisit;
    private long nextRead;
    private volatile RelicSnapshot? snapshot;

    public bool Failed { get; private set; }
    public bool LoggedIn => character != 0;
    // An earlier observer can fail before we get a turn. Don't keep displaying old stock in that case.
    public RelicSnapshot? Latest(long now) => now < nextRead + 2000 ? snapshot : null;

    public void SelectionChanged() => snapshot = null;

    /// <summary>Visit is null off the page. Times are monotonic milliseconds.</summary>
    public void Observe(int? visit, long now)
    {
        if (visit != null && visit != lastVisit) Failed = false;
        lastVisit = visit;
        if (Failed) return;
        try
        {
            // Track logouts even while the page is closed. Only read the journal and inventory when shown.
            var who = currentCharacter();
            if (character != who)
            {
                character = who;
                snapshot = null;
                // The first frames after login can have an empty journal even with a loaded player.
                nextRead = now + 3000;
            }
            if (visit == null || who == 0)
            {
                snapshot = null;
                return;
            }
            if (now < nextRead) return;
            nextRead = now + 1000;
            snapshot = read();
        }
        catch (Exception error)
        {
            character = 0;
            snapshot = null;
            Failed = true;
            try { onFailure(error); }
            catch { /* A logging fault must also stay out of the frame loop. */ }
        }
    }
}
