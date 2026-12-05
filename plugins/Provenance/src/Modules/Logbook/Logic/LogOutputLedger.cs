using System;
using System.Collections.Generic;

namespace Provenance.Modules.Logbook.Logic;

internal readonly record struct LogBagItem(uint ItemId, bool HighQuality, int Quantity, ulong Crafter = 0);

/// <summary>One whole stack in a character bag. Bag 0 is Inventory1.</summary>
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
    public const int SlotsPerBag = 35, Slots = 4 * SlotsPerBag;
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

    public bool InventoryReady => initialised && !missedObservation;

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
        if (bags.Length != Slots) throw new ArgumentException("Expected all four main bags.", nameof(bags));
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
            if (remaining > 0) owned[i] = remaining;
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
        bags.CopyTo(last);
        Settle(now);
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

    public void BagDebit(int slot, uint itemId, bool hq, DateTimeOffset now)
    {
        if (!initialised || missedObservation || slot is < 0 or >= Slots || itemId == 0) return;
        pending[(itemId, hq)] = new(now + ResultWindow) { Debited = true };
        if (last[slot].ItemId == itemId && last[slot].HighQuality == hq) owned.Remove(slot);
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
                if (last[slot].Crafter == award.Crafter) owned[slot] = owned.GetValueOrDefault(slot) + gain.Physical;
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

    public LogSaleSlot? Next(Func<uint, int> reserve, Func<uint, int>? hqReserve = null, Func<LogSaleSlot, bool>? saleable = null)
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
            for (var j = 0; j < Slots && (need > 0 || needHq > 0); j++)
            {
                var other = last[j];
                if (j == i || other.ItemId != item.ItemId || saleable?.Invoke(At(j, other)) == false) continue;
                need -= other.Quantity;
                if (other.HighQuality) needHq -= other.Quantity;
            }
            if (need <= 0 && needHq <= 0) return sale;
        }
        return null;
    }

    private static LogSaleSlot At(int i, LogBagItem item)
        => new(i / SlotsPerBag, i % SlotsPerBag, item.ItemId, item.HighQuality, item.Quantity, item.Crafter);

    public void Forget(LogSaleSlot sale)
    {
        var i = sale.Bag * SlotsPerBag + sale.Slot;
        if (sale.Bag is >= 0 and < 4 && sale.Slot is >= 0 and < SlotsPerBag && At(i, last[i]) == sale) owned.Remove(i);
    }

    public void MissedObservation()
    {
        missedObservation = true;
        pending.Clear();
        lastResult = default;
    }

    public void Clear()
    {
        initialised = false;
        Array.Clear(last);
        owned.Clear();
        MissedObservation();
    }
}
