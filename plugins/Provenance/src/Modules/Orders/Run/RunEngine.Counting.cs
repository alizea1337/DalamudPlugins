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
        var set = Targets.Select(t => t.ItemId).ToHashSet();
        CollectableProtection.AddOrder(set, core.Config.Order, core.Plans.Plan, core.Plans.ScripTasks);
        if (hosted) CollectableProtection.AddOrder(set, plans.Order, plans.Plan, plans.ScripTasks);
        return set;
    }

    /// <summary>Timed order lines keep their earned quantity. Other targets count bags plus what crafting used.</summary>
    /// <remarks>While earning scrips with several kinds, a kind reads what pays the rest of the round on its own (none once
    /// the bags pay what was short or are nearly full of collectables): see <see cref="Core.Logic.Scrips.ScripPool.Left"/>.</remarks>
    public int Left(GatherTarget t)
        => PoolOf(t.ItemId) is { } pool
            ? Core.Logic.Scrips.ScripPool.Left(pool, t.ItemId, ScripBags, ScripFreeSlots, core.Config.Security.MinFreeSlots,
                id => Gather.Unreachable.Contains(id) || Fish.Unreachable.Contains(id),
                o => Core.Logic.Scrips.ScripHold.CanGather(o, plans.CurrentSettings, plans.ProtectedFromAppraisal(o.ItemId)))
            : gatheringTally?.Left(t, CountedAsGathered) ?? GatherTargets.Left(t, CountedAsGathered);

    private int CountedAsGathered(uint itemId) => gathered.Counted(itemId);

    /// <summary>
    /// What the gatherer's slots bring in: the timed order lines' progress, and the tally the extras are held to. A slot is let
    /// go of while the bags can't be read, as a count taken from bags that haven't loaded would pass the player's own stock off
    /// as gathered.
    /// </summary>
    private void ObserveSlot(uint? item)
    {
        if (gatheringTally == null) return;
        if (!Services.Framework.IsInFrameworkUpdateThread || !Services.ClientState.IsLoggedIn || !Services.PlayerState.IsLoaded
            || Services.PlayerState.ContentId != gatheringTally.Character || GameState.AreaLoads.Loading
            || Services.Objects.LocalPlayer is not { IsDead: false } || !Core.Data.Stock.BagsReady())
        {
            gatheringTally.ForgetSlot();
            return;
        }
        if (!gatheringTally.ObserveSlot(item, BagNq)) return;
        if (checkpointOwner == gatheringTally.Character && Checkpoint is { } saved)
            saved.Timed = CurrentTimed(checkpointOwner);
        core.Config.Save();
        plans.Invalidate();
    }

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
        => GatherTargets.ExpandReductions(targets, core.Plans.Catalog!, core.Config.Fishing.FishForReduction, reduceFor);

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

    /// <summary>
    /// The gathered targets whose extras the clean-up throws away (Settings), each with how many to keep.
    /// Counts are plain normal-quality items in the main bags (<see cref="GameState.BagCount(uint, bool)"/>;
    /// high-quality items and collectables are never touched). Keep what the order still needs there: the
    /// target (what the bags held when gathering started plus what the order still needed) less what crafting
    /// meanwhile already used up. The crafter takes normal-quality materials before high-quality ones, so this
    /// never drops below what the bags held before gathering, less what crafting took of it: only what this
    /// gathering stage brought in over the order's amount goes, by its own tally (<see cref="GatheringTally.Keep"/>),
    /// so items bought or taken out of a retainer meanwhile stay too. Crystals always stay.
    /// </summary>
    private List<(uint ItemId, int Keep)> TargetExtras()
        // No tally of what this stage brought in: nothing is known to be the run's own, so nothing goes.
        => gatheringTally is not { } tally ? []
            // Reduction results stay: how many a reduction gives is up to chance, and they're worth keeping.
            : Targets.Where(t => !Items.IsCrystal(t.ItemId) && t.Supply != Supply.Reduce && (Settings.DiscardTimedExtras || !Windowed(t)))
                .Select(t => (t.ItemId, tally.Keep(t, gathered, BagNq(t.ItemId), Fish.TargetCatches.GetValueOrDefault(t.ItemId)))).ToList();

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
