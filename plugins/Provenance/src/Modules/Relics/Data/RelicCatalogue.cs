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

internal sealed class RelicCatalogues
{
    private readonly Dictionary<RelicSeries, RelicCatalogue> lines = new();

    public static RelicCatalogues Read()
    {
        var result = new RelicCatalogues();
        foreach (var track in RelicTrack.All)
        {
            try { result.lines.Add(track.Series, new RelicCatalogue(Services.Data.Excel, track)); }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                DebugLog.Write("relics", $"{track.Series} unavailable: {error.GetType().Name}: {error.Message}");
            }
        }
        return result;
    }

    public RelicCatalogue? For(RelicSeries series) => lines.GetValueOrDefault(series);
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
    private const uint CrafterShop = 1770637, GathererShop = 1770638, SelectBaitBall = 38808;

    public uint Coffer { get; }
    public string VendorName => Vendors[Track.Vendor];
    public IReadOnlyDictionary<uint, string> Vendors { get; }
    public IReadOnlyDictionary<uint, string> Menus { get; }
    public IReadOnlySet<uint> HighQuality { get; }
    public IReadOnlySet<uint> Inspected { get; }
    public IReadOnlyDictionary<uint, (string Name, string Giver)> Quests { get; }
    public IReadOnlyDictionary<uint, RelicLine> Lines { get; }

    internal RelicCatalogue(ExcelModule excel, RelicTrack track)
    {
        Track = track;
        var sky = track.Series == RelicSeries.Skysteel;
        var quests = excel.GetSheet<Quest>();
        var rewards = excel.GetSubrowSheet<QuestClassJobReward>();
        var items = excel.GetSheet<Item>();
        var residents = excel.GetSheet<ENpcResident>();
        var shops = sky ? new[] { Crafting, Delicate } : new[] { TradeGoods };
        var menus = shops.ToDictionary(id => id, id => excel.GetSheet<CollectablesShop>().GetRow(id).Name.ExtractText());
        var vendors = sky ? new[] { track.Vendor, RelicTrack.Spanner } : new[] { track.Vendor };
        Vendors = vendors.ToDictionary(id => id, id => residents.GetRow(id).Singular.ExtractText());
        var bait = SelectBaitBall;
        var prices = sky ? GilPrices(excel, out bait) : Prices(excel, CrafterShop, GathererShop);
        var barters = sky ? Barters(excel) : new Dictionary<uint, RelicBarter>();
        var sources = shops.SelectMany(shop => Sources(excel, shop)).ToLookup(r => r.Component, r => r.Source);
        var results = sources.SelectMany(group => group).Select(source => source.Item).ToHashSet();
        if (sky)
        {
            CheckCounter(excel, track.Vendor, [.. track.Augmentations, Gathering, Crafting, Prototypes, Supplies]);
            CheckCounter(excel, RelicTrack.Spanner, Delicate, Inconceivable);
            menus[Prototypes] = excel.GetSheet<GilShop>().GetRow(Prototypes).Name.ExtractText();
            foreach (var id in track.Augmentations.Append(Gathering).Append(Inconceivable))
            {
                var shop = excel.GetSheet<SpecialShop>().GetRow(id);
                menus[id] = shop.Name.ExtractText();
                foreach (var row in shop.Item)
                    foreach (var cost in row.ItemCosts)
                        if (cost.CostType == 1) results.Add(cost.ItemCost.RowId);
            }
        }
        else CheckCounter(excel, Quinnana, TradeGoods, CrafterShop, GathererShop);
        Menus = menus;
        Inspected = sky ? excel.GetSheet<HWDGathererInspection>().Where(c => c.RowId is 1 or 2)
            .SelectMany(c => c.HWDGathererInspectionData).Where(e => e.AmountRequired > 0 && e.ItemReceived.RowId != 0)
            .Select(e => e.ItemReceived.RowId).ToHashSet() : new HashSet<uint>();
        var recipes = excel.GetSheet<Recipe>().Where(r => results.Contains(r.ItemResult.RowId))
            .ToDictionary(r => r.ItemResult.RowId);

        var intro = quests.GetRow(track.Introduction);
        Coffer = intro.Reward[0].RowId;
        if (sky ? intro.IsRepeatable || intro.ItemRewardType != 1 || Coffer != 29679
            : !RelicProgress.IsCofferReward(intro.IsRepeatable, intro.ItemRewardType, Coffer))
            throw new InvalidDataException("The coffer reward changed.");
        var gates = intro.PreviousQuest.Select(q => q.RowId).Where(id => id != 0).Append(track.Introduction).ToList();
        var stages = new Dictionary<uint, List<RelicStage>>();
        if (sky)
        {
            gates.Insert(0, quests.GetRow(gates.Single(id => id != track.Introduction)).PreviousQuest[0].RowId);
            ReadAugmentations(excel, stages, prices, recipes);
        }
        var previousQuest = track.Introduction;
        foreach (var id in track.Upgrades)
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
                    var barter = barters.GetValueOrDefault(item);
                    var direct = job is 16 or 17 && i == 2 && (!sky || id != track.Upgrades[^1]);
                    if (row.RequiredAmount[i] == 0 || (direct ? 1 : 0) + (barter != null ? 1 : 0) + (options.Length > 0 ? 1 : 0) != 1)
                        throw new InvalidDataException($"Missing or unexpected conversion for item {item}.");
                    if (job < 16)
                    {
                        var source = options.Single();
                        var recipe = Craft(recipes[source.Item], previous.RowId, job, prices);
                        options[0] = source with { Recipe = recipe };
                    }
                    components.Add(new(item, row.RequiredAmount[i], options, Barter: barter));
                }
                if (!stages.TryGetValue(job, out var line)) stages.Add(job, line = []);
                if (components.Count == 0 || line.Count > 0 && line[^1].Tool != previous.RowId)
                    throw new InvalidDataException($"Broken tool chain for quest {id}, class {job}.");
                var stage = track.Stage(job, line.Count + 1, previous.RowId, tool.RowId, tool.LevelItem.RowId, components,
                    quest.TargetEnd.RowId, gates.ToArray());
                if (stage.Npc != quest.TargetEnd.RowId || stage.Quest != id || !stage.StoryGates.SequenceEqual(gates))
                    throw new InvalidDataException($"Unexpected quest chain for {id}.");
                line.Add(stage);
            }
        }

        if (stages.Count != 11 || stages.Values.Any(line => line.Count != track.Steps.Count))
            throw new InvalidDataException("Incomplete tool catalogue.");
        HighQuality = stages.Values.SelectMany(line => line).SelectMany(s => s.Components).Where(c => c.Hq).Select(c => c.Item).ToHashSet();
        // A missing price disables just that purchase. Keep the tool and bait ids for progress and hand-ins.
        RelicPurchase Price(uint item, uint job) => prices.GetValueOrDefault(item)
            ?? new(item, 0, ExchangeIndex.ScripItem(job < 16 ? 2u : 4u), 0, 0);
        Lines = stages.ToDictionary(pair => pair.Key, pair => new RelicLine(pair.Key,
            Price(pair.Value[0].Previous, pair.Key), pair.Value, pair.Key == 18 ? Price(bait, pair.Key) : null));
        var shopQuests = Lines.Values.Select(line => line.Base.RequiredQuest).Where(id => id != 0);
        if (track.Epilogue != 0) gates.Add(track.Epilogue);
        Quests = gates.Concat(track.Upgrades).Concat(shopQuests).Distinct().ToDictionary(id => id, id =>
        {
            var quest = quests.GetRow(id);
            // Repeatable quest names start with the journal's private-use icon.
            var name = quest.Name.ExtractText().TrimStart('\uE0BF', ' ');
            return (name, residents.GetRowOrDefault(quest.IssuerStart.RowId)?.Singular.ExtractText()
                ?? excel.GetSheet<EObjName>().GetRowOrDefault(quest.IssuerStart.RowId)?.Singular.ExtractText() ?? "");
        });
    }

    private static Dictionary<uint, RelicPurchase> Prices(ExcelModule excel, params uint[] counters)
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
                var purple = id == Materials
                    ? shop.UseCurrencyType == 16 && cost.ItemCost.RowId == 2 && cost.CostType == 3
                    : RelicPurchase.PurpleScrips(shop.UseCurrencyType, cost.ItemCost.RowId, id == CrafterShop);
                if (!purple
                    || gift.ReceiveCount != 1 || cost.CurrencyCost is 0 or > int.MaxValue
                    || row.ReceiveItems.Skip(1).Any(g => !RelicPurchase.EmptyReward(g.Item.RowId, g.ReceiveCount))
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
        return label.Length == 0 ? null : new ExchangeOffer(price.Item, Quinnana, VendorName, where.Territory, where.Position,
            price.Currency, catalog.ItemNamePlural(price.Currency), price.Cost, price.Shop, 0, -1, 0, [label]) { ExactMenu = true };
    }

    private static IEnumerable<(uint Component, RelicCollectable Source)> Sources(ExcelModule excel, uint id)
    {
        var shop = excel.GetSheet<CollectablesShop>().GetRow(id);
        if (shop.RewardType != 2) throw new InvalidDataException("The exchange no longer pays items.");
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
                result.Add((reward.Item.RowId, new(row.Item.RowId, rating, row.RequiredQuest.RowId, Tab: index, Shop: id)));
            }
        }
        return result;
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
