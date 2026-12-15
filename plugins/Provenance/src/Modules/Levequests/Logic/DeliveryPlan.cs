using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Modules.Levequests.Logic;

/// <summary>
/// How much a delivery leve still needs: per item, the counts of its slots summed over one set, times the sets left, less
/// the free stock (counted once); and how many crafts make a shortfall at the recipe's yield (surplus is kept).
/// </summary>
internal static class DeliveryPlan
{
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

    /// <summary>Crafts that make <paramref name="count"/> items at <paramref name="yield"/> each, rounded up.</summary>
    public static int Crafts(int count, int yield) => count <= 0 ? 0 : (count + Math.Max(1, yield) - 1) / Math.Max(1, yield);
}
