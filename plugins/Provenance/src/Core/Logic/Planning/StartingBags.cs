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

    /// <summary>How many of them are high quality.</summary>
    public IReadOnlyDictionary<uint, int> Hq { get; private set; } = new Dictionary<uint, int>();

    /// <summary>
    /// The player's own as a batch begins. Never more than the bags hold: once they took something out, what comes in after that is
    /// the run's.
    /// </summary>
    /// <param name="bags">Both qualities together.</param>
    /// <param name="hq">The high-quality part of them.</param>
    public IReadOnlyDictionary<uint, int> In(IReadOnlyDictionary<uint, int> bags, IReadOnlyDictionary<uint, int>? hq = null)
    {
        hq ??= new Dictionary<uint, int>();
        var (before, beforeHq) = (counts ?? bags, counts == null ? hq : Hq);
        Hq = before.Keys.Select(id => (id, Amount: Math.Min(beforeHq.GetValueOrDefault(id), hq.GetValueOrDefault(id))))
            .Where(c => c.Amount > 0).ToDictionary(c => c.id, c => c.Amount);
        return counts = before.Select(c => (c.Key, Amount: Hq.GetValueOrDefault(c.Key) + Math.Min(
                c.Value - beforeHq.GetValueOrDefault(c.Key), bags.GetValueOrDefault(c.Key) - hq.GetValueOrDefault(c.Key))))
            .Where(c => c.Amount > 0).ToDictionary(c => c.Key, c => c.Amount);
    }

    /// <summary>A new expedition, or the player had the character to themselves: what the bags hold next is theirs.</summary>
    public void Forget() => counts = null;
}
