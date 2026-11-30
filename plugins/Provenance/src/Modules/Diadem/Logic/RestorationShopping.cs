using System;

namespace Provenance.Modules.Diadem.Logic;

public enum PurchaseEvidence { Pending, Received, Ambiguous }

/// <summary>Inventory and scrip balance immediately before a single exchange request.</summary>
public sealed record RestorationReceipt(uint Item, int Before, int ScripsBefore, int Units, int Cost, int Exchanges)
{
    public PurchaseEvidence Check(int held, int scrips)
    {
        if (held == Before && scrips == ScripsBefore) return PurchaseEvidence.Pending;
        var exchange = new Core.Logic.Run.ExchangeBalance(Item, 0, Before, ScripsBefore, Units, Cost, Exchanges);
        return exchange.Received(held, scrips) ? PurchaseEvidence.Received : PurchaseEvidence.Ambiguous;
    }
}

public static class RestorationShopping
{
    public static (int Exchanges, int Items) Batch(int requested, int units, int cost, int scrips)
    {
        if (requested <= 0 || units <= 0 || cost <= 0 || scrips < cost) return default;
        var count = (int)Math.Min(Math.Min(99, scrips / cost), ((long)requested + units - 1) / units);
        count = Math.Min(count, int.MaxValue / units);
        return (count, count * units);
    }
}
