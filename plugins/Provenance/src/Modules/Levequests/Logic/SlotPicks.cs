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
/// a normal slot takes normal quality (and high quality after it only when the player allows it).
/// </summary>
internal static class SlotPicks
{
    /// <summary>The picks for one set, or null when the bags can't fill every slot.</summary>
    /// <param name="hqForNormal">High quality a normal slot may take after normal runs short: every copy with the player's setting on, otherwise only what the run made (<see cref="HqAllowance"/>).</param>
    public static List<SlotPick>? ForSet(IReadOnlyList<LeveSlot> slots, IEnumerable<BagStack> bags, IReadOnlyDictionary<(uint Item, bool Hq), int> reserved,
        HqAllowance? hqForNormal = null)
    {
        hqForNormal ??= HqAllowance.None;
        var hqLeft = new Dictionary<uint, int>();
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
            foreach (var stack in Candidates(stacks, slots[slot], hqForNormal))
            {
                if (want <= 0) break;
                var forNormal = stack.HighQuality && !slots[slot].HighQuality;
                var take = Math.Min(want, left[stack.Key]);
                if (forNormal) take = Math.Min(take, HqLeft(hqLeft, hqForNormal, stack.ItemId));
                if (take <= 0) continue;
                if (forNormal) hqLeft[stack.ItemId] -= take;
                left[stack.Key] -= take;
                want -= take;
                picks.Add(new SlotPick(slot, stack.Key, take));
            }
            if (want > 0) return null;
        }
        return picks;
    }

    /// <summary>
    /// The picks for one set where each slot takes its whole count from one stack (the hand-over window places one stack
    /// per slot), or null when the bags can't fill every slot that way. High-quality slots and larger counts are placed
    /// first, each in the smallest stack that holds it; reserved items come off as in <see cref="ForSet"/>.
    /// </summary>
    public static List<SlotPick>? ForSetWhole(IReadOnlyList<LeveSlot> slots, IEnumerable<BagStack> bags, IReadOnlyDictionary<(uint Item, bool Hq), int> reserved,
        HqAllowance? hqForNormal = null)
    {
        hqForNormal ??= HqAllowance.None;
        var hqLeft = new Dictionary<uint, int>();
        var stacks = bags.Where(b => !b.Protected && b.Count > 0).ToList();
        var left = Left(stacks, reserved);
        var picks = new List<SlotPick>();
        foreach (var slot in Enumerable.Range(0, slots.Count).OrderByDescending(i => slots[i].HighQuality).ThenByDescending(i => slots[i].Count))
        {
            var want = slots[slot].Count;
            var candidates = Candidates(stacks, slots[slot], hqForNormal).Where(s => left[s.Key] >= want
                && (!s.HighQuality || slots[slot].HighQuality || HqLeft(hqLeft, hqForNormal, s.ItemId) >= want)).ToList();
            if (candidates.Count == 0) return null;
            // Normal quality first for a normal slot (Candidates' order), then the smallest stack that holds it.
            var first = candidates[0].HighQuality;
            var stack = candidates.Where(s => s.HighQuality == first).OrderBy(s => left[s.Key]).First();
            left[stack.Key] -= want;
            if (stack.HighQuality && !slots[slot].HighQuality) hqLeft[stack.ItemId] -= want;
            picks.Add(new SlotPick(slot, stack.Key, want));
        }
        return picks.OrderBy(p => p.Slot).ToList();
    }

    private static Dictionary<int, int> Left(List<BagStack> stacks, IReadOnlyDictionary<(uint Item, bool Hq), int> reserved)
    {
        var left = stacks.ToDictionary(b => b.Key, b => b.Count);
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
        return left;
    }

    /// <summary>High quality still allowed into normal slots for this item in this pick.</summary>
    private static int HqLeft(Dictionary<uint, int> left, HqAllowance allowance, uint item)
    {
        if (!left.TryGetValue(item, out var n)) left[item] = n = allowance.For(item);
        return n;
    }

    private static IEnumerable<BagStack> Candidates(List<BagStack> stacks, LeveSlot slot, HqAllowance hqForNormal)
    {
        var same = stacks.Where(s => s.ItemId == slot.ItemId);
        if (slot.HighQuality) return same.Where(s => s.HighQuality);
        var normal = same.Where(s => !s.HighQuality);
        return hqForNormal.For(slot.ItemId) > 0 ? normal.Concat(same.Where(s => s.HighQuality)) : normal;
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
        => Check(before, after, set, atDeadline: true);

    /// <summary>
    /// As <see cref="Check(IReadOnlyDictionary{uint,int},IReadOnlyDictionary{uint,int},IReadOnlyDictionary{uint,int})"/>, while
    /// the bags may still be changing: before <paramref name="atDeadline"/> anything other than exactly the set gone is
    /// <see cref="SetReceipt.NotYet"/> (a set's items can leave a frame apart); at the deadline it is <see cref="SetReceipt.Unexpected"/>.
    /// </summary>
    public static SetReceipt Check(IReadOnlyDictionary<uint, int> before, IReadOnlyDictionary<uint, int> after, IReadOnlyDictionary<uint, int> set, bool atDeadline)
    {
        var result = Settled(before, after, set);
        return result == SetReceipt.Unexpected && !atDeadline ? SetReceipt.NotYet : result;
    }

    private static SetReceipt Settled(IReadOnlyDictionary<uint, int> before, IReadOnlyDictionary<uint, int> after, IReadOnlyDictionary<uint, int> set)
    {
        var gone = set.Keys.Select(item => before.GetValueOrDefault(item) - after.GetValueOrDefault(item)).ToList();
        if (gone.All(g => g == 0)) return SetReceipt.NotYet;
        return set.Values.Zip(gone).All(p => p.First == p.Second) ? SetReceipt.HandedIn : SetReceipt.Unexpected;
    }
}

/// <summary>The stack picked for a hand-over slot, as the staged check needs it.</summary>
internal readonly record struct StagedPick(uint ItemId, int Count, bool Hq, int Bag, int BagSlot);

/// <summary>
/// What a hand-over slot holds: the item, the quantity of the stack it stands for (a linked copy's source), its quality,
/// and for a linked copy the bag slot it links to.
/// </summary>
internal readonly record struct StagedItem(uint ItemId, int Quantity, bool Hq, bool Linked, int Bag, int BagSlot)
{
    /// <summary>
    /// The staged item is the picked stack: same item and quality, enough in it, and either linked to that bag slot or,
    /// unlinked, only when every picker entry of the item was eligible (<paramref name="safeCopies"/>), as the Grand
    /// Company hand-in does: an unlinked copy can't be told apart from a protected one otherwise.
    /// </summary>
    public static bool Matches(StagedItem staged, StagedPick pick, bool safeCopies)
        => staged.ItemId == pick.ItemId && staged.Hq == pick.Hq && staged.Quantity >= pick.Count && pick.Count > 0
           && (staged.Linked ? staged.Bag == pick.Bag && staged.BagSlot == pick.BagSlot : safeCopies);
}
