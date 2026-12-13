namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// When a direct drive (a caller steering frame by frame) counts as let go: not asked for on this frame or the one before, or
/// for longer than <see cref="Timeout"/>. A lapsed drive stops for good until its caller lets go: the caller missed a frame, so
/// the timing of its step (a run-up, a flight) is stale.
/// </summary>
internal static class DriveLapse
{
    /// <summary>A drive not asked for again within this long is let go, whatever the frames say (seconds).</summary>
    public const double Timeout = 0.5;

    /// <param name="askedFrame">The game's frame counter at the last ask (it wraps; the difference is taken unsigned).</param>
    /// <param name="askedAt">A steady clock at the last ask, in seconds.</param>
    public static bool Lapsed(uint askedFrame, double askedAt, uint frame, double now) => frame - askedFrame > 1 || now - askedAt > Timeout;
}
