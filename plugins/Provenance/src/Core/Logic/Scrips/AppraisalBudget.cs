using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Core.Logic.Scrips;

/// <summary>A turn-in's wallet goal per currency, calculated once before submitting anything.</summary>
internal sealed class AppraisalBudget
{
    private readonly Dictionary<uint, int> goals;

    private AppraisalBudget(Dictionary<uint, int> goals) => this.goals = goals;

    public static AppraisalBudget For(IEnumerable<ScripPool> pools, Func<uint, int> held, Func<uint, int> cap)
        => new(pools.GroupBy(p => p.Currency).ToDictionary(g => g.Key, g =>
            (int)Math.Min(Math.Max(0, cap(g.Key)), Math.Max(0L, (long)held(g.Key) + g.Max(p => p.Missing)))));

    /// <summary>Once the shortfall is covered, retain that currency's surplus unless freeing slots requires more.</summary>
    public bool Covered(uint currency, int held, bool needsSlots)
        => !needsSlots && goals.TryGetValue(currency, out var goal) && held >= goal;
}
