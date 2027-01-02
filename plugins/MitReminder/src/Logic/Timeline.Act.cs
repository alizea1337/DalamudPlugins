namespace MitReminder.Logic;

// Entity and base ID have to be resolved in the live object table. Zero duration denotes an action effect.
internal readonly record struct ActSignal(uint ActionId, uint DataId, uint ActorId, int AgeMs, int DurationMs = 0)
{
    public const int MaxAgeMs = 1500;
}

internal sealed partial class Timeline
{
    private void ApplyLog(long now, ReadOnlySpan<ActSignal> log)
    {
        Match? start = null;
        Hit? effect = null;
        uint effectAction = 0;
        long effectAt = 0;
        foreach (var entry in log)
        {
            if (entry.AgeMs is < 0 or > ActSignal.MaxAgeMs || entry.ActorId is 0 or 0xE0000000 ||
                entry.DataId == 0 || entry.ActionId == 0 || entry.DurationMs < 0)
                continue;
            long time = now - entry.AgeMs;
            if (time <= rejectedThrough || time <= corrected || ActorBase == entry.DataId && actor != entry.ActorId)
                continue;

            if (entry.DurationMs > 0)
            {
                if (entry.AgeMs > entry.DurationMs || lastAnchor is long prior && actor == entry.ActorId &&
                    time - prior < phases[phaseIndex].Anchors[lastIndex].DurationMs - 500)
                    continue;

                for (int p = 0; p < phases.Length; p++)
                {
                    if (phaseIndex >= 0 && p != phaseIndex)
                        continue; // Only a live cast can advance an established phase.
                    var anchors = phases[p].Anchors;
                    for (int i = 0; i < anchors.Length; i++)
                    {
                        var anchor = anchors[i];
                        if (anchor.Secondary || entry.DataId != anchor.DataId || entry.ActionId != anchor.ActionId ||
                            Math.Abs(anchor.DurationMs - entry.DurationMs) > 500 ||
                            p == phaseIndex && anchor.AtMs <= referenceMs || !Allowed(p, i, time))
                            continue;
                        var candidate = new Match(p, i, time, entry.ActorId);
                        if (start != null && start != candidate)
                            return;
                        start = candidate;
                    }
                }
            }
            else if (now - corrected is >= 0 and <= Horizon && FindEffect(entry, time) is { } hit)
            {
                // Multiple targets of one action must not move the clock more than once.
                if (effect == null || hit.AtMs > effect.AtMs)
                {
                    effect = hit;
                    effectAction = entry.ActionId;
                    effectAt = time;
                }
            }
        }

        if (start is { } cast)
            Accept(cast, true);
        else if (effect != null)
        {
            referenceMs = effect.AtMs;
            corrected = effectAt;
            origin = effectAt - referenceMs;
            FromAct = true;
            LastSignal = effect.Name;
            Signal = (effectAction, effect.DataId);
        }
    }

    private Hit? FindEffect(ActSignal entry, long time)
    {
        if (hits == null || origin is not long zero || phaseIndex < 0)
            return null;

        Hit? match = null;
        foreach (var hit in hits)
        {
            if (hit.Phase != phases[phaseIndex].Id || hit.DataId != entry.DataId || hit.Branch != null ||
                hit.Uncertain && !hit.SyncEffect ||
                hit.ActionId != entry.ActionId && hit.Variants?.Contains(entry.ActionId) != true ||
                Math.Abs(time - zero - hit.AtMs) > 750)
                continue;
            if (match != null)
                return null;
            match = hit;
        }
        // Never allow an effect to change the source used for targeting or to revive an old phase.
        return match?.AtMs > referenceMs ? match : null;
    }
}
