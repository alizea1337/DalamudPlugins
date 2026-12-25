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

/// <summary>Reads the ordinary gil shop and clicks the game's Sell entry for one verified stack in the main bags or the Armoury Chest.</summary>
internal static unsafe class LogbookShop
{
    private static readonly Lazy<string> SellLabel = new(() =>
        Services.Data.GetExcelSheet<Addon>().GetRowOrDefault(93)?.Text.ExtractText() ?? "");
    private static readonly Lazy<IReadOnlyList<QuestionShape>> SaleQuestions = new(() => Questions.Addon(3407, 399, 4477));
    // The game warns separately about attached materia and full spiritbond. These questions may only be declined.
    private static readonly Lazy<IReadOnlyList<QuestionShape>> KeepQuestions = new(() => Questions.Addon(397, 398));

    public static bool BagDialog => Interact.IsOpen("InputNumeric") || Interact.IsOpen("ContextMenu");
    public static bool AnyDialog => Interact.IsOpen("SelectYesno") || BagDialog;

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
        if (addon == null || handler == null || !LogSaleShop.TakesStacks((int)handler->CurrentMode, handler->IsTradingWithRetainer)) return null;
        return (handler->Info.EventId.Id, addon->Id);
    }

    /// <summary>The shop whose window is up, whatever state it is in; 0 for none.</summary>
    public static uint Shown => Interact.IsOpen("Shop") && Handler() is var handler && handler != null ? handler->Info.EventId.Id : 0;

    /// <summary>For the debug log: why <see cref="Open"/> doesn't give the shop a visit opened.</summary>
    public static string Describe()
    {
        var window = $"window {Interact.VisibleWindow("Shop")} {(Interact.Ready("Shop") != null ? "ready" : "not ready")}";
        var handler = Handler();
        return handler == null ? window + ", no shop"
            : $"{window}, shop {handler->Info.EventId.Id}, mode {handler->CurrentMode}, retainer {handler->IsTradingWithRetainer}, buyback {handler->BuybackTabActive}, "
              + $"selling {handler->StartingSell}/{handler->WaitingForSellConfirm}/{handler->WaitingForTransactionToFinish}, updating {handler->UpdatingBuybackItems}";
    }

    public static bool Idle
    {
        get
        {
            var handler = Handler();
            return handler != null && IsIdle(handler);
        }
    }

    private static bool IsIdle(ShopEventHandler* handler) => !handler->StartingBuy && !handler->StartingSell
        && !handler->WaitingForSellConfirm && !handler->WaitingForTransactionToFinish && !handler->UpdatingBuybackItems;

    public static bool Settled(uint shop, uint window)
    {
        if (shop == 0 || window == 0 || AnyDialog || Scene.Busy) return false;
        if (Interact.IsOpen("Shop")) return Open() == (shop, window) && Idle;
        var handler = Handler();
        return handler == null || handler->CurrentMode == 0 && IsIdle(handler);
    }

    private static InventoryType Container(LogSaleSlot sale) => LogbookOutputs.Containers[sale.Bag];

    internal static InventoryItem* PhysicalSlot(LogSaleSlot sale)
    {
        if (LogOutputLedger.Index(sale.Bag, sale.Slot) < 0 || sale.Quantity <= 0 || sale.ItemId == 0) return null;
        var inv = InventoryManager.Instance();
        var container = inv == null ? null : inv->GetInventoryContainer(Container(sale));
        return container == null || !container->IsLoaded || sale.Slot >= container->Size ? null : container->GetInventorySlot(sale.Slot);
    }

    private static bool SameStack(InventoryItem* slot, LogSaleSlot sale)
        => slot != null && !slot->IsSymbolic && slot->ItemId == sale.ItemId && slot->CrafterContentId == sale.Crafter
            && slot->IsHighQuality() == sale.HighQuality && slot->Quantity == sale.Quantity;

    private static bool Protected(InventoryItem* slot) => slot == null || slot->IsCollectable()
        || slot->SpiritbondOrCollectability != 0 || slot->Materia.ContainsAnyExcept((ushort)0);

    public static bool Matches(LogSaleSlot sale) => SameStack(PhysicalSlot(sale), sale);

    // Sorting the bags can move a stack. Count this item's quality and crafter across every bag a sale can come from.
    public static int? Count(LogSaleSlot sale)
    {
        var inv = InventoryManager.Instance();
        if (inv == null) return null;
        var count = 0;
        foreach (var bag in LogbookOutputs.Containers)
        {
            var container = inv->GetInventoryContainer(bag);
            if (container == null || !container->IsLoaded || container->Items == null
                || bag <= InventoryType.Inventory4 && container->Size != LogOutputLedger.SlotsPerBag) return null;
            foreach (ref var item in new Span<InventoryItem>(container->Items, (int)container->Size))
                if (!item.IsSymbolic && item.ItemId == sale.ItemId && item.IsHighQuality() == sale.HighQuality && item.CrafterContentId == sale.Crafter)
                    count += item.Quantity;
        }
        return count;
    }

    public static bool SlotCleared(LogSaleSlot sale)
    {
        var slot = PhysicalSlot(sale);
        return slot != null && (slot->ItemId != sale.ItemId || slot->IsHighQuality() != sale.HighQuality || slot->CrafterContentId != sale.Crafter);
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
        var slot = PhysicalSlot(sale);
        if (Scene.Busy || AnyDialog || !SameStack(slot, sale) || Protected(slot) || AgentInventoryContext.MemberFunctionPointers.OpenForItemSlot == null) return false;
        var inventory = AgentInventory.Instance();
        var context = AgentInventoryContext.Instance();
        if (context == null || inventory == null) return false;
        owner = InventoryWindow;
        if (owner == 0) return false;
        context->OpenForItemSlot(Container(sale), sale.Slot, 0, owner);
        return true;
    }

    public static bool OwnsContext(LogSaleSlot sale, uint owner)
    {
        var context = AgentInventoryContext.Instance();
        var menu = Interact.Ready("ContextMenu");
        return menu != null && context != null && owner != 0 && context->GetAddonId() == menu->Id && context->OwnerAddonId == owner
            && context->TargetInventoryId == Container(sale) && context->TargetInventorySlotId == sale.Slot
            && SameStack(context->TargetInventorySlot, sale) && Matches(sale);
    }

    /// <summary>Null while the verified menu fills. Mark the sale as pending immediately before the click.</summary>
    public static bool? ClickSell(LogSaleSlot sale, uint owner, System.Action beforeClick)
    {
        var slot = PhysicalSlot(sale);
        if (Scene.Busy || !OwnsContext(sale, owner) || !SameStack(slot, sale) || Protected(slot)) return false;
        var menu = Interact.Ready("ContextMenu");
        if (menu == null || menu->AtkValues == null || menu->AtkValuesCount == 0 || menu->AtkValues[0].Type != AtkValueType.UInt) return null;
        var rows = menu->AtkValues[0].UInt;
        if (!LogSaleMenu.HasRows(rows, menu->AtkValuesCount)) return null;
        var context = new AddonMaster.ContextMenu((nint)menu);
        if (context.ListComponent == null || context.EntriesCount != rows
            || !LogSaleMenu.HasRows(rows, menu->AtkValuesCount, context.ListItems.Count)) return null;
        if (SellLabel.Value.Length == 0) return false;
        var incomplete = false;
        foreach (var entry in context.Entries)
        {
            if (!entry.IsNativeEntry) continue;
            if (string.IsNullOrWhiteSpace(entry.Text)) { incomplete = true; continue; }
            if (!MenuText.Same(entry.Text, SellLabel.Value)) continue;
            if (!entry.Enabled) return null;
            beforeClick();
            return entry.Select();
        }
        return incomplete ? null : false;
    }

    /// <summary>Recognises only an owned question about selling this physical stack, including its whole quantity.</summary>
    public static LogSalePrompt? CurrentPrompt(LogSaleSlot sale, uint shop, uint bags)
    {
        var handler = Handler();
        if (Interact.IsOpen("SelectYesno"))
        {
            var window = Interact.Ready("SelectYesno");
            if (!OwnsTransaction(handler, sale, window, shop, bags) || !handler->WaitingForSellConfirm
                || handler->TransactionItemCount != sale.Quantity || Questions.Prompt() is not { } text
                || !QuestionShape.AnyFits(text, SaleQuestions.Value) && !QuestionShape.AnyFits(text, KeepQuestions.Value)) return null;
            return new(window->Id, text, MustKeep(handler, sale, text));
        }
        var numeric = (AddonInputNumeric*)Interact.Ready("InputNumeric");
        if (!OwnsTransaction(handler, sale, (AtkUnitBase*)numeric, shop, bags)
            || numeric->AtkValues == null || numeric->AtkValuesCount < 5 || numeric->NumericInput == null
            || numeric->TypedAtkValues->MaxValue.Type != AtkValueType.UInt || numeric->TypedAtkValues->MaxValue.UInt != sale.Quantity) return null;
        return new(numeric->Id, null, MustKeep(handler, sale, null));
    }

    private static bool MustKeep(ShopEventHandler* handler, LogSaleSlot sale, string? question) =>
        Protected(PhysicalSlot(sale)) || LogSaleReceipt.MustKeep(handler->SellIsCollectible, handler->SellIsWithMateria,
            handler->SellIsFullySpiritbound, question, KeepQuestions.Value);

    public static bool Reply(LogSaleSlot sale, uint shop, uint bags, LogSalePrompt observed, bool accept)
    {
        if (CurrentPrompt(sale, shop, bags) != observed || accept && observed.MustKeep) return false;
        if (observed.Question is { } text)
        {
            var window = (AddonSelectYesno*)Interact.Ready("SelectYesno");
            if (window == null || !Interact.ButtonReady(accept ? window->YesButton : window->NoButton)) return false;
            var questions = !accept && QuestionShape.AnyFits(text, KeepQuestions.Value) ? KeepQuestions.Value : SaleQuestions.Value;
            return Questions.Answer(questions, accept) == QuestionAnswer.Answered;
        }
        var numeric = (AddonInputNumeric*)Interact.Ready("InputNumeric");
        if (numeric == null) return false;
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
            && handler->SellInventoryType == Container(sale) && handler->SellInventorySlot == sale.Slot;
}
