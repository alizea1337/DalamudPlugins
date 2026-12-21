using FFXIVClientStructs.FFXIV.Component.GUI;
using Tenpai.Logic;
using TableUI;
using Lumina.Text.ReadOnly;

namespace Tenpai.Game;

internal static unsafe class Faces
{
    public static uint Clone(uint first, int index) => index == 0 ? first : first * 10000 + (uint)index;

    public static AtkResNode* HandNode(AtkUnitBase* addon, int slot) =>
        addon->GetNodeById(slot == 13 ? 135 : Clone(134, slot));

    // Every visible slot is kept; one that cannot be decoded carries its raw icon so the reason can name it.
    // The face sits at button NodeList[4] under the slot's NodeList[0], as in the live-verified reference.
    public static Slot[] Hand(AtkUnitBase* addon, out int selected, out string raise)
    {
        Span<(int, bool, float)> buttons = stackalloc (int, bool, float)[14];
        List<Slot> slots = [];
        for (int i = 0; i < 14; i++)
        {
            var node = HandNode(addon, i);
            if (node == null || !node->IsVisible()) continue;
            var buttonNode = Part(node, 0);
            var button = buttonNode != null && (int)buttonNode->Type >= 1000 ? buttonNode->GetAsAtkComponentButton() : null;
            var image = Part(buttonNode, 4);
            // A hidden face may still hold an old texture: only a visible one counts.
            if (Target.Visibility(image) != true) image = null;
            buttons[slots.Count] = (i, button != null && button->IsChecked, image != null ? image->ScreenY : node->ScreenY);
            slots.Add(new(i, Target.Icon(image), button != null && button->OwnerNode != null && button->IsEnabled));
        }
        selected = Selection.Selected(buttons[..slots.Count]);
        // How each raised slot shows it, for the log: the button's checked state or its face lifted above the others.
        float baseline = float.MinValue;
        foreach (var b in buttons[..slots.Count]) baseline = Math.Max(baseline, b.Item3);
        List<string> how = [];
        foreach (var (number, isChecked, y) in buttons[..slots.Count])
            if (isChecked || baseline - y >= 3) how.Add($"slot {number} {(isChecked ? "checked" : "")}{(isChecked && baseline - y >= 3 ? ", " : "")}{(baseline - y >= 3 ? $"lifted {baseline - y:0} px" : "")}");
        raise = how.Count == 0 ? "none" : string.Join("; ", how);
        return slots.ToArray();
    }

    private static AtkResNode* Part(AtkResNode* node, int index)
    {
        if (node == null || (int)node->Type < 1000) return null;
        var component = ((AtkComponentNode*)node)->Component;
        if (component == null) return null;
        var manager = &component->UldManager;
        return manager->NodeList != null && manager->NodeListCount > index ? manager->NodeList[index] : null;
    }

    /// <summary>
    /// The game's danger gem over each hand slot, by slot number (0..13): image 3 of the slot's component, drawn from
    /// EnemyList.tex parts 1–3. 0 where no gem is shown.
    /// </summary>
    public static int[] Risks(AtkUnitBase* addon)
    {
        var risks = new int[14];
        for (int i = 0; i < 14; i++)
        {
            var node = HandNode(addon, i);
            if (node == null || !node->IsVisible()) continue;
            var gem = Part(node, 3);
            if (gem != null && gem->Type == NodeType.Image && Target.Visibility(gem) == true)
                risks[i] = Risk.Level(((AtkImageNode*)gem)->PartId);
        }
        return risks;
    }

    private static int Icon(AtkResNode* node)
    {
        int id = Target.Icon(node);
        return Tile.Decode(id).Kind >= 0 ? id : 0;
    }

    // Visit each visible image once, including cloned component trees. Never follow siblings
    // outside the nominated subtree. A corrupt link cannot keep a framework update spinning.
    public static int[] Tiles(AtkResNode* node)
    {
        List<int> result = [];
        Walk(node, 0, [], result, null, 256);
        return result.ToArray();
    }

    public static bool Riichi(AtkResNode* panel, string badge) => badge.Length > 0 &&
        Walk(panel, 0, [], null, text => text == badge, 256);

    /// <summary>The index of the first word shown as a whole text under <paramref name="root"/>, or -1. Compares only; keeps no text.</summary>
    public static int Find(AtkResNode* root, string[] words, int limit = 256)
    {
        int found = -1;
        Walk(root, 0, [], null, text => text.Length > 0 && (found = Array.IndexOf(words, text)) >= 0, limit);
        return found;
    }

    /// <summary>Whether any shown text under <paramref name="root"/> satisfies <paramref name="match"/>. Keeps no text.</summary>
    public static bool Text(AtkResNode* root, Func<string, bool> match, int limit = 256) =>
        Walk(root, 0, [], null, match, limit);

    private static bool Walk(AtkResNode* node, int depth, HashSet<nint> seen, List<int>? tiles, Func<string, bool>? match, int limit)
    {
        if (node == null || depth > 12 || seen.Count >= limit || !node->IsVisible() || !seen.Add((nint)node)) return false;
        if (tiles != null && node->Type == NodeType.Image)
        {
            int icon = Icon(node);
            if (icon != 0) tiles.Add(Tile.Decode(icon).Kind);
        }
        if (match != null && node->Type == NodeType.Text &&
            match(new ReadOnlySeStringSpan(((AtkTextNode*)node)->NodeText.AsSpan()).ExtractText().Trim())) return true;
        if ((int)node->Type >= 1000)
        {
            var component = ((AtkComponentNode*)node)->Component;
            if (component == null || component->UldManager.NodeList == null) return false;
            for (int i = 0; i < Math.Min(256, (int)component->UldManager.NodeListCount); i++)
                if (Walk(component->UldManager.NodeList[i], depth + 1, seen, tiles, match, limit)) return true;
        }
        else
        {
            var child = node->ChildNode;
            for (int i = 0; child != null && i < 128; i++, child = child->PrevSiblingNode)
                if (Walk(child, depth + 1, seen, tiles, match, limit)) return true;
        }
        return false;
    }
}
