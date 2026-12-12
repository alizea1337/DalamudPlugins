using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Core.Logic.Scrips;

/// <summary>Orders ways to earn scrips by how fast they pay. Pure, so it is tested without the game.</summary>
public static class ScripRanking
{
    /// <summary>
    /// Scrips per minute of making or gathering, highest first. Ties keep the order the items came in. An item with no
    /// usable time (none, zero or negative) goes after all the ranked ones, in the order it came in.
    /// </summary>
    /// <param name="seconds">Seconds to make or gather what the scrips need, or null when there is no estimate.</param>
    /// <param name="scrips">What that work pays.</param>
    public static IEnumerable<T> ByScripsPerMinute<T>(IEnumerable<T> items, Func<T, double?> seconds, Func<T, int> scrips)
    {
        var list = items.Select((item, index) => (item, index, secs: seconds(item))).ToList();
        var ranked = list.Where(x => x.secs is > 0)
            .OrderByDescending(x => scrips(x.item) * 60.0 / x.secs!.Value)
            .ThenBy(x => x.index);
        return ranked.Concat(list.Where(x => x.secs is not > 0)).Select(x => x.item).ToList();
    }
}
