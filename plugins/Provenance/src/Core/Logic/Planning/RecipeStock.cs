using System.Collections.Generic;

namespace Provenance.Core.Logic.Planning;

/// <summary>Stock for one Crafting Log batch. Only ordinary bag items and planned withdrawals can
/// reach a synthesis. After the retainer visit only items actually in the bags count.</summary>
internal sealed class RecipeStock
{
    private readonly bool countInventory;
    public IReadOnlyDictionary<uint, int> Bags { get; }
    public int OnHand(uint item) => countInventory ? Bags.GetValueOrDefault(item) : 0;
    public IReadOnlyDictionary<uint, int> Available { get; }

    public RecipeStock(IReadOnlyDictionary<uint, int> bags, bool countInventory, IReadOnlyDictionary<uint, int>? retainers)
    {
        Bags = bags;
        this.countInventory = countInventory;
        var counts = countInventory ? new Dictionary<uint, int>(bags) : new();
        if (retainers != null)
            foreach (var (id, amount) in retainers) counts[id] = counts.GetValueOrDefault(id) + amount;
        Available = counts;
    }

    public IReadOnlyDictionary<uint, int> AfterVisit(IReadOnlyDictionary<uint, int> bags)
    {
        if (countInventory) return bags;
        // Even when existing inventory is excluded, count what this batch brought back.
        var acquired = new Dictionary<uint, int>();
        foreach (var (id, amount) in bags)
            if (amount > Bags.GetValueOrDefault(id)) acquired[id] = amount - Bags.GetValueOrDefault(id);
        return acquired;
    }
}
