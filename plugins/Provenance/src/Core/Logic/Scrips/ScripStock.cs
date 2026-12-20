using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Core.Logic.Scrips;

/// <summary>Remember the ratings in the bags before working on each kind, even if the player initially
/// counts inventory. Disabling it on resume can then protect the originals without hiding new catches.</summary>
internal sealed class ScripStock
{
    private sealed record Baseline(IReadOnlyList<int> Ratings, bool Counted);
    private readonly Dictionary<uint, Baseline> starting = new();

    public void Clear() => starting.Clear();
    public bool Started(uint item) => starting.ContainsKey(item);
    public IReadOnlyList<int> Starting(uint item) => starting.GetValueOrDefault(item)?.Ratings ?? Array.Empty<int>();

    public void Begin(IReadOnlyList<ScripTask> tasks, bool countInventory, Func<uint, IReadOnlyList<int>> inBags)
    {
        foreach (var task in tasks)
        {
            var id = task.Option.ItemId;
            if (!starting.TryGetValue(id, out var before))
                starting.Add(id, new Baseline(Array.AsReadOnly(inBags(id).ToArray()), countInventory));
            else if (!countInventory && before.Counted)
                starting[id] = before with { Counted = false };
        }
    }

    // The visit owns its dictionary. Both the entries and the copied rating lists are immutable.
    public ScripStock Snapshot()
    {
        var copy = new ScripStock();
        foreach (var (id, before) in starting) copy.starting.Add(id, before);
        return copy;
    }

    public IReadOnlyList<int> Available(uint item, bool countInventory, Func<uint, IReadOnlyList<int>> inBags)
        => !countInventory && !Started(item) ? Array.Empty<int>() : Available(item, countInventory, inBags(item));

    public IReadOnlyList<int> Available(uint item, bool countInventory, IReadOnlyList<int> have)
    {
        if (!starting.TryGetValue(item, out var before)) return countInventory ? have : Array.Empty<int>();
        if (countInventory && before.Counted || before.Ratings.Count == 0) return have;
        if (have.Count <= before.Ratings.Count) return Array.Empty<int>();

        // Slots can move and equal ratings are interchangeable. Match each original once. Only a
        // missing original requires holding back a replacement, conservatively the best remaining one.
        var spare = have.ToList();
        var missing = 0;
        foreach (var rating in before.Ratings)
            if (!spare.Remove(rating)) missing++;
        return missing == 0 ? spare : spare.OrderDescending().Skip(missing).ToArray();
    }
}
