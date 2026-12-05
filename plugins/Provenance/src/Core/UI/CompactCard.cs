using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core.Logic.Run;
using Provenance.Core.UI.Theme;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.UI;

/// <summary>
/// The compact card: what the run is working on now, how far along it is, what comes next and what it last did, with
/// its buttons. Fixed size (<see cref="Design"/>). Every movement answers a change in the run: the "now" block
/// cross-fades and rises when the work moves on, the next steps glide up as one is finished, the bar eases and a soft
/// light sweeps its fill once when it grows, a new log line slides in. With Reduce motion only the fades stay.
/// </summary>
internal sealed class CompactCard
{
    /// <summary>The card's size in design units (times <see cref="Ui.Scale"/>).</summary>
    public static readonly Vector2 Design = new(520, 320);

    private const float Pad = 18, IconSize = 44, RowHeight = 26, NowRise = 8, NowSeconds = 0.32f, SweepSeconds = 0.8f;

    private readonly RowMotion nextRows = new(), logRows = new();
    private ICompactView? shownView;
    private string nowKey = "";
    private Snapshot? previous;
    private double nowChangedAt = double.NegativeInfinity;
    private float lastFraction = -1f;
    private double sweepAt = double.NegativeInfinity;
    private double enteredAt = double.NegativeInfinity;
    private CompactDetails details = CompactDetails.Empty;
    private double detailsAt = double.NegativeInfinity;

    /// <summary>What the "now" block showed, kept for the cross-fade when it changes.</summary>
    private sealed record Snapshot(string Title, string Action, uint Icon, uint Job, bool Hq, FontAwesomeIcon Glyph);

    /// <summary>The card comes in (switching from the full window): a short fade and rise.</summary>
    public void Enter() => enteredAt = ImGui.GetTime();

    /// <summary>Draws the card over the window at <paramref name="pos"/>.</summary>
    public void Draw(Vector2 pos, Vector2 size, float s, ICompactView? view, Action expand, Action close)
    {
        var dl = ImGui.GetWindowDrawList();
        var first = dl.VtxBuffer.Size;
        var pad = Pad * s;
        var x0 = pos.X + pad;
        var inner = size.X - pad * 2;
        var now = ImGui.GetTime();

        DrawHeader(dl, pos, size, s, expand, close);

        if (!ReferenceEquals(view, shownView))
        {
            // Another module's card: its lists show at once, nothing glides in from the last one.
            shownView = view;
            nextRows.Reset();
            logRows.Reset();
            previous = null;
            nowKey = "";
            lastFraction = -1f;
            detailsAt = double.NegativeInfinity;
        }

        if (view == null)
        {
            DrawEmpty(dl, pos, size, s);
            Finish(dl, first, now, s);
            return;
        }

        var state = view.State;
        // The details build lists from the run (queues, logs): asked for four times a second, not every frame.
        if (now - detailsAt >= 0.25)
        {
            details = view.Details;
            detailsAt = now;
        }
        var top = pos.Y + 52 * s;
        DrawNow(dl, new Vector2(x0, top), inner, s, now, state, details, view.Claim.Active);

        var barY = top + IconSize * s + 14 * s;
        DrawProgress(dl, new Vector2(x0, barY), inner, s, now, state, details);

        var listY = barY + 40 * s;
        var buttonsY = pos.Y + size.Y - pad - 34 * s;
        float buttonsLeft;
        if (details.Next.Count > 0)
        {
            DrawSteps(dl, new Vector2(x0, listY), inner, s, details);
            buttonsLeft = DrawButtons(view.Actions, pos, size, s);
            DrawLog(dl, new Vector2(x0, buttonsY), buttonsLeft - x0 - 12 * s, s, details.Log, 2, label: false);
        }
        else
        {
            nextRows.Reset();
            DrawLog(dl, new Vector2(x0, listY), inner, s, details.Log, 4, label: true);
            DrawButtons(view.Actions, pos, size, s);
        }
        Finish(dl, first, now, s);
    }

    // ------------------------------------------------------------------ parts

    private static void DrawHeader(ImDrawListPtr dl, Vector2 pos, Vector2 size, float s, Action expand, Action close)
    {
        var pad = Pad * s;
        var x0 = pos.X + pad;
        var mark = pos + new Vector2(pad + 2 * s, 24 * s);
        dl.AddBezierCubic(mark + new Vector2(0, -5 * s), mark + new Vector2(0, 3 * s), mark + new Vector2(3 * s, 5 * s), mark + new Vector2(10 * s, 5 * s),
            Palette.U32(Palette.WithAlpha(Palette.Accent, 0.7f)), 1.8f * s);
        dl.AddCircleFilled(mark + new Vector2(0, -6 * s), 3 * s, Palette.U32(Palette.SupplyColor(Logic.Planning.Supply.Gather)));
        dl.AddCircleFilled(mark + new Vector2(12 * s, 5 * s), 3.8f * s, Palette.U32(Palette.Accent));
        using (Ui.F.Strong.Push())
            dl.AddText(new Vector2(x0 + 24 * s, pos.Y + 24 * s - ImGui.GetTextLineHeight() / 2), Palette.U32(Palette.Text), "Provenance");
        ImGui.SetCursorScreenPos(new Vector2(pos.X + size.X - pad - 58 * s, pos.Y + 10 * s));
        if (Ui.IconButton("##expand", FontAwesomeIcon.ExpandAlt, L("Full view"), size: 28)) expand();
        ImGui.SameLine(0, 2 * s);
        if (Ui.IconButton("##closec", FontAwesomeIcon.Times, L("Close"), size: 28)) close();
    }

    private static void DrawEmpty(ImDrawListPtr dl, Vector2 pos, Vector2 size, float s)
    {
        var c = pos + size / 2;
        string title = L("Nothing is running"), sub = L("Start a run from its page in the full view.");
        Vector2 ts;
        using (Ui.F.Strong.Push())
        {
            ts = ImGui.CalcTextSize(title);
            dl.AddText(new Vector2(c.X - ts.X / 2, c.Y - ts.Y), Palette.U32(Palette.Text), title);
        }
        var ss = ImGui.CalcTextSize(sub);
        dl.AddText(new Vector2(c.X - ss.X / 2, c.Y + 4 * s), Palette.U32(Palette.TextMuted), sub);
    }

    /// <summary>The thing being worked on: its icon, title and action, with the run's headline as a chip.</summary>
    private void DrawNow(ImDrawListPtr dl, Vector2 at, float inner, float s, double now, CompactState state, CompactDetails details, bool live)
    {
        var shown = details.Now is { } n
            ? new Snapshot(n.Title, n.Action, n.Icon, n.Job, n.Hq, details.Glyph)
            : new Snapshot(state.Headline, state.Detail, 0, 0, false, details.Glyph);
        var key = shown.Title + "\u0001" + shown.Icon;
        if (key != nowKey)
        {
            if (nowKey.Length > 0 && previousShown != null)
            {
                previous = previousShown;
                nowChangedAt = now;
            }
            nowKey = key;
        }
        previousShown = shown;

        // The headline as a chip at the right, with the live dot: what kind of work this is.
        var chipText = details.Now != null ? state.Headline : "";
        var chipW = chipText.Length > 0 ? Ui.ChipWidth(chipText) : 0f;
        var textRight = at.X + inner - (chipW > 0 ? chipW + 12 * s : 0);
        if (chipW > 0)
        {
            ImGui.SetCursorScreenPos(new Vector2(at.X + inner - chipW, at.Y + 2 * s));
            Ui.Chip(chipText, state.Dot);
        }
        var t = (float)Math.Clamp((now - nowChangedAt) / NowSeconds, 0, 1);
        if (previous != null && t < 1f)
        {
            var e = 1f - MathF.Pow(1f - t, 3f);
            var start = dl.VtxBuffer.Size;
            DrawNowContent(dl, at, textRight - at.X, s, previous);
            Shift(dl, start, 0, Ui.ReduceMotion ? 0 : -NowRise * s * e, 1f - e);
            start = dl.VtxBuffer.Size;
            DrawNowContent(dl, at, textRight - at.X, s, shown);
            Shift(dl, start, 0, Ui.ReduceMotion ? 0 : NowRise * s * (1f - e), e);
            // The dot sits over the icon: drawn again so the cross-fade doesn't hide it.
            DrawLiveDot(dl, new Vector2(at.X + IconSize * s - 3 * s, at.Y + 3 * s), s, state.Dot, live);
        }
        else
        {
            previous = null;
            DrawNowContent(dl, at, textRight - at.X, s, shown);
            DrawLiveDot(dl, new Vector2(at.X + IconSize * s - 3 * s, at.Y + 3 * s), s, state.Dot, live);
        }
    }

    private Snapshot? previousShown;

    private static void DrawNowContent(ImDrawListPtr dl, Vector2 at, float width, float s, Snapshot n)
    {
        var d = IconSize * s;
        if (n.Icon != 0) Ui.DrawItemIcon(dl, n.Icon, at, d, n.Hq);
        else
        {
            dl.AddRectFilled(at, at + new Vector2(d, d), Palette.U32(Palette.Raised), 10 * s);
            if (n.Job != 0) JobIcons.Draw(dl, n.Job, at + new Vector2(d / 2, d / 2), 26 * s);
            else
            {
                Vector2 gs;
                using (Ui.F.Icon.Push())
                {
                    gs = ImGui.CalcTextSize(n.Glyph.ToIconString());
                    dl.AddText(at + new Vector2((d - gs.X) / 2, (d - gs.Y) / 2), Palette.U32(Palette.Accent), n.Glyph.ToIconString());
                }
            }
        }
        var tx = at.X + d + 12 * s;
        var room = width - d - 12 * s;
        float th;
        using (Ui.F.Strong.Push())
        {
            th = ImGui.GetTextLineHeight();
            dl.AddText(new Vector2(tx, at.Y + 2 * s), Palette.U32(Palette.Text), Ui.Fit(n.Title, room));
        }
        if (n.Action.Length > 0)
            dl.AddText(new Vector2(tx, at.Y + 2 * s + th + 3 * s), Palette.U32(Palette.TextMuted), Ui.Fit(n.Action, room));
    }

    /// <summary>The run's colour dot over the icon's corner; while it works, a ring breathes out of it every 1.8 s.</summary>
    private static void DrawLiveDot(ImDrawListPtr dl, Vector2 c, float s, Vector4 color, bool live)
    {
        if (live && !Ui.ReduceMotion)
        {
            var p = (float)(ImGui.GetTime() % 1.8 / 1.8);
            var grow = 1f - MathF.Pow(1f - p, 3f);
            dl.AddCircleFilled(c, (4.5f + 6f * grow) * s, Palette.U32(Palette.WithAlpha(color, 0.4f * (1f - p))));
        }
        dl.AddCircleFilled(c, 6f * s, Palette.U32(Palette.Window));
        dl.AddCircleFilled(c, 4.5f * s, Palette.U32(color));
    }

    /// <summary>The bar with the progress words under it on the left and the timing on the right.</summary>
    private void DrawProgress(ImDrawListPtr dl, Vector2 at, float inner, float s, double now, CompactState state, CompactDetails details)
    {
        var h = 6 * s;
        if (state.Fraction is { } f)
        {
            f = Math.Clamp(f, 0f, 1f);
            if (lastFraction >= 0 && f > lastFraction + 0.0005f) sweepAt = now;
            lastFraction = f;
            var eased = Ui.Ease(ImGui.GetID("##compactcardbar"), f, 10f);
            dl.AddRectFilled(at, at + new Vector2(inner, h), Palette.U32(Palette.Raised), h / 2);
            var fill = eased <= 0 ? 0 : MathF.Max(h, inner * eased);
            var color = f >= 1f ? Palette.Accent : state.Dot;
            if (fill > 0)
            {
                dl.AddRectFilled(at, at + new Vector2(fill, h), Palette.U32(color), h / 2);
                // One soft light across the fill when it grows: the run just moved on.
                var st = (float)((now - sweepAt) / SweepSeconds);
                if (st is >= 0 and < 1 && !Ui.ReduceMotion)
                {
                    var band = 70 * s;
                    var cx = at.X - band + (fill + band * 2) * (1f - MathF.Pow(1f - st, 2f));
                    var a = 0.45f * MathF.Sin(MathF.PI * st);
                    dl.PushClipRect(at, at + new Vector2(fill, h), true);
                    var clear = Palette.U32(Palette.WithAlpha(Palette.Text, 0f));
                    var lit = Palette.U32(Palette.WithAlpha(Palette.Text, a));
                    dl.AddRectFilledMultiColor(new Vector2(cx - band / 2, at.Y), new Vector2(cx, at.Y + h), clear, lit, lit, clear);
                    dl.AddRectFilledMultiColor(new Vector2(cx, at.Y), new Vector2(cx + band / 2, at.Y + h), lit, clear, clear, lit);
                    dl.PopClipRect();
                }
            }
        }
        var ty = at.Y + (state.Fraction != null ? h + 6 * s : 0);
        using (Ui.F.Small.Push())
        {
            var timing = details.Timing;
            var tw = timing.Length > 0 ? ImGui.CalcTextSize(timing).X : 0f;
            if (tw > 0) dl.AddText(new Vector2(at.X + inner - tw, ty), Palette.U32(Palette.TextMuted), timing);
            if (state.Progress.Length > 0)
                dl.AddText(new Vector2(at.X, ty), Palette.U32(Palette.TextMuted), Ui.Fit(state.Progress, inner - tw - (tw > 0 ? 12 * s : 0)));
        }
    }

    /// <summary>The next three steps, each gliding up as the one before it is finished.</summary>
    private void DrawSteps(ImDrawListPtr dl, Vector2 at, float inner, float s, CompactDetails details)
    {
        using (Ui.F.Strong.Push())
            dl.AddText(at, Palette.U32(Palette.Text), L("Next"));
        var steps = details.Next.Take(3).ToArray();
        nextRows.Update(steps.Select((st, i) => st.Text + "\u0001" + st.Icon).ToArray(), ImGui.GetIO().DeltaTime, Ui.ReduceMotion);
        var listTop = at.Y + 22 * s;
        var clipMin = new Vector2(at.X - 4 * s, listTop - 4 * s);
        dl.PushClipRect(clipMin, new Vector2(at.X + inner + 4 * s, listTop + RowHeight * 3 * s), true);
        foreach (var row in nextRows.Rows)
        {
            var step = steps.FirstOrDefault(st => st.Text + "\u0001" + st.Icon == row.Key);
            if (step.Text == null) step = lastSteps.FirstOrDefault(st => st.Text + "\u0001" + st.Icon == row.Key);
            if (step.Text == null) continue;
            var start = dl.VtxBuffer.Size;
            DrawStep(dl, new Vector2(at.X, listTop + row.Slot * RowHeight * s), inner, s, step, details.Glyph);
            Shift(dl, start, 0, 0, row.Alpha);
        }
        dl.PopClipRect();
        lastSteps = steps.Concat(lastSteps.Where(o => steps.All(n => n.Text != o.Text))).Take(6).ToArray();
    }

    /// <summary>Steps seen lately, so a row that left can still be drawn while it fades.</summary>
    private CompactStep[] lastSteps = [];

    private static void DrawStep(ImDrawListPtr dl, Vector2 at, float inner, float s, CompactStep step, FontAwesomeIcon glyph)
    {
        var d = 20 * s;
        var mid = at.Y + d / 2;
        if (step.Icon != 0) Ui.DrawItemIcon(dl, step.Icon, at, d);
        else if (step.Job != 0) JobIcons.Draw(dl, step.Job, new Vector2(at.X + d / 2, mid), 16 * s);
        else
        {
            dl.AddCircleFilled(new Vector2(at.X + d / 2, mid), 3 * s, Palette.U32(Palette.TextFaint));
        }
        var tx = at.X + d + 10 * s;
        var detailW = step.Detail.Length > 0 ? MathF.Min(ImGui.CalcTextSize(step.Detail).X, inner * 0.4f) : 0f;
        var lh = ImGui.GetTextLineHeight();
        dl.AddText(new Vector2(tx, mid - lh / 2), Palette.U32(Palette.Text), Ui.Fit(step.Text, inner - d - 10 * s - detailW - (detailW > 0 ? 12 * s : 0)));
        if (detailW > 0)
            dl.AddText(new Vector2(at.X + inner - detailW, mid - lh / 2), Palette.U32(Palette.TextMuted), Ui.Fit(step.Detail, detailW));
    }

    /// <summary>The latest log lines, newest on top; a new one slides in from the left.</summary>
    private void DrawLog(ImDrawListPtr dl, Vector2 at, float width, float s, IReadOnlyList<CompactLine> log, int count, bool label)
    {
        if (width <= 40 * s) return;
        var y = at.Y;
        if (label)
        {
            using (Ui.F.Strong.Push()) dl.AddText(at, Palette.U32(Palette.Text), L("Latest"));
            y += 22 * s;
            if (log.Count == 0)
            {
                dl.AddText(new Vector2(at.X, y), Palette.U32(Palette.TextMuted), L("Nothing logged yet."));
                return;
            }
        }
        var lines = log.Take(count).ToArray();
        logRows.Update(lines.Select(l => l.At.Ticks + "\u0001" + l.Text).ToArray(), ImGui.GetIO().DeltaTime, Ui.ReduceMotion, drift: 0f);
        using (Ui.F.Small.Push())
        {
            var lh = ImGui.GetTextLineHeight() + 2 * s;
            dl.PushClipRect(new Vector2(at.X - 2 * s, y - 2 * s), new Vector2(at.X + width + 2 * s, y + lh * count), true);
            foreach (var row in logRows.Rows)
            {
                if (row.Leaving) continue;
                var line = lines.First(l => l.At.Ticks + "\u0001" + l.Text == row.Key);
                var time = line.At.ToLocalTime().ToString("HH:mm");
                var start = dl.VtxBuffer.Size;
                var ly = y + row.Slot * lh;
                var tw = ImGui.CalcTextSize(time).X;
                dl.AddText(new Vector2(at.X, ly), Palette.U32(Palette.TextMuted), time);
                dl.AddText(new Vector2(at.X + tw + 8 * s, ly), Palette.U32(line.Problem ? Palette.Warn : Palette.TextMuted),
                    Ui.Fit(line.Text, width - tw - 8 * s));
                Shift(dl, start, Ui.ReduceMotion ? 0 : -10 * s * (1f - row.Alpha), 0, row.Alpha);
            }
            dl.PopClipRect();
        }
    }

    /// <summary>The module's buttons at the bottom right, primary last; returns their left edge.</summary>
    private static float DrawButtons(IReadOnlyList<Pages.FooterAction> actions, Vector2 pos, Vector2 size, float s)
    {
        var pad = Pad * s;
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
        return bx;
    }

    /// <summary>The entrance: everything drawn this frame fades and rises in for a moment after switching.</summary>
    private void Finish(ImDrawListPtr dl, int first, double now, float s)
    {
        var t = (float)Math.Clamp((now - enteredAt) / (Ui.ReduceMotion ? 0.14 : 0.24), 0, 1);
        if (t >= 1f) return;
        var e = Ui.ReduceMotion ? t : 1f - MathF.Pow(1f - t, 4f);
        Shift(dl, first, 0, Ui.ReduceMotion ? 0 : 6 * s * (1f - e), e);
    }

    /// <summary>
    /// Moves what was drawn since <paramref name="first"/> and fades it, after the fact: the layout and the mouse keep
    /// the real positions, only the picture moves.
    /// </summary>
    private static unsafe void Shift(ImDrawListPtr dl, int first, float dx, float dy, float alpha)
    {
        if (dx == 0f && dy == 0f && alpha >= 1f) return;
        var a = Math.Clamp(alpha, 0f, 1f);
        var vtx = dl.VtxBuffer;
        var data = vtx.Data;
        for (var i = first; i < vtx.Size; i++)
        {
            ref var v = ref data[i];
            v.Pos.X += dx;
            v.Pos.Y += dy;
            var va = (v.Col >> 24) & 0xFF;
            v.Col = (v.Col & 0x00FFFFFFu) | ((uint)(va * a) << 24);
        }
    }
}
