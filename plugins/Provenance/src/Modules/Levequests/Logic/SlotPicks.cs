using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Inventory;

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

    /// <summary>A reservation can change while the picker is open. Several slots can use the same item and quality.</summary>
    public static bool LeavesReserved(IEnumerable<StagedPick> picks, IReadOnlyList<BagStack> bags,
        IReadOnlyDictionary<(uint Item, bool Hq), int> reserved)
        => picks.GroupBy(p => (p.ItemId, p.Hq)).All(group => ItemReservations.CanSpend(
            bags.Where(b => !b.Protected && b.ItemId == group.Key.ItemId && b.HighQuality == group.Key.Hq).Sum(b => b.Count),
            reserved.GetValueOrDefault(group.Key), group.Sum(p => p.Count)));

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

    /// <summary>A copy can become ambiguous between the picker closing and the hand-over button enabling.</summary>
    public static bool Matches(StagedItem staged, StagedPick pick, bool safeCopies, IReadOnlyList<BagStack> bags)
        => Matches(staged, pick, safeCopies) && (staged.Linked ||
            !bags.Any(b => b.ItemId == pick.ItemId && b.HighQuality == pick.Hq && b.Protected));

    /// <summary>The staged item links to the picked stack's bag slot (then it is that stack, whoever placed it).</summary>
    public static bool LinksTo(StagedItem staged, StagedPick pick) => staged.Linked && staged.Bag == pick.Bag && staged.BagSlot == pick.BagSlot;
}

/// <summary>
/// One entry of a hand-over slot's item picker as the game lists it: the item, its quality, whether it is a symbolic
/// (linked) entry, whether it sits in the four main bags, whether it is protected, and its bag and slot.
/// </summary>
internal readonly record struct PickerEntry(uint ItemId, bool Hq, bool Symbolic, bool MainBag, bool Protected, int Bag, int Slot);

/// <summary>What the picker held besides the picked stack, for the debug log when a staged item can't be verified.</summary>
internal readonly record struct PickerTally(int Entries, int Unreadable, int SameItem, int OtherQuality, int OutsideBags, int Protected, int Symbolic)
{
    public override string ToString()
        => $"{Entries} entries, {Unreadable} unreadable, {SameItem} of the item, {OtherQuality} other quality, {OutsideBags} outside the bags, {Protected} protected, {Symbolic} symbolic";
}

/// <summary>The picker entry that is the picked stack (-1: none), and whether an unlinked staged copy can only stand for an eligible stack.</summary>
internal readonly record struct PickerChoice(int At, bool SafeCopies, PickerTally Tally);

internal static class PickerScan
{
    /// <summary>
    /// Finds the entry that is exactly the picked stack (same bag slot, item and quality, not symbolic). An unlinked copy
    /// staged for it is safe when every entry that could be that copy (same item and quality) is an unprotected stack in
    /// the main bags; an entry that can't be read could be anything, so it makes the copy unsafe too. Entries of the
    /// other quality can't be mistaken for the copy (the staged check compares quality), so they never count against it:
    /// a craft of the run's next to the player's own high-quality copy in the armoury chest stays verifiable.
    /// </summary>
    public static PickerChoice Find(IReadOnlyList<PickerEntry?> entries, StagedPick pick)
    {
        int at = -1, unreadable = 0, same = 0, other = 0, outside = 0, locked = 0, symbolic = 0;
        for (var i = 0; i < entries.Count; i++)
        {
            if (entries[i] is not { } e) { unreadable++; continue; }
            if (e.ItemId != pick.ItemId) continue;
            same++;
            if (e.Hq != pick.Hq) { other++; continue; }
            if (e.Symbolic) symbolic++;
            else if (!e.MainBag) outside++;
            else if (e.Protected) locked++;
            else if (e.Bag == pick.Bag && e.Slot == pick.BagSlot) at = i;
        }
        var safe = unreadable == 0 && symbolic == 0 && outside == 0 && locked == 0;
        return new PickerChoice(unreadable == 0 ? at : -1, safe, new PickerTally(entries.Count, unreadable, same, other, outside, locked, symbolic));
    }
}

/// <summary>A hand-over slot as the fill step sees it: something staged, this run picked it in this window, it links to the chosen stack.</summary>
internal readonly record struct FillSlot(bool Staged, bool PickedByRun, bool LinkedToPick);

internal static class HandOverFill
{
    /// <summary>
    /// The next slot the run fills from its chosen stack (-1: every slot holds it). A slot counts as filled only when the
    /// run picked it in this window or it links to the chosen stack: a slot the game (or the player) filled with another
    /// stack or an unlinked copy is opened and picked again, so the staged check never meets an item the run didn't choose.
    /// </summary>
    public static int NextSlot(IReadOnlyList<FillSlot> slots)
    {
        for (var i = 0; i < slots.Count; i++)
            if (!slots[i].Staged || !slots[i].PickedByRun && !slots[i].LinkedToPick) return i;
        return -1;
    }
}
