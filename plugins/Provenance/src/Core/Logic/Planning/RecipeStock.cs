using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Catalog;

namespace Provenance.Core.Logic.Planning;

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
        IReadOnlyDictionary<uint, int>? held = null, IReadOnlyDictionary<uint, int>? starting = null, IReadOnlyDictionary<uint, int>? startingHq = null)
    {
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
        Bags = bags;
        if (afterRetainers) withdrawals = null;
        Available = Count();
        return Available;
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

    /// <summary>
    /// The new bag slots in use as the run goes on: the materials come in first, then each craft in the plan's order brings its item in and
    /// lets go of the materials it used the last of.
    /// </summary>
    /// <param name="armoury">As for <see cref="NewStacks"/>.</param>
    public BagStacks StacksOf(Plan plan, System.Func<uint, (int Part, int Free)?>? armoury = null)
    {
        var all = NewStacks(plan, armoury);
        // While it waits for a node or a fish the run crafts what is ready, not in the plan's order. Collectables for a reduction or for
        // scrips fill slots of their own meanwhile. All counts as if it were in the bags at once then.
        if (plan.Lines.Any(l => l.WillBuy || l.Remaining > 0 && l.Supply is Supply.GatherTimed or Supply.Fish or Supply.Reduce))
            return BagStacks.AllAtOnce(all);
        var left = plan.Lines.ToDictionary(l => l.ItemId,
            l => Bags.GetValueOrDefault(l.ItemId) + ToWithdraw(l) + (l.Supply == Supply.Craft ? 0 : l.Remaining));
        // A node is gathered to its end and a fight brings what it brings: more comes in than the crafts use, and the rest stays.
        var staying = plan.Lines.Where(l => l.Remaining > 0 && l.Supply is Supply.Gather or Supply.Drop).Select(l => l.ItemId).ToHashSet();
        var start = all.Where(id => plan[id] is not { Supply: Supply.Craft, Crafts: > 0 } line || ToWithdraw(line) > 0).ToHashSet();
        var now = start.ToHashSet();
        var emptied = new HashSet<uint>();
        var peak = now.Count;
        foreach (var step in plan.CraftSteps)
        {
            left[step.ItemId] += step.Produced;
            if (all.Contains(step.ItemId)) now.Add(step.ItemId);
            peak = System.Math.Max(peak, now.Count - emptied.Count);
            foreach (var used in step.Recipe!.Ingredients.Where(i => !Items.IsCrystal(i.ItemId) && !staying.Contains(i.ItemId)))
            {
                left[used.ItemId] = left.GetValueOrDefault(used.ItemId) - used.Amount * step.Crafts;
                if (left[used.ItemId] <= 0 && !now.Remove(used.ItemId)) emptied.Add(used.ItemId);
            }
        }
        // Monsters drop other things too, in slots of their own. Never more than all at once.
        var other = plan.Lines.Count(l => l.Remaining > 0 && l.Supply == Supply.Drop);
        return new BagStacks(start, now, emptied, System.Math.Max(0, System.Math.Min(all.Count, peak + other) - start.Count));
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
