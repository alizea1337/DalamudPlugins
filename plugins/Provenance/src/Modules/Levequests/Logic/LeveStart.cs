using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Modules.Levequests.Logic;

/// <summary>
/// Whether a leve can start from the bags: <see cref="Missing"/> per item still short (empty: none), and what the run
/// reserves for it by item and quality (<see cref="Reserve"/>).
/// </summary>
internal sealed record StartCheck(IReadOnlyDictionary<uint, int> Missing, IReadOnlyDictionary<(uint Item, bool Hq), int> Reserve)
{
    public bool CanStart => Missing.Count == 0;
}

/// <summary>
/// The start gate of a run from stock: every set the run means to hand in is picked at once from the same stacks
/// (<see cref="SlotPicks.ForSet"/>), so three identical slots over three sets need nine distinct items, protected copies
/// and what other activities hold never count, and a shortfall shows before an allowance is spent.
/// </summary>
internal static class LeveStart
{
    /// <param name="reserved">What other activities hold, by item and quality (the run's own holds left out).</param>
    public static StartCheck Check(LeveInfo leve, int sets, IReadOnlyList<BagStack> bags, IReadOnlyDictionary<(uint Item, bool Hq), int> reserved)
    {
        // High-quality slots first: a normal slot may take high quality, so it must not take what a high-quality one needs.
        var slots = Enumerable.Repeat(leve.Slots, Math.Max(0, sets)).SelectMany(s => s).OrderByDescending(s => s.HighQuality).ToList();
        var picks = SlotPicks.ForSet(slots, bags, reserved);
        if (picks != null)
        {
            var byKey = bags.ToDictionary(b => b.Key);
            var reserve = picks.GroupBy(p => (byKey[p.StackKey].ItemId, byKey[p.StackKey].HighQuality)).ToDictionary(g => g.Key, g => g.Sum(p => p.Count));
            return new StartCheck(new Dictionary<uint, int>(), reserve);
        }
        var missing = new Dictionary<uint, int>();
        foreach (var item in slots.GroupBy(s => s.ItemId))
        {
            int Free(bool hq) => Math.Max(0, bags.Where(b => !b.Protected && b.ItemId == item.Key && b.HighQuality == hq).Sum(b => b.Count)
                                             - reserved.GetValueOrDefault((item.Key, hq)));
            var needHq = item.Where(s => s.HighQuality).Sum(s => s.Count);
            var needAny = item.Where(s => !s.HighQuality).Sum(s => s.Count);
            var freeHq = Free(true);
            var shortBy = Math.Max(0, needHq - freeHq) + Math.Max(0, needAny - Free(false) - Math.Max(0, freeHq - needHq));
            if (shortBy > 0) missing[item.Key] = shortBy;
        }
        // Never "can start" without picks, should the counts above disagree with them.
        if (missing.Count == 0) missing[slots[0].ItemId] = 1;
        return new StartCheck(missing, new Dictionary<(uint, bool), int>());
    }
}
