using System;
using System.Collections.Generic;
using Dalamud.Memory;
using ECommons.Automation;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Provenance.Core.Data;
using Provenance.Core.Logic.Run;

namespace Provenance.Core.Game;

/// <summary>Reads the current exchange row and the confirmation it owns. Native pointers live for this call only.</summary>
internal static unsafe class ExchangeWindow
{
    // Both direct SpecialShop windows use buy callback 0, with the matched underlying row index.
    public static bool SubmitDirect(AtkUnitBase* shop, ExchangeRow row, int quantity, Func<bool>? record = null)
    {
        if (shop == null || !row.PrepareDirect(shop->Id, quantity, Scene.Busy, record)) return false;
        Callback.Fire(shop, true, 0, row.Index, quantity, 0);
        return true;
    }

    // A visible window can precede both the agent's list and the parallel price/index arrays.
    public static bool DirectListLoaded(ExchangeShop kind, AtkUnitBase* shop, GameCatalog catalog, int expectedRow)
    {
        if (shop == null || shop->Id == 0 || shop->AtkValues == null) return false;
        var agent = AgentShop.Instance();
        if (agent == null || !agent->IsAgentActive() || agent->ItemReceive == null || agent->ItemReceiveCount is < 1 or > 200
            || agent->AddonId != 0 && agent->AddonId != shop->Id) return false;
        var rows = agent->ItemReceiveCount;
        if (expectedRow < 0 || expectedRow >= rows) return false;
        foreach (ref var item in agent->ItemReceiveSpan)
            if (item.ItemId == 0 || item.ItemCount == 0) return false;
        if (kind == ExchangeShop.Item)
        {
            if (agent->ItemCost == null || agent->ItemCostCount != rows * 3) return false;
            for (var i = 0; i < rows; ++i)
            {
                ref var cost = ref agent->ItemCostSpan[i * 3];
                if (cost.ItemId == 0 || cost.ItemCount == 0) return false;
            }
            return true;
        }
        if (kind != ExchangeShop.Currency || At(shop, 3) != rows || At(shop, 4) is not (> 0 and <= 122 and var count)
            || shop->AtkValuesCount < 1310 + count || catalog.SoleItemWithIcon(At(shop, 87) ?? 0) == 0) return false;
        Span<bool> seen = stackalloc bool[(int)rows];
        seen.Clear();
        for (var i = 0; i < count; ++i)
            if (At(shop, 456 + i) is not > 0 || At(shop, 1310 + i) is not uint index || index >= rows
                || !ExchangeRow.IndexReady(seen, (int)index, At(shop, 1066 + i) ?? 0, agent->ItemReceiveSpan[(int)index].ItemId))
                return false;
        return seen[expectedRow];
    }

    public static string Name(ExchangeShop shop) => shop switch
    {
        ExchangeShop.Inclusion => "InclusionShop",
        ExchangeShop.Currency => "ShopExchangeCurrency",
        _ => "ShopExchangeItem",
    };

    public static ExchangeRow? Find(ExchangeShop kind, AtkUnitBase* shop, ExchangeOffer offer, GameCatalog catalog)
    {
        if (shop == null || shop->Id == 0 || shop->AtkValues == null || offer.ItemId == 0 || offer.CurrencyItemId == 0 || offer.Cost <= 0 || offer.Units == 0) return null;
        if (kind == ExchangeShop.Inclusion)
        {
            var inclusion = AgentInclusionShop.Instance();
            if (inclusion == null || !inclusion->IsAgentActive() || inclusion->Data == null || inclusion->Data->InclusionShopId != offer.InclusionShopId) return null;
            return Inclusion(shop, offer);
        }
        var agent = AgentShop.Instance();
        if (agent == null || !agent->IsAgentActive() || agent->ItemReceive == null || agent->ItemReceiveCount is < 1 or > 200) return null;
        return kind == ExchangeShop.Currency ? Currency(shop, agent, offer, catalog) : Items(shop, agent, offer);
    }

    /// <summary>
    /// How many pages the dropdown lists: the byte before ClientStructs' <c>CategoryCount</c> (which counts every page
    /// loaded); <c>CategoryIndexMap</c> holds that many entries. Found in the game's own list builder (2026.11.25 client);
    /// read next to <c>CategoryCount</c> so it moves with the struct. <c>/prov selfcheck</c> checks it while a scrip
    /// exchange is open.
    /// </summary>
    private static int ListedCategories(AgentInclusionShop.AgentData* data) => ((byte*)&data->CategoryCount)[-1];

    /// <summary>The page dropdown's entry count (node 7), or -1 when it can't be read.</summary>
    private static int DropdownEntries(AtkUnitBase* shop)
    {
        var node = shop == null ? null : shop->GetNodeById(7);
        if (node == null || (int)node->Type != 1015) return -1;
        var dropdown = (AtkComponentDropDownList*)((AtkComponentNode*)node)->Component;
        return dropdown == null || dropdown->List == null || dropdown->List->ListLength <= 0 ? -1 : dropdown->List->ListLength;
    }

    /// <summary>
    /// What the open scrip exchange lists, from its agent and window: null when the agent is not there or a count is
    /// outside what its arrays hold. The game's subpage list keeps entry 0 empty ("none"), so tab n is entry n.
    /// </summary>
    public static InclusionShopView? InclusionView(AtkUnitBase* shop)
    {
        var agent = AgentInclusionShop.Instance();
        if (agent == null || !agent->IsAgentActive() || agent->Data == null) return null;
        var data = agent->Data;
        int loaded = data->CategoryCount, listed = ListedCategories(data);
        if (loaded > data->Categories.Length || listed > loaded) return null;
        var categories = new uint[listed];
        for (var i = 0; i < listed; i++)
        {
            var index = data->CategoryIndexMap[i];
            if (index >= loaded) return null;
            categories[i] = data->Categories[index].InclusionShopRowId;
        }

        int selected = data->SelectedCategoryIndex, tab = data->SelectedSubCategoryTab, slots = data->VisibleSubCategoryCount, rows = 0;
        var tabs = new List<int>();
        if (selected < listed)
        {
            ref var category = ref data->Categories[data->CategoryIndexMap[selected]];
            if (slots > data->SubCategoryIndexMap.Length || category.SubCategories == null && slots > 1) return null;
            for (var t = 1; t < slots; t++)
            {
                var sub = data->SubCategoryIndexMap[t];
                if (sub >= category.SubCategoryCount || category.SubCategories[sub].ItemCount is 0 or > 60) return null;
                tabs.Add(sub + 1);
            }
            // A row number picks from the list the window shows, which can be shorter than the subpage (the class filter).
            if (tab > 0 && tab < slots && shop != null && shop->AtkValues != null && shop->AtkValuesCount > 298
                && Number(((AddonInclusionShop*)shop)->TypedAtkValues->ItemCount) is uint shown)
                rows = (int)Math.Min(shown, category.SubCategories[data->SubCategoryIndexMap[tab]].ItemCount);
        }
        else selected = -1;
        return new InclusionShopView(data->IsShopReady && !data->NeedsAddonRefresh, data->InclusionShopId, selected, tab, categories, tabs, rows,
            DropdownEntries(shop), tab > 0 && InclusionRows(shop) is { } listRows && InclusionSearch.ListAgrees(listRows));
    }

    /// <summary>For the debug log: the shop's selected subpage (its index in the page's subpages), or -1.</summary>
    public static int SelectedSubPageIndex()
    {
        var agent = AgentInclusionShop.Instance();
        return agent == null || !agent->IsAgentActive() || agent->Data == null ? -1 : agent->Data->SelectedSubCategoryIndex;
    }

    /// <summary>For /prov selfcheck: whether the page list read from the open scrip exchange holds together; null when none is open.</summary>
    public static (bool Ok, string Detail)? InclusionListCheck()
    {
        var shop = Interact.Ready(Name(ExchangeShop.Inclusion));
        var agent = AgentInclusionShop.Instance();
        if (shop == null || agent == null || !agent->IsAgentActive() || agent->Data == null || !agent->Data->IsShopReady) return null;
        var data = agent->Data;
        int loaded = data->CategoryCount, listed = ListedCategories(data), dropdown = DropdownEntries(shop);
        var detail = $"{listed} listed of {loaded} loaded, dropdown {(dropdown < 0 ? "unreadable" : dropdown.ToString())}";
        if (loaded > data->Categories.Length || listed > loaded || listed == 0) return (false, detail);
        var seen = new HashSet<byte>();
        for (var i = 0; i < listed; i++)
            if (data->CategoryIndexMap[i] >= loaded || !seen.Add(data->CategoryIndexMap[i])) return (false, detail + ", the page list repeats an entry");
        return (dropdown < 0 || dropdown == listed, detail);
    }

    private static ExchangeRow? Inclusion(AtkUnitBase* shop, ExchangeOffer offer)
        => InclusionRows(shop) is { } rows && InclusionSearch.PickRow(rows, offer.ItemId, offer.Units, offer.CurrencyItemId, (uint)offer.Cost) is { } at
            ? new(ExchangeShop.Inclusion, shop->Id, at, offer.ItemId, offer.Units, offer.CurrencyItemId, (uint)offer.Cost)
            : null;

    /// <summary>
    /// The rows the open scrip exchange's window lists, each with the shop entry behind it (the selected tab's subpage);
    /// null when the list or the selection can't be read. The game's list builder (2026.11.25 client) writes one row per
    /// reward of each entry, the entry's number in the row's last value and in the shop's row-to-entry map (which the buy
    /// callback reads), and the pack size only for things that stack (0 otherwise).
    /// </summary>
    public static List<InclusionRow>? InclusionRows(AtkUnitBase* shop)
    {
        var agent = AgentInclusionShop.Instance();
        if (shop == null || shop->AtkValues == null || agent == null || !agent->IsAgentActive() || agent->Data == null) return null;
        var data = agent->Data;
        var values = ((AddonInclusionShop*)shop)->TypedAtkValues;
        if (shop->AtkValuesCount <= 298 || Number(values->ItemCount) is not uint count || count > data->ItemIndexMap.Length
            || shop->AtkValuesCount < 299 + count * 18) return null;
        int listed = ListedCategories(data), selected = data->SelectedCategoryIndex, tab = data->SelectedSubCategoryTab, slots = data->VisibleSubCategoryCount;
        if (listed > data->CategoryCount || selected >= listed || tab < 1 || tab >= slots || slots > data->SubCategoryIndexMap.Length) return null;
        var categoryIndex = data->CategoryIndexMap[selected];
        if (categoryIndex >= data->CategoryCount || categoryIndex >= data->Categories.Length) return null;
        ref var category = ref data->Categories[categoryIndex];
        var subIndex = data->SubCategoryIndexMap[tab];
        if (category.SubCategories == null || subIndex >= category.SubCategoryCount) return null;
        ref var sub = ref category.SubCategories[subIndex];
        var entries = Math.Min((int)sub.ItemCount, sub.Items.Length);
        var rows = new List<InclusionRow>((int)count);
        for (var i = 0; i < count; i++)
        {
            ref var row = ref values->Items[i];
            var entry = Number(row.Index) is uint e && e < entries ? (int)e : -1;
            uint entryItem = 0, entryUnits = 0, entryPrice = 0, entryCurrency = 0;
            if (entry >= 0)
            {
                ref var held = ref sub.Items[entry];
                if (held.GiveItemId[1] == 0) { entryItem = held.GiveItemId[0]; entryUnits = held.GiveAmount[0]; }
                if (held.CostAmount[1] == 0 && held.CostAmount[2] == 0) entryPrice = held.CostAmount[0];
                // Cost type 3 is a special currency number (scrips); resolved the way the game data maps it, for the log only.
                entryCurrency = held.CostType[0] == 3 ? ExchangeIndex.ScripItem(held.CostItemId[0]) : held.CostItemId[0];
            }
            rows.Add(new InclusionRow(i, entry, Number(row.ItemId) ?? 0, Number(row.Stacksize) ?? uint.MaxValue, Number(row.GiveCount) ?? 0,
                Number(row.GiveItemId[0]) ?? 0, Number(row.GiveAmount[0]) ?? 0, data->ItemIndexMap[i], entryItem, entryUnits, entryPrice, entryCurrency));
        }
        return rows;
    }

    private static ExchangeRow? Items(AtkUnitBase* shop, AgentShop* agent, ExchangeOffer offer)
    {
        var rows = agent->ItemReceiveCount;
        if (agent->ItemCost == null || agent->ItemCostCount != rows * 3) return null;
        ExchangeRow? match = null;
        for (var i = 0; i < rows; i++)
        {
            ref var item = ref agent->ItemReceiveSpan[i];
            if (item.ItemId != offer.ItemId || item.ItemCount != offer.Units) continue;
            var costs = agent->ItemCostSpan.Slice(i * 3, 3);
            var used = 0;
            var matches = false;
            foreach (ref var cost in costs)
            {
                if (cost.ItemId == 0 && cost.ItemCount == 0) continue;
                used++;
                matches = cost.ItemId == offer.CurrencyItemId && cost.ItemCount == offer.Cost;
            }
            if (used != 1 || !matches) continue;
            if (match != null) return null;
            match = new(ExchangeShop.Item, shop->Id, i, item.ItemId, item.ItemCount, offer.CurrencyItemId, (uint)offer.Cost);
        }
        return match;
    }

    // The currency list exposes a visible item's id, price and underlying shop index in separate arrays.
    // Its currency icon alone only identifies a currency if a single named game item uses that icon.
    private static ExchangeRow? Currency(AtkUnitBase* shop, AgentShop* agent, ExchangeOffer offer, GameCatalog catalog)
    {
        if (At(shop, 3) != agent->ItemReceiveCount || At(shop, 4) is not (> 0 and <= 122 and var count)
            || shop->AtkValuesCount < 1310 + count || catalog.SoleItemWithIcon(At(shop, 87) ?? 0) != offer.CurrencyItemId) return null;
        ExchangeRow? match = null;
        for (var i = 0; i < count; i++)
        {
            if (At(shop, 1066 + i) != offer.ItemId || At(shop, 456 + i) != offer.Cost
                || At(shop, 1310 + i) is not uint index || index >= agent->ItemReceiveCount) continue;
            ref var item = ref agent->ItemReceiveSpan[(int)index];
            if (item.ItemId != offer.ItemId || item.ItemCount != offer.Units) continue;
            if (match != null) return null;
            match = new(ExchangeShop.Currency, shop->Id, (int)index, item.ItemId, item.ItemCount, offer.CurrencyItemId, (uint)offer.Cost);
        }
        return match;
    }

    /// <summary>
    /// Null when the open confirmation belongs to <paramref name="ticket"/> and shows exactly its purchase; otherwise
    /// which check failed, with the values it read (for the debug log). The Exchange button is clicked only on null.
    /// </summary>
    public static string? Mismatch(ExchangePurchase ticket, AtkUnitBase* dialog, bool currencyDialog, ExchangeOffer offer, GameCatalog catalog)
    {
        var row = ticket.Row;
        if (dialog == null || dialog->Id == 0 || dialog->AtkValues == null) return "the confirmation isn't loaded";
        // The scrip exchange's buy opens the item-exchange confirmation (35 values), never the currency one.
        if ((row.Shop is ExchangeShop.Item or ExchangeShop.Inclusion && currencyDialog) || (row.Shop == ExchangeShop.Currency && !currencyDialog))
            return $"{(currencyDialog ? "the currency" : "the item")} confirmation opened for a {row.Shop} exchange";
        var parent = Interact.Ready(Name(row.Shop));
        if (parent == null || parent->Id != row.Parent) return $"the exchange window {(parent == null ? "isn't ready" : $"is {parent->Id}, expected {row.Parent}")}";
        var linked = dialog->ParentId == row.Parent || dialog->BlockedParentId == row.Parent;
        if (row.Shop == ExchangeShop.Inclusion)
        {
            var agent = AgentInclusionShop.Instance();
            if (!linked) return $"the confirmation's parent is {dialog->ParentId}/{dialog->BlockedParentId}, expected {row.Parent}";
            if (agent == null || agent->Data == null) return "the scrip exchange's agent is gone";
            if (agent->Data->SelectedItemIndex != row.Index) return $"the shop selected entry {agent->Data->SelectedItemIndex}, expected {row.Index}";
        }
        else
        {
            var agent = AgentShop.Instance();
            if (agent == null || agent->SelectedItemIndex != row.Index || agent->DialogAddonId != 0 && agent->DialogAddonId != dialog->Id)
                return $"the shop selected row {(agent == null ? -1 : agent->SelectedItemIndex)} with dialog {(agent == null ? 0 : agent->DialogAddonId)}, expected row {row.Index} and dialog {dialog->Id}";
            if (!linked && (agent->AddonId != row.Parent || agent->DialogAddonId != dialog->Id)) return $"the confirmation isn't linked to exchange window {row.Parent}";
        }
        var live = Find(row.Shop, parent, offer, catalog);
        if (live == null) return "the exchange window no longer shows the row";
        if (currencyDialog)
        {
            // The installed currency dialog shows the balance and its currency icon at the top, then the quantity in node 13.
            var node = dialog->GetNodeById(13);
            var input = node != null && node->IsVisible() ? node->GetAsAtkComponentNumericInput() : null;
            if (input == null) return "the currency confirmation has no quantity field";
            if (!CurrencyTerms(dialog, ticket, GameState.CurrencyCount(row.Currency), catalog.ItemIcon(row.Item), catalog.SoleItemWithIcon(Icon(dialog->GetImageNodeById(3)))))
                return $"the currency confirmation shows balance {At(dialog, 1)}, price {At(dialog, 2)}, icon {At(dialog, 3)}";
            if (!HasItemName(dialog, catalog.ItemName(row.Item))) return "the currency confirmation doesn't name the item";
            return ticket.Matches(live, input->Value, dialog->Id) ? null : $"the purchase doesn't match (quantity {input->Value}, dialog {dialog->Id})";
        }
        var values = Values(dialog);
        if (ExchangeDialog.ItemTerms(values, row.Item, ticket.Outputs, row.Currency, ticket.Cost) is { } terms)
            return $"{terms} ({ExchangeDialog.Describe(values)})";
        return ticket.Matches(live, ticket.Quantity, dialog->Id) ? null : $"the purchase doesn't match (row {live}, dialog {dialog->Id})";
    }

    /// <summary>A window's values as the checks read them (at most 128).</summary>
    internal static DialogValue[] Values(AtkUnitBase* dialog)
    {
        var count = Math.Min((int)dialog->AtkValuesCount, 128);
        var values = new DialogValue[count];
        for (var i = 0; i < count; i++)
        {
            var v = dialog->AtkValues[i];
            values[i] = v.Type is AtkValueType.Undefined or AtkValueType.Null ? DialogValue.Unset : new DialogValue(true, Number(v));
        }
        return values;
    }

    private static bool CurrencyTerms(AtkUnitBase* dialog, ExchangePurchase ticket, int balance, uint itemIcon, uint currency)
        => currency == ticket.Row.Currency && itemIcon != 0 && At(dialog, 1) == balance
            && At(dialog, 2) == ticket.Row.Price && At(dialog, 3) == itemIcon;

    private static uint Icon(AtkImageNode* node)
    {
        if (node == null || !node->IsVisible() || node->PartsList == null || node->PartsList->Parts == null
            || node->PartId >= node->PartsList->PartCount) return 0;
        var asset = node->PartsList->Parts[node->PartId].UldAsset;
        if (asset == null || asset->AtkTexture.TextureType != TextureType.Resource || asset->AtkTexture.Resource == null) return 0;
        return asset->AtkTexture.Resource->IconId;
    }

    private static bool HasItemName(AtkUnitBase* dialog, string name)
    {
        if (name.Length == 0 || dialog->AtkValuesCount is 0 or > 128) return false;
        foreach (ref var value in dialog->AtkValuesSpan)
            if (value.Type is AtkValueType.String or AtkValueType.ConstString or AtkValueType.ManagedString && value.String.Value != null
                && MemoryHelper.ReadSeStringNullTerminated((nint)value.String.Value).TextValue == name) return true;
        return false;
    }

    private static uint? At(AtkUnitBase* addon, int index) => index < addon->AtkValuesCount ? Number(addon->AtkValues[index]) : null;
    private static uint? Number(AtkValue value) => value.Type switch
    {
        AtkValueType.UInt => value.UInt,
        AtkValueType.Int when value.Int >= 0 => (uint)value.Int,
        _ => null,
    };
}
