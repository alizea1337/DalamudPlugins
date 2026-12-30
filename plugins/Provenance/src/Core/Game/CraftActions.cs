using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;
using Provenance.Core.Logic.Character;

namespace Provenance.Core.Game;

/// <summary>
/// Raphael answers with one job's action ids. Every crafter has its own copy of each action, with the
/// same name: crafting actions (ids from 100000) live in CraftAction under ClassJobCategory 9–16,
/// the rest (Innovation, Great Strides, …) in Action under the crafter's ClassJob.
/// </summary>
internal static class CraftActions
{
    private static readonly Dictionary<(uint Id, uint Job), (ActionType Type, uint Id)> Cache = new();

    public static (ActionType Type, uint Id) For(uint raphaelId, uint classJob)
    {
        if (Cache.TryGetValue((raphaelId, classJob), out var hit)) return hit;
        var result = Resolve(raphaelId, classJob);
        Cache[(raphaelId, classJob)] = result;
        return result;
    }

    /// <summary>
    /// A recipe whose steps can only be Normal, Good, Excellent or Poor (its recipe level's conditions, 1 + 2 + 4 + 8) and
    /// that isn't an expert recipe: the condition model and the reactions to Good and Excellent steps hold for it.
    /// </summary>
    public static bool NormalConditions(uint recipeId)
        => Services.Data.GetExcelSheet<Recipe>().GetRowOrDefault(recipeId) is { } r && !r.IsExpert
           && r.RecipeLevelTable.ValueNullable is { } level && level.ConditionsFlag == 15;

    public static int ConditionMask(uint recipeId)
        => Services.Data.GetExcelSheet<Recipe>().GetRowOrDefault(recipeId)?.RecipeLevelTable.ValueNullable?.ConditionsFlag ?? 0;

    /// <summary>The equipped crafting tool can raise the quality multiplier on Good steps from 1.5 to 1.75.
    /// The English Item sheet describes the effect on the actual tool, including its upgraded versions.</summary>
    public static unsafe bool EnhancedGood()
    {
        var inv = InventoryManager.Instance();
        var gear = inv == null ? null : inv->GetInventoryContainer(InventoryType.EquippedItems);
        var hand = gear == null || !gear->IsLoaded || gear->Size == 0 ? null : gear->GetInventorySlot(0);
        return hand != null && ToolBonus(hand->GetBaseItemId());
    }

    /// <summary>A saved set can belong to a different job from the one currently equipped.</summary>
    public static bool EnhancedGood(JobStats? saved)
        => saved?.MeldGear?.FirstOrDefault(p => p.Slot == 0) is { } piece && ToolBonus(piece.ItemId);

    private static bool ToolBonus(uint item)
    {
        if (item == 0) return false;
        var tool = Services.Data.GetExcelSheet<Item>(Dalamud.Game.ClientLanguage.English).GetRowOrDefault(item);
        return tool?.Description.ExtractText().Contains("1.75 times higher than normal when material condition is Good", System.StringComparison.OrdinalIgnoreCase) == true;
    }

    public static string Name(uint raphaelId)
        => raphaelId >= 100000
            ? Services.Data.GetExcelSheet<CraftAction>().GetRowOrDefault(raphaelId)?.Name.ExtractText() ?? "#" + raphaelId
            : Services.Data.GetExcelSheet<Action>().GetRowOrDefault(raphaelId)?.Name.ExtractText() ?? "#" + raphaelId;

    private static (ActionType, uint) Resolve(uint id, uint classJob)
    {
        if (id >= 100000)
        {
            var sheet = Services.Data.GetExcelSheet<CraftAction>();
            var name = sheet.GetRowOrDefault(id)?.Name.ExtractText();
            var category = classJob + 1; // ClassJobCategory 9 = Carpenter … 16 = Culinarian
            var row = sheet.FirstOrDefault(r => r.ClassJobCategory.RowId == category && r.Name.ExtractText() == name);
            return (ActionType.CraftAction, row.RowId != 0 ? row.RowId : id);
        }
        var actions = Services.Data.GetExcelSheet<Action>();
        var actionName = actions.GetRowOrDefault(id)?.Name.ExtractText();
        var match = actions.FirstOrDefault(r => r.ClassJob.RowId == classJob && r.IsPlayerAction && r.Name.ExtractText() == actionName);
        return (ActionType.Action, match.RowId != 0 ? match.RowId : id);
    }
}
