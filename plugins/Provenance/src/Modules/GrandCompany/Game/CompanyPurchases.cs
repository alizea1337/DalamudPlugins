using System;
using System.Collections.Generic;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Run;
using Provenance.Modules.GrandCompany.Logic;

namespace Provenance.Modules.GrandCompany.Game;

/// <summary>Only equipment bought for this visit. A purchase can land in the Armoury Chest.
/// Move it after the shop closes so the ordinary bag, reservation and delivery checks still apply.</summary>
internal sealed unsafe class CompanyPurchases(CoreContext core)
{
    private CompanyGearOrder? pending;
    private readonly Queue<CompanyGearMove> received = new();
    private int storagePages;
    private (InventoryType Bag, int Slot) destination;

    public bool AwaitingDebit(uint item) => pending is { AwaitingDebit: true } && pending.Order.Item == item;
    public uint NextItem => received.TryPeek(out var move) ? move.Item : 0;
    public static string? HeldUpBy(string piece) => CompanyGearMove.HeldUpBy(window => Interact.IsOpen(window), piece);
    public bool Verifying => received.TryPeek(out var move) && move.SentRequest;

    public void Interrupt()
    {
        pending = null;
        foreach (var move in received) move.Interrupt();
    }

    public void Clear()
    {
        pending = null;
        received.Clear();
        storagePages = 0;
        destination = default;
    }

    /// <summary>While the vendor is closing, a piece lost from sight is no longer moved, even if it reappears. The others still are.</summary>
    public void Observe(bool receiptExpired = false)
    {
        if (pending != null && (receiptExpired || !ObserveOrder(pending, out _))) pending = null;
        foreach (var move in received)
        {
            if (move.SentRequest) continue;
            if (!Pristine(Source(move.Source), move.Item) || core.Reservations.Current.HeldAnyQuality(move.Item) > 0
                || Total(move.Item) != 1) move.Interrupt();
        }
    }

    /// <summary>What stands against getting one more of a requested piece.</summary>
    /// <param name="high">The run is about to craft it in high quality. A shop sells normal quality only.</param>
    public static ArmouryCopies InChest(uint item, bool high = false)
    {
        var held = GameState.ArmouryCount(item);
        var manager = BagReader.Manager;
        var sets = RaptureGearsetModule.Instance();
        if (manager == null || Stock.ArmourySlots(item) is not { } chest || sets == null || sets->CharacterContentId == 0
            || sets->CharacterContentId != Services.PlayerState.ContentId) return new(held, null);
        bool LikeNew(InventoryItem* slot) => slot->IsHighQuality() == high && !slot->IsCollectable() && !Gearsets.Protected(slot);
        var copies = new ArmouryCopies(held, 0, Gearsets.Hold(sets, item, high));
        var part = manager->GetInventoryContainer(chest.Part);
        for (var i = 0; i < part->Size; i++)
            if (BagReader.ArmourySlot(part, chest.Part, i) is var slot && slot != null && slot->ItemId == item)
                copies = copies.See(Gearsets.CanHandIn(slot, sets), LikeNew(slot));
        for (var bag = InventoryType.Inventory1; bag <= InventoryType.Inventory4; bag++)
        {
            var page = manager->GetInventoryContainer(bag);
            if (!BagReader.Ready(page, bag)) continue;
            for (var i = 0; i < page->Size; i++)
                if (BagReader.Slot(page, bag, i) is var slot && slot != null && slot->ItemId == item)
                    copies = copies.SeeInBags(Gearsets.CanHandIn(slot, sets), LikeNew(slot));
        }
        return copies;
    }

    /// <summary>A duplicate can appear between planning and opening the shop. Check again directly before the order.</summary>
    /// <param name="boughtBefore">The shop confirmed this piece earlier on the expedition.</param>
    public GearPurchase Before(uint item, int count, uint price, bool requested, bool boughtBefore)
    {
        pending = null;
        if (!requested || !CompanyOfficer.IsEquipment(item)) return GearPurchase.Buy;
        var section = Stock.ArmourySlots(item);
        var copies = InChest(item);
        var check = copies.Check(copies.Kept != null && section != null && Stock.CurrencyReady() && Stock.BagsReady(verifyCollectables: true), boughtBefore);
        if (check != GearPurchase.Buy || section is not { } chest) return check;
        // A normal purchase can still go directly into the bags. Only moving it out of the
        // chest needs a complete, stable view of the same storage throughout the purchase.
        // An unreadable saddlebag is no count at all (-1): 0 would say that it was never opened.
        if (received.Count == 0) storagePages = Stock.PagesForRun(null, null) ?? -1;
        if (count == 1 && price > 0 && chest.Empty != 0 && GameState.StackSize(item) == 1
            && core.Reservations.Current.HeldAnyQuality(item) == 0 && Total(item) == 0)
            pending = new(new VendorPurchase(item, 1, price, 0, 0, 0, GameState.BagCount(1)), (int)chest.Part, chest.Empty, Environment.TickCount64);
        return GearPurchase.Buy;
    }

    /// <summary>Called only by this shopper after it has seen a receipt. A gain alone cannot authorise a move.</summary>
    public bool Received(uint item, int count)
    {
        var order = pending;
        pending = null;
        if (order == null || item != order.Order.Item || count != order.Order.Count
            || !ObserveOrder(order, out var bought) || bought is not { } source) return false;
        received.Enqueue(new CompanyGearMove(item, source));
        return true;
    }

    private bool ObserveOrder(CompanyGearOrder order, out ArmourySlot? bought)
    {
        bought = null;
        var item = order.Order.Item;
        if (!Stock.CurrencyReady() || Stock.ArmourySlots(item) is not { } chest || (int)chest.Part != order.Page
            || core.Reservations.Current.HeldAnyQuality(item) > 0) return false;
        var source = order.NewSlot((int)chest.Part, chest.Empty);
        if (source is { } at ? !Pristine(Source(at), item) : chest.Empty != order.EmptySlots) return false;
        var owned = Total(item);
        var gil = GameState.BagCount(1);
        if (!order.Observe(Environment.TickCount64, owned, gil, source)) return false;
        if (order.Received(item, order.Order.Count, owned, gil, source)) bought = source;
        return true;
    }

    /// <summary>All known copies of either quality, including equipped and stored pieces.</summary>
    private int? Total(uint item)
    {
        var manager = BagReader.Manager;
        if (manager == null || !Stock.BagsReady(verifyCollectables: true)) return null;
        var equipped = manager->GetInventoryContainer(InventoryType.EquippedItems);
        if (!BagReader.Ready(equipped, InventoryType.EquippedItems)) return null;
        return Stock.StoredCopies(core.Config, item, storagePages)
            + manager->GetInventoryItemCount(item, false, true, true) + manager->GetInventoryItemCount(item, true, true, true);
    }

    private static InventoryItem* Source(ArmourySlot source)
    {
        var manager = BagReader.Manager;
        if (manager == null) return null;
        var part = (InventoryType)source.Page;
        return BagReader.ArmourySlot(manager->GetInventoryContainer(part), part, source.Slot);
    }

    private static bool Pristine(InventoryItem* slot, uint item)
        => slot != null && !slot->IsSymbolic && slot->ItemId == item && slot->Quantity == 1
            && slot->Flags == InventoryItem.ItemFlags.None && slot->CrafterContentId == 0 && slot->Condition == 30000
            && slot->SpiritbondOrCollectability == 0 && Gearsets.CanHandIn(slot, RaptureGearsetModule.Instance());

    private static (InventoryType Bag, int Slot)? EmptySlot(InventoryManager* manager)
    {
        for (var bag = InventoryType.Inventory1; bag <= InventoryType.Inventory4; bag++)
        {
            var page = manager->GetInventoryContainer(bag);
            if (!BagReader.Ready(page, bag)) return null;
            for (var slot = 0; slot < page->Size; slot++)
            {
                var item = BagReader.Slot(page, bag, slot);
                if (item == null) return null;
                if (item->ItemId == 0) return item->Container == bag && item->Slot == slot ? (bag, slot) : null;
            }
        }
        return null;
    }

    public GearMoveStep Tick()
    {
        if (!received.TryPeek(out var move)) return GearMoveStep.Done;
        var step = Move(move);
        if (step is not (GearMoveStep.Done or GearMoveStep.Leave)) return step;
        if (step == GearMoveStep.Leave) DebugLog.Write("grandcompany", $"item {move.Item}: not moved, left where it is");
        received.Dequeue();
        return received.Count == 0 ? GearMoveStep.Done : GearMoveStep.Wait;
    }

    private GearMoveStep Move(CompanyGearMove move)
    {
        var now = Environment.TickCount64;
        var manager = BagReader.Manager;
        if (manager == null || core.Reservations.Current.HeldAnyQuality(move.Item) > 0) return move.AfterFailure;
        var source = Source(move.Source);
        if (move.SentRequest)
        {
            var target = BagReader.Slot(manager->GetInventoryContainer(destination.Bag), destination.Bag, destination.Slot);
            var result = move.Check(now, source != null && source->ItemId == 0 && source->Quantity == 0, Pristine(target, move.Item), Total(move.Item));
            if (result == GearMoveStep.Done)
                DebugLog.Write("grandcompany", $"item {move.Item}: confirmed transfer into {destination.Bag}/{destination.Slot}");
            return result;
        }

        var idle = !GameState.Occupied && GameState.ItemUseBlocker() == ItemBusy.None && !Core.Game.Quests.QuestSteps.InCombat
            && !CounterVisit.AnyOpen(CounterVisit.Vendor) && !Interact.IsOpen("SelectYesno") && HeldUpBy("") == null;
        var step = move.Next(now, idle, Pristine(source, move.Item) && Total(move.Item) == 1, Stock.FreeSlots() > core.Config.Security.MinFreeSlots);
        if (step != GearMoveStep.Send) return step;
        if (EmptySlot(manager) is not { } free || Scene.Busy) return move.AfterFailure;
        destination = free;
        move.Sent(now);
        manager->MoveItemSlot((InventoryType)move.Source.Page, (ushort)move.Source.Slot, free.Bag, (ushort)free.Slot, true);
        DebugLog.Write("grandcompany", $"item {move.Item}: requested transfer from {move.Source.Page}/{move.Source.Slot} to {free.Bag}/{free.Slot}");
        return GearMoveStep.Send;
    }
}
