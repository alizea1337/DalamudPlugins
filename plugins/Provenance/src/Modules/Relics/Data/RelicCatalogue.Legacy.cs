using System.Collections.Generic;
using System.IO;
using System.Linq;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using Provenance.Core.Data;
using Provenance.Modules.Relics.Logic;
using static Provenance.Core.Logic.Text.Loc;
using static Provenance.Modules.Relics.Logic.LegacyRows;
using static Provenance.Modules.Relics.Logic.LegacyCounter;

namespace Provenance.Modules.Relics.Data;

internal sealed partial class RelicCatalogue
{
    // All three current purple-scrip tabs are on the same inclusion counter in Mor Dhona.
    internal const uint LegacyScripVendor = 1013397;
    internal static readonly uint[] Quartermasters = [1002387, 1002393, 1002390];

    internal Dictionary<uint, (uint Territory, System.Numerics.Vector3 Position)> CompanyLocations { get; } = [];

    private Dictionary<uint, RelicLine> LegacyLines(ExcelModule excel, RelicTrack track,
        Dictionary<uint, string> menus, HashSet<uint> vendors, HashSet<uint> quests)
    {
        menus[Inclusion] = excel.GetSheet<InclusionShop>().GetRow(Inclusion).ShopName.ExtractText();
        var items = excel.GetSheet<Item>();
        var recipes = excel.GetSheet<Recipe>().Where(r => r.ItemResult.RowId is >= 8032 and <= 8039
            or >= 10100 and <= 10107 or >= 36311 and <= 36334).ToDictionary(r => r.ItemResult.RowId);
        var counters = Counters(excel, track.Vendor).ToArray();
        RelicShopRow[] Rows(uint shop)
        {
            menus[shop] = excel.GetSheet<SpecialShop>().GetRow(shop).Name.ExtractText();
            return ExchangeRows(excel, shop).ToArray();
        }
        var lines = new Dictionary<uint, RelicLine>();
        var books = excel.GetSheet<SecretRecipeBook>();
        if (track.Series == RelicSeries.Resplendent)
        {
            menus[Materials] = excel.GetSheet<CollectablesShop>().GetRow(Materials).Name.ExtractText();
            var parts = Sources(excel, Materials).ToDictionary(p => p.Component, p => p.Source);
            foreach (var row in Rows(track.Augmentations.Single()))
            {
                var tool = Tool(items.GetRow(row.Item));
                var job = RelicRows.Job(tool.Category);
                var book = job + 64;
                var bookItem = books.GetRow(book).Item.RowId;
                var orders = new List<RelicPurchase> { Scrip(excel, Books, (int)job + 32, bookItem, 100) };
                var tiers = new RelicComponent[3];
                var output = row.Costs.Single().Item;
                for (var i = 2; i >= 0; --i)
                {
                    var source = parts[output];
                    var recipe = recipes[source.Item];
                    var craft = RecipeRow(recipe);
                    if (craft.Tool != 0 || craft.CraftType + 8 != job || craft.Yield != 1 || recipe.SecretRecipeBook.RowId != book)
                        throw new InvalidDataException(L($"Couldn’t verify the recipe and required tool for item {source.Item}."));
                    var input = craft.Ingredients.Single(a => a.ItemId > 19);
                    var buy = i == 0 ? Scrip(excel, MaterialA, (int)job - 7, input.ItemId, 25) : null;
                    if (buy != null) orders.Add(buy);
                    var result = source with { Recipe = new(craft.Id, craft.Expert, craft.Ingredients, buy) };
                    tiers[i] = new(output, i == 2 ? 60 : 0, [result]);
                    output = input.ItemId;
                }
                var stage = Resplendent(tool, row, book, tiers).AtCounters(counters);
                lines.Add(job, new(job, new(0, 0, 0, 0, 0), [stage], null) { Supplies = orders, BookItem = bookItem });
            }
            if (lines.Count != 8) throw new InvalidDataException(L("Couldn’t find every Resplendent crafting tool."));
            return lines;
        }

        vendors.Add(Salvager);
        var topic = excel.GetSheet<TopicSelect>().GetRow(RecoveryTopic);
        if (!Counters(excel, Salvager).Any(c => c.Shop == RecoveryTopic) || !topic.Shop.Any(s => s.RowId == Recovery))
            throw new InvalidDataException(L($"Couldn’t verify the vendor for shop {Recovery}."));
        menus[RecoveryTopic] = topic.Name.ExtractText();
        menus[Recovery] = excel.GetSheet<GilShop>().GetRow(Recovery).Name.ExtractText();
        var sales = excel.GetSubrowSheet<GilShopItem>().GetRow(Recovery).ToDictionary(r => (int)r.SubrowId);
        var prices = new List<RelicPurchase>
        {
            Scrip(excel, Demimateria, 19, Mastercraft, 800), Scrip(excel, Demimateria, 20, Fieldcraft, 200),
        };
        prices.AddRange(SealOffers(excel, vendors));
        foreach (var location in excel.GetSheet<Level>().Where(l => Quartermasters.Contains(l.Object.RowId)))
            CompanyLocations.Add(location.Object.RowId, (location.Territory.RowId, new(location.X, location.Y, location.Z)));
        var upgrades = new uint[] { 1769554, 1769555, 1769521, 1769551 }.ToDictionary(id => id, Rows);
        for (uint job = 8; job <= 18; ++job)
        {
            var quest = ClassQuests[job - 8];
            quests.Add(quest);
            var first = Gil(10 + (int)job - 8, 0);
            var last = Gil(22 + (int)job - 8, job < 16 ? 1078u : 1079u);
            var stages = new List<RelicStage>();
            var previous = first.Item;
            foreach (var shop in job < 16 ? new uint[] { 1769554, 1769555 } : new uint[] { 1769521, 1769551 })
            {
                var rows = upgrades[shop];
                var row = rows.Single(r => r.Costs[0].Item == previous);
                var tool = Tool(items.GetRow(row.Item));
                var payment = row.Costs[stages.Count == 0 ? 2 : 1].Item;
                var recipe = job < 16 ? recipes[payment] : default;
                if (RelicRows.Job(tool.Category) != job || job < 16 && recipe.SecretRecipeBook.RowId != job - 7)
                    throw new InvalidDataException(L($"Couldn’t verify the tool upgrade in shop {shop}, row {row.Index}."));
                stages.Add(Lucis(tool, row, quest, job < 16 ? RecipeRow(recipe) : null,
                    job >= 16 ? rows.Single(r => r.Item == payment) : null).AtCounters(counters));
                previous = tool.Item;
            }
            if (previous != last.Item) throw new InvalidDataException(L($"Couldn’t verify the vendor for shop {Recovery}."));
            lines.Add(job, new(job, first, stages, null)
            {
                Supplies = prices, Recovery = last, BookItem = job < 16 ? books.GetRow(job - 7).Item.RowId : 0,
            });

            RelicPurchase Gil(int index, uint group)
            {
                var sale = sales[index];
                var item = sale.Item.Value;
                if (sale.IsHQ || item.PriceMid != 1000 || RelicRows.Job(item.ClassJobCategory.RowId) != job
                    || item.LevelItem.RowId != (group == 0 ? 55 : 90) || sale.AchievementRequired.RowId != group
                    || !sale.QuestRequired.Where(q => q.RowId != 0).Select(q => q.RowId).SequenceEqual([quest]))
                    throw new InvalidDataException(L($"Couldn’t read the gil price in shop {Recovery}, row {index}."));
                return new(item.RowId, Recovery, 1, (int)item.PriceMid, quest) { Row = index, Achievement = group };
            }
        }
        return lines;
    }

    private static RelicPurchase Scrip(ExcelModule excel, uint id, int index, uint item, int price)
    {
        var shop = excel.GetSheet<SpecialShop>().GetRow(id);
        var row = shop.Item[index];
        var cost = row.ItemCosts[0];
        var reward = row.ReceiveItems[0];
        var category = excel.GetSheet<InclusionShopCategory>().GetRow(ScripCategory);
        var tabs = excel.GetSubrowSheet<InclusionShopSeries>().GetRow(category.InclusionShopSeries.RowId);
        if (!Counters(excel, LegacyScripVendor).Any(c => c.Shop == Inclusion)
            || !excel.GetSheet<InclusionShop>().GetRow(Inclusion).Category.Any(c => c.RowId == ScripCategory)
            || shop.UseCurrencyType != 16 || cost.ItemCost.RowId != 2 || cost.CostType != 3 || cost.CurrencyCost != price
            || row.ItemCosts.Skip(1).Any(c => c.CurrencyCost != 0) || row.Quest.RowId != 0 || reward.Item.RowId != item
            || reward.ReceiveCount != 1 || reward.ReceiveHq || row.ReceiveItems.Skip(1).Any(g => g.Item.RowId != 0))
            throw new InvalidDataException(L($"Couldn’t verify the component exchange in shop {id}, row {index}."));
        return new(item, id, ExchangeIndex.ScripItem(2), price, id == Books ? 66959u : 67631u)
        {
            Row = index, Category = tabs.Single(t => t.SpecialShop.RowId == id).SubrowId + 1,
        };
    }

    private static IEnumerable<RelicPurchase> SealOffers(ExcelModule excel, HashSet<uint> vendors)
    {
        var shops = excel.GetSheet<GCShop>();
        var entries = excel.GetSubrowSheet<GCScripShopItem>();
        foreach (var category in excel.GetSheet<GCScripShopCategory>())
        {
            var company = category.GrandCompany.RowId;
            if (company is < 1 or > 3 || category.Tier != 3 || !entries.HasRow(category.RowId)) continue;
            var npc = Quartermasters[company - 1];
            var shop = Counters(excel, npc).Single(c => shops.GetRowOrDefault(c.Shop)?.GrandCompany.RowId == company).Shop;
            vendors.Add(npc);
            foreach (var sale in entries.GetRow(category.RowId))
            {
                var item = sale.Item.RowId;
                if (item != Moonstone && item is not (>= 10112 and <= 10122)) continue;
                if (sale.RequiredGrandCompanyRank.RowId != 9 || sale.CostGCSeals != (item == Moonstone ? 4000 : 600))
                    throw new InvalidDataException(L($"Couldn’t verify the vendor for shop {shop}."));
                yield return new(item, shop, 19 + company, (int)sale.CostGCSeals, 0)
                {
                    Row = sale.SubrowId, Company = company, Rank = sale.RequiredGrandCompanyRank.RowId, Category = category.SubCategory,
                };
            }
        }
    }
}
