using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Orders;
using Provenance.Core.Logic.Planning;

namespace Provenance.Modules.Logbook.Logic;

internal sealed class CraftMaterialBudget
{
    private readonly Dictionary<uint, int> held = new(), heldHq = new();
    private readonly Dictionary<uint, RecipeInfo> choices = new();

    public int Needed(uint id) => held.GetValueOrDefault(id);
    public int NeededHq(uint id) => heldHq.GetValueOrDefault(id);

    // Only items with competing recipes can change when a job levels up or the player learns a master book.
    public bool ChoicesMatch(IGameCatalog catalog, PlannerOptions options) =>
        choices.All(pair => Choose(catalog, options, pair.Key).RecipeId == pair.Value.RecipeId);

    private static RecipeInfo Choose(IGameCatalog catalog, PlannerOptions options, uint id) =>
        Planner.PickRecipe(catalog, options, id).Recipe ??
        catalog.RecipesFor(id).OrderBy(r => r.Level).ThenBy(r => r.RecipeId).First();

    public static CraftMaterialBudget? Build(IGameCatalog catalog, LogRecipeNeeds book, Order order, Dictionary<uint, int> bags,
        Dictionary<uint, int> hq, PlannerOptions options, Func<uint, RecipeInfo?>? exactRecipe = null)
    {
        if (!book.Ready) return null;
        var result = new CraftMaterialBudget();
        var availableHq = new Dictionary<uint, int>(hq);
        var produced = new Dictionary<uint, int>();
        var producedHq = new Dictionary<uint, int>();
        var path = new HashSet<uint>();
        var creditedFirstCrafts = new HashSet<uint>();
        bool valid = true;
        bool notebook = false;

        // The player can start the queued order before the next first craft. Reserve its materials first.
        // HQ demands have first claim on HQ stock; ordinary demands may use either quality.
        foreach (var line in order.Lines.OrderByDescending(l => l.Hq))
        {
            if (line.ItemId == 0 || line.Quantity <= 0) continue;
            var recipe = line.RecipeId == 0 ? RecipeFor(line.ItemId) : (exactRecipe ?? catalog.Recipe)(line.RecipeId);
            if (line.RecipeId != 0 && recipe?.ItemId != line.ItemId) return null;
            Request(line.ItemId, line.Quantity, recipe, line.Hq, options.CountOwnedTargets, useSurplus: line.RecipeId == 0);
        }

        // Every missing recipe gets one synthesis irrespective of what's in the bags.
        notebook = true;
        foreach (var (id, count) in book.Ingredients)
            Request(id, count, RecipeFor(id), false, true);
        return valid ? result : null;

        RecipeInfo? RecipeFor(uint id)
        {
            var recipes = catalog.RecipesFor(id);
            if (recipes.Count <= 1) return recipes.Count == 0 ? null : recipes[0];
            if (!result.choices.TryGetValue(id, out var chosen)) result.choices[id] = chosen = Choose(catalog, options, id);
            return chosen;
        }

        void Request(uint id, int quantity, RecipeInfo? recipe, bool wantHq, bool useStock, bool useSurplus = true)
        {
            bool requireHq = wantHq && recipe?.CanHq == true;
            if (useStock)
            {
                int all = bags.GetValueOrDefault(id) - result.Needed(id);
                int high = availableHq.GetValueOrDefault(id);
                int taken = Math.Min(quantity, requireHq ? high : all);
                if (taken > 0)
                {
                    Credit(result.held, id, taken);
                    if (requireHq) Credit(result.heldHq, id, taken);
                    // Spend normal stock first on normal demands.
                    availableHq[id] = high - (requireHq ? taken : Math.Max(0, taken - (all - high)));
                    quantity -= taken;
                }
            }
            if (quantity == 0) return;
            if (useSurplus)
            {
                // This exact synthesis is already funded in the notebook's ingredient totals. A locked
                // alternative for the same item cannot displace materials needed for a usable recipe.
                if (notebook && recipe != null && book.IsMissing(recipe.RecipeId) && creditedFirstCrafts.Add(recipe.RecipeId))
                    Credit(produced, id, recipe.Yield);
                if (!requireHq) quantity -= Take(produced, id, quantity);
                quantity -= Take(producedHq, id, quantity);
            }
            if (quantity == 0 || recipe == null) return;
            if (recipe.Yield <= 0 || !path.Add(id)) { valid = false; return; }
            long crafts = (quantity + (long)recipe.Yield - 1) / recipe.Yield;
            foreach (var ingredient in recipe.Ingredients)
            {
                int count = (int)Math.Min(int.MaxValue, crafts * ingredient.Amount);
                Request(ingredient.ItemId, count, RecipeFor(ingredient.ItemId), requireHq, true);
            }
            path.Remove(id);
            Credit(requireHq ? producedHq : produced, id, (int)(crafts * recipe.Yield - quantity));
        }
    }

    private static int Take(Dictionary<uint, int> counts, uint id, int wanted)
    {
        int have = counts.GetValueOrDefault(id);
        int taken = Math.Min(wanted, have);
        if (taken > 0) counts[id] = have - taken;
        return taken;
    }

    private static void Credit(Dictionary<uint, int> counts, uint id, int amount)
    {
        if (amount > 0) counts[id] = (int)Math.Min(int.MaxValue, (long)counts.GetValueOrDefault(id) + amount);
    }
}
