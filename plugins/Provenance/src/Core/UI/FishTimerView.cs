using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core.Game.Fishing;
using Provenance.Core.Logic.Fishing;
using Provenance.Core.UI.Theme;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.UI;

/// <summary>
/// The fish timer, drawn into whatever window holds it (its own window now, the compact card later): a header with the
/// bait on the line and the fishing hole, then one row per fish living there. A rod row has the fish's icon and name,
/// its bite window as a pill on a shared seconds scale (in its tug's colour), the time or weather window's note, the tug
/// ("!", "!!", "!!!") and the hookset's icon. One accent line, the time since the cast, crosses every bar; it stops at
/// the bite. Rows whose window holds the line light up; fish that bite on other bait are dimmed a little, fish that can't
/// bite now a lot, with the reason in the row's tooltip. A spearfishing row shows the fish's size and speed instead of a
/// bar and lights up while a fish of that shape swims in a lane. Reads only the snapshot; no game access.
/// </summary>
internal static class FishTimerView
{
    /// <summary>The timer's width at 100% interface size.</summary>
    public const float DesignWidth = 480;

    private const float RowHeight = 28, IconSize = 22, NameWidth = 124, NoteWidth = 84, TugWidth = 24, HooksetSize = 20;
    private const float SoftDim = 0.7f, HardDim = 0.45f;

    private static readonly Dictionary<uint, (string Name, uint Icon)> Items = new();
    private static readonly Dictionary<uint, (string Name, uint Icon)> Actions = new();

    /// <summary>Draws the timer at the cursor, <paramref name="width"/> pixels wide. <paramref name="onClose"/>: a close button at the top right.</summary>
    public static void Draw(FishTimerSnapshot snap, float width, Action? onClose = null)
    {
        var s = Ui.S;
        DrawHeader(snap, width, onClose);
        ImGui.Dummy(new Vector2(0, 6 * s));
        var rows = snap.Board.Rows;
        if (snap.SpotName.Length == 0 || rows.Count == 0)
        {
            using (Ui.F.Small.Push())
                Ui.Wrapped(snap.SpotName.Length > 0 ? L("No fish are known at this spot.")
                    : snap.Mode == FishTimerMode.Spear ? L("Look at the node to see its fish.")
                    : snap.Clock.State != CastClockState.None ? L("This fishing spot wasn't recognised. The fish show once it is.")
                    : L("Cast your line to see the fish here."), Palette.TextMuted, width);
            return;
        }
        if (snap.Mode == FishTimerMode.Spear) DrawSpear(snap, width);
        else DrawRod(snap, width);
    }

    // ------------------------------------------------------------------ header

    private static void DrawHeader(FishTimerSnapshot snap, float width, Action? onClose)
    {
        var s = Ui.S;
        var dl = ImGui.GetWindowDrawList();
        var top = ImGui.GetCursorScreenPos();
        var iconD = 32 * s;
        var (baitName, baitIcon) = snap.Bait != 0 ? ItemInfo(snap.Bait) : ("", 0u);
        if (snap.Mode == FishTimerMode.Spear)
        {
            dl.AddRectFilled(top, top + new Vector2(iconD), Palette.U32(Palette.Raised), 8 * s);
            var glyph = Ui.IconSize(FontAwesomeIcon.Fish);
            using (Ui.F.Icon.Push()) dl.AddText(top + (new Vector2(iconD) - glyph) / 2, Palette.U32(Palette.TextMuted), FontAwesomeIcon.Fish.ToIconString());
        }
        else Ui.DrawItemIcon(dl, baitIcon, top, iconD);

        var closeD = 24 * s;
        var right = top.X + width - (onClose != null ? closeD + 8 * s : 0);
        var clock = ClockText(snap.Clock);
        float clockW;
        using (Ui.F.Strong.Push()) clockW = clock.Number.Length > 0 ? ImGui.CalcTextSize(clock.Number).X : 0;
        float wordW;
        using (Ui.F.Small.Push()) wordW = clock.Word.Length > 0 ? ImGui.CalcTextSize(clock.Word).X : 0;
        var clockBlock = MathF.Max(clockW, wordW);
        var textX = top.X + iconD + 10 * s;
        var textW = right - textX - (clockBlock > 0 ? clockBlock + 12 * s : 0);

        string title, tail;
        if (snap.Mode == FishTimerMode.Spear) { title = L("Spearfishing"); tail = ""; }
        else if (snap.Mooching) { title = baitName.Length > 0 ? baitName : L("A fish"); tail = L("mooch"); }
        else if (snap.Bait == 0) { title = L("No bait selected"); tail = ""; }
        else { title = baitName; tail = snap.BaitCount > 999 ? ">999" : snap.BaitCount.ToString(); }

        float strongH, smallH;
        using (Ui.F.Strong.Push())
        {
            strongH = ImGui.GetTextLineHeight();
            float tailW;
            using (Ui.F.Small.Push()) tailW = tail.Length > 0 ? ImGui.CalcTextSize($"({tail})").X + 6 * s : 0;
            var fitted = Ui.Fit(title, MathF.Max(0, textW - tailW));
            dl.AddText(new Vector2(textX, top.Y), Palette.U32(Palette.Text), fitted);
            var after = textX + ImGui.CalcTextSize(fitted).X + 6 * s;
            using (Ui.F.Small.Push())
                if (tail.Length > 0)
                    dl.AddText(new Vector2(after, top.Y + (strongH - ImGui.GetTextLineHeight()) / 2), Palette.U32(Palette.TextMuted), $"({tail})");
        }
        using (Ui.F.Small.Push())
        {
            smallH = ImGui.GetTextLineHeight();
            var place = snap.SpotName.Length > 0 ? snap.SpotName : L("Unknown fishing spot");
            dl.AddText(new Vector2(textX, top.Y + strongH + 1 * s), Palette.U32(Palette.TextMuted), Ui.Fit(place, MathF.Max(0, textW)));
        }
        if (clockBlock > 0)
        {
            var color = snap.Clock.State == CastClockState.Bit ? Palette.Accent : Palette.Text;
            using (Ui.F.Strong.Push()) dl.AddText(new Vector2(right - clockW, top.Y), Palette.U32(color), clock.Number);
            using (Ui.F.Small.Push()) dl.AddText(new Vector2(right - wordW, top.Y + strongH + 1 * s), Palette.U32(Palette.TextMuted), clock.Word);
        }
        if (onClose != null)
        {
            ImGui.SetCursorScreenPos(new Vector2(top.X + width - closeD, top.Y + (iconD - closeD) / 2));
            if (Ui.IconButton("##fishtimerclose", FontAwesomeIcon.Times, L("Hide the fish timer until you put your rod away"), size: 24)) onClose();
        }
        ImGui.SetCursorScreenPos(top);
        ImGui.Dummy(new Vector2(width, MathF.Max(iconD, strongH + smallH + 1 * s)));
    }

    private static (string Number, string Word) ClockText(CastClockReading clock) => clock.State switch
    {
        CastClockState.Running => (L($"{clock.Seconds:0.0} s"), L("line out")),
        CastClockState.Bit => (L($"{clock.Seconds:0.0} s"), L("bite")),
        CastClockState.Ended => (L($"{clock.Seconds:0.0} s"), L("no bite")),
        _ => ("", ""),
    };

    // ------------------------------------------------------------------ rod rows

    private static void DrawRod(FishTimerSnapshot snap, float width)
    {
        var s = Ui.S;
        var board = snap.Board;
        var dl = ImGui.GetWindowDrawList();
        var origin = ImGui.GetCursorScreenPos();
        var rowH = RowHeight * s;
        var barX = origin.X + (IconSize + 8 + NameWidth + 10) * s;
        var barRight = origin.X + width - (NoteWidth + TugWidth + HooksetSize + 8 + 4 + 4) * s;
        var barW = MathF.Max(40 * s, barRight - barX);
        var rowsTop = origin.Y;
        var rowsBottom = rowsTop + board.Rows.Count * rowH;

        // The scale's ticks under the rows' bars, so the pills sit on top of them.
        foreach (var tick in board.Ticks)
        {
            var x = MathF.Round(barX + board.At(tick) * barW);
            dl.AddLine(new Vector2(x, rowsTop), new Vector2(x, rowsBottom), Palette.U32(Palette.WithAlpha(Palette.Line, 0.9f)), 1f);
        }

        var running = snap.Clock.State != CastClockState.None;
        for (var i = 0; i < board.Rows.Count; i++)
        {
            var row = board.Rows[i];
            var y = rowsTop + i * rowH;
            var alpha = row.Fit switch { FishFit.Fits => 1f, FishFit.OtherBait => SoftDim, _ => HardDim };
            var lit = running && row.CanBite && row.Holds(snap.Clock.Seconds);
            var light = Ui.Fade(ImGui.GetID($"fishtimer-lit-{row.Fish.ItemId}"), lit ? 1f : 0f, 16f);
            if (light > 0.01f)
                dl.AddRectFilled(new Vector2(origin.X - 6 * s, y), new Vector2(origin.X + width + 6 * s, y + rowH),
                    Palette.U32(Palette.WithAlpha(Palette.Raised, light)), 8 * s);

            var (name, icon) = ItemInfo(row.Fish.ItemId);
            Ui.DrawItemIcon(dl, icon, new Vector2(origin.X, y + (rowH - IconSize * s) / 2), IconSize * s, alpha: alpha);
            var textColor = Palette.WithAlpha(Palette.Text, alpha);
            var textY = y + (rowH - ImGui.GetTextLineHeight()) / 2;
            dl.AddText(new Vector2(origin.X + (IconSize + 8) * s, textY), Palette.U32(textColor), Ui.Fit(name, NameWidth * s));

            // The bar: a thin track, the bite window as a pill in the tug's colour (open-ended when it runs past the scale).
            var midY = y + rowH / 2;
            var trackH = 2 * s;
            dl.AddRectFilled(new Vector2(barX, midY - trackH / 2), new Vector2(barX + barW, midY + trackH / 2),
                Palette.U32(Palette.WithAlpha(Palette.Raised, alpha)), trackH / 2);
            var tugColor = TugColor(row.Fish.Tug);
            if (row.Fish.BiteSeconds is var (min, max))
            {
                var pillH = 10 * s;
                var x0 = barX + board.At(min) * barW;
                var x1 = MathF.Max(x0 + pillH, barX + board.At(max) * barW);
                dl.AddRectFilled(new Vector2(x0, midY - pillH / 2), new Vector2(x1, midY + pillH / 2),
                    Palette.U32(Palette.WithAlpha(tugColor, (lit ? 0.95f : 0.7f) * alpha)), pillH / 2);
                if (max > board.Scale)
                    dl.AddTriangleFilled(new Vector2(barX + barW + 1 * s, midY - pillH / 2), new Vector2(barX + barW + 6 * s, midY),
                        new Vector2(barX + barW + 1 * s, midY + pillH / 2), Palette.U32(Palette.WithAlpha(tugColor, 0.7f * alpha)));
            }

            // The note, the tug and the hookset at the right.
            var noteRight = barX + barW + (8 + NoteWidth) * s;
            var note = FishTimerText.Uptime(row);
            using (Ui.F.Small.Push())
                if (note.Length > 0)
                {
                    var fitted = Ui.Fit(note, NoteWidth * s);
                    var w = ImGui.CalcTextSize(fitted).X;
                    var noteColor = row.Fit == FishFit.WindowClosed ? Palette.Warn : Palette.TextMuted;
                    dl.AddText(new Vector2(noteRight - w, y + (rowH - ImGui.GetTextLineHeight()) / 2),
                        Palette.U32(Palette.WithAlpha(noteColor, MathF.Max(alpha, 0.8f))), fitted);
                }
            var tug = TugMarks(row.Fish.Tug);
            if (tug.Length > 0)
                using (Ui.F.Strong.Push())
                {
                    var w = ImGui.CalcTextSize(tug).X;
                    dl.AddText(new Vector2(noteRight + 4 * s + (TugWidth * s - w) / 2, y + (rowH - ImGui.GetTextLineHeight()) / 2),
                        Palette.U32(Palette.WithAlpha(tugColor, alpha)), tug);
                }
            if (HooksetAction(row.Fish.HookSet) is { } action)
                Ui.DrawItemIcon(dl, ActionInfo(action).Icon, new Vector2(origin.X + width - HooksetSize * s, y + (rowH - HooksetSize * s) / 2),
                    HooksetSize * s, alpha: alpha);

            ImGui.SetCursorScreenPos(new Vector2(origin.X, y));
            // A dummy, not a button: the tooltip shows on hover and the window still drags from anywhere.
            ImGui.Dummy(new Vector2(width, rowH));
            if (ImGui.IsItemHovered()) Ui.ShowTooltip(Tooltip(row, name));
        }

        // The time since the cast, across every bar, stopping at the bite.
        if (running)
        {
            var past = snap.Clock.Seconds > board.Scale;
            var x = MathF.Round(barX + board.At(snap.Clock.Seconds) * barW);
            var color = Palette.U32(Palette.Accent);
            dl.AddLine(new Vector2(x, rowsTop - 2 * s), new Vector2(x, rowsBottom + 2 * s), color, 2 * s);
            var t = 5 * s;
            dl.AddTriangleFilled(new Vector2(x - t, rowsBottom + 2 * s + t), new Vector2(x + t, rowsBottom + 2 * s + t), new Vector2(x, rowsBottom + 2 * s), color);
            if (past)
                dl.AddTriangleFilled(new Vector2(x + 3 * s, rowsTop - 2 * s), new Vector2(x + 3 * s + t, rowsTop - 2 * s + t), new Vector2(x + 3 * s, rowsTop - 2 * s + 2 * t), color);
        }

        // The seconds under the scale.
        var labelsY = rowsBottom + 6 * s;
        using (Ui.F.Small.Push())
        {
            foreach (var tick in board.Ticks)
            {
                var label = tick.ToString();
                var w = ImGui.CalcTextSize(label).X;
                var x = barX + board.At(tick) * barW;
                dl.AddText(new Vector2(x - w / 2, labelsY), Palette.U32(Palette.TextMuted), label);
            }
            ImGui.SetCursorScreenPos(new Vector2(origin.X, labelsY));
            ImGui.Dummy(new Vector2(width, ImGui.GetTextLineHeight()));
        }
    }

    // ------------------------------------------------------------------ spearfishing rows

    private static void DrawSpear(FishTimerSnapshot snap, float width)
    {
        var s = Ui.S;
        var dl = ImGui.GetWindowDrawList();
        var origin = ImGui.GetCursorScreenPos();
        var rowH = RowHeight * s;
        for (var i = 0; i < snap.Board.Rows.Count; i++)
        {
            var row = snap.Board.Rows[i];
            var y = origin.Y + i * rowH;
            var swimming = row.CanBite && row.SwimsIn(snap.Lanes);
            var alpha = row.CanBite ? 1f : HardDim;
            var light = Ui.Fade(ImGui.GetID($"fishtimer-swim-{row.Fish.ItemId}"), swimming ? 1f : 0f, 16f);
            if (light > 0.01f)
                dl.AddRectFilled(new Vector2(origin.X - 6 * s, y), new Vector2(origin.X + width + 6 * s, y + rowH),
                    Palette.U32(Palette.WithAlpha(Palette.Raised, light)), 8 * s);
            var (name, icon) = ItemInfo(row.Fish.ItemId);
            Ui.DrawItemIcon(dl, icon, new Vector2(origin.X, y + (rowH - IconSize * s) / 2), IconSize * s, alpha: alpha);
            var textY = y + (rowH - ImGui.GetTextLineHeight()) / 2;
            dl.AddText(new Vector2(origin.X + (IconSize + 8) * s, textY), Palette.U32(Palette.WithAlpha(Palette.Text, alpha)),
                Ui.Fit(name, (NameWidth + 40) * s));

            var shape = Shape(row.Fish);
            var rightEdge = origin.X + width;
            if (swimming)
            {
                var chip = L("in a lane");
                var cw = Ui.ChipWidth(chip);
                ImGui.SetCursorScreenPos(new Vector2(rightEdge - cw, y + (rowH - 22 * s) / 2));
                Ui.Chip(chip, Palette.Accent);
                rightEdge -= cw + 8 * s;
            }
            else if (FishTimerText.Uptime(row) is { Length: > 0 } note)
            {
                using (Ui.F.Small.Push())
                {
                    var w = ImGui.CalcTextSize(note).X;
                    dl.AddText(new Vector2(rightEdge - w, y + (rowH - ImGui.GetTextLineHeight()) / 2),
                        Palette.U32(row.Fit == FishFit.WindowClosed ? Palette.Warn : Palette.TextMuted), note);
                    rightEdge -= w + 10 * s;
                }
            }
            using (Ui.F.Small.Push())
            {
                var w = ImGui.CalcTextSize(shape).X;
                dl.AddText(new Vector2(rightEdge - w, y + (rowH - ImGui.GetTextLineHeight()) / 2),
                    Palette.U32(Palette.WithAlpha(Palette.TextMuted, MathF.Max(alpha, 0.8f))), shape);
            }
            ImGui.SetCursorScreenPos(new Vector2(origin.X, y));
            ImGui.Dummy(new Vector2(width, rowH));
            if (ImGui.IsItemHovered()) Ui.ShowTooltip(Tooltip(row, name));
        }
    }

    // ------------------------------------------------------------------ words and colours

    private static string Tooltip(FishTimerRow row, string name)
    {
        var lines = new List<string> { name };
        var fish = row.Fish;
        if (!fish.Spear)
        {
            lines.Add(fish.BiteSeconds is var (min, max) ? L($"Bites {min:0}–{max:0} s after the cast") : L("No bite times known for this fish"));
            if (row.ListedBait != 0)
            {
                var bait = ItemInfo(row.ListedBait).Name;
                lines.Add(fish.Mooched ? L($"Mooch with {bait}") : L($"Known bait: {bait}"));
            }
            if (TugName(fish.Tug) is { Length: > 0 } tug) lines.Add(tug);
            if (HooksetAction(fish.HookSet) is { } action)
            {
                var hookset = ActionInfo(action).Name;
                lines.Add(L($"Hook with {hookset}"));
            }
        }
        else lines.Add(Shape(fish));
        var why = row.Fit switch
        {
            FishFit.OtherBait => L("Known to bite on other bait, so it is less likely on this cast."),
            FishFit.NeedsIntuition => L("Needs Fisher's Intuition."),
            FishFit.WindowClosed => L("Out of its time or weather window."),
            FishFit.WrongVoyageTime => L("Bites at another time of day on this voyage."),
            _ => "",
        };
        if (why.Length > 0) lines.Add(why);
        return string.Join("\n", lines);
    }

    private static string Shape(FishInfo fish)
    {
        var size = fish.Size switch
        {
            SpearSize.Small => L("Small"),
            SpearSize.Average => L("Average"),
            SpearSize.Large => L("Large"),
            _ => L("Size unknown"),
        };
        var speed = fish.Speed switch
        {
            SpearSpeed.SuperSlow => L("super slow"),
            SpearSpeed.ExtremelySlow => L("extremely slow"),
            SpearSpeed.VerySlow => L("very slow"),
            SpearSpeed.Slow => L("slow"),
            SpearSpeed.Average => L("average speed"),
            SpearSpeed.Fast => L("fast"),
            SpearSpeed.VeryFast => L("very fast"),
            SpearSpeed.ExtremelyFast => L("extremely fast"),
            SpearSpeed.SuperFast => L("super fast"),
            SpearSpeed.HyperFast => L("hyper fast"),
            SpearSpeed.LynFast => L("mega fast"),
            _ => L("speed unknown"),
        };
        return $"{size}, {speed}";
    }

    /// <summary>The tug's colour: fern for a weak tug, straw for a strong one, coral for a legendary one (as the game's own marks).</summary>
    private static Vector4 TugColor(Tug tug) => tug switch
    {
        Tug.Weak => Palette.Good,
        Tug.Strong => Palette.Warn,
        Tug.Legendary => Palette.Danger,
        _ => Palette.TextMuted,
    };

    private static string TugMarks(Tug tug) => tug switch
    {
        Tug.Weak => "!",
        Tug.Strong => "!!",
        Tug.Legendary => "!!!",
        _ => "",
    };

    private static string TugName(Tug tug) => tug switch
    {
        Tug.Weak => L("Weak tug (!)"),
        Tug.Strong => L("Strong tug (!!)"),
        Tug.Legendary => L("Legendary tug (!!!)"),
        _ => "",
    };

    private static uint? HooksetAction(HookSet hookSet) => hookSet switch
    {
        HookSet.Hook => FishingIds.Hook,
        HookSet.Precise => FishingIds.PrecisionHookset,
        HookSet.Powerful => FishingIds.PowerfulHookset,
        HookSet.DoubleHook => FishingIds.DoubleHook,
        HookSet.TripleHook => FishingIds.TripleHook,
        _ => null,
    };

    private static (string Name, uint Icon) ItemInfo(uint id)
    {
        if (Items.TryGetValue(id, out var known)) return known;
        var row = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(id);
        var entry = (row?.Name.ExtractText() ?? "", (uint)(row?.Icon ?? 0));
        Items[id] = entry;
        return entry;
    }

    private static (string Name, uint Icon) ActionInfo(uint id)
    {
        if (Actions.TryGetValue(id, out var known)) return known;
        var row = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Action>().GetRowOrDefault(id);
        var entry = (row?.Name.ExtractText() ?? "", (uint)(row?.Icon ?? 0));
        Actions[id] = entry;
        return entry;
    }
}
