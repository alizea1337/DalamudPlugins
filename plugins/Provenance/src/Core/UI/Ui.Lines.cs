using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core.Logic.Appearance;
using Provenance.Core.UI.Theme;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.UI;

internal static partial class Ui
{
    /// <summary>
    /// One note in a card: a small glyph in its colour, then the sentence in the text colour, wrapped and hanging under
    /// itself rather than under the glyph. A colour too faint on the card falls back to the text colour.
    /// </summary>
    public static void Note(FontAwesomeIcon icon, Vector4 color, string text)
    {
        if (ThemeColors.Contrast(Palette.Rgb(color), Palette.Rgb(Palette.Surface)) < ThemeColors.VisibleContrast)
            color = Palette.Text;
        var s = S;
        var start = ImGui.GetCursorScreenPos();
        var lineH = ImGui.GetTextLineHeight();
        var isz = IconSize(icon, true);
        using (F.IconSmall.Push())
            ImGui.GetWindowDrawList().AddText(start + new Vector2((14 * s - isz.X) / 2, (lineH - isz.Y) / 2), Palette.U32(color), icon.ToIconString());
        var indent = 22 * s;
        ImGui.Indent(indent);
        Wrapped(text, Palette.Text);
        ImGui.Unindent(indent);
    }

    /// <summary>
    /// A short item line: the game's icon (22) and one line of text beside it, cut with "…" (full text on hover). For
    /// what a leve asks for, what is missing, what a run makes and what an activity holds.
    /// </summary>
    public static void ItemLine(uint iconId, string text, Vector4? color = null, float width = 0)
    {
        var s = S;
        if (width <= 0) width = RemainingWidth();
        var start = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        var h = 26 * s;
        var d = 22 * s;
        if (iconId != 0) DrawItemIcon(dl, iconId, start + new Vector2(0, (h - d) / 2), d);
        else dl.AddRectFilled(start + new Vector2(0, (h - d) / 2), start + new Vector2(d, (h + d) / 2), Palette.U32(Palette.Raised), InputRadius * s);
        var x = start.X + d + 10 * s;
        var lineH = ImGui.GetTextLineHeight();
        var shown = Fit(text, MathF.Max(0, start.X + width - x));
        var at = new Vector2(x, start.Y + (h - lineH) / 2);
        dl.AddText(at, Palette.U32(color ?? Palette.Text), shown);
        if (shown != text && ImGui.IsMouseHoveringRect(at, at + new Vector2(start.X + width - x, lineH)) && ImGui.IsWindowHovered())
            ShowTooltip(text);
        ImGui.Dummy(new Vector2(width, h - ImGui.GetStyle().ItemSpacing.Y * 0.6f));
    }

    /// <summary>
    /// Pick one of a few options: a segmented control when every label fits on the line, a dropdown field otherwise.
    /// <paramref name="locked"/> says why it can't change now (shown on hover). Returns true when the choice changed.
    /// </summary>
    public static bool Choice(string id, string[] labels, ref int selected, string? locked = null, float width = 0)
    {
        if (width <= 0) width = CardInnerWidth;
        float needed;
        using (F.Strong.Push()) needed = labels.Sum(label => ImGui.CalcTextSize(label).X + 28 * S) + 8 * S;
        if (needed <= width)
            return Segmented(id, labels, ref selected, off: locked != null ? labels.Select(_ => locked).ToArray() : null);
        var index = Math.Clamp(selected, 0, labels.Length - 1);
        ImGui.BeginDisabled(locked != null);
        DropdownField(id, labels[index], labels[index], width);
        ImGui.EndDisabled();
        if (locked != null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) Tooltip(locked);
        var pick = DropdownList(id, labels.Select(label => new DropdownItem(label)).ToArray(), index, "", width);
        if (pick < 0 || pick == selected || locked != null) return false;
        selected = pick;
        return true;
    }

    /// <summary>
    /// Figures side by side in equal columns across the card: a Strong value over a muted Small label that wraps inside
    /// its column, then the cursor under the tallest.
    /// </summary>
    public static void StatRow(params (string Value, string Label, Vector4? Color)[] stats)
    {
        if (stats.Length == 0) return;
        var start = ImGui.GetCursorScreenPos();
        var column = CardInnerWidth / stats.Length;
        var bottom = start.Y;
        for (var i = 0; i < stats.Length; i++)
        {
            var at = start + new Vector2(column * i, 0);
            ImGui.SetCursorScreenPos(at);
            using (F.Strong.Push()) ImGui.TextColored(stats[i].Color ?? Palette.Text, Fit(stats[i].Value, column - 12 * S));
            ImGui.SetCursorScreenPos(new Vector2(at.X, ImGui.GetCursorScreenPos().Y - 6 * S));
            using (F.Small.Push())
            {
                ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + column - 12 * S);
                ImGui.TextColored(Palette.TextMuted, stats[i].Label);
                ImGui.PopTextWrapPos();
            }
            bottom = MathF.Max(bottom, ImGui.GetItemRectMax().Y);
        }
        ImGui.SetCursorScreenPos(new Vector2(start.X, bottom));
        ImGui.Dummy(new Vector2(CardInnerWidth, 0));
    }

    /// <summary>The chevron that folds a row's details: right while closed, down while open. Returns true when clicked.</summary>
    public static bool FoldButton(string id, bool open, string? show = null, string? hide = null)
        => IconButton(id, open ? FontAwesomeIcon.ChevronDown : FontAwesomeIcon.ChevronRight,
            open ? hide ?? L("Hide the details") : show ?? L("Show the details"));
}
