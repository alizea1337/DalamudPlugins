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
/// <param name="SeenNewRetainers">The most those retainers were seen holding since (<see cref="SeenTotals"/>), so stock taken out of
/// them isn't a gain either. Null: only what they hold now is known.</param>
public sealed record StockGains(IReadOnlyDictionary<uint, int> StartAll, IReadOnlyDictionary<uint, int> StartHq,
    IReadOnlyDictionary<uint, int>? NowAll, IReadOnlyDictionary<uint, int>? NowHq,
    IReadOnlyDictionary<uint, int>? StartRetainers = null, IReadOnlyDictionary<uint, int>? NowRetainers = null,
    IReadOnlyDictionary<uint, int>? Exchanged = null, IReadOnlyDictionary<uint, int>? NewRetainers = null,
    IReadOnlyDictionary<uint, int>? SeenNewRetainers = null)
{
    /// <summary>Notes what a retainer holds as seen now, keeping the most of each item it was ever seen holding.</summary>
    public static void Observe(IDictionary<ulong, Dictionary<uint, int>> most, ulong retainer, IReadOnlyDictionary<uint, int> items)
    {
        if (!most.TryGetValue(retainer, out var kept)) most[retainer] = kept = new Dictionary<uint, int>();
        foreach (var (id, n) in items)
            if (n > kept.GetValueOrDefault(id)) kept[id] = n;
    }

    /// <summary>
    /// The most each retainer missing from <paramref name="known"/> was seen holding (<see cref="Observe"/>, or now in
    /// <paramref name="byRetainer"/> when more), summed by item. Changes nothing.
    /// </summary>
    public static Dictionary<uint, int> SeenTotals(IReadOnlyDictionary<ulong, Dictionary<uint, int>>? most,
        IReadOnlyDictionary<ulong, IReadOnlyDictionary<uint, int>> byRetainer, IReadOnlyCollection<ulong> known)
    {
        var merged = new Dictionary<ulong, Dictionary<uint, int>>();
        if (most != null)
            foreach (var (retainer, items) in most)
                if (!known.Contains(retainer)) Observe(merged, retainer, items);
        foreach (var (retainer, items) in byRetainer)
            if (!known.Contains(retainer)) Observe(merged, retainer, items);
        var totals = new Dictionary<uint, int>();
        foreach (var items in merged.Values)
        foreach (var (id, n) in items) totals[id] = totals.GetValueOrDefault(id) + n;
        return totals;
    }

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

    /// <summary>The counts with gear in the Armoury Chest and worn added, so moving a piece between them and the bags is no gain.</summary>
    public static Dictionary<uint, int> WithGear(IReadOnlyDictionary<uint, int> counts, IReadOnlyDictionary<(uint Item, bool Hq), int> gear, bool hq)
    {
        var all = new Dictionary<uint, int>(counts);
        foreach (var ((item, high), n) in gear)
            if (high == hq) all[item] = all.GetValueOrDefault(item) + n;
        return all;
    }

    /// <summary>
    /// The counts a resumed run starts from: as saved for the items on the order then, as they are now for any other. One added to the
    /// order later has nothing made yet, whatever is held of it.
    /// </summary>
    public static Dictionary<TKey, int> OthersFromNow<TKey>(IReadOnlyDictionary<TKey, int> saved, IReadOnlyDictionary<TKey, int> now, Func<TKey, bool> onOrder)
        where TKey : notnull
        => saved.Concat(now.Where(n => !onOrder(n.Key))).ToDictionary(n => n.Key, n => n.Value);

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
        var newNow = NewRetainers == null ? Math.Max(0, retainerChange) : Math.Max(0, NewRetainers.GetValueOrDefault(itemId));
        var knownChange = NewRetainers == null ? retainerChange : retainerChange - newNow;
        // What a new retainer was once seen holding stays old stock after it is taken out.
        var firstSeen = NewRetainers == null ? newNow : Math.Max(newNow, SeenNewRetainers?.GetValueOrDefault(itemId) ?? 0);
        var takenFromNew = firstSeen - newNow;
        // HQ excludes retainers, so a withdrawal can look like new HQ stock in the bags.
        if (hqOnly) return Math.Max(0, Gained(StartHq, NowHq, itemId) - Math.Max(0, -knownChange) - takenFromNew);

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
