using System;
using Dalamud.Game.ClientState.Conditions;
using ECommons;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Provenance.Core.Game;
using Provenance.Core.Logic.Catalog;
using Provenance.Modules.Workbench.Logic;
using Item = Lumina.Excel.Sheets.Item;

namespace Provenance.Modules.Workbench.Game;

internal static unsafe class ForecastIngredients
{
    /// <summary>Selected HQ counts in Raphael order. Null means the selection cannot be confirmed.
    /// Read once on the framework thread when taking a forecast snapshot.</summary>
    public static int[]? SelectedHq(RecipeInfo recipe)
    {
        if (!Services.Framework.IsInFrameworkUpdateThread || !Services.ClientState.IsLoggedIn || !Services.PlayerState.IsLoaded
            || GameState.AreaLoads.Loading || Services.Condition[ConditionFlag.LoggingOut] || Services.GameGui.GameUiHidden
            || Services.Objects.LocalPlayer == null || recipe.RecipeId == 0) return null;

        // Both addons share the same RecipeNote selection. Wait out transitions between them.
        var normal = Visible("RecipeNote");
        var cosmic = Visible(CraftingLog.CosmicNotebook);
        if ((normal == null) == (cosmic == null)) return null;
        var log = normal != null ? normal : cosmic;
        if (log->RootNode == null || !GenericHelpers.IsAddonReady(log)) return null;

        var note = RecipeNote.Instance();
        if (note == null || !note->IsRecipeListReady) return null;
        var list = note->RecipeList;
        if (list == null || list->Recipes == null || list->SelectedIndex >= list->RecipeCount) return null;
        var entry = list->SelectedRecipe;
        if (entry == null || entry->RecipeId != recipe.RecipeId || entry->Ingredients.Length != ForecastHqSelection.Slots)
            return null;

        var items = Services.Data.GetExcelSheet<Item>();
        Span<ForecastMaterial> materials = stackalloc ForecastMaterial[ForecastHqSelection.Slots];
        var slots = entry->Ingredients;
        for (var i = 0; i < slots.Length; i++)
        {
            ref readonly var slot = ref slots[i];
            var canBeHq = false;
            if (slot.ItemId != 0)
            {
                // Equipment uses a picker. Its counts can be filled while the row still says "Unselected".
                if (items.GetRowOrDefault(slot.ItemId) is not { } item || item.EquipSlotCategory.RowId != 0) return null;
                canBeHq = item.CanBeHq;
            }
            materials[i] = new(slot.ItemId, slot.Amount, slot.NQCount, slot.HQCount, canBeHq);
        }
        return ForecastHqSelection.Read(recipe, entry->RecipeId, entry->ItemId, entry->CraftType, materials);
    }

    private static AtkUnitBase* Visible(string name)
        => GenericHelpers.TryGetAddonByName<AtkUnitBase>(name, out var addon) && addon != null && addon->IsVisible ? addon : null;
}
