using System.Collections.Generic;
using System.IO;
using System.Linq;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using Provenance.Core.Logic.Catalog;
using Provenance.Modules.Relics.Logic;

namespace Provenance.Modules.Relics.Data;

internal sealed partial class RelicCatalogue
{
    private const uint Prototypes = 263022, Supplies = 263021, Crafting = 3866625, Gathering = 1770303,
        Delicate = 3866628, Inconceivable = 1770332, Materials = 1770907;

    private static void CheckCounter(ExcelModule excel, uint npc, params uint[] expected)
    {
        var pre = excel.GetSheet<PreHandler>();
        var handlers = excel.GetSheet<ENpcBase>().GetRow(npc).ENpcData.Select(entry => entry.RowId)
            .Select(id => pre.GetRowOrDefault(id)?.Target.RowId ?? id).ToHashSet();
        if (!handlers.IsSupersetOf(expected)) throw new InvalidDataException($"Tool exchanges changed at {npc}.");
    }

    private static Dictionary<uint, RelicPurchase> GilPrices(ExcelModule excel, out uint bait)
    {
        var prices = new Dictionary<uint, RelicPurchase>();
        bait = 0;
        foreach (var shop in new[] { Prototypes, Supplies })
        {
            var gate = excel.GetSheet<GilShop>().GetRow(shop).Quest.RowId;
            foreach (var row in excel.GetSubrowSheet<GilShopItem>().GetRow(shop))
            {
                if (shop == Supplies && row.SubrowId != 2) continue;
                var item = row.Item.Value;
                if (row.IsHQ || item.PriceMid is 0 or > int.MaxValue || shop == Prototypes && item.LevelItem.RowId != 440)
                    throw new InvalidDataException($"Unexpected gil offer in {shop}.");
                prices.Add(item.RowId, new(item.RowId, shop, 1, (int)item.PriceMid, gate) { Row = row.SubrowId });
                if (shop == Supplies) bait = item.RowId;
            }
        }
        if (prices.Count != 12 || bait == 0) throw new InvalidDataException("Incomplete prototype or bait prices.");
        foreach (var (item, offer) in Prices(excel, Materials)) prices.Add(item, offer);
        return prices;
    }

    private static Dictionary<uint, RelicBarter> Barters(ExcelModule excel)
    {
        var result = new Dictionary<uint, RelicBarter>();
        foreach (var id in new[] { Gathering, Inconceivable })
        {
            var shop = excel.GetSheet<SpecialShop>().GetRow(id);
            for (var index = 0; index < shop.Item.Count; ++index)
            {
                var row = shop.Item[index];
                var reward = row.ReceiveItems[0];
                if (reward.Item.RowId == 0) continue;
                var cost = row.ItemCosts[0];
                if (shop.UseCurrencyType != 2 || reward.ReceiveCount != 1 || reward.ReceiveHq
                    || row.ReceiveItems.Skip(1).Any(g => g.Item.RowId != 0)
                    || row.ItemCosts.Skip(1).Any(c => c.CurrencyCost != 0) || cost.ItemCost.RowId == 0
                    || cost.CurrencyCost is 0 or > 999 || cost.CostType != 0 || cost.CollectabilityCost != 0)
                    throw new InvalidDataException($"Unexpected cost for component {reward.Item.RowId}.");
                result.Add(reward.Item.RowId, new(id, index, cost.ItemCost.RowId, (int)cost.CurrencyCost, id == Inconceivable));
            }
        }
        return result;
    }

    private void ReadAugmentations(ExcelModule excel, Dictionary<uint, List<RelicStage>> stages,
        IReadOnlyDictionary<uint, RelicPurchase> prices, IReadOnlyDictionary<uint, Recipe> recipes)
    {
        var items = excel.GetSheet<Item>();
        for (var number = 1; number <= Track.Augmentations.Count; ++number)
        {
            var shop = excel.GetSheet<SpecialShop>().GetRow(Track.Augmentations[number - 1]);
            for (var index = 0; index < shop.Item.Count; ++index)
            {
                var row = shop.Item[index];
                var reward = row.ReceiveItems[0];
                if (reward.Item.RowId == 0) continue;
                var tool = items.GetRow(reward.Item.RowId);
                var job = tool.ClassJobCategory.RowId - 1;
                var cost = row.ItemCosts[0];
                var previous = items.GetRow(cost.ItemCost.RowId);
                if (!stages.TryGetValue(job, out var line)) stages.Add(job, line = []);
                if (job is < 8 or > 18 || line.Count != number - 1 || previous.ClassJobCategory.RowId != job + 1
                    || (number == 1 ? !prices.ContainsKey(previous.RowId) : line[^1].Tool != previous.RowId)
                    || shop.UseCurrencyType != 2 || reward.ReceiveCount != 1 || reward.ReceiveHq || cost.CurrencyCost != 1
                    || cost.CostType != 0 || cost.CollectabilityCost != 0 || row.ReceiveItems.Skip(1).Any(g => g.Item.RowId != 0))
                    throw new InvalidDataException($"Unexpected augmentation in {shop.RowId}, row {index}.");
                var components = new List<RelicComponent>();
                foreach (var material in row.ItemCosts.Skip(1))
                {
                    var item = material.ItemCost.RowId;
                    if (item == 0 && material.CurrencyCost == 0) continue;
                    if (item == 0 || material.CurrencyCost is 0 or > 999 || material.CollectabilityCost != 0
                        || material.CostType != (job < 16 ? 1 : 0))
                        throw new InvalidDataException($"Unexpected material in {shop.RowId}, row {index}.");
                    var recipe = job < 16 ? Craft(recipes[item], previous.RowId, job, prices) : null;
                    components.Add(new(item, (int)material.CurrencyCost, [], material.CostType == 1, recipe));
                }
                if (components.Count != (job is 16 or 17 ? 2 : 1)) throw new InvalidDataException("Incomplete augmentation.");
                line.Add(Track.Stage(job, number, previous.RowId, tool.RowId, tool.LevelItem.RowId, components) with { Row = index });
            }
        }
    }
}
