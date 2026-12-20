using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Core.Logic.Scrips;

/// <summary>Copies to leave in the bags per kind. Keep the first gathering snapshot across errands and replans,
/// until appraisal or the end of the run. No entry means the round has not started work on that kind.</summary>
internal sealed class ScripStock
{
    private readonly Dictionary<uint, int> keep = new();
    public IReadOnlyDictionary<uint, int> Keep => keep;

    public void Clear() => keep.Clear();

    public void Begin(IReadOnlyList<ScripTask> tasks, bool countInventory, Func<uint, int> count)
    {
        foreach (var task in tasks)
        {
            var id = task.Option.ItemId;
            if (!keep.ContainsKey(id)) keep[id] = countInventory ? 0 : count(id);
        }
    }

    public IReadOnlyList<int> Available(uint item, bool countInventory, Func<uint, IReadOnlyList<int>> inBags)
    {
        if (!keep.TryGetValue(item, out var before)) return countInventory ? inBags(item) : Array.Empty<int>();
        return Surplus(inBags(item), before);
    }

    // Bag slots can move. Both the plan and the trade leave the highest-rated copies for the player.
    public static IReadOnlyList<int> Surplus(IReadOnlyList<int> have, int before)
        => before == 0 ? have : have.OrderDescending().Skip(before).ToList();
}
