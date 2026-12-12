using System;

namespace Provenance.Core.Logic.Tour;

/// <summary>
/// The tour's motion over time, as numbers the window draws with. One big moment at the welcome (the name fading and
/// scaling in, the lines under it following one after another, light drifting behind), a short slide and fade between
/// steps, and a tick that draws itself with a soft burst at the end. With "Reduce motion" nothing moves or grows: only
/// fades are left, and the light holds still.
/// </summary>
public static class TourMotion
{
    /// <summary>How long a step takes to come in.</summary>
    public const double StepSeconds = 0.32;
    private const double StepFadeSeconds = 0.16;

    /// <summary>A step coming in: its opacity, and how much of its slide it still has to go (1 at the start, 0 in place).</summary>
    public static (float Alpha, float Slide) StepEnter(double seconds, bool reduceMotion)
    {
        if (reduceMotion) return (Smooth(seconds / StepFadeSeconds), 0f);
        var t = Clamp01(seconds / StepSeconds);
        return (EaseOut(t, 3), 1f - EaseOut(t, 4));
    }

    // The name first, then each line under it, a beat apart.
    private const double NameAt = 0.05;
    private const double NameSeconds = 0.7;
    private const double LinesAt = 0.45;
    private const double LineGap = 0.14;
    private const double LineSeconds = 0.5;
    private const double FadeOnlySeconds = 0.3;
    /// <summary>How small the name starts, before it grows to its size.</summary>
    private const float NameStartScale = 0.94f;

    /// <summary>
    /// Part <paramref name="index"/> of the welcome (0 the name, then the lines under it, top down): its opacity, how
    /// much of its rise it still has to go (1 at the start, 0 in place), and its scale (only the name grows).
    /// </summary>
    public static (float Alpha, float Rise, float Scale) Welcome(double seconds, int index, bool reduceMotion)
    {
        var at = index == 0 ? NameAt : LinesAt + (index - 1) * LineGap;
        var length = reduceMotion ? FadeOnlySeconds : index == 0 ? NameSeconds : LineSeconds;
        var t = Clamp01((seconds - at) / length);
        if (reduceMotion) return (Smooth(t), 0f, 1f);
        var alpha = EaseOut(t, 3);
        if (index == 0) return (alpha, 0f, NameStartScale + (1f - NameStartScale) * EaseOut(t, 5));
        return (alpha, 1f - EaseOut(t, 4), 1f);
    }

    private const double TickAt = 0.15;
    private const double TickSeconds = 0.5;

    /// <summary>The tick at the end: how much of its stroke is drawn (0 to 1), and its opacity.</summary>
    public static (float Stroke, float Alpha) Tick(double seconds, bool reduceMotion)
    {
        if (reduceMotion) return (1f, Smooth(seconds / FadeOnlySeconds));
        return (Smooth((seconds - TickAt) / TickSeconds), 1f);
    }

    private const double BurstAt = 0.35;
    private const double BurstSeconds = 1.0;

    /// <summary>The soft burst of light behind the tick: how far it has spread (0 to 1) and how bright it is.</summary>
    public static (float Spread, float Alpha) Burst(double seconds, bool reduceMotion)
    {
        if (reduceMotion)
        {
            // A glow that comes up and goes again where it is.
            var r = Clamp01((seconds - 0.2) / BurstSeconds);
            return (1f, r <= 0f || r >= 1f ? 0f : 0.35f * MathF.Sin(MathF.PI * r));
        }
        var p = Clamp01((seconds - BurstAt) / BurstSeconds);
        if (p <= 0f || p >= 1f) return (p, 0f);
        var rampUp = Clamp01(p / 0.1);
        return (EaseOut(p, 3), 0.55f * rampUp * (1f - p) * (1f - p));
    }

    /// <summary>How many soft lights drift behind the welcome.</summary>
    public const int Motes = 6;

    /// <summary>
    /// Light <paramref name="index"/> behind the welcome: where it is in the window (0 to 1 across and down) and how bright,
    /// <paramref name="seconds"/> into the welcome. Each wanders on a slow loop of its own; with "Reduce motion" it holds still.
    /// </summary>
    public static (float X, float Y, float Alpha) Mote(int index, double seconds, bool reduceMotion)
    {
        var t = reduceMotion ? 0.0 : seconds;
        // Fixed per light, from its index: where its loop is centred, how wide, how fast, and where it starts.
        var h1 = Hash(index * 3 + 1);
        var h2 = Hash(index * 3 + 2);
        var h3 = Hash(index * 3 + 3);
        var cx = 0.2f + 0.6f * h1;
        var cy = 0.2f + 0.6f * h2;
        var ax = 0.08f + 0.07f * h3;
        var ay = 0.06f + 0.06f * h1;
        var wx = 0.12 + 0.14 * h2;
        var wy = 0.10 + 0.12 * h3;
        var phase = 6.283 * h3;
        var x = cx + ax * (float)Math.Sin(t * wx + phase);
        var y = cy + ay * (float)Math.Sin(t * wy + phase * 1.7);
        var alpha = reduceMotion ? 0.8f : 0.65f + 0.35f * (float)Math.Sin(t * 0.4 + phase);
        return (Clamp01(x), Clamp01(y), Clamp01(alpha));
    }

    /// <summary>One sweep across the gold stroke and the brightness of its trailing sparks.</summary>
    public static (float Trace, float Sparks) Phoenix(double seconds, bool reduceMotion)
    {
        if (reduceMotion) return (1f, 0f);
        return (Smooth(seconds / NameSeconds), Smooth(seconds / 0.18) * (1f - Smooth((seconds - NameSeconds) / 0.45)));
    }

    /// <summary>A number from 0 to 1 that only depends on <paramref name="n"/>.</summary>
    private static float Hash(int n)
    {
        unchecked
        {
            var x = (uint)n * 2654435761u;
            x ^= x >> 15;
            x *= 2246822519u;
            x ^= x >> 13;
            return (x & 0xFFFF) / 65535f;
        }
    }

    private static float Clamp01(double t) => (float)Math.Clamp(t, 0, 1);

    private static float EaseOut(float t, int power) => 1f - MathF.Pow(1f - t, power);

    private static float Smooth(double t)
    {
        var x = Clamp01(t);
        return x * x * (3f - 2f * x);
    }
}
