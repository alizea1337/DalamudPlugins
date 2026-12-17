using Provenance.Core.Logic.Run;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Relics.Logic;

internal enum PurchaseOutcome { Pending, Received, NotBought }

/// <summary>What the player saw before confirming Forget. Never infer ownership from a similar item.</summary>
internal sealed record RelicPurchaseReview(object Order, PendingAction? Recovery, uint Item, long Quantity,
    long Cost, uint Currency, int Before, int? BalanceBefore, int? Held = null, int? Balance = null)
{
    internal static PendingAction? Owned(PendingAction? action) =>
        action is { Activity: RelicExchange.Owner, Kind: ActionKind.Purchase or ActionKind.Exchange } ? action : null;

    internal static PendingAction? RecoveryFor(VendorPurchase vendor, PendingAction? pending) =>
        Owned(pending) is { Kind: ActionKind.Purchase } entry && entry.Item == vendor.Item
        && entry.Before == vendor.Before && entry.Quantity == vendor.Count && entry.Gil == vendor.Cost ? entry : null;

    internal static RelicPurchaseReview? For(RelicRunState? state, PendingAction? pending)
    {
        if (state?.PendingVendor is { } vendor)
            return new(vendor, RecoveryFor(vendor, pending), vendor.Item, vendor.Count, vendor.Cost, 1, vendor.Before,
                vendor.GilBefore > 0 ? vendor.GilBefore : null);
        // The direct scrip order is saved in RelicRunState alone.
        if (state?.Pending is { Decision: RelicDecision.BuyBase } tool)
            return new(tool, null, tool.Incoming, 1, tool.Price, tool.Outgoing, tool.BeforeIncoming, tool.Before);
        // The journal can survive a crash between recording an action and saving the order.
        if (state?.Pending is { Decision: RelicDecision.BuySupply } supply)
            return new(supply, null, supply.Incoming, supply.Quantity, supply.Price, supply.Outgoing, supply.BeforeIncoming, supply.Before);
        var recovery = Owned(pending);
        return recovery == null ? null : new(recovery, recovery, recovery.Item, recovery.Quantity, recovery.Gil,
            1, recovery.Before, null);
    }

    internal bool Matches(RelicPurchaseReview? current) => current != null && ReferenceEquals(Order, current.Order)
        && ReferenceEquals(Recovery, current.Recovery) && this == current;

    internal string Describe(string item)
    {
        static string Number(int? value) => value?.ToString("N0", Culture) ?? L("Unknown");
        var price = Currency == 1 ? L($"{Quantity:N0} × {item} for {Cost:N0} gil.")
            : Order is RelicPending { Supply.Seals: true } ? L($"{Quantity:N0} × {item} for {Cost:N0} company seals.")
            : L($"{Quantity:N0} × {item} for {Cost:N0} Purple Scrips.");
        var items = Order is not RelicPending || Order is RelicPending { Supply.Offer.Gil: false } ? L($"In your bags · {Before:N0} before, {Number(Held)} now.")
            : L($"Tools equipped or in your bags and Armoury Chest · {Before:N0} before, {Number(Held)} now.");
        return price + " " + items + " " + L($"Balance · {Number(BalanceBefore)} before, {Number(Balance)} now.");
    }
}

/// <summary>Start a fresh receipt wait on reload. Time with an open window never counts as quiet.</summary>
internal sealed class RelicSettlement(object order, long now)
{
    private readonly long receiptBy = now + ExchangeReceipt.TimeoutSeconds * 1000;
    private long? quietSince, deadline;
    public object Order { get; } = order;
    public bool Finished { get; set; }
    public bool Expired(long at) => at >= deadline;

    public bool Ready(long at, bool closed)
    {
        if (at < receiptBy) return false;
        // The shop's own bounded failure cleanup can still be running at the receipt deadline.
        deadline ??= at + 10000;
        if (!closed || Expired(at))
        {
            quietSince = null;
            return false;
        }
        quietSince ??= at;
        return at >= quietSince + 3000;
    }
}
