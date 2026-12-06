namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// Times a teleport from the start of its cast to standing at the far aetheryte, for <see cref="MoveMeasure.Teleport"/> (to
/// another zone) or <see cref="MoveMeasure.TeleportInZone"/> (within the zone). The travel code says when a cast starts, how
/// the casting and loading flags stand each frame, when the character stands there and when a teleport was cut short; this
/// decides what counts. Only a cast that leads straight into its loading screen counts: one whose casting ends without a
/// loading screen soon after (interrupted, or another cast that was running when the request went out), one followed by a
/// new cast before any loading screen (the player cast again), or a trip given up or cancelled meanwhile gives no sample,
/// and a cast tried again by the travel code is timed from the new cast.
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
    private double castEndedAt = double.NaN;

    /// <summary>A teleport's cast was asked for now (a cast tried again starts the time afresh).</summary>
    public void Cast(double now, bool inZone)
    {
        castAt = now;
        this.inZone = inZone;
        castSeen = loadSeen = false;
        castEndedAt = double.NaN;
    }

    /// <summary>One frame: whether the character is casting, and whether a loading screen is up.</summary>
    public void Frame(double now, bool casting, bool loading)
    {
        if (double.IsNaN(castAt) || loadSeen) return;
        if (loading)
        {
            loadSeen = true;
            return;
        }
        if (casting)
        {
            // Casting again after the cast ended, with no loading screen between: the player cast anew.
            if (!double.IsNaN(castEndedAt)) CutShort();
            else castSeen = true;
            return;
        }
        if (!castSeen) return;
        if (double.IsNaN(castEndedAt)) castEndedAt = now;
        else if (now - castEndedAt > LoadingAfterCast) CutShort();
    }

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
