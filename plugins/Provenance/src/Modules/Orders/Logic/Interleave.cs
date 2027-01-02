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
    /// <summary>A ready part of this order can free bag space before the inventory stop.</summary>
    CraftForSpace,
    /// <summary>Only timed nodes are left, none is up yet, and nothing can be crafted: wait.</summary>
    Wait,
}

/// <summary>A gathering target as the scheduler sees it.</summary>
/// <param name="Mask">Uptime mask for timed items (see <see cref="Eorzea"/>); 0 for items always up.</param>
/// <param name="Wait">
/// Real time until a fish bites or a reachable node can be gathered again. Zero means available now,
/// <see cref="TimeSpan.MaxValue"/> means no known opening. Null uses the item's uptime mask.
/// </param>
/// <param name="Fits">A timed target can still be gathered without using the reserved slots.</param>
/// <param name="Resting">All its nodes were given up on for a while: nothing to gather for it right now.</param>
public readonly record struct ScheduledTarget(uint ItemId, Supply Supply, int Left, uint Mask, TimeSpan? Wait = null, bool Fits = false,
    bool Resting = false)
{
    /// <summary>Tied to a window: a timed node, or a fish that only bites at some hours or in some weather.</summary>
    public bool Timed => Wait != null || (Supply == Supply.GatherTimed && Mask != 0);
}

public sealed record GatherDecision(GatherMode Mode, TimeSpan? NextWindow)
{
    public bool YieldCrafting(int craftsLeft, bool synthesising, bool fishCalls, bool waitingForRecipe, bool craftWhileWaiting)
    {
        if (Mode == GatherMode.CraftForSpace) return waitingForRecipe;
        if (fishCalls || waitingForRecipe || Mode == GatherMode.Gather) return true;
        // Bags can look empty before the result arrives. Let the crafter settle the result and
        // extract before it reports a material wait, even if other recipes remain in the queue.
        if (craftWhileWaiting || Mode == GatherMode.CraftMeanwhile) return false;
        // The player turned crafting off. Still finish the very last craft and its extraction.
        return craftsLeft > (synthesising ? 1 : 0);
    }
}

/// <summary>Decides whether to keep gathering, craft while waiting for timed nodes, or just wait.</summary>
public static class Interleave
{
    /// <summary>
    /// The gathering stage may end: throw the extras away, then go and craft. Only while the run is running: a paused run
    /// stays where it is, also when the player buys or picks the rest meanwhile, and goes on once it is resumed.
    /// </summary>
    internal static bool MayFinishGathering(bool targetsMet, bool running) => targetsMet && running;

    /// <summary>
    /// Everything still needed has been out of reach for this long: whether the run stops now. An open node is gathered to the end
    /// and a rod comes in first, or whoever the run hands the character back to finds it still at the node (0.58.0 report: the
    /// logbook refused its next entry and stood there). Bounded, for a node that never closes.
    /// </summary>
    internal static bool MayGiveUp(TimeSpan nothingReachableFor, bool atNodeOrFishing)
        => nothingReachableFor >= (atNodeOrFishing ? TimeSpan.FromMinutes(3) : TimeSpan.FromSeconds(10));

    /// <summary>
    /// The clean-up under way may throw the next extra away. A pause holds it with its list as it is: worked out again after the
    /// pause, the same surplus would be taken off a second time, and items that aren't the run's would go.
    /// </summary>
    internal static bool MayCleanUp(bool cleaning, bool running) => cleaning && running;

    public static GatherDecision Decide(IEnumerable<ScheduledTarget> targets, DateTimeOffset now, TimeSpan lead, bool canCraft,
        bool makeRoom = false)
    {
        var open = targets.Where(t => t.Left > 0).ToList();
        if (open.Count == 0) return new GatherDecision(GatherMode.Gather, null);
        if (makeRoom)
        {
            // A later line may already be open. Its zero wait also cancels an early trip in progress.
            TimeSpan? earliest = null;
            foreach (var t in open)
                if (t.Fits && t.Timed && (t.Wait ?? Eorzea.UntilOpen(t.Mask, now)) is { } wait && wait <= lead
                    && (earliest == null || wait < earliest)) earliest = wait;
            return new GatherDecision(earliest == null ? GatherMode.CraftForSpace : GatherMode.Gather, earliest);
        }

        // Given up on for a while: the time until the next window is free for crafting and for the way there.
        if (open.Any(t => t.Timed)) open.RemoveAll(t => t.Resting);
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
