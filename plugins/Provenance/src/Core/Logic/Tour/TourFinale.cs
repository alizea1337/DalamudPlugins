using System;

namespace Provenance.Core.Logic.Tour;

/// <summary>
/// The moment the tour hands over to the real window ("Start using Provenance"), as numbers over time. Three beats, each
/// eased out or spring-like and never bouncing:
/// <list type="bullet">
/// <item>Gather: the end's summary and texts lift away, the furthest first; the tick stays and its glow draws in.</item>
/// <item>Open: from the tick, a circle with a soft edge widens across the window, showing the real window inside it.</item>
/// <item>Settle: the sidebar's rows slide in top to bottom, the page fades up, and one shimmer runs down the sidebar's edge.</item>
/// </list>
/// With "Reduce motion" it's a plain short cross-fade. Seconds count from the click.
/// </summary>
public static class TourFinale
{
    public const double GatherSeconds = 0.34;
    public const double OpenSeconds = 0.72;
    /// <summary>When the page starts coming in (the window's own entrance), with the circle mostly open.</summary>
    public const double PageAt = 0.98;
    public const double RowsAt = 0.92;
    private const double RowGap = 0.028;
    private const double RowSeconds = 0.3;
    /// <summary>Rows further down than this come in with it (a long list doesn't drag the finale out).</summary>
    private const int LastStaggered = 10;
    public const double ShimmerAt = 1.0;
    private const double ShimmerSeconds = 0.58;
    public const double Seconds = 1.6;
    public const double CrossFadeSeconds = 0.2;

    private const int GatherParts = 4;
    private const double GatherGap = 0.04;
    private const double GatherPartSeconds = GatherSeconds - (GatherParts - 1) * GatherGap;

    public static bool Over(double seconds, bool reduceMotion) => seconds >= (reduceMotion ? CrossFadeSeconds : Seconds);

    /// <summary>With "Reduce motion": how opaque the tour's dark still is over the window (1 to 0, smoothly).</summary>
    public static float CrossFade(double seconds) => 1f - Smooth(seconds / CrossFadeSeconds);

    /// <summary>
    /// Part <paramref name="index"/> of the end step while it gathers away (0 leaves first: the part furthest from the
    /// tick): its opacity and how far it has lifted (0 to 1).
    /// </summary>
    public static (float Alpha, float Lift) Gather(double seconds, int index)
    {
        var t = Clamp01((seconds - index * GatherGap) / GatherPartSeconds);
        return (1f - EaseOut(t, 2), EaseOut(t, 3));
    }

    /// <summary>The header, footer and bar of the tour fading over the gather (1 to 0).</summary>
    public static float Chrome(double seconds) => 1f - EaseOut(Clamp01(seconds / GatherSeconds), 2);

    /// <summary>How far the tick's glow has drawn in toward it (0 to 1), over the gather.</summary>
    public static float GlowIn(double seconds) => Smooth(seconds / GatherSeconds);

    /// <summary>
    /// How far the circle has opened (0 at the tick, 1 past the window's farthest corner): a critically damped spring
    /// from rest, so it starts gently, travels and lands without overshooting.
    /// </summary>
    public static float Open(double seconds)
    {
        var u = Clamp01((seconds - GatherSeconds) / OpenSeconds);
        const float k = 6f;
        static float Spring(float x) => 1f - (1f + k * x) * MathF.Exp(-k * x);
        return u >= 1f ? 1f : Spring(u) / Spring(1f);
    }

    /// <summary>The faint glow along the circle's edge: strongest early in the opening, gone as it reaches the corners.</summary>
    public static float EdgeGlow(double seconds)
    {
        var u = Clamp01((seconds - GatherSeconds) / OpenSeconds);
        if (u <= 0f || u >= 1f) return 0f;
        return Smooth(u / 0.15) * (1f - Smooth(u));
    }

    /// <summary>The tick handing over to the light: its opacity and scale over the first part of the opening.</summary>
    public static (float Alpha, float Scale) TickLeft(double seconds)
    {
        var t = Clamp01((seconds - GatherSeconds) / (OpenSeconds * 0.5));
        return (1f - Smooth(t), 1f - 0.12f * EaseOut(t, 2));
    }

    /// <summary>Sidebar row <paramref name="index"/> (top first) settling in: its opacity and how much of its slide is left (1 to 0).</summary>
    public static (float Alpha, float Slide) Row(double seconds, int index)
    {
        var t = Clamp01((seconds - RowsAt - Math.Min(index, LastStaggered) * RowGap) / RowSeconds);
        return (EaseOut(t, 2), 1f - EaseOut(t, 4));
    }

    /// <summary>The one shimmer down the sidebar's edge: where it is (0 top to 1 bottom) and how bright; null before and after.</summary>
    public static (float Position, float Strength)? Shimmer(double seconds)
    {
        var t = (seconds - ShimmerAt) / ShimmerSeconds;
        if (t < 0 || t >= 1) return null;
        var p = (float)t;
        return (EaseOut(p, 2), MathF.Sin(MathF.PI * p));
    }

    private static float Clamp01(double t) => (float)Math.Clamp(t, 0, 1);

    private static float EaseOut(float t, int power) => 1f - MathF.Pow(1f - t, power);

    private static float Smooth(double t)
    {
        var x = Clamp01(t);
        return x * x * (3f - 2f * x);
    }
}
