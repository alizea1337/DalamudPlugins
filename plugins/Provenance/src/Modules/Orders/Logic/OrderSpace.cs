using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Inventory;

namespace Provenance.Modules.Orders.Logic;

internal sealed class OrderSpace
{
    private int? attemptedAt;
    // Detours in a row that crafted nothing. After two the run leaves space to its ordinary stop.
    private int failures;
    private bool made;
    private int selectedAt;
    private uint? selected;
    private int left;

    public bool Active => selected != null;
    public bool GaveUp => failures >= 2;

    // Measure progress in gathered units, including those already spent on crafts. An unreachable
    // crafting place or a deferred recipe must not send us straight back on the same trip.
    public bool TryStart(IEnumerable<(RecipeInfo Recipe, int Left)> jobs, int free, int reserve, int gathered,
        Func<uint, MaterialStack> stack)
    {
        if (Active || GaveUp || !InventorySpace.NearLimit(free, reserve) || gathered <= attemptedAt) return false;
        // A paused recipe resumes first. Never put its remainder ahead of an ingredient still
        // in the queue, even if an owned copy would be enough to start the first synthesis.
        var queue = jobs.ToList();
        var unmade = queue.Select(j => j.Recipe.ItemId).ToHashSet();
        var seen = new HashSet<uint>();
        foreach (var (recipe, remaining) in queue)
        {
            // A strict HQ job can precede a second job for the same recipe. Respect that split.
            if (!seen.Add(recipe.RecipeId) || recipe.Ingredients.Any(i => unmade.Contains(i.ItemId))) continue;
            var count = InventorySpace.Batch(recipe, remaining, free, reserve, stack);
            if (count == 0) continue;
            selected = recipe.RecipeId;
            left = count;
            made = false;
            selectedAt = gathered;
            return true;
        }
        return false;
    }

    public bool Allows(RecipeInfo recipe) => !Active || selected == recipe.RecipeId && left > 0;
    public bool Confirmed(RecipeInfo recipe)
    {
        if (selected != recipe.RecipeId || left <= 0) return false;
        made = true;
        return --left == 0;
    }

    public void End(bool interrupted = false)
    {
        if (Active && made) failures = 0;
        if (Active && !interrupted)
        {
            attemptedAt = selectedAt;
            if (!made) failures++;
        }
        selected = null;
    }
}
