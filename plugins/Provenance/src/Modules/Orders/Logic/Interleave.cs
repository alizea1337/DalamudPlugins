using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Timing;

namespace Provenance.Modules.Orders.Logic;

public enum GatherMode
{
    /// <summary>Something can be gathered now (or soon enough that GatherBuddy Reborn should get going).</summary>
    Gather,
    /// <summary>Only timed nodes are left, none is up for a while, and there is something to craft.</summary>
    CraftMeanwhile,
    /// <summary>Only timed nodes are left, none is up yet, and nothing can be crafted: wait.</summary>
    Wait,
}

/// <summary>A gathering target as the scheduler sees it.</summary>
/// <param name="Mask">Uptime mask for timed items (see <see cref="Eorzea"/>); 0 for items always up.</param>
/// <param name="Wait">
/// Real time until a fish bites or a reachable node can be gathered again. Zero means available now,
/// <see cref="TimeSpan.MaxValue"/> means no known opening. Null uses the item's uptime mask.
/// </param>
public readonly record struct ScheduledTarget(uint ItemId, Supply Supply, int Left, uint Mask, TimeSpan? Wait = null)
{
    /// <summary>Tied to a window: a timed node, or a fish that only bites at some hours or in some weather.</summary>
    public bool Timed => Wait != null || (Supply == Supply.GatherTimed && Mask != 0);
}

public sealed record GatherDecision(GatherMode Mode, TimeSpan? NextWindow)
{
    // After the last item there's no ready recipe, but the crafter still has to finish the batch.
    // Let it extract materia if the gatherer would only be waiting.
    public bool YieldCrafting(int craftsLeft, bool synthesising, bool fishCalls, bool waitingForRecipe)
    {
        if (fishCalls || waitingForRecipe || Mode == GatherMode.Gather) return true;
        // The last ingredients can leave the bags before the result is counted.
        return Mode == GatherMode.Wait && craftsLeft > (synthesising ? 1 : 0);
    }
}

/// <summary>Decides whether to keep gathering, craft while waiting for timed nodes, or just wait.</summary>
public static class Interleave
{
    public static GatherDecision Decide(IEnumerable<ScheduledTarget> targets, DateTimeOffset now, TimeSpan lead, bool canCraft)
    {
        var open = targets.Where(t => t.Left > 0).ToList();
        if (open.Count == 0) return new GatherDecision(GatherMode.Gather, null);

        // Anything that isn't tied to a window keeps the gatherer busy.
        if (open.Any(t => !t.Timed)) return new GatherDecision(GatherMode.Gather, null);

        var waits = open.Select(t => t.Wait ?? Eorzea.UntilOpen(t.Mask, now))
            .Where(w => w != null && w.Value != TimeSpan.MaxValue).Select(w => w!.Value).ToList();
        if (waits.Count == 0) return new GatherDecision(GatherMode.Gather, null);
        var next = waits.Min();
        if (next <= lead) return new GatherDecision(GatherMode.Gather, next);
        return new GatherDecision(canCraft ? GatherMode.CraftMeanwhile : GatherMode.Wait, next);
    }
}
