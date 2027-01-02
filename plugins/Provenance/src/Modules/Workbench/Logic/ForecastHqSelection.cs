using System;
using Provenance.Core.Logic.Catalog;

namespace Provenance.Modules.Workbench.Logic;

internal readonly record struct ForecastMaterial(uint ItemId, int Amount, int Nq, int Hq, bool CanBeHq);

internal static class ForecastHqSelection
{
    internal const int Slots = 6;

    // The notebook has six material rows and two separate crystal rows. Raphael only
    // wants the materials that can be HQ, in the recipe sheet's order, including zeros.
    internal static int[]? Read(RecipeInfo recipe, uint selectedRecipe, uint resultItem, int craftType,
        ReadOnlySpan<ForecastMaterial> materials)
    {
        if (selectedRecipe == 0 || selectedRecipe != recipe.RecipeId || resultItem == 0 || resultItem != recipe.ItemId
            || craftType != (int)recipe.Job || materials.Length is 0 or > Slots
            || recipe.Ingredients.Count is 0 or > Slots + 2) return null;

        Span<uint> ids = stackalloc uint[materials.Length];
        var remaining = 0;
        for (var i = 0; i < materials.Length; i++)
        {
            var slot = materials[i];
            ids[i] = slot.ItemId;
            if (slot == default) continue; // Only completely empty rows count as padding.
            if (slot.ItemId == 0 || ids[..i].Contains(slot.ItemId) || slot.Amount <= 0
                || slot.Hq < 0 || slot.Hq > slot.Amount || slot.Nq != slot.Amount - slot.Hq
                || !slot.CanBeHq && slot.Hq != 0) return null;
            remaining++;
        }
        if (remaining == 0) return null;

        Span<int> hq = stackalloc int[Slots];
        var count = 0;
        foreach (var ingredient in recipe.Ingredients)
        {
            if (Items.IsCrystal(ingredient.ItemId)) continue;
            var index = ids.IndexOf(ingredient.ItemId);
            if (ingredient.ItemId == 0 || index < 0 || materials[index].Amount != ingredient.Amount) return null;
            ids[index] = 0;
            remaining--;
            if (materials[index].CanBeHq) hq[count++] = materials[index].Hq;
        }
        return remaining == 0 ? hq[..count].ToArray() : null;
    }
}
