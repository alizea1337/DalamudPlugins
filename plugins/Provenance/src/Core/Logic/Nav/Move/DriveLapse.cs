namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// When a direct drive (a caller steering frame by frame) counts as let go: not asked for on this frame or the one before. Only
/// frames the caller really missed count, never a long frame (a hitch). A lapsed drive stops for good until its caller lets go:
/// the caller missed a frame, so the timing of its step (a run-up, a flight) is stale.
/// </summary>
internal static class DriveLapse
{
    /// <param name="askedFrame">The game's frame counter at the last ask (it wraps; the difference is taken unsigned).</param>
    public static bool Lapsed(uint askedFrame, uint frame) => frame - askedFrame > 1;
}
