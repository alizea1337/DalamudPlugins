using ECommons;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace Provenance.Modules.Workbench.Game;

/// <summary>The game's crafting log as the Crafter page reads it. Framework thread.</summary>
internal static unsafe class CraftingLog
{
    /// <summary>
    /// The recipe selected in the crafting log while it is open and ready, or 0 (closed, still opening, nothing selected).
    /// Its list is read fresh each time: the game rebuilds it when the player changes job or page.
    /// </summary>
    public static uint SelectedRecipe()
    {
        if (!GenericHelpers.TryGetAddonByName<AtkUnitBase>("RecipeNote", out var addon) || !addon->IsVisible || !GenericHelpers.IsAddonReady(addon)) return 0;
        var note = RecipeNote.Instance();
        if (note == null || note->RecipeList == null) return 0;
        var entry = note->RecipeList->SelectedRecipe;
        return entry == null ? 0u : entry->RecipeId;
    }
}
