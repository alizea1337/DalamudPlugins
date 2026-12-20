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

    // Main bags have 35 slots each. A loaded flag alone can precede their storage during a transfer.
    public static bool CompleteBag(bool storage, int size, Func<int, bool> readable)
    {
        if (!storage || size != 35) return false;
        for (var slot = 0; slot < size; ++slot)
            if (!readable(slot)) return false;
        return true;
    }

    // Copies earlier rounds of this run made and left behind. Anything else in the bags at a round's start is protected.
    private readonly Dictionary<uint, IReadOnlyList<int>> leftovers = new();

    // Items left in the bags because the appraiser could take a saved copy: no later round of this run makes them.
    private readonly HashSet<uint> keptOut = new();

    public void Clear()
    {
        starting.Clear();
        leftovers.Clear();
        keptOut.Clear();
    }

    public void KeepOut(uint item) => keptOut.Add(item);
    public bool KeptOut(uint item) => keptOut.Contains(item);

    /// <summary>A round's visit is over. The next round starts afresh but never protects the copies this round left
    /// behind (refused at a cap, beyond the wallet goal, not selected); copies added after now stay protected.</summary>
    public void EndRound(Func<uint, IReadOnlyList<int>> inBags)
    {
        foreach (var (id, before) in starting) leftovers[id] = Without(inBags(id), before.Ratings);
        starting.Clear();
    }

    private static List<int> Without(IReadOnlyList<int> have, IReadOnlyList<int> taken)
    {
        var left = have.ToList();
        foreach (var rating in taken) left.Remove(rating);
        return left;
    }

    public bool Started(uint item) => starting.ContainsKey(item);

    public void Begin(IReadOnlyList<ScripTask> tasks, bool countInventory, Func<uint, IReadOnlyList<int>> inBags)
    {
        foreach (var task in tasks)
        {
            var id = task.Option.ItemId;
            if (!starting.TryGetValue(id, out var before))
                starting.Add(id, new Baseline(Array.AsReadOnly(Originals(id, inBags(id)).ToArray()), countInventory));
            else if (!countInventory && before.Counted)
                starting[id] = before with { Counted = false };
        }
    }

    private IReadOnlyList<int> Originals(uint id, IReadOnlyList<int> have)
        => leftovers.TryGetValue(id, out var made) ? Without(have, made) : have;

    // The visit owns its dictionary. Both the entries and the copied rating lists are immutable.
    public ScripStock Snapshot(bool countInventory)
    {
        var copy = new ScripStock();
        foreach (var (id, before) in starting)
            copy.starting.Add(id, countInventory ? before : before with { Counted = false });
        return copy;
    }

    public IReadOnlyList<int> Available(uint item, bool countInventory, Func<uint, IReadOnlyList<int>> inBags)
        => !countInventory && !Started(item) ? Array.Empty<int>() : Available(item, countInventory, inBags(item));

    public IReadOnlyList<int> Available(uint item, bool countInventory, IReadOnlyList<int> have)
    {
        if (!starting.TryGetValue(item, out var before)) return countInventory ? have : Array.Empty<int>();
        if ((countInventory && before.Counted) || before.Ratings.Count == 0) return have;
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
