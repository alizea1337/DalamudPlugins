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
/// <param name="StartRetainers">The retainers' part of <paramref name="StartAll"/> (as last seen); null: not known.</param>
/// <param name="NowRetainers">The retainers' part of <paramref name="NowAll"/>; null: not known.</param>
public sealed record StockGains(IReadOnlyDictionary<uint, int> StartAll, IReadOnlyDictionary<uint, int> StartHq,
    IReadOnlyDictionary<uint, int>? NowAll, IReadOnlyDictionary<uint, int>? NowHq,
    IReadOnlyDictionary<uint, int>? StartRetainers = null, IReadOnlyDictionary<uint, int>? NowRetainers = null)
{
    /// <summary>
    /// How many of an item were gained, all of them or (<paramref name="hqOnly"/>) the high-quality ones; never below 0.
    /// The retainers are the only place quality isn't known: high-quality ones in the bags count less as many as left the
    /// retainers, so high-quality ones taken from a retainer are no gain, whatever normal ones were used meanwhile.
    /// </summary>
    public int Of(uint itemId, bool hqOnly)
    {
        var retainerChange = StartRetainers == null || NowRetainers == null ? 0
            : NowRetainers.GetValueOrDefault(itemId) - StartRetainers.GetValueOrDefault(itemId);
        // All includes retainers. A newly seen stack in the cache cannot prove a purchase or craft.
        // HQ excludes retainers, so a withdrawal can look like new HQ stock in the bags.
        return hqOnly
            ? Math.Max(0, Gained(StartHq, NowHq, itemId) - Math.Max(0, -retainerChange))
            : Math.Max(0, Gained(StartAll, NowAll, itemId) - Math.Max(0, retainerChange));
    }

    private static int Gained(IReadOnlyDictionary<uint, int> start, IReadOnlyDictionary<uint, int>? now, uint itemId)
        => now == null ? 0 : Math.Max(0, now.GetValueOrDefault(itemId) - start.GetValueOrDefault(itemId));
}
