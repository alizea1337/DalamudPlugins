using System;
using System.Collections.Generic;
using Provenance.Core.Logic.Text;

namespace Provenance.Core.Logic.Run;

internal sealed class VendorBuyWait
{
    private long? deadline;
    internal bool Expired(long now) => now >= deadline;

    internal bool Busy(long now, bool busy)
    {
        if (busy) deadline ??= now + 5000;
        else deadline = null;
        return busy;
    }
    internal void Sent() => deadline = null;
}

// Keep the values for Addon 3406, never the rendered question or a pointer to its shop.
public sealed record VendorPurchase(uint Item, int Count, uint Price, int Before, ulong Actor, ushort Shop, int GilBefore = 0)
{
    public bool ConfirmationAttempted { get; set; }
    public ushort Dialog { get; set; }
    internal long Cost => (long)Count * Price;

    /// <summary>How many to ask a shop for in one go: its window takes 99, and what doesn't stack (gear) comes one at a time.</summary>
    internal static int AtOnce(int left, int stackSize) => Math.Min(Math.Min(99, left), Math.Max(1, stackSize));

    internal QuestionShape? Bind(Func<uint, int, uint, QuestionShape?> render) =>
        Item != 0 && Count is > 0 and <= 99 && Cost is > 0 and <= uint.MaxValue ? render(Item, Count, Price) : null;

    internal bool CanDecline(ulong actor, ushort shop, int held, ushort dialog) => !ConfirmationAttempted
        && Actor != 0 && Actor == actor && Shop != 0 && Shop == shop && Before == held
        && dialog != 0 && (Dialog == 0 || Dialog == dialog);

    internal bool CanRefund(int held, int gil) => !ConfirmationAttempted && Before == held && GilBefore > 0 && GilBefore == gil;

    internal bool Received(int? held, int? gil) => Cost > 0 && GilBefore >= Cost
        && (long?)held - Before == Count && gil == GilBefore - Cost;

    internal static string Describe(string? prompt, IReadOnlyList<QuestionShape> known) =>
        prompt != null && QuestionShape.AnyFits(prompt, known) ? prompt : $"other ({prompt?.Length ?? 0} chars)";
}

/// <summary>Gil committed at a vendor's displayed price, including a purchase awaiting the game's receipt.</summary>
internal sealed class VendorSpending
{
    private int startingLimit;
    private long committed, pendingCost;
    private ExchangeReceipt? receipt;
    private object? buyer;
    public uint PendingItem { get; private set; }
    public long Committed => committed;

    // A run started without a cap follows the live setting. Otherwise the starting cap is the ceiling.
    private int Limit(int current) => startingLimit > 0 && (current <= 0 || current > startingLimit) ? startingLimit : current;
    public bool WithinLimit(int limit) => Limit(limit) <= 0 || committed <= Limit(limit);

    // Where travel also counts, use the stricter bound. A purchase can appear in both totals.
    public long? Remaining(int limit, long netSpent = 0)
    {
        var cap = Limit(limit);
        return cap > 0 ? Math.Max(0, cap - Math.Max(committed, netSpent)) : null;
    }
    public uint PendingFor(object? shopper) => ReferenceEquals(buyer, shopper) ? PendingItem : 0;
    internal bool ReceiptExpired(DateTime now, object shopper) =>
        ReferenceEquals(buyer, shopper) && receipt?.Read(false, now) == ExchangeState.TimedOut;

    public void Order(uint item, int owned, int amount, long price, DateTime now, object? shopper = null)
    {
        if (receipt != null) throw new InvalidOperationException("The previous purchase is still pending.");
        PendingItem = item;
        buyer = shopper;
        pendingCost = amount * price;
        committed += pendingCost;
        receipt = new ExchangeReceipt(owned, buying: true, now, amount);
    }

    public ExchangeState Read(int owned, DateTime now, object? shopper = null)
    {
        if (receipt != null && !ReferenceEquals(buyer, shopper)) return ExchangeState.Waiting;
        return FinishRead(receipt?.Read(owned, now) ?? ExchangeState.Received, shopper);
    }

    internal ExchangeState ReadBound(VendorPurchase order, int? held, int? gil, DateTime now, object shopper)
    {
        if (receipt == null || PendingFor(shopper) != order.Item || pendingCost != order.Cost) return ExchangeState.Waiting;
        return FinishRead(receipt.Read(order.Received(held, gil), now), shopper);
    }

    private ExchangeState FinishRead(ExchangeState state, object? shopper)
    {
        if (state != ExchangeState.Waiting) Cancel(declined: false, shopper);
        return state;
    }

    public bool TryConfirm(DateTime now, bool sceneBusy, object? shopper = null)
        => ReferenceEquals(buyer, shopper) && receipt?.TryConfirm(now, sceneBusy, true) == true;

    // Keep an ambiguous send marked across a restart. Only a definite no-click frees both latches.
    internal bool ConfirmBound(DateTime now, object shopper, VendorPurchase order, Action save, Func<bool> click) =>
        !order.ConfirmationAttempted && PendingFor(shopper) == order.Item && receipt?.TryConfirm(now, false, true, () =>
        {
            order.ConfirmationAttempted = true;
            save();
            if (click()) return true;
            order.ConfirmationAttempted = false;
            save();
            return false;
        }) == true;

    // A shop window can remain visible after Yes. A second button click cannot prove the first was cancelled.
    public bool CanDecline(object? shopper) => ReferenceEquals(buyer, shopper) && receipt is { ConfirmationAttempted: false };

    // A missing acknowledgement can still arrive late. Only a declined confirmation frees the reserved gil.
    public void Cancel(bool declined, object? shopper = null)
    {
        if (!ReferenceEquals(buyer, shopper)) return;
        if (declined && CanDecline(shopper)) committed -= pendingCost;
        PendingItem = 0;
        pendingCost = 0;
        receipt = null;
        buyer = null;
    }

    public void Reset(int limit = 0)
    {
        startingLimit = limit;
        Cancel(declined: false, buyer);
        committed = 0;
    }
}
