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

namespace Provenance.Modules.Relics.Data;

/// <summary>
/// Splendorous through Lodestar. The repeatable quests point at class-specific rewards, whose costs include
/// the actual predecessor. Join on item ids throughout, never localised names or the order of shop tabs.
/// </summary>
internal sealed class RelicCatalogue
{
    public const uint Introduction = RelicProgress.Introduction;
    public const uint Quinnana = 1045069;
    public const uint TradeGoods = 3866631;
    private const uint CrafterShop = 1770637, GathererShop = 1770638, SelectBaitBall = 38808;

    public uint Coffer { get; }
    public string QuinnanaName { get; }
    public string TradeName { get; }
    public IReadOnlyDictionary<uint, (string Name, string Giver)> Quests { get; }
    public IReadOnlyDictionary<uint, RelicLine> Lines { get; }

    public static RelicCatalogue Read() => new(Services.Data.Excel);

    internal RelicCatalogue(ExcelModule excel)
    {
        var quests = excel.GetSheet<Quest>();
        var rewards = excel.GetSubrowSheet<QuestClassJobReward>();
        var items = excel.GetSheet<Item>();
        var counter = excel.GetSheet<ENpcBase>().GetRow(Quinnana);
        var shops = counter.ENpcData.Select(entry => entry.RowId).ToHashSet();
        if (!shops.IsSupersetOf([TradeGoods, CrafterShop, GathererShop]))
            throw new InvalidDataException("Quinnana's tool exchanges changed.");
        var prices = Prices(excel);
        var sources = Sources(excel);
        TradeName = excel.GetSheet<CollectablesShop>().GetRow(TradeGoods).Name.ExtractText();
        var results = sources.SelectMany(group => group).Select(source => source.Item).ToHashSet();
        var recipes = excel.GetSheet<Recipe>().Where(r => results.Contains(r.ItemResult.RowId))
            .ToDictionary(r => r.ItemResult.RowId);

        var intro = quests.GetRow(Introduction);
        Coffer = intro.Reward[0].RowId;
        if (!RelicProgress.IsCofferReward(intro.IsRepeatable, intro.ItemRewardType, Coffer))
            throw new InvalidDataException("The Splendorous Coffer reward changed.");
        var gates = intro.PreviousQuest.Select(q => q.RowId).Where(id => id != 0).Append(Introduction).ToList();
        var stages = new Dictionary<uint, List<RelicStage>>();
        var previousQuest = Introduction;
        foreach (var id in RelicProgress.SplendorousQuests)
        {
            var quest = quests.GetRow(id);
            if (!quest.IsRepeatable || quest.ItemRewardType != 6 || quest.TargetEnd.RowId == 0)
                throw new InvalidDataException($"Missing class rewards for tool quest {id}.");
            // Walk back to the preceding upgrade. The intermediate quests are one-time story gates.
            var story = new Stack<uint>();
            for (var gate = quest.PreviousQuest[0].RowId; gate != previousQuest; gate = quests.GetRow(gate).PreviousQuest[0].RowId)
            {
                if (gate == 0 || story.Contains(gate) || quests.GetRow(gate).IsRepeatable)
                    throw new InvalidDataException($"Broken story chain before tool quest {id}.");
                story.Push(gate);
            }
            gates.AddRange(story);
            previousQuest = id;

            // Reward[0] is a QuestClassJobReward group for reward type 6, not an Item row.
            foreach (var row in rewards.GetRow(quest.Reward[0].RowId))
            {
                // These are the single-class categories 9..19 for ClassJob 8..18.
                var job = row.ClassJobCategory.RowId - 1;
                var previous = items.GetRow(row.RequiredItem[0].RowId);
                var tool = items.GetRow(row.RewardItem[0].RowId);
                if (job is < 8 or > 18 || previous.ClassJobCategory.RowId != job + 1 || tool.ClassJobCategory.RowId != job + 1
                    || row.RequiredAmount[0] != 1 || row.RewardAmount[0] != 1)
                    throw new InvalidDataException($"Unexpected tool pair for quest {id}, class {job}.");

                var components = new List<RelicComponent>();
                for (var i = 1; i < row.RequiredItem.Count; ++i)
                {
                    var item = row.RequiredItem[i].RowId;
                    if (item == 0) continue;
                    var options = sources[item].ToArray();
                    // Only the second MIN/BTN cost is gathered directly. A missing conversion is not a direct cost.
                    var direct = job is 16 or 17 && i == 2;
                    if (row.RequiredAmount[i] == 0 || direct != (options.Length == 0))
                        throw new InvalidDataException($"Missing or unexpected conversion for item {item}.");
                    if (job < 16)
                    {
                        var source = options.Single();
                        var recipe = Craft(recipes[source.Item], previous.RowId, job, prices);
                        options[0] = source with { Recipe = recipe };
                    }
                    components.Add(new(item, row.RequiredAmount[i], options));
                }
                if (!stages.TryGetValue(job, out var line)) stages.Add(job, line = []);
                if (components.Count == 0 || line.Count > 0 && line[^1].Tool != previous.RowId)
                    throw new InvalidDataException($"Broken tool chain for quest {id}, class {job}.");
                line.Add(new(line.Count + 1, id, quest.TargetEnd.RowId, previous.RowId, tool.RowId,
                    tool.LevelItem.RowId, gates.ToArray(), components));
            }
        }

        if (stages.Count != 11 || stages.Values.Any(line => line.Count != RelicProgress.SplendorousQuests.Count))
            throw new InvalidDataException("Incomplete Splendorous tool catalogue.");
        var residents = excel.GetSheet<ENpcResident>();
        QuinnanaName = residents.GetRow(Quinnana).Singular.ExtractText();
        // A missing price disables just that purchase. Keep the tool and bait ids for progress and hand-ins.
        RelicPurchase Price(uint item, uint job) => prices.GetValueOrDefault(item)
            ?? new(item, 0, ExchangeIndex.ScripItem(job < 16 ? 2u : 4u), 0, 0);
        Lines = stages.ToDictionary(pair => pair.Key, pair => new RelicLine(pair.Key,
            Price(pair.Value[0].Previous, pair.Key), pair.Value, pair.Key == 18 ? Price(SelectBaitBall, pair.Key) : null));
        var shopQuests = Lines.Values.Select(line => line.Base.RequiredQuest).Where(id => id != 0);
        Quests = gates.Concat(RelicProgress.SplendorousQuests).Concat(shopQuests).Distinct().ToDictionary(id => id, id =>
        {
            var quest = quests.GetRow(id);
            // Repeatable quest names start with the journal's private-use icon.
            var name = quest.Name.ExtractText().TrimStart('\uE0BF', ' ');
            return (name, residents.GetRowOrDefault(quest.IssuerStart.RowId)?.Singular.ExtractText() ?? "");
        });
    }

    private static Dictionary<uint, RelicPurchase> Prices(ExcelModule excel)
    {
        var shops = excel.GetSheet<SpecialShop>();
        var result = new Dictionary<uint, RelicPurchase>();
        foreach (var id in new[] { CrafterShop, GathererShop })
        {
            var shop = shops.GetRow(id);
            for (var index = 0; index < shop.Item.Count; ++index)
            {
                var row = shop.Item[index];
                var gift = row.ReceiveItems[0];
                if (gift.Item.RowId == 0) continue;
                var cost = row.ItemCosts[0];
                if (!RelicPurchase.PurpleScrips(shop.UseCurrencyType, cost.ItemCost.RowId, id == CrafterShop)
                    || gift.ReceiveCount != 1 || cost.CurrencyCost is 0 or > int.MaxValue
                    || row.ReceiveItems.Skip(1).Any(g => g.Item.RowId != 0 || g.ReceiveCount != 0)
                    || row.ItemCosts.Skip(1).Any(c => c.CurrencyCost != 0))
                {
                    DebugLog.Write("relics", $"Skipping shop {id} row {index}, item {gift.Item.RowId}, unexpected currency or price ({cost.ItemCost.RowId}, {cost.CurrencyCost})");
                    continue;
                }
                result.TryAdd(gift.Item.RowId, new(gift.Item.RowId, id, ExchangeIndex.ScripItem(cost.ItemCost.RowId),
                    (int)cost.CurrencyCost, row.Quest.RowId) { Row = index });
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
        return label.Length == 0 ? null : new ExchangeOffer(price.Item, Quinnana, QuinnanaName, where.Territory, where.Position,
            price.Currency, catalog.ItemNamePlural(price.Currency), price.Cost, price.Shop, 0, -1, 0, [label]) { ExactMenu = true };
    }

    private static ILookup<uint, RelicCollectable> Sources(ExcelModule excel)
    {
        var shop = excel.GetSheet<CollectablesShop>().GetRow(TradeGoods);
        if (shop.RewardType != 2) throw new InvalidDataException("Quinnana no longer pays items.");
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
                    throw new InvalidDataException($"Invalid payout for collectable {row.Item.RowId}.");
                result.Add((reward.Item.RowId, new(row.Item.RowId, rating, row.RequiredQuest.RowId, Tab: index)));
            }
        }
        return result.ToLookup(r => r.Component, r => r.Source);
    }

    private static RelicRecipe Craft(Recipe recipe, uint previous, uint job, IReadOnlyDictionary<uint, RelicPurchase> prices)
    {
        if (recipe.ItemRequired.RowId != previous || recipe.CraftType.RowId + 8 != job || recipe.AmountResult != 1)
            throw new InvalidDataException($"Unexpected class or tool for recipe {recipe.RowId}.");
        var ingredients = new List<Ingredient>();
        for (var i = 0; i < recipe.Ingredient.Count; i++)
            if (recipe.Ingredient[i].RowId != 0 && recipe.AmountIngredient[i] > 0)
                ingredients.Add(new(recipe.Ingredient[i].RowId, recipe.AmountIngredient[i]));
        var select = ingredients.Select(i => prices.GetValueOrDefault(i.ItemId)).SingleOrDefault(price => price != null);
        return new(recipe.RowId, recipe.IsExpert, ingredients, select);
    }
}
