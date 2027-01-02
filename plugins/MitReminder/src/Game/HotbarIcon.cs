using FFXIVClientStructs.FFXIV.Component.GUI;
using MitReminder.Logic;

namespace MitReminder.Game;

internal static unsafe class HotbarIcon
{
    public static bool Visible(AtkResNode* node) =>
        node != null && (node->NodeFlags & NodeFlags.Visible) != 0 && node->Color.A != 0;

    public static bool TryBounds(AtkComponentIcon* component, AtkResNode* root, bool preview, out Rect bounds)
    {
        bounds = default;
        // A preview can locate a dimmed action, e.g. Sacred Soil without Aetherflow.
        var blocked = IconComponentFlags.IsIconLoading | IconComponentFlags.IsBeingDragged | IconComponentFlags.IsMacro;
        if (!preview)
            blocked |= IconComponentFlags.IsDisabled;
        if (component == null || root == null || (component->Flags & blocked) != 0 || component->IconImage == null)
            return false;

        var icon = &component->IconImage->AtkResNode;
        Span<Node> chain = stackalloc Node[32];
        int n = 0;
        for (var node = icon; node != null && n < chain.Length; node = node->ParentNode)
        {
            chain[n++] = new Node(new(node->X, node->Y), new(node->OriginX, node->OriginY),
                new(node->ScaleX, node->ScaleY), node->Rotation, Visible(node));
            if (node == root)
                return Hotbar.Bounds(icon->Width, icon->Height, chain[..n], out bounds);
        }
        return false;
    }
}
