using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Orders;
using Provenance.Core.Logic.Planning;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Workbench.Logic;

/// <summary>Something the bags lack for the crafts: how many more, and why the run can't make it (null: not in the bags).</summary>
public sealed record BagShortfall(uint ItemId, int Missing, string? Reason);

/// <summary>One of the recipe's materials: what a craft takes, what the bags hold, and how many the plan crafts first.</summary>
public readonly record struct BagMaterial(uint ItemId, int PerCraft, int InBags, int CraftedFirst);

/// <summary>A number of crafts of one recipe from the bags: the plan (its crafts in order, ingredients first) and what the bags lack for it.</summary>
public sealed record BagPlan(RecipeInfo Recipe, int Crafts, Plan Plan, IReadOnlyList<BagShortfall> Short)
{
    /// <summary>The bags hold everything for it.</summary>
    public bool Fits => Short.Count == 0;
}

/// <summary>
/// The Crafter page's crafts: one recipe (the one open in the game's crafting log) made a number of times from what's in
/// the bags, nothing else. Intermediate parts are crafted from the bags too; anything the plan would gather, buy, fetch
/// from a retainer or have the player get is short, and so is a master book still to read. Planned with the core's
/// planner. Pure.
/// </summary>
public static class BagCrafts
{
    /// <summary>The most crafts a plan is worked out for.</summary>
    public const int Limit = 9999;

    /// <summary>
    /// <paramref name="crafts"/> syntheses of exactly <paramref name="recipe"/>, its materials from <paramref name="bags"/>:
    /// the item's own stock isn't counted (the player asked for that many crafts), and another recipe for the same item is
    /// never taken instead.
    /// </summary>
    public static BagPlan For(RecipeInfo recipe, int crafts, IGameCatalog catalog, IReadOnlyDictionary<uint, int> bags, PlannerOptions options)
    {
        crafts = Math.Clamp(crafts, 1, Limit);
        var order = new Order();
        order.Add(recipe.ItemId, crafts * Math.Max(1, recipe.Yield), recipe.RecipeId, hq: false);
        var blocker = options.RecipeBlocker;
        var exact = options with
        {
            CountOwnedTargets = false,
            TargetGained = null,
            OwnedForTarget = null,
            TimedGatheringCharacter = 0,
            HqOwned = null,
            FishBaits = null,
            FallbackBait = 0,
            RecipeBlocker = r => r.ItemId == recipe.ItemId && r.RecipeId != recipe.RecipeId ? OtherRecipe : blocker?.Invoke(r),
        };
        var plan = Planner.Build(order, catalog, bags, exact);
        var shortfalls = new List<BagShortfall>();
        foreach (var line in plan.Lines)
        {
            if (line.Supply == Supply.Learn)
                shortfalls.Add(new BagShortfall(line.ItemId, 1, line.Remaining > 0 ? line.ManualReason : L("Read it first: it's in your bags")));
            else if (line.ItemId == recipe.ItemId && line.Recipe?.RecipeId != recipe.RecipeId)
                // The open recipe can't be used: its own reason, never that of the recipe the planner looked at instead.
                shortfalls.Add(new BagShortfall(line.ItemId, crafts, blocker?.Invoke(recipe) ?? (line.ManualReason is OtherRecipe ? null : line.ManualReason)));
            else if (line.Supply != Supply.Craft && line.Remaining > 0)
                shortfalls.Add(new BagShortfall(line.ItemId, line.Remaining, line.ManualReason));
        }
        return new BagPlan(recipe, crafts, plan, shortfalls);
    }

    private const string OtherRecipe = "another recipe";

    /// <summary>
    /// The recipe's own materials in its order: what one craft takes, how many the bags hold, and how many of it the plan
    /// crafts first (an intermediate part, from the bags' materials).
    /// </summary>
    public static IReadOnlyList<BagMaterial> Materials(BagPlan plan, IReadOnlyDictionary<uint, int> bags)
        => plan.Recipe.Ingredients.Select(i => new BagMaterial(i.ItemId, i.Amount, Math.Max(0, bags.GetValueOrDefault(i.ItemId)),
            plan.Plan[i.ItemId] is { Supply: Supply.Craft } line ? line.Produced : 0)).ToList();

    /// <summary>The most crafts of the recipe the bags allow (0: not even one), up to <see cref="Limit"/>.</summary>
    public static int Most(RecipeInfo recipe, IGameCatalog catalog, IReadOnlyDictionary<uint, int> bags, PlannerOptions options)
    {
        bool Fits(int n) => For(recipe, n, catalog, bags, options).Fits;
        if (!Fits(1)) return 0;
        // Doubling until it no longer fits, then halving the gap: more crafts never need fewer materials.
        var good = 1;
        var bad = 2;
        while (bad < Limit && Fits(bad)) { good = bad; bad *= 2; }
        if (bad >= Limit)
        {
            if (Fits(Limit)) return Limit;
            bad = Limit;
        }
        while (bad - good > 1)
        {
            var mid = good + (bad - good) / 2;
            if (Fits(mid)) good = mid;
            else bad = mid;
        }
        return good;
    }
}
