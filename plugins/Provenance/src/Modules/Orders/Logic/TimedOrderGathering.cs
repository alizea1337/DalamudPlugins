using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Orders;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Run;

namespace Provenance.Modules.Orders.Logic;

/// <summary>
/// Progress belongs to this character's saved order. Only gains at its gathering slots earn credit. The same slots give the
/// tally of what this gathering stage brought in of every item, timed or not: only that may be thrown away as extras.
/// </summary>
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
    /// <summary>Per item, what came into the bags at the gatherer's own slots.</summary>
    private readonly Dictionary<uint, int> brought = new();
    private readonly (OrderLine Line, int Quantity)[] batch;
    private uint observedItemId;
    private int before;
    public ulong Character { get; }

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
            if (now > before)
            {
                brought[observedItemId] = brought.GetValueOrDefault(observedItemId) + now - before;
                if (tracked.TryGetValue(observedItemId, out var entry)) changed = Credit(entry, now - before, before);
            }
            before = now;
        }
        if (nextItem is { } item && item != observedItemId)
        {
            observedItemId = item;
            if (item != 0) before = inBags(item);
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

    /// <summary>What this stage itself brought in over the amount it was after; <paramref name="caught"/> is the fisher's share.</summary>
    public int ExtraGathered(GatherTarget target, int caught = 0)
        => tracked.TryGetValue(target.ItemId, out var entry) ? entry.Extra
            : Math.Max(0, brought.GetValueOrDefault(target.ItemId) + caught - target.Remaining);

    /// <summary>
    /// How many of a target the clean-up leaves in the bags: all but this stage's own surplus. Items that came in any other way
    /// meanwhile (bought, from a retainer, picked by hand) stay, and without a tally everything does.
    /// </summary>
    public int Keep(GatherTarget target, GatherStock stock, int inBags, int caught = 0)
        => Math.Max(stock.KeepNormal(target), inBags - ExtraGathered(target, caught));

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
