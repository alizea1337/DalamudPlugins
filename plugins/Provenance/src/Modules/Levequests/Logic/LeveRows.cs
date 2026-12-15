using System.Collections.Generic;

namespace Provenance.Modules.Levequests.Logic;

/// <summary>
/// A Leve row with its CraftLeve row as a delivery leve: crafting classes (ClassJobCategory 9–16, Carpenter to Culinarian)
/// and Fisher (19). Miner and Botanist field leves, battle and Grand Company leves have no CraftLeve row or another
/// category and are left out. The sheets have no high-quality flag for a slot, so every slot takes any quality.
/// </summary>
internal static class LeveRows
{
    /// <summary>The class a leve category stands for (category 9 = Carpenter = class 8 … 16 = Culinarian = 15, 19 = Fisher = 18), or 0.</summary>
    public static uint JobOf(uint category) => category is >= 9 and <= 16 or 19 ? category - 1 : 0;

    /// <summary>The leve, or null when it isn't a delivery leve or asks for no item.</summary>
    public static LeveInfo? Info(uint id, uint category, int level, IReadOnlyList<(uint Item, int Count)> items, int repeats, int cost, uint exp, uint gil)
    {
        var job = JobOf(category);
        if (job == 0) return null;
        var slots = new List<LeveSlot>();
        foreach (var (item, count) in items)
            if (item != 0 && count > 0) slots.Add(new LeveSlot(item, count, false));
        return slots.Count == 0 ? null : new LeveInfo(id, job, level, slots, repeats + 1, cost, exp, gil);
    }
}
