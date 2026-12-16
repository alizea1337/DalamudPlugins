using System.Collections.Generic;

namespace Provenance.Core.Logic.Character;

/// <summary>Framework-thread FIFO. Even a loaded reply belongs to its reader until it polls or times out.</summary>
internal sealed class AchievementProgressSlot
{
    private const int TimeoutMs = 5000;
    private readonly List<(object Caller, long Until)> waiting = [];
    private object? reader;
    private long until;

    /// <summary>Join the queue or renew this caller's place, and report whether it is their turn.</summary>
    public bool Available(object caller, long now)
    {
        if (now >= until) reader = null;
        if (reader == caller) return false;
        // A caller may disappear without cancelling. Polling keeps its place, never a second turn.
        var queued = false;
        for (var i = waiting.Count - 1; i >= 0; i--)
        {
            if (now >= waiting[i].Until) waiting.RemoveAt(i);
            else if (waiting[i].Caller == caller)
            {
                waiting[i] = (caller, now + TimeoutMs);
                queued = true;
            }
        }
        if (!queued) waiting.Add((caller, now + TimeoutMs));
        return reader == null && waiting[0].Caller == caller;
    }

    public bool Sent(object caller, long now, bool inFlight = false)
    {
        if (!Available(caller, now) || inFlight) return false;
        waiting.RemoveAt(0);
        reader = caller;
        until = now + TimeoutMs;
        return true;
    }

    public void Release(object caller)
    {
        if (reader == caller) reader = null;
        for (var i = 0; i < waiting.Count; i++)
            if (waiting[i].Caller == caller) { waiting.RemoveAt(i); return; }
    }
}
