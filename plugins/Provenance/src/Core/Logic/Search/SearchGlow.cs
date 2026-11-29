using System;

namespace Provenance.Core.Logic.Search;

/// <summary>
/// How bright the glow on a setting picked from the search is, over time: it comes up quickly, dips, comes up a second
/// time a little softer, then fades out, all within a second and a half. With "Reduce motion" it doesn't pulse: it is
/// there at once and only fades.
/// </summary>
public static class SearchGlow
{
    public const double Seconds = 1.5;
    public const double FirstPeak = 0.18;
    public const double SecondPeak = 0.72;

    // The pulse as points in time and strength, eased between each pair.
    private static readonly (double At, float Strength)[] Pulses =
    {
        (0, 0f), (FirstPeak, 1f), (0.45, 0.3f), (SecondPeak, 0.9f), (Seconds, 0f),
    };

    /// <summary>The glow's strength, 0 to 1, <paramref name="seconds"/> after it started.</summary>
    public static float Strength(double seconds, bool reduceMotion)
    {
        if (seconds <= 0) return reduceMotion ? 1f : 0f;
        if (seconds >= Seconds) return 0f;
        if (reduceMotion) return 1f - Smooth(seconds / Seconds);
        for (var i = 1; i < Pulses.Length; i++)
        {
            var (to, b) = Pulses[i];
            if (seconds > to) continue;
            var (from, a) = Pulses[i - 1];
            return a + (b - a) * Smooth((seconds - from) / (to - from));
        }
        return 0f;
    }

    private static float Smooth(double t)
    {
        var x = (float)Math.Clamp(t, 0, 1);
        return x * x * (3f - 2f * x);
    }
}
