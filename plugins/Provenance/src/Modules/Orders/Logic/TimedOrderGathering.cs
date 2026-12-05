using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Orders;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Run;

namespace Provenance.Modules.Orders.Logic;

/// <summary>Progress belongs to this character's saved order. Only gains at its gathering slots earn credit.</summary>
internal sealed class TimedOrderGathering
{
    private sealed class Entry(GatherTarget target, OrderLine[] lines, ulong character)
    {
        public readonly OrderLine[] Lines = lines;
        public readonly int Goal = target.Remaining;
        public readonly int ForMaterials = Math.Max(0, target.Remaining - lines.Sum(l => l.Quantity));
        public int Earned = (int)Math.Clamp(lines.Sum(l => (long)(l.TimedGathered?.GetValueOrDefault(character) ?? 0)), 0, target.Remaining);
        public int Extra;
    }

    private readonly Dictionary<uint, Entry> tracked = new();
    private readonly (OrderLine Line, int Quantity)[] batch;
    private uint observedItemId;
    private int before;
    public ulong Character { get; }
    public bool HasTargets => tracked.Count != 0;

    public TimedOrderGathering(Order order, ulong character, IEnumerable<GatherTarget> targets)
    {
        Character = character;
        batch = order.Lines.Select(l => (l, l.Quantity)).ToArray();
        foreach (var target in targets.Where(t => t.Supply == Supply.GatherTimed))
        {
            var lines = order.Lines.Where(l => l.ItemId == target.ItemId && l.Quantity > 0).ToArray();
            if (lines.Length > 0) tracked[target.ItemId] = new(target, lines, character);
        }
    }

    /// <summary>Sample before choosing the next swing. Null keeps the current slot, zero closes it.</summary>
    public bool ObserveSlot(uint? nextItem, Func<uint, int> inBags)
    {
        var changed = false;
        if (observedItemId != 0)
        {
            var now = inBags(observedItemId);
            if (now > before) changed = Credit(tracked[observedItemId], now - before, before);
            before = now;
        }
        if (nextItem is { } item && item != observedItemId)
        {
            observedItemId = tracked.ContainsKey(item) ? item : 0;
            if (observedItemId != 0) before = inBags(observedItemId);
        }
        return changed;
    }

    public void ForgetSlot() => observedItemId = 0;

    private bool Credit(Entry entry, int gained, int bagsBefore)
    {
        var outstanding = entry.Goal - entry.Earned;
        entry.Extra += Math.Max(0, gained - Math.Max(outstanding, entry.ForMaterials - bagsBefore));
        var credit = Math.Min(gained, outstanding);
        if (credit == 0) return false;
        entry.Earned += credit;
        foreach (var line in entry.Lines)
        {
            var progress = line.TimedGathered ??= new();
            var old = progress.GetValueOrDefault(Character);
            // Divide credit between duplicate order lines; additional recipe materials belong to the last line.
            var add = line == entry.Lines[^1] ? credit : Math.Min(credit, Math.Max(0, line.Quantity - old));
            if (add > 0)
            {
                progress[Character] = old + add;
                credit -= add;
                if (credit == 0) break;
            }
        }
        return true;
    }

    public int Left(GatherTarget target, Func<uint, int> available)
        => tracked.TryGetValue(target.ItemId, out var entry)
            ? Math.Max(entry.Goal - entry.Earned, entry.ForMaterials == 0 ? 0 : entry.ForMaterials - available(target.ItemId))
            : GatherTargets.Left(target, available);

    /// <summary>Limits cleanup to surplus this run actually gathered at its nodes.</summary>
    public int? ExtraGathered(GatherTarget target)
        => tracked.TryGetValue(target.ItemId, out var entry) ? entry.Extra : null;

    public bool Complete()
    {
        var changed = false;
        foreach (var (line, quantity) in batch)
        {
            if (line.Quantity > quantity || line.TimedGathered is not { } progress || !progress.Remove(Character)) continue;
            if (progress.Count == 0) line.TimedGathered = null;
            changed = true;
        }
        return changed;
    }
}
