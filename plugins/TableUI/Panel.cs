using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.Utility;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace TableUI;

/// <summary>
/// The window of a Gold Saucer table plugin (Tenpai, Gambit), laid out like Provenance's (sidebar, page of cards, action bar, compact card) in
/// the table plugins' own colours, with the plugin's own icon as its mark. Every size is in design units times <see cref="S"/>.
/// </summary>
internal sealed partial class Panel : IDisposable
{
    public enum Kind { Primary, Secondary, Ghost, Danger }

    private const float SidebarWidth = 204, TopBar = 56, ActionBar = 66, Column = 760, CardPad = 18, CardGap = 14;
    private const float CompactPad = 18;

    private readonly IDalamudPluginInterface plugin;
    private readonly ITextureProvider textures;
    private readonly Preferences prefs;
    private readonly bool german;
    private readonly IFontHandle body, strong, small, title, display, icon;
    private int page;
    private float cardRight;

    public Panel(IDalamudPluginInterface plugin, ITextureProvider textures, Preferences prefs, bool german)
    {
        this.plugin = plugin;
        this.textures = textures;
        this.prefs = prefs;
        this.german = german;
        body = Font(400, 14);
        strong = Font(700, 14);
        small = Font(400, 12);
        title = Font(800, 20);
        display = Font(800, 26);
        icon = plugin.UiBuilder.FontAtlas.NewDelegateFontHandle(e => e.OnPreBuild(tk =>
            tk.AddFontAwesomeIconFont(new SafeFontConfig { SizePx = 14 })));
    }

    private IFontHandle Font(int weight, int size) =>
        plugin.UiBuilder.FontAtlas.NewDelegateFontHandle(e => e.OnPreBuild(tk =>
            tk.AddFontFromFile(Path.Combine(plugin.AssemblyLocation.DirectoryName!, "Resources", "Fonts",
                $"Nunito-{weight}.ttf"), new SafeFontConfig { SizePx = size })));

    public void Dispose()
    {
        body.Dispose(); strong.Dispose(); small.Dispose(); title.Dispose(); display.Dispose(); icon.Dispose();
    }

    public string L(string en, string de) => (prefs.Language == 2 || prefs.Language == 0 && german) ? de : en;
    public void Settings() { page = -1; prefs.Compact = false; Save(); }
    public void Save() => plugin.SavePluginConfig(prefs);
    public bool Compact => prefs.Compact;
    public static float S => ImGuiHelpers.GlobalScale;
    /// <summary>Copies the bug report (set by the host); the Settings page offers it.</summary>
    public Action? CopyReport { get; init; }
    private long copiedAt = long.MinValue / 2;

    // ------------------------------------------------------------------ colours (the table plugins' scheme, dark and light)

    private static Vector4 Rgb(int rgb) => new((rgb >> 16) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f, 1);
    private static Vector4 Alpha(Vector4 c, float a) => c with { W = a };
    private static uint U32(Vector4 c) => ImGui.GetColorU32(c);
    public Vector4 Ink => Rgb(prefs.Light ? 0x101927 : 0xf3f6fb);
    private Vector4 Back => Rgb(prefs.Light ? 0xf6f8fc : 0x0c0e13);
    private Vector4 Rail => Rgb(prefs.Light ? 0xe9eff7 : 0x13161d);
    private Vector4 Surface => Rgb(prefs.Light ? 0xffffff : 0x191d25);
    private Vector4 Raised => Rgb(prefs.Light ? 0xe2ebf5 : 0x252e3c);
    private Vector4 RaisedHover => Rgb(prefs.Light ? 0xd3e0ee : 0x2f3a4b);
    private Vector4 Line => Alpha(Ink, 0.07f);
    public Vector4 Accent => Rgb(prefs.Light ? 0x075fb0 : 0x60b8ff);
    private Vector4 AccentHover => Rgb(prefs.Light ? 0x0a6ec9 : 0x7fc6ff);
    private Vector4 OnAccent => Rgb(prefs.Light ? 0xffffff : 0x07121f);
    public Vector4 Muted => Rgb(prefs.Light ? 0x48586e : 0xa4afbf);
    public Vector4 Faint => Rgb(prefs.Light ? 0x7a889b : 0x6f7a8b);
    /// <summary>Kept for the pages: the accent's tint behind a chosen thing.</summary>
    public Vector4 Selected => Rgb(prefs.Light ? 0xdceeff : 0x172d44);
    public Vector4 Warning => Rgb(prefs.Light ? 0xb4243c : 0xff9aab);

    // ------------------------------------------------------------------ text

    public static void Gap(float height = 4) => ImGui.Dummy(new Vector2(0, height * S));

    public static void Text(string text, Vector4 colour)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, colour);
        ImGui.PushTextWrapPos(WrapAt());
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
        ImGui.PopStyleColor();
    }

    // Inside a card, text wraps at the card's padding; elsewhere at the window's edge.
    private static float wrapRight;
    private static float WrapAt()
    {
        var x = wrapRight > 0 ? wrapRight - ImGui.GetWindowPos().X : ImGui.GetWindowWidth() - 16 * S;
        return MathF.Max(x, ImGui.GetCursorPosX() + 40 * S);
    }

    /// <summary>A card's title (Title type), or the page's heading when <paramref name="large"/>.</summary>
    public void Heading(string text, bool large = false)
    {
        using var font = (large ? display : title).Push();
        Text(text, Ink);
    }

    /// <summary>Strong text, for a row's name.</summary>
    public void Strong(string text, Vector4? colour = null)
    {
        using var font = strong.Push();
        Text(text, colour ?? Ink);
    }

    /// <summary>Small muted text, for details under a row.</summary>
    public void Small(string text, Vector4? colour = null)
    {
        using var font = small.Push();
        Text(text, colour ?? Muted);
    }

    /// <summary>The text in the strong font cut to <paramref name="width"/>, ending in "..." where it was cut.</summary>
    public string Fit(string text, float width)
    {
        using var font = strong.Push();
        if (ImGui.CalcTextSize(text).X <= width) return text;
        for (int n = text.Length - 1; n > 0; n--)
            if (ImGui.CalcTextSize(text[..n].TrimEnd() + "...").X <= width) return text[..n].TrimEnd() + "...";
        return "...";
    }

    /// <summary>The width left on the current line inside a card (or the page).</summary>
    public float Remaining() => (cardRight > 0 ? cardRight : ImGui.GetWindowPos().X + ImGui.GetWindowWidth() - 16 * S) - ImGui.GetCursorScreenPos().X;

    private static void Tip(string text)
    {
        if (!ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) return;
        ImGui.BeginTooltip();
        ImGui.PushTextWrapPos(320 * S);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
        ImGui.EndTooltip();
    }

    // ------------------------------------------------------------------ cards

    /// <summary>A rounded card on the page, padded 18, at most 760 wide, 14 before the next.</summary>
    public void Card(string id, Action draw)
    {
        ImGui.PushID(id);
        var pos = ImGui.GetCursorScreenPos();
        var width = MathF.Min(ImGui.GetContentRegionAvail().X, Column * S);
        if (Compact) width = ImGui.GetContentRegionAvail().X;
        var list = ImGui.GetWindowDrawList();
        var pad = (Compact ? 14 : CardPad) * S;
        var (outerWrap, outerRight) = (wrapRight, cardRight);
        wrapRight = cardRight = pos.X + width - pad;
        list.ChannelsSplit(2);
        list.ChannelsSetCurrent(1);
        ImGui.SetCursorScreenPos(pos + new Vector2(pad));
        ImGui.BeginGroup();
        try { draw(); }
        finally
        {
            ImGui.EndGroup();
            float bottom = ImGui.GetItemRectMax().Y + pad;
            list.ChannelsSetCurrent(0);
            list.AddRectFilled(pos, new Vector2(pos.X + width, bottom), U32(Surface), 14 * S);
            list.ChannelsMerge();
            (wrapRight, cardRight) = (outerWrap, outerRight);
            ImGui.SetCursorScreenPos(pos);
            ImGui.Dummy(new Vector2(width, bottom - pos.Y + (Compact ? 10 : CardGap) * S - ImGui.GetStyle().ItemSpacing.Y));
            ImGui.PopID();
        }
    }

    // ------------------------------------------------------------------ controls

    private float TextWidth(IFontHandle font, string text)
    {
        using var f = font.Push();
        return ImGui.CalcTextSize(text).X;
    }

    /// <summary>A pill button, 34 high. Disabled buttons still show their tooltip so they can say why.</summary>
    public bool Button(string label, Kind kind = Kind.Secondary, float width = 0, bool enabled = true, string? tooltip = null)
    {
        var s = S;
        var h = 34 * s;
        var w = width > 0 ? width * s : TextWidth(strong, label) + 36 * s;
        var pos = ImGui.GetCursorScreenPos();
        var pressed = ImGui.InvisibleButton("##btn" + label, new Vector2(w, h)) && enabled;
        var hovered = ImGui.IsItemHovered() && enabled;
        var held = ImGui.IsItemActive() && enabled;
        if (tooltip != null) Tip(tooltip);
        var (bg, fg) = kind switch
        {
            Kind.Primary => (hovered ? AccentHover : Accent, OnAccent),
            Kind.Danger => (Alpha(Warning, hovered ? 0.28f : 0.18f), Warning),
            Kind.Ghost => (hovered ? Raised : Vector4.Zero, Ink),
            _ => (hovered ? RaisedHover : Raised, Ink),
        };
        if (!enabled)
        {
            bg = kind == Kind.Primary ? Alpha(Accent, 0.22f) : Alpha(bg, bg.W * 0.5f);
            fg = kind == Kind.Primary ? Alpha(OnAccent, 0.9f) : Faint;
        }
        var inset = held ? new Vector2(w, h) * 0.015f : Vector2.Zero;
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(pos + inset, pos + new Vector2(w, h) - inset, U32(bg), h / 2);
        if (ImGui.IsItemFocused() && ImGui.GetIO().NavVisible)
            dl.AddRect(pos - new Vector2(2 * s), pos + new Vector2(w, h) + new Vector2(2 * s), U32(Accent), h / 2 + 2 * s, ImDrawFlags.None, 1.5f * s);
        using (strong.Push())
        {
            var size = ImGui.CalcTextSize(label);
            dl.AddText(pos + new Vector2((w - size.X) / 2, (h - size.Y) / 2), U32(fg), label);
        }
        return pressed;
    }

    /// <summary>A round icon-only button. Always names its action in a tooltip.</summary>
    public bool IconButton(string id, FontAwesomeIcon glyph, string tooltip, float size = 30)
    {
        var d = size * S;
        var pos = ImGui.GetCursorScreenPos();
        var pressed = ImGui.InvisibleButton(id, new Vector2(d));
        var hovered = ImGui.IsItemHovered();
        Tip(tooltip);
        var dl = ImGui.GetWindowDrawList();
        if (hovered) dl.AddCircleFilled(pos + new Vector2(d / 2), d / 2, U32(Raised));
        using (icon.Push())
        {
            var text = glyph.ToIconString();
            var isz = ImGui.CalcTextSize(text);
            dl.AddText(pos + (new Vector2(d) - isz) / 2, U32(hovered ? Ink : Muted), text);
        }
        return pressed;
    }

    /// <summary>A rounded tick box with its label, and an optional muted line under it. The whole row is the target.</summary>
    public bool Checkbox(string label, ref bool value, string? description = null)
    {
        var s = S;
        var box = 18 * s;
        var start = ImGui.GetCursorScreenPos();
        var avail = MathF.Max(Remaining(), 120 * s);
        float labelH;
        using (body.Push()) labelH = ImGui.GetTextLineHeight();
        var descH = 0f;
        if (description != null)
            using (small.Push()) descH = ImGui.CalcTextSize(description, false, avail - box - 12 * s).Y + 2 * s;
        var clicked = ImGui.InvisibleButton("##cb" + label, new Vector2(avail, MathF.Max(box, labelH) + descH));
        var hovered = ImGui.IsItemHovered();
        if (clicked) value = !value;
        var dl = ImGui.GetWindowDrawList();
        var boxMin = start + new Vector2(0, (labelH - box) / 2 + 1 * s);
        dl.AddRectFilled(boxMin, boxMin + new Vector2(box), U32(value ? Accent : hovered ? RaisedHover : Raised), 6 * s);
        if (value)
        {
            var c = U32(OnAccent);
            dl.AddLine(boxMin + new Vector2(4.5f, 9.5f) * s, boxMin + new Vector2(7.8f, 12.8f) * s, c, 2.2f * s);
            dl.AddLine(boxMin + new Vector2(7.8f, 12.8f) * s, boxMin + new Vector2(13.5f, 5.5f) * s, c, 2.2f * s);
        }
        else dl.AddRect(boxMin, boxMin + new Vector2(box), U32(hovered ? Muted : Faint), 6 * s, ImDrawFlags.None, 1.5f * s);
        var tx = start.X + box + 12 * s;
        using (body.Push()) dl.AddText(new Vector2(tx, start.Y), U32(Ink), label);
        if (description != null)
            using (small.Push())
                dl.AddText(ImGui.GetFont(), ImGui.GetFontSize(), new Vector2(tx, start.Y + labelH + 2 * s), U32(Muted), description, avail - box - 12 * s);
        return clicked;
    }

    /// <summary>One of a few short options: a raised pill track with the chosen segment lighter.</summary>
    public bool Segmented(string id, string[] labels, ref int index)
    {
        var s = S;
        var h = 32 * s;
        var widths = labels.Select(l => TextWidth(strong, l) + 28 * s).ToArray();
        var pos = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        var full = widths.Sum() + 8 * s;
        dl.AddRectFilled(pos, pos + new Vector2(full, h), U32(Raised), h / 2);
        var changed = false;
        var x = 4 * s;
        for (var i = 0; i < labels.Length; i++)
        {
            ImGui.SetCursorScreenPos(pos + new Vector2(x, 0));
            if (ImGui.InvisibleButton(id + "##" + i, new Vector2(widths[i], h)) && index != i) { index = i; changed = true; }
            var hovered = ImGui.IsItemHovered();
            if (i == index) dl.AddRectFilled(pos + new Vector2(x, 4 * s), pos + new Vector2(x + widths[i], h - 4 * s), U32(RaisedHover), (h - 8 * s) / 2);
            using (strong.Push())
            {
                var size = ImGui.CalcTextSize(labels[i]);
                dl.AddText(pos + new Vector2(x + (widths[i] - size.X) / 2, (h - size.Y) / 2), U32(i == index || hovered ? Ink : Muted), labels[i]);
            }
            x += widths[i];
        }
        ImGui.SetCursorScreenPos(pos);
        ImGui.Dummy(new Vector2(full, h));
        return changed;
    }

    /// <summary>A 30-high on/off pill (a filter or a rule): off raised and muted, on the accent's tint and colour.</summary>
    public bool Choice(string text, bool selected, float width = 0)
    {
        var s = S;
        var h = 30 * s;
        var w = width > 0 ? width * s : TextWidth(strong, text) + 34 * s;
        var pos = ImGui.GetCursorScreenPos();
        var pressed = ImGui.InvisibleButton("##chip" + text, new Vector2(w, h));
        var hovered = ImGui.IsItemHovered();
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(pos, pos + new Vector2(w, h), U32(selected ? Alpha(Accent, hovered ? 0.3f : 0.22f) : hovered ? RaisedHover : Raised), h / 2);
        dl.AddCircleFilled(pos + new Vector2(14 * s, h / 2), 4 * s, U32(selected ? Accent : Alpha(Accent, 0.4f)));
        using (strong.Push())
        {
            var size = ImGui.CalcTextSize(text);
            dl.AddText(pos + new Vector2(24 * s, (h - size.Y) / 2), U32(selected ? Accent : Muted), text);
        }
        return pressed;
    }

    /// <summary>A 20-high status pill with words: the colour at 16% behind Small text in that colour. Not clickable.</summary>
    public void Chip(string text, Vector4 colour)
    {
        var s = S;
        float tw;
        using (small.Push()) tw = ImGui.CalcTextSize(text).X;
        var size = new Vector2(tw + 16 * s, 20 * s);
        var pos = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(pos, pos + size, U32(Alpha(colour, 0.16f)), size.Y / 2);
        using (small.Push()) dl.AddText(pos + new Vector2(8 * s, (size.Y - ImGui.GetTextLineHeight()) / 2), U32(colour), text);
        ImGui.Dummy(size);
    }

    /// <summary>Width of <see cref="Chip"/> for <paramref name="text"/>, to place it at a row's end.</summary>
    public float ChipWidth(string text) => TextWidth(small, text) + 16 * S;

    /// <summary>A text field in the kit's shape (raised, rounded 8).</summary>
    public bool Field(string id, string hint, ref string value, float width, int max = 100)
    {
        ImGui.SetNextItemWidth(width * S);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 8 * S);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(10, 8) * S);
        bool changed;
        using (body.Push()) changed = ImGui.InputTextWithHint(id, hint, ref value, max);
        ImGui.PopStyleVar(2);
        return changed;
    }

    // ------------------------------------------------------------------ the window

    private void Mark(float size)
    {
        var mark = textures.GetFromManifestResource(typeof(Panel).Assembly, "TableUI.Mark.png").GetWrapOrDefault();
        if (mark != null) ImGui.Image(mark.Handle, new Vector2(size * S));
        else ImGui.Dummy(new Vector2(size * S));
    }

    public void Draw(Table table, ref bool open, ref bool fault)
    {
        if (!body.Available || !strong.Available || !small.Available || !title.Available || !display.Available || !icon.Available) return;
        using var font = body.Push();
        var compact = Compact;
        var min = (compact ? new Vector2(520, 320) : new Vector2(960, 620)) * S;
        ImGui.SetNextWindowSize(min, ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSizeConstraints(min, new Vector2(float.MaxValue));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 16 * S);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(10, 7) * S);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 8 * S);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(10, 8) * S);
        ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, 12 * S);
        ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarRounding, 8 * S);
        ImGui.PushStyleColor(ImGuiCol.Text, Ink);
        ImGui.PushStyleColor(ImGuiCol.TextDisabled, Muted);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, Back);
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.PopupBg, Raised);
        ImGui.PushStyleColor(ImGuiCol.Border, Line);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, Raised);
        ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, RaisedHover);
        ImGui.PushStyleColor(ImGuiCol.FrameBgActive, RaisedHover);
        ImGui.PushStyleColor(ImGuiCol.Button, Raised);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, RaisedHover);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, RaisedHover);
        ImGui.PushStyleColor(ImGuiCol.CheckMark, Accent);
        ImGui.PushStyleColor(ImGuiCol.ScrollbarBg, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.ScrollbarGrab, Raised);
        ImGui.PushStyleColor(ImGuiCol.ScrollbarGrabHovered, RaisedHover);
        ImGui.PushStyleColor(ImGuiCol.ScrollbarGrabActive, Muted);
        ImGui.PushStyleColor(ImGuiCol.TextSelectedBg, Alpha(Accent, 0.3f));
        try
        {
            if (!ImGui.Begin($"##{table.Name}-{compact}", ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar |
                ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoCollapse)) return;
            if (compact) DrawCompact(table, ref open, ref fault);
            else DrawFull(table, ref open, ref fault);
        }
        finally { ImGui.End(); ImGui.PopStyleColor(18); ImGui.PopStyleVar(8); }
    }

    private void DrawFull(Table table, ref bool open, ref bool fault)
    {
        var s = S;
        var size = ImGui.GetWindowSize();
        var origin = ImGui.GetWindowPos();
        var dl = ImGui.GetWindowDrawList();
        var pages = table.Pages(this);
        var glyphs = table.PageIcons;
        if (page >= pages.Length) page = 0;

        // Sidebar: the mark and the name, the pages, Settings last, the version at the foot.
        dl.AddRectFilled(origin, origin + new Vector2(SidebarWidth * s, size.Y), U32(Rail), 16 * s, ImDrawFlags.RoundCornersLeft);
        ImGui.SetCursorPos(new Vector2(16, 12) * s);
        Mark(32);
        ImGui.SameLine(0, 10 * s);
        using (title.Push())
        {
            ImGui.SetCursorPosY(12 * s + (32 * s - ImGui.GetTextLineHeight()) / 2);
            ImGui.TextUnformatted(table.Name);
        }
        for (int i = 0; i <= pages.Length; i++)
        {
            int target = i == pages.Length ? -1 : i;
            var label = target < 0 ? L("Settings", "Einstellungen") : pages[i];
            var glyph = target < 0 ? FontAwesomeIcon.SlidersH : i < glyphs.Length ? glyphs[i] : FontAwesomeIcon.Circle;
            // Settings sits apart from the pages, after a little room.
            var y = TopBar + 8 + 34 * i + (target < 0 ? 12 : 0);
            if (NavRow(label, glyph, new Vector2(12, y), target == page)) page = target;
        }
        ImGui.SetCursorPos(new Vector2(20 * s, size.Y - 20 * s - ImGui.GetTextLineHeight()));
        using (small.Push()) Text($"{L("Version", "Version")} {typeof(Panel).Assembly.GetName().Version?.ToString(3)}", Muted);

        // Top bar: compact and close at the right.
        ImGui.SetCursorPos(new Vector2(size.X - 76 * s, 13 * s));
        if (IconButton("##compact", FontAwesomeIcon.Compress, L("Compact view", "Kompakte Ansicht"))) { prefs.Compact = true; Save(); }
        ImGui.SameLine(0, 8 * s);
        if (IconButton("##close", FontAwesomeIcon.Times, L("Close window", "Fenster schließen"))) open = false;

        // The page: its heading, then its cards, scrolling on its own.
        var left = SidebarWidth * s;
        // Starts under the top bar's buttons (they end at 43), so the page never covers them.
        ImGui.SetCursorPos(new Vector2(left, 44 * s));
        var area = new Vector2(size.X - left, size.Y - 44 * s - ActionBar * s);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(28, 4) * s);
        bool visible = ImGui.BeginChild($"##page{page}", area, false, ImGuiWindowFlags.AlwaysUseWindowPadding);
        ImGui.PopStyleVar();
        try
        {
            if (visible)
            {
                Heading(page < 0 ? L("Settings", "Einstellungen") : pages[page], true);
                Gap(6);
                if (page < 0) { Options(); table.Options(this); Support(); }
                else table.Draw(this, page);
                Gap(12);
            }
        }
        finally { ImGui.EndChild(); }

        ActionStrip(table, ref fault, origin + new Vector2(left, size.Y - ActionBar * s), size.X - left, false);
    }

    private bool NavRow(string label, FontAwesomeIcon glyph, Vector2 at, bool selected)
    {
        var s = S;
        var size = new Vector2(SidebarWidth - 24, 32) * s;
        ImGui.SetCursorPos(at * s);
        var pos = ImGui.GetCursorScreenPos();
        var pressed = ImGui.InvisibleButton("##nav" + label, size);
        var hovered = ImGui.IsItemHovered();
        var dl = ImGui.GetWindowDrawList();
        if (selected)
        {
            dl.AddRectFilled(pos, pos + size, U32(Raised), 8 * s);
            dl.AddLine(pos + new Vector2(8 * s, 0.5f), pos + new Vector2(size.X - 8 * s, 0.5f), U32(Alpha(Ink, 0.05f)), 1);
        }
        else if (hovered) dl.AddRectFilled(pos, pos + size, U32(Alpha(Raised, ImGui.IsItemActive() ? 1f : 0.6f)), 8 * s);
        using (icon.Push())
        {
            var text = glyph.ToIconString();
            var isz = ImGui.CalcTextSize(text);
            dl.AddText(pos + new Vector2(20 * s - isz.X / 2, (size.Y - isz.Y) / 2),
                U32(selected ? Accent : hovered ? Muted : Faint), text);
        }
        using (body.Push())
            dl.AddText(pos + new Vector2(38 * s, (size.Y - ImGui.GetTextLineHeight()) / 2), U32(selected || hovered ? Ink : Muted), label);
        return pressed;
    }

    private void DrawCompact(Table table, ref bool open, ref bool fault)
    {
        var s = S;
        var size = ImGui.GetWindowSize();
        var origin = ImGui.GetWindowPos();
        ImGui.SetCursorPos(new Vector2(CompactPad, 14) * s);
        Mark(24);
        ImGui.SameLine(0, 8 * s);
        using (strong.Push())
        {
            ImGui.SetCursorPosY(14 * s + (24 * s - ImGui.GetTextLineHeight()) / 2);
            ImGui.TextUnformatted(table.Name);
        }
        ImGui.SetCursorPos(new Vector2(size.X - CompactPad * s - 64 * s, 12 * s));
        if (IconButton("##expand", FontAwesomeIcon.Expand, L("Open the full window", "Ganzes Fenster öffnen"), 28)) { prefs.Compact = false; Save(); }
        ImGui.SameLine(0, 8 * s);
        if (IconButton("##close", FontAwesomeIcon.Times, L("Close window", "Fenster schließen"), 28)) open = false;

        ImGui.SetCursorPos(new Vector2(CompactPad * s, 48 * s));
        var area = new Vector2(size.X - 2 * CompactPad * s, size.Y - 48 * s - 58 * s);
        bool visible = ImGui.BeginChild("##compactpage", area);
        try { if (visible) table.Draw(this, 0); }
        finally { ImGui.EndChild(); }

        ActionStrip(table, ref fault, origin + new Vector2(0, size.Y - 58 * s), size.X, true);
    }

    /// <summary>The status dot and words at the left, the autoplay button at the right.</summary>
    private void ActionStrip(Table table, ref bool fault, Vector2 at, float width, bool compact)
    {
        var s = S;
        var height = (compact ? 58 : ActionBar) * s;
        var dl = ImGui.GetWindowDrawList();
        if (!compact)
        {
            dl.AddRectFilled(at, at + new Vector2(width, height), U32(Rail), 16 * s, ImDrawFlags.RoundCornersBottomRight);
            dl.AddLine(at, at + new Vector2(width, 0), U32(Line), 1);
        }
        var inset = (compact ? CompactPad : 28) * s;
        string status = fault ? L("Couldn't read the table; autoplay is off", "Tisch nicht lesbar; Automatik aus")
            : table.Manual ? L("Your turn to play", "Spiele diesen Zug selbst")
            : prefs.Autoplay ? L("Autoplay on", "Automatik an")
            : L("Advice only", "Nur Hinweise");
        var tone = fault || table.Manual ? Warning : prefs.Autoplay ? Accent : Muted;
        float lineH;
        using (body.Push()) lineH = ImGui.GetTextLineHeight();
        var dotX = at.X + (compact ? CompactPad : 32) * s;
        dl.AddCircleFilled(new Vector2(dotX, at.Y + height / 2), 4 * s, U32(tone));
        using (body.Push()) dl.AddText(new Vector2(dotX + 12 * s, at.Y + (height - lineH) / 2), U32(fault || table.Manual ? Warning : Ink), status);
        MatchTime(table, new Vector2(dotX + 12 * s + TextWidth(body, status), at.Y + (height - lineH) / 2));

        string label = fault ? L("Try again", "Erneut versuchen") : prefs.Autoplay ? L("Stop autoplay", "Automatik stoppen") : L("Start autoplay", "Automatik starten");
        var kind = fault ? Kind.Primary : prefs.Autoplay ? Kind.Danger : Kind.Primary;
        var w = TextWidth(strong, label) + 36 * s;
        ImGui.SetCursorScreenPos(new Vector2(at.X + width - inset - w, at.Y + (height - 34 * s) / 2));
        if (Button(label, kind, tooltip: fault ? null : prefs.Autoplay
                ? L("Stops playing for you. Advice stays on.", "Hört auf, für dich zu spielen. Hinweise bleiben an.")
                : L("Plays your turns until you stop it, in this match and the next ones.", "Spielt deine Züge, bis du es stoppst, auch in den nächsten Partien.")))
        {
            if (fault) fault = false;
            else { prefs.Autoplay = !prefs.Autoplay; Save(); }
        }
    }

    private void Options()
    {
        Card("appearance", () =>
        {
            Heading(L("Appearance", "Darstellung"));
            Gap(2);
            var theme = prefs.Light ? 1 : 0;
            if (Segmented("theme", [L("Dark", "Dunkel"), L("Light", "Hell")], ref theme)) { prefs.Light = theme == 1; Save(); }
            Gap(6);
            Strong(L("Language", "Sprache"));
            var language = prefs.Language;
            if (Segmented("language", [L("Game language", "Spielsprache"), "English", "Deutsch"], ref language)) { prefs.Language = language; Save(); }
        });
        Card("play", () =>
        {
            Heading(L("During a match", "Während eines Spiels"));
            Gap(2);
            if (Checkbox(L("Highlight the suggested move", "Empfohlenen Zug markieren"), ref prefs.Highlight,
                    L("Outlines it on the game's own table.", "Umrandet ihn direkt am Spieltisch."))) Save();
            if (prefs.Highlight)
            {
                ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 30 * S);
                if (Checkbox(L("Animate the highlight", "Markierung animieren"), ref prefs.Animate,
                        L("It closes in on the move, then glows softly. Off: a still outline.",
                          "Sie zieht sich um den Zug zusammen und leuchtet dann sanft. Aus: ein ruhiger Rahmen."))) Save();
            }
            Gap(4);
            Small(L("Autoplay stays on across matches, including player matches. Closing the window keeps it running; restarting the game turns it off.",
                "Die Automatik bleibt auch bei neuen Partien und gegen Spieler aktiv, selbst wenn du das Fenster schließt. Ein Neustart des Spiels schaltet sie aus."));
        });
    }

    private void Support()
    {
        if (CopyReport == null) return;
        Card("support", () =>
        {
            Heading(L("Something wrong?", "Stimmt etwas nicht?"));
            Gap(2);
            Small(L("Copy a bug report right after it happens and paste all of it into your message. It holds the table as read, the settings and the log; no names.",
                "Kopiere direkt danach einen Fehlerbericht und füge ihn ganz in deine Nachricht ein. Er enthält den gelesenen Tisch, die Einstellungen und das Protokoll, keine Namen."));
            Gap(6);
            if (Button(L("Copy bug report", "Fehlerbericht kopieren"))) { CopyReport(); copiedAt = Environment.TickCount64; }
            if (Environment.TickCount64 - copiedAt < 4000)
            {
                var (min, max) = (ImGui.GetItemRectMin(), ImGui.GetItemRectMax());
                ImGui.SetCursorScreenPos(new Vector2(max.X + 12 * S, min.Y + 8 * S));
                Small(L("Copied.", "Kopiert."), Accent);
            }
        });
    }
}
