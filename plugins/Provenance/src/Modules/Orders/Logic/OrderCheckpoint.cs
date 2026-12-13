using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Orders;
using Provenance.Core.Logic.Planning;

namespace Provenance.Modules.Orders.Logic;

internal readonly record struct RecoveredStock(uint Item, long Requested, int Held, int High, int Gain, int HighGain,
    int Counted, int CountedHigh);

internal sealed record RecoveryPreview(OrderCheckpoint Saved, RecoveredStock[] Items, uint Job, int Budget, PlanningSettings Settings)
{
    // Planner caps each gain at the amount visible under the selected stock sources.
    internal bool CanResume => Settings.StockInventory && Items.All(i => i.Gain <= i.Counted && i.HighGain <= i.CountedHigh);

    internal bool Accepts(RecoveryPreview? current, Order order) =>
        CanResume && current != null && ReferenceEquals(Saved, current.Saved) && Saved.Matches(order)
        && Budget == current.Budget && Job == current.Job && Settings == current.Settings && Items.SequenceEqual(current.Items);
}

/// <summary>One order, and only its target counts. Material needs are replanned against fresh inventory.</summary>
public sealed record OrderCheckpoint(Order Original, Dictionary<uint, int> All, Dictionary<uint, int> Hq,
    Dictionary<uint, int> Retainers, bool Saddlebag, uint Job, DateTime StartedUtc)
{
    internal static OrderCheckpoint Capture(Order order, IReadOnlyDictionary<uint, int> all, IReadOnlyDictionary<uint, int> hq,
        IReadOnlyDictionary<uint, int> retainers, bool saddlebag, uint job, DateTime startedUtc)
    {
        var original = new Order { Name = order.Name, Lines = Favourites.CopyLines(order.Lines) };
        var targets = original.Lines.Select(l => l.ItemId).Distinct().ToArray();
        Dictionary<uint, int> Counts(IReadOnlyDictionary<uint, int> values) =>
            targets.ToDictionary(id => id, id => values.GetValueOrDefault(id));
        return new(original, Counts(all), Counts(hq), Counts(retainers), saddlebag, job, startedUtc);
    }

    // Use the active order, including its per-character timed gathering progress. Never replace edits.
    internal bool Matches(Order order) => Original.Name == order.Name && Favourites.SameLines(Original.Lines, order.Lines);

    internal RecoveredStock[] Compare(IReadOnlyDictionary<uint, int> all, IReadOnlyDictionary<uint, int> hq,
        IReadOnlyDictionary<uint, int> retainers, IReadOnlyDictionary<uint, int> counted, IReadOnlyDictionary<uint, int> countedHigh)
    {
        var gains = new StockGains(All, Hq, all, hq, Retainers, retainers);
        return Original.Lines.GroupBy(l => l.ItemId).Select(group => new RecoveredStock(group.Key,
            group.Sum(l => (long)l.Quantity), all.GetValueOrDefault(group.Key), hq.GetValueOrDefault(group.Key),
            gains.Of(group.Key, false), gains.Of(group.Key, true),
            counted.GetValueOrDefault(group.Key), countedHigh.GetValueOrDefault(group.Key))).ToArray();
    }
}
