using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core.Logic.Search;
using Provenance.Core.UI.Pages;
using Provenance.Core.UI.Theme;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.UI;

/// <summary>
/// The search's results, in a panel under the box: up to eight rows, each with the page's icon, where it is
/// ("Settings › Crafting ›") muted before its name, and under it the part of its explanation that matched. The words
/// that matched sit on an accent tint.
/// </summary>
internal static class SearchResults
{
    private const float Pad = 6f;
    private const float Gap = 2f;
    private const float OneLine = 36f;

    /// <summary>The panel's height for these results (none typed: no panel).</summary>
    public static float Height(IReadOnlyList<SearchHit> hits, bool typed)
    {
        var s = Ui.S;
        if (!typed) return 0f;
        var list = hits.Count == 0 ? 40 * s : hits.Sum(RowHeight) + Gap * s * (hits.Count - 1);
        return Pad * s * 2 + list;
    }

    private static float RowHeight(SearchHit hit)
    {
        var s = Ui.S;
        if (hit.InText.Count == 0) return OneLine * s;
        float bodyH, smallH;
        using (Ui.F.Body.Push()) bodyH = ImGui.GetTextLineHeight();
        using (Ui.F.Small.Push()) smallH = ImGui.GetTextLineHeight();
        return bodyH + smallH + 18 * s;
    }

    /// <summary>Draws the panel; the result clicked this frame, or null. Hovering a row makes it the active one.</summary>
    public static SearchHit? Draw(ImDrawListPtr dl, Vector2 min, float width, IReadOnlyList<SearchHit> hits, string typed,
        IReadOnlyList<SearchPlace> places, IReadOnlyList<Page> pages, ref int active)
    {
        var s = Ui.S;
        var max = min + new Vector2(width, Height(hits, true));
        Ui.PanelShadow(dl, min, max, 12 * s);
        dl.AddRectFilled(min, max, Palette.U32(Palette.Raised), 12 * s);
        dl.AddRect(min, max, Palette.U32(Palette.WithAlpha(Palette.Text, 0.08f)), 12 * s);
        if (hits.Count == 0)
        {
            using (Ui.F.Body.Push())
                dl.AddText(min + new Vector2(16 * s, (max.Y - min.Y - ImGui.GetTextLineHeight()) / 2), Palette.U32(Palette.TextMuted),
                    Ui.Fit(L($"Nothing matches “{typed}”. Try a shorter word."), width - 32 * s));
            return null;
        }
        SearchHit? picked = null;
        var y = min.Y + Pad * s;
        for (var k = 0; k < hits.Count; k++)
        {
            var h = RowHeight(hits[k]);
            if (Row(dl, hits[k], k, new Vector2(min.X + Pad * s, y), new Vector2(width - Pad * s * 2, h), places, pages, ref active)) picked = hits[k];
            y += h + Gap * s;
        }
        return picked;
    }

    private static bool Row(ImDrawListPtr dl, SearchHit hit, int k, Vector2 pos, Vector2 size, IReadOnlyList<SearchPlace> places,
        IReadOnlyList<Page> pages, ref int active)
    {
        var s = Ui.S;
        ImGui.SetCursorScreenPos(pos);
        var clicked = ImGui.InvisibleButton("##searchrow" + k, size);
        if (ImGui.IsItemHovered())
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            // The mouse takes over the highlight once it moves over a row.
            if (ImGui.GetIO().MouseDelta != Vector2.Zero) active = k;
        }
        if (k == active) dl.AddRectFilled(pos, pos + size, Palette.U32(Palette.RaisedHover), 8 * s);

        float bodyH;
        using (Ui.F.Body.Push()) bodyH = ImGui.GetTextLineHeight();
        var place = places[hit.Index];
        var twoLine = hit.InText.Count > 0;
        var top = twoLine ? pos.Y + 9 * s : pos.Y + (size.Y - bodyH) / 2;
        using (Ui.F.IconSmall.Push())
        {
            var glyph = pages[place.Page].Icon.ToIconString();
            var gs = ImGui.CalcTextSize(glyph);
            dl.AddText(new Vector2(pos.X + 20 * s - gs.X / 2, top + (bodyH - gs.Y) / 2), Palette.U32(k == active ? Palette.TextMuted : Palette.TextFaint), glyph);
        }

        var x = pos.X + 38 * s;
        var room = pos.X + size.X - 12 * s - x;
        using (Ui.F.Body.Push())
        {
            var prefix = place.Location.Length > 0 ? place.Location + " › " : "";
            var name = hit.Entry.Name;
            // The name keeps its room; where it is gives way first.
            var shownName = ImGui.CalcTextSize(name).X <= room ? name : Ui.Fit(name, room);
            var shownPrefix = prefix.Length == 0 ? "" : Ui.Fit(prefix, room - ImGui.CalcTextSize(shownName).X);
            dl.AddText(new Vector2(x, top), Palette.U32(Palette.TextMuted), shownPrefix);
            Marked(dl, new Vector2(x + ImGui.CalcTextSize(shownPrefix).X, top), shownName, name, hit.InName, Palette.Text);
        }
        if (twoLine)
        {
            using (Ui.F.Small.Push())
            {
                var (text, marks) = SettingMatcher.Snippet(hit.Entry.Text, hit.InText);
                Marked(dl, new Vector2(x, top + bodyH + 2 * s), Ui.Fit(text, room), text, marks, Palette.TextMuted);
            }
        }
        return clicked;
    }

    /// <summary>
    /// Text in the current font with the matched runs on an accent tint and in full text colour.
    /// <paramref name="shown"/> is <paramref name="full"/> or the start of it cut with an ellipsis; marks past the cut
    /// are left out.
    /// </summary>
    private static void Marked(ImDrawListPtr dl, Vector2 pos, string shown, string full, IReadOnlyList<Highlight> marks, Vector4 color)
    {
        var s = Ui.S;
        var lineH = ImGui.GetTextLineHeight();
        var limit = shown.Length == full.Length ? shown.Length : Math.Max(0, shown.Length - 1);
        var x = pos.X;
        var at = 0;
        foreach (var m in marks.OrderBy(m => m.Start))
        {
            if (m.Start < at || m.Start >= limit) continue;
            var end = Math.Min(m.Start + m.Length, limit);
            var before = shown[at..m.Start];
            dl.AddText(new Vector2(x, pos.Y), Palette.U32(color), before);
            x += ImGui.CalcTextSize(before).X;
            var part = shown[m.Start..end];
            var w = ImGui.CalcTextSize(part).X;
            dl.AddRectFilled(new Vector2(x - 1.5f * s, pos.Y), new Vector2(x + w + 1.5f * s, pos.Y + lineH), Palette.U32(Palette.WithAlpha(Palette.Accent, 0.26f)), 3 * s);
            dl.AddText(new Vector2(x, pos.Y), Palette.U32(Palette.Text), part);
            x += w;
            at = end;
        }
        if (at < shown.Length) dl.AddText(new Vector2(x, pos.Y), Palette.U32(color), shown[at..]);
    }
}
