using System.Collections.Generic;

namespace Provenance.Core.Logic.Gathering;

/// <summary>
/// The reducible collectables in the bags, as aetherial reduction sees them. The game's reduction reduces every one it
/// lists, so a needed or reserved one in the bags blocks it.
/// </summary>
internal static class ReducibleCollectables
{
    /// <param name="inBags">Base item id of each reducible collectable in the bags (one per copy).</param>
    /// <param name="needed">Collectables the run needs (scrip collectables, ordered ones).</param>
    /// <param name="held">Items reserved for an activity (a levequest, a relic).</param>
    /// <returns>The spare ones, and whether a needed or reserved one is in the bags.</returns>
    public static (List<uint> Spare, bool AnyNeeded) Sort(IEnumerable<uint> inBags, IReadOnlySet<uint> needed, IReadOnlySet<uint> held)
    {
        var spare = new List<uint>();
        var anyNeeded = false;
        foreach (var id in inBags)
        {
            if (needed.Contains(id) || held.Contains(id)) { anyNeeded = true; continue; }
            spare.Add(id);
        }
        return (spare, anyNeeded);
    }
}
