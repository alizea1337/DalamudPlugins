using System.Collections.Generic;

namespace Provenance.Modules.Deliveries.Logic;

/// <summary>A temporarily unread or changed title gets one fresh plan. Other failed visits give the next client a turn.</summary>
internal sealed class DeliveryTitleRounds
{
    private readonly HashSet<uint> retried = new();
    private readonly HashSet<uint> unavailable = new();
    private bool changed;

    public IReadOnlySet<uint> Unavailable => unavailable;
    public void BeginRound() => changed = false;

    public void Failed(uint client, bool refresh = false)
    {
        if (unavailable.Contains(client)) return;
        if (!refresh || !retried.Add(client)) unavailable.Add(client);
        changed = true;
    }

    public bool CanReplan(int round, int delivered, int remaining, int weeklyLimit)
        => remaining > 0 && (delivered > 0 || changed) && round < weeklyLimit + retried.Count + unavailable.Count;
}
