using System;

namespace Provenance.Core.Logic.Run;

/// <summary>Gil committed at a vendor's displayed price, including a purchase awaiting the game's receipt.</summary>
internal sealed class VendorSpending
{
    private long committed, pendingCost;
    private ExchangeReceipt? receipt;
    private object? buyer;
    public uint PendingItem { get; private set; }

    public long? Remaining(int limit) => limit > 0 ? Math.Max(0, limit - committed) : null;
    public uint PendingFor(object? shopper) => ReferenceEquals(buyer, shopper) ? PendingItem : 0;

    public void Order(uint item, int owned, int amount, long price, DateTime now, object? shopper = null)
    {
        if (receipt != null) throw new InvalidOperationException("The previous purchase is still pending.");
        PendingItem = item;
        buyer = shopper;
        pendingCost = amount * price;
        committed += pendingCost;
        receipt = new ExchangeReceipt(owned, buying: true, now);
    }

    public ExchangeState Read(int owned, DateTime now, object? shopper = null)
    {
        if (receipt != null && !ReferenceEquals(buyer, shopper)) return ExchangeState.Waiting;
        var state = receipt?.Read(owned, now) ?? ExchangeState.Received;
        if (state != ExchangeState.Waiting) Cancel(declined: false, shopper);
        return state;
    }

    public bool TryConfirm(DateTime now, bool sceneBusy, object? shopper = null)
        => ReferenceEquals(buyer, shopper) && receipt?.TryConfirm(now, sceneBusy, true) == true;

    // A missing acknowledgement can still arrive late. Only a declined confirmation frees the reserved gil.
    public void Cancel(bool declined, object? shopper = null)
    {
        if (!ReferenceEquals(buyer, shopper)) return;
        if (declined) committed -= pendingCost;
        PendingItem = 0;
        pendingCost = 0;
        receipt = null;
        buyer = null;
    }

    public void Reset()
    {
        Cancel(declined: false, buyer);
        committed = 0;
    }
}
