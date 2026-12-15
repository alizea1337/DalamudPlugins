using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Modules.Levequests.Logic;

/// <summary>
/// Whether a leve can start from the bags: <see cref="Missing"/> per item still short (empty: none), the items there are
/// enough of but spread over too many stacks for one stack per slot (<see cref="Merge"/>), and what the run reserves for
/// it by item and quality (<see cref="Reserve"/>).
/// </summary>
internal sealed record StartCheck(IReadOnlyDictionary<uint, int> Missing, IReadOnlyDictionary<(uint Item, bool Hq), int> Reserve, IReadOnlyList<uint> Merge)
{
    public bool CanStart => Missing.Count == 0 && Merge.Count == 0;

    /// <summary>High-quality items handed in for normal slots (only with the player's setting on).</summary>
    public int HighQualityUsed { get; init; }
}

/// <summary>
/// The start gate of a run from stock: every set the run means to hand in is picked at once from the same stacks, one
/// stack per slot as the hand-over window takes them (<see cref="SlotPicks.ForSetWhole"/>), so three identical slots over
/// three sets need nine distinct items, protected copies and what other activities hold never count, and a shortfall
/// shows before an allowance is spent.
/// </summary>
internal static class LeveStart
{
    /// <param name="reserved">What other activities hold, by item and quality (the run's own holds left out).</param>
    /// <param name="hqForNormal">Normal slots may take high quality when normal runs short (the player's setting).</param>
    public static StartCheck Check(LeveInfo leve, int sets, IReadOnlyList<BagStack> bags, IReadOnlyDictionary<(uint Item, bool Hq), int> reserved,
        bool hqForNormal = false)
    {
        // High-quality slots first: a normal slot may take high quality, so it must not take what a high-quality one needs.
        var slots = Enumerable.Repeat(leve.Slots, Math.Max(0, sets)).SelectMany(s => s).OrderByDescending(s => s.HighQuality).ToList();
        var picks = SlotPicks.ForSetWhole(slots, bags, reserved, hqForNormal);
        if (picks != null)
        {
            var byKey = bags.ToDictionary(b => b.Key);
            var reserve = picks.GroupBy(p => (byKey[p.StackKey].ItemId, byKey[p.StackKey].HighQuality)).ToDictionary(g => g.Key, g => g.Sum(p => p.Count));
            var hqSlots = slots.Where(s => s.HighQuality).Sum(s => s.Count);
            return new StartCheck(new Dictionary<uint, int>(), reserve, []) { HighQualityUsed = Math.Max(0, reserve.Where(r => r.Key.HighQuality).Sum(r => r.Value) - hqSlots) };
        }
        // Enough copies, only spread over too many stacks: the player merges them.
        if (SlotPicks.ForSet(slots, bags, reserved, hqForNormal) != null)
            return new StartCheck(new Dictionary<uint, int>(), new Dictionary<(uint, bool), int>(), slots.Select(s => s.ItemId).Distinct().ToList());
        var missing = new Dictionary<uint, int>();
        foreach (var item in slots.GroupBy(s => s.ItemId))
        {
            int Free(bool hq) => Math.Max(0, bags.Where(b => !b.Protected && b.ItemId == item.Key && b.HighQuality == hq).Sum(b => b.Count)
                                             - reserved.GetValueOrDefault((item.Key, hq)));
            var needHq = item.Where(s => s.HighQuality).Sum(s => s.Count);
            var needAny = item.Where(s => !s.HighQuality).Sum(s => s.Count);
            var freeHq = Free(true);
            var shortBy = Math.Max(0, needHq - freeHq) + Math.Max(0, needAny - Free(false) - (hqForNormal ? Math.Max(0, freeHq - needHq) : 0));
            if (shortBy > 0) missing[item.Key] = shortBy;
        }
        // Never "can start" without picks, should the counts above disagree with them.
        if (missing.Count == 0) missing[slots[0].ItemId] = 1;
        return new StartCheck(missing, new Dictionary<(uint, bool), int>(), []);
    }
}
