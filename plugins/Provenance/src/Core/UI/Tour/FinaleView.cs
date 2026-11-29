using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Provenance.Core.Logic.Tour;
using Provenance.Core.UI.Theme;

namespace Provenance.Core.UI.Tour;

/// <summary>
/// The hand-over from the tour to the real window after "Start using Provenance" (timing: <see cref="TourFinale"/>).
/// The tour draws the gather itself; this draws the opening circle over the real window, says when each sidebar row and
/// the page come in, and draws the one shimmer down the sidebar's edge. While it plays the window doesn't answer
/// clicks (no run can start); any click or key ends it at once, in the end state. All drawing is the draw list's, with
/// nothing allocated per frame.
/// </summary>
internal sealed class FinaleView
{
    /// <summary>Points around the circle; the edge is soft, so this many reads as round at every size.</summary>
    private const int Segments = 128;
    private static readonly float[] Cos = new float[Segments + 1];
    private static readonly float[] Sin = new float[Segments + 1];

    static FinaleView()
    {
        for (var i = 0; i <= Segments; i++)
        {
            var a = MathF.Tau * i / Segments;
            Cos[i] = MathF.Cos(a);
            Sin[i] = MathF.Sin(a);
        }
    }

    private double startedAt = -1;
    private int startFrame;
    private bool reduce;
    /// <summary>The tick, from the window's top left (the window may move meanwhile), and its radius.</summary>
    private Vector2 tickOffset;
    private float tickRadius;

    public bool Playing => startedAt >= 0;

    /// <summary>Seconds since "Start using Provenance".</summary>
    public double Seconds => Playing ? ImGui.GetTime() - startedAt : double.MaxValue;

    /// <summary>The first beat, which the tour draws itself: its end step lifting away around the tick.</summary>
    public bool Gathering => Playing && !reduce && Seconds < TourFinale.GatherSeconds;

    /// <summary>When the page's own entrance starts (ImGui time), so it comes in during the settle.</summary>
    public double PageAt => startedAt + (reduce ? 0 : TourFinale.PageAt);

    public void Start(Vector2 tickOffset, float tickRadius, bool reduceMotion)
    {
        startedAt = ImGui.GetTime();
        startFrame = ImGui.GetFrameCount();
        reduce = reduceMotion;
        this.tickOffset = tickOffset;
        this.tickRadius = tickRadius;
    }

    /// <summary>Ends it where it is: everything in its place.</summary>
    public void Stop() => startedAt = -1;

    /// <summary>Ends it once its time is up, or when the player clicks or presses a key in the window.</summary>
    /// <returns>True while it still plays.</returns>
    public bool Tick()
    {
        if (!Playing) return false;
        if (TourFinale.Over(Seconds, reduce) || Interrupted()) Stop();
        return Playing;
    }

    private bool Interrupted()
    {
        // Not on the frame it started: that click was "Start using Provenance" itself.
        if (ImGui.GetFrameCount() <= startFrame + 1) return false;
        var hovered = ImGui.IsWindowHovered(ImGuiHoveredFlags.RootAndChildWindows | ImGuiHoveredFlags.AllowWhenBlockedByActiveItem);
        if (hovered && (ImGui.IsMouseClicked(ImGuiMouseButton.Left) || ImGui.IsMouseClicked(ImGuiMouseButton.Right))) return true;
        if (!ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows)) return false;
        return ImGui.IsKeyPressed(ImGuiKey.Escape) || ImGui.IsKeyPressed(ImGuiKey.Enter) || ImGui.IsKeyPressed(ImGuiKey.Space)
               || ImGui.IsKeyPressed(ImGuiKey.Tab) || ImGui.GetIO().InputQueueCharacters.Size > 0;
    }

    /// <summary>Sidebar row <paramref name="ordinal"/> (top first) during the settle: how opaque, and how far left of its place.</summary>
    public (float Alpha, float Dx) Row(int ordinal)
    {
        if (!Playing || reduce) return (1f, 0f);
        var (alpha, slide) = TourFinale.Row(Seconds, ordinal);
        return (alpha, -slide * 10f * Ui.S);
    }

    /// <summary>The one shimmer down the sidebar's edge, at <paramref name="x"/> from <paramref name="top"/> to <paramref name="bottom"/>.</summary>
    public void DrawShimmer(ImDrawListPtr dl, float x, float top, float bottom)
    {
        if (!Playing || reduce || TourFinale.Shimmer(Seconds) is not { } sh) return;
        var s = Ui.S;
        var len = MathF.Min(160 * s, (bottom - top) * 0.4f);
        var y = top - len + (bottom - top + len) * sh.Position;
        var clear = Palette.U32(Palette.WithAlpha(Palette.Accent, 0f));
        var lit = Palette.U32(Palette.WithAlpha(Palette.Accent, 0.55f * sh.Strength));
        var half = len / 2;
        var y0 = MathF.Max(top, y);
        var y1 = MathF.Min(bottom, y + len);
        if (y1 <= y0) return;
        ImGui.PushClipRect(new Vector2(x - 2 * s, top), new Vector2(x + 2 * s, bottom), true);
        dl.AddRectFilledMultiColor(new Vector2(x - 1 * s, y), new Vector2(x + 1 * s, y + half), clear, clear, lit, lit);
        dl.AddRectFilledMultiColor(new Vector2(x - 1 * s, y + half), new Vector2(x + 1 * s, y + len), lit, lit, clear, clear);
        ImGui.PopClipRect();
    }

    /// <summary>
    /// Over the whole window, after everything else: the tour's dark with the circle opening in it (or, with "Reduce
    /// motion", the dark simply fading), and the tick handing over to the light.
    /// </summary>
    public void DrawOverlay(Vector2 pos, Vector2 size)
    {
        if (!Playing || Gathering) return;
        var s = Ui.S;
        var t = Seconds;
        var center = pos + tickOffset;
        var radius = 16 * s;
        ImGui.SetCursorScreenPos(pos);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        // A child of its own, last: it's drawn over the window's other children (the sidebar list, the page).
        if (ImGui.BeginChild("##tourfinale", size, false, ImGuiWindowFlags.NoInputs | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
        {
            var dl = ImGui.GetWindowDrawList();
            if (reduce)
            {
                var a = TourFinale.CrossFade(t);
                dl.AddRectFilled(pos, pos + size, Palette.U32(Palette.WithAlpha(Palette.Window, a)), radius);
                TourEffects.Tick(dl, center, tickRadius, 1f, a, 0f, 0f);
            }
            else DrawOpening(dl, pos, size, center, radius, t);
        }
        ImGui.EndChild();
        ImGui.PopStyleVar();
    }

    private void DrawOpening(ImDrawListPtr dl, Vector2 pos, Vector2 size, Vector2 center, float corner, double t)
    {
        var s = Ui.S;
        var open = TourFinale.Open(t);
        // Out to the farthest corner, so at the end nothing of the dark is left.
        var far = MathF.Max(MathF.Max(Vector2.Distance(center, pos), Vector2.Distance(center, pos + new Vector2(size.X, 0))),
            MathF.Max(Vector2.Distance(center, pos + new Vector2(0, size.Y)), Vector2.Distance(center, pos + size)));
        var r = tickRadius * 0.9f + (far - tickRadius * 0.9f) * open;
        var feather = 24 * s + 0.22f * r;
        var dark = Palette.Window;
        var darkSolid = Palette.U32(dark);
        var darkClear = Palette.U32(Palette.WithAlpha(dark, 0f));

        if (open < 1f)
        {
            // The dark, outside the circle, with a soft edge. Drawn in three bands that don't overlap (the window's
            // rounded corners are left out of them and filled on their own), so nothing shows past those corners.
            var min = pos;
            var max = pos + size;
            Span<(Vector2 Min, Vector2 Max)> parts = stackalloc (Vector2, Vector2)[3];
            parts[0] = (new Vector2(min.X + corner, min.Y), new Vector2(max.X - corner, max.Y));
            parts[1] = (new Vector2(min.X, min.Y + corner), new Vector2(min.X + corner, max.Y - corner));
            parts[2] = (new Vector2(max.X - corner, min.Y + corner), new Vector2(max.X, max.Y - corner));
            var outer = far * 1.6f + feather;
            var glow = TourFinale.EdgeGlow(t);
            var glowW = 18 * s + 0.08f * r;
            var glowLit = Palette.U32(Palette.WithAlpha(Palette.Accent, 0.24f * glow));
            var glowClear = Palette.U32(Palette.WithAlpha(Palette.Accent, 0f));
            foreach (var (pMin, pMax) in parts)
            {
                ImGui.PushClipRect(pMin, pMax, true);
                if (glow > 0.01f) Band(dl, center, MathF.Max(0, r - glowW), r, glowClear, glowLit);
                Band(dl, center, r, r + feather, darkClear, darkSolid);
                Band(dl, center, r + feather, outer, darkSolid, darkSolid);
                ImGui.PopClipRect();
            }
            // The rounded corners: each a quarter disc in the dark, as opaque as the edge is where the corner is.
            Corner(dl, new Vector2(min.X + corner, min.Y + corner), new Vector2(min.X, min.Y), corner, center, r, feather, dark);
            Corner(dl, new Vector2(max.X - corner, min.Y + corner), new Vector2(max.X - corner, min.Y), corner, center, r, feather, dark);
            Corner(dl, new Vector2(min.X + corner, max.Y - corner), new Vector2(min.X, max.Y - corner), corner, center, r, feather, dark);
            Corner(dl, new Vector2(max.X - corner, max.Y - corner), new Vector2(max.X - corner, max.Y - corner), corner, center, r, feather, dark);
        }

        // The tick hands over to a soft light that spreads and fades as the circle opens.
        var light = 1f - open;
        if (light > 0.01f) TourEffects.SoftLight(dl, center, tickRadius * (1.6f + 2.4f * open), Palette.Accent, 0.28f * light);
        var (alpha, scale) = TourFinale.TickLeft(t);
        if (alpha > 0.01f) TourEffects.Tick(dl, center, tickRadius * scale, 1f, alpha, 0f, 0f);
    }

    /// <summary>One rounded corner of the window: a quarter disc about <paramref name="arc"/>, inside the box at <paramref name="box"/>.</summary>
    private static void Corner(ImDrawListPtr dl, Vector2 arc, Vector2 box, float corner, Vector2 center, float r, float feather, Vector4 dark)
    {
        var a = Math.Clamp((Vector2.Distance(center, arc) - r) / feather, 0f, 1f);
        if (a <= 0.001f) return;
        ImGui.PushClipRect(box, box + new Vector2(corner), true);
        dl.AddCircleFilled(arc, corner, Palette.U32(Palette.WithAlpha(dark, a)), 24);
        ImGui.PopClipRect();
    }

    /// <summary>
    /// A ring from <paramref name="r0"/> to <paramref name="r1"/> about <paramref name="c"/>, its colour going from
    /// <paramref name="col0"/> on the inside to <paramref name="col1"/> on the outside (a soft edge without banding).
    /// </summary>
    private static void Band(ImDrawListPtr dl, Vector2 c, float r0, float r1, uint col0, uint col1)
    {
        if (r1 <= r0) return;
        var uv = ImGui.GetFontTexUvWhitePixel();
        dl.PrimReserve(Segments * 6, Segments * 6);
        for (var i = 0; i < Segments; i++)
        {
            var d0 = new Vector2(Cos[i], Sin[i]);
            var d1 = new Vector2(Cos[i + 1], Sin[i + 1]);
            var in0 = c + d0 * r0;
            var in1 = c + d1 * r0;
            var out0 = c + d0 * r1;
            var out1 = c + d1 * r1;
            dl.PrimVtx(in0, uv, col0);
            dl.PrimVtx(out0, uv, col1);
            dl.PrimVtx(out1, uv, col1);
            dl.PrimVtx(in0, uv, col0);
            dl.PrimVtx(out1, uv, col1);
            dl.PrimVtx(in1, uv, col0);
        }
    }
}
