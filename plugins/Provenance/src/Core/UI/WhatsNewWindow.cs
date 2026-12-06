using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text.RegularExpressions;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Windowing;
using Provenance.Core.Logic.Updates;
using Provenance.Core.UI.Theme;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.UI;

/// <summary>
/// "What's new": one version's changelog entry in a small window of its own, so it opens from a notification whether or
/// not the main window is open (or compact, or showing the tour). Same tones, fonts and buttons as the main window; the
/// notes sit on a card that scrolls, the buttons stay under it.
/// </summary>
internal sealed class WhatsNewWindow : Window
{
    private static readonly Vector2 Design = new(600, 560);
    /// <summary>A measured line: the notes wrap here at most, even in a wide window.</summary>
    private const float Measure = 600f;
    private static readonly Regex Tokens = new(@"\S+\s*|\s+", RegexOptions.Compiled);

    private readonly Configuration config;
    private string version = "";
    private List<MarkdownBlock> notes = new();
    /// <summary>The version isn't installed yet: the window offers the plugin installer.</summary>
    private bool notInstalled;

    public WhatsNewWindow(Configuration config) : base("What's new###ProvenanceWhatsNew")
    {
        this.config = config;
        Flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;
        RespectCloseHotkey = true;
    }

    /// <summary>Shows <paramref name="markdown"/> as the notes of <paramref name="releaseVersion"/>.</summary>
    public void Show(string releaseVersion, string markdown, bool installable)
    {
        version = Releases.Display(releaseVersion);
        notes = Markdown.Parse(markdown);
        notInstalled = installable;
        IsOpen = true;
        BringToFront();
    }

    public override void PreDraw()
    {
        // Like the main window: the player's colours and sizes, also while that window is closed.
        Palette.Apply(config.Window.Colors);
        Ui.Scale = config.Window.ScaleFactor;
        Ui.TextScale = config.Window.TextScaleFactor;
        Ui.F.SetScale(Ui.TextScale, Ui.Scale);
        Ui.F.Update();
        var s = Ui.S;
        Size = Design * Ui.Scale;
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(420, 320) * Ui.Scale, MaximumSize = new Vector2(4000, 4000) };
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(24, 20) * s);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 16 * s);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, Palette.Window);
    }

    public override void PostDraw()
    {
        ImGui.PopStyleColor();
        ImGui.PopStyleVar(3);
    }

    public override void Draw()
    {
        ImGui.SetWindowFontScale(Ui.TextScale / Ui.F.Scale);
        using var style = Ui.PushStyle();
        using var body = Ui.F.Body.Push();
        var s = Ui.S;

        // Header: the title, the close button at the right edge of the same line.
        var top = ImGui.GetCursorScreenPos();
        var right = top.X + ImGui.GetContentRegionAvail().X;
        Ui.Heading(L($"What's new in Provenance {version}"),
            notInstalled ? L("Not installed yet. Update it in the plugin installer when you're ready.") : null);
        var after = ImGui.GetCursorScreenPos();
        ImGui.SetCursorScreenPos(new Vector2(right - 30 * s, top.Y - 2 * s));
        if (Ui.IconButton("##whatsnewclose", FontAwesomeIcon.Times, L("Close"))) IsOpen = false;
        ImGui.SetCursorScreenPos(after);

        // The notes, on a card that scrolls; the buttons keep their row under it.
        // The button row: the item spacing after the card (10) and a 34 pill.
        var footer = (10 + 34) * s;
        var avail = ImGui.GetContentRegionAvail();
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Palette.Surface);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 14 * s);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(20, 18) * s);
        if (ImGui.BeginChild("##whatsnewnotes", new Vector2(avail.X, MathF.Max(60 * s, avail.Y - footer)), false, ImGuiWindowFlags.AlwaysUseWindowPadding))
        {
            if (notes.Count == 0) Ui.Wrapped(L("This version has no notes."));
            else DrawNotes(MathF.Min(ImGui.GetContentRegionAvail().X, Measure * s));
        }
        ImGui.EndChild();
        ImGui.PopStyleVar(2);
        ImGui.PopStyleColor();

        // Buttons at the right, primary last (DESIGN.md): Close, then the installer when the version isn't installed.
        var closeW = Ui.ButtonWidth(L("Close"));
        var installW = notInstalled ? Ui.ButtonWidth(L("Open installer"), FontAwesomeIcon.Download) + 10 * s : 0;
        var row = ImGui.GetCursorScreenPos();
        ImGui.SetCursorScreenPos(new Vector2(right - closeW - installW, row.Y));
        if (Ui.Button(L("Close"), notInstalled ? Ui.Kind.Secondary : Ui.Kind.Primary, id: "##whatsnewdone")) IsOpen = false;
        if (notInstalled)
        {
            ImGui.SameLine(0, 10 * s);
            if (Ui.Button(L("Open installer"), Ui.Kind.Primary, FontAwesomeIcon.Download, id: "##whatsnewinstaller"))
                UpdateNotices.OpenInstaller();
        }
    }

    /// <summary>Headings, paragraphs and bullets, wrapped by hand so a bold lead and the plain text after it share lines.</summary>
    private void DrawNotes(float width)
    {
        var s = Ui.S;
        var bulletIndent = 18 * s;
        for (var i = 0; i < notes.Count; i++)
        {
            var b = notes[i];
            if (i > 0) ImGui.Dummy(new Vector2(0, (b.Kind == BlockKind.Bullet && notes[i - 1].Kind == BlockKind.Bullet ? 0 : 6) * s));
            switch (b.Kind)
            {
                case BlockKind.Heading:
                    using (b.Level <= 2 ? Ui.F.Title.Push() : Ui.F.Strong.Push()) Flow(b.Spans, 0, width, Palette.Text, allStrong: true);
                    break;
                case BlockKind.Bullet:
                    var at = ImGui.GetCursorScreenPos();
                    var line = ImGui.GetTextLineHeight();
                    // A small dot centred on the first line, in the muted tone: it marks the item without competing with it.
                    ImGui.GetWindowDrawList().AddCircleFilled(at + new Vector2(5 * s, line / 2 + 1 * s), 2.5f * s, Palette.U32(Palette.TextMuted));
                    Flow(b.Spans, bulletIndent, width - bulletIndent, Palette.Text);
                    break;
                default:
                    Flow(b.Spans, 0, width, Palette.Text);
                    break;
            }
        }
    }

    /// <summary>
    /// Lays the runs out word by word at <paramref name="indent"/>, breaking lines at <paramref name="width"/>; strong runs
    /// in the strong weight. Leaves the cursor under the text.
    /// </summary>
    private static void Flow(IReadOnlyList<Span> spans, float indent, float width, Vector4 color, bool allStrong = false)
    {
        var s = Ui.S;
        var origin = ImGui.GetCursorScreenPos() + new Vector2(indent, 0);
        var lineHeight = ImGui.GetTextLineHeight();
        var step = lineHeight + 3 * s;
        var dl = ImGui.GetWindowDrawList();
        var col = Palette.U32(color);
        float x = 0, y = 0;
        foreach (var span in spans)
        {
            using var font = allStrong ? null : span.Strong ? Ui.F.Strong.Push() : null;
            foreach (Match m in Tokens.Matches(span.Text))
            {
                var token = m.Value;
                var blank = string.IsNullOrWhiteSpace(token);
                var word = blank ? 0 : ImGui.CalcTextSize(token.TrimEnd()).X;
                if (x > 0 && !blank && x + word > width) { x = 0; y += step; }
                if (x == 0 && blank) continue; // no space at the start of a line
                dl.AddText(origin + new Vector2(x, y), col, token);
                x += ImGui.CalcTextSize(token).X;
            }
        }
        ImGui.SetCursorScreenPos(origin - new Vector2(indent, 0));
        ImGui.Dummy(new Vector2(indent + width, y + lineHeight));
    }
}
