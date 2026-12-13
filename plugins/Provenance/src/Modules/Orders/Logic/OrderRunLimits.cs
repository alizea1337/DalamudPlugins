using System;
using Provenance.Core.Logic.Run;

namespace Provenance.Modules.Orders.Logic;

/// <summary>Limits belong to the run the player started, including any orders it goes on to.</summary>
internal sealed class OrderRunLimits
{
    public VendorSpending Vendors { get; } = new();
    private long startingGil;
    public DateTime? StartedAt { get; private set; }
    public int KnockOuts { get; private set; }

    public void Start(bool queued, DateTime now, long gil, int vendorLimit = 0)
    {
        if (queued) return;
        StartedAt = now;
        startingGil = gil;
        Vendors.Reset(vendorLimit);
        KnockOuts = 0;
    }

    public void KnockOut() => KnockOuts++;
    public long? GilLeft(int limit, long held) => Vendors.Remaining(limit, startingGil - held);
    public bool Expired(int minutes, DateTime now) =>
        minutes > 0 && StartedAt is { } start && now - start >= TimeSpan.FromMinutes(minutes);
}
