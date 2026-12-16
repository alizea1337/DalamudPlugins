using System.Collections.Generic;
using System.Linq;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using Provenance.Modules.Relics.Logic;
using static Provenance.Modules.Relics.Logic.RelicRows;

namespace Provenance.Modules.Relics.Data;

internal sealed partial class RelicCatalogue
{
    private static IEnumerable<RelicCounter> Counters(ExcelModule excel, uint npc)
    {
        var pre = excel.GetSheet<PreHandler>();
        foreach (var entry in excel.GetSheet<ENpcBase>().GetRow(npc).ENpcData)
            if (entry.RowId != 0) yield return new(npc, entry.RowId, pre.GetRowOrDefault(entry.RowId)?.Target.RowId);
    }

    private static RelicToolRow Tool(Item item) => new(item.RowId, item.ClassJobCategory.RowId, item.LevelItem.RowId);

    private static IEnumerable<RelicGilRow> GilRows(ExcelModule excel)
    {
        foreach (var shop in new[] { Prototypes, Supplies })
        {
            var gate = excel.GetSheet<GilShop>().GetRow(shop).Quest.RowId;
            foreach (var row in excel.GetSubrowSheet<GilShopItem>().GetRow(shop))
            {
                var item = row.Item.Value;
                yield return new(shop, row.SubrowId, gate, Tool(item), item.PriceMid, row.IsHQ);
            }
        }
    }

    private static IEnumerable<RelicShopRow> ExchangeRows(ExcelModule excel, uint id)
    {
        var shop = excel.GetSheet<SpecialShop>().GetRow(id);
        for (var index = 0; index < shop.Item.Count; ++index)
        {
            var row = shop.Item[index];
            var gift = row.ReceiveItems[0];
            if (gift.Item.RowId == 0) continue;
            var costs = row.ItemCosts.Where(c => c.ItemCost.RowId != 0 || c.CurrencyCost != 0)
                .Select(c => new RelicCostRow(c.ItemCost.RowId, c.CurrencyCost, c.CostType, c.CollectabilityCost)).ToArray();
            yield return new(id, index, shop.UseCurrencyType, gift.Item.RowId, costs, gift.ReceiveCount,
                gift.ReceiveHq, row.ReceiveItems.Skip(1).Any(g => g.Item.RowId != 0));
        }
    }
}
