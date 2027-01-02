using Provenance.Core.Logic.Catalog;

namespace Provenance.Core.Logic.Planning;

/// <summary>Whether an HQ craft needs its crafted materials in HQ too.</summary>
public static class HqMaterials
{
    /// <summary>
    /// A crafter at level 80 or higher and at least 10 levels above the recipe reaches full quality from NQ materials
    /// (owner, 2026-12-20). Expert recipes and ones that must reach a minimum quality keep HQ materials.
    /// </summary>
    public static bool NqSuffice(RecipeInfo recipe, int crafterLevel)
        => !recipe.Expert && recipe.RequiredQuality == 0 && crafterLevel >= 80 && crafterLevel - recipe.Level >= 10;
}
