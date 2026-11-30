using System;

namespace Provenance.Core.Logic.Nav.Maps;

/// <summary>
/// How strongly "Show the path and map" draws the trip's path: in full while a trip runs, then fading out over
/// <see cref="FadeFor"/> seconds once it has ended (arrived, stopped or failed) and gone after that; with reduced motion
/// gone at once. Before the first trip nothing is drawn. Asked once a frame.
/// </summary>
public sealed class PathFade
{
    public const double FadeFor = 1.0;

    private bool wasRunning;
    private double endedAt = double.NaN;

    /// <returns>The path's opacity this frame, 0 to 1.</returns>
    public float Alpha(bool running, double now, bool reduceMotion)
    {
        if (running)
        {
            wasRunning = true;
            endedAt = double.NaN;
            return 1f;
        }
        if (wasRunning)
        {
            wasRunning = false;
            endedAt = now;
        }
        if (double.IsNaN(endedAt) || reduceMotion) return 0f;
        var t = (now - endedAt) / FadeFor;
        return t >= 1 ? 0f : (float)Math.Clamp(1 - t, 0, 1);
    }
}
