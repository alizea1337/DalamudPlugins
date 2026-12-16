using System;

namespace Provenance.Core.Logic.Run;

/// <summary>Retries closing the exact window captured during contact, until it closes, changes hands or times out.</summary>
internal sealed class FailureWindowCleanup(ushort window, ulong actor)
{
    private DateTime deadline, next;

    private bool Matches(ushort visible, ulong owner) => visible == window && (owner == 0 || owner == actor);

    public bool Begin(DateTime now, ushort visible, ulong owner)
    {
        if (!Matches(visible, owner)) return false;
        deadline = now.AddSeconds(8);
        next = default;
        return true;
    }

    public bool Expired(DateTime now) => now >= deadline;

    public bool Finished(DateTime now, ushort visible, ulong owner, bool busy, Action close)
    {
        if (Expired(now) || !Matches(visible, owner)) return true;
        if (!busy && now >= next)
        {
            close();
            next = now.AddMilliseconds(300);
        }
        return false;
    }
}
