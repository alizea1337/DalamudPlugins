using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core.UI.Theme;

namespace Provenance.Core.UI;

/// <summary>What leads a list row: a game item icon (dimmed for a done row), a job glyph, or a FontAwesome glyph on a raised tile.</summary>
internal readonly record struct RowLead(uint ItemIcon = 0, uint Job = 0, FontAwesomeIcon? Glyph = null, Vector4? Color = null, bool Hq = false, bool Dim = false)
{
    public static RowLead Item(uint icon, bool hq = false) => new(ItemIcon: icon, Hq: hq);
    public static RowLead Of(FontAwesomeIcon glyph, Vector4? color = null) => new(Glyph: glyph, Color: color);
}

/// <summary>A chip shown after a row's name.</summary>
internal readonly record struct RowChip(string Text, Vector4 Color, FontAwesomeIcon? Icon = null, uint Job = 0);

internal static partial class Ui
{
    /// <summary>
    /// A list row in a card: the lead (32), the name in Strong with an optional chip after it, a muted detail line under
    /// the name, and a value on the right. With <paramref name="actions"/> the value moves left to leave that much room
    /// for buttons; draw them with <see cref="AtRowEnd"/> using the point returned. Done rows draw their name muted.
    /// <paramref name="width"/> 0 spans the card; an indented row passes <see cref="RemainingWidth"/>.
    /// </summary>
    /// <returns>Where buttons of the reserved width go: the left edge of the room and the top of a 30-high button.</returns>
    public static Vector2 ListRow(RowLead lead, string title, string? detail = null, RowChip? chip = null,
        string? value = null, Vector4? valueColor = null, float actions = 0, bool done = false, Vector4? detailColor = null, float width = 0)
    {
        var s = S;
        if (width <= 0) width = CardInnerWidth;
        var start = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        float lineH, smallH;
        using (F.Strong.Push()) lineH = ImGui.GetTextLineHeight();
        using (F.Small.Push()) smallH = ImGui.GetTextLineHeight();
        var h = MathF.Max(40 * s, detail != null ? lineH + smallH + 14 * s : 40 * s);

        // Lead, centred on the row.
        var d = 32 * s;
        var leadPos = start + new Vector2(0, (h - d) / 2);
        if (lead.ItemIcon != 0) DrawItemIcon(dl, lead.ItemIcon, leadPos, d, lead.Hq, lead.Dim ? 0.45f : 1f);
        else
        {
            dl.AddRectFilled(leadPos, leadPos + new Vector2(d), Palette.U32(Palette.Raised), InputRadius * s);
            if (lead.Job != 0) JobIcons.Draw(dl, lead.Job, leadPos + new Vector2(d / 2), 20 * s);
            else if (lead.Glyph is { } glyph)
            {
                var isz = IconSize(glyph, true);
                using (F.IconSmall.Push())
                    dl.AddText(leadPos + (new Vector2(d) - isz) / 2, Palette.U32(lead.Color ?? Palette.TextMuted), glyph.ToIconString());
            }
        }

        // Right: buttons' room, then the value.
        var right = start.X + width;
        var buttonsX = right - actions;
        var valueRight = actions > 0 ? buttonsX - 12 * s : right;
        var textX = start.X + d + 12 * s;
        var top = start.Y + (h - (detail != null ? lineH + smallH + 2 * s : lineH)) / 2;
        var valueLeft = valueRight;
        if (!string.IsNullOrEmpty(value))
        {
            using (F.Small.Push())
            {
                var shown = Fit(value, MathF.Max(0, (valueRight - textX) * 0.45f));
                var vw = ImGui.CalcTextSize(shown).X;
                valueLeft = valueRight - vw;
                dl.AddText(new Vector2(valueLeft, start.Y + (h - smallH) / 2), Palette.U32(valueColor ?? Palette.TextMuted), shown);
            }
        }
        var textRight = valueLeft - 12 * s;

        // Name and chip.
        string name;
        float nameW;
        var chipW = chip is { } c0 ? ChipWidth(c0.Text, c0.Icon, c0.Job) : 0;
        using (F.Strong.Push())
        {
            var room = textRight - textX - (chipW > 0 ? chipW + 8 * s : 0);
            name = Fit(title, MathF.Max(room, (textRight - textX) * 0.5f));
            nameW = ImGui.CalcTextSize(name).X;
            dl.AddText(new Vector2(textX, top), Palette.U32(done ? Palette.TextMuted : Palette.Text), name);
        }
        if (name != title && ImGui.IsMouseHoveringRect(new Vector2(textX, top), new Vector2(textX + nameW, top + lineH)) && ImGui.IsWindowHovered())
            ShowTooltip(title);
        if (chip is { } c && textX + nameW + 8 * s + chipW <= textRight)
        {
            ImGui.SetCursorScreenPos(new Vector2(textX + nameW + 8 * s, top + (lineH - 20 * s) / 2));
            Chip(c.Text, c.Color, c.Icon, c.Job);
        }

        // Detail line.
        if (detail != null)
            using (F.Small.Push())
            {
                var line = Fit(detail, textRight - textX);
                var y = top + lineH + 2 * s;
                dl.AddText(new Vector2(textX, y), Palette.U32(detailColor ?? Palette.TextMuted), line);
                if (line != detail && ImGui.IsMouseHoveringRect(new Vector2(textX, y), new Vector2(textRight, y + smallH)) && ImGui.IsWindowHovered())
                    ShowTooltip(detail);
            }

        ImGui.SetCursorScreenPos(new Vector2(start.X, start.Y + h));
        ImGui.Dummy(new Vector2(width, 0));
        return new Vector2(buttonsX, start.Y + (h - 30 * s) / 2);
    }

    /// <summary>Draws a row's buttons at the point <see cref="ListRow"/> returned, then puts the cursor back under the row.</summary>
    public static void AtRowEnd(Vector2 at, Action draw)
    {
        var after = ImGui.GetCursorScreenPos();
        ImGui.SetCursorScreenPos(at);
        draw();
        // The row's own Dummy already left the item spacing below it; don't add a second gap.
        ImGui.SetCursorScreenPos(after - new Vector2(0, ImGui.GetStyle().ItemSpacing.Y));
        ImGui.Dummy(Vector2.Zero);
    }

    /// <summary>A summary figure inside a card: a Strong value over a muted Small label, laid out left to right.</summary>
    public static void Stat(string value, string label, Vector4? color = null)
    {
        ImGui.BeginGroup();
        using (F.Strong.Push()) ImGui.TextColored(color ?? Palette.Text, value);
        using (F.Small.Push()) ImGui.TextColored(Palette.TextMuted, label);
        ImGui.EndGroup();
    }
}
