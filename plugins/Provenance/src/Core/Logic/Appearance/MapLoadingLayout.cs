using System;
using System.Numerics;

namespace Provenance.Core.Logic.Appearance;

/// <summary>Top-centred on the game viewport. The label scales independently of the rest of the interface.</summary>
internal readonly record struct MapLoadingLayout(Vector2 Offset, Vector2 Size, float Scale, float CaptionWidth, float TrackWidth)
{
    private const float Left = 34, Right = 16;
    public float CaptionX => Left * Scale;

    public static MapLoadingLayout Place(Vector2 viewport, Vector2 text, float scale)
    {
        // Keep the ring and the ends of the pill clear of large text, even with small controls.
        var s = MathF.Max(scale, text.Y / 24);
        // Use the same whole-pixel inset when sizing and fitting the label at fractional scales.
        var inset = MathF.Ceiling((Left + Right) * s);
        var width = MathF.Min(MathF.Max(400 * scale, text.X + inset), viewport.X - 16 * scale);
        var height = MathF.Max(32 * scale, text.Y + 12 * s);
        var top = 16 * scale;
        if (width <= inset || height + top > viewport.Y) return default;
        // Keep the stage legible when large text or a narrow screen leaves no room for a useful bar.
        var space = width - inset - text.X - 16 * s;
        var track = space < 48 * s ? 0 : MathF.Min(144 * s, space);
        return new(new((viewport.X - width) / 2, top), new(width, height), s, width - inset, track);
    }

    public static float SpinnerStart(double seconds, bool reduceMotion)
        => reduceMotion ? MathF.PI / 4 : (float)(seconds % 1) * MathF.Tau;

    /// <summary>When the track won't fit, the ring itself shows the measured fraction.</summary>
    public float SpinnerSweep(float fraction)
        => TrackWidth == 0 && fraction > 0 ? MathF.Tau * fraction : MathF.PI / 2;
}
