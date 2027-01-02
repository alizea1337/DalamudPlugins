using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Inventory;

namespace Provenance.Core.Logic.Planning;

/// <summary>Permission for one direct synthesis intended to make room. A withdrawn batch must hand back control.</summary>
internal sealed class SpaceCraft(uint recipeId)
{
    public bool Withdrawn { get; private set; }

    /// <summary>A late shortage withdraws only an optional space detour. Strict HQ failures stay with the crafter.</summary>
    public static bool ReturnOnShortage(bool requireHq, System.Func<RecipeInfo?, bool>? check)
        => !requireHq && check?.Invoke(null) == false;

    public bool Check(RecipeInfo? recipe, RecipeStock? stock, BagSpace space)
    {
        if (!Withdrawn && recipe != null && recipe.RecipeId == recipeId
            && stock?.SpaceGain(recipe, space) > 0) return true;
        Withdrawn = true;
        return false;
    }
}

/// <summary>Stock for one Crafting Log batch. Only ordinary bag items and planned withdrawals can
/// reach a synthesis. After the retainer visit only items actually in the bags count.</summary>
internal sealed class RecipeStock
{
    private readonly IReadOnlyDictionary<uint, int>? excluded, excludedHq;
    /// <summary>Items reserved for another activity (a levequest's hand-in): never planned with.</summary>
    private readonly IReadOnlyDictionary<uint, int>? held;
    private readonly HashSet<uint> completed = [];
    private IReadOnlyDictionary<uint, int>? withdrawals;
    private IReadOnlyDictionary<uint, int> Bags { get; set; }
    private IReadOnlyDictionary<uint, int>? bagHq;
    public IReadOnlySet<uint> Completed => completed;
    public int OnHand(uint item) => OnHand(item, Bags);
    private int OnHand(uint item, IReadOnlyDictionary<uint, int> bags)
        // With inventory counting off the starting bags hold the reserved copies too: left out once.
        => System.Math.Max(0, bags.GetValueOrDefault(item)
            - System.Math.Max(excluded?.GetValueOrDefault(item) ?? 0, held?.GetValueOrDefault(item) ?? 0));
    public IReadOnlyDictionary<uint, int> Available { get; private set; }

    /// <param name="held">Items reserved for another activity, both qualities together.</param>
    /// <param name="starting">With inventory counting off: the player's own items (<see cref="StartingBags"/>); null: all that is in the bags now.</param>
    /// <param name="startingHq">The high-quality part of <paramref name="starting"/>.</param>
    public RecipeStock(IReadOnlyDictionary<uint, int> bags, bool countInventory, IReadOnlyDictionary<uint, int>? retainers,
        IReadOnlyDictionary<uint, int>? held = null, IReadOnlyDictionary<uint, int>? starting = null, IReadOnlyDictionary<uint, int>? startingHq = null,
        IReadOnlyDictionary<uint, int>? bagHq = null)
    {
        this.bagHq = bagHq;
        excludedHq = startingHq;
        Bags = bags;
        this.held = held is { Count: > 0 } ? held : null;
        excluded = countInventory ? null : new Dictionary<uint, int>(starting ?? bags);
        withdrawals = retainers;
        Available = Count();
    }

    /// <summary>With inventory counting off: how many of an item in this quality are the player's own and stay in the bags.</summary>
    public int PlayersOwn(uint item, bool hq)
    {
        var high = excludedHq?.GetValueOrDefault(item) ?? 0;
        return excluded == null ? 0 : hq ? high : System.Math.Max(0, excluded.GetValueOrDefault(item) - high);
    }

    /// <summary>One non-scrip synthesis earns the log entry. With inventory counting off,
    /// the starting quantities stay reserved for the whole batch, even after a craft.</summary>
    public void Crafted(RecipeInfo recipe, bool forScrips = false)
    {
        if (!forScrips) completed.Add(recipe.RecipeId);
    }

    /// <summary>Subtract deliveries since the visit began. Keep only the balance still recorded
    /// across all retainers, including those not visited this round.</summary>
    public void ReceiveScripDelivery(IReadOnlyDictionary<uint, int> bags, IReadOnlyDictionary<uint, int> beforeVisit,
        IReadOnlyDictionary<uint, int> postVisitTotals)
    {
        if (withdrawals != null)
        {
            var later = new Dictionary<uint, int>();
            foreach (var (id, amount) in withdrawals)
            {
                var delivered = beforeVisit.TryGetValue(id, out var before)
                    ? System.Math.Max(0, bags.GetValueOrDefault(id) - before) : 0;
                var remaining = System.Math.Min(amount - delivered, postVisitTotals.GetValueOrDefault(id));
                if (remaining > 0) later[id] = remaining;
            }
            withdrawals = later;
        }
        Refresh(bags, afterRetainers: false);
    }

    /// <summary>Exchange rounds can precede the retainer visit. Once that visit ends, never add the cache back.</summary>
    public IReadOnlyDictionary<uint, int> Refresh(IReadOnlyDictionary<uint, int> bags, bool afterRetainers)
    {
        bagHq = null;
        Bags = bags;
        if (afterRetainers) withdrawals = null;
        Available = Count();
        return Available;
    }

    /// <summary>One direct result, with no intermediate crafts, purchases, other errands or withdrawals.</summary>
    public RecipeInfo? DirectCraft(Plan plan, bool scrips = false)
        => !scrips && plan.CraftSteps is [{ Crafts: 1 } step] && plan.Missing.Count == 0
            && !plan.Lines.Any(l => l.Remaining > 0 && l.Supply != Supply.Craft || ToWithdraw(l) > 0)
            ? step.Recipe : null;

    /// <summary>Only a fresh bag snapshot can promise space. Never count stock at a bell or assume which quality is reserved.</summary>
    public int SpaceGain(RecipeInfo recipe, BagSpace space)
    {
        if (bagHq == null || recipe.Ingredients.Any(i => OnHand(i.ItemId) != Bags.GetValueOrDefault(i.ItemId))) return 0;
        MaterialStack Stack(uint id)
        {
            var total = Bags.GetValueOrDefault(id);
            var high = bagHq.GetValueOrDefault(id);
            var limit = id == recipe.ItemId ? space.Limit(id) : space.InputLimit(id);
            return high >= 0 && high <= total ? new(total, high, limit) : default;
        }
        return InventorySpace.Gain(recipe, space.Free, space.Reserve, Stack);
    }

    private IReadOnlyDictionary<uint, int> Count()
    {
        if (excluded == null && withdrawals == null && held == null) return Bags;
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
    /// <param name="armoury">
    /// The part of the Armoury Chest finished gear lands in and the places free there: it takes no bag slot while there is one. Null for
    /// anything else. A piece another recipe of the plan uses up takes a bag slot all the same.
    /// </param>
    public HashSet<uint> NewStacks(Plan plan, System.Func<uint, (int Part, int Free)?>? armoury = null)
    {
        var taken = new Dictionary<int, int>();
        return plan.Lines.Where(l => l.Needed > 0 && !Items.IsCrystal(l.ItemId) && (NewGear(l) ?? Bags.GetValueOrDefault(l.ItemId) == 0 || ToWithdraw(l) > 0))
            .Select(l => l.ItemId).ToHashSet();

        // Gear doesn't stack: the piece to be made needs a place of its own whatever is in the bags already. Null for anything else.
        bool? NewGear(PlanLine l)
        {
            if (!l.IsTarget || armoury?.Invoke(l.ItemId) is not var (part, free)) return null;
            return plan.Lines.Any(other => other.Recipe?.Ingredients.Any(i => i.ItemId == l.ItemId) == true)
                || (taken[part] = taken.GetValueOrDefault(part) + 1) > free;
        }
    }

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
