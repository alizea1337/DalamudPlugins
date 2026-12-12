using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Provenance.Core.Logic.Tour;
using Provenance.Core.UI.Theme;

namespace Provenance.Core.UI.Tour;

/// <summary>
/// The tour's drawn effects, all with ImGui's draw list: the light drifting behind the welcome, the glow under its
/// button, the tick that draws itself with its burst, and moving or fading what was drawn after the fact. The timing is
/// <see cref="TourMotion"/>'s.
/// </summary>
internal static class TourEffects
{
    /// <summary>
    /// Moves what was drawn since <paramref name="first"/> by <paramref name="offset"/>, scales it about
    /// <paramref name="center"/> and fades it, after the fact: the layout and the mouse keep the real positions, only the
    /// picture changes.
    /// </summary>
    public static unsafe void Transform(ImDrawListPtr dl, int first, Vector2 offset, float alpha, float scale = 1f, Vector2 center = default)
    {
        if (offset == Vector2.Zero && alpha >= 1f && scale == 1f) return;
        var a = Math.Clamp(alpha, 0f, 1f);
        var vtx = dl.VtxBuffer;
        var data = vtx.Data;
        for (var i = first; i < vtx.Size; i++)
        {
            ref var v = ref data[i];
            if (scale != 1f) v.Pos = center + (v.Pos - center) * scale;
            v.Pos += offset;
            var va = (v.Col >> 24) & 0xFF;
            v.Col = (v.Col & 0x00FFFFFFu) | ((uint)(va * a) << 24);
        }
    }

    /// <summary>A soft round light: layers of the colour, faint at the rim and building up toward the middle.</summary>
    public static void SoftLight(ImDrawListPtr dl, Vector2 center, float radius, Vector4 color, float strength)
    {
        const int layers = 14;
        for (var i = 0; i < layers; i++)
        {
            var r = radius * (1f - i / (float)layers);
            dl.AddCircleFilled(center, r, Palette.U32(Palette.WithAlpha(color, strength / layers)), 48);
        }
    }

    /// <summary>
    /// The welcome's aether: a few large soft lights in the accent wandering slowly over <paramref name="min"/> to
    /// <paramref name="max"/>, and fine motes of it in between. Faded in with <paramref name="alpha"/>.
    /// </summary>
    public static void Aether(ImDrawListPtr dl, Vector2 min, Vector2 max, double seconds, bool reduceMotion, float alpha)
    {
        if (alpha <= 0.01f) return;
        var s = Ui.S;
        var size = max - min;
        var accent = Palette.Accent;
        for (var i = 0; i < TourMotion.Motes; i++)
        {
            var (x, y, a) = TourMotion.Mote(i, seconds, reduceMotion);
            var radius = (150f + 50f * (i % 3)) * s;
            SoftLight(dl, min + new Vector2(x * size.X, y * size.Y), radius, accent, 0.22f * a * alpha);
        }
        // The fine motes: small, brighter, on loops of their own.
        for (var i = 0; i < 18; i++)
        {
            var (x, y, a) = TourMotion.Mote(100 + i, seconds * 1.6, reduceMotion);
            var p = min + new Vector2(x * size.X, y * size.Y);
            var r = (1.2f + (i % 3) * 0.6f) * s;
            dl.AddCircleFilled(p, r * 3f, Palette.U32(Palette.WithAlpha(accent, 0.06f * a * alpha)), 12);
            dl.AddCircleFilled(p, r, Palette.U32(Palette.WithAlpha(accent, 0.45f * a * alpha)), 12);
        }
    }

    public static void Phoenix(ImDrawListPtr dl, Vector2 centre, float size, double seconds, bool reduceMotion)
    {
        PhoenixLogo.Draw(dl, centre, size);
        var (trace, sparks) = TourMotion.Phoenix(seconds, reduceMotion);
        if (sparks <= 0) return;

        // Follow the gold swash from the lower left up around the bowl of the P.
        Vector2 Stroke(float t)
        {
            var u = 1 - t;
            return centre + size * (u * u * new Vector2(-0.15f, 0.29f)
                + 2 * u * t * new Vector2(-0.12f, 0.18f) + t * t * new Vector2(0.27f, 0.1f));
        }

        var head = Stroke(trace);
        SoftLight(dl, head, size * 0.24f, Palette.Gold, sparks);
        for (var i = 0; i < 12; i++)
        {
            var angle = i * 2.4f;
            var direction = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
            var reach = (0.13f + 0.04f * (i % 4)) * size;
            var t = Math.Clamp((float)seconds - i * 0.024f, 0f, 1f);
            var point = Stroke(MathF.Max(0, trace - i * 0.025f)) + direction * (reach * t);
            var colour = Palette.U32(Palette.WithAlpha(Palette.Gold, sparks * (1 - t)));
            dl.AddLine(point - direction * (reach * t * 0.28f), point, colour, Ui.S);
            dl.AddCircleFilled(point, 1.4f * Ui.S, colour, 8);
        }
    }

    /// <summary>A faint glow sitting under a pill button between <paramref name="min"/> and <paramref name="max"/>.</summary>
    public static void GlowUnder(ImDrawListPtr dl, Vector2 min, Vector2 max, float strength)
    {
        if (strength <= 0.01f) return;
        var s = Ui.S;
        const int layers = 10;
        var drop = new Vector2(0, 5 * s);
        for (var i = layers; i >= 1; i--)
        {
            var grow = new Vector2(i * 2.6f * s, i * 1.8f * s);
            var a = strength * 0.045f * (1f - (i - 1) / (float)layers);
            var h = max.Y - min.Y + grow.Y * 2;
            dl.AddRectFilled(min - grow + drop, max + grow + drop, Palette.U32(Palette.WithAlpha(Palette.Accent, a)), h / 2);
        }
    }

    /// <summary>The tick's stroke, reused every frame (drawing allocates nothing).</summary>
    private static readonly Vector2[] TickPoints = new Vector2[3];

    /// <summary>How far the tick's burst reaches from its centre at most, in tick radii (the light's rim and the ring's).</summary>
    public const float BurstReach = 2.5f;

    /// <summary>
    /// The tick at the end of the tour, in a tinted circle of <paramref name="radius"/>: its stroke drawn up to
    /// <paramref name="stroke"/> (0 to 1), and the burst of light behind it.
    /// </summary>
    public static void Tick(ImDrawListPtr dl, Vector2 center, float radius, float stroke, float alpha, float spread, float burst)
    {
        var s = Ui.S;
        var accent = Palette.Accent;
        if (burst > 0.001f)
        {
            // Both stay within BurstReach radii, the room the step keeps above the tick.
            SoftLight(dl, center, radius * (1.3f + (BurstReach - 1.3f) * spread), accent, burst);
            dl.AddCircle(center, radius * (1.05f + 1.0f * spread), Palette.U32(Palette.WithAlpha(accent, burst * 0.8f)), 64, 1.5f * s);
        }
        dl.AddCircleFilled(center, radius, Palette.U32(Palette.WithAlpha(accent, 0.16f * alpha)), 64);
        dl.AddCircle(center, radius, Palette.U32(Palette.WithAlpha(accent, 0.55f * alpha)), 64, 1.5f * s);
        if (stroke <= 0.001f) return;

        // Two strokes, the short one down and the long one up, drawn in one go along their length.
        var a = center + new Vector2(-0.36f, 0.02f) * radius;
        var b = center + new Vector2(-0.1f, 0.28f) * radius;
        var c = center + new Vector2(0.38f, -0.24f) * radius;
        var first = Vector2.Distance(a, b);
        var total = first + Vector2.Distance(b, c);
        var drawn = total * Math.Clamp(stroke, 0f, 1f);
        var color = Palette.U32(Palette.WithAlpha(accent, alpha));
        var thick = MathF.Max(2.5f * s, radius * 0.13f);
        if (drawn <= first)
        {
            dl.AddLine(a, Vector2.Lerp(a, b, drawn / first), color, thick);
            return;
        }
        var end = Vector2.Lerp(b, c, (drawn - first) / (total - first));
        TickPoints[0] = a;
        TickPoints[1] = b;
        TickPoints[2] = end;
        dl.AddPolyline(ref TickPoints[0], TickPoints.Length, color, ImDrawFlags.None, thick);
        // Round ends and a round joint, so the stroke reads as one line.
        dl.AddCircleFilled(a, thick / 2, color, 12);
        dl.AddCircleFilled(b, thick / 2, color, 12);
        dl.AddCircleFilled(end, thick / 2, color, 12);
    }
}
