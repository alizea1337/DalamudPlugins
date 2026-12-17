using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Catalog;
using Provenance.Modules.Relics.Logic;
using static Provenance.Core.Logic.Text.Loc;
using static Provenance.Modules.Relics.Logic.RelicRows;

namespace Provenance.Modules.Relics.Data;

internal sealed class RelicCatalogues
{
    private readonly Dictionary<RelicSeries, RelicCatalogue> lines = new();
    private readonly Dictionary<RelicSeries, string> failures = new();

    public static RelicCatalogues Read()
    {
        var result = new RelicCatalogues();
        foreach (var track in RelicTrack.All)
        {
            var reading = L($"Couldn’t read the quests and shops for level {track.Level} tools.");
            try { result.lines.Add(track.Series, new RelicCatalogue(Services.Data.Excel, track, out reading)); }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                result.failures[track.Series] = error is InvalidDataException ? error.Message : reading;
                DebugLog.Write("relics", $"{track.Series} unavailable: {error.GetType().Name}: {error.Message}");
            }
        }
        return result;
    }

    public RelicCatalogue? For(RelicSeries series) => lines.GetValueOrDefault(series);
    public string? Failure(RelicSeries series) => failures.GetValueOrDefault(series);
}

/// <summary>
/// The repeatable quests point at class-specific rewards, whose costs include
/// the actual predecessor. Join on item ids throughout, never localised names or the order of shop tabs.
/// </summary>
internal sealed partial class RelicCatalogue
{
    public RelicTrack Track { get; }
    private const uint Quinnana = RelicTrack.Quinnana;
    public const uint TradeGoods = 3866631;
    private const uint SelectBaitBall = 38808;

    public uint Coffer { get; }
    public string VendorName => Vendors[Track.Vendor];
    public IReadOnlyDictionary<uint, string> Vendors { get; }
    public IReadOnlyDictionary<uint, string> Menus { get; }
    public IReadOnlySet<uint> HighQuality { get; }
    public IReadOnlySet<uint> Inspected { get; }
    public IReadOnlyList<uint> Currencies { get; }
    public IReadOnlyDictionary<uint, (string Name, string Giver)> Quests { get; }
    public IReadOnlyDictionary<uint, RelicLine> Lines { get; }

    internal RelicCatalogue(ExcelModule excel, RelicTrack track, out string reading)
    {
        Track = track;
        reading = L($"Couldn’t read the quests and shops for level {track.Level} tools.");
        var sky = track.Series == RelicSeries.Skysteel;
        var quests = excel.GetSheet<Quest>();
        var rewards = excel.GetSubrowSheet<QuestClassJobReward>();
        var items = excel.GetSheet<Item>();
        var residents = excel.GetSheet<ENpcResident>();
        if (track.Series is RelicSeries.Lucis or RelicSeries.Resplendent)
        {
            var menusById = new Dictionary<uint, string>();
            var suppliers = new HashSet<uint> { track.Vendor, LegacyScripVendor };
            var unlocks = new HashSet<uint> { track.Introduction, 66959, 67631 };
            Lines = LegacyLines(excel, track, menusById, suppliers, unlocks);
            Menus = menusById;
            Vendors = suppliers.ToDictionary(id => id, id => residents.GetRow(id).Singular.ExtractText());
            Inspected = new HashSet<uint>();
            HighQuality = Lines.Values.SelectMany(l => l.Stages).SelectMany(s => s.Components)
                .Where(c => c.Hq).Select(c => c.Item).ToHashSet();
            Currencies = Lines.Values.SelectMany(l => l.Supplies).Select(o => o.Currency).Append(1u).Distinct().ToArray();
            Quests = unlocks.ToDictionary(id => id, id =>
            {
                var q = quests.GetRow(id);
                return (q.Name.ExtractText().TrimStart('\uE0BF', ' '),
                    residents.GetRowOrDefault(q.IssuerStart.RowId)?.Singular.ExtractText() ?? "");
            });
            return;
        }
        var shops = sky ? new[] { Crafting, Delicate } : new[] { TradeGoods };
        var menus = shops.ToDictionary(id => id, id => excel.GetSheet<CollectablesShop>().GetRow(id).Name.ExtractText());
        var vendors = sky ? new[] { track.Vendor, RelicTrack.Spanner } : new[] { track.Vendor };
        Vendors = vendors.ToDictionary(id => id, id => residents.GetRow(id).Singular.ExtractText());
        var counters = vendors.SelectMany(id => Counters(excel, id)).ToArray();
        uint[] purchases = sky ? [Prototypes, Supplies] : [CrafterShop, GathererShop];
        foreach (var shop in purchases)
            if (!counters.Any(c => c.Shop == shop && c.Npc == track.Vendor))
                throw new InvalidDataException(L($"Couldn’t verify the vendor for shop {shop}."));
        RelicQuestRow? QuestRow(uint id) => quests.GetRowOrDefault(id) is { } q
            ? new(id, q.PreviousQuest.Select(p => p.RowId).ToArray(), q.IsRepeatable,
                q.ItemRewardType, q.Reward[0].RowId, q.TargetEnd.RowId) : null;
        var story = Story(track, QuestRow);
        Coffer = story.Coffer;
        reading = L("Couldn’t read the prices for starting tools and supplies.");
        var bait = SelectBaitBall;
        var prices = sky ? GilPrices(GilRows(excel), out bait) : Prices(excel, StartingTools(), CrafterShop, GathererShop);
        if (sky)
            foreach (var (item, offer) in Prices(excel, null, Materials)) prices.Add(item, offer);

        Dictionary<uint, uint> StartingTools() => rewards.GetRow(story.Upgrades[track.Upgrades[0]].Reward)
            .ToDictionary(row => Job(row.ClassJobCategory.RowId), row => row.RequiredItem[0].RowId);

        reading = L("Couldn’t read the tool and component exchanges.");
        var barters = new Dictionary<uint, RelicBarter>();
        var augmentations = track.Augmentations.SelectMany(id => ExchangeRows(excel, id)).ToArray();
        var sources = shops.SelectMany(shop => Sources(excel, shop)).ToLookup(r => r.Component, r => r.Source);
        var results = sources.SelectMany(group => group).Select(source => source.Item).ToHashSet();
        if (sky)
        {
            menus[Prototypes] = excel.GetSheet<GilShop>().GetRow(Prototypes).Name.ExtractText();
            foreach (var id in track.Augmentations.Append(Gathering).Append(Inconceivable))
                menus[id] = excel.GetSheet<SpecialShop>().GetRow(id).Name.ExtractText();
            foreach (var row in ExchangeRows(excel, Gathering).Concat(ExchangeRows(excel, Inconceivable)))
                if (!barters.TryAdd(row.Item, Barter(row)))
                    throw new InvalidDataException(L($"Couldn’t verify the component exchange in shop {row.Shop}, row {row.Index}."));
            foreach (var cost in augmentations.SelectMany(a => a.Costs))
                if (cost.Type == 1) results.Add(cost.Item);
        }
        Menus = menus;
        reading = L("Couldn’t find both gathering classes’ Diadem inspection rewards.");
        Inspected = sky ? RelicRows.Inspected(excel.GetSheet<HWDGathererInspection>()
            .SelectMany(c => c.HWDGathererInspectionData.Select(e =>
                new RelicInspectionRow(c.RowId, e.ItemReceived.RowId, e.AmountRequired)))) : new HashSet<uint>();
        reading = L("Couldn’t read the recipes for the tool upgrades.");
        var recipes = new Dictionary<uint, RelicRecipeRow>();
        foreach (var recipe in excel.GetSheet<Recipe>().Where(r => results.Contains(r.ItemResult.RowId)))
            if (!recipes.TryAdd(recipe.ItemResult.RowId, RecipeRow(recipe)))
                throw new InvalidDataException(L($"Couldn’t verify the recipe and required tool for item {recipe.ItemResult.RowId}."));

        var parser = new RelicStageRows(track, prices, recipes, sources, barters);
        var stages = new Dictionary<uint, List<RelicStage>>();
        List<RelicStage> Line(uint category)
        {
            var job = Job(category);
            if (!stages.TryGetValue(job, out var line)) stages.Add(job, line = []);
            return line;
        }
        foreach (var row in augmentations)
        {
            reading = L($"Couldn’t verify the tool upgrade in shop {row.Shop}, row {row.Index}.");
            var tool = Tool(items.GetRow(row.Item));
            var previous = Tool(items.GetRow(row.Costs.FirstOrDefault().Item));
            var line = Line(tool.Category);
            line.Add(parser.Augment(line.Count + 1, row, previous, tool, line.LastOrDefault()).AtCounters(counters));
        }
        foreach (var id in track.Upgrades)
        {
            reading = L($"Couldn’t read the class rewards for tool quest {id}.");
            var quest = story.Upgrades[id];
            // Reward[0] is a QuestClassJobReward group for reward type 6, not an Item row.
            foreach (var row in rewards.GetRow(quest.Reward))
            {
                var costs = new RelicCostRow[row.RequiredItem.Count - 1];
                for (var i = 1; i < row.RequiredItem.Count; ++i)
                    costs[i - 1] = new(row.RequiredItem[i].RowId, row.RequiredAmount[i]);
                var reward = new RelicRewardRow(row.ClassJobCategory.RowId, Tool(items.GetRow(row.RequiredItem[0].RowId)),
                    Tool(items.GetRow(row.RewardItem[0].RowId)), costs, row.RequiredAmount[0], row.RewardAmount[0]);
                var line = Line(reward.Category);
                line.Add(parser.Upgrade(quest, story.Gates[id], reward, line.LastOrDefault()).AtCounters(counters));
            }
        }

        if (stages.Count != 11 || stages.Values.Any(line => line.Count != track.Steps.Count))
            throw new InvalidDataException(L("Couldn’t find every tool upgrade for all eleven classes."));
        HighQuality = stages.Values.SelectMany(line => line).SelectMany(s => s.Components).Where(c => c.Hq).Select(c => c.Item).ToHashSet();
        // A missing price disables just that purchase. Keep the tool and bait ids for progress and hand-ins.
        RelicPurchase Price(uint item, uint job) => prices.GetValueOrDefault(item)
            ?? new(item, 0, ExchangeIndex.ScripItem(job < 16 ? 2u : 4u), 0, 0);
        Lines = stages.ToDictionary(pair => pair.Key, pair => new RelicLine(pair.Key,
            Price(pair.Value[0].Previous, pair.Key), pair.Value, pair.Key == 18 ? Price(bait, pair.Key) : null));
        Currencies = Lines.Values.Select(line => line.Base.Currency).Union(prices.Values.Select(offer => offer.Currency)).ToArray();
        reading = L("Couldn’t read the quest names for the tool upgrades.");
        var shopQuests = Lines.Values.Select(line => line.Base.RequiredQuest).Where(id => id != 0);
        var allGates = story.Gates[track.Upgrades[^1]].ToList();
        if (track.Epilogue != 0) allGates.Add(track.Epilogue);
        Quests = allGates.Concat(track.Upgrades).Concat(shopQuests).Distinct().ToDictionary(id => id, id =>
        {
            var quest = quests.GetRow(id);
            // Repeatable quest names start with the journal's private-use icon.
            var name = quest.Name.ExtractText().TrimStart('\uE0BF', ' ');
            return (name, residents.GetRowOrDefault(quest.IssuerStart.RowId)?.Singular.ExtractText()
                ?? excel.GetSheet<EObjName>().GetRowOrDefault(quest.IssuerStart.RowId)?.Singular.ExtractText() ?? "");
        });
    }

    private static Dictionary<uint, RelicPurchase> Prices(ExcelModule excel, IReadOnlyDictionary<uint, uint>? startingTools,
        params uint[] counters)
    {
        var shops = excel.GetSheet<SpecialShop>();
        var result = new Dictionary<uint, RelicPurchase>();
        foreach (var id in counters)
        {
            var shop = shops.GetRow(id);
            for (var index = 0; index < shop.Item.Count; ++index)
            {
                var row = shop.Item[index];
                var gift = row.ReceiveItems[0];
                if (gift.Item.RowId == 0) continue;
                var cost = row.ItemCosts[0];
                var second = row.ReceiveItems[1];
                var price = new RelicScripRow(id, index, shop.UseCurrencyType, gift.Item.RowId,
                    gift.Item.Value.ClassJobCategory.RowId, gift.ReceiveCount, second.Item.RowId, second.ReceiveCount,
                    new(cost.ItemCost.RowId, cost.CurrencyCost, cost.CostType), row.Quest.RowId,
                    ExtraCost: row.ItemCosts.Skip(1).Any(c => c.CurrencyCost != 0),
                    ExtraReward: row.ReceiveItems.Skip(2).Any(g => g.Item.RowId != 0 || g.ReceiveCount != 0));
                if (!price.Valid(startingTools))
                {
                    DebugLog.Write("relics", $"Skipping shop {id} row {index}, item {gift.Item.RowId}, unexpected currency or price ({cost.ItemCost.RowId}, {cost.CurrencyCost})");
                    continue;
                }
                result.TryAdd(price.Item, price.Purchase(ExchangeIndex.ScripItem(price.Cost.Item)));
            }
        }
        return result;
    }

    internal IEnumerable<RelicLine> CurrentLines(IEnumerable<uint> jobs)
    {
        foreach (var job in jobs)
            if (Lines.TryGetValue(job, out var line))
                yield return line;
    }

    // Both are direct SpecialShops on Quinnana, not subpages of an InclusionShop.
    internal ExchangeOffer? BaseExchange(uint job, RelicPurchase? price, GameCatalog catalog)
    {
        if (!Lines.TryGetValue(job, out var line) || !VendorIndex.LoadPositions().TryGetValue(Quinnana, out var where)
            || price == null || price.Shop != (job < 16 ? CrafterShop : GathererShop)
            || line.Base != price) return null;
        var label = Services.Data.GetExcelSheet<SpecialShop>().GetRow(price.Shop).Name.ExtractText().Trim();
        return label.Length == 0 ? null : new ExchangeOffer(price.Item, Quinnana, VendorName, where.Territory, where.Position,
            price.Currency, catalog.ItemNamePlural(price.Currency), price.Cost, price.Shop, 0, -1, 0, [label]) { ExactMenu = true };
    }

    private static IEnumerable<(uint Component, RelicCollectable Source)> Sources(ExcelModule excel, uint id)
    {
        var shop = excel.GetSheet<CollectablesShop>().GetRow(id);
        if (shop.RewardType != 2) throw new InvalidDataException(L($"Shop {id} no longer gives items for collectables."));
        var rows = excel.GetSubrowSheet<CollectablesShopItem>();
        var rewards = excel.GetSheet<CollectablesShopRewardItem>();
        var result = new List<(uint Component, RelicCollectable Source)>();
        for (var index = 0; index < shop.ShopItems.Count; index++)
        {
            var tab = shop.ShopItems[index];
            if (tab.RowId == 0) continue;
            foreach (var row in rows.GetRow(tab.RowId))
            {
                if (row.Item.RowId == 0) continue;
                var refine = row.CollectablesShopRefine.Value;
                // The generated reference is named for scrips, but reward type 2 indexes the item table.
                var reward = rewards.GetRow(row.CollectablesShopRewardScrip.RowId);
                var rating = new RelicRating(refine.LowCollectability, refine.MidCollectability, refine.HighCollectability,
                    reward.RewardLow, reward.RewardMid, reward.RewardHigh);
                if (rating.Low == 0 || rating.Payout(int.MaxValue) == 0 || reward.Item.RowId == 0)
                    throw new InvalidDataException(L($"Couldn’t verify the reward for collectable {row.Item.RowId}."));
                result.Add((reward.Item.RowId, new(row.Item.RowId, rating, row.RequiredQuest.RowId, Tab: index, Shop: id)));
            }
        }
        return result;
    }

    private static RelicRecipeRow RecipeRow(Recipe recipe)
    {
        var ingredients = new List<Ingredient>();
        for (var i = 0; i < recipe.Ingredient.Count; i++)
            if (recipe.Ingredient[i].RowId != 0 && recipe.AmountIngredient[i] > 0)
                ingredients.Add(new(recipe.Ingredient[i].RowId, recipe.AmountIngredient[i]));
        return new(recipe.RowId, recipe.ItemRequired.RowId, recipe.CraftType.RowId, recipe.AmountResult,
            recipe.IsExpert, ingredients.ToArray());
    }
}
