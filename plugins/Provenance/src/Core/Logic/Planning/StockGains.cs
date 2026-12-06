using System;
using System.Collections.Generic;

namespace Provenance.Core.Logic.Planning;

/// <summary>
/// What a run gained since it began, by item, counted everywhere it can be (bags, saddlebag, retainers), whatever the
/// stock settings say: ticking or unticking a stock source mid-run neither counts what's owned as made nor forgets what
/// was made, and taking items from a retainer only moves them (<see cref="PlannerOptions.TargetGained"/>).
/// </summary>
/// <param name="StartAll">Counts when the run began (normal and high quality together).</param>
/// <param name="StartHq">The high-quality ones among them (bags and saddlebag: retainers aren't told apart).</param>
/// <param name="NowAll">Counts now; null when they couldn't be read (nothing counts as gained then).</param>
/// <param name="NowHq">The high-quality ones among them.</param>
public sealed record StockGains(IReadOnlyDictionary<uint, int> StartAll, IReadOnlyDictionary<uint, int> StartHq,
    IReadOnlyDictionary<uint, int>? NowAll, IReadOnlyDictionary<uint, int>? NowHq)
{
    /// <summary>
    /// How many of an item were gained, all of them or (<paramref name="hqOnly"/>) the high-quality ones; never below 0.
    /// High-quality ones count at most as many as were gained in all, so ones taken from a retainer (counted there
    /// without their quality) are no gain.
    /// </summary>
    public int Of(uint itemId, bool hqOnly)
    {
        var all = Gained(StartAll, NowAll, itemId);
        return hqOnly ? Math.Min(all, Gained(StartHq, NowHq, itemId)) : all;
    }

    private static int Gained(IReadOnlyDictionary<uint, int> start, IReadOnlyDictionary<uint, int>? now, uint itemId)
        => now == null ? 0 : Math.Max(0, now.GetValueOrDefault(itemId) - start.GetValueOrDefault(itemId));
}
