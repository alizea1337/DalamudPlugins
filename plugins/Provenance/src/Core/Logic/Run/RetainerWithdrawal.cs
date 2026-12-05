using System;

namespace Provenance.Core.Logic.Run;

internal sealed class RetainerSampling
{
    private DateTime next;

    public bool Due(DateTime now, bool beforeDismiss)
    {
        if (!beforeDismiss && now < next) return false;
        next = now.AddSeconds(1);
        return true;
    }
}

internal static class RetainerWithdrawal
{
    // Crystal stacks in particular can move only in part. Credit what actually left the source.
    public static int Confirmed(int before, int remaining, int bagBefore, int bagNow)
    {
        var moved = Math.Max(0, before - remaining);
        return bagNow - bagBefore >= moved ? moved : 0;
    }
}
