using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Catalog;

namespace Provenance.Core.Logic.Crafting;

/// <summary>Remembers unavailable gearsets and recipes during a gathering window or the order's final crafting pass.</summary>
internal sealed class CraftAvailability
{
    private enum Phase { InOrder, BetweenWindows, FinalOrder }

    private readonly Dictionary<(Job Job, uint? RecipeId), string> blocked = new();
    private readonly HashSet<uint> blockedOutputs = new();
    private Phase phase;

    public bool BetweenWindows => phase == Phase.BetweenWindows;
    public bool CheckMaterialsBeforeSetup(bool usingItem, bool solving) => BetweenWindows && !usingItem && !solving;
    public bool ReadyRecipesOnly => BetweenWindows || blocked.Count > 0;
    public string? BlockedReason => blocked.Count == 0 ? null : string.Join(" ", blocked.Values);
    private bool Blocked(RecipeInfo recipe) => blocked.ContainsKey((recipe.Job, null)) || blocked.ContainsKey((recipe.Job, recipe.RecipeId));
    public bool CanTry(RecipeInfo recipe) => !Blocked(recipe)
        && (blockedOutputs.Count == 0 || !recipe.Ingredients.Any(i => blockedOutputs.Contains(i.ItemId)));

    public void Begin(bool betweenWindows)
    {
        phase = betweenWindows ? Phase.BetweenWindows : Phase.InOrder;
        RetryDeferred();
    }

    public bool Defer(RecipeInfo recipe, string reason, IEnumerable<RecipeInfo> remaining, bool onlyThisRecipe = false)
    {
        if (phase == Phase.InOrder) return false;
        blocked[(recipe.Job, onlyThisRecipe ? recipe.RecipeId : null)] = reason;
        // A later recipe must not spend an owned copy of something the order still intends to make.
        // Work from the remaining recipes, including partly finished batches, in any queue order.
        var recipes = remaining.ToArray();
        var uses = recipes.SelectMany(r => r.Ingredients, (r, ingredient) => (Input: ingredient.ItemId, Output: r.ItemId))
            .ToLookup(link => link.Input, link => link.Output);
        var owed = new Queue<uint>(recipes.Where(Blocked).Select(r => r.ItemId));
        blockedOutputs.Clear();
        while (owed.TryDequeue(out var item))
            if (blockedOutputs.Add(item))
                foreach (var output in uses[item]) owed.Enqueue(output);
        return true;
    }

    public void RetryDeferred()
    {
        blocked.Clear();
        blockedOutputs.Clear();
    }

    public void FinalPass()
    {
        if (phase == Phase.FinalOrder) return;
        phase = Phase.FinalOrder;
        RetryDeferred();
    }
}
