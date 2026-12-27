using System.Numerics;

namespace MitReminder.Logic;

internal enum Bar { Normal, Cross, DoubleLeft, DoubleRight, Expanded }

internal readonly record struct Button(bool Visible, bool Occupied, bool Direct, uint Command, uint Apparent, int Displayed)
{
    public bool Matches(uint action) => action != 0 && Visible && Occupied && Direct &&
        action == Command && action == Apparent && action == Displayed;
}

internal readonly record struct Node(Vector2 Position, Vector2 Origin, Vector2 Scale, float Rotation, bool Visible);
internal readonly record struct Rect(Vector2 Min, Vector2 Max)
{
    public bool Inside(Vector2 viewport) =>
        Min.X >= 0 && Min.Y >= 0 && Max.X <= viewport.X && Max.Y <= viewport.Y;
}

internal static class Hotbar
{
    public static bool CanShow(Display display, ReadOnlySpan<Rect> icons, Vector2 viewport)
    {
        if (display.Popup)
            return true;
        if (display.Frame || display.ButtonTime)
            foreach (var icon in icons)
                if (icon.Inside(viewport))
                    return true;
        return false;
    }

    // Expanded holds do not have a verified correspondence between UI and command indices.
    public static int Slot(Bar mode, int bar, int index) => mode switch
    {
        Bar.Normal when (uint)bar < 10 && (uint)index < 12 => index,
        Bar.Cross when bar is >= 10 and <= 17 && (uint)index < 16 => index,
        Bar.DoubleLeft when bar is >= 10 and <= 17 && (uint)index < 8 => index,
        Bar.DoubleRight when bar is >= 10 and <= 17 && (uint)index < 8 => index + 8,
        _ => -1
    };

    // Node order is icon to root. The resulting coordinates already include HUD scaling.
    public static bool Bounds(int width, int height, ReadOnlySpan<Node> nodes, out Rect rect)
    {
        rect = default;
        if (width <= 0 || height <= 0 || nodes.Length is 0 or > 32)
            return false;
        Span<Vector2> corners = [Vector2.Zero, new(width, 0), new(width, height), new(0, height)];
        foreach (var node in nodes)
        {
            if (!node.Visible || node.Scale.X <= 0 || node.Scale.Y <= 0)
                return false;
            var (sin, cos) = MathF.SinCos(node.Rotation);
            foreach (ref var point in corners)
            {
                var v = (point - node.Origin) * node.Scale;
                point = node.Position + node.Origin + new Vector2(cos * v.X - sin * v.Y, sin * v.X + cos * v.Y);
            }
        }
        var min = corners[0];
        var max = corners[0];
        foreach (var corner in corners)
        {
            if (!float.IsFinite(corner.X) || !float.IsFinite(corner.Y))
                return false;
            min = Vector2.Min(min, corner);
            max = Vector2.Max(max, corner);
        }
        rect = new Rect(min, max);
        return max.X - min.X is >= 8 and <= 320 && max.Y - min.Y is >= 8 and <= 320;
    }
}
