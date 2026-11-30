using System.Collections.Generic;
using Dalamud.Memory;
using Dalamud.Game.Text.Evaluator;
using ECommons;
using ECommons.Automation;
using ECommons.Automation.UIInput;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel;
using Provenance.Core.Game;
using Provenance.Modules.Diadem.Logic;

namespace Provenance.Modules.Diadem.Game;

/// <summary>Potkin's single-item request and the four chest controls in Lizbeth's HWDLottery layout.</summary>
internal static unsafe class KupoWindow
{
    internal const uint Potkin = 1031690, Lizbeth = 1031692;
    internal const string LotteryText = "custom/006/CtsHwdLot_00637";
    private static readonly InventoryType[] Bags = [InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4];

    internal static bool Supply => Interact.Ready("HWDSupply") != null;
    internal static bool Request => Interact.Ready("Request") != null;
    internal static bool Picker => Interact.Ready("ContextIconMenu") != null;
    internal static bool Card => Interact.Ready("HWDLottery") != null;

    internal static List<KupoItem>? Copies(uint wanted)
    {
        var inv = InventoryManager.Instance();
        if (inv == null) return null;
        var copies = new List<KupoItem>();
        foreach (var bag in Bags)
        {
            var c = inv->GetInventoryContainer(bag);
            if (c == null || !c->IsLoaded) return null;
            for (var i = 0; i < c->Size; i++)
            {
                var slot = c->GetInventorySlot(i);
                if (slot == null || slot->GetBaseItemId() != wanted || !slot->IsCollectable()) continue;
                if (slot->GetQuantity() != 1) return null;
                copies.Add(new((uint)bag, i, slot->GetCollectability()));
            }
        }
        return copies;
    }

    internal static int? Vouchers()
    {
        var window = Interact.Ready("HWDSupply");
        if (window == null || window->AtkValues == null || window->AtkValuesCount < 4) return null;
        var value = window->AtkValues[3];
        if (value.Type is not (AtkValueType.String or AtkValueType.ManagedString or AtkValueType.ConstString) || value.String.Value == null) return null;
        return KupoFortune.Vouchers(MemoryHelper.ReadSeStringNullTerminated((nint)value.String.Value).TextValue);
    }

    internal static int? Stamps()
    {
        var window = Interact.Ready("HWDSupply");
        if (window == null) return null;
        var count = 0;
        // Five copies of ULD component 1019. Root timeline 48 has an idle label (101), a stamp
        // animation (102, jumps to 103) and its settled, inked state (103). Wait out the animation.
        for (uint id = 44; id <= 48; id++)
        {
            var stamp = window->GetComponentByNodeId(id);
            if (stamp == null || stamp->OwnerNode == null) return null;
            if (!stamp->OwnerNode->IsVisible()) continue;
            var root = stamp->GetNodeById(1);
            if (root == null || root->Timeline == null) return null;
            if (root->Timeline->ActiveLabelId == 103) count++;
            else if (root->Timeline->ActiveLabelId != 101) return null;
        }
        return count;
    }

    internal static bool SelectSupply(RestorationSupply row, ref bool changedTab)
    {
        var window = Interact.Ready("HWDSupply");
        if (window == null || Scene.Busy || Request || Picker || DiademWindows.AnyDialogue || window->AtkValues == null) return false;
        int? actionRow = null;
        // The list exposes a collectable Item ID and the matching row index eighteen values later.
        for (var i = 0; i + 18 < window->AtkValuesCount; i++)
        {
            var value = window->AtkValues[i];
            if (value.Type != AtkValueType.UInt || value.UInt != 500000 + row.ItemId) continue;
            var index = window->AtkValues[i + 18];
            if (index.Type != AtkValueType.UInt || index.UInt >= 23 || actionRow.HasValue) return false;
            actionRow = (int)index.UInt;
        }
        if (actionRow is { } offered)
        {
            Callback.Fire(window, true, 1, offered);
            return true;
        }

        // HWDSupply.uld class radio buttons 3–10, carpenter through culinarian.
        if (!changedTab && row.JobId is >= 8 and <= 15)
        {
            changedTab = DiademWindows.Click(window, 3 + row.JobId - 8);
        }
        return false;
    }

    internal static bool ExactRequest(uint itemId, int rating)
    {
        var ui = UIState.Instance();
        if (!Request || ui == null || ui->NpcTrade.Requests.Count != 1) return false;
        var slot = ui->NpcTrade.Requests.Items[0];
        return (slot.ItemId == itemId || slot.ItemId == itemId + 500000) && slot.RequiredQuantity == 1 &&
            !slot.WantHQ && (slot.WantCollectible || slot.ItemId == itemId + 500000) && slot.MinCollectibility <= rating;
    }

    internal static bool OpenPicker(RestorationSupply row, KupoItem made)
    {
        var trade = AgentNpcTrade.Instance();
        if (Scene.Busy || trade == null || !trade->IsAgentActive() || trade->SelectedTurnInSlot >= 0 ||
            Picker || !ExactRequest(row.ItemId, made.Rating) || ItemRequest.CanHandOver) return false;
        trade->SelectTurnInSlot(0);
        return true;
    }

    internal static bool Pick(RestorationSupply row, KupoItem made)
    {
        var menu = Interact.Ready("ContextIconMenu");
        var trade = AgentNpcTrade.Instance();
        if (Scene.Busy || menu == null || trade == null || !trade->IsAgentActive() || trade->SelectedTurnInSlot != 0 ||
            !ExactRequest(row.ItemId, made.Rating) || trade->SelectedTurnInSlotItemOptions is < 1 or > 140) return false;
        for (var i = 0; i < trade->SelectedTurnInSlotItemOptions; i++)
        {
            var item = trade->SelectedTurnInSlotItemOptionValues[i].Value;
            if (item == null || (uint)item->GetInventoryType() != made.Container || item->GetSlot() != made.Slot ||
                item->GetBaseItemId() != row.ItemId || !item->IsCollectable() || item->GetCollectability() != made.Rating) continue;
            // The context picker registers its first action icon at value 11.
            if (menu->AtkValues == null || menu->AtkValuesCount <= 11 || menu->AtkValues[11].Type != AtkValueType.UInt) return false;
            Callback.Fire(menu, true, 0, i, menu->AtkValues[11].UInt, 0u);
            return true;
        }
        return false;
    }

    internal static (int Stage, int Selected)? CardState()
    {
        var card = (AddonHWDLottery*)Interact.Ready("HWDLottery");
        return card == null ? null : (card->Stage, card->SelectedIndex);
    }

    internal static bool Scratch(int choice)
    {
        var card = (AddonHWDLottery*)Interact.Ready("HWDLottery");
        if (choice is < 0 or > 3 || card == null || card->Stage >= 2 || DiademWindows.AnyDialogue) return false;
        // HWDLottery.uld: component 17 is left of components 18–20. Each chest contains button 2.
        var chest = card->GetComponentByNodeId((uint)(17 + choice));
        var node = chest == null ? null : chest->GetNodeById(2);
        var button = node == null ? null : node->GetAsAtkComponentButton();
        if (!Interact.ButtonReady(button)) return false;
        // Dispatch the registered click to its actual listener: a nested component can handle its child's click.
        var evt = button->OwnerNode->AtkResNode.AtkEventManager.Event;
        for (var i = 0; evt != null && i < 32; i++, evt = evt->NextEvent)
        {
            if (evt->State.EventType != AtkEventType.ButtonClick || evt->Listener == null ||
                (evt->Listener != &chest->AtkEventListener && evt->Listener != (AtkEventListener*)card)) continue;
            evt->Listener->ReceiveEvent(AtkEventType.ButtonClick, (int)evt->Param, evt);
            return true;
        }
        return false;
    }

    internal static bool CloseResult(int choice)
    {
        var card = (AddonHWDLottery*)Interact.Ready("HWDLottery");
        if (card == null || card->Stage != 3 || card->SelectedIndex != choice || !Interact.ButtonReady(card->CloseButton)) return false;
        card->CloseButton->ClickAddonButton((AtkUnitBase*)card);
        return true;
    }

    internal static bool TalkMatches(uint row)
    {
        var talk = Interact.Ready("Talk");
        if (talk == null || talk->AtkValues == null) return false;
        var expected = DiademWindows.Script(LotteryText, row);
        if (expected.Length == 0) return false;
        foreach (ref var v in talk->AtkValuesSpan)
            if (v.Type is AtkValueType.String or AtkValueType.ConstString or AtkValueType.ManagedString && v.String.Value != null &&
                MemoryHelper.ReadSeStringNullTerminated((nint)v.String.Value).TextValue == expected) return true;
        return false;
    }

    internal static int? OfferedCards()
    {
        var prompt = Questions.Prompt();
        if (prompt == null || Services.Data.GetExcelSheet<RawRow>(name: LotteryText).GetRowOrDefault(18) is not { } row) return null;
        var template = row.ReadStringColumn(1);
        for (var n = 1u; n <= KupoFortune.CardLimit; n++)
        {
            SeStringParameter[] parameters = [new(n)];
            if (GenericHelpers.GetText(Services.SeStrings.Evaluate(template, parameters)) == prompt) return (int)n;
        }
        return null;
    }
}
