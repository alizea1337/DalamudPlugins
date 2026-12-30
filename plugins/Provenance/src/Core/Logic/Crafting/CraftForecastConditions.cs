using System;
using System.Numerics;

namespace Provenance.Core.Logic.Crafting;

/// <summary>Condition estimates for offline forecasts. The caller supplies one uniform roll in [0, 1).</summary>
internal static class CraftForecastConditions
{
    // Artisan's Simulator.GetTransitionByRoll estimates equal chances for the six Material Miracle outcomes.
    private static readonly CraftCondition[] MiracleOutcomes = Array.FindAll(Enum.GetValues<CraftCondition>(),
        condition => (CraftConditions.MiracleMask & (1 << (int)condition)) != 0);

    public static bool Supports(int mask) => mask == CraftConditions.OrdinaryMask || !ExpertRates(mask).IsEmpty;

    /// <summary>
    /// Opening Material Miracle and subsequent rolls under the effect use the same probability table.
    /// </summary>
    public static CraftCondition Next(int mask, CraftCondition current, int level, double roll, bool miracle = false)
    {
        if (roll is not (>= 0 and < 1)) throw new ArgumentOutOfRangeException(nameof(roll));
        var rates = ExpertRates(mask);
        if (rates.IsEmpty && mask != CraftConditions.OrdinaryMask) throw new ArgumentOutOfRangeException(nameof(mask));
        // The last boosted roll can still be on screen after Miracle ends. This also covers the
        // guaranteed Sturdy after Robust on recipes that cannot randomly roll Sturdy.
        if ((uint)current > (uint)CraftCondition.Robust || ((mask | CraftConditions.MiracleMask) & (1 << (int)current)) == 0)
            throw new ArgumentOutOfRangeException(nameof(current));
        if (miracle) return MiracleOutcomes[(int)(roll * MiracleOutcomes.Length)];
        if (mask == CraftConditions.OrdinaryMask) return CraftConditions.Next(current, roll, level);
        if (current is CraftCondition.GoodOmen or CraftCondition.Robust) return CraftConditions.AfterStep(current);
        var remaining = (uint)mask;
        var cumulative = 0;
        foreach (var percent in rates)
        {
            cumulative += percent;
            if (roll < cumulative / 100d) return (CraftCondition)BitOperations.TrailingZeroCount(remaining);
            remaining &= remaining - 1; // Move to the next enabled condition.
        }
        throw new ArgumentOutOfRangeException(nameof(roll));
    }

    // Community estimates adapted from Artisan's CraftingLogic/State.cs, ExpertConditionOdds
    // (516afcbaa5dd7434f029cf68791183c49da6e1aa, BSD 3-Clause, see NOTICE.md).
    // Percentages in ascending order of enabled recipe bits, including Normal. No guessed defaults.
    internal static ReadOnlySpan<byte> ExpertRates(int mask) => mask switch
    {
        19 or 35 or 67 or 131 or 259 => [48, 12, 40],
        115 => [46, 12, 15, 15, 12],
        243 => [30, 12, 19, 12, 15, 12],
        435 => [40, 12, 12, 12, 12, 12],
        483 => [37, 12, 15, 12, 12, 12],
        499 => [30, 12, 13, 10, 10, 10, 15],
        515 => [68, 2, 30],
        627 => [42, 4, 15, 15, 12, 12],
        995 => [32, 4, 15, 10, 12, 15, 12],
        1011 => [22, 12, 12, 12, 10, 10, 12, 10],
        1363 => [45, 12, 13, 10, 12, 8],
        1459 => [32, 12, 15, 10, 12, 14, 5],
        1491 => [25, 17, 12, 11, 15, 10, 10],
        1523 => [20, 12, 15, 8, 15, 10, 10, 10],
        _ => [],
    };
}
