using System.Globalization;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using TableUI.Logic;

namespace TableUI;

// The kit's pieces for numbers: the match clock in the action bar, stat tiles, a share bar and a trend line.
internal sealed partial class Panel
{
    /// <summary>Numbers in the window's language: 27,450 and 2.3 in English, 27.450 and 2,3 in German.</summary>
    public CultureInfo Culture => L("en", "de") == "de" ? CultureInfo.GetCultureInfo("de-DE") : CultureInfo.GetCultureInfo("en-GB");

    public string Number(double value, string format = "N0") => value.ToString(format, Culture);

    /// <summary>The current match's clock after the status words: a clock glyph and m:ss, digits in fixed cells so it never jitters.</summary>
    private void MatchTime(Table table, Vector2 at)
    {
        if (table.MatchTime(Environment.TickCount64) is not { } ms) return;
        var s = S;
        var dl = ImGui.GetWindowDrawList();
        var x = at.X + 14 * s;
        using (icon.Push())
        {
            var glyph = FontAwesomeIcon.Clock.ToIconString();
            float lineH;
            using (body.Push()) lineH = ImGui.GetTextLineHeight();
            var size = ImGui.CalcTextSize(glyph);
            dl.AddText(new Vector2(x, at.Y + (lineH - size.Y) / 2), U32(Muted), glyph);
            x += size.X + 6 * s;
        }
        using (body.Push()) Tabular(dl, new Vector2(x, at.Y), MatchSpan.Format(ms), U32(Muted));
    }

    // Each digit in a cell as wide as the widest digit; other characters at their own width.
    private static void Tabular(ImDrawListPtr dl, Vector2 at, string text, uint colour)
    {
        float cell = 0;
        for (char c = '0'; c <= '9'; c++) cell = MathF.Max(cell, ImGui.CalcTextSize(c.ToString()).X);
        foreach (char c in text)
        {
            var glyph = c.ToString();
            var w = ImGui.CalcTextSize(glyph).X;
            if (char.IsAsciiDigit(c)) { dl.AddText(at + new Vector2((cell - w) / 2, 0), colour, glyph); at.X += cell; }
            else { dl.AddText(at, colour, glyph); at.X += w; }
        }
    }

    /// <summary>A stat: its name, the number large, and a short explanation under it.</summary>
    public readonly record struct Stat(string Label, string Value, string? Note = null);

    /// <summary>
    /// Stat tiles in a row across the card's inner width, at least 150 wide each, wrapping to more rows when narrow. Each
    /// tile is a raised rounded panel: the name small and muted, the number in the title type, the note small.
    /// </summary>
    public void Stats(params Stat[] stats)
    {
        if (stats.Length == 0) return;
        var s = S;
        var start = ImGui.GetCursorScreenPos();
        var width = MathF.Max(Remaining(), 150 * s);
        var gap = 10 * s;
        var pad = 12 * s;
        // Tiles keep the width of a four-column grid, so tiles line up from card to card however many a card has.
        int columns = Math.Clamp((int)((width + gap) / (150 * s + gap)), 1, 4);
        int perRow = Math.Min(columns, stats.Length);
        var tile = (width - gap * (columns - 1)) / columns;
        var dl = ImGui.GetWindowDrawList();
        float y = start.Y;
        for (int row = 0; row * perRow < stats.Length; row++)
        {
            var items = stats.Skip(row * perRow).Take(perRow).ToArray();
            float labelH, valueH, noteH = 0;
            using (small.Push()) labelH = ImGui.GetTextLineHeight();
            using (title.Push()) valueH = ImGui.GetTextLineHeight();
            using (small.Push())
                foreach (var item in items)
                    if (item.Note != null) noteH = MathF.Max(noteH, ImGui.CalcTextSize(item.Note, false, tile - 2 * pad).Y);
            var height = pad + labelH + 2 * s + valueH + (noteH > 0 ? 2 * s + noteH : 0) + pad;
            for (int i = 0; i < items.Length; i++)
            {
                var pos = new Vector2(start.X + i * (tile + gap), y);
                dl.AddRectFilled(pos, pos + new Vector2(tile, height), U32(Raised), 10 * s);
                var text = pos + new Vector2(pad);
                using (small.Push()) dl.AddText(text, U32(Muted), items[i].Label);
                text.Y += labelH + 2 * s;
                using (title.Push()) dl.AddText(text, U32(Ink), items[i].Value);
                text.Y += valueH + 2 * s;
                if (items[i].Note is { } note)
                    using (small.Push()) dl.AddText(ImGui.GetFont(), ImGui.GetFontSize(), text, U32(Muted), note, tile - 2 * pad);
            }
            y += height + gap;
        }
        ImGui.SetCursorScreenPos(start);
        ImGui.Dummy(new Vector2(width, y - gap - start.Y));
    }

    /// <summary>One row per share: its name, a track with the share filled in the accent, and the count with its percentage.</summary>
    public void Shares(string[] labels, int[] counts)
    {
        var s = S;
        var start = ImGui.GetCursorScreenPos();
        var width = MathF.Max(Remaining(), 200 * s);
        int total = Math.Max(1, counts.Sum());
        var dl = ImGui.GetWindowDrawList();
        float labelW = 0, countW = 0, lineH;
        string Count(int i) => $"{counts[i]}  ·  {Number(100.0 * counts[i] / total, "0")} %";
        using (strong.Push()) foreach (var l in labels) labelW = MathF.Max(labelW, ImGui.CalcTextSize(l).X);
        using (body.Push())
        {
            lineH = ImGui.GetTextLineHeight();
            for (int i = 0; i < counts.Length; i++) countW = MathF.Max(countW, ImGui.CalcTextSize(Count(i)).X);
        }
        var rowH = MathF.Max(lineH, 22 * s);
        var trackX = start.X + labelW + 14 * s;
        var trackW = MathF.Max(40 * s, width - (labelW + 14 * s) - (countW + 14 * s));
        for (int i = 0; i < counts.Length; i++)
        {
            var y = start.Y + i * (rowH + 8 * s);
            using (strong.Push()) dl.AddText(new Vector2(start.X, y + (rowH - lineH) / 2), U32(Ink), labels[i]);
            var track = new Vector2(trackX, y + (rowH - 10 * s) / 2);
            dl.AddRectFilled(track, track + new Vector2(trackW, 10 * s), U32(Raised), 5 * s);
            if (counts[i] > 0)
                dl.AddRectFilled(track, track + new Vector2(MathF.Max(10 * s, trackW * counts[i] / total), 10 * s), U32(Accent), 5 * s);
            using (body.Push()) dl.AddText(new Vector2(trackX + trackW + 14 * s, y + (rowH - lineH) / 2), U32(Muted), Count(i));
        }
        ImGui.Dummy(new Vector2(width, counts.Length * (rowH + 8 * s) - 8 * s));
    }

    /// <summary>A trend line across the card's inner width: the line in the accent over a faint fill, the last point marked, the highest and lowest value at the left.</summary>
    public void Trend(IReadOnlyList<int> points, float height = 88)
    {
        if (points.Count < 2) return;
        var s = S;
        var start = ImGui.GetCursorScreenPos();
        var width = MathF.Max(Remaining(), 200 * s);
        var dl = ImGui.GetWindowDrawList();
        int high = points.Max(), low = points.Min();
        string top = Number(high), bottom = Number(low);
        float labelW, lineH;
        using (small.Push()) { labelW = MathF.Max(ImGui.CalcTextSize(top).X, ImGui.CalcTextSize(bottom).X); lineH = ImGui.GetTextLineHeight(); }
        var h = height * s;
        var left = start.X + labelW + 10 * s;
        var w = width - labelW - 10 * s - 6 * s;
        float range = MathF.Max(1, high - low);
        Vector2 At(int i) => new(left + w * i / (points.Count - 1), start.Y + 6 * s + (h - 12 * s) * (1 - (points[i] - low) / range));
        var baseY = start.Y + h;
        dl.AddLine(new Vector2(left, baseY), new Vector2(left + w, baseY), U32(Line), 1);
        // The fill's pieces meet edge to edge; without anti-aliasing their shared edges leave no seams.
        var flags = dl.Flags;
        dl.Flags &= ~ImDrawListFlags.AntiAliasedFill;
        for (int i = 1; i < points.Count; i++)
        {
            var (a, b) = (At(i - 1), At(i));
            dl.AddQuadFilled(a, b, new Vector2(b.X, baseY), new Vector2(a.X, baseY), U32(Alpha(Accent, 0.12f)));
        }
        dl.Flags = flags;
        for (int i = 1; i < points.Count; i++) dl.AddLine(At(i - 1), At(i), U32(Accent), 2 * s);
        dl.AddCircleFilled(At(points.Count - 1), 4 * s, U32(Accent));
        using (small.Push())
        {
            dl.AddText(new Vector2(start.X, start.Y), U32(Muted), top);
            dl.AddText(new Vector2(start.X, baseY - lineH), U32(Muted), bottom);
        }
        ImGui.Dummy(new Vector2(width, h));
    }
}
