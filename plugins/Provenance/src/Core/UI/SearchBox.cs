using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core.Logic.Search;
using Provenance.Core.UI.Pages;
using Provenance.Core.UI.Theme;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.UI;

/// <summary>
/// The search box at the top of the sidebar: a dark rounded box with a magnifier and "Search…". Clicked, it opens a
/// popup laid over it with the text field in its place and the results under it (<see cref="SearchResults"/>), wider
/// than the sidebar. Arrow keys move through them, Enter picks, Escape closes.
/// </summary>
internal sealed class SearchBox
{
    public const float Height = 34f;
    private const float PanelWidth = 480f;
    private const int MaxResults = 8;
    private const double ListOpenSeconds = 0.16;
    private const float ListSlide = 8f;
    private const string PopupId = "##settingssearch";
    private static string Placeholder => L("Search…");

    private readonly SearchIndex index;
    private readonly IReadOnlyList<Page> pages;
    private readonly Action<SearchPlace> pick;

    private string query = "";
    private (string Text, int Version) searched = ("\0", -1);
    private IReadOnlyList<SearchHit> hits = Array.Empty<SearchHit>();
    private int active;
    private double openedAt;

    /// <param name="pick">What happens to the result picked.</param>
    public SearchBox(SearchIndex index, IReadOnlyList<Page> pages, Action<SearchPlace> pick)
    {
        this.index = index;
        this.pages = pages;
        this.pick = pick;
    }

    /// <summary>The list is open: Escape is its own then, not the window's.</summary>
    public bool Open { get; private set; }

    /// <summary>The box was opened this frame: the pages are to be read for it.</summary>
    public bool Opened { get; private set; }

    /// <summary>The box, and its list while it's open.</summary>
    public void Draw(Vector2 min, float width)
    {
        var s = Ui.S;
        var h = Height * s;
        ImGui.SetCursorScreenPos(min);
        Opened = ImGui.InvisibleButton("##searchbox", new Vector2(width, h));
        if (Opened)
        {
            query = "";
            active = 0;
            openedAt = ImGui.GetTime();
            ImGui.OpenPopup(PopupId);
        }
        var hovered = ImGui.IsItemHovered();
        if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.TextInput);
        var hover = Ui.Fade(ImGui.GetID("##searchboxhover"), hovered ? 1f : 0f, 22f);
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(min, min + new Vector2(width, h), Palette.U32(Palette.Mix(Palette.Window, Palette.Raised, 0.45f * hover)), Ui.InputRadius * s);
        Magnifier(dl, min, h, Palette.Mix(Palette.TextFaint, Palette.TextMuted, hover));
        dl.AddText(new Vector2(min.X + 34 * s, min.Y + (h - ImGui.GetTextLineHeight()) / 2), Palette.U32(Palette.TextFaint), Placeholder);
        DrawOpen(min, width, h);
    }

    private static void Magnifier(ImDrawListPtr dl, Vector2 min, float h, Vector4 color)
    {
        using (Ui.F.IconSmall.Push())
        {
            var glyph = FontAwesomeIcon.Search.ToIconString();
            var gs = ImGui.CalcTextSize(glyph);
            dl.AddText(new Vector2(min.X + 12 * Ui.S, min.Y + (h - gs.Y) / 2), Palette.U32(color), glyph);
        }
    }

    private void DrawOpen(Vector2 min, float width, float h)
    {
        if (!ImGui.IsPopupOpen(PopupId))
        {
            Open = false;
            return;
        }
        var s = Ui.S;
        var typed = query.Trim();
        if (searched != (typed, index.Version))
        {
            searched = (typed, index.Version);
            hits = SettingMatcher.Find(typed, index.Entries, MaxResults);
            active = 0;
        }

        var listH = SearchResults.Height(hits, typed.Length > 0);
        var panelTop = h + 6 * s;
        var panelW = MathF.Max(width, PanelWidth * s);
        // The panel fades in and slides out of the box (ease-out), as a dropdown's list does.
        var t = (float)Math.Clamp((ImGui.GetTime() - openedAt) / ListOpenSeconds, 0, 1);
        var eased = 1f - MathF.Pow(1f - t, 3f);
        var slide = Ui.ReduceMotion ? 0f : (1f - eased) * ListSlide * s;

        ImGui.SetNextWindowPos(min);
        ImGui.SetNextWindowSize(new Vector2(panelW, listH > 0 ? panelTop + listH + 16 * s : h));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.PopupBorderSize, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, Vector2.Zero);
        ImGui.PushStyleColor(ImGuiCol.PopupBg, Vector4.Zero);
        const ImGuiWindowFlags flags = ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoScrollbar
                                       | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoNavInputs;
        SearchHit? picked = null;
        if (ImGui.BeginPopup(PopupId, flags))
        {
            Open = true;
            ImGui.SetWindowFontScale(Ui.TextScale / Ui.F.Scale);
            var dl = ImGui.GetWindowDrawList();
            Field(dl, min, width, h);

            if (hits.Count > 0)
            {
                if (ImGui.IsKeyPressed(ImGuiKey.DownArrow)) active = Math.Min(hits.Count - 1, active + 1);
                if (ImGui.IsKeyPressed(ImGuiKey.UpArrow)) active = Math.Max(0, active - 1);
                if (ImGui.IsKeyPressed(ImGuiKey.Enter) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter)) picked = hits[active];
            }
            var close = ImGui.IsKeyPressed(ImGuiKey.Escape);
            if (listH > 0)
            {
                var first = dl.VtxBuffer.Size;
                picked = SearchResults.Draw(dl, min + new Vector2(0, panelTop - slide), panelW, hits, typed, index.Places, pages, ref active) ?? picked;
                SearchJump.FadeSince(dl, first, MathF.Max(0.01f, eased));
            }
            if (picked != null || close) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }
        else Open = false;
        ImGui.PopStyleColor();
        ImGui.PopStyleVar(3);
        if (picked != null) pick(index.Places[picked.Index]);
    }

    /// <summary>The text field where the box was, with the accent ring of an open field.</summary>
    private void Field(ImDrawListPtr dl, Vector2 min, float width, float h)
    {
        var s = Ui.S;
        var appearing = ImGui.IsWindowAppearing();
        float bodyH;
        using (Ui.F.Body.Push()) bodyH = ImGui.GetTextLineHeight();
        ImGui.SetCursorScreenPos(min);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, Palette.Window);
        ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, Palette.Window);
        ImGui.PushStyleColor(ImGuiCol.FrameBgActive, Palette.Window);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(34 * s, (h - bodyH) / 2));
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, Ui.InputRadius * s);
        if (appearing) ImGui.SetKeyboardFocusHere();
        ImGui.SetNextItemWidth(width);
        using (Ui.F.Body.Push()) ImGui.InputTextWithHint("##query", Placeholder, ref query, 80);
        // Enter leaves the field; with nothing picked it takes the typing back.
        if (!appearing && !ImGui.IsItemActive() && !ImGui.IsMouseDown(ImGuiMouseButton.Left)) ImGui.SetKeyboardFocusHere(-1);
        ImGui.PopStyleVar(2);
        ImGui.PopStyleColor(3);
        dl.AddRect(min, min + new Vector2(width, h), Palette.U32(Palette.WithAlpha(Palette.Accent, 0.55f)), Ui.InputRadius * s, ImDrawFlags.None, 1.2f * s);
        Magnifier(dl, min, h, Palette.TextMuted);
    }
}
