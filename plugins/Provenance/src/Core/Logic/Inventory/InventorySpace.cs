using System;
using System.Collections.Generic;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Run;

namespace Provenance.Core.Logic.Inventory;

/// <param name="Total">Copies in the bags, both qualities: what fills the slots.</param>
/// <param name="ReservedNq">Normal-quality copies reserved for another activity: they stay in their stacks, the order can't use them.</param>
/// <param name="ReservedHq">High-quality copies reserved for another activity, likewise.</param>
internal readonly record struct MaterialStack(int Total, int Hq, int Limit, int KeepHq = 0, bool GatheringMore = false, int ReservedNq = 0, int ReservedHq = 0)
{
    private int Nq => Total - Hq;
    private int UsableNq => Math.Max(0, Nq - ReservedNq);
    private int UsableHq => Math.Max(0, Hq - Math.Min(Hq, KeepHq) - ReservedHq);

    public int Available => UsableNq + UsableHq;

    // Two partly filled stacks need not be compacted. Only bank slots for a quality used up entirely.
    private int Emptied(int count, int used) => count > 0 && used == count ? 1 + (count - 1) / Limit : 0;
    private int Freed(int takeNq, int takeHq) => Emptied(Hq, takeHq) + Emptied(Nq, takeNq);

    public int ReleasedAtExtremeSplits(int used)
    {
        if (GatheringMore) return 0; // The next node would reopen this stack.
        // Only usable copies are taken: reserved ones stay, so their stack never empties.
        var nq = Math.Min(used, UsableNq);
        var nqFirst = Freed(nq, Math.Min(Math.Max(0, used - nq), UsableHq));
        var hq = Math.Min(used, UsableHq);
        var hqFirst = Freed(Math.Min(Math.Max(0, used - hq), UsableNq), hq);
        return Math.Min(nqFirst, hqFirst);
    }

    public int Room(bool high) => (Limit - (high ? Hq : Total - Hq) % Limit) % Limit;

    /// <summary>Before a quality split is known, an intermediate choice can leave both stacks partly full.</summary>
    public int GuaranteedRelease(int used)
    {
        if (Limit <= 0 || used <= 0 || used > Available || GatheringMore) return 0;
        if (Limit == 1) return used; // Every piece occupies a slot of its own, regardless of quality.
        var leastNq = Math.Max(0, used - UsableHq);
        var mostNq = Math.Min(used, UsableNq);
        return mostNq - leastNq > 1 ? 0 : ReleasedAtExtremeSplits(used);
    }
}

/// <summary>Bag limits and equipment provenance at the moment a space-saving craft is checked.</summary>
internal readonly record struct BagSpace(int Free, int Reserve, Func<uint, int> Limit, Func<uint, bool> OnlyInBags)
{
    public int InputLimit(uint item)
    {
        var limit = Limit(item);
        // A manual selection might consume the copy in the Armoury Chest, leaving the bag slot occupied.
        return limit == 1 && !OnlyInBags(item) ? 0 : limit;
    }
}

internal static class InventorySpace
{
    // Room for an NQ and an HQ stack, plus one empty slot above the player's stop.
    public static bool NearLimit(int free, int reserve) => free - reserve is > 0 and <= 3;

    /// <param name="extraSlots">Slots kept back for results that may open a stack of their own: HQ, by-catch.</param>
    public static bool WindowFits(int remaining, MaterialStack held, int free, int reserve, int extraSlots = 0)
    {
        var spare = free - reserve - extraSlots;
        if (spare <= 0 || remaining <= 0) return false;
        if (held.Limit <= 1) return remaining < spare;
        return remaining <= held.Room(false) + (long)(spare - 1) * held.Limit;
    }

    public static bool NeedsSlot(GatherTarget target, int remaining, MaterialStack held)
        => remaining > 0 && !Items.IsCrystal(target.ItemId) &&
            (target.Supply is Supply.Fish or Supply.Reduce || held.Limit <= 1 || remaining > held.Room(false));

    private static bool FitsExisting(RecipeInfo recipe, MaterialStack output)
        => output.Room(false) >= recipe.Yield && (!recipe.CanHq || output.Room(true) >= recipe.Yield);

    public static bool OutputFits(RecipeInfo recipe, MaterialStack output, int free, int reserve)
        => output.Limit > 1 && recipe.Yield > 0 && recipe.Yield <= output.Limit && free > reserve
            && (free - reserve > 1 || FitsExisting(recipe, output));

    // Repeated rows spend a single stock balance and can only empty it once.
    private static Dictionary<uint, int>? Inputs(RecipeInfo recipe)
    {
        var amounts = new Dictionary<uint, int>();
        foreach (var input in recipe.Ingredients)
        {
            var before = amounts.GetValueOrDefault(input.ItemId);
            if (input.Amount <= 0 || input.Amount > int.MaxValue - before || input.ItemId == recipe.ItemId) return null;
            amounts[input.ItemId] = before + input.Amount;
        }
        return amounts;
    }

    /// <summary>Minimum net gain for one synthesis, before any choice of materials or result quality.</summary>
    public static int Gain(RecipeInfo recipe, int free, int reserve, Func<uint, MaterialStack> stack)
    {
        var output = stack(recipe.ItemId);
        // A single piece can make room too. Charge a whole bag slot even if it might go to the Armoury Chest.
        var onePiece = output.Limit == 1 && recipe.Yield == 1 && free - reserve > 1;
        if (!onePiece && !OutputFits(recipe, output, free, reserve)) return 0;
        if (Inputs(recipe) is not { } inputs) return 0;
        var gain = FitsExisting(recipe, output) ? 0 : -1;
        foreach (var (id, amount) in inputs)
        {
            var held = stack(id);
            if (held.Limit <= 0 || amount > held.Available) return 0;
            if (!Items.IsCrystal(id)) gain += held.GuaranteedRelease(amount);
        }
        return Math.Max(0, gain);
    }

    /// <summary>Up to one stack of an already queued recipe. Only confirmed crafts count against the order.</summary>
    public static int Batch(RecipeInfo recipe, int remaining, int free, int reserve, Func<uint, MaterialStack> stack)
    {
        var output = stack(recipe.ItemId);
        if (!OutputFits(recipe, output, free, reserve) || Inputs(recipe) is not { } inputs) return 0;
        var crafts = Math.Min(remaining, output.Limit / recipe.Yield);
        foreach (var (id, amount) in inputs)
        {
            var held = stack(id);
            if (held.Limit <= 0) return 0;
            crafts = Math.Min(crafts, held.Available / amount);
        }
        if (crafts <= 0) return 0;

        // Keep space for both qualities until the ingredients actually disappear. With just one
        // slot to spend, stop before a split between HQ and NQ could start a second new stack.
        var nq = output.Room(false) / recipe.Yield;
        var hq = recipe.CanHq ? output.Room(true) / recipe.Yield : int.MaxValue;
        var existing = Math.Min(crafts, Math.Min(nq, hq));
        if (free - reserve == 2 && recipe.CanHq) crafts = Math.Min(crafts, nq + hq + 1);
        if (free - reserve > 1 && crafts > existing && Released(crafts) > 1) return crafts;
        return existing > 0 && Released(existing) > 0 ? existing : 0;

        int Released(int count)
        {
            var released = 0;
            foreach (var (id, amount) in inputs)
                if (!Items.IsCrystal(id))
                    released += stack(id).GuaranteedRelease(amount * count);
            return released;
        }
    }
}
