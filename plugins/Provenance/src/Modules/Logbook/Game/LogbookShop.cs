using System;
using System.Collections.Generic;
using ECommons.Automation.UIInput;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using Provenance.Core.Game;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Text;
using Provenance.Modules.Logbook.Logic;

namespace Provenance.Modules.Logbook.Game;

/// <summary>Reads the ordinary gil shop and clicks the game's Sell entry for one verified stack in the main bags.</summary>
internal static unsafe class LogbookShop
{
    private static readonly Lazy<string> SellLabel = new(() =>
        Services.Data.GetExcelSheet<Addon>().GetRowOrDefault(93)?.Text.ExtractText() ?? "");
    // The ordinary sale question, and the game's extra confirmations on special items.
    private static readonly Lazy<IReadOnlyList<QuestionShape>> SaleQuestions = new(() => Questions.Addon(3407, 397, 398, 399, 4477));

    public static bool AnyDialog => Interact.IsOpen("SelectYesno") || Interact.IsOpen("InputNumeric") || Interact.IsOpen("ContextMenu");

    public static uint UnitPrice(uint itemId) => Services.Data.GetExcelSheet<Item>().GetRowOrDefault(itemId)?.PriceLow ?? 0;

    public static uint? QuotedUnitPrice(LogSaleSlot sale)
    {
        var handler = Handler();
        return IsSale(handler, sale) && handler->SellPrice > 0 ? (uint)handler->SellPrice : null;
    }

    public static int? Gil
    {
        get
        {
            var inventory = InventoryManager.Instance();
            return inventory == null || InventoryManager.MemberFunctionPointers.GetGil == null ? null : (int)inventory->GetGil();
        }
    }

    private static ShopEventHandler* Handler()
    {
        if (ShopEventHandler.AgentProxy.Addresses.Instance.Value == 0) return null;
        var proxy = ShopEventHandler.AgentProxy.Instance();
        return proxy == null ? null : proxy->Handler;
    }

    public static (uint Shop, uint Window)? Open()
    {
        var addon = Interact.Ready("Shop");
        var handler = Handler();
        if (addon == null || handler == null || handler->IsTradingWithRetainer || handler->CurrentMode != 1) return null;
        return (handler->Info.EventId.Id, addon->Id);
    }

    public static bool Idle
    {
        get
        {
            var handler = Handler();
            return handler != null && !handler->StartingBuy && !handler->StartingSell && !handler->WaitingForSellConfirm
                && !handler->WaitingForTransactionToFinish && !handler->UpdatingBuybackItems;
        }
    }

    private static InventoryItem* PhysicalSlot(LogSaleSlot sale)
    {
        if (sale.Bag is < 0 or > 3 || sale.Slot < 0 || sale.Quantity <= 0 || sale.ItemId == 0) return null;
        var inv = InventoryManager.Instance();
        var container = inv == null ? null : inv->GetInventoryContainer((InventoryType)sale.Bag);
        return container == null || !container->IsLoaded || sale.Slot >= container->Size ? null : container->GetInventorySlot(sale.Slot);
    }

    private static bool SameStack(InventoryItem* slot, LogSaleSlot sale)
        => slot != null && !slot->IsSymbolic && !slot->IsCollectable() && slot->ItemId == sale.ItemId
            && slot->IsHighQuality() == sale.HighQuality && slot->Quantity == sale.Quantity;

    public static bool Matches(LogSaleSlot sale) => SameStack(PhysicalSlot(sale), sale);

    // Count only this quality in loaded main bags. Sorting the bag can change the selected slot without selling anything.
    public static int? Count(LogSaleSlot sale)
    {
        var inv = InventoryManager.Instance();
        if (inv == null) return null;
        var count = 0;
        for (var bag = InventoryType.Inventory1; bag <= InventoryType.Inventory4; bag++)
        {
            var container = inv->GetInventoryContainer(bag);
            if (container == null || !container->IsLoaded || container->Items == null || container->Size != LogOutputLedger.SlotsPerBag) return null;
            foreach (ref var item in new Span<InventoryItem>(container->Items, (int)container->Size))
                if (!item.IsSymbolic && !item.IsCollectable() && item.ItemId == sale.ItemId && item.IsHighQuality() == sale.HighQuality)
                    count += item.Quantity;
        }
        return count;
    }

    public static bool SlotCleared(LogSaleSlot sale)
    {
        var slot = PhysicalSlot(sale);
        return slot != null && (slot->ItemId != sale.ItemId || slot->IsHighQuality() != sale.HighQuality);
    }

    public static uint InventoryWindow
    {
        get
        {
            var inventory = AgentInventory.Instance();
            if (inventory == null || !inventory->IsAgentActive()) return 0;
            var id = inventory->GetAddonId();
            var manager = RaptureAtkUnitManager.Instance();
            var window = manager == null || id is 0 or > ushort.MaxValue ? null : manager->GetAddonById((ushort)id);
            return window != null && window->IsVisible ? id : 0;
        }
    }

    public static void ShowBags()
    {
        var inventory = AgentInventory.Instance();
        if (inventory != null && !Scene.Busy) inventory->Show();
    }

    public static void CloseBags(uint window)
    {
        var inventory = AgentInventory.Instance();
        if (window != 0 && inventory != null && InventoryWindow == window && !Scene.Busy) inventory->Hide();
    }

    public static bool OpenContext(LogSaleSlot sale, out uint owner)
    {
        owner = 0;
        if (Scene.Busy || AnyDialog || !Matches(sale) || AgentInventoryContext.MemberFunctionPointers.OpenForItemSlot == null) return false;
        var inventory = AgentInventory.Instance();
        var context = AgentInventoryContext.Instance();
        if (context == null || inventory == null) return false;
        owner = InventoryWindow;
        if (owner == 0) return false;
        context->OpenForItemSlot((InventoryType)sale.Bag, sale.Slot, 0, owner);
        return true;
    }

    public static bool OwnsContext(LogSaleSlot sale, uint owner)
    {
        var context = AgentInventoryContext.Instance();
        var menu = Interact.Ready("ContextMenu");
        return menu != null && context != null && owner != 0 && context->GetAddonId() == menu->Id && context->OwnerAddonId == owner
            && context->TargetInventoryId == (InventoryType)sale.Bag && context->TargetInventorySlotId == sale.Slot
            && SameStack(context->TargetInventorySlot, sale) && Matches(sale);
    }

    public static bool ClickSell(LogSaleSlot sale, uint owner)
    {
        if (Scene.Busy || !OwnsContext(sale, owner)) return false;
        var menu = Interact.Ready("ContextMenu");
        if (menu == null || menu->AtkValues == null || menu->AtkValuesCount < 9 || menu->AtkValues[0].Type != AtkValueType.UInt
            || menu->AtkValues[0].UInt is 0 or > 32 || menu->AtkValuesCount < 8 + menu->AtkValues[0].UInt || SellLabel.Value.Length == 0) return false;
        var context = new AddonMaster.ContextMenu((nint)menu);
        if (context.ListComponent == null || context.ListItems.Count != context.EntriesCount) return false;
        foreach (var entry in context.Entries)
            if (entry.IsNativeEntry && entry.Enabled && MenuText.Same(entry.Text, SellLabel.Value)) return entry.Select();
        return false;
    }

    /// <summary>A question must belong to this shop's pending sale of the exact selected stack.</summary>
    public static bool Answer(LogSaleSlot sale, uint shop, uint bags, bool yes)
    {
        var handler = Handler();
        var question = (AddonSelectYesno*)Interact.Ready("SelectYesno");
        if (!OwnsTransaction(handler, sale, (AtkUnitBase*)question, shop, bags) ||
            !handler->WaitingForSellConfirm || handler->TransactionItemCount != sale.Quantity
            || !Interact.ButtonReady(yes ? question->YesButton : question->NoButton)) return false;
        return Questions.Answer(SaleQuestions.Value, yes) == QuestionAnswer.Answered;
    }

    public static bool Quantity(LogSaleSlot sale, uint shop, uint bags, bool accept)
    {
        var numeric = (AddonInputNumeric*)Interact.Ready("InputNumeric");
        if (!OwnsTransaction(Handler(), sale, (AtkUnitBase*)numeric, shop, bags)
            || numeric->AtkValues == null || numeric->AtkValuesCount < 5 || numeric->NumericInput == null
            || numeric->TypedAtkValues->MaxValue.Type != AtkValueType.UInt || numeric->TypedAtkValues->MaxValue.UInt != sale.Quantity) return false;
        var button = accept ? numeric->OkButton : numeric->CancelButton;
        if (!Interact.ButtonReady(button)) return false;
        if (accept)
        {
            numeric->NumericInput->SetValue(sale.Quantity);
            if (numeric->NumericInput->Value != sale.Quantity) return false;
        }
        button->ClickAddonButton((AtkUnitBase*)numeric);
        return true;
    }

    private static bool OwnsTransaction(ShopEventHandler* handler, LogSaleSlot sale, AtkUnitBase* dialog, uint shop, uint bags)
    {
        if (Scene.Busy || dialog == null || !IsSale(handler, sale) || !Matches(sale)) return false;
        var agent = AgentShop.Instance();
        return dialog->ParentId == shop || dialog->BlockedParentId == shop || dialog->HostId == shop ||
            bags != 0 && (dialog->ParentId == bags || dialog->BlockedParentId == bags || dialog->HostId == bags) ||
            agent != null && agent->DialogAddonId == dialog->Id;
    }

    private static bool IsSale(ShopEventHandler* handler, LogSaleSlot sale)
        => handler != null && handler->TransactionType == 2 && handler->TransactionItemId == sale.ItemId
            && handler->SellInventoryType == (InventoryType)sale.Bag && handler->SellInventorySlot == sale.Slot;
}
