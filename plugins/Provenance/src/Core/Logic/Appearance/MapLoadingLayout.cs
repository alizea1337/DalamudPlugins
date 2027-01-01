using System;
using System.Numerics;

namespace Provenance.Core.Logic.Appearance;

/// <summary>Top-centred on the game viewport. The label scales independently of the rest of the interface.</summary>
internal readonly record struct MapLoadingLayout(Vector2 Offset, Vector2 Size, float Scale, float CaptionWidth)
{
    private const float Side = 16, LabelInset = 48;
    public float Padding => Side * Scale;
    public float CaptionX => LabelInset * Scale;
    public float RowCentre => Size.Y / 2 - 6 * Scale;
    public float TrackWidth => Size.X - 2 * Padding;
    public float TrackY => Size.Y - 16 * Scale;

    public bool FitsPercent(float textWidth, float percentWidth)
        => textWidth + 12 * Scale + percentWidth <= CaptionWidth;

    public static MapLoadingLayout Place(Vector2 viewport, Vector2 text, float scale)
    {
        // Grow the dots and spacing with large text only as far as the viewport allows.
        var top = 16 * scale;
        var room = viewport.Y - top;
        var s = MathF.Min(MathF.Max(scale, text.Y / 24), (room - text.Y) / 32);
        if (s < scale) return default;
        var inset = MathF.Ceiling((LabelInset + Side) * s);
        var width = MathF.Min(MathF.Max(336 * scale, text.X + inset), viewport.X - 16 * scale);
        var height = MathF.Max(48 * scale, text.Y + 32 * s);
        if (width <= inset || height > room) return default;
        return new(new((viewport.X - width) / 2, top), new(width, height), s, width - inset);
    }

    /// <summary>A soft rise and return, staggered by 150 ms from left to right.</summary>
    public static float DotLift(double seconds, int index, bool reduceMotion)
    {
        if (reduceMotion) return 0;
        var wave = Math.Max(0, Math.Cos((seconds - index * 0.15) * Math.Tau / 1.2));
        return (float)(wave * wave);
    }
}
