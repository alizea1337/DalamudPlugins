using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;
using MitReminder.Logic;

namespace MitReminder.Game;

// Framework thread only. No UI or hotbar pointers survive this call.
// https://github.com/aers/FFXIVClientStructs/blob/1f97c64bc2a89ffae4b64cb3eb19551c1b2a708e/FFXIVClientStructs/FFXIV/Client/UI/AddonActionBarBase.cs
internal sealed unsafe class VisibleButtons(IGameGui gui)
{
    private static readonly string[] Names =
    [
        "_ActionBar", "_ActionBar01", "_ActionBar02", "_ActionBar03", "_ActionBar04",
        "_ActionBar05", "_ActionBar06", "_ActionBar07", "_ActionBar08", "_ActionBar09",
        "_ActionCross", "_ActionDoubleCrossL", "_ActionDoubleCrossR"
    ];

    public int Read(uint job, uint action, Span<Rect> output, bool preview = false)
    {
        if (gui.GameUiHidden || action == 0)
            return 0;
        var module = RaptureHotbarModule.Instance();
        if (module == null || !module->ModuleReady || module->PvPHotbarsActive || module->ActiveHotbarClassJobId != job)
            return 0;
        // A preview locates the button even when the action is dimmed, e.g. Sacred Soil without Aetherflow.
        var blocked = IconComponentFlags.IsIconLoading | IconComponentFlags.IsBeingDragged | IconComponentFlags.IsMacro;
        if (!preview)
            blocked |= IconComponentFlags.IsDisabled;
        int count = 0;
        foreach (var name in Names)
        {
            var bar = gui.GetAddonByName<AddonActionBarBase>(name, 1);
            if (bar == null || !bar->IsReady || !bar->IsVisible || bar->Alpha == 0 || !Visible(bar->RootNode) ||
                bar->DragDropInProgress || bar->DisplayPetBar)
                continue;
            var slots = bar->ActionBarSlotVector;
            if (slots.First == null || slots.Last < slots.First || slots.End < slots.Last ||
                slots.LongCount < bar->SlotCount || slots.LongCount > 16)
                continue;
            for (int i = 0; i < bar->SlotCount; i++)
            {
                if (!TryMap(name, bar, i, out var set, out var slot))
                    continue;

                ref var command = ref module->Hotbars[set].Slots[slot];
                ref var cell = ref slots.First[i];
                var button = new Button(cell.Icon != null && Visible(&cell.Icon->AtkResNode),
                    cell.PopUpHelpTextPtr.HasValue && !command.IsEmpty && command.IconId != 0,
                    command.CommandType == RaptureHotbarModule.HotbarSlotType.Action &&
                    command.ApparentSlotType == RaptureHotbarModule.HotbarSlotType.Action,
                    command.CommandId, command.ApparentActionId, cell.ActionId);
                if (!button.Matches(action) || cell.ComponentDragDrop == null)
                    continue;
                var icon = cell.ComponentDragDrop->AtkComponentIcon;
                if (icon == null || (icon->Flags & blocked) != 0 || icon->IconImage == null ||
                    !Bounds(&icon->IconImage->AtkResNode, bar->RootNode, out var rect) || output[..count].Contains(rect))
                    continue;
                if (count == output.Length)
                    return count;
                output[count++] = rect;
            }
        }
        return count;
    }

    private static bool TryMap(string name, AddonActionBarBase* bar, int i, out int set, out int slot)
    {
        set = bar->RaptureHotbarId;
        slot = -1;
        var mode = Bar.Normal;
        if (name == "_ActionCross")
        {
            if (!bar->IsCrossHotbar || bar->SlotCount != 16)
                return false;
            var cross = (AddonActionCross*)bar;
            if (cross->InEditMode || cross->DisplayChangeSet || cross->DisplayPetBarCross ||
                cross->ExpandedHoldMapValue != 0 || cross->SelectedDoubleCrossLeft || cross->SelectedDoubleCrossRight)
                return false;
            bool selected = i < 8 ? cross->SelectedLeft : cross->SelectedRight;
            var alpha = !cross->SelectedLeft && !cross->SelectedRight ? cross->AlphaStandard :
                selected ? cross->AlphaActive : cross->AlphaInactive;
            if (alpha == 0)
                return false;
            mode = Bar.Cross;
        }
        else if (name is "_ActionDoubleCrossL" or "_ActionDoubleCrossR")
        {
            if (!bar->IsCrossHotbar || bar->SlotCount != 8)
                return false;
            var wx = (AddonActionDoubleCrossBase*)bar;
            if ((!wx->Selected && !wx->AlwaysDisplay) || wx->UseLeftSide > 1 || (i < 4 && wx->ShowDPadSlots == 0))
                return false;
            var container = i < 4 ? wx->SlotContainerL : wx->SlotContainerR;
            if (container == null || !Visible(&container->AtkResNode))
                return false;
            set = wx->BarTarget;
            mode = wx->UseLeftSide == 0 ? Bar.DoubleRight : Bar.DoubleLeft;
        }
        else if (bar->IsCrossHotbar || bar->SlotCount != 12)
            return false;

        slot = Hotbar.Slot(mode, set, i);
        return slot >= 0;
    }

    private static bool Visible(AtkResNode* node) =>
        node != null && (node->NodeFlags & NodeFlags.Visible) != 0 && node->Color.A != 0;

    private static bool Bounds(AtkResNode* icon, AtkResNode* root, out Rect bounds)
    {
        Span<Node> chain = stackalloc Node[32];
        int n = 0;
        for (var node = icon; node != null && n < chain.Length; node = node->ParentNode)
        {
            chain[n++] = new Node(new(node->X, node->Y), new(node->OriginX, node->OriginY),
                new(node->ScaleX, node->ScaleY), node->Rotation, Visible(node));
            if (node == root)
                return Hotbar.Bounds(icon->Width, icon->Height, chain[..n], out bounds);
        }
        bounds = default;
        return false;
    }
}
