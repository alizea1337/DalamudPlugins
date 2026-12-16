using System.Collections.Generic;
using System.IO;
using System.Linq;
using static Provenance.Core.Logic.Text.Loc;
using static Provenance.Modules.Relics.Logic.RelicRows;

namespace Provenance.Modules.Relics.Logic;

/// <summary>Join the class's previous tool to its next shop or quest reward and the costs of that reward.</summary>
internal sealed class RelicStageRows(RelicTrack track, IReadOnlyDictionary<uint, RelicPurchase> prices,
    IReadOnlyDictionary<uint, RelicRecipeRow> recipes, ILookup<uint, RelicCollectable> sources,
    IReadOnlyDictionary<uint, RelicBarter> barters)
{
    public RelicStage Augment(int number, RelicShopRow row, RelicToolRow previous, RelicToolRow tool, RelicStage? prior)
    {
        var job = Job(tool.Category);
        if (number is not (1 or 2) || number > track.Augmentations.Count || track.Augmentations[number - 1] != row.Shop
            || job == 0 || previous.Category != tool.Category || row.Item != tool.Item || !row.SingleReward
            || tool.Level != (number == 1 ? 455 : 475) || previous.Level != (number == 1 ? 440 : 455)
            || (number == 1 ? prior != null || prices.GetValueOrDefault(previous.Item)?.Shop != Prototypes
                : prior?.Number != 1 || prior.Tool != previous.Item)
            || row.Costs.Length != (job is 16 or 17 ? 3 : 2) || row.Costs[0] != new RelicCostRow(previous.Item, 1))
            throw new InvalidDataException(L($"Couldn’t verify the tool upgrade in shop {row.Shop}, row {row.Index}."));

        var components = new List<RelicComponent>();
        foreach (var cost in row.Costs.Skip(1))
        {
            if (cost.Item == 0 || cost.Count is 0 or > 999 || cost.Collectability != 0 || cost.Type != (job < 16 ? 1 : 0))
                throw new InvalidDataException(L($"Check the materials and quality required in shop {row.Shop}, row {row.Index}."));
            components.Add(new(cost.Item, (int)cost.Count, [], cost.Type == 1,
                job < 16 ? Craft(cost.Item, previous.Item, job) : null));
        }
        return track.Stage(job, number, previous.Item, tool.Item, tool.Level, components) with { Row = row.Index };
    }

    public RelicStage Upgrade(RelicQuestRow quest, uint[] gates, RelicRewardRow row, RelicStage? prior)
    {
        var job = Job(row.Category);
        var number = (prior?.Number ?? 0) + 1;
        if (job == 0 || row.Previous.Category != row.Category || row.Tool.Category != row.Category
            || row.Previous.Item == 0 || row.Tool.Item == 0 || row.Required != 1 || row.Received != 1
            || number > track.Steps.Count || track.Steps[number - 1].Quest != quest.Id
            || prior != null && prior.Tool != row.Previous.Item || row.Costs.All(c => c.Item == 0))
            throw new InvalidDataException(L($"Couldn’t verify the tool pair for quest {quest.Id}, class {job}."));
        var sky = track.Series == RelicSeries.Skysteel;
        var components = new List<RelicComponent>();
        for (var i = 0; i < row.Costs.Length; ++i)
        {
            var cost = row.Costs[i];
            if (cost.Item == 0 && (!sky || cost.Count == 0)) continue;
            var options = sources[cost.Item].ToArray();
            var barter = barters.GetValueOrDefault(cost.Item);
            // Skysteel counts populated costs. Splendorous uses the original slot even after an empty one.
            var slot = sky ? components.Count : i;
            var direct = job is 16 or 17 && slot == 1 && (!sky || quest.Id != track.Upgrades[^1]);
            if (cost.Item == 0 || cost.Count is 0 or > int.MaxValue || job < 16 && options.Length != 1
                || (direct ? 1 : 0) + (barter != null ? 1 : 0) + (options.Length > 0 ? 1 : 0) != 1)
                throw new InvalidDataException(L($"Couldn’t verify how to obtain component {cost.Item} for quest {quest.Id}."));
            if (job < 16)
                options[0] = options[0] with { Recipe = Craft(options[0].Item, row.Previous.Item, job) };
            components.Add(new(cost.Item, (int)cost.Count, options, Barter: barter));
        }
        return track.Stage(job, number, row.Previous.Item, row.Tool.Item, row.Tool.Level, components, quest.End, gates);
    }

    private RelicRecipe Craft(uint result, uint previous, uint job)
    {
        if (!recipes.TryGetValue(result, out var recipe) || recipe.Tool != previous || recipe.CraftType + 8 != job || recipe.Yield != 1)
            throw new InvalidDataException(L($"Couldn’t verify the recipe and required tool for item {result}."));
        var offers = recipe.Ingredients.Select(i => prices.GetValueOrDefault(i.ItemId)).OfType<RelicPurchase>().ToArray();
        if (offers.Length > 1) throw new InvalidDataException(L($"Couldn’t verify the material price for recipe {recipe.Id}."));
        return new(recipe.Id, recipe.Expert, recipe.Ingredients, offers.FirstOrDefault());
    }
}
