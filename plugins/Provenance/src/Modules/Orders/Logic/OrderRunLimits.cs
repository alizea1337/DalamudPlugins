using System;

namespace Provenance.Modules.Orders.Logic;

/// <summary>Limits belong to the run the player started, including any orders it goes on to.</summary>
internal sealed class OrderRunLimits
{
    private long startingGil;
    public DateTime? StartedAt { get; private set; }
    public int KnockOuts { get; private set; }

    public void Start(bool queued, DateTime now, long gil)
    {
        if (queued) return;
        StartedAt = now;
        startingGil = gil;
        KnockOuts = 0;
    }

    public void KnockOut() => KnockOuts++;
    public long? GilLeft(int limit, long held) => limit > 0 ? Math.Max(0, limit - (startingGil - held)) : null;
    public bool Expired(int minutes, DateTime now) =>
        minutes > 0 && StartedAt is { } start && now - start >= TimeSpan.FromMinutes(minutes);
}
