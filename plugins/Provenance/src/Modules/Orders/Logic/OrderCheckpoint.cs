using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Orders;
using Provenance.Core.Logic.Planning;

namespace Provenance.Modules.Orders.Logic;

internal readonly record struct RecoveredStock(uint Item, int Held, int High, int Gain, int HighGain);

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
        IReadOnlyDictionary<uint, int> retainers)
    {
        var gains = new StockGains(All, Hq, all, hq, Retainers, retainers);
        return All.Keys.Select(id => new RecoveredStock(id, all.GetValueOrDefault(id), hq.GetValueOrDefault(id),
            gains.Of(id, false), gains.Of(id, true))).ToArray();
    }
}
