using System;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// Stretches the waits for a loading screen or a teleport when the game runs slowly: a bound is multiplied by the average frame time
/// over <see cref="NormalFrameMs"/>, never less than 1 and never more than <see cref="MostFactor"/>, so every bound stays finite.
/// </summary>
public static class LagScale
{
    /// <summary>A frame this long (30 fps) or shorter is normal: no stretch. A starting value.</summary>
    public const double NormalFrameMs = 33;

    /// <summary>No bound stretches more than this. A starting value.</summary>
    public const double MostFactor = 3;

    public static double Factor(double averageFrameMs)
        => double.IsNaN(averageFrameMs) ? 1 : Math.Clamp(averageFrameMs / NormalFrameMs, 1, MostFactor);

    public static double Bound(double seconds, double averageFrameMs) => seconds * Factor(averageFrameMs);
}

/// <summary>
/// The recent frame time: an average over about <see cref="Window"/> seconds, weighted by each frame's own length (no allocation per
/// frame). A frame counts at most <see cref="LongestFrame"/> seconds, so a loading screen's one long frame doesn't read as lag.
/// </summary>
public sealed class FrameAverage
{
    /// <summary>The average forgets older frames over about this many seconds. A starting value.</summary>
    public const double Window = 5;

    /// <summary>One frame counts as at most this long, in seconds.</summary>
    public const double LongestFrame = 0.25;

    private double seconds = 1.0 / 60;

    public double Milliseconds => seconds * 1000;

    /// <summary>Takes one frame's length, in seconds (a value that isn't a positive number is ignored).</summary>
    public void Add(double frameSeconds)
    {
        if (!(frameSeconds > 0) || !double.IsFinite(frameSeconds)) return;
        var frame = Math.Min(frameSeconds, LongestFrame);
        var weight = frame / (Window + frame);
        seconds += (frame - seconds) * weight;
    }
}
