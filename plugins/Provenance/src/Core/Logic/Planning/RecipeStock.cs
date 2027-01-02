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
    /// <summary>The high-quality part of <see cref="Bags"/>; null: not known.</summary>
    private IReadOnlyDictionary<uint, int>? bagsHq;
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
    /// <param name="bagsHq">The high-quality part of <paramref name="bags"/>; null: not known.</param>
    public RecipeStock(IReadOnlyDictionary<uint, int> bags, bool countInventory, IReadOnlyDictionary<uint, int>? retainers,
        IReadOnlyDictionary<uint, int>? held = null, IReadOnlyDictionary<uint, int>? starting = null, IReadOnlyDictionary<uint, int>? startingHq = null,
        IReadOnlyDictionary<uint, int>? bagsHq = null)
    {
        this.bagsHq = bagsHq;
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
        bagsHq = null;
        if (afterRetainers) withdrawals = null;
        Available = Count();
        return Available;
    }

    /// <summary>One direct result, with no intermediate crafts, purchases, other errands or withdrawals.</summary>
    public RecipeInfo? DirectCraft(Plan plan, bool scrips)
        => !scrips && plan.CraftSteps is [{ Crafts: 1 } step] && plan.Missing.Count == 0
            && !plan.Lines.Any(l => l.Remaining > 0 && l.Supply != Supply.Craft || ToWithdraw(l) > 0)
            ? step.Recipe : null;

    /// <summary>Only a fresh bag snapshot can promise space. Never count stock at a bell or assume which quality is reserved.</summary>
    public int SpaceGain(RecipeInfo recipe, BagSpace space)
    {
        if (bagsHq == null || recipe.Ingredients.Any(i => OnHand(i.ItemId) != Bags.GetValueOrDefault(i.ItemId))) return 0;
        MaterialStack Stack(uint id)
        {
            var total = Bags.GetValueOrDefault(id);
            var high = bagsHq.GetValueOrDefault(id);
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

    /// <summary>
    /// The new bag slots in use as the run goes on: the materials come in first, then each craft in the plan's order brings its item in and
    /// lets go of the materials it used the last of. Normal and high quality never share a slot (<see cref="SecondStack"/>).
    /// </summary>
    /// <param name="armoury">As for <see cref="NewStacks"/>.</param>
    public BagStacks StacksOf(Plan plan, System.Func<uint, (int Part, int Free)?>? armoury = null)
    {
        var all = NewStacks(plan, armoury);
        // While it waits for a node or a fish the run crafts what is ready, not in the plan's order. Collectables for a reduction or for
        // scrips fill slots of their own meanwhile. All counts as if it were in the bags at once then.
        if (plan.Lines.Any(l => l.WillBuy || l.Remaining > 0 && l.Supply is Supply.GatherTimed or Supply.Fish or Supply.Reduce))
            return BagStacks.AllAtOnce(all);
        // So it does with something from a retainer: whole stacks are fetched, each into an empty slot, and what the crafts don't use of them
        // stays. How an amount lies in stacks isn't known before the bell.
        if (plan.Lines.Any(l => ToWithdraw(l) > 0 && !Items.IsCrystal(l.ItemId)))
            return BagStacks.AllAtOnce(all);
        var left = plan.Lines.ToDictionary(l => l.ItemId, l => Bags.GetValueOrDefault(l.ItemId) + (l.Supply == Supply.Craft ? 0 : l.Remaining));
        // A node is gathered to its end and a fight brings what it brings: more comes in than the crafts use, and the rest stays.
        var staying = plan.Lines.Where(l => l.Remaining > 0 && l.Supply is Supply.Gather or Supply.Drop).Select(l => l.ItemId).ToHashSet();
        var start = all.Where(id => plan[id] is not { Supply: Supply.Craft, Crafts: > 0 }).ToHashSet();
        var second = plan.Lines.Where(l => !Items.IsCrystal(l.ItemId) && armoury?.Invoke(l.ItemId) == null) // each piece of gear has a slot of its own anyway
            .Select(l => (l.ItemId, l.Supply, Kind: SecondStack(l))).Where(l => l.Kind != Second.None).ToList();
        start.UnionWith(second.Where(l => l.Supply != Supply.Craft).Select(l => OtherQuality(l.ItemId)));
        var crafted = second.Where(l => l.Supply == Supply.Craft).Select(l => l.ItemId).ToHashSet();
        var now = start.ToHashSet();
        var emptied = new HashSet<uint>();
        var peak = now.Count;
        foreach (var step in plan.CraftSteps)
        {
            left[step.ItemId] += step.Produced;
            if (all.Contains(step.ItemId)) now.Add(step.ItemId);
            if (crafted.Contains(step.ItemId)) now.Add(OtherQuality(step.ItemId));
            peak = System.Math.Max(peak, now.Count - emptied.Count);
            foreach (var used in step.Recipe!.Ingredients.Where(i => !Items.IsCrystal(i.ItemId) && !staying.Contains(i.ItemId)))
            {
                left[used.ItemId] = left.GetValueOrDefault(used.ItemId) - used.Amount * step.Crafts;
                if (left[used.ItemId] > 0) continue;
                now.Remove(OtherQuality(used.ItemId));
                if (!now.Remove(used.ItemId)) emptied.Add(used.ItemId);
            }
        }
        // Monsters drop other things too, in slots of their own. Never more than all at once, a second stack known beforehand on top.
        var other = plan.Lines.Count(l => l.Remaining > 0 && l.Supply == Supply.Drop);
        var most = all.Count + second.Count(l => l.Kind == Second.Sure);
        // What chance leaves over at the end isn't added up over several plans: only the one plan for all of them, checked before the run, has it.
        now.ExceptWith(second.Where(l => l.Kind == Second.ByChance).Select(l => OtherQuality(l.ItemId)));
        return new BagStacks(start, now, emptied, System.Math.Max(0, System.Math.Min(most, peak + other) - start.Count)) { All = all };
    }

    private enum Second { None, Sure, ByChance }

    /// <summary>
    /// Whether what the run brings in can need a slot beside the one the item has: for sure when the bags hold it in high quality only, as
    /// bought, gathered and ordinary crafted ones are of normal quality; by chance when one craft of several, or one beside a stack of
    /// normal quality, turns out in high quality.
    /// </summary>
    private Second SecondStack(PlanLine line)
    {
        if (line.Remaining <= 0 && line.Crafts == 0) return Second.None;
        var held = Bags.GetValueOrDefault(line.ItemId);
        var high = bagsHq?.GetValueOrDefault(line.ItemId) ?? 0;
        if (held > 0 && high >= held) return Second.Sure;
        if (high > 0 || line.Recipe is not { CanHq: true }) return Second.None; // both are there already, or there is only one
        return line.Crafts > 1 || line.Crafts > 0 && held > 0 ? Second.ByChance : Second.None;
    }

    /// <summary>The second stack of an item, by the number the game gives its high quality.</summary>
    private static uint OtherQuality(uint item) => item + 1_000_000;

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
