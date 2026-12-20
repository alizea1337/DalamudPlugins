using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Core.Logic.Scrips;

/// <summary>Each currency's turn-in goal starts from its first reliable balance, even if the wallet was loading on arrival.</summary>
internal sealed class AppraisalBudget
{
    private readonly Dictionary<uint, Goal> goals;

    private AppraisalBudget(Dictionary<uint, Goal> goals) => this.goals = goals;

    public static AppraisalBudget For(IEnumerable<ScripPool> pools, Func<uint, int?> held, Func<uint, int> cap)
        => new(pools.GroupBy(p => p.Currency).ToDictionary(g => g.Key, g =>
            new Goal(held(g.Key), g.Max(p => p.Missing), cap(g.Key))));

    /// <summary>Once the shortfall is covered, retain that currency's surplus unless freeing slots requires more.</summary>
    public bool Covered(uint currency, int? held, bool needsSlots)
        => goals.TryGetValue(currency, out var goal) && goal.Reached(held) && !needsSlots;

    // Arriving with a loading wallet must not turn a shortfall of 100 into a target balance of 100.
    // Record the baseline even when the first trades are needed just to make space.
    private sealed class Goal(int? initial, int missing, int cap)
    {
        private int? before = initial;

        public bool Reached(int? balance)
        {
            if (balance is not { } now) return false;
            before ??= now;
            return now >= Math.Clamp((long)before.Value + missing, 0, Math.Max(0, cap));
        }
    }
}
