using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Modules.Levequests.Logic;

/// <summary>An item a leve is still short of, in the quality its slots take: high quality only for a slot that asks for it.</summary>
internal readonly record struct ShortItem(uint ItemId, bool Hq, int Count);

/// <summary>What a production pass leads to: another pass, done, or a stop (no progress, or too many passes).</summary>
public enum LeveProduce { Again, Done, NoProgress, TooManyPasses, CameOutHq }

/// <summary>
/// How much a delivery leve still needs: per item, the counts of its slots summed over one set, times the sets left, less
/// the free stock (counted once); and how many crafts make a shortfall at the recipe's yield (surplus is kept).
/// </summary>
internal static class DeliveryPlan
{
    /// <summary>Production passes at most: each one replans from the bags (a high-quality result a normal slot can't take, a short catch).</summary>
    public const int Passes = 3;

    /// <summary>Per item still to make or catch (items already covered are left out).</summary>
    public static Dictionary<uint, int> Shortfall(LeveInfo leve, int setsLeft, IReadOnlyDictionary<uint, int> free)
    {
        var need = new Dictionary<uint, int>();
        foreach (var group in leve.Slots.GroupBy(s => s.ItemId))
        {
            var wanted = group.Sum(s => s.Count) * Math.Max(0, setsLeft);
            var missing = wanted - free.GetValueOrDefault(group.Key);
            if (missing > 0) need[group.Key] = missing;
        }
        return need;
    }

    /// <summary>
    /// What <paramref name="sets"/> sets are still short of, by item and quality, from the same reading the start gate uses:
    /// protected stacks and what other activities hold never count; a high-quality slot takes high quality only; a normal
    /// slot takes normal quality, and high quality left over from the high-quality slots only with the player's setting on.
    /// </summary>
    public static List<ShortItem> Missing(LeveInfo leve, int sets, IReadOnlyList<BagStack> bags,
        IReadOnlyDictionary<(uint Item, bool Hq), int> reserved, bool hqForNormal = false)
        => Missing(Enumerable.Repeat(leve.Slots, Math.Max(0, sets)).SelectMany(s => s).ToList(), bags, reserved, hqForNormal);

    /// <summary>The same for a list of slots (every set's slots in one list).</summary>
    public static List<ShortItem> Missing(IReadOnlyList<LeveSlot> slots, IReadOnlyList<BagStack> bags,
        IReadOnlyDictionary<(uint Item, bool Hq), int> reserved, bool hqForNormal = false)
    {
        var missing = new List<ShortItem>();
        foreach (var item in slots.GroupBy(s => s.ItemId))
        {
            int Free(bool hq) => Math.Max(0, bags.Where(b => !b.Protected && b.ItemId == item.Key && b.HighQuality == hq).Sum(b => b.Count)
                                             - reserved.GetValueOrDefault((item.Key, hq)));
            var needHq = item.Where(s => s.HighQuality).Sum(s => s.Count);
            var needAny = item.Where(s => !s.HighQuality).Sum(s => s.Count);
            var freeHq = Free(true);
            var shortHq = Math.Max(0, needHq - freeHq);
            var shortAny = Math.Max(0, needAny - Free(false) - (hqForNormal ? Math.Max(0, freeHq - needHq) : 0));
            if (shortHq > 0) missing.Add(new ShortItem(item.Key, true, shortHq));
            if (shortAny > 0) missing.Add(new ShortItem(item.Key, false, shortAny));
        }
        return missing;
    }

    /// <summary>Crafts that make <paramref name="count"/> items at <paramref name="yield"/> each, rounded up.</summary>
    public static int Crafts(int count, int yield) => count <= 0 ? 0 : (count + Math.Max(1, yield) - 1) / Math.Max(1, yield);

    /// <summary>Items made beyond <paramref name="count"/> at that yield: kept in the bags.</summary>
    public static int Surplus(int count, int yield) => Crafts(count, yield) * Math.Max(1, yield) - Math.Max(0, count);

    /// <summary>
    /// After production pass <paramref name="pass"/> (1 for the first): done when nothing is missing, a stop when the pass
    /// made nothing or the passes are used up, otherwise another pass from the bags.
    /// </summary>
    public static LeveProduce AfterPass(int pass, int missingBefore, int missingAfter, int hqGainedForNormal = 0, bool hqForNormal = false)
    {
        if (missingAfter <= 0) return LeveProduce.Done;
        // High quality came out where a normal slot takes normal quality only: another pass would do the same.
        if (hqGainedForNormal > 0 && !hqForNormal) return LeveProduce.CameOutHq;
        if (missingAfter >= missingBefore) return LeveProduce.NoProgress;
        return pass >= Passes ? LeveProduce.TooManyPasses : LeveProduce.Again;
    }
}
