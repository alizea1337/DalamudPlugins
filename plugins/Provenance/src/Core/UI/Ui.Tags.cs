using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core.UI.Theme;
using static Provenance.Core.Logic.Text.Loc;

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
        => show ? new Recommend(recommended ? L("Recommended") : L("Recommended: off"), value == recommended) : null;

    /// <summary>The tag for a value, when <paramref name="show"/>: "Recommended: <paramref name="text"/>".</summary>
    public static Recommend? Recommendation(bool show, bool matches, string text)
        => show ? new Recommend(L($"Recommended: {text}"), matches) : null;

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
    /// A tag that can be clicked, at <paramref name="pos"/> and at most <paramref name="maxWidth"/> wide (the text is
    /// shortened to fit): the quiet "Recommended: …" that sets the recommended value. A matching tag isn't clickable.
    /// </summary>
    /// <returns>True when clicked.</returns>
    public static bool TagButton(string id, Vector2 pos, Recommend tag, float maxWidth, string? tooltip = null)
    {
        var s = S;
        var h = TagHeight * s;
        if (tag.Matches || maxWidth < 40 * s)
        {
            if (maxWidth >= TagWidth(tag)) DrawTag(ImGui.GetWindowDrawList(), pos, tag);
            return false;
        }
        string text;
        float textW;
        using (F.Small.Push())
        {
            text = Fit(tag.Text, maxWidth - 16 * s);
            textW = ImGui.CalcTextSize(text).X;
        }
        var w = textW + 16 * s;
        var clicked = HitArea(id, pos, w);
        var hovered = ImGui.IsItemHovered();
        if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        if (tooltip != null) Tooltip(tooltip);
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(pos, pos + new Vector2(w, h), Palette.U32(hovered ? Palette.RaisedHover : Palette.Raised), h / 2);
        using (F.Small.Push())
            dl.AddText(new Vector2(pos.X + 8 * s, pos.Y + (h - ImGui.GetTextLineHeight()) / 2), Palette.U32(hovered ? Palette.Text : Palette.TextMuted), text);
        return clicked;
    }

    /// <summary>A small on/off pill the size of a tag ("HQ"): the accent with a tick when on, quiet when off.</summary>
    /// <returns>True when clicked.</returns>
    public static bool TagToggle(string id, Vector2 pos, string label, bool on, string? tooltip = null)
    {
        var s = S;
        var h = TagHeight * s;
        var tag = new Recommend(label, on);
        var w = TagWidth(tag);
        var clicked = HitArea(id, pos, w);
        var hovered = ImGui.IsItemHovered();
        if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        if (tooltip != null) Tooltip(tooltip);
        var dl = ImGui.GetWindowDrawList();
        if (hovered && !on) dl.AddRectFilled(pos, pos + new Vector2(w, h), Palette.U32(Palette.RaisedHover), h / 2);
        else DrawTag(dl, pos, tag);
        if (hovered && !on)
            using (F.Small.Push())
                dl.AddText(new Vector2(pos.X + 8 * s, pos.Y + (h - ImGui.GetTextLineHeight()) / 2), Palette.U32(Palette.Text), label);
        return clicked;
    }

    /// <summary>How tall a clickable tag's target is (before scaling): the tag, with room above and below to make 24.</summary>
    public const float TagHitHeight = 24f;

    /// <summary>The click target of a tag drawn at <paramref name="pos"/>, taller than the tag so it's easy to hit.</summary>
    private static bool HitArea(string id, Vector2 pos, float width)
    {
        var s = S;
        ImGui.SetCursorScreenPos(pos - new Vector2(0, (TagHitHeight - TagHeight) / 2 * s));
        return ImGui.InvisibleButton(id, new Vector2(width, TagHitHeight * s));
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
