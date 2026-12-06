using System.Collections.Generic;
using System.Linq;
using ECommons;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.Game.WKS;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using Provenance.Core.Logic.Crafting;
using Provenance.Modules.Workbench.Logic;

namespace Provenance.Modules.Workbench.Game;

/// <summary>The game's crafting logs as the Crafter page reads them: the normal one and Cosmic Exploration's. Framework thread.</summary>
internal static unsafe class CraftingLog
{
    /// <summary>Cosmic Exploration's crafting log: it opens on the recipes of the mission under way.</summary>
    public const string CosmicNotebook = "WKSRecipeNotebook";

    /// <summary>
    /// The recipe selected in an open, ready crafting log (the normal one or the Cosmic one: both show the same selection),
    /// or 0 (closed, still opening, nothing selected). Its list is read fresh each time: the game rebuilds it when the
    /// player changes job or page.
    /// </summary>
    public static uint SelectedRecipe()
    {
        var normal = Ready("RecipeNote");
        var cosmic = Ready(CosmicNotebook);
        if (!normal && !cosmic) return 0;
        var note = RecipeNote.Instance();
        if (note == null || note->RecipeList == null) return 0;
        var entry = note->RecipeList->SelectedRecipe;
        return CraftingLogs.Open(normal, cosmic, entry == null ? 0u : entry->RecipeId);
    }

    private static bool Ready(string name)
        => GenericHelpers.TryGetAddonByName<AtkUnitBase>(name, out var addon) && addon->IsVisible && GenericHelpers.IsAddonReady(addon);

    /// <summary>The Cosmic Exploration mission under way (WKSMissionUnit row), 0 for none, off a planet or while it can't be read.</summary>
    public static uint ActiveMission => Mission ?? 0;

    /// <summary>
    /// The mission under way (0: none), or null while the planet's state can't be read (not loaded yet, or left over from
    /// another zone), so a moment's unreadable state isn't taken for the mission ending.
    /// </summary>
    public static uint? Mission
        => WKSManager.Instance() is var manager && manager != null && manager->IsLoaded && manager->TerritoryId == Services.ClientState.TerritoryType
            ? manager->State.CurrentMission.MissionUnitRowId
            : WKSManager.Instance() == null ? 0u : null;

    private static readonly Dictionary<uint, IReadOnlyCollection<uint>> missionRecipes = new();

    /// <summary>The recipes a Cosmic Exploration mission's crafting log lists (from its WKSMissionRecipe row).</summary>
    public static IReadOnlyCollection<uint> MissionRecipes(uint mission)
    {
        if (mission == 0) return [];
        if (missionRecipes.TryGetValue(mission, out var known)) return known;
        var recipes = Services.Data.GetExcelSheet<WKSMissionUnit>().GetRowOrDefault(mission) is { } row && row.WKSMissionRecipe.ValueNullable is { } list
            ? list.Recipe.Select(r => r.RowId).Where(id => id != 0).ToHashSet()
            : new HashSet<uint>();
        missionRecipes[mission] = recipes;
        return recipes;
    }

    /// <summary>Why the Cosmic recipe can't be crafted now (no mission, another mission's), or null.</summary>
    public static string? CosmicBlocker(uint recipe)
    {
        var mission = ActiveMission;
        return CosmicLogCrafts.MissionBlocker(mission, MissionRecipes(mission), recipe);
    }

    public static CosmicCraftActions ActionsFor(uint mission, uint recipe)
    {
        if (mission == 0 || Services.Data.GetExcelSheet<WKSMissionUnit>().GetRowOrDefault(mission) is not { } row) return default;
        var tiers = new List<(uint, int)>(row.MissionToDo.Count);
        foreach (var entry in row.MissionToDo)
            if (entry.RowId != 0 && entry.ValueNullable is { } tier)
                tiers.Add((tier.TemporaryAction.RowId, System.Math.Max(1, (int)tier.Unknown14)));
        return CosmicCraftActions.ForRecipe(recipe, MissionRecipes(mission), tiers);
    }
}
