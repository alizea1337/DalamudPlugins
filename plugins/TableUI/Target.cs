using System.Numerics;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace TableUI;

internal readonly record struct Target(Vector2 Position, Vector2 Size)
{
    public static unsafe int Icon(AtkResNode* node)
    {
        if (node == null || node->Type != NodeType.Image) return 0;
        var image = (AtkImageNode*)node;
        var parts = image->PartsList;
        if (parts == null || parts->Parts == null || image->PartId >= parts->PartCount) return 0;
        var asset = parts->Parts[image->PartId].UldAsset;
        if (asset == null || asset->AtkTexture.TextureType != TextureType.Resource) return 0;
        var texture = asset->AtkTexture.Resource;
        if (texture == null || texture->TexFileResourceHandle == null) return 0;
        var path = texture->TexFileResourceHandle->ResourceHandle.FileName.ToString();
        return Logic.IconFile.Number(path);
    }

    // Popup visibility is independent of the size limit for drawing a tile outline.
    // Unknown or cyclic ancestry is never evidence that a blocking panel is hidden.
    public static unsafe bool? Visibility(AtkResNode* node) => Visibility(node, out _);

    private static unsafe bool? Visibility(AtkResNode* node, out Vector2 size)
    {
        size = default;
        if (node == null) return null;
        size = new(node->Width, node->Height);
        int depth = 0;
        for (var parent = node; parent != null; parent = parent->ParentNode)
        {
            if (++depth > 24) return null;
            if (!parent->IsVisible()) return false;
            size *= new Vector2(parent->ScaleX, parent->ScaleY);
        }
        return true;
    }

    public static unsafe Target Read(AtkResNode* node)
    {
        if (Visibility(node, out var size) != true) return default;
        return new(new(node->ScreenX, node->ScreenY), size);
    }

    public bool Valid => Size.X is > 5 and < 800 && Size.Y is > 5 and < 800 &&
        float.IsFinite(Position.X) && float.IsFinite(Position.Y);

    /// <summary>
    /// Draws the advice over the game's own table: an outline that closes in on the target, a soft glow, a ring that
    /// breathes outward and a pointer above it (<see cref="Logic.Glow"/>; still when <paramref name="motion"/> is off).
    /// </summary>
    public void Outline(Logic.Spotlight spot, bool motion, bool destination = false)
    {
        if (!Valid) { spot.Hide(); return; }
        var f = Logic.Glow.At(spot.Age(Position.X, Position.Y, Size.X, Size.Y, Environment.TickCount64), motion);
        var dl = ImGui.GetForegroundDrawList();
        var a = Position + ImGui.GetMainViewport().Pos - new Vector2(2 + f.Inset);
        var b = Position + ImGui.GetMainViewport().Pos + Size + new Vector2(2 + f.Inset);
        // The table plugins' accent for the card or tile, a soft green for where it goes.
        var colour = destination ? new Vector4(0.52f, 0.91f, 0.70f, 1) : new Vector4(0.38f, 0.72f, 1f, 1);
        uint C(float alpha) => ImGui.GetColorU32(colour with { W = alpha * f.Alpha });
        // Glow: two faint wide strokes just outside, then the dark edge that keeps it readable on light tiles.
        dl.AddRect(a - new Vector2(4), b + new Vector2(4), C(0.10f), 9, ImDrawFlags.None, 6);
        dl.AddRect(a - new Vector2(2), b + new Vector2(2), C(0.22f), 7, ImDrawFlags.None, 4);
        dl.AddRect(a, b, ImGui.GetColorU32(new Vector4(0.05f, 0.08f, 0.13f, 0.9f * f.Alpha)), 5, ImDrawFlags.None, 6);
        dl.AddRect(a, b, C(1), 5, ImDrawFlags.None, 3);
        if (f.RingAlpha > 0)
        {
            var r = new Vector2(3 + f.RingOffset);
            dl.AddRect(a - r, b + r, C(f.RingAlpha), 5 + f.RingOffset, ImDrawFlags.None, 2);
        }
        var top = new Vector2((a.X + b.X) / 2, a.Y - 4 - f.Bob);
        dl.AddTriangleFilled(top + new Vector2(0, 1), top + new Vector2(-8, -10), top + new Vector2(8, -10), ImGui.GetColorU32(new Vector4(0.05f, 0.08f, 0.13f, 0.9f * f.Alpha)));
        dl.AddTriangleFilled(top, top + new Vector2(-7, -9), top + new Vector2(7, -9), C(1));
    }
}
