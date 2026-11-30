using System;

namespace Provenance.Core.Logic.Run;

/// <summary>A saved, character-bound exchange. Both sides of the trade must match before the shopping list changes.</summary>
public sealed record ExchangeBalance(uint Item, uint Currency, int OwnedBefore, int BalanceBefore, int Units, int Price, int Exchanges)
{
    public static long CostFor(int requested, int units, int price)
        => requested > 0 && units > 0 && price > 0 ? ((long)requested + units - 1) / units * price : 0;

    public static int Affordable(int requested, int units, int price, int budget)
    {
        if (requested <= 0 || price <= 0 || units <= 0 || budget < price) return 0;
        var exchanges = Math.Min(99, budget / price);
        return (int)Math.Min(requested, (long)exchanges * units);
    }

    public bool Received(int held, int balance) => Units > 0 && Price > 0 && Exchanges > 0
        && (long)held - OwnedBefore == (long)Units * Exchanges && (long)BalanceBefore - balance == (long)Price * Exchanges;
}
