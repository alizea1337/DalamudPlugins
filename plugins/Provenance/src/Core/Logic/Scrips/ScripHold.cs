using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Core.Logic.Scrips;

/// <summary>
/// Which collectables to earn scrips with on a rebuild, and what a round that ends early leaves to turn in. A round
/// under way is never changed by a rebuild on its own: another pick or another count halfway through would send the run
/// to the appraiser with collectables it never made, or with none.
/// </summary>
public static class ScripHold
{
    private const uint Fisher = 18;

    /// <summary>A held round must still respect an order edit or a fishing opt-out at the next node or cast.</summary>
    public static bool CanGather(CollectableOption option, Planning.PlanningSettings settings, bool protectedItem)
        => !protectedItem && (option.ClassJobId != Fisher || settings.EarnScrips && settings.FishForScrips);

    /// <summary>A rebuild can keep a round picked under older settings. Check the actual tasks before dispatch.
    /// Fish already in the bags with a cap of zero are for appraisal only.</summary>
    public static bool FishingDisabled(IReadOnlyList<ScripTask> tasks, Planning.PlanningSettings settings)
        => tasks.Any(t => t.Count > 0 && !CanGather(t.Option, settings, protectedItem: false));

    /// <summary>
    /// The scrip rounds after a rebuild. A round under way keeps its kinds, caps and shortfall: the scrips earned and the
    /// room in the bags are read live as it goes, so nothing about it needs choosing again.
    /// </summary>
    /// <param name="held">The rounds under way (empty when none is).</param>
    /// <param name="recount">The run asks for its rounds to be worked out again (it resumed after a planning setting changed).</param>
    /// <param name="earnScrips">"Earn scrips when short" is on.</param>
    /// <param name="toEarn">Scrips still short, per scrip.</param>
    /// <param name="pick">The kinds to earn a scrip with and how many are missing (<see cref="ScripPool.Choose"/>), or null.</param>
    /// <param name="inBags">The collectability of each one of an item in the bags.</param>
    /// <param name="slotBudget">How many more collectables the bags take (a crafted round counted again keeps to it too).</param>
    /// <param name="protectedItem">The order now wants this kind for itself, even if an earlier plan could spend it.</param>
    public static IReadOnlyList<ScripPool> Pools(IReadOnlyList<ScripPool> held, bool recount, bool earnScrips,
        IReadOnlyDictionary<uint, int> toEarn, Func<uint, int, ScripPool?> pick, Func<uint, IReadOnlyList<int>>? inBags = null,
        int slotBudget = int.MaxValue, Func<uint, bool>? protectedItem = null)
    {
        if (held.Count > 0 && !recount) return held;
        if (!earnScrips) return Array.Empty<ScripPool>();
        inBags ??= _ => Array.Empty<int>();
        var pools = new List<ScripPool>();
        foreach (var (currency, missing) in toEarn)
        {
            if (missing <= 0) continue;
            var kept = held.FirstOrDefault(p => p.Currency == currency);
            // Keep the gathered materials useful unless the order now needs the crafted item for itself.
            var keepRecipe = kept is { Kinds: [{ Option: { Crafted: true } recipe }] }
                && protectedItem?.Invoke(recipe.ItemId) != true;
            var fresh = keepRecipe ? null : pick(currency, missing);
            if (fresh == null && kept != null) fresh = Recount(kept, missing, inBags, slotBudget, protectedItem);
            if (fresh == null) continue;
            // Gathered kinds already in the bags stay in the round: they go to the appraiser with it, not gathered any more.
            var stay = kept?.Kinds.Where(k => !fresh.Has(k.Option.ItemId) && protectedItem?.Invoke(k.Option.ItemId) != true
                    && inBags(k.Option.ItemId).Count > 0)
                .Select(k => Stays(k.Option, inBags)).ToList() ?? new List<ScripTask>();
            pools.Add(stay.Count == 0 ? fresh : (fresh with { Kinds = fresh.Kinds.Concat(stay).ToList() }).Planned(inBags));
        }
        return pools;
    }

    private static ScripPool? Recount(ScripPool kept, int missing, Func<uint, IReadOnlyList<int>> inBags, int slotBudget,
        Func<uint, bool>? protectedItem)
    {
        var room = ScripPool.Room(slotBudget);
        var kinds = new List<ScripTask>();
        var cut = true;
        foreach (var k in kept.Kinds)
        {
            // Only a fresh pick can authorise more fishing. The player may have switched it off while paused.
            if (k.Option.ClassJobId == Fisher || protectedItem?.Invoke(k.Option.ItemId) == true) continue;
            var t = ScripPlanner.Recount(k, missing, inBags)!;
            if (t.Count <= room) cut = false;
            var count = Math.Min(t.Count, room);
            kinds.Add(t with { Count = count, Expected = t.Expected - (t.Count - count) * k.Option.LowReward });
        }
        return kinds.Count == 0 ? null : new ScripPool(kept.Currency, missing, kinds, cut).Planned(inBags);
    }

    private static ScripTask Stays(CollectableOption o, Func<uint, IReadOnlyList<int>> inBags)
    {
        var paying = inBags(o.ItemId).Select(c => ScripPlanner.Reward(o, c)).Where(r => r > 0).ToList();
        return new ScripTask(o, 0, paying.Sum(), paying.Count);
    }

    /// <summary>
    /// Kinds of the rounds that were worked out again and dropped (no scrip short any more, or earning switched off)
    /// that are already in the bags: turned in once, unless the current order now needs them.
    /// </summary>
    public static IReadOnlyList<uint> TurnInFirst(IReadOnlyList<ScripPool> held, IReadOnlyList<ScripPool> now, Func<uint, int> inBags,
        Func<uint, bool>? protectedItem = null)
        => held.SelectMany(p => p.Kinds).Select(t => t.Option.ItemId).Distinct()
            .Where(id => !now.Any(p => p.Has(id)) && protectedItem?.Invoke(id) != true && inBags(id) > 0)
            .ToList();
}
