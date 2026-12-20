using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Core.Logic.Planning;

/// <summary>
/// What a run gained since it began, by item, counted everywhere it can be (bags, saddlebag, retainers), whatever the
/// stock settings say: ticking or unticking a stock source mid-run neither counts what's owned as made nor forgets what
/// was made, and taking items from a retainer only moves them (<see cref="PlannerOptions.TargetGained"/>).
/// </summary>
/// <param name="StartAll">Counts when the run began (normal and high quality together).</param>
/// <param name="StartHq">The high-quality ones among them (bags and saddlebag: retainers aren't told apart).</param>
/// <param name="NowAll">Counts now; null when they couldn't be read (nothing counts as gained then).</param>
/// <param name="NowHq">The high-quality ones among them.</param>
/// <param name="StartRetainers">The retainers' part of <paramref name="StartAll"/> (as last seen); null: not known.</param>
/// <param name="NowRetainers">The retainers' part of <paramref name="NowAll"/>; null: not known.</param>
/// <param name="Exchanged">Confirmed purchases of order targets, even if later deposited with a retainer.</param>
/// <param name="NewRetainers">The part of <paramref name="NowRetainers"/> held by retainers first seen after the run
/// began. Null: not known (an older checkpoint), so every rise in the retainers counts as newly seen.</param>
public sealed record StockGains(IReadOnlyDictionary<uint, int> StartAll, IReadOnlyDictionary<uint, int> StartHq,
    IReadOnlyDictionary<uint, int>? NowAll, IReadOnlyDictionary<uint, int>? NowHq,
    IReadOnlyDictionary<uint, int>? StartRetainers = null, IReadOnlyDictionary<uint, int>? NowRetainers = null,
    IReadOnlyDictionary<uint, int>? Exchanged = null, IReadOnlyDictionary<uint, int>? NewRetainers = null)
{
    /// <summary>What the retainers missing from <paramref name="known"/> hold, by item.</summary>
    public static Dictionary<uint, int> FirstSeen(IReadOnlyDictionary<ulong, IReadOnlyDictionary<uint, int>> byRetainer,
        IReadOnlyCollection<ulong> known)
    {
        var fresh = new Dictionary<uint, int>();
        foreach (var (retainer, items) in byRetainer)
        {
            if (known.Contains(retainer)) continue;
            foreach (var (id, n) in items) fresh[id] = fresh.GetValueOrDefault(id) + n;
        }
        return fresh;
    }

    internal static void CreditExchange(Dictionary<uint, int> received, uint item, long units)
    {
        if (units is > 0 and <= int.MaxValue)
            received[item] = (int)Math.Min(int.MaxValue, received.GetValueOrDefault(item) + units);
    }

    /// <summary>
    /// How many of an item were gained, all of them or (<paramref name="hqOnly"/>) the high-quality ones; never below 0.
    /// The retainers are the only place quality isn't known: high-quality ones in the bags count less as many as left the
    /// retainers, so high-quality ones taken from a retainer are no gain, whatever normal ones were used meanwhile.
    /// </summary>
    public int Of(uint itemId, bool hqOnly)
    {
        var retainerChange = StartRetainers == null || NowRetainers == null ? 0
            : NowRetainers.GetValueOrDefault(itemId) - StartRetainers.GetValueOrDefault(itemId);
        // Retainers known at the start: a deposit only moves what the run made. Unknown ones: every rise is new.
        var firstSeen = NewRetainers == null ? Math.Max(0, retainerChange) : Math.Max(0, NewRetainers.GetValueOrDefault(itemId));
        var knownChange = NewRetainers == null ? retainerChange : retainerChange - firstSeen;
        // HQ excludes retainers, so a withdrawal can look like new HQ stock in the bags.
        if (hqOnly) return Math.Max(0, Gained(StartHq, NowHq, itemId) - Math.Max(0, -knownChange));

        // A newly seen stack cannot prove a gain. A receipt can, even after a deposit.
        // Count that purchase only once and never beyond what is still held over the starting stock.
        var net = Gained(StartAll, NowAll, itemId);
        if (firstSeen <= 0) return net;
        var inBags = Math.Max(0, net - firstSeen);
        var confirmed = Exchanged?.GetValueOrDefault(itemId) ?? 0;
        return Math.Min(net, Math.Max(inBags, confirmed));
    }

    private static int Gained(IReadOnlyDictionary<uint, int> start, IReadOnlyDictionary<uint, int>? now, uint itemId)
        => now == null ? 0 : Math.Max(0, now.GetValueOrDefault(itemId) - start.GetValueOrDefault(itemId));
}
