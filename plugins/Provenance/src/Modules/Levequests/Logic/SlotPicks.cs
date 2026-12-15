using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Modules.Levequests.Logic;

/// <summary>
/// A stack in the bags as the hand-in sees it: a key the game side can find it by again, the item, its quality, how
/// many, and whether it must never be handed in (gearset, equipped, melded, locked or otherwise protected).
/// </summary>
internal readonly record struct BagStack(int Key, uint ItemId, bool HighQuality, int Count, bool Protected);

/// <summary>Take <see cref="Count"/> from the stack with this key for slot <see cref="Slot"/>.</summary>
internal readonly record struct SlotPick(int Slot, int StackKey, int Count);

/// <summary>
/// Which stacks fill one set's slots: every slot gets its own items (three identical slots need three distinct items),
/// protected stacks and what other activities reserved are never used, a high-quality slot takes only high quality, and
/// a normal slot uses normal quality before high.
/// </summary>
internal static class SlotPicks
{
    /// <summary>The picks for one set, or null when the bags can't fill every slot.</summary>
    public static List<SlotPick>? ForSet(IReadOnlyList<LeveSlot> slots, IEnumerable<BagStack> bags, IReadOnlyDictionary<(uint Item, bool Hq), int> reserved)
    {
        var left = bags.Where(b => !b.Protected && b.Count > 0).ToDictionary(b => b.Key, b => b.Count);
        var stacks = bags.Where(b => !b.Protected && b.Count > 0).ToList();
        // Reserved items come off the end of the stacks, so the picks below never reach them.
        foreach (var ((item, hq), count) in reserved)
        {
            var take = count;
            foreach (var stack in stacks.Where(s => s.ItemId == item && s.HighQuality == hq).Reverse())
            {
                if (take <= 0) break;
                var off = Math.Min(take, left[stack.Key]);
                left[stack.Key] -= off;
                take -= off;
            }
        }
        var picks = new List<SlotPick>();
        for (var slot = 0; slot < slots.Count; slot++)
        {
            var want = slots[slot].Count;
            foreach (var stack in Candidates(stacks, slots[slot]))
            {
                if (want <= 0) break;
                var take = Math.Min(want, left[stack.Key]);
                if (take <= 0) continue;
                left[stack.Key] -= take;
                want -= take;
                picks.Add(new SlotPick(slot, stack.Key, take));
            }
            if (want > 0) return null;
        }
        return picks;
    }

    private static IEnumerable<BagStack> Candidates(List<BagStack> stacks, LeveSlot slot)
    {
        var same = stacks.Where(s => s.ItemId == slot.ItemId);
        return slot.HighQuality ? same.Where(s => s.HighQuality) : same.Where(s => !s.HighQuality).Concat(same.Where(s => s.HighQuality));
    }
}

/// <summary>What the bags say after a set was handed over.</summary>
public enum SetReceipt { NotYet, HandedIn, Unexpected }

internal static class SetReceipts
{
    /// <summary>
    /// <see cref="SetReceipt.HandedIn"/> when every item of the set went by exactly the set's count; nothing gone yet is
    /// <see cref="SetReceipt.NotYet"/>; anything else (some gone, more gone) is <see cref="SetReceipt.Unexpected"/> and stops.
    /// </summary>
    public static SetReceipt Check(IReadOnlyDictionary<uint, int> before, IReadOnlyDictionary<uint, int> after, IReadOnlyDictionary<uint, int> set)
    {
        var gone = set.Keys.Select(item => before.GetValueOrDefault(item) - after.GetValueOrDefault(item)).ToList();
        if (gone.All(g => g == 0)) return SetReceipt.NotYet;
        return set.Values.Zip(gone).All(p => p.First == p.Second) ? SetReceipt.HandedIn : SetReceipt.Unexpected;
    }
}
