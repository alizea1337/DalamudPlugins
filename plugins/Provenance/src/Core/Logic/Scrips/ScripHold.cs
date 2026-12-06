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
    /// Collectables of the round that was counted again and dropped (no scrip short any more, or earning switched off)
    /// that are already in the bags: turned in once, so they aren't left over.
    /// </summary>
    public static IReadOnlyList<uint> TurnInFirst(IReadOnlyList<ScripTask> held, IReadOnlyList<ScripTask> now, Func<uint, int> inBags)
        => held.Select(t => t.Option.ItemId)
            .Where(id => now.All(t => t.Option.ItemId != id) && inBags(id) > 0)
            .Distinct().ToList();
}
