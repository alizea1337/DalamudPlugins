using System.Collections.Generic;

namespace Provenance.Core.Logic.Gathering;

/// <summary>The reducible collectables in the bags, sorted: spare ones, and what keeps reduction from running.</summary>
/// <param name="Spare">Base item id of each spare copy.</param>
/// <param name="AnyNeeded">A collectable the run needs is in the bags.</param>
/// <param name="Held">Items reserved for an activity that are in the bags, each once.</param>
internal readonly record struct ReducibleSort(List<uint> Spare, bool AnyNeeded, IReadOnlyList<uint> Held)
{
    /// <summary>Reduction would take a needed or reserved collectable too.</summary>
    public bool Blocked => AnyNeeded || Held.Count > 0;

    /// <summary>One of <paramref name="items"/> is in the bags, spare or reserved (collectables waiting to be reduced for the run).</summary>
    public bool Holds(IReadOnlySet<uint>? items)
    {
        if (items is not { Count: > 0 }) return false;
        foreach (var id in Spare) if (items.Contains(id)) return true;
        foreach (var id in Held) if (items.Contains(id)) return true;
        return false;
    }
}

/// <summary>
/// The reducible collectables in the bags, as aetherial reduction sees them. The game's reduction reduces every one it
/// lists, so a needed or reserved one in the bags blocks it.
/// </summary>
internal static class ReducibleCollectables
{
    /// <param name="inBags">Base item id of each reducible collectable in the bags (one per copy).</param>
    /// <param name="needed">Collectables the run needs (scrip collectables, ordered ones).</param>
    /// <param name="held">Collectables reserved for an activity (a relic's components).</param>
    public static ReducibleSort Sort(IEnumerable<uint> inBags, IReadOnlySet<uint> needed, IReadOnlySet<uint> held)
    {
        var spare = new List<uint>();
        var reserved = new List<uint>();
        var anyNeeded = false;
        foreach (var id in inBags)
        {
            if (needed.Contains(id)) anyNeeded = true;
            else if (held.Contains(id)) { if (!reserved.Contains(id)) reserved.Add(id); }
            else spare.Add(id);
        }
        return new ReducibleSort(spare, anyNeeded, reserved);
    }
}
