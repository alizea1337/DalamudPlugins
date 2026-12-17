using System;
using System.Linq;

namespace Provenance.Modules.Relics.Logic;

public sealed partial class RelicRunState
{
    private bool MayBuy(RelicStatus status, RelicStock stock, uint job, int balance, RelicSupplyOrder order) =>
        !Delivered && Job == job && status.Next?.Stage is { } stage && stage.Series == Series && stage.Tool == Tool
        && stage.Previous == Previous && status.BuyNow == order && status.Work?.Funds(order.Offer.Currency) == balance
        && stock.Loaded && Unchanged(stock) && order.Cost > 0 && balance >= order.Cost && Approves(status)
        && Approval?.Supplies.Any(s => s.Covers(order)) == true;

    internal bool OrderSupply(RelicStatus status, RelicStock stock, uint job, int balance, Action save, Func<bool> submit)
    {
        if (Pending != null || status.BuyNow is not { } order || !MayBuy(status, stock, job, balance, order)) return false;
        var offer = order.Offer;
        return Press(new RelicPending
        {
            Decision = RelicDecision.BuySupply, Supply = order, Outgoing = offer.Currency, Before = balance,
            Incoming = offer.Item, BeforeIncoming = stock.Count(offer.Item) ?? -1, Quantity = order.Count,
            Price = checked((int)order.Cost),
        }, "order", save, submit);
    }

    internal bool CanConfirmSupply(RelicStatus status, RelicStock stock, uint job, int balance) =>
        Pending is { Decision: RelicDecision.BuySupply, Button: "order", Supply: { } order } pending
        && pending.Before == balance && pending.BeforeIncoming == stock.Count(order.Offer.Item)
        && MayBuy(status, stock, job, balance, order);

    private RelicPending? SupplyOrder => Pending is { Decision: RelicDecision.BuySupply, Supply: { } order } p
        && p.Price == order.Cost && p.Price > 0 && p.Quantity == order.Count && p.Quantity > 0
        && p.Incoming == order.Offer.Item && p.Outgoing == order.Offer.Currency && p.Before >= p.Price && p.BeforeIncoming >= 0
        ? p : null;

    internal bool ReceiveSupply(RelicStock stock, int? balance)
    {
        if (!stock.Loaded || SupplyOrder is not { Supply: { } order } p || Approval?.Supplies is not { } approved) return false;
        var current = stock.Count(p.Incoming);
        if (balance != p.Before - p.Price || current != p.BeforeIncoming + p.Quantity)
        {
            if (p.Button == "confirm") UnchangedPurchase(p.BeforeIncoming, p.Before, current, balance);
            return false;
        }
        var index = approved.FindIndex(o => o.Covers(order));
        if (index < 0) return false;
        if (order.Offer.Gil)
        {
            if (order.Offer.Shop != LegacyRows.Recovery || p.BeforeIncoming != 0
                || stock.Unique(p.Incoming) is not { Count: 1, Hq: false, Rating: null } hand || hand.Job != Job
                || p.Incoming != Previous && (Previous != 0 || p.Incoming != Tool)) return false;
            GilSpent += p.Price;
            if (p.Incoming == Tool) Delivered = true;
            else BaseAcquired = true;
        }
        else
        {
            if (order.Seals) SealsSpent += p.Price;
            else ScripSpent += p.Price;
            if (order.Offer.Shop != LegacyRows.Books)
            {
                var indexHeld = Items.FindIndex(h => h.Item == p.Incoming && !h.Collectable && !h.Hq);
                if (indexHeld < 0) Items.Add(new(p.Incoming, p.Quantity, false));
                else Items[indexHeld] = Items[indexHeld] with { Count = Items[indexHeld].Count + p.Quantity };
            }
        }
        var remaining = approved[index].Count - p.Quantity;
        if (remaining == 0) approved.RemoveAt(index);
        else approved[index] = order with { Count = remaining };
        PurchaseDisputed = false;
        Pending = null;
        return true;
    }
}
