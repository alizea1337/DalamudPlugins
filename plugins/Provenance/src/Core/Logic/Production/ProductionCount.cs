using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Core.Logic.Production;

/// <summary>One shortfall in exact quality. A positive collectability asks for rated copies instead.</summary>
public sealed record ProductionItem(uint ItemId, bool Hq, int Count, int Collectability = 0)
{
    public int? CraftQuality => Collectability > 0 ? Collectability * 10 : null;
    // When the caller reviews the whole batch, even a low copy finishes one attempt.
    public int CountRated(IEnumerable<int> ratings, bool reviewAfterPass = false)
        => reviewAfterPass ? ratings.Count() : ratings.Count(rating => rating >= Collectability);
}

/// <summary>How the production of a shortfall list counts the bags.</summary>
public static class ProductionCount
{
    /// <summary>
    /// Copies of an item that count towards the work: for the list's own items only the quality they ask for (high
    /// quality where only high quality is asked; normal, or both with <paramref name="hqForNormal"/> or where both are
    /// asked); any quality for everything else (materials).
    /// </summary>
    public static int Counted(IReadOnlyList<ProductionItem> order, uint id, bool hqForNormal, int normal, int hq)
    {
        var wanted = order.Where(o => o.ItemId == id).ToList();
        if (wanted.Count == 0) return normal + hq;
        if (wanted.All(o => o.Hq)) return hq;
        return hqForNormal ? normal + hq : normal + (wanted.Any(o => o.Hq) ? hq : 0);
    }

    /// <summary>
    /// What a pass gained of a list item since it began, from the changes in its two bag counts: high quality only, or for
    /// a normal item the normal copies (and the high-quality ones too with <paramref name="hqForNormal"/>). Never below 0.
    /// </summary>
    public static int Gained(bool hqOnly, bool hqForNormal, int normalGained, int hqGained)
        => Math.Max(0, hqOnly ? hqGained : hqForNormal ? hqGained + normalGained : normalGained);

    /// <summary>What a recipe may take of an ingredient: what's in the bags less the copies kept back (never below 0).</summary>
    public static int Spare(int have, int kept) => Math.Max(0, have - kept);
}

/// <summary>Each kind of work runs at most <see cref="Max"/> times a pass: one more ends the pass.</summary>
public sealed class PassRounds<TKind> where TKind : notnull
{
    public const int Max = 2;
    private readonly Dictionary<TKind, int> rounds = new();

    /// <summary>Counts a round of <paramref name="kind"/>; false once it had <see cref="Max"/> already this pass.</summary>
    public bool Next(TKind kind)
    {
        var n = rounds.GetValueOrDefault(kind) + 1;
        rounds[kind] = n;
        return n <= Max;
    }

    public void Clear() => rounds.Clear();
}
