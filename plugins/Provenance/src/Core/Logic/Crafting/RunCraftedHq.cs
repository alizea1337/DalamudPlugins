using System;
using System.Collections.Generic;

namespace Provenance.Core.Logic.Crafting;

/// <summary>
/// HQ items this run crafted and hasn't used yet, per item, counted from the crafter's own results (never the bag totals).
/// The equipment picker may take such a piece for the player (owner, 2026-12-20); HQ pieces the player already had stay theirs.
/// </summary>
public sealed class RunCraftedHq
{
    private readonly Dictionary<uint, int> unused = new();

    public void Crafted(uint item, int count) => unused[item] = Unused(item) + Math.Max(0, count);

    /// <summary>One went into a synthesis.</summary>
    public void Used(uint item)
    {
        if (Unused(item) > 0) unused[item]--;
    }

    public int Unused(uint item) => unused.GetValueOrDefault(item);

    public void Clear() => unused.Clear();
}
