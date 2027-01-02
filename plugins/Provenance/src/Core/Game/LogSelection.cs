using System.Drawing;
using Dalamud.Utility;
using ECommons;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Common.Math;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Text.Payloads;
using Lumina.Text.ReadOnly;
using Provenance.Core.Logic.Appearance;

namespace Provenance.Core.Game;

/// <summary>Read the native logs on the framework thread. Only bounds and row IDs leave this frame.</summary>
internal static unsafe class LogSelection
{
    public static (LogButtonTarget Recipe, LogButtonTarget Gathering) Read()
    {
        if (!Services.Framework.IsInFrameworkUpdateThread || !Services.ClientState.IsLoggedIn ||
            GameState.AreaLoads.Loading || Services.GameGui.GameUiHidden) return default;

        var crafting = Window("RecipeNote", out var normal);
        var mission = Window("WKSRecipeNotebook", out var cosmic);
        var gathering = Window("GatheringNote", out var gather);
        // Both crafting logs share one selection. While the windows switch, its owner is ambiguous.
        LogButtonTarget recipe = (normal.IsEmpty, cosmic.IsEmpty) switch
        {
            (false, true) => new(LogButtonKind.Crafting, normal, Recipe(), BelowCharacteristics((AddonRecipeNote*)crafting)),
            (true, false) => new(LogButtonKind.Cosmic, cosmic, Recipe(), TitleBar(mission)),
            (false, false) => new(LogButtonKind.Crafting, RectangleF.Union(normal, cosmic), 0),
            _ => default
        };
        return (recipe, new(LogButtonKind.Gathering, gather, gathering == null ? 0 : SelectedItem(gathering), TitleBar(gathering)));
    }

    private static AtkUnitBase* Window(string name, out RectangleF window)
    {
        window = default;
        if (!GenericHelpers.TryGetAddonByName<AtkUnitBase>(name, out var addon) || addon == null ||
            !addon->IsVisible || !GenericHelpers.IsAddonReady(addon) || addon->RootNode == null ||
            addon->VirtualTable == null || addon->VirtualTable->GetWindowBounds == null) return null;
        // Already scaled, including the player's individual window scaling.
        Bounds bounds = default;
        addon->GetWindowBounds(&bounds);
        if (bounds.Width <= 0 || bounds.Height <= 0) return null;
        window = new(bounds.Pos1.X, bounds.Pos1.Y, bounds.Width, bounds.Height);
        return addon;
    }

    private static RectangleF BelowCharacteristics(AddonRecipeNote* addon)
    {
        // RecipeNote's five characteristic rows share a panel. Only its unused space is safe to cover.
        if (addon == null) return default;
        var rows = addon->CharacteristicsComponents;
        var texts = addon->CharacteristicsTexts;
        var first = rows[0].Value;
        if (first == null || first->OwnerNode == null) return default;
        var firstNode = &first->OwnerNode->AtkResNode;
        var panel = firstNode->ParentNode;
        if (panel == null || !panel->IsVisible()) return default;

        // Always reserve the heading and first line, even while the recipe is changing.
        var top = firstNode->Y + firstNode->Height;
        for (var i = 1; i < rows.Length; i++)
        {
            var row = rows[i].Value;
            if (row == null || row->OwnerNode == null) return default;
            var node = &row->OwnerNode->AtkResNode;
            if (node->ParentNode != panel) return default;
            if (!node->IsVisible()) continue;
            var text = texts[i].Value;
            if (text != null && (!text->IsVisible() || text->NodeText.Length == 0)) continue;
            top = float.Max(top, node->Y + node->Height);
        }
        if (top <= 0 || top >= panel->Height) return default;
        var scale = addon->GetScale();
        return new(panel->ScreenX, panel->ScreenY + top * scale, panel->Width * scale, (panel->Height - top) * scale);
    }

    private static RectangleF TitleBar(AtkUnitBase* addon)
    {
        if (addon == null || addon->WindowNode == null || addon->WindowNode->Component == null) return default;
        var frame = addon->WindowNode->AtkResNode.GetAsAtkComponentWindow();
        if (frame == null || frame->OwnerUnitBase != addon || frame->TitleBarCollisionNode == null) return default;
        var bar = frame->TitleBarCollisionNode;
        var scale = addon->GetScale();
        return new(bar->ScreenX, bar->ScreenY, bar->Width * scale, bar->Height * scale);
    }

    private static uint Recipe()
    {
        var note = RecipeNote.Instance();
        if (note == null || !note->IsRecipeListReady || note->RecipeList == null || note->RecipeList->Recipes == null
            || note->RecipeList->SelectedIndex >= note->RecipeList->RecipeCount) return 0;
        var entry = note->RecipeList->SelectedRecipe;
        return entry == null ? 0u : entry->RecipeId;
    }

    // GatheringNote's item tree is node 19. Text 11 in the selected renderer holds the item link.
    // The agent's ContextMenuItemId describes a previous right-click, not the current selection.
    private static uint SelectedItem(AtkUnitBase* addon)
    {
        var node = addon->GetNodeById(19);
        if (node == null || !node->IsVisible()) return 0;
        var tree = node->GetAsAtkComponentTreeList();
        if (tree == null) return 0;
        var list = &tree->AtkComponentList;
        var index = list->SelectedItemIndex;
        if (list->VirtualTable == null || list->VirtualTable->GetItemRenderer == null ||
            list->IsUpdatePending || index < 0 || index >= list->ListLength || !list->IsItemVisible(index, false)) return 0;
        var row = list->GetItemRenderer(index);
        if (row == null || row->ListItemIndex != index) return 0;
        var label = row->GetTextNodeById(11);
        return label == null || !label->IsVisible() ? 0 : LinkedItem(label->NodeText.AsReadOnlySeStringSpan());
    }

    internal static uint LinkedItem(ReadOnlySeStringSpan text)
    {
        // Lumina 7.7.0's ReadOnlySeStringSpan.Validate returns false even for a valid link.
        // Check the typed payloads and require exactly one complete item link.
        uint item = 0;
        var closed = false;
        foreach (var payload in text)
        {
            if (payload.Type == ReadOnlySePayloadType.Invalid) return 0;
            if (payload.Type != ReadOnlySePayloadType.Macro || payload.MacroCode != MacroCode.Link) continue;
            if (closed || !payload.TryGetExpression(out var type, out var id, out _, out _) || !type.TryGetUInt(out var kind)) return 0;
            if (kind == (uint)LinkMacroPayloadType.Terminator && item != 0) closed = true;
            else if (kind != (uint)LinkMacroPayloadType.Item || item != 0 || !id.TryGetUInt(out item) || item == 0) return 0;
        }
        return closed ? item : 0;
    }
}
