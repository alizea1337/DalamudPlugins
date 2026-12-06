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
    /// Every item the recipe's crafts could take from the bags: its materials, and theirs under any recipe for a part, all
    /// the way down. A change in the bags to anything else can't change what the bags allow.
    /// </summary>
    public static IReadOnlySet<uint> TreeItems(RecipeInfo recipe, IGameCatalog catalog)
    {
        var items = new HashSet<uint>();
        var open = new Stack<RecipeInfo>();
        open.Push(recipe);
        var visited = new HashSet<uint> { recipe.RecipeId };
        while (open.Count > 0)
            foreach (var ingredient in open.Pop().Ingredients)
            {
                if (!items.Add(ingredient.ItemId)) continue;
                foreach (var part in catalog.RecipesFor(ingredient.ItemId))
                    if (visited.Add(part.RecipeId)) open.Push(part);
            }
        return items;
    }

    /// <summary>
    /// The recipe's own materials in its order: what one craft takes, how many the bags hold, and how many of it the plan
    /// crafts first (an intermediate part, from the bags' materials).
    /// </summary>
    public static IReadOnlyList<BagMaterial> Materials(BagPlan plan, IReadOnlyDictionary<uint, int> bags)
        => plan.Recipe.Ingredients.Select(i => new BagMaterial(i.ItemId, i.Amount, Math.Max(0, bags.GetValueOrDefault(i.ItemId)),
            plan.Plan[i.ItemId] is { Supply: Supply.Craft } line ? line.Produced : 0)).ToList();

    /// <summary>The most crafts of the recipe the bags allow (0: not even one), up to <see cref="Limit"/>.</summary>
    /// <param name="lastAnswer">
    /// The answer before the bags last changed (0: none): the search starts there, so a craft or two more or less in the
    /// bags costs two or three plans instead of a full search.
    /// </param>
    public static int Most(RecipeInfo recipe, IGameCatalog catalog, IReadOnlyDictionary<uint, int> bags, PlannerOptions options, int lastAnswer = 0)
    {
        bool Fits(int n) => For(recipe, n, catalog, bags, options).Fits;
        // Known: good fits (0 always does), bad doesn't (Limit + 1 never counts). More crafts never need fewer materials.
        int good, bad;
        var start = Math.Clamp(lastAnswer, 1, Limit);
        if (Fits(start))
        {
            if (start == Limit) return Limit;
            good = start;
            // Up from there, doubling the step until it no longer fits.
            var step = 1;
            while (true)
            {
                var next = Math.Min(Limit, good + step);
                if (!Fits(next)) { bad = next; break; }
                good = next;
                if (good == Limit) return Limit;
                step *= 2;
            }
        }
        else
        {
            bad = start;
            good = 0;
            // Down from there, halving until it fits (or nothing does).
            while (bad > 1)
            {
                var next = Math.Max(1, bad / 2);
                if (Fits(next)) { good = next; break; }
                bad = next;
            }
            if (good == 0) return 0;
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
