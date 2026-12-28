using System;
using System.Collections.Generic;

namespace Provenance.Modules.Logbook.Logic;

internal readonly record struct LogBagItem(uint ItemId, bool HighQuality, int Quantity, ulong Crafter = 0);

/// <summary>One whole stack in a character bag. Bag 0 is Inventory1; from <see cref="LogOutputLedger.MainBags"/> on they are the Armoury Chest's parts.</summary>
internal readonly record struct LogSaleSlot(int Bag, int Slot, uint ItemId, bool HighQuality, int Quantity, ulong Crafter = 0);

/// <summary>A stock read can be unavailable, readable with no eligible stack, or ready to sell a selected stack.</summary>
internal readonly record struct LogSaleSelection(bool Readable, LogSaleSlot? Stack)
{
    internal static LogSaleSelection Read(bool ready, Func<LogSaleSlot?> choose) => ready ? new(true, choose()) : default;
    internal bool? MaySell(LogSaleSlot selected) => Readable ? Stack == selected : null;
}

/// <summary>Pairs an owned action's result with the matching bag increase, whichever arrived first.</summary>
internal sealed class LogOutputLedger
{
    public const int MainBags = 4, SlotsPerBag = 35, ArmouryBags = 11, ArmourySlots = 50;
    private const int MainSlots = MainBags * SlotsPerBag;
    public const int Slots = MainSlots + ArmouryBags * ArmourySlots;
    private static readonly TimeSpan ResultWindow = TimeSpan.FromSeconds(2);
    private readonly LogBagItem[] last = new LogBagItem[Slots];
    private readonly Dictionary<int, int> owned = [];
    private readonly Dictionary<(uint Id, bool Hq), Award> pending = [];
    private bool initialised, missedObservation;
    private (uint Item, bool Hq, int Amount, DateTimeOffset At) lastResult;

    private sealed class Award(DateTimeOffset until)
    {
        public DateTimeOffset Until = until;
        public readonly Dictionary<int, SlotGain> Gains = [];
        public LogOutputAction? Action;
        public DateTimeOffset OwnedUntil;
        public int Produced;
        public ulong Crafter;
        public bool Debited, LateReceipt;
    }

    private sealed class SlotGain
    {
        public int Physical, Inventory, OwnedPhysical, OwnedInventory;
        // The two observations can describe the same units even when they straddle wind-down.
        public int SeenWhileOwned => Math.Max(OwnedPhysical, OwnedInventory);
    }

    /// <summary>A slot's place in the observed list, or -1 for one that isn't watched.</summary>
    public static int Index(int bag, int slot) => bag is < 0 or >= MainBags + ArmouryBags || slot < 0 || slot >= (bag < MainBags ? SlotsPerBag : ArmourySlots) ? -1
        : bag < MainBags ? bag * SlotsPerBag + slot : MainSlots + (bag - MainBags) * ArmourySlots + slot;

    /// <summary>The last gear the run crafted landed in the Armoury Chest, as the game does unless the player changed its setting. False until seen.</summary>
    public bool GearGoesToArmoury { get; private set; }

    public bool InventoryReady => initialised && !missedObservation;

    /// <summary>Something of the run's is still known, or its receipt is awaited (true during an area load too).</summary>
    public bool Remembers => owned.Count > 0 || HasPendingOutputs;

    public bool HasOutputs
    {
        get
        {
            if (missedObservation) return false;
            foreach (var (slot, amount) in owned)
                if (amount == last[slot].Quantity) return true;
            return false;
        }
    }

    /// <summary>The stacks that are wholly the run's, in the bags and in the Armoury Chest.</summary>
    public (int Bags, int Armoury) OwnedStacks
    {
        get
        {
            var (bags, armoury) = (0, 0);
            foreach (var (slot, amount) in owned)
                if (amount != last[slot].Quantity) continue;
                else if (slot < MainSlots) bags++;
                else armoury++;
            return (bags, armoury);
        }
    }

    /// <summary>How many of an item in the bags are the run's, in stacks shared with the player's own too.</summary>
    public int InBags(uint item, bool hq)
    {
        if (missedObservation) return 0;
        var units = 0;
        foreach (var (slot, amount) in owned)
            if (slot < MainSlots && last[slot].ItemId == item && last[slot].HighQuality == hq) units += amount;
        return units;
    }

    public bool HasPendingOutputs
    {
        get
        {
            foreach (var award in pending.Values)
                if (!award.Debited && (award.Produced > 0 || award.OwnedUntil != default)) return true;
            return false;
        }
    }

    public void Observe(ReadOnlySpan<LogBagItem> bags, DateTimeOffset now, Func<uint, LogOutputAction?>? workingOn = null)
    {
        if (bags.Length != Slots) throw new ArgumentException("Expected the four main bags and the Armoury Chest.", nameof(bags));
        if (!initialised || missedObservation)
        {
            if (missedObservation)
                foreach (var (slot, _) in owned)
                    if (last[slot] != bags[slot]) owned.Remove(slot);
            bags.CopyTo(last);
            initialised = true;
            missedObservation = false;
            return;
        }
        if (bags.SequenceEqual(last)) { Settle(now); return; }
        var moved = Moved(bags);
        Dictionary<(uint Id, bool Hq), int>? theirs = null;
        // A move, a split or a sort can look like an acquisition at its destination. Discard simultaneous
        // increases of the same kind whenever units left a slot. Debits use the run's units first.
        for (var i = 0; i < Slots; i++)
        {
            var old = last[i];
            var next = bags[i];
            if (old.Quantity <= 0 || old == next) continue;
            var left = old.Quantity - SameQuantity(old, next);
            if (left <= 0) continue;
            var key = (old.ItemId, old.HighQuality);
            pending[key] = new(now + ResultWindow) { Debited = true };
            var remaining = owned.GetValueOrDefault(i) - left;
            if (remaining < 0)
            {
                theirs ??= [];
                theirs[key] = theirs.GetValueOrDefault(key) - Math.Max(remaining, -left);
            }
            // Used up in place, the rest is still the run's. When the same item grew elsewhere in this look, stacks were moved,
            // split or swapped, and what lies here now can be the player's.
            if (remaining > 0 && !Grew(bags, key)) owned[i] = remaining;
            else owned.Remove(i);
        }
        for (var i = 0; i < Slots; i++)
        {
            var next = bags[i];
            if (last[i] == next || next.Quantity <= 0) continue;
            var gain = next.Quantity - SameQuantity(next, last[i]);
            if (gain <= 0) continue;
            RecordGain((next.ItemId, next.HighQuality), i, gain, now, workingOn?.Invoke(next.ItemId), physical: true);
        }
        foreach (var (slot, amount) in moved) owned[slot] = amount;
        if (theirs != null)
            foreach (var (key, taken) in theirs) MakeUp(key, Math.Min(taken, Units(last, key) - Units(bags, key)), bags);
        bags.CopyTo(last);
        Settle(now);
    }

    /// <summary>
    /// The game chooses the stack a craft takes from. What it took from the player's is made up from the run's, or selling the run's stack
    /// would leave the player with less than they had.
    /// </summary>
    private void MakeUp((uint Id, bool Hq) key, int amount, ReadOnlySpan<LogBagItem> bags)
    {
        foreach (var (slot, units) in owned)
        {
            if (amount <= 0) return;
            if (bags[slot].ItemId != key.Id || bags[slot].HighQuality != key.Hq) continue;
            if (units > amount) owned[slot] = units - amount;
            else owned.Remove(slot);
            amount -= units;
        }
    }

    private static int Units(ReadOnlySpan<LogBagItem> bags, (uint Id, bool Hq) key)
    {
        var units = 0;
        foreach (var item in bags)
            if (item.ItemId == key.Id && item.HighQuality == key.Hq) units += item.Quantity;
        return units;
    }

    private bool Grew(ReadOnlySpan<LogBagItem> bags, (uint Id, bool Hq) key)
    {
        for (var i = 0; i < Slots; i++)
            if (bags[i].ItemId == key.Id && bags[i].HighQuality == key.Hq && bags[i].Quantity > SameQuantity(bags[i], last[i])) return true;
        return false;
    }

    /// <summary>
    /// Whole stacks of the run's that only changed their place in this look (sorted, or moved between the bags and the Armoury Chest): as
    /// many exactly alike appeared elsewhere as left their slots, and every one that left was the run's. Anything else is given up:
    /// an equal stack that turns up later can be the player's own.
    /// </summary>
    private List<(int Slot, int Amount)> Moved(ReadOnlySpan<LogBagItem> bags)
    {
        var left = new Dictionary<LogBagItem, int>();
        foreach (var (slot, amount) in owned)
            if (last[slot] != bags[slot] && amount == last[slot].Quantity) left[last[slot]] = left.GetValueOrDefault(last[slot]) + 1;
        var moved = new List<(int, int)>();
        foreach (var (stack, count) in left)
        {
            // Some were used up as well: which of them can't be told.
            if (Units(last, (stack.ItemId, stack.HighQuality)) > Units(bags, (stack.ItemId, stack.HighQuality))) continue;
            var gone = 0;
            var places = new List<int>();
            for (var i = 0; i < Slots; i++)
            {
                if (last[i] == bags[i]) continue;
                if (last[i] == stack) gone++;
                // A slot that shrank to the same amount took nothing in: a craft used some of the player's own there.
                if (bags[i] == stack && stack.Quantity > SameQuantity(stack, last[i])) places.Add(i);
            }
            if (gone == count && places.Count == count)
                foreach (var i in places) moved.Add((i, stack.Quantity));
        }
        return moved;
    }

    private static int SameQuantity(LogBagItem item, LogBagItem other)
        => item.ItemId == other.ItemId && item.HighQuality == other.HighQuality && item.Crafter == other.Crafter ? other.Quantity : 0;

    public void Produced(uint itemId, bool highQuality, int amount, DateTimeOffset now, ulong crafter = 0,
        LogOutputAction action = LogOutputAction.Craft, bool ownsAction = true)
    {
        if (!initialised || missedObservation || itemId == 0 || amount <= 0) return;
        var key = (itemId, highQuality);
        if (!ownsAction && !CanCompleteLate(key, action, crafter, amount, now)) return;
        // The personal and public presentation of a single result can both reach the chat service.
        if (lastResult.Item == itemId && lastResult.Hq == highQuality && lastResult.Amount == amount &&
            now - lastResult.At < TimeSpan.FromMilliseconds(400)) return;
        lastResult = (itemId, highQuality, amount, now);
        var award = Pending(key, now);
        if (award.Debited) return;
        if ((award.Action.HasValue && award.Action != action) || (award.Produced > 0 && award.Crafter != crafter))
        {
            award.Debited = true;
            return;
        }
        award.Action = action;
        award.Crafter = crafter;
        award.Produced += amount;
        award.LateReceipt |= !ownsAction;
    }

    // Dalamud's raw batch includes Armoury/retainer moves as well as additions. A physical bag change
    // alone does not demonstrate that the inventory service observed the source of the operation.
    public void BagIncrease(int slot, uint itemId, bool hq, int amount, DateTimeOffset now, LogOutputAction? workingOn = null)
    {
        if (!InventoryReady || slot is < 0 or >= Slots || itemId == 0 || amount <= 0) return;
        RecordGain((itemId, hq), slot, amount, now, workingOn, physical: false);
    }

    private void RecordGain((uint Id, bool Hq) key, int slot, int amount, DateTimeOffset now, LogOutputAction? action, bool physical)
    {
        // After wind-down the remaining bag updates can corroborate an accepted receipt or contest
        // the attribution. Only a gain observed while the worker owned the action can admit a late receipt.
        if (!action.HasValue && !(pending.TryGetValue(key, out var open) && !open.Debited &&
            (open.Produced > 0 ? now <= open.Until : now <= open.OwnedUntil))) return;
        var award = Pending(key, now);
        if (award.Debited) return;
        if (action.HasValue)
        {
            if (award.Action.HasValue && award.Action != action)
            {
                award.Debited = true;
                return;
            }
            award.Action = action;
            award.OwnedUntil = now + ResultWindow;
        }
        if (!award.Gains.TryGetValue(slot, out var gain)) award.Gains[slot] = gain = new();
        if (physical)
        {
            gain.Physical += amount;
            if (action.HasValue) gain.OwnedPhysical += amount;
        }
        else
        {
            gain.Inventory += amount;
            if (action.HasValue) gain.OwnedInventory += amount;
        }
    }

    private bool CanCompleteLate((uint Id, bool Hq) key, LogOutputAction action, ulong crafter, int amount, DateTimeOffset now)
    {
        if (!pending.TryGetValue(key, out var award) || award.Debited || award.Action != action || now > award.OwnedUntil) return false;
        var seen = 0;
        foreach (var (slot, gain) in award.Gains)
            if (gain.Physical == 0 || last[slot].Crafter == crafter) seen += gain.SeenWhileOwned;
        return seen - award.Produced == amount;
    }

    public void ExternalChange(uint itemId, bool hq, DateTimeOffset now)
    {
        if (!initialised || missedObservation || itemId == 0) return;
        pending[(itemId, hq)] = new(now + ResultWindow) { Debited = true };
        foreach (var (slot, _) in owned)
            if (last[slot].ItemId == itemId && last[slot].HighQuality == hq) owned.Remove(slot);
    }

    /// <param name="left">What the game says stays in the slot. A stack that was all the run's and only shrank (a craft used some) stays
    /// the run's; anything less clear gives it up.</param>
    public void BagDebit(int slot, uint itemId, bool hq, DateTimeOffset now, int left = 0)
    {
        if (!initialised || missedObservation || slot is < 0 or >= Slots || itemId == 0) return;
        pending[(itemId, hq)] = new(now + ResultWindow) { Debited = true };
        if (last[slot].ItemId != itemId || last[slot].HighQuality != hq) return;
        if (left <= 0 || last[slot].Quantity != left || owned.GetValueOrDefault(slot) != left) owned.Remove(slot);
    }

    private Award Pending((uint Id, bool Hq) key, DateTimeOffset now)
    {
        if (!pending.TryGetValue(key, out var award) || now > award.Until)
            pending[key] = award = new(now + ResultWindow);
        else award.Until = now + ResultWindow;
        return award;
    }

    private void Settle(DateTimeOffset now)
    {
        // A bag increase can arrive before the result and another slot can change afterwards. Wait
        // for the quiet interval and require both observations to agree on the exact yield per slot.
        foreach (var (key, award) in pending)
        {
            var expiry = award.Produced == 0 && !award.Debited ? award.OwnedUntil : award.Until;
            if (now <= expiry) continue;
            pending.Remove(key);
            if (award.Debited || award.Produced == 0 || !Matches(key, award)) continue;
            foreach (var (slot, gain) in award.Gains)
            {
                if (last[slot].Crafter != award.Crafter) continue;
                owned[slot] = owned.GetValueOrDefault(slot) + gain.Physical;
                if (award.Crafter != 0) GearGoesToArmoury = slot >= MainSlots; // only crafted gear names its crafter
            }
        }
    }

    private bool Matches((uint Id, bool Hq) key, Award award)
    {
        var received = 0;
        foreach (var (slot, gain) in award.Gains)
        {
            var item = last[slot];
            if (item.ItemId != key.Id || item.HighQuality != key.Hq || gain.Physical != gain.Inventory) return false;
            if (item.Crafter != award.Crafter) continue;
            if (award.LateReceipt && gain.Physical != gain.SeenWhileOwned) return false;
            received += gain.Physical;
        }
        return received == award.Produced;
    }

    /// <param name="reserve">How many of an item to keep, of either quality.</param>
    /// <param name="hqReserve">How many of them must be high quality.</param>
    /// <param name="nqReserve">How many of them must be normal quality (held for another activity in exactly that quality).</param>
    public LogSaleSlot? Next(Func<uint, int> reserve, Func<uint, int>? hqReserve = null, Func<LogSaleSlot, bool>? saleable = null,
        Func<uint, int>? nqReserve = null)
    {
        if (missedObservation) return null;
        for (var i = 0; i < Slots; i++)
        {
            var item = last[i];
            if (item.Quantity <= 0 || owned.GetValueOrDefault(i) != item.Quantity) continue;
            var sale = At(i, item);
            if (saleable != null && !saleable(sale)) continue;
            var need = reserve(item.ItemId);
            var needHq = item.HighQuality ? hqReserve?.Invoke(item.ItemId) ?? 0 : 0;
            var needNq = item.HighQuality ? 0 : nqReserve?.Invoke(item.ItemId) ?? 0;
            // Only what lies in the bags covers a need: crafting, orders and hand-ins don't take from the Armoury Chest.
            for (var j = 0; j < MainSlots && (need > 0 || needHq > 0 || needNq > 0); j++)
            {
                var other = last[j];
                if (j == i || other.ItemId != item.ItemId || saleable?.Invoke(At(j, other)) == false) continue;
                need -= other.Quantity;
                if (other.HighQuality) needHq -= other.Quantity;
                else needNq -= other.Quantity;
            }
            if (need <= 0 && needHq <= 0 && needNq <= 0) return sale;
        }
        return null;
    }

    private static LogSaleSlot At(int i, LogBagItem item)
        => i < MainSlots ? new(i / SlotsPerBag, i % SlotsPerBag, item.ItemId, item.HighQuality, item.Quantity, item.Crafter)
            : new(MainBags + (i - MainSlots) / ArmourySlots, (i - MainSlots) % ArmourySlots, item.ItemId, item.HighQuality, item.Quantity, item.Crafter);

    public void Forget(LogSaleSlot sale)
    {
        var i = Index(sale.Bag, sale.Slot);
        if (i >= 0 && At(i, last[i]) == sale) owned.Remove(i);
    }

    /// <summary>A sale the game never confirmed: the stack is the player's from now on, wherever it was moved and however much of it was used since. Any of its kind go too.</summary>
    public void GiveUp(LogSaleSlot sale)
    {
        foreach (var (slot, _) in owned)
            if (last[slot] == new LogBagItem(sale.ItemId, sale.HighQuality, last[slot].Quantity, sale.Crafter)) owned.Remove(slot);
    }

    public void MissedObservation()
    {
        missedObservation = true;
        pending.Clear();
        lastResult = default;
    }

    public void Clear()
    {
        initialised = GearGoesToArmoury = false;
        Array.Clear(last);
        owned.Clear();
        MissedObservation();
    }
}
