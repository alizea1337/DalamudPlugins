using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Catalog;

namespace Provenance.Core.Logic.Planning;

/// <summary>Stock for one Crafting Log batch. Only ordinary bag items and planned withdrawals can
/// reach a synthesis. After the retainer visit only items actually in the bags count.</summary>
internal sealed class RecipeStock
{
    private readonly Dictionary<uint, int>? excluded;
    private readonly HashSet<uint> completed = [];
    private IReadOnlyDictionary<uint, int>? withdrawals;
    private IReadOnlyDictionary<uint, int> Bags { get; set; }
    public IReadOnlySet<uint> Completed => completed;
    public int OnHand(uint item) => OnHand(item, Bags);
    private int OnHand(uint item, IReadOnlyDictionary<uint, int> bags)
        => System.Math.Max(0, bags.GetValueOrDefault(item) - (excluded?.GetValueOrDefault(item) ?? 0));
    public IReadOnlyDictionary<uint, int> Available { get; private set; }

    public RecipeStock(IReadOnlyDictionary<uint, int> bags, bool countInventory, IReadOnlyDictionary<uint, int>? retainers)
    {
        Bags = bags;
        excluded = countInventory ? null : new(bags);
        withdrawals = retainers;
        Available = Count();
    }

    /// <summary>One synthesis earns the log entry. Every synthesis spends ingredients, including any
    /// ignored starting stock. Don't subtract those same units again on the next bag refresh.</summary>
    public void Crafted(RecipeInfo recipe, bool forScrips = false)
    {
        if (!forScrips) completed.Add(recipe.RecipeId);
        if (excluded == null) return;
        foreach (var ingredient in recipe.Ingredients)
            if (excluded.TryGetValue(ingredient.ItemId, out var initial))
                excluded[ingredient.ItemId] = System.Math.Max(0, initial - ingredient.Amount);
    }

    /// <summary>Retire only the supplies requested for this scrip round. Other ingredients can still
    /// be collected on the ordinary log visit later, including when inventory counting is off.</summary>
    public void ReceiveScripDelivery(IReadOnlyDictionary<uint, int> bags, IReadOnlyDictionary<uint, int> requested)
    {
        if (withdrawals != null)
        {
            var later = new Dictionary<uint, int>(withdrawals);
            foreach (var (id, amount) in requested)
            {
                // A whole stack can arrive. A short delivery invalidates the remembered amount.
                var delivered = bags.GetValueOrDefault(id) - Bags.GetValueOrDefault(id);
                if (delivered < amount || delivered >= later.GetValueOrDefault(id)) later.Remove(id);
                else later[id] -= delivered;
            }
            withdrawals = later;
        }
        Refresh(bags, afterRetainers: false);
    }

    /// <summary>Exchange rounds can precede the retainer visit. Once that visit ends, never add the cache back.</summary>
    public IReadOnlyDictionary<uint, int> Refresh(IReadOnlyDictionary<uint, int> bags, bool afterRetainers)
    {
        Bags = bags;
        if (afterRetainers) withdrawals = null;
        Available = Count();
        return Available;
    }

    private IReadOnlyDictionary<uint, int> Count()
    {
        if (excluded == null && withdrawals == null) return Bags;
        var counts = new Dictionary<uint, int>();
        foreach (var id in Bags.Keys)
        {
            var held = OnHand(id);
            if (held > 0) counts[id] = held;
        }
        if (withdrawals != null)
            foreach (var (id, amount) in withdrawals) counts[id] = counts.GetValueOrDefault(id) + amount;
        return counts;
    }

    // An earlier plan can outlive a short delivery. Only request stock still available on retainers.
    public int ToWithdraw(PlanLine line)
        => line.FromBagsOnly || withdrawals == null ? 0
            : System.Math.Min(withdrawals.GetValueOrDefault(line.ItemId), System.Math.Max(0, line.FromStock - OnHand(line.ItemId)));

    public bool WithdrawalMissing(PlanLine line, IReadOnlyDictionary<uint, int> bags)
        => ToWithdraw(line) > 0 && line.FromStock > OnHand(line.ItemId, bags);

    /// <summary>Retainer stacks arrive in empty slots even when some of the item is already in the bags.</summary>
    public HashSet<uint> NewStacks(Plan plan)
        => plan.Lines.Where(l => l.Needed > 0 && !Items.IsCrystal(l.ItemId)
                && (Bags.GetValueOrDefault(l.ItemId) == 0 || ToWithdraw(l) > 0))
            .Select(l => l.ItemId).ToHashSet();

    /// <summary>Late ingredient shortages only. A skip before a craft, or a job already made once, cannot qualify.</summary>
    public static IReadOnlyCollection<uint> ShortAfterCraft(IEnumerable<(RecipeInfo Recipe, int Done, bool Skipped)> history,
        IReadOnlyDictionary<uint, int> bags)
    {
        var depleted = new HashSet<uint>();
        var made = new HashSet<uint>();
        var shortOf = new HashSet<uint>();
        foreach (var (recipe, done, skipped) in history)
        {
            // A partial job records its successful crafts and the later skip in the same row.
            if (done > 0)
            {
                made.Add(recipe.RecipeId);
                foreach (var ing in recipe.Ingredients) depleted.Add(ing.ItemId);
            }
            if (skipped && recipe.Ingredients.Any(i => depleted.Contains(i.ItemId) && bags.GetValueOrDefault(i.ItemId) < i.Amount))
            {
                // A skipped part can leave the next recipe short even if the part itself isn't a log target.
                depleted.Add(recipe.ItemId);
                shortOf.Add(recipe.RecipeId);
            }
        }
        shortOf.ExceptWith(made);
        return shortOf;
    }
}
