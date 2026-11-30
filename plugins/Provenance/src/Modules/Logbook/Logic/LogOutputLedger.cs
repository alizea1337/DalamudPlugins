using System;
using System.Collections.Generic;

namespace Provenance.Modules.Logbook.Logic;

internal readonly record struct LogBagItem(uint ItemId, bool HighQuality, int Quantity, ulong Crafter = 0);

/// <summary>One whole stack in a character bag. Bag 0 is Inventory1.</summary>
internal readonly record struct LogSaleSlot(int Bag, int Slot, uint ItemId, bool HighQuality, int Quantity, ulong Crafter = 0);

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
        public readonly Dictionary<int, int> Gains = [];
        public readonly Dictionary<int, int> InventoryGains = [];
        public int Produced;
        public ulong Crafter;
        public bool Debited;
    }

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
                if (!award.Debited && award.Produced > 0) return true;
            return false;
        }
    }

    public void Observe(ReadOnlySpan<LogBagItem> bags, DateTimeOffset now, Func<uint, bool>? workingOn = null)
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
            var key = (next.ItemId, next.HighQuality);
            if (gain <= 0) continue;
            // A receipt can precede its bag update, even if the worker has since finished the action.
            if (workingOn != null && !workingOn(next.ItemId) && !Expecting(key, now)) continue;
            var evidence = Pending(key, now);
            if (evidence.Debited) continue;
            evidence.Gains[i] = evidence.Gains.GetValueOrDefault(i) + gain;
        }
        bags.CopyTo(last);
        Settle(now);
    }

    private static int SameQuantity(LogBagItem item, LogBagItem other)
        => item.ItemId == other.ItemId && item.HighQuality == other.HighQuality && item.Crafter == other.Crafter ? other.Quantity : 0;

    public void Produced(uint itemId, bool highQuality, int amount, DateTimeOffset now, ulong crafter = 0)
    {
        if (!initialised || missedObservation || itemId == 0 || amount <= 0) return;
        // The personal and public presentation of a single result can both reach the chat service.
        if (lastResult.Item == itemId && lastResult.Hq == highQuality && lastResult.Amount == amount &&
            now - lastResult.At < TimeSpan.FromMilliseconds(400)) return;
        lastResult = (itemId, highQuality, amount, now);
        var key = (itemId, highQuality);
        var award = Pending(key, now);
        if (award.Debited) return;
        if (award.Produced > 0 && award.Crafter != crafter) { award.Debited = true; return; }
        award.Crafter = crafter;
        award.Produced += amount;
    }

    // Dalamud's raw batch includes Armoury/retainer moves as well as additions. A physical bag change
    // alone does not demonstrate that the inventory service observed the source of the operation.
    public void BagIncrease(int slot, uint itemId, bool hq, int amount, DateTimeOffset now, bool workingOn = true)
    {
        if (!initialised || missedObservation || slot is < 0 or >= Slots || itemId == 0 || amount <= 0) return;
        var key = (itemId, hq);
        if (!workingOn && !Expecting(key, now)) return;
        var award = Pending(key, now);
        if (!award.Debited) award.InventoryGains[slot] = award.InventoryGains.GetValueOrDefault(slot) + amount;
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

    private bool Expecting((uint Id, bool Hq) key, DateTimeOffset now)
        => pending.TryGetValue(key, out var receipt) && receipt.Produced > 0 && !receipt.Debited && now <= receipt.Until;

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
            if (now <= award.Until) continue;
            pending.Remove(key);
            if (award.Debited || award.Produced == 0 || !Matches(key, award)) continue;
            foreach (var (slot, gain) in award.Gains)
                if (last[slot].Crafter == award.Crafter) owned[slot] = owned.GetValueOrDefault(slot) + gain;
        }
    }

    private bool Matches((uint Id, bool Hq) key, Award award)
    {
        var received = 0;
        if (award.Gains.Count != award.InventoryGains.Count) return false;
        foreach (var (slot, gain) in award.Gains)
        {
            var item = last[slot];
            if (item.ItemId != key.Id || item.HighQuality != key.Hq || gain != award.InventoryGains.GetValueOrDefault(slot)) return false;
            if (item.Crafter == award.Crafter) received += gain;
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
