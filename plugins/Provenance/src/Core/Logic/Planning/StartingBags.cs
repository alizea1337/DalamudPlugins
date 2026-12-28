using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Core.Logic.Planning;

/// <summary>
/// What the bags held when an expedition began: with inventory counting off this is the player's own and is never planned with, while
/// what one batch brought in counts for the later ones (an entry handed back between two timed nodes keeps what the first gave).
/// </summary>
internal sealed class StartingBags
{
    private IReadOnlyDictionary<uint, int>? counts;
    private IReadOnlyDictionary<uint, int> collectables = new Dictionary<uint, int>();

    /// <summary>How many of them are high quality.</summary>
    public IReadOnlyDictionary<uint, int> Hq { get; private set; } = new Dictionary<uint, int>();

    /// <summary>
    /// The player's own as a batch begins. Never more than the bags hold: once they took something out, what comes in after that is
    /// the run's.
    /// </summary>
    /// <param name="bags">Both qualities together.</param>
    /// <param name="hq">The high-quality part of them.</param>
    /// <param name="collectables">The collectables in the bags, which <paramref name="bags"/> leaves out.</param>
    public IReadOnlyDictionary<uint, int> In(IReadOnlyDictionary<uint, int> bags, IReadOnlyDictionary<uint, int>? hq = null,
        IReadOnlyDictionary<uint, int>? collectables = null)
    {
        collectables ??= new Dictionary<uint, int>();
        this.collectables = counts == null ? collectables
            : this.collectables.ToDictionary(c => c.Key, c => Math.Min(c.Value, collectables.GetValueOrDefault(c.Key)));
        (var all, Hq) = Of(bags, hq);
        return counts = all;
    }

    /// <summary>How many collectables of an item in the bags are the player's own.</summary>
    public int Collectable(uint item) => collectables.GetValueOrDefault(item);

    /// <summary>The player's own among these bags, without the bags counting as a batch's start.</summary>
    public (IReadOnlyDictionary<uint, int> All, IReadOnlyDictionary<uint, int> Hq) Of(IReadOnlyDictionary<uint, int> bags, IReadOnlyDictionary<uint, int>? hq = null)
    {
        hq ??= new Dictionary<uint, int>();
        var (before, beforeHq) = (counts ?? bags, counts == null ? hq : Hq);
        var high = before.Keys.Select(id => (id, Amount: Math.Min(beforeHq.GetValueOrDefault(id), hq.GetValueOrDefault(id))))
            .Where(c => c.Amount > 0).ToDictionary(c => c.id, c => c.Amount);
        return (before.Select(c => (c.Key, Amount: high.GetValueOrDefault(c.Key) + Math.Min(
                c.Value - beforeHq.GetValueOrDefault(c.Key), bags.GetValueOrDefault(c.Key) - hq.GetValueOrDefault(c.Key))))
            .Where(c => c.Amount > 0).ToDictionary(c => c.Key, c => c.Amount), high);
    }

    /// <summary>A new expedition, or the player had the character to themselves: what the bags hold next is theirs.</summary>
    public void Forget() => counts = null;
}
