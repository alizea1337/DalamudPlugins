using System;
using System.Collections.Generic;
using System.Linq;
using ECommons;
using Provenance.Core.Game;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Run;

namespace Provenance.Modules.Orders.Run;

// The order run: what counts as gathered, what's left, aetherial reduction, and the extras to throw away.
internal sealed partial class RunEngine
{
    /// <summary>
    /// Collectables the order or the scrip earning needs: never aetherially reduced. Every ordered
    /// item counts, also when the bags already cover it (so it isn't gathered) or while the run earns
    /// scrips (when the gathering list is the scrip plan's).
    /// </summary>
    private IReadOnlySet<uint> NeededCollectables()
    {
        var set = core.Plans.ScripTasks.Select(t => t.Option.ItemId).ToHashSet();
        foreach (var t in Targets) set.Add(t.ItemId);
        foreach (var l in core.Config.Order.Lines) set.Add(l.ItemId);
        foreach (var l in core.Plans.Plan.Lines.Where(l => l.IsTarget)) set.Add(l.ItemId);
        return set;
    }

    /// <summary>Still to gather for one target: bags plus what crafting already used, against the target.</summary>
    public int Left(GatherTarget t) => GatherTargets.Left(t, CountedAsGathered);

    private int CountedAsGathered(uint itemId) => BagNq(itemId) + consumed.GetValueOrDefault(itemId);

    /// <summary>What counts as gathered: normal-quality items in the main bags, and the collectables of items that only come as collectables.</summary>
    private static int BagNq(uint itemId) => GameState.GatheredInBags(itemId);

    /// <summary>
    /// Timed nodes, and fish that only bite at some hours or in some weather: their own, their mooch chain's, or a
    /// predator's (<see cref="Core.Workers.Fishing.Fisher.Windowed"/>; "Also from timed nodes and rare fish").
    /// </summary>
    private bool Windowed(GatherTarget t)
        => t.Supply == Supply.GatherTimed || (t.Supply == Supply.Fish && Fish.Windowed(t.ItemId));

    /// <summary>Collectables gathered or fished for a reduction wait in the bags while the item still lacks.</summary>
    private bool ReducePending(GatherTarget t)
        => reduceFor.TryGetValue(t.ItemId, out var target) && Left(target) > 0 && GameState.Collectables(t.ItemId).Count > 0;

    /// <summary>
    /// What's left of a work target for the scheduling: what its worker still has to get, and at least one while its
    /// collectables wait to be reduced, so that worker stays on and reduces them (between nodes or catches).
    /// </summary>
    private int WorkLeft(GatherTarget t) => Math.Max(GathererLeft(t), ReducePending(t) ? 1 : 0);

    /// <summary>A timed node's item to wait for; not while its collectables are there to reduce now.</summary>
    private bool Timed(GatherTarget t) => t.Supply == Supply.GatherTimed && !(GathererLeft(t) <= 0 && ReducePending(t));

    /// <summary>
    /// The workers' targets: reduction targets swapped for the collectables they come from, gathered, and fished
    /// while fishing for reductions is on (Settings, Fishing).
    /// </summary>
    private List<GatherTarget> GathererTargets(List<GatherTarget> targets)
    {
        reduceFor.Clear();
        var catalog = core.Plans.Catalog!;
        var direct = targets.Where(t => t.Supply != Supply.Reduce).Select(t => t.ItemId).ToHashSet();
        var list = new List<GatherTarget>();
        foreach (var t in targets)
        {
            if (t.Supply != Supply.Reduce) { list.Add(t); continue; }
            foreach (var source in Reduction.Sources(catalog, t.ItemId, core.Config.Fishing.FishForReduction))
            {
                if (direct.Contains(source) || reduceFor.ContainsKey(source)) continue;
                reduceFor[source] = t;
                // Gathered (regular or timed nodes) or fished (rod or spearfishing), as a collectable.
                var src = catalog.Sources(source);
                var supply = src.Has(Obtain.Gather) ? Supply.Gather : src.Has(Obtain.GatherTimed) ? Supply.GatherTimed : Supply.Fish;
                list.Add(new GatherTarget(source, supply, t.Remaining, 0));
            }
        }
        return list;
    }

    /// <summary>
    /// How many more the gatherer should gather: for a reduction's collectables, what the target still lacks less
    /// the collectables already waiting to be reduced (each gives at least one); otherwise the run's own count.
    /// </summary>
    private int GathererLeft(GatherTarget t)
    {
        if (!reduceFor.TryGetValue(t.ItemId, out var target)) return Left(t);
        var lacking = Left(target);
        if (lacking <= 0) return 0;
        var waiting = reduceFor.Where(kv => kv.Value.ItemId == target.ItemId).Sum(kv => GameState.Collectables(kv.Key).Count);
        return Math.Max(0, lacking - waiting);
    }

    /// <summary>Collectables to reduce now: those gathered for reduction targets that still lack items.</summary>
    private IReadOnlySet<uint> ReduceNow() => reduceFor.Where(kv => Left(kv.Value) > 0).Select(kv => kv.Key).ToHashSet();

    private List<(uint ItemId, int Keep)> TargetExtras()
        // Reduction results stay: how many a reduction gives is up to chance, and they're worth keeping.
        => Targets.Where(t => !Items.IsCrystal(t.ItemId) && t.Supply != Supply.Reduce && (Settings.DiscardTimedExtras || !Windowed(t)))
            .Select(t => (t.ItemId, Math.Max(0, (int)t.Target - consumed.GetValueOrDefault(t.ItemId)))).ToList();

    /// <summary>
    /// Fish caught on the side to throw away (Settings), each with how many to keep, in the same count as
    /// <see cref="TargetExtras"/>. Never a fish the order, a plan, the scrip earning or a needed collectable
    /// includes. Keep at least what the bags held when gathering started (the player's own) and everything
    /// the fisher didn't count as caught on the side, so only this run's by-catch goes.
    /// </summary>
    private IEnumerable<(uint ItemId, int Keep)> ByCatchToDiscard()
    {
        if (!core.Config.Fishing.DiscardByCatch) yield break;
        var needed = NeededCollectables();
        var plans = core.Plans;
        foreach (var (id, caught) in Fish.ByCatch)
        {
            if (caught <= 0 || needed.Contains(id) || plans.Plan[id] != null || plans.ScripPlan[id] != null) continue;
            var have = GameState.BagCount(id, false);
            var before = bagsAtStart.GetValueOrDefault(id);
            var keep = Math.Max(before, have - caught);
            if (have > keep) yield return (id, keep);
        }
    }
}
