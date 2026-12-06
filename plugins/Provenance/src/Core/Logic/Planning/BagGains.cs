using System;
using System.Collections.Generic;

namespace Provenance.Core.Logic.Planning;

/// <summary>
/// What a run gained in the main bags (and crystals) since it began, by item: the made, gathered and bought items land
/// there. Counted from the bags alone, whatever the stock settings say, so ticking or unticking a stock source mid-run
/// neither counts the retainers' items as made nor forgets what was made (<see cref="PlannerOptions.TargetGained"/>).
/// </summary>
/// <param name="StartAll">Bag counts when the run began (normal and high quality together).</param>
/// <param name="StartHq">The high-quality ones among them.</param>
/// <param name="NowAll">Bag counts now; null when the bags couldn't be read (nothing counts as gained then).</param>
/// <param name="NowHq">The high-quality ones among them.</param>
public sealed record BagGains(IReadOnlyDictionary<uint, int> StartAll, IReadOnlyDictionary<uint, int> StartHq,
    IReadOnlyDictionary<uint, int>? NowAll, IReadOnlyDictionary<uint, int>? NowHq)
{
    /// <summary>How many of an item the bags gained, all of them or (<paramref name="hqOnly"/>) the high-quality ones; never below 0.</summary>
    public int Of(uint itemId, bool hqOnly)
    {
        var (start, now) = hqOnly ? (StartHq, NowHq) : (StartAll, NowAll);
        return now == null ? 0 : Math.Max(0, now.GetValueOrDefault(itemId) - start.GetValueOrDefault(itemId));
    }
}
