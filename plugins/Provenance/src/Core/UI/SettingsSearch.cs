using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core.Logic.Search;
using Provenance.Core.UI.Pages;
using Provenance.Core.UI.Theme;

namespace Provenance.Core.UI;

/// <summary>
/// The search box at the top of the sidebar. It finds the window's pages by their titles and every setting on them
/// (a tick, a choice, a slider) by its name and explanation, and picking one opens its page, scrolls it to the middle
/// and lights it up.
/// </summary>
/// <remarks>
/// The settings aren't listed anywhere by hand: each time the box opens, every page that takes part
/// (<see cref="Page.InSearch"/>) is drawn once more, unseen, while the widget kit notes the settings it draws
/// (<see cref="Ui.Collecting"/>). So a page a module adds is searched as it is, settings hidden behind another one
/// included (<see cref="Ui.Reveal"/>), and nothing is found that the page doesn't show.
/// </remarks>
internal sealed class SettingsSearch
{
    private const float BoxHeight = 34f;
    private const float PanelWidth = 480f;
    private const int MaxResults = 8;
    private const double ListOpenSeconds = 0.16;
    private const float ListSlide = 8f;
    private const double ScrollSeconds = 0.32;
    /// <summary>How long the note under a setting shown in place of a hidden one stays.</summary>
    private const double NoteSeconds = 4.0;
    private const string PopupId = "##settingssearch";
    private const string Placeholder = "Search…";

    private readonly IReadOnlyList<Page> pages;
    private readonly Func<int, string?> captionOf;
    private readonly Action<int> open;

    /// <summary>Where a found entry is: its page, and the setting on it (null for the page itself).</summary>
    /// <param name="Parent">The setting it shows under, highlighted instead while it's hidden.</param>
    /// <param name="ParentToggle">That setting is a tick.</param>
    /// <param name="Location">"Settings › Crafting": what the result row shows before the name.</param>
    private sealed record Place(int Page, string? Setting, string? Parent, bool ParentToggle, string Location);

    private readonly List<SearchEntry> entries = new();
    private readonly List<Place> places = new();
    private bool collectAsked;

    private string query = "";
    private string searched = "\0";
    private IReadOnlyList<SearchHit> hits = Array.Empty<SearchHit>();
    private int active;
    private double openedAt;

    /// <summary>The list is open: Escape is its own then, not the window's.</summary>
    public bool Open { get; private set; }

    /// <param name="captionOf">A page's group in the sidebar ("Settings"), or null outside any.</param>
    /// <param name="open">Shows a page, unfolding its group in the sidebar.</param>
    public SettingsSearch(IReadOnlyList<Page> pages, Func<int, string?> captionOf, Action<int> open)
    {
        this.pages = pages;
        this.captionOf = captionOf;
        this.open = open;
    }

    // ------------------------------------------------------------------ reading the pages

    /// <summary>
    /// Reads every page's settings if the box asked for it this frame. Called in the window, outside the page: the
    /// pages are drawn into a child window placed far above it, which ImGui then skips whole (nothing shows, nothing
    /// can be hovered or clicked), while the widget kit notes what they draw.
    /// </summary>
    public void CollectIfAsked(Vector2 windowPos, float pageWidth)
    {
        if (!collectAsked) return;
        collectAsked = false;
        searched = "\0";
        entries.Clear();
        places.Clear();
        var s = Ui.S;
        ImGui.SetCursorScreenPos(windowPos - new Vector2(0, 20000 * s));
        ImGui.BeginChild("##searchcollect", new Vector2(pageWidth, 100 * s), false,
            ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoInputs | ImGuiWindowFlags.NoNav);
        for (var i = 0; i < pages.Count; i++)
        {
            var page = pages[i];
            if (page.Placeholder) continue;
            var caption = captionOf(i);
            IReadOnlyList<SettingMark> marks = Array.Empty<SettingMark>();
            string? heading = null;
            if (page.InSearch)
            {
                Ui.BeginCollect();
                try { page.Draw(); }
                catch (Exception e) { Services.Log.Debug(e, "Reading the settings of {Page} for the search failed", page.Title); }
                finally { (marks, heading) = Ui.EndCollect(); }
            }
            entries.Add(new SearchEntry(page.Title, heading ?? "", Page: true));
            places.Add(new Place(i, null, null, false, caption ?? ""));
            AddSettings(i, caption == null ? page.Title : caption + " › " + page.Title, marks);
        }
        ImGui.EndChild();
    }

    /// <summary>A page's settings, each name once: the one showing now over one another setting hides.</summary>
    private void AddSettings(int page, string location, IReadOnlyList<SettingMark> marks)
    {
        var kept = new List<SettingMark>();
        foreach (var m in marks)
        {
            var at = kept.FindIndex(k => k.Name == m.Name);
            if (at < 0) kept.Add(m);
            else if (kept[at].Hidden && !m.Hidden) kept[at] = m;
        }
        foreach (var m in kept)
        {
            var parent = m.Parent != null && m.Parent != m.Name ? kept.FirstOrDefault(k => k.Name == m.Parent) : null;
            entries.Add(new SearchEntry(m.Name, m.Text));
            places.Add(new Place(page, m.Name, parent?.Name, parent?.Toggle ?? false, location));
        }
    }

    // ------------------------------------------------------------------ the box and its list

    /// <summary>The box in the sidebar, and its list while it's open.</summary>
    public void DrawBox(Vector2 min, float width)
    {
        var s = Ui.S;
        var h = BoxHeight * s;
        ImGui.SetCursorScreenPos(min);
        if (ImGui.InvisibleButton("##searchbox", new Vector2(width, h)))
        {
            query = "";
            active = 0;
            openedAt = ImGui.GetTime();
            collectAsked = true;
            ImGui.OpenPopup(PopupId);
        }
        var hovered = ImGui.IsItemHovered();
        if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.TextInput);
        var hover = Ui.Fade(ImGui.GetID("##searchboxhover"), hovered ? 1f : 0f, 22f);
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(min, min + new Vector2(width, h), Palette.U32(Palette.Mix(Palette.Window, Palette.Raised, 0.45f * hover)), Ui.InputRadius * s);
        DrawMagnifier(dl, min, h, Palette.Mix(Palette.TextFaint, Palette.TextMuted, hover));
        dl.AddText(new Vector2(min.X + 34 * s, min.Y + (h - ImGui.GetTextLineHeight()) / 2), Palette.U32(Palette.TextFaint), Placeholder);
        DrawList(min, width, h);
    }

    private static void DrawMagnifier(ImDrawListPtr dl, Vector2 min, float h, Vector4 color)
    {
        using (Ui.F.IconSmall.Push())
        {
            var glyph = FontAwesomeIcon.Search.ToIconString();
            var gs = ImGui.CalcTextSize(glyph);
            dl.AddText(new Vector2(min.X + 12 * Ui.S, min.Y + (h - gs.Y) / 2), Palette.U32(color), glyph);
        }
    }

    /// <summary>
    /// The open box: a popup laid over the box in the sidebar with the text field in its place, and the results in a
    /// panel under it, wider than the sidebar. Arrow keys move through them, Enter picks, Escape closes.
    /// </summary>
    private void DrawList(Vector2 min, float width, float h)
    {
        if (!ImGui.IsPopupOpen(PopupId))
        {
            Open = false;
            return;
        }
        var s = Ui.S;
        var typed = query.Trim();
        if (typed != searched)
        {
            searched = typed;
            hits = SettingSearch.Find(typed, entries, MaxResults);
            active = 0;
        }

        float bodyH, smallH;
        using (Ui.F.Body.Push()) bodyH = ImGui.GetTextLineHeight();
        using (Ui.F.Small.Push()) smallH = ImGui.GetTextLineHeight();
        var pad = 6 * s;
        var gap = 2 * s;
        var oneLine = 36 * s;
        var twoLine = bodyH + smallH + 18 * s;
        float RowH(SearchHit hit) => hit.InText.Count > 0 ? twoLine : oneLine;
        var listH = typed.Length == 0 ? 0f : hits.Count == 0 ? 40 * s : hits.Sum(RowH) + gap * (hits.Count - 1);
        var panelTop = h + 6 * s;
        var panelW = MathF.Max(width, PanelWidth * s);
        var size = new Vector2(panelW, listH > 0 ? panelTop + pad * 2 + listH + 16 * s : h);

        // The panel fades in and slides out of the box (ease-out), as a dropdown's list does.
        var t = (float)Math.Clamp((ImGui.GetTime() - openedAt) / ListOpenSeconds, 0, 1);
        var eased = 1f - MathF.Pow(1f - t, 3f);
        var slide = Ui.ReduceMotion ? 0f : (1f - eased) * ListSlide * s;

        ImGui.SetNextWindowPos(min);
        ImGui.SetNextWindowSize(size);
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
            var appearing = ImGui.IsWindowAppearing();

            // The field, where the box was.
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
            DrawMagnifier(dl, min, h, Palette.TextMuted);

            if (hits.Count > 0)
            {
                if (ImGui.IsKeyPressed(ImGuiKey.DownArrow)) active = Math.Min(hits.Count - 1, active + 1);
                if (ImGui.IsKeyPressed(ImGuiKey.UpArrow)) active = Math.Max(0, active - 1);
                if (ImGui.IsKeyPressed(ImGuiKey.Enter) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter)) picked = hits[active];
            }
            var close = ImGui.IsKeyPressed(ImGuiKey.Escape);

            if (listH > 0)
            {
                var panelMin = min + new Vector2(0, panelTop - slide);
                var panelMax = panelMin + new Vector2(panelW, pad * 2 + listH);
                var alpha = MathF.Max(0.01f, eased);
                var first = dl.VtxBuffer.Size;
                Ui.PanelShadow(dl, panelMin, panelMax, 12 * s);
                dl.AddRectFilled(panelMin, panelMax, Palette.U32(Palette.Raised), 12 * s);
                dl.AddRect(panelMin, panelMax, Palette.U32(Palette.WithAlpha(Palette.Text, 0.08f)), 12 * s);
                if (hits.Count == 0)
                {
                    using (Ui.F.Body.Push())
                        dl.AddText(panelMin + new Vector2(16 * s, pad + (listH - bodyH) / 2), Palette.U32(Palette.TextMuted),
                            Ui.Fit($"Nothing matches “{typed}”. Try a shorter word.", panelW - 32 * s));
                }
                var y = panelMin.Y + pad;
                for (var k = 0; k < hits.Count; k++)
                {
                    var rowH = RowH(hits[k]);
                    if (DrawRow(dl, hits[k], k, new Vector2(panelMin.X + pad, y), new Vector2(panelW - pad * 2, rowH), bodyH)) picked = hits[k];
                    y += rowH + gap;
                }
                FadeSince(dl, first, alpha);
            }

            if (picked != null || close) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }
        else Open = false;
        ImGui.PopStyleColor();
        ImGui.PopStyleVar(3);
        if (picked != null) Go(picked);
    }

    /// <summary>Fades what was drawn since <paramref name="first"/> (the list while it opens).</summary>
    private static unsafe void FadeSince(ImDrawListPtr dl, int first, float alpha)
    {
        if (alpha >= 1f) return;
        var data = dl.VtxBuffer.Data;
        for (var i = first; i < dl.VtxBuffer.Size; i++)
        {
            ref var v = ref data[i];
            v.Col = (v.Col & 0x00FFFFFFu) | ((uint)(((v.Col >> 24) & 0xFF) * alpha) << 24);
        }
    }

    /// <summary>
    /// One result: the page's icon, where it is ("Settings › Crafting ›") muted before its name, and under it the part
    /// of its explanation that matched. The words that matched sit on an accent tint.
    /// </summary>
    private bool DrawRow(ImDrawListPtr dl, SearchHit hit, int k, Vector2 pos, Vector2 size, float bodyH)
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
            var nameW = ImGui.CalcTextSize(name).X;
            // The name keeps its room; where it is gives way first.
            var shownName = nameW <= room ? name : Ui.Fit(name, room);
            var shownPrefix = prefix.Length == 0 ? "" : Ui.Fit(prefix, room - ImGui.CalcTextSize(shownName).X);
            dl.AddText(new Vector2(x, top), Palette.U32(Palette.TextMuted), shownPrefix);
            var nx = x + ImGui.CalcTextSize(shownPrefix).X;
            DrawMarked(dl, new Vector2(nx, top), shownName, name, hit.InName, Palette.Text);
        }
        if (twoLine)
        {
            using (Ui.F.Small.Push())
            {
                var (text, marks) = SettingSearch.Snippet(hit.Entry.Text, hit.InText);
                DrawMarked(dl, new Vector2(x, top + bodyH + 2 * s), Ui.Fit(text, room), text, marks, Palette.TextMuted);
            }
        }
        return clicked;
    }

    /// <summary>
    /// Text in the current font with the matched runs on an accent tint and in full text colour.
    /// <paramref name="shown"/> is <paramref name="full"/> or the start of it cut with an ellipsis; marks past the cut
    /// are left out.
    /// </summary>
    private static void DrawMarked(ImDrawListPtr dl, Vector2 pos, string shown, string full, IReadOnlyList<Highlight> marks, Vector4 color)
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

    // ------------------------------------------------------------------ showing what was picked

    private enum Stage { None, Finding, Scrolling, Glowing }

    private Stage stage;
    private Place? shown;
    private string? anchor;
    private bool fellBack;
    private int framesLooking;
    private float scrollFrom, scrollTo;
    private double stageAt;

    /// <summary>Opens the page; for a setting, then finds it there, scrolls it to the middle and lights it up.</summary>
    private void Go(SearchHit hit)
    {
        var place = places[hit.Index];
        open(place.Page);
        stage = place.Setting == null ? Stage.None : Stage.Finding;
        shown = place;
        anchor = null;
        fellBack = false;
        framesLooking = 0;
    }

    /// <summary>Before the page draws: what to look for on it.</summary>
    public void BeforePage(int page)
    {
        if (stage == Stage.None || shown == null) return;
        if (page != shown.Page)
        {
            stage = Stage.None;
            return;
        }
        Ui.Seek(shown.Setting, shown.Parent);
    }

    /// <summary>
    /// After the page drew, still inside its scrolling area: where the setting was drawn, the scroll towards it, and
    /// the glow on it.
    /// </summary>
    /// <param name="settled">The page has finished coming in.</param>
    public void AfterPage(int page, bool settled)
    {
        if (stage == Stage.None || shown is not { } place || page != place.Page)
        {
            Ui.StopSeeking();
            return;
        }
        var target = Ui.FoundAt(place.Setting!);
        var parent = place.Parent != null ? Ui.FoundAt(place.Parent) : null;
        Ui.StopSeeking();
        var now = ImGui.GetTime();

        if (stage == Stage.Finding)
        {
            // A page shown for the first time knows how far it scrolls only from its second frame.
            if (++framesLooking < 2) return;
            if (target != null) anchor = place.Setting;
            else if (parent != null) { anchor = place.Parent; fellBack = true; }
            else
            {
                // Not on the page as it is now (its part isn't showing): the page is open, that's all.
                stage = Stage.None;
                return;
            }
            var rect = (anchor == place.Setting ? target : parent)!.Value;
            var scroll = ImGui.GetScrollY();
            var middle = rect.Min.Y - ImGui.GetWindowPos().Y + scroll + (rect.Max.Y - rect.Min.Y) / 2;
            scrollFrom = scroll;
            scrollTo = Math.Clamp(middle - ImGui.GetWindowHeight() / 2, 0f, ImGui.GetScrollMaxY());
            stageAt = now;
            stage = Stage.Scrolling;
            // A page coming in, or Reduce motion: straight there.
            if (Ui.ReduceMotion || !settled || MathF.Abs(scrollTo - scrollFrom) < 1f)
            {
                ImGui.SetScrollY(scrollTo);
                stage = Stage.Glowing;
            }
            return;
        }

        if (stage == Stage.Scrolling)
        {
            var t = (float)Math.Clamp((now - stageAt) / ScrollSeconds, 0, 1);
            var eased = 1f - MathF.Pow(1f - t, 3f);
            ImGui.SetScrollY(scrollFrom + (scrollTo - scrollFrom) * eased);
            if (t >= 1f)
            {
                stage = Stage.Glowing;
                stageAt = now;
            }
            return;
        }

        // Glowing: from when the page has settled, for as long as the glow (and the note) last.
        if (!settled) stageAt = now;
        var at = anchor == place.Setting ? target : parent;
        var elapsed = now - stageAt;
        if (at is not { } r || elapsed > (fellBack ? NoteSeconds : SearchGlow.Seconds))
        {
            stage = Stage.None;
            return;
        }
        var dl = ImGui.GetWindowDrawList();
        DrawGlow(dl, r.Min, r.Max, SearchGlow.Strength(elapsed, Ui.ReduceMotion));
        if (fellBack) DrawNote(dl, r.Min, r.Max, place, elapsed);
    }

    /// <summary>The glow: a tint over the whole setting, an accent edge, and a soft halo outside it.</summary>
    private static void DrawGlow(ImDrawListPtr dl, Vector2 min, Vector2 max, float k)
    {
        if (k <= 0.005f) return;
        var s = Ui.S;
        var a = min - new Vector2(8 * s, 6 * s);
        var b = max + new Vector2(8 * s, 6 * s);
        var r = 10 * s;
        for (var i = 3; i >= 1; i--)
        {
            var spread = i * 2.5f * s;
            dl.AddRect(a - new Vector2(spread), b + new Vector2(spread), Palette.U32(Palette.WithAlpha(Palette.Accent, 0.16f * k * (1f - i / 4f))), r + spread, ImDrawFlags.None, 2.5f * s);
        }
        dl.AddRectFilled(a, b, Palette.U32(Palette.WithAlpha(Palette.Accent, 0.13f * k)), r);
        dl.AddRect(a, b, Palette.U32(Palette.WithAlpha(Palette.Accent, 0.85f * k)), r, ImDrawFlags.None, 1.5f * s);
    }

    /// <summary>
    /// Under a setting lit up in place of the hidden one asked for: a short note why, in a small pill that stays a
    /// little longer than the glow.
    /// </summary>
    private static void DrawNote(ImDrawListPtr dl, Vector2 min, Vector2 max, Place place, double elapsed)
    {
        var s = Ui.S;
        var alpha = (float)Math.Clamp(Math.Min(elapsed / 0.15, (NoteSeconds - elapsed) / 0.6), 0, 1);
        if (alpha <= 0.01f) return;
        var text = place.ParentToggle ? $"“{place.Setting}” shows once this is on." : $"“{place.Setting}” shows with another choice here.";
        var first = dl.VtxBuffer.Size;
        using (Ui.F.Small.Push())
        {
            var icon = FontAwesomeIcon.InfoCircle.ToIconString();
            Vector2 iconSize;
            using (Ui.F.IconSmall.Push()) iconSize = ImGui.CalcTextSize(icon);
            var textW = ImGui.CalcTextSize(text).X;
            var h = 24 * s;
            var pillMin = new Vector2(min.X, max.Y + 12 * s);
            var pillMax = pillMin + new Vector2(10 * s + iconSize.X + 6 * s + textW + 12 * s, h);
            Ui.PanelShadow(dl, pillMin, pillMax, h / 2);
            dl.AddRectFilled(pillMin, pillMax, Palette.U32(Palette.Raised), h / 2);
            using (Ui.F.IconSmall.Push())
                dl.AddText(new Vector2(pillMin.X + 10 * s, pillMin.Y + (h - iconSize.Y) / 2), Palette.U32(Palette.Accent), icon);
            dl.AddText(new Vector2(pillMin.X + 16 * s + iconSize.X, pillMin.Y + (h - ImGui.GetTextLineHeight()) / 2), Palette.U32(Palette.TextMuted), text);
        }
        FadeSince(dl, first, alpha);
    }
}
