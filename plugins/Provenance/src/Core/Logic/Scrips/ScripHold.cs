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
    /// <summary>
    /// The scrip tasks after a rebuild.
    /// </summary>
    /// <param name="held">The tasks of the round under way (empty when none is).</param>
    /// <param name="recount">The run asks for its round to be counted again (it resumed after a planning setting changed).</param>
    /// <param name="earnScrips">"Earn scrips when short" is on.</param>
    /// <param name="toEarn">Scrips still short, per scrip.</param>
    /// <param name="pick">The easiest collectable for a scrip and how many are missing, or null.</param>
    /// <param name="inBags">The collectability of each one of an item in the bags, for a round counted again (<see cref="ScripPlanner.Recount"/>).</param>
    public static IReadOnlyList<ScripTask> Tasks(IReadOnlyList<ScripTask> held, bool recount, bool earnScrips,
        IReadOnlyDictionary<uint, int> toEarn, Func<uint, int, ScripTask?> pick, Func<uint, IReadOnlyList<int>>? inBags = null)
    {
        if (held.Count > 0 && !recount) return held;
        if (!earnScrips) return Array.Empty<ScripTask>();
        var tasks = new List<ScripTask>();
        foreach (var (currency, missing) in toEarn)
        {
            // The same collectable as the round had, so the ones made so far still go to the appraiser.
            var kept = held.FirstOrDefault(t => t.Option.Currency == currency);
            if ((kept != null ? ScripPlanner.Recount(kept, missing, inBags) : pick(currency, missing)) is { } task) tasks.Add(task);
        }
        return tasks;
    }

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
    public static IReadOnlyList<ScripPool> Pools(IReadOnlyList<ScripPool> held, bool recount, bool earnScrips,
        IReadOnlyDictionary<uint, int> toEarn, Func<uint, int, ScripPool?> pick, Func<uint, IReadOnlyList<int>>? inBags = null,
        int slotBudget = int.MaxValue)
    {
        if (held.Count > 0 && !recount) return held;
        if (!earnScrips) return Array.Empty<ScripPool>();
        inBags ??= _ => Array.Empty<int>();
        var pools = new List<ScripPool>();
        foreach (var (currency, missing) in toEarn)
        {
            if (missing <= 0) continue;
            var kept = held.FirstOrDefault(p => p.Currency == currency);
            // A crafted round keeps its recipe, so the materials gathered for it so far still become collectables.
            if (kept is { Kinds: [{ Option.Crafted: true } craft] } && ScripPlanner.Recount(craft, missing, inBags) is { } recounted)
            {
                var count = Math.Min(recounted.Count, Math.Max(0, slotBudget));
                pools.Add(new ScripPool(currency, missing, new[] { recounted with { Count = count, Expected = recounted.Expected - (recounted.Count - count) * craft.Option.LowReward } },
                    count < recounted.Count));
                continue;
            }
            var fresh = pick(currency, missing);
            // Gathered kinds already in the bags stay in the round: they go to the appraiser with it, not gathered any more.
            var stay = kept?.Kinds.Where(k => fresh?.Has(k.Option.ItemId) != true && inBags(k.Option.ItemId).Count > 0)
                .Select(k => Stays(k.Option, inBags)).ToList() ?? new List<ScripTask>();
            if (fresh != null) pools.Add(stay.Count == 0 ? fresh : fresh with { Kinds = fresh.Kinds.Concat(stay).ToList() });
            else if (stay.Count > 0) pools.Add(new ScripPool(currency, missing, stay, true));
        }
        return pools;
    }

    private static ScripTask Stays(CollectableOption o, Func<uint, IReadOnlyList<int>> inBags)
    {
        var paying = inBags(o.ItemId).Select(c => ScripPlanner.Reward(o, c)).Where(r => r > 0).ToList();
        return new ScripTask(o, 0, paying.Sum(), paying.Count);
    }

    /// <summary>
    /// Kinds of the rounds that were worked out again and dropped (no scrip short any more, or earning switched off)
    /// that are already in the bags: turned in once, so they aren't left over.
    /// </summary>
    public static IReadOnlyList<uint> TurnInFirst(IReadOnlyList<ScripPool> held, IReadOnlyList<ScripPool> now, Func<uint, int> inBags)
        => TurnInFirst(held.SelectMany(p => p.Kinds).ToList(), now.SelectMany(p => p.Kinds).ToList(), inBags);

    /// <summary>
    /// Collectables of the round that was counted again and dropped (no scrip short any more, or earning switched off)
    /// that are already in the bags: turned in once, so they aren't left over.
    /// </summary>
    public static IReadOnlyList<uint> TurnInFirst(IReadOnlyList<ScripTask> held, IReadOnlyList<ScripTask> now, Func<uint, int> inBags)
        => held.Select(t => t.Option.ItemId)
            .Where(id => now.All(t => t.Option.ItemId != id) && inBags(id) > 0)
            .Distinct().ToList();
}
