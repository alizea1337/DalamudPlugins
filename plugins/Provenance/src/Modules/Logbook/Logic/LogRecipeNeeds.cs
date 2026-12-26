using System;
using System.Collections.Generic;
using Provenance.Core.Logic.Catalog;

namespace Provenance.Modules.Logbook.Logic;

/// <summary>One synthesis of each unrecorded notebook recipe, even when other recipes make the same item.</summary>
internal sealed class LogRecipeNeeds(IReadOnlyList<LogEntry> pages)
{
    private readonly Dictionary<uint, RecipeInfo> missing = new();
    private readonly HashSet<uint> completed = new();
    private readonly HashSet<uint> unreadRecipes = new();
    private readonly Dictionary<uint, int> ingredients = new();
    private IReadOnlySet<uint>? counted;
    private int cursor;
    private bool completedPass;

    public bool Ready => completedPass && unreadRecipes.Count == 0;
    public int Revision { get; private set; }
    public IReadOnlyDictionary<uint, int> Ingredients => ingredients;
    public bool IsMissing(uint recipeId) => missing.ContainsKey(recipeId) && Counts(recipeId);
    private bool Counts(uint recipeId) => counted?.Contains(recipeId) != false;

    /// <summary>Only these recipes hold materials back from now on; null counts every missing one again.</summary>
    public void Limit(IReadOnlySet<uint>? recipes)
    {
        if (ReferenceEquals(recipes, counted)) return;
        counted = recipes;
        ingredients.Clear();
        foreach (var recipe in missing.Values) Count(recipe, 1);
        Revision++;
    }

    public void Completed(uint recipeId)
    {
        completed.Add(recipeId);
        unreadRecipes.Remove(recipeId);
        if (missing.Remove(recipeId, out var done)) Count(done, -1);
    }

    /// <summary>Returns true at the end of a pass. An unread completion mark counts as still to do.</summary>
    public bool Scan(Func<uint, RecipeInfo?> recipeById, Func<LogEntry, bool?> recorded, int batch)
    {
        int end = Math.Min(pages.Count, cursor + batch);
        for (; cursor < end; cursor++)
        {
            var page = pages[cursor];
            if (completed.Contains(page.Id)) continue;
            if (recorded(page) == true)
            {
                Completed(page.Id);
                continue;
            }
            if (missing.ContainsKey(page.Id)) continue;
            if (recipeById(page.Id) is not { } recipe || recipe.ItemId != page.ItemId)
            {
                unreadRecipes.Add(page.Id);
                continue;
            }
            unreadRecipes.Remove(page.Id);
            missing.Add(page.Id, recipe);
            Count(recipe, 1);
        }
        if (cursor < pages.Count || pages.Count == 0) return false;
        cursor = 0;
        completedPass = true;
        return true;
    }

    private void Count(RecipeInfo recipe, int sign)
    {
        if (!Counts(recipe.RecipeId)) return;
        foreach (var ingredient in recipe.Ingredients) Add(ingredients, ingredient.ItemId, sign * ingredient.Amount);
        Revision++;
    }

    private static void Add(Dictionary<uint, int> totals, uint itemId, int amount)
    {
        int total = totals.GetValueOrDefault(itemId) + amount;
        if (total == 0) totals.Remove(itemId); else totals[itemId] = total;
    }
}
