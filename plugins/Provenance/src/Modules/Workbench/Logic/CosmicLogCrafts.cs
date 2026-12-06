using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Catalog;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Workbench.Logic;

/// <summary>The game's two crafting logs share one selected recipe; the Crafter page reads it while either is open.</summary>
public static class CraftingLogs
{
    /// <param name="normalOpen">The crafting log ("RecipeNote") is open and ready.</param>
    /// <param name="cosmicOpen">The Cosmic crafting log ("WKSRecipeNotebook") is open and ready.</param>
    /// <param name="selected">The recipe the logs have selected.</param>
    /// <returns>The recipe open in a log, 0 when neither is open.</returns>
    public static uint Open(bool normalOpen, bool cosmicOpen, uint selected) => normalOpen || cosmicOpen ? selected : 0;
}

/// <summary>
/// A recipe from the Cosmic crafting log on the Crafter page: crafted from what the bags and the Cosmopouch hold (the
/// game takes it from both), the recipe alone with no parts made first, and only while its mission is under way (the
/// Cosmic crafting log opens on nothing else). The planner doesn't know these recipes, so this counts on its own. Pure.
/// </summary>
public static class CosmicLogCrafts
{
    /// <summary>The most crafts the materials held allow (0: not even one), up to <see cref="BagCrafts.Limit"/>.</summary>
    /// <param name="held">How many of an item the bags and the Cosmopouch hold together.</param>
    public static int Most(RecipeInfo recipe, Func<uint, int> held)
    {
        if (recipe.Ingredients.Count == 0) return 0;
        long most = BagCrafts.Limit;
        foreach (var i in recipe.Ingredients)
            most = Math.Min(most, Math.Max(0, held(i.ItemId)) / Math.Max(1, i.Amount));
        return (int)most;
    }

    /// <summary>What the materials held lack for <paramref name="crafts"/> crafts, material by material.</summary>
    public static IReadOnlyList<BagShortfall> Short(RecipeInfo recipe, int crafts, Func<uint, int> held)
        => recipe.Ingredients
            .Select(i => (i.ItemId, Missing: (long)i.Amount * Math.Max(1, crafts) - Math.Max(0, held(i.ItemId))))
            .Where(x => x.Missing > 0)
            .Select(x => new BagShortfall(x.ItemId, (int)Math.Min(int.MaxValue, x.Missing), null))
            .ToList();

    /// <summary>The recipe's materials in its order: what a craft takes and how many are held (nothing is crafted first).</summary>
    public static IReadOnlyList<BagMaterial> Materials(RecipeInfo recipe, Func<uint, int> held)
        => recipe.Ingredients.Select(i => new BagMaterial(i.ItemId, i.Amount, Math.Max(0, held(i.ItemId)), 0)).ToList();

    /// <summary>
    /// Why the recipe can't be crafted now, or null: the game opens a Cosmic recipe only during the mission it belongs to.
    /// </summary>
    /// <param name="activeMission">The mission under way (WKSMissionUnit row), 0 for none.</param>
    /// <param name="missionRecipes">The recipes of the mission under way.</param>
    public static string? MissionBlocker(uint activeMission, IReadOnlyCollection<uint> missionRecipes, uint recipe)
    {
        if (activeMission == 0) return L("Cosmic recipes can only be crafted while their mission is under way. Take the mission, then start.");
        if (!missionRecipes.Contains(recipe)) return L("This recipe belongs to another mission than the one under way.");
        return null;
    }

    /// <summary>A crafted collectable's collectability: a tenth of its quality.</summary>
    public static int Collectability(int quality) => Math.Max(0, quality) / 10;
}
