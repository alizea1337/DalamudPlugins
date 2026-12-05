namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// Times a teleport from the start of its cast to standing in the new zone, for <see cref="MoveMeasure.Teleport"/>. The
/// travel code says when a cast starts, when the character stands in the new zone and when a teleport was cut short; this
/// decides what counts. Only a cast that ends in the new zone counts: one that was interrupted (no loading screen came)
/// or a trip given up or cancelled meanwhile gives no sample, and a cast tried again is timed from the new cast.
/// </summary>
public sealed class TeleportClock
{
    private double castAt = double.NaN;

    /// <summary>A teleport's cast starts now (a cast tried again starts the time afresh).</summary>
    public void Cast(double now) => castAt = now;

    /// <summary>The teleport didn't happen as cast (interrupted, the trip given up or cancelled): no sample from it.</summary>
    public void CutShort() => castAt = double.NaN;

    /// <summary>The character stands in the new zone: the teleport's time when it is a sample, else null.</summary>
    public float? Arrived(double now)
    {
        var from = castAt;
        castAt = double.NaN;
        return double.IsNaN(from) || now < from ? null : (float)(now - from);
    }
}
