using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Run;

namespace Provenance.Modules.Orders.Logic;

/// <param name="Total">Copies in the bags, both qualities: what fills the slots.</param>
/// <param name="ReservedNq">Normal-quality copies reserved for another activity: they stay in their stacks, the order can't use them.</param>
/// <param name="ReservedHq">High-quality copies reserved for another activity, likewise.</param>
internal readonly record struct OrderStack(int Total, int Hq, int Limit, int KeepHq = 0, bool GatheringMore = false, int ReservedNq = 0, int ReservedHq = 0)
{
    private int Nq => Total - Hq;
    private int UsableNq => Math.Max(0, Nq - ReservedNq);
    private int UsableHq => Math.Max(0, Hq - Math.Min(Hq, KeepHq) - ReservedHq);

    public int Available => UsableNq + UsableHq;

    // Two partly filled stacks need not be compacted. Only bank slots for a quality used up entirely.
    private int Emptied(int count, int used) => count > 0 && used == count ? 1 + (count - 1) / Limit : 0;
    private int Freed(int takeNq, int takeHq) => Emptied(Hq, takeHq) + Emptied(Nq, takeNq);

    public int Released(int used)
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
}

internal sealed class OrderSpace
{
    private int? attemptedAt;
    // Detours in a row that crafted nothing. After two the run leaves space to its ordinary stop.
    private int failures;
    private bool made;
    private int selectedAt;
    private uint? selected;
    private int left;

    public bool Active => selected != null;
    public bool GaveUp => failures >= 2;

    // Measure progress in gathered units, including those already spent on crafts. An unreachable
    // crafting place or a deferred recipe must not send us straight back on the same trip.
    public bool TryStart(IEnumerable<(RecipeInfo Recipe, int Left)> jobs, int free, int reserve, int gathered,
        Func<uint, OrderStack> stack)
    {
        if (Active || GaveUp || !NearLimit(free, reserve) || gathered <= attemptedAt) return false;
        // A paused recipe resumes first. Never put its remainder ahead of an ingredient still
        // in the queue, even if an owned copy would be enough to start the first synthesis.
        var queue = jobs.ToList();
        var unmade = queue.Select(j => j.Recipe.ItemId).ToHashSet();
        var seen = new HashSet<uint>();
        foreach (var (recipe, remaining) in queue)
        {
            // A strict HQ job can precede a second job for the same recipe. Respect that split.
            if (!seen.Add(recipe.RecipeId) || recipe.Ingredients.Any(i => unmade.Contains(i.ItemId))) continue;
            var count = Batch(recipe, remaining, free, reserve, stack);
            if (count == 0) continue;
            selected = recipe.RecipeId;
            left = count;
            made = false;
            selectedAt = gathered;
            return true;
        }
        return false;
    }

    public bool Allows(RecipeInfo recipe) => !Active || selected == recipe.RecipeId && left > 0;
    public bool Confirmed(RecipeInfo recipe)
    {
        if (selected != recipe.RecipeId || left <= 0) return false;
        made = true;
        return --left == 0;
    }

    public void End(bool interrupted = false)
    {
        if (Active && made) failures = 0;
        if (Active && !interrupted)
        {
            attemptedAt = selectedAt;
            if (!made) failures++;
        }
        selected = null;
    }

    // Room for an NQ and an HQ stack, plus one empty slot above the player's stop.
    public static bool NearLimit(int free, int reserve) => free - reserve is > 0 and <= 3;

    /// <param name="extraSlots">Slots kept back for results that may open a stack of their own: HQ, by-catch.</param>
    public static bool WindowFits(int remaining, OrderStack held, int free, int reserve, int extraSlots = 0)
    {
        var spare = free - reserve - extraSlots;
        if (spare <= 0 || remaining <= 0) return false;
        if (held.Limit <= 1) return remaining < spare;
        return remaining <= held.Room(false) + (long)(spare - 1) * held.Limit;
    }

    public static bool NeedsSlot(GatherTarget target, int remaining, OrderStack held)
        => remaining > 0 && !Items.IsCrystal(target.ItemId) &&
            (target.Supply is Supply.Fish or Supply.Reduce || held.Limit <= 1 || remaining > held.Room(false));

    public static bool OutputFits(RecipeInfo recipe, OrderStack output, int free, int reserve)
        => output.Limit > 1 && recipe.Yield > 0 && recipe.Yield <= output.Limit && free > reserve
            && (free - reserve > 1 || output.Room(false) >= recipe.Yield && (!recipe.CanHq || output.Room(true) >= recipe.Yield));

    /// <summary>Up to one stack of an already queued recipe. Only confirmed crafts count against the order.</summary>
    public static int Batch(RecipeInfo recipe, int remaining, int free, int reserve, Func<uint, OrderStack> stack)
    {
        var output = stack(recipe.ItemId);
        if (!OutputFits(recipe, output, free, reserve)) return 0;
        var crafts = Math.Min(remaining, output.Limit / recipe.Yield);
        foreach (var input in recipe.Ingredients)
        {
            var held = stack(input.ItemId);
            if (input.Amount <= 0 || held.Limit <= 0) return 0;
            crafts = Math.Min(crafts, held.Available / input.Amount);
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
            foreach (var input in recipe.Ingredients)
                if (!Items.IsCrystal(input.ItemId))
                    released += stack(input.ItemId).Released(input.Amount * count);
            return released;
        }
    }
}
