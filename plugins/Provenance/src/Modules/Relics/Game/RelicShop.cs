using System;
using System.Collections.Generic;
using ECommons.Automation.UIInput;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Relics.Logic;

namespace Provenance.Modules.Relics.Game;

/// <summary>Read the current window and its owner again at each press. Never keep a native pointer between frames.</summary>
internal static unsafe class RelicShop
{
    internal const string Window = "ShopExchangeItem", Dialog = "ShopExchangeItemDialog";

    internal static BaseRow Prototype(RelicPurchase price, ushort parent, bool submit = false)
    {
        var window = Interact.Ready("Shop");
        if (window == null || window->Id == 0) return BaseRow.Wait;
        if (parent != window->Id || !price.Gil) return BaseRow.Changed;
        var rows = new AddonMaster.Shop((nint)window).ShopItems;
        if (rows.Length == 0) return BaseRow.Wait;
        var index = Array.FindIndex(rows, item => item.ItemId == price.Item);
        if (index < 0 || index != price.Row || rows[index].CostAmount != price.Cost
            || Array.FindLastIndex(rows, item => item.ItemId == price.Item) != index) return BaseRow.Changed;
        if (submit)
        {
            if (Scene.Busy) return BaseRow.Wait;
            rows[index].Select(1);
        }
        return BaseRow.Ready;
    }

    internal static ExchangeRow? Find(RelicSwap swap, GameCatalog catalog, ushort parent)
    {
        var window = Interact.Ready(Window);
        if (window == null || window->Id != parent || !ExchangeWindow.DirectListLoaded(ExchangeShop.Item, window, catalog, swap.Row))
            return null;
        var agent = AgentShop.Instance();
        if (agent == null || agent->ItemReceive == null || agent->ItemCost == null
            || agent->ItemReceiveCount <= swap.Row || agent->ItemCostCount != agent->ItemReceiveCount * 3) return null;
        var rows = agent->ItemReceiveSpan;
        for (var i = 0; i < rows.Length; i++)
            if (i != swap.Row && rows[i].ItemId == swap.Item) return null;
        var costs = new List<RelicCost>();
        foreach (ref var cost in agent->ItemCostSpan.Slice(swap.Row * 3, 3))
            if (cost.ItemId != 0 || cost.ItemCount != 0) costs.Add(new(cost.ItemId, cost.ItemCount));
        ref var item = ref rows[swap.Row];
        return swap.Matches(swap.Row, item.ItemId, item.ItemCount, costs)
            ? new(ExchangeShop.Item, parent, swap.Row, item.ItemId, 1, costs[0].Item, costs[0].Count) : null;
    }

    internal static bool Submit(RelicSwap swap, GameCatalog catalog, ExchangeRow expected) =>
        Find(swap, catalog, expected.Parent) == expected
        && ExchangeWindow.SubmitDirect(Interact.Ready(Window), expected, swap.Quantity);

    internal static bool OwnsWarning(RelicSwap swap, GameCatalog catalog, ExchangeRow row, ushort dialog, ushort prompt)
    {
        var question = Interact.Ready("SelectYesno");
        if (question == null || question->Id != prompt || Find(swap, catalog, row.Parent) != row) return false;
        var agent = AgentShop.Instance();
        return agent != null && swap.OwnsPrompt(agent->SelectedItemIndex, row.Parent, dialog, agent->AddonId,
            agent->DialogAddonId, question->ParentId, question->BlockedParentId);
    }

    internal static bool Confirm(RelicSwap swap, GameCatalog catalog, ExchangeRow row, ushort id, bool press)
    {
        var dialog = Interact.Ready(Dialog);
        if (dialog == null || id == 0 || dialog->Id != id || dialog->AtkValues == null
            || Find(swap, catalog, row.Parent) != row || !swap.Confirms(ExchangeWindow.Values(dialog))) return false;
        var agent = AgentShop.Instance();
        if (agent == null || agent->SelectedItemIndex != row.Index || agent->DialogAddonId != 0 && agent->DialogAddonId != id
            || dialog->ParentId != row.Parent && dialog->BlockedParentId != row.Parent
                && (agent->AddonId != row.Parent || agent->DialogAddonId != id)) return false;
        var button = new AddonMaster.ShopExchangeItemDialog(dialog).ExchangeButton;
        if (Scene.Busy || !Interact.ButtonReady(button)) return false;
        if (press) button->ClickAddonButton(dialog);
        return true;
    }
}
