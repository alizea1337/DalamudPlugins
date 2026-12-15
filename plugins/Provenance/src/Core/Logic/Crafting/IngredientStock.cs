using System;
using Provenance.Core.Logic.Inventory;

namespace Provenance.Core.Logic.Crafting;

/// <summary>How many of an ingredient a crafter may put into a synthesis, per quality.</summary>
internal static class IngredientStock
{
    /// <param name="bag">Copies of this quality in the bags.</param>
    /// <param name="orderKeptHq">HQ ones the order keeps for itself (0 for normal quality).</param>
    /// <param name="limit">The caller's own limit (an expedition's hand-in items left out), or null.</param>
    /// <param name="held">Copies of this quality reserved for another activity (<see cref="ItemReservations"/>).</param>
    public static int Usable(int bag, int orderKeptHq, int? limit, int held)
        => ItemReservations.Free(limit ?? Math.Max(0, bag - orderKeptHq), held);

    /// <summary>The usable copies of both qualities cover the recipe's amount.</summary>
    public static bool Enough(int amount, int usableNq, int usableHq) => usableNq + usableHq >= amount;
}
