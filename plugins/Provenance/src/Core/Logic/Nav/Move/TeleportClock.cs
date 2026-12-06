namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// Times a teleport from the start of its cast to standing at the far aetheryte, for <see cref="MoveMeasure.Teleport"/> (to
/// another zone) or <see cref="MoveMeasure.TeleportInZone"/> (within the zone). The travel code says when a cast starts, how
/// the casting and loading flags stand each frame, when the character stands there and when a teleport was cut short; this
/// decides what counts. Only a cast that leads straight into its loading screen counts: one whose casting ends without a
/// loading screen soon after (interrupted, or another cast that was running when the request went out), one followed by a
/// new cast before any loading screen (the player cast again), or a trip given up or cancelled meanwhile gives no sample,
/// and a cast tried again by the travel code is timed from the new cast. It also tells the travel code when no cast has run for a
/// while (<see cref="Quiet"/>): a teleport asked for while another cast runs, or just after one, could be refused by the game or
/// lead into someone else's loading screen and be timed as ours.
/// </summary>
public sealed class TeleportClock
{
    /// <summary>
    /// The loading screen follows the end of the cast within this (the teleport's own effect plays between; a starting value,
    /// generous: the logs show no gap of a second).
    /// </summary>
    public const double LoadingAfterCast = 3;

    private double castAt = double.NaN;
    private bool inZone;
    private bool castSeen, loadSeen;
    /// <summary>The cast was cut short by what the frames showed (<see cref="Frame"/>), not by the travel code.</summary>
    private bool cutByFrame;
    private double castEndedAt = double.NaN;
    private double lastCastingAt = double.NegativeInfinity;

    /// <summary>A teleport's cast was asked for now (a cast tried again starts the time afresh).</summary>
    public void Cast(double now, bool inZone)
    {
        castAt = now;
        this.inZone = inZone;
        castSeen = loadSeen = cutByFrame = false;
        castEndedAt = double.NaN;
    }

    /// <summary>
    /// One frame: whether the character is casting, and whether a loading screen is up. Says why, on the frame it happens, when it
    /// stops timing the teleport (for the debug log: a flickering casting flag would otherwise drop every teleport silently).
    /// </summary>
    public string? Frame(double now, bool casting, bool loading)
    {
        if (casting) lastCastingAt = now;
        if (double.IsNaN(castAt) || loadSeen) return null;
        if (loading)
        {
            loadSeen = true;
            return null;
        }
        if (casting)
        {
            if (double.IsNaN(castEndedAt))
            {
                castSeen = true;
                return null;
            }
            CutShort();
            cutByFrame = true;
            return "casting again after the cast ended with no loading screen between (cast anew, or the casting flag flickered)";
        }
        if (!castSeen) return null;
        if (double.IsNaN(castEndedAt)) castEndedAt = now;
        else if (now - castEndedAt > LoadingAfterCast)
        {
            CutShort();
            cutByFrame = true;
            return $"no loading screen within {LoadingAfterCast:0} s of the cast's end (interrupted, or another cast)";
        }
        return null;
    }

    /// <summary>
    /// No cast has run for <see cref="LoadingAfterCast"/>: a teleport asked for now is ours alone (one that just ended may still lead
    /// into its loading screen). The travel code waits for this, within its own deadline, before it asks for a teleport.
    /// </summary>
    public bool Quiet(double now) => now - lastCastingAt >= LoadingAfterCast;

    /// <summary>
    /// The teleport's cast was cut short by what the frames showed (<see cref="Frame"/> said why) and no cast has run since for
    /// <see cref="LoadingAfterCast"/>: the teleport isn't coming. A casting flag that flickered mid-cast drops the measurement at once, but
    /// the cast may still lead into its loading screen, so the travel code walks on only once this says so.
    /// </summary>
    public bool CastStopped(double now) => cutByFrame && Quiet(now);

    /// <summary>The teleport didn't happen as cast (interrupted, the trip given up or cancelled): no sample from it.</summary>
    public void CutShort() => castAt = double.NaN;

    /// <summary>The character stands at the far aetheryte: the teleport's time when it is a sample, else null.</summary>
    public MeasureSample? Arrived(double now)
    {
        var from = castAt;
        castAt = double.NaN;
        return double.IsNaN(from) || now < from ? null : new MeasureSample(MoveMeasures.TeleportOf(inZone), (float)(now - from));
    }
}
