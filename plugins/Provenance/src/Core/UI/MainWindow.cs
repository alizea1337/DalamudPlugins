using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Windowing;
using Provenance.Core.UI.Pages;
using Provenance.Core.UI.Theme;

namespace Provenance.Core.UI;

/// <summary>A group in the sidebar: an optional caption over its pages.</summary>
internal sealed record NavGroup(string? Caption, Page[] Pages, FontAwesomeIcon Icon = FontAwesomeIcon.None);

/// <summary>
/// Window shell: a sidebar on the left (wordmark, then the pages in groups), the selected page in a
/// scrolling area on the right, and a sticky action bar under it with the page's status and main buttons.
/// </summary>
/// <remarks>
/// Motion, all answering a click: the selection pill slides to the picked row and stretches along the way
/// (its leading edge runs ahead of the trailing one), rows fade their hover in and out, and a page enters
/// with a short fade while rising from below (picked further down the list) or settling from above. A group's
/// row opens its pages under it (revealed top down, fading in, the chevron turning) and closes them again.
/// "Reduce motion" keeps the fades and drops the movement.
/// </remarks>
internal sealed class MainWindow : Window
{
    private const float SidebarWidth = 204f;
    private const float TopBarHeight = 56f;
    private const float FooterHeight = 66f;
    private const float RowHeight = 32f;
    private const float RowGap = 2f;
    private const double EnterSeconds = 0.26;
    private const double FadeSeconds = 0.14;
    private const float EnterRise = 14f;
    /// <summary>How fast a sidebar group folds or opens (settles in about a fifth of a second).</summary>
    private const float CollapseSpeed = 16f;
    private const double CopiedSeconds = 2.5;
    /// <summary>How far a group's pages sit in from the group's row, and where the guide line joining them runs.</summary>
    private const float ChildIndent = 24f;
    private const float GuideX = 20f;

    private readonly Plugin plugin;
    private readonly List<NavGroup> groups;
    private readonly List<Page> pages;
    private int selected;

    // The page entrance: which page it ran for, when it started, and from which side (+1 below, -1 above, 0 opening).
    private int shown = -1;
    private double enteredAt = double.NegativeInfinity;
    private int enterFrom;

    // Frames left before Escape may close the window again, after a dialog over it closed.
    private int overlayHold;

    // The selection pill, relative to the top of the list; null until the list has been laid out once.
    private float? pillTop;
    private float pillBottom;
    private float pillLeft;
    // The page whose group was last opened for it (a page picked inside a closed group opens it once).
    private int openedFor = -1;

    // When the bug report was last copied from the sidebar (the button says so for a moment).
    private DateTime reportCopiedAt = DateTime.MinValue;

    public MainWindow(Plugin plugin, IEnumerable<NavGroup> groups) : base("Provenance###ProvenanceMain")
    {
        this.plugin = plugin;
        this.groups = groups.ToList();
        pages = this.groups.SelectMany(g => g.Pages).ToList();
        selected = Math.Max(0, pages.FindIndex(p => p.Title == plugin.Config.Window.LastPage));
        appliedScale = Ui.Scale;
        Flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoCollapse;
        RespectCloseHotkey = true;
        ApplyMode();
    }

    // In design units: the window's own size follows the interface size (Settings, General).
    private static readonly Vector2 CompactDesign = new(460, 176);
    private static readonly Vector2 FullMinimumDesign = new(960, 620);
    private static Vector2 CompactSize => CompactDesign * Ui.Scale;
    private static Vector2 FullMinimum => FullMinimumDesign * Ui.Scale;
    private bool applySize;
    /// <summary>The full window's size as Dalamud takes it (before its global scale), measured while drawing.</summary>
    private Vector2 lastFullSize;
    /// <summary>The interface size the window's size was last set for.</summary>
    private float appliedScale = 1f;

    public bool Compact => plugin.Config.Window.Compact;

    /// <summary>Switches between the full window and the small run strip, remembering the full size.</summary>
    public void SetCompact(bool compact)
    {
        if (compact == Compact) return;
        var w = plugin.Config.Window;
        if (compact)
        {
            // Measured while drawing: commands run outside the window, where ImGui can't be asked.
            var size = lastFullSize;
            if (size.X >= FullMinimum.X && size.Y >= FullMinimum.Y) { w.FullWidth = size.X; w.FullHeight = size.Y; }
        }
        w.Compact = compact;
        plugin.Config.Save();
        ApplyMode();
        if (!compact) shown = -1; // back in the full window: the page comes in again
    }

    /// <summary>The full window's first size at the interface scale in the settings.</summary>
    private Vector2 DefaultFullSize
    {
        get
        {
            var d = new WindowSettings();
            return new Vector2(d.FullWidth, d.FullHeight) * plugin.Config.Window.ScaleFactor;
        }
    }

    /// <summary>The full window is at its first size (Settings, Interface: nothing to reset there).</summary>
    public bool AtDefaultSize
    {
        get
        {
            var w = plugin.Config.Window;
            var size = Compact || lastFullSize.X <= 0 ? new Vector2(w.FullWidth, w.FullHeight) : lastFullSize;
            return Vector2.Distance(size, DefaultFullSize) < 2f;
        }
    }

    /// <summary>
    /// Back to the first size, at the interface scale in the settings (set that first). The scale counts as applied,
    /// so the next frame doesn't stretch the old size to it.
    /// </summary>
    public void ResetSize()
    {
        var w = plugin.Config.Window;
        var size = DefaultFullSize;
        w.FullWidth = size.X;
        w.FullHeight = size.Y;
        appliedScale = w.ScaleFactor;
        if (!Compact) lastFullSize = size;
        ApplyMode();
    }

    private void ApplyMode()
    {
        var w = plugin.Config.Window;
        if (Compact)
        {
            Size = CompactSize;
            SizeConstraints = new WindowSizeConstraints { MinimumSize = CompactSize, MaximumSize = CompactSize };
            Flags |= ImGuiWindowFlags.NoResize;
        }
        else
        {
            Size = new Vector2(Math.Max(w.FullWidth, FullMinimum.X), Math.Max(w.FullHeight, FullMinimum.Y));
            SizeConstraints = new WindowSizeConstraints { MinimumSize = FullMinimum, MaximumSize = new Vector2(4000, 4000) };
            Flags &= ~ImGuiWindowFlags.NoResize;
        }
        SizeCondition = ImGuiCond.Always;
        applySize = true;
    }

    /// <summary>The page of this type (pages are created once with the window).</summary>
    public T? Page<T>() where T : Page => pages.OfType<T>().FirstOrDefault();

    /// <summary>Shows the first page of this type (for the settings, General).</summary>
    public void Select<T>() where T : Page
    {
        var i = pages.FindIndex(p => p is T);
        if (i >= 0) selected = i;
    }

    public override void OnOpen() => shown = -1;

    public override void PreDraw()
    {
        // The interface size: layout and window change at once, the fonts for the size are built meanwhile (the
        // text is stretched to the size until they're ready, see Draw).
        // The colours picked in the settings, for everything drawn from here on.
        Palette.Apply(plugin.Config.Window.Colors);
        Ui.Scale = plugin.Config.Window.ScaleFactor;
        Ui.TextScale = plugin.Config.Window.TextScaleFactor;
        Ui.F.SetScale(Ui.TextScale, Ui.Scale);
        Ui.F.Update();
        if (MathF.Abs(Ui.Scale - appliedScale) > 0.001f)
        {
            var ratio = Ui.Scale / appliedScale;
            appliedScale = Ui.Scale;
            if (!Compact && lastFullSize.X > 0)
            {
                plugin.Config.Window.FullWidth = lastFullSize.X * ratio;
                plugin.Config.Window.FullHeight = lastFullSize.Y * ratio;
                plugin.Config.Save();
            }
            ApplyMode();
        }
        // Size is forced once after a mode switch, then the user may resize the full window again.
        if (!applySize) SizeCondition = ImGuiCond.FirstUseEver;
        applySize = false;
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 16 * Ui.S);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, Palette.Window);
    }

    public override void PostDraw()
    {
        ImGui.PopStyleColor();
        ImGui.PopStyleVar(3);
    }

    public override void OnClose()
    {
        plugin.Config.Window.LastPage = pages[selected].Title;
        plugin.Config.Save();
    }

    public override void Draw()
    {
        // Text at the text size even before its fonts are built: the fonts in use, stretched (children and the
        // lists that open from here take it over). 1 once the fonts for the size are ready, so sharp from then on.
        ImGui.SetWindowFontScale(Ui.TextScale / Ui.F.Scale);
        using var style = Ui.PushStyle();
        using var body = Ui.F.Body.Push();
        Ui.ReduceMotion = plugin.Config.Window.ReduceMotion;
        Ui.TooltipSize = plugin.Config.Window.TooltipSize;
        var s = Ui.S;
        var pos = ImGui.GetWindowPos();
        var size = ImGui.GetWindowSize();

        if (Compact)
        {
            RespectCloseHotkey = true;
            overlayHold = 0;
            DrawCompact(pos, size, s);
            return;
        }
        lastFullSize = size / Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;

        // The sidebar first: a click there changes the page, and the page below should start its entrance this frame.
        var side = SidebarWidth * s;
        DrawSidebar(pos, size, s);

        // One page for the whole frame; a page switching to another while drawing takes effect next frame.
        var current = selected;
        if (shown != current)
        {
            enterFrom = shown < 0 ? 0 : Math.Sign(current - shown);
            shown = current;
            enteredAt = ImGui.GetTime();
        }
        var (alpha, rise) = Entrance(s);

        var left = pos.X + side;
        var width = size.X - side;
        ImGui.SetCursorScreenPos(new Vector2(pos.X + size.X - 24 * s - 64 * s, pos.Y + (TopBarHeight * s - 30 * s) / 2));
        if (Ui.IconButton("##compact", FontAwesomeIcon.CompressAlt, "Compact view")) SetCompact(true);
        ImGui.SameLine(0, 4 * s);
        if (Ui.IconButton("##close", FontAwesomeIcon.Times, "Close")) IsOpen = false;

        var top = TopBarHeight * s;
        var footer = FooterHeight * s;
        ImGui.SetCursorScreenPos(new Vector2(left, pos.Y + top));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(28, 4) * s);
        // One child per page, so each keeps its own scroll position.
        if (ImGui.BeginChild("##page" + current, new Vector2(width, size.Y - top - footer), false, ImGuiWindowFlags.AlwaysUseWindowPadding))
        {
            var dl = ImGui.GetWindowDrawList();
            var first = dl.VtxBuffer.Size;
            try { pages[current].Draw(); }
            catch (Exception e)
            {
                Services.Log.Error(e, "Page {Page} failed to draw", pages[current].Title);
                Ui.Wrapped("This page hit an error and couldn't be drawn: " + e.Message, Palette.Danger);
            }
            ImGui.Dummy(new Vector2(0, 12 * s));
            Shift(dl, first, rise, alpha);
        }
        ImGui.EndChild();
        ImGui.PopStyleVar();

        DrawFooter(pages[current], new Vector2(left, pos.Y), new Vector2(width, size.Y), s, alpha);

        // A dialog over the window (the Teamcraft import). While it's up, and a frame after, Escape is its own.
        var overlay = pages[current].DrawOverlay(pos, size, new Vector2(left, pos.Y + top), new Vector2(width, size.Y - top - footer));
        overlayHold = overlay ? 2 : Math.Max(0, overlayHold - 1);
        RespectCloseHotkey = overlayHold == 0;
    }

    /// <summary>How far into its entrance the page is: its opacity and how far it still sits from its place.</summary>
    private (float Alpha, float Rise) Entrance(float s)
    {
        var reduce = Ui.ReduceMotion;
        var t = (float)Math.Clamp((ImGui.GetTime() - enteredAt) / (reduce ? FadeSeconds : EnterSeconds), 0, 1);
        if (t >= 1f) return (1f, 0f);
        var eased = 1f - MathF.Pow(1f - t, 4f); // a strong ease-out: quick to arrive, soft to land
        if (reduce) return (t, 0f);
        var from = enterFrom == 0 ? 0.6f : enterFrom;
        return (eased, from * EnterRise * s * (1f - eased));
    }

    /// <summary>
    /// Moves what was drawn since <paramref name="first"/> down by <paramref name="dy"/> and fades it, after the fact:
    /// the layout and the mouse keep working on the real positions, only the picture moves.
    /// </summary>
    private static unsafe void Shift(ImDrawListPtr dl, int first, float dy, float alpha)
    {
        if (dy == 0f && alpha >= 1f) return;
        var a = Math.Clamp(alpha, 0f, 1f);
        var vtx = dl.VtxBuffer;
        var data = vtx.Data;
        for (var i = first; i < vtx.Size; i++)
        {
            ref var v = ref data[i];
            v.Pos.Y += dy;
            var va = (v.Col >> 24) & 0xFF;
            v.Col = (v.Col & 0x00FFFFFFu) | ((uint)(va * a) << 24);
        }
    }

    // ------------------------------------------------------------------ sidebar

    private void DrawSidebar(Vector2 pos, Vector2 size, float s)
    {
        var dl = ImGui.GetWindowDrawList();
        var w = SidebarWidth * s;
        dl.AddRectFilled(pos, pos + new Vector2(w, size.Y), Palette.U32(Palette.Surface), 16 * s, ImDrawFlags.RoundCornersLeft);

        // Wordmark: a small source -> product mark, the same curve the plan tree uses.
        var h = TopBarHeight * s;
        var mark = pos + new Vector2(26 * s, h / 2 + 1 * s);
        dl.AddBezierCubic(mark + new Vector2(0, -6 * s), mark + new Vector2(0, 4 * s), mark + new Vector2(4 * s, 6 * s), mark + new Vector2(12 * s, 6 * s), Palette.U32(Palette.WithAlpha(Palette.Accent, 0.7f)), 2f * s);
        dl.AddCircleFilled(mark + new Vector2(0, -7 * s), 3.5f * s, Palette.U32(Palette.SupplyColor(Logic.Planning.Supply.Gather)));
        dl.AddCircleFilled(mark + new Vector2(14 * s, 6 * s), 4.5f * s, Palette.U32(Palette.Accent));
        using (Ui.F.Title.Push())
            dl.AddText(pos + new Vector2(48 * s, (h - ImGui.GetTextLineHeight()) / 2), Palette.U32(Palette.Text), "Provenance");

        // The list scrolls with the wheel when the window is too short for it; the version stays at the bottom.
        var listTop = pos.Y + h + 2 * s;
        var listBottom = pos.Y + size.Y - 40 * s;
        ImGui.SetCursorScreenPos(new Vector2(pos.X, listTop));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        if (ImGui.BeginChild("##nav", new Vector2(w, listBottom - listTop), false, ImGuiWindowFlags.NoScrollbar))
            DrawNav(w, s);
        ImGui.EndChild();
        ImGui.PopStyleVar();

        DrawVersionLine(dl, new Vector2(pos.X + 26 * s, pos.Y + size.Y - 20 * s), s);
    }

    /// <summary>
    /// The version, and beside it a small bug that copies the bug report (the debug log and what the run is doing),
    /// the same as the button in Settings; for a moment after, it turns into a tick and says it's copied.
    /// </summary>
    private void DrawVersionLine(ImDrawListPtr dl, Vector2 start, float s)
    {
        float textW;
        using (Ui.F.Small.Push())
        {
            var version = "Version " + Plugin.Version;
            textW = ImGui.CalcTextSize(version).X;
            dl.AddText(new Vector2(start.X, start.Y - ImGui.GetTextLineHeight() / 2), Palette.U32(Palette.TextFaint), version);
        }

        var d = 22 * s;
        var bmin = new Vector2(start.X + textW + 6 * s, start.Y - d / 2);
        ImGui.SetCursorScreenPos(bmin);
        if (ImGui.InvisibleButton("##sidebarbugreport", new Vector2(d)))
        {
            ImGui.SetClipboardText(Data.BugReport.BuildCompressed(plugin).Text);
            reportCopiedAt = DateTime.UtcNow;
        }
        var hovered = ImGui.IsItemHovered();
        if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        var copied = (DateTime.UtcNow - reportCopiedAt).TotalSeconds < CopiedSeconds;
        Ui.Tooltip(copied ? "Bug report copied. Paste it into your report."
            : "Copy bug report: the debug log and what Provenance is doing right now, without your character's name, world or retainers.");

        var hover = Ui.Fade(ImGui.GetID("##sidebarbughover"), hovered ? 1f : 0f, 22f);
        var c = bmin + new Vector2(d / 2);
        if (hover > 0.01f) dl.AddCircleFilled(c, d / 2, Palette.U32(Palette.WithAlpha(Palette.Raised, hover)));
        var done = Ui.Fade(ImGui.GetID("##sidebarbugdone"), copied ? 1f : 0f, 18f);
        using (Ui.F.IconSmall.Push())
        {
            // The bug fades out as the tick fades in, and back.
            var bug = FontAwesomeIcon.Bug.ToIconString();
            var bs = ImGui.CalcTextSize(bug);
            dl.AddText(c - bs / 2, Palette.U32(Palette.WithAlpha(Palette.Mix(Palette.TextFaint, Palette.Text, hover), 1f - done)), bug);
            if (done > 0.01f)
            {
                var tick = FontAwesomeIcon.Check.ToIconString();
                var ts = ImGui.CalcTextSize(tick);
                dl.AddText(c - ts / 2, Palette.U32(Palette.WithAlpha(Palette.Accent, done)), tick);
            }
        }
        if (done > 0.01f)
            using (Ui.F.Small.Push())
                dl.AddText(new Vector2(bmin.X + d + 4 * s, start.Y - ImGui.GetTextLineHeight() / 2), Palette.U32(Palette.WithAlpha(Palette.Accent, done)), "Copied");
    }

    private void DrawNav(float w, float s)
    {
        var dl = ImGui.GetWindowDrawList();
        var origin = ImGui.GetCursorScreenPos();
        var x0 = origin.X + 12 * s;
        var rowW = w - 24 * s;
        var rowH = RowHeight * s;
        var step = rowH + RowGap * s;
        var indent = ChildIndent * s;
        var open = plugin.Config.Window.OpenNav;

        // A page picked inside a closed group (a command, Settings from Dalamud's list) opens its group.
        if (selected != openedFor)
        {
            openedFor = selected;
            if (groups[GroupOf(selected)].Caption is { } home && !open.Contains(home)) { open.Add(home); plugin.Config.Save(); }
        }

        // Layout first, so the pill can be drawn under the rows. A group is a row of its own; its pages sit indented
        // under it and are revealed top down as it opens. The pill sits on the open page, or on its group's row
        // while the group is closed.
        var rowY = new float[pages.Count];
        var parents = new List<(float Y, float Open, bool HasSelected)>();
        var pillY = 0f;
        var pillX = x0;
        var y = 0f;
        var index = 0;
        for (var g = 0; g < groups.Count; g++)
        {
            var group = groups[g];
            if (group.Caption is not { } caption)
            {
                foreach (var _ in group.Pages)
                {
                    if (index == selected) pillY = y;
                    rowY[index++] = y;
                    y += step;
                }
                continue;
            }
            var parentY = y;
            y += step;
            var opened = Ui.Ease(ImGui.GetID("##navgroup" + g), open.Contains(caption) ? 1f : 0f, CollapseSpeed);
            var hasSelected = false;
            for (var k = 0; k < group.Pages.Length; k++)
            {
                if (index == selected)
                {
                    hasSelected = true;
                    if (opened > 0.5f) { pillY = y + k * step; pillX = x0 + indent; }
                    else pillY = parentY;
                }
                rowY[index++] = y + k * step;
            }
            y += group.Pages.Length * step * opened;
            parents.Add((parentY, opened, hasSelected));
        }

        DrawPill(dl, origin, pillX, x0 + rowW, pillY, rowH, s);

        index = 0;
        var p = 0;
        for (var g = 0; g < groups.Count; g++)
        {
            var group = groups[g];
            if (group.Caption == null)
            {
                foreach (var _ in group.Pages)
                {
                    DrawRow(dl, index, new Vector2(x0, origin.Y + rowY[index]), new Vector2(rowW, rowH), s, true, false);
                    index++;
                }
                continue;
            }
            var (parentY, opened, hasSelected) = parents[p++];
            DrawParentRow(dl, g, new Vector2(x0, origin.Y + parentY), new Vector2(rowW, rowH), s, opened, hasSelected);
            var first = index;
            index += group.Pages.Length;
            if (opened < 0.01f) continue;

            // The pages, shown through the opening; a guide line on the left joins them to their group.
            var top = origin.Y + parentY + step;
            var full = group.Pages.Length * step - RowGap * s;
            ImGui.PushClipRect(new Vector2(x0, top), new Vector2(x0 + rowW, top + full * opened), true);
            var vtx = dl.VtxBuffer.Size;
            var guideX = x0 + GuideX * s;
            dl.AddLine(new Vector2(guideX, top + 2 * s), new Vector2(guideX, top + full - 2 * s), Palette.U32(Palette.Line), 1 * s);
            for (var i = first; i < index; i++)
                DrawRow(dl, i, new Vector2(x0 + indent, origin.Y + rowY[i]), new Vector2(rowW - indent, rowH), s, opened >= 0.99f, true);
            if (opened < 0.99f) Shift(dl, vtx, 0f, opened);
            ImGui.PopClipRect();
        }

        ImGui.SetCursorScreenPos(origin + new Vector2(0, y));
        ImGui.Dummy(new Vector2(1, 6 * s));
    }

    /// <summary>The group a page is in.</summary>
    private int GroupOf(int page)
    {
        var n = 0;
        for (var g = 0; g < groups.Count; g++)
        {
            n += groups[g].Pages.Length;
            if (page < n) return g;
        }
        return groups.Count - 1;
    }

    /// <summary>
    /// A group's row: its icon and name like a page, and a chevron that turns from pointing right (closed) to down
    /// (open). A click opens or closes it. Holding the open page, its icon takes the accent; closed, a dot beside the
    /// chevron shows a run going or a count on one of its pages.
    /// </summary>
    private void DrawParentRow(ImDrawListPtr dl, int g, Vector2 min, Vector2 size, float s, float opened, bool hasSelected)
    {
        var group = groups[g];
        var caption = group.Caption!;
        var open = plugin.Config.Window.OpenNav;
        var max = min + size;

        ImGui.SetCursorScreenPos(min);
        if (ImGui.InvisibleButton("##navparent" + g, size))
        {
            if (!open.Remove(caption)) open.Add(caption);
            plugin.Config.Save();
        }
        var hovered = ImGui.IsItemHovered();
        var held = ImGui.IsItemActive();
        if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);

        // The pill is on this row while the group is closed over the open page: no hover fill on top of it then.
        var underPill = hasSelected && opened <= 0.5f;
        var hover = Ui.Fade(ImGui.GetID("##navparenthover" + g), hovered && !underPill ? (held ? 1f : 0.6f) : 0f, 22f);
        if (hover > 0.01f)
            dl.AddRectFilled(min, max, Palette.U32(Palette.WithAlpha(Palette.Raised, hover)), Ui.InputRadius * s);
        var on = Ui.Fade(ImGui.GetID("##navparenton" + g), hasSelected ? 1f : 0f, 16f);
        var lift = Math.Clamp(hover / 0.6f, 0f, 1f);

        var midY = min.Y + size.Y / 2;
        using (Ui.F.IconSmall.Push())
        {
            var glyph = group.Icon.ToIconString();
            var gs = ImGui.CalcTextSize(glyph);
            dl.AddText(new Vector2(min.X + 20 * s - gs.X / 2, midY - gs.Y / 2),
                Palette.U32(Palette.Mix(Palette.Mix(Palette.TextFaint, Palette.TextMuted, lift), Palette.Accent, on)), glyph);
        }
        dl.AddText(new Vector2(min.X + 38 * s, midY - ImGui.GetTextLineHeight() / 2),
            Palette.U32(Palette.Mix(Palette.Mix(Palette.TextMuted, Palette.Text, lift), Palette.Text, on)), caption);

        // The chevron, drawn as a line so it can turn: 0 points right, 1 points down.
        var c = new Vector2(max.X - 14 * s, midY);
        var (sin, cos) = MathF.SinCos(MathF.PI / 2 * (opened - 1f));
        Vector2 P(float x, float yy) => c + new Vector2(x * cos - yy * sin, x * sin + yy * cos) * s;
        var points = new[] { P(-3.5f, -1.75f), P(0f, 1.75f), P(3.5f, -1.75f) };
        dl.AddPolyline(ref points[0], points.Length, Palette.U32(Palette.Mix(Palette.TextFaint, Palette.TextMuted, lift)), ImDrawFlags.None, 1.5f * s);

        // Closed: what its pages would show (a run going, a count), as one dot beside the chevron.
        var closed = 1f - opened;
        if (closed > 0.01f)
        {
            Vector4? signal = null;
            foreach (var page in group.Pages)
            {
                if (page.Live is { } live) { signal = live.Color; break; }
                if (page.Badge is { Count: > 0 } badge) signal ??= badge.Color;
            }
            if (signal is { } dot)
                dl.AddCircleFilled(new Vector2(c.X - 14 * s, midY), 3f * s, Palette.U32(Palette.WithAlpha(dot, closed)));
        }
    }

    /// <summary>
    /// The raised pill behind the selected row. On its way to a new row the leading edge moves faster than the
    /// trailing one, so it stretches toward where it's going and settles back to a row's height on arrival.
    /// </summary>
    private void DrawPill(ImDrawListPtr dl, Vector2 origin, float left, float right, float targetTop, float rowH, float s)
    {
        var targetBottom = targetTop + rowH;
        if (pillTop is not { } top || Ui.ReduceMotion)
        {
            top = targetTop;
            pillBottom = targetBottom;
            pillLeft = left;
        }
        else
        {
            var dt = ImGui.GetIO().DeltaTime;
            var lead = 1f - MathF.Exp(-26f * dt);
            var trail = 1f - MathF.Exp(-13f * dt);
            var down = targetTop > top;
            top += (targetTop - top) * (down ? trail : lead);
            pillBottom += (targetBottom - pillBottom) * (down ? lead : trail);
            if (MathF.Abs(targetTop - top) < 0.25f) top = targetTop;
            if (MathF.Abs(targetBottom - pillBottom) < 0.25f) pillBottom = targetBottom;
            // Into a group's indented pages and back out: the left edge slides along.
            pillLeft += (left - pillLeft) * lead;
            if (MathF.Abs(left - pillLeft) < 0.25f) pillLeft = left;
        }
        pillTop = top;
        var min = new Vector2(pillLeft, origin.Y + top);
        var max = new Vector2(right, origin.Y + pillBottom);
        dl.AddRectFilled(min, max, Palette.U32(Palette.Raised), Ui.InputRadius * s);
        // A hairline of light along the top edge, so it reads as raised rather than painted on.
        dl.AddLine(min + new Vector2(Ui.InputRadius * s, 0.5f * s), new Vector2(max.X - Ui.InputRadius * s, min.Y + 0.5f * s), Palette.U32(Palette.WithAlpha(Palette.Text, 0.05f)), 1 * s);
    }

    /// <summary>A page's row; a group's page (<paramref name="child"/>) goes without its icon, with an accent mark on the guide line when open.</summary>
    private void DrawRow(ImDrawListPtr dl, int i, Vector2 min, Vector2 size, float s, bool clickable, bool child)
    {
        var page = pages[i];
        var max = min + size;
        var hovered = false;
        var held = false;
        if (clickable)
        {
            ImGui.SetCursorScreenPos(min);
            if (ImGui.InvisibleButton("##navrow" + i, size)) selected = i;
            hovered = ImGui.IsItemHovered();
            held = ImGui.IsItemActive();
        }
        if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        var isSelected = i == selected;

        // Hover and press: a soft fill on the row (the selected row already sits on the pill).
        var hover = Ui.Fade(ImGui.GetID("##navhover" + i), hovered && !isSelected ? (held ? 1f : 0.6f) : 0f, 22f);
        if (hover > 0.01f)
            dl.AddRectFilled(min, max, Palette.U32(Palette.WithAlpha(Palette.Raised, hover)), Ui.InputRadius * s);
        var on = Ui.Fade(ImGui.GetID("##navon" + i), isSelected ? 1f : 0f, 16f);
        var lift = Math.Clamp(hover / 0.6f, 0f, 1f);

        var midY = min.Y + size.Y / 2;
        if (child)
        {
            // The open page's mark: a short accent bar over the guide line, growing from the middle.
            if (on > 0.01f)
            {
                var half = (size.Y / 2 - 7 * s) * on;
                var gx = min.X - (ChildIndent - GuideX) * s;
                dl.AddLine(new Vector2(gx, midY - half), new Vector2(gx, midY + half), Palette.U32(Palette.WithAlpha(Palette.Accent, on)), 2 * s);
            }
        }
        else
        {
            var iconColor = Palette.Mix(Palette.Mix(Palette.TextFaint, Palette.TextMuted, lift), Palette.Accent, on);
            using (Ui.F.IconSmall.Push())
            {
                var glyph = page.Icon.ToIconString();
                var gs = ImGui.CalcTextSize(glyph);
                dl.AddText(new Vector2(min.X + 20 * s - gs.X / 2, midY - gs.Y / 2), Palette.U32(iconColor), glyph);
            }
        }
        // A page not built yet sits a step quieter (still readable: about 5:1 on the sidebar) and says so on hover.
        var idleText = page.Placeholder ? Palette.Mix(Palette.TextMuted, Palette.TextFaint, 0.35f) : Palette.TextMuted;
        var textColor = Palette.Mix(Palette.Mix(idleText, Palette.Text, lift), Palette.Text, on);
        if (page.Placeholder && hovered) Ui.ShowTooltip("Not built yet: this page is a placeholder.");
        dl.AddText(new Vector2(min.X + (child ? 14 : 38) * s, midY - ImGui.GetTextLineHeight() / 2), Palette.U32(textColor), page.Title);

        var right = max.X - 10 * s;
        if (page.Badge is { Count: > 0 } badge)
        {
            using (Ui.F.Small.Push())
            {
                var label = badge.Count > 99 ? "99+" : badge.Count.ToString();
                var ls = ImGui.CalcTextSize(label);
                var bw = MathF.Max(ls.X + 12 * s, 20 * s);
                var bh = 18 * s;
                var bmin = new Vector2(right - bw, midY - bh / 2);
                dl.AddRectFilled(bmin, bmin + new Vector2(bw, bh), Palette.U32(Palette.WithAlpha(badge.Color, 0.18f)), bh / 2);
                dl.AddText(bmin + new Vector2((bw - ls.X) / 2, (bh - ls.Y) / 2), Palette.U32(badge.Color), label);
            }
        }
        else if (page.Live is { } live)
        {
            // A live run: a dot in its colour, breathing a ring outwards while it works.
            var c = new Vector2(right - 6 * s, midY);
            if (live.Pulse && !Ui.ReduceMotion)
            {
                var p = (float)(ImGui.GetTime() % 1.8 / 1.8);
                var grow = 1f - MathF.Pow(1f - p, 3f);
                dl.AddCircleFilled(c, (3.5f + 6f * grow) * s, Palette.U32(Palette.WithAlpha(live.Color, 0.45f * (1f - p))));
            }
            dl.AddCircleFilled(c, 3.5f * s, Palette.U32(live.Color));
        }
    }

    /// <summary>
    /// The small strip: what the run is doing, how far along it is, and its buttons. Everything else
    /// is one click away behind the expand button.
    /// </summary>
    private void DrawCompact(Vector2 pos, Vector2 size, float s)
    {
        var dl = ImGui.GetWindowDrawList();
        var runs = plugin.Runs;
        var pad = 18 * s;
        var x0 = pos.X + pad;
        var inner = size.X - pad * 2;

        // Top row: mark, name, expand and close.
        var mark = pos + new Vector2(pad + 2 * s, 24 * s);
        dl.AddBezierCubic(mark + new Vector2(0, -5 * s), mark + new Vector2(0, 3 * s), mark + new Vector2(3 * s, 5 * s), mark + new Vector2(10 * s, 5 * s), Palette.U32(Palette.WithAlpha(Palette.Accent, 0.7f)), 1.8f * s);
        dl.AddCircleFilled(mark + new Vector2(0, -6 * s), 3 * s, Palette.U32(Palette.SupplyColor(Logic.Planning.Supply.Gather)));
        dl.AddCircleFilled(mark + new Vector2(12 * s, 5 * s), 3.8f * s, Palette.U32(Palette.Accent));
        using (Ui.F.Strong.Push())
            dl.AddText(new Vector2(x0 + 24 * s, pos.Y + 24 * s - ImGui.GetTextLineHeight() / 2), Palette.U32(Palette.Text), "Provenance");
        ImGui.SetCursorScreenPos(new Vector2(pos.X + size.X - pad - 58 * s, pos.Y + 10 * s));
        if (Ui.IconButton("##expand", FontAwesomeIcon.ExpandAlt, "Full view", size: 28)) SetCompact(false);
        ImGui.SameLine(0, 2 * s);
        if (Ui.IconButton("##closec", FontAwesomeIcon.Times, "Close", size: 28)) IsOpen = false;

        // What's happening
        var (dot, headline, detail, fraction, progress) = CompactState();
        var y = pos.Y + 50 * s;
        dl.AddCircleFilled(new Vector2(x0 + 4 * s, y + ImGui.GetTextLineHeight() / 2), 4 * s, Palette.U32(dot));
        float hw;
        using (Ui.F.Strong.Push())
        {
            dl.AddText(new Vector2(x0 + 16 * s, y), Palette.U32(Palette.Text), headline);
            hw = ImGui.CalcTextSize(headline).X;
        }
        if (detail.Length > 0)
        {
            var room = inner - 16 * s - hw - 12 * s;
            var text = detail;
            while (text.Length > 4 && ImGui.CalcTextSize(text).X > room) text = text[..^2].TrimEnd() + "…";
            dl.AddText(new Vector2(x0 + 16 * s + hw + 12 * s, y), Palette.U32(Palette.TextMuted), text);
        }

        // Progress
        y += 28 * s;
        if (fraction is { } f)
        {
            // The text keeps its width; the bar takes what's left (at least a third of the row).
            float pw;
            var text = progress;
            using (Ui.F.Small.Push())
            {
                var maxText = inner * 0.66f - 12 * s;
                while (text.Length > 4 && ImGui.CalcTextSize(text).X > maxText) text = text[..^2].TrimEnd() + "…";
                pw = ImGui.CalcTextSize(text).X;
            }
            ImGui.SetCursorScreenPos(new Vector2(x0, y + 4 * s));
            Ui.Bar("##compactbar", f, dot, Math.Max(40 * s, inner - pw - 14 * s), 6);
            using (Ui.F.Small.Push()) dl.AddText(new Vector2(x0 + inner - pw, y), Palette.U32(Palette.TextMuted), text);
        }
        else if (progress.Length > 0)
        {
            using (Ui.F.Small.Push()) dl.AddText(new Vector2(x0, y), Palette.U32(Palette.TextMuted), progress);
        }

        // Buttons: the same ones the Run page offers (the Cosmic loop's while that's what's going, or set up with no order).
        var run = pages.OfType<Modules.Orders.UI.RunPage>().FirstOrDefault();
        if (run == null) return;
        var actions = TribeCompact ? TribeCompactActions()
            : DeliveryCompact ? DeliveryCompactActions()
            : CosmicCompact ? CosmicCompactActions() : run.Actions.ToList();
        var bx = pos.X + size.X - pad;
        var by = pos.Y + size.Y - pad - 34 * s;
        for (var i = actions.Count - 1; i >= 0; i--)
        {
            var a = actions[i];
            bx -= Ui.ButtonWidth(a.Label, a.Icon);
            ImGui.SetCursorScreenPos(new Vector2(bx, by));
            if (Ui.Button(a.Label, a.Kind, a.Icon, enabled: a.Enabled, tooltip: a.Tooltip, id: "##compactaction" + i)) a.OnClick();
            bx -= 8 * s;
        }
    }

    /// <summary>The compact strip shows the Cosmic loop: it's going, or it's set up, there's no order run or order, and it was run last (or nothing else was).</summary>
    private bool CosmicCompact => plugin.CosmicLoop.Active
        || !DeliveryCompact && !TribeCompact && plugin.Runs.Phase == Modules.Orders.Run.RunPhase.Idle && plugin.Config.Order.IsEmpty && plugin.Config.Cosmic.Classes.Any(c => c is >= 8 and <= 15);

    /// <summary>The compact strip shows the custom deliveries: they're going, or they were run last and nothing else is going.</summary>
    private bool DeliveryCompact => plugin.DeliveryLoop.Active
        || !plugin.CosmicLoop.Active && !plugin.TribeLoop.Active && plugin.Runs.Phase == Modules.Orders.Run.RunPhase.Idle && plugin.Config.LastLoop == "deliveries";

    /// <summary>The compact strip shows the allied society run: it's going, or it was run last and nothing else is going.</summary>
    private bool TribeCompact => plugin.TribeLoop.Active
        || !plugin.CosmicLoop.Active && !plugin.DeliveryLoop.Active && plugin.Runs.Phase == Modules.Orders.Run.RunPhase.Idle && plugin.Config.LastLoop == "tribes";

    private List<Pages.FooterAction> CosmicCompactActions()
    {
        var loop = plugin.CosmicLoop;
        if (loop.Active) return Modules.Cosmic.UI.CosmicPage.CosmicRunActions(loop).ToList();
        return new List<Pages.FooterAction>
        {
            new("Start", Ui.Kind.Primary, FontAwesomeIcon.Play, () =>
            {
                if (loop.Start() is { } why) Services.Chat.PrintError("[Provenance] Can't start Cosmic Exploration: " + why);
            }, Tooltip: "Starts the Cosmic Exploration loop."),
        };
    }

    private (Vector4 Dot, string Headline, string Detail, float? Fraction, string Progress) CosmicCompactState()
    {
        var loop = plugin.CosmicLoop;
        var s = plugin.Config.Cosmic;
        var credits = Modules.Cosmic.Game.Cosmic.Credits;
        float? fraction = s.Goal == Modules.Cosmic.CosmicGoal.Cosmocredits && s.CreditsTarget > 0 ? Math.Clamp((float)credits / s.CreditsTarget, 0f, 1f) : null;
        var goal = s.Goal == Modules.Cosmic.CosmicGoal.Cosmocredits ? $"{credits:N0} of {s.CreditsTarget:N0} Cosmocredits" : $"{credits:N0} Cosmocredits";
        if (!loop.Active)
            return (Palette.TextFaint, "Cosmic Exploration", "not running", fraction, goal);
        var detail = loop.Paused ? "paused" : loop.Pausing ? "pausing after this craft" : loop.Mission is { } m ? m.Label : loop.Status;
        var parts = $"{loop.Missions} {(loop.Missions == 1 ? "mission" : "missions")}, +{loop.Earned:N0}";
        return (loop.Paused || loop.Pausing ? Palette.Warn : Palette.Accent, "Cosmic Exploration", detail, fraction, $"{goal}, {parts}");
    }

    private List<Pages.FooterAction> DeliveryCompactActions()
    {
        var loop = plugin.DeliveryLoop;
        if (loop.Active) return Modules.Deliveries.UI.DeliveriesPage.DeliveryRunActions(loop).ToList();
        return new List<Pages.FooterAction>
        {
            new("Start", Ui.Kind.Primary, FontAwesomeIcon.Play, () =>
            {
                if (loop.Start() is { } why) Services.Chat.PrintError("[Provenance] Can't start the custom deliveries: " + why);
            }, Tooltip: "Starts the custom deliveries."),
        };
    }

    /// <summary>The compact strip for the custom deliveries.</summary>
    private (Vector4 Dot, string Headline, string Detail, float? Fraction, string Progress) DeliveryCompactState()
    {
        var loop = plugin.DeliveryLoop;
        if (!loop.Active)
            return (Palette.TextFaint, "Custom Deliveries", "not running", null, $"{Modules.Deliveries.Game.Deliveries.Remaining} of {Modules.Deliveries.Game.Deliveries.WeeklyAllowance} left this week");
        var detail = loop.Paused ? "paused" : loop.Pausing ? "pausing after this craft" : loop.Visiting is { } c ? c.Name : loop.Status;
        float? fraction = loop.Planned > 0 ? Math.Clamp(loop.DeliveredThisRound / (float)loop.Planned, 0f, 1f) : null;
        return (loop.Paused || loop.Pausing ? Palette.Warn : Palette.Accent, "Custom Deliveries", detail, fraction,
            $"{loop.Delivered} delivered, {Modules.Deliveries.Game.Deliveries.Remaining} left this week");
    }

    private List<Pages.FooterAction> TribeCompactActions()
    {
        var loop = plugin.TribeLoop;
        if (loop.Active) return Modules.Tribes.UI.TribesPage.TribeRunActions(loop).ToList();
        return new List<Pages.FooterAction>
        {
            new("Start", Ui.Kind.Primary, FontAwesomeIcon.Play, () =>
            {
                if (loop.Start() is { } why) Services.Chat.PrintError("[Provenance] Can't start the allied society run: " + why);
            }, Tooltip: "Accepts today's planned dailies at each society and does them."),
        };
    }

    /// <summary>The compact strip for the allied society run: the society visited (or that it waits for you), and the dailies done.</summary>
    private (Vector4 Dot, string Headline, string Detail, float? Fraction, string Progress) TribeCompactState()
    {
        var loop = plugin.TribeLoop;
        var left = $"{Modules.Tribes.Game.Tribes.AllowancesLeft} of {Modules.Tribes.Game.Tribes.DailyAllowance} allowances left today";
        if (!loop.Active)
            return (Palette.TextFaint, "Tribes", "not running", null, Modules.Tribes.Game.Tribes.Ready ? left : "");
        var detail = loop.Waiting != null ? loop.WaitingForCutscene ? "paused for a cutscene" : "waiting for you"
            : loop.Paused ? "paused" : loop.Pausing ? "pausing after this craft or node" : loop.Visiting is { } t ? t.Name : loop.Status;
        var total = loop.Completed + loop.Plan.Count;
        float? fraction = total > 0 ? Math.Clamp(loop.Completed / (float)total, 0f, 1f) : null;
        return (loop.Paused || loop.Pausing ? Palette.Warn : Palette.Accent, "Tribes", detail, fraction,
            $"{loop.Completed} of {total} {(total == 1 ? "daily" : "dailies")} done, {left}");
    }

    private (Vector4 Dot, string Headline, string Detail, float? Fraction, string Progress) CompactState()
    {
        if (TribeCompact) return TribeCompactState();
        if (DeliveryCompact) return DeliveryCompactState();
        if (CosmicCompact) return CosmicCompactState();
        var runs = plugin.Runs;
        var catalog = plugin.Plans.Catalog;
        var plan = plugin.Plans.Plan;
        if (runs.Phase == Modules.Orders.Run.RunPhase.Idle)
        {
            var order = plugin.Config.Order;
            return (Palette.TextFaint, "Not running", order.IsEmpty ? "the order is empty" : order.Name,
                null, order.IsEmpty ? "" : plan.Missing.Count > 0 ? $"{plan.Missing.Count} items to get yourself first"
                    : $"{plan.CraftSteps.Sum(l => l.Crafts)} crafts planned, " + Logic.Estimating.Estimator.Describe(plugin.Plans.Estimate.Total));
        }

        var dot = runs.Phase switch
        {
            Modules.Orders.Run.RunPhase.Running => Palette.Accent,
            Modules.Orders.Run.RunPhase.Pausing or Modules.Orders.Run.RunPhase.Paused or Modules.Orders.Run.RunPhase.Stopping => Palette.Warn,
            Modules.Orders.Run.RunPhase.Finished => Palette.Accent,
            _ => Palette.Danger,
        };
        if (runs.Crafting && runs.Crafter.CraftsTotal > 0)
        {
            var c = runs.Crafter;
            var detail = c.Current is { } cur && catalog != null
                ? $"{catalog.ItemName(cur.Recipe.ItemId)}, craft {Math.Min(c.DoneThisRecipe + 1, cur.Crafts)} of {cur.Crafts}" + (c.CurrentAction.Length > 0 ? ", " + c.CurrentAction : "")
                : runs.Detail;
            return (dot, runs.Headline, detail, c.CraftsDone / (float)c.CraftsTotal, $"{c.CraftsDone} of {c.CraftsTotal} crafts" + TimeLeftText());
        }
        var targets = runs.Targets;
        if (targets.Count > 0)
        {
            // Kinds of materials done: "2 of 3 gathered", "1 of 2 caught", "3 of 5 gathered or caught".
            var got = targets.Count(t => runs.Left(t) == 0);
            return (dot, runs.Headline, runs.Detail, got / (float)targets.Count, $"{got} of {targets.Count} {Modules.Orders.Run.RunEngine.GotWord(targets)}" + TimeLeftText());
        }
        return (dot, runs.Headline, runs.Detail, null, "");
    }

    private string TimeLeftText()
        => plugin.Runs.TimeLeft() is { } left && left > TimeSpan.Zero ? ", " + Logic.Estimating.Estimator.Describe(left).Replace("about ", "") + " left" : "";

    /// <summary>The action bar under the page: its status on the left, its buttons on the right. They fade in with the page.</summary>
    private static void DrawFooter(Page page, Vector2 pos, Vector2 size, float s, float alpha)
    {
        var dl = ImGui.GetWindowDrawList();
        var h = FooterHeight * s;
        var top = pos.Y + size.Y - h;
        dl.AddRectFilled(new Vector2(pos.X, top), pos + size, Palette.U32(Palette.Surface), 16 * s, ImDrawFlags.RoundCornersBottomRight);
        dl.AddLine(new Vector2(pos.X, top), new Vector2(pos.X + size.X, top), Palette.U32(Palette.Line), 1 * s);

        var first = dl.VtxBuffer.Size;
        if (page.Status is { } status)
        {
            var c = new Vector2(pos.X + 32 * s, top + h / 2);
            dl.AddCircleFilled(c, 4 * s, Palette.U32(status.Color));
            dl.AddText(new Vector2(c.X + 12 * s, top + (h - ImGui.GetTextLineHeight()) / 2), Palette.U32(Palette.Text), status.Text);
        }

        var actions = page.Actions.ToList();
        var x = pos.X + size.X - 28 * s;
        var by = top + (h - 34 * s) / 2;
        for (var i = actions.Count - 1; i >= 0; i--)
        {
            var a = actions[i];
            x -= Ui.ButtonWidth(a.Label, a.Icon);
            ImGui.SetCursorScreenPos(new Vector2(x, by));
            if (Ui.Button(a.Label, a.Kind, a.Icon, enabled: a.Enabled, tooltip: a.Tooltip, id: "##footer" + i)) a.OnClick();
            x -= 10 * s;
        }
        Shift(dl, first, 0f, alpha);
    }
}
