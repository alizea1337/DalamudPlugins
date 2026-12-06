using System.Collections.Generic;
using System.Linq;

namespace Provenance.Core.Logic.Run;

/// <summary>One value of a game window, reduced to what the checks read.</summary>
/// <param name="Set">False while the value is unset (the game's "undefined" or "null" type).</param>
/// <param name="Number">The value when it is a whole number of zero or more; null otherwise.</param>
internal readonly record struct DialogValue(bool Set, uint? Number)
{
    public static readonly DialogValue Unset = new(false, null);
    public static DialogValue Of(uint number) => new(true, number);
    /// <summary>An unused slot: unset, or 0.</summary>
    public bool Empty => !Set || Number == 0;
    public override string ToString() => !Set ? "unset" : Number?.ToString() ?? "not a number";
}

/// <summary>What an exchange confirmation must show before its Exchange button is clicked.</summary>
internal static class ExchangeDialog
{
    /// <summary>The values of the item-exchange confirmation the checks read.</summary>
    private static readonly int[] Read = [8, 9, 18, 19, 23, 24, 25, 29, 30, 31];

    /// <summary>
    /// Null when the item-exchange confirmation (35 values: rewards at 8-9 with counts at 18-19, costs at 23-25 with
    /// totals at 29-31) shows exactly one reward, <paramref name="item"/> times <paramref name="outputs"/>, for exactly
    /// one cost, <paramref name="cost"/> of <paramref name="currency"/>; otherwise which check failed.
    /// </summary>
    public static string? ItemTerms(IReadOnlyList<DialogValue> v, uint item, long outputs, uint currency, long cost)
    {
        if (v.Count != 35) return $"{v.Count} values, expected 35";
        if (v[8].Number != item) return $"reward {v[8]}, expected item {item}";
        // The game leaves slots after the last reward or cost unset (the scrip exchange) or writes 0 (the plain exchange).
        if (!v[9].Empty || !v[19].Empty) return $"a second reward ({v[9]}, count {v[19]})";
        // Things that don't stack show no count (0): one each.
        if (v[18].Number is not uint units || (units == 0 ? 1 : units) != outputs) return $"reward count {v[18]}, expected {outputs}";
        if (v[23].Number != currency) return $"cost item {v[23]}, expected {currency}";
        if (!v[24].Empty || !v[25].Empty) return $"a second cost ({v[24]}, {v[25]})";
        if (v[29].Number != cost) return $"cost total {v[29]}, expected {cost}";
        if (!v[30].Empty || !v[31].Empty) return $"a second cost total ({v[30]}, {v[31]})";
        return null;
    }

    /// <summary>For the debug log: the values <see cref="ItemTerms"/> reads.</summary>
    public static string Describe(IReadOnlyList<DialogValue> v)
        => $"{v.Count} values; " + string.Join(", ", Read.Where(i => i < v.Count).Select(i => $"{i}={v[i]}"));
}
