using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Modules.Cosmic.Logic;

internal readonly record struct CriticalIdentity(uint Mission, uint Territory, uint Job, ulong Character, long Ends)
{
    // Both timestamps come from the server clock. A later registration for the same unit has a different deadline.
    public bool FromRequest(ulong requester, long first, long last, int duration)
        => Mission != 0 && Territory != 0 && Job is >= 8 and <= 18 && Character != 0 && Character == requester &&
            first > 0 && last >= first && duration > 0 && Ends - duration >= first - 2 && Ends - duration <= last + 12;
}

internal enum CriticalRecoveryAction { Wait, Release, Continue, NeedsPlayer }
internal enum CriticalProgress { Wait, Work, Ended, CheckDelivery, Foreign }

internal sealed class CriticalRecovery(uint mission, CriticalIdentity? owned, DateTimeOffset expires)
{
    public void Claim(CriticalIdentity ticket) => owned ??= ticket;
    private DateTimeOffset next;
    private int attempts;

    public static CriticalProgress Progress(bool loaded, uint mission, uint active, bool deliveryPending)
    {
        if (!loaded) return CriticalProgress.Wait;
        if (active == mission) return CriticalProgress.Work;
        if (active != 0) return CriticalProgress.Foreign;
        return deliveryPending ? CriticalProgress.CheckDelivery : CriticalProgress.Ended;
    }

    public CriticalRecoveryAction Next(DateTimeOffset now, bool loaded, uint active, CriticalIdentity? current, bool canRelease)
    {
        if (loaded && active != mission) return CriticalRecoveryAction.Continue;
        if (now >= expires) return CriticalRecoveryAction.NeedsPlayer;
        return loaded && canRelease && owned is { } ticket && ticket == current && attempts < 2 && now >= next
            ? CriticalRecoveryAction.Release : CriticalRecoveryAction.Wait;
    }

    public void Sent(DateTimeOffset now) { attempts++; next = now.AddSeconds(4); }
}

internal static class CriticalRecipe
{
    public static bool Supported(int count, uint finalItem, IReadOnlyList<uint> scored, int score)
        => count == 1 && finalItem != 0 && score > 0 && scored.Contains(finalItem);
}
