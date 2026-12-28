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

    /// <summary>
    /// The player's own as a batch begins. Never more than the bags hold: once they took something out, what comes in after that is
    /// the run's.
    /// </summary>
    public IReadOnlyDictionary<uint, int> In(IReadOnlyDictionary<uint, int> bags)
        => counts = counts == null ? new Dictionary<uint, int>(bags)
            : counts.Select(c => (c.Key, Amount: Math.Min(c.Value, bags.GetValueOrDefault(c.Key)))).Where(c => c.Amount > 0)
                .ToDictionary(c => c.Key, c => c.Amount);

    /// <summary>A new expedition, or the player had the character to themselves: what the bags hold next is theirs.</summary>
    public void Forget() => counts = null;
}
