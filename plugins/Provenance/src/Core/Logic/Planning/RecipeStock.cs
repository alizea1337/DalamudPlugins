using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Catalog;

namespace Provenance.Core.Logic.Planning;

/// <summary>Stock for one Crafting Log batch. Only ordinary bag items and planned withdrawals can
/// reach a synthesis. After the retainer visit only items actually in the bags count.</summary>
internal sealed class RecipeStock
{
    private readonly bool countInventory;
    public IReadOnlyDictionary<uint, int> Bags { get; }
    public HashSet<uint> Completed { get; } = [];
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

    /// <summary>Late ingredient shortages only. A skip before a craft, or a job already made once, cannot qualify.</summary>
    public static IReadOnlyCollection<uint> ShortAfterCraft(IEnumerable<(RecipeInfo Recipe, int Done, bool Skipped)> history,
        IReadOnlyDictionary<uint, int> bags)
    {
        var spent = new HashSet<uint>();
        var made = new HashSet<uint>();
        var shortOf = new HashSet<uint>();
        foreach (var (recipe, done, skipped) in history)
        {
            if (done > 0)
            {
                made.Add(recipe.RecipeId);
                foreach (var ing in recipe.Ingredients) spent.Add(ing.ItemId);
            }
            else if (skipped && recipe.Ingredients.Any(i => spent.Contains(i.ItemId) && bags.GetValueOrDefault(i.ItemId) < i.Amount))
                shortOf.Add(recipe.RecipeId);
        }
        shortOf.ExceptWith(made);
        return shortOf;
    }
}
