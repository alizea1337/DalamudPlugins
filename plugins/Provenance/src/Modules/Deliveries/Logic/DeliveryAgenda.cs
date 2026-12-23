using System.Collections.Generic;
using System.Linq;

namespace Provenance.Modules.Deliveries.Logic;

/// <summary>The kinds of work in a delivery round, in the order the run does them.</summary>
public enum DeliveryWork { Buy, Craft, Gather, HandIn }

/// <summary>One thing a delivery round has to do.</summary>
/// <param name="Who">The vendor to buy from, or the client to hand it to ("" for crafting and gathering).</param>
public readonly record struct DeliveryTask(DeliveryWork Work, uint ItemId, int Count, string Who = "");

/// <summary>What a delivery round still has to do, for the Run page and the compact card.</summary>
public static class DeliveryAgenda
{
    /// <summary>
    /// The tasks from <paramref name="now"/> on, in the run's order: the kinds of work before it are over. A task with
    /// nothing left is left out, and the same item from the same vendor (or for the same client) is one task.
    /// </summary>
    public static IReadOnlyList<DeliveryTask> Ahead(DeliveryWork now, IEnumerable<DeliveryTask> round)
        => round.Where(t => t.Work >= now && t.Count > 0)
            .GroupBy(t => (t.Work, t.ItemId, t.Who)).Select(g => g.First() with { Count = g.Sum(t => t.Count) })
            .OrderBy(t => t.Work).ToList();
}
