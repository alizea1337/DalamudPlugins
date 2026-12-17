using System;
using ECommons.Automation.UIInput;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Provenance.Core.Game;
using Provenance.Modules.Relics.Logic;

namespace Provenance.Modules.Relics.Game;

/// <summary>GrandCompanyExchange.uld has the rank buttons at 37, the categories at 44 and the
/// scrolling list at 57. Match the rendered name and price, never buy at a presumed list offset.</summary>
internal static unsafe class RelicCompanyShop
{
    internal const string Window = "GrandCompanyExchange";

    internal static int Find(ushort parent, RelicPurchase sale, string item, Action<string, Action>? navigate = null)
    {
        var window = Interact.Ready(Window);
        if (window == null || window->Id != parent || Scene.Busy || sale.Category is not (1 or 4)) return -1;
        if (!Tab(window, 39, navigate) || !Tab(window, (uint)(43 + sale.Category), navigate)) return -1;
        var list = window->GetComponentListById(57);
        if (list == null || list->ListLength is <= 0 or > 200 || list->IsUpdatePending
            || list->VirtualTable == null || list->VirtualTable->GetItemRenderer == null) return -1;
        var last = -1;
        for (var i = 0; i < list->ListLength; ++i)
        {
            if (!list->IsItemVisible(i)) continue;
            var renderer = list->GetItemRenderer(i);
            if (renderer == null || renderer->ListItemIndex != i) return -1;
            last = i;
            if (list->GetItemDisabledState(i)) continue;
            var name = renderer->GetTextNodeById(4);
            if (name == null || !name->IsVisible()) name = renderer->GetTextNodeById(5);
            var price = renderer->GetTextNodeById(7);
            var number = renderer->GetNodeById(6);
            if (name == null || !name->IsVisible() || price == null || !price->IsVisible() || number == null) continue;
            var quantity = number->GetAsAtkComponentNumericInput();
            if (quantity != null && LegacyCounter.SealRow(item, name->NodeText.ToString(), price->NodeText.ToString(),
                sale.Cost, quantity->Value)) return i;
        }
        if (last >= 0 && last + 1 < list->ListLength)
            navigate?.Invoke("scroll" + last, () => list->CenterScrollOnItem((short)(last + 1)));
        return -1;
    }

    private static bool Tab(AtkUnitBase* window, uint id, Action<string, Action>? navigate)
    {
        var node = window->GetNodeById(id);
        if (node == null || !node->IsVisible()) return false;
        var button = node->GetAsAtkComponentRadioButton();
        if (button == null || !button->IsEnabled) return false;
        if (button->IsSelected) return true;
        navigate?.Invoke("tab" + id, () => button->ClickRadioButton(window));
        return false;
    }

    internal static bool Submit(ushort parent, RelicPurchase sale, string item, int row)
    {
        if (row < 0 || Find(parent, sale, item) != row) return false;
        var window = Interact.Ready(Window);
        if (window == null || window->Id != parent) return false;
        var list = window->GetComponentListById(57);
        if (list == null || list->IsUpdatePending || Scene.Busy) return false;
        list->DispatchItemEvent(row, AtkEventType.ListItemClick);
        return true;
    }
}
