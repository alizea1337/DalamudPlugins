using System;

namespace Provenance.Modules.Tribes.Logic;

internal enum StrikeAttempt { Wait, Changed, Refused, Used }

internal sealed class FirstStrike(Func<bool> stillNeeded)
{
    private DateTime retryAt;

    public StrikeAttempt Try(DateTime now, Func<bool> use)
    {
        if (now < retryAt) return StrikeAttempt.Wait;
        if (!stillNeeded()) return StrikeAttempt.Changed;
        if (use()) return StrikeAttempt.Used;
        retryAt = now.AddSeconds(1);
        return StrikeAttempt.Refused;
    }
}
