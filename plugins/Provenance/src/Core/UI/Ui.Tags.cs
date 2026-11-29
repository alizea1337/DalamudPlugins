using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core.UI.Theme;

namespace Provenance.Core.UI;

/// <summary>
/// The small "Recommended" tag the tour puts on a setting: what's recommended, and whether the setting is at it (the
/// tag then takes the accent and a tick; otherwise it stays quiet). The settings pages show none.
/// </summary>
internal static partial class Ui
{
    /// <param name="Text">"Recommended", "Recommended: off", "Recommended: 20%".</param>
    /// <param name="Matches">The setting is at the recommended value right now.</param>
    public readonly record struct Recommend(string Text, bool Matches);

    /// <summary>The tag for a tick, when <paramref name="show"/> (in the tour); null on the settings pages.</summary>
    public static Recommend? Recommendation(bool show, bool value, bool recommended)
        => show ? new Recommend(recommended ? "Recommended" : "Recommended: off", value == recommended) : null;

    /// <summary>The tag for a value, when <paramref name="show"/>: "Recommended: <paramref name="text"/>".</summary>
    public static Recommend? Recommendation(bool show, bool matches, string text)
        => show ? new Recommend("Recommended: " + text, matches) : null;

    private const float TagHeight = 18f;

    public static float TagWidth(Recommend tag)
    {
        float w;
        using (F.Small.Push()) w = ImGui.CalcTextSize(tag.Text).X;
        return w + 16 * S + (tag.Matches ? IconSize(FontAwesomeIcon.Check, true).X + 5 * S : 0);
    }

    /// <summary>Draws the tag with its top left at <paramref name="pos"/>; it takes no room in the layout.</summary>
    public static void DrawTag(ImDrawListPtr dl, Vector2 pos, Recommend tag)
    {
        var s = S;
        var h = TagHeight * s;
        var w = TagWidth(tag);
        var color = tag.Matches ? Palette.Accent : Palette.TextMuted;
        var bg = tag.Matches ? Palette.WithAlpha(Palette.Accent, 0.14f) : Palette.Raised;
        dl.AddRectFilled(pos, pos + new Vector2(w, h), Palette.U32(bg), h / 2);
        var x = pos.X + 8 * s;
        if (tag.Matches)
        {
            var isz = IconSize(FontAwesomeIcon.Check, true);
            using (F.IconSmall.Push()) dl.AddText(new Vector2(x, pos.Y + (h - isz.Y) / 2), Palette.U32(color), FontAwesomeIcon.Check.ToIconString());
            x += isz.X + 5 * s;
        }
        using (F.Small.Push())
            dl.AddText(new Vector2(x, pos.Y + (h - ImGui.GetTextLineHeight()) / 2), Palette.U32(color), tag.Text);
    }

    /// <summary>
    /// The tag after the item just drawn, on its line and centred on it (nothing without a tag). It drops to the next
    /// line when the line has no room left.
    /// </summary>
    public static void Tag(Recommend? tag)
    {
        if (tag is not { } t) return;
        var s = S;
        var itemMin = ImGui.GetItemRectMin();
        var itemMax = ImGui.GetItemRectMax();
        var w = TagWidth(t);
        var h = TagHeight * s;
        ImGui.SameLine(0, 10 * s);
        if (RemainingWidth() < w) ImGui.NewLine();
        var pos = ImGui.GetCursorScreenPos();
        var y = pos.Y == itemMin.Y ? itemMin.Y + (itemMax.Y - itemMin.Y - h) / 2 : pos.Y;
        DrawTag(ImGui.GetWindowDrawList(), new Vector2(pos.X, y), t);
        ImGui.SetCursorScreenPos(pos);
        ImGui.Dummy(new Vector2(w, MathF.Max(1, y + h - pos.Y)));
    }
}
