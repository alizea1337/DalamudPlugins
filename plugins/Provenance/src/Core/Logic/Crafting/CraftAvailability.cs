using System.Collections.Generic;
using Provenance.Core.Logic.Catalog;

namespace Provenance.Core.Logic.Crafting;

/// <summary>Remembers gearsets an order could not use in this gathering window or its final crafting pass.</summary>
internal sealed class CraftAvailability
{
    private enum Phase { InOrder, BetweenWindows, FinalOrder }

    private readonly Dictionary<Job, string> blocked = new();
    private Phase phase;

    public bool BetweenWindows => phase == Phase.BetweenWindows;
    public bool ReadyRecipesOnly => BetweenWindows || blocked.Count > 0;
    public string? BlockedReason => blocked.Count == 0 ? null : string.Join(" ", blocked.Values);
    public bool CanTry(Job job) => !blocked.ContainsKey(job);

    public void Begin(bool betweenWindows)
    {
        phase = betweenWindows ? Phase.BetweenWindows : Phase.InOrder;
        blocked.Clear();
    }

    public bool Defer(Job job, string reason)
    {
        if (phase == Phase.InOrder) return false;
        blocked[job] = reason;
        return true;
    }

    public void RetryDeferred() => blocked.Clear();

    public void FinalPass()
    {
        if (phase == Phase.FinalOrder) return;
        phase = Phase.FinalOrder;
        blocked.Clear();
    }
}
