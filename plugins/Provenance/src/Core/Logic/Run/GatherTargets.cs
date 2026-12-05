using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Planning;

namespace Provenance.Core.Logic.Run;

/// <summary>One entry of the gathering list handed to GatherBuddy Reborn.</summary>
/// <param name="Target">
/// How many GatherBuddy Reborn should keep gathering until the main bags hold: what the bags hold now
/// plus what the order still needs. GatherBuddy Reborn counts only the main bags, so anything taken
/// from the saddlebag is already part of <paramref name="Remaining"/>.
/// </param>
public readonly record struct GatherTarget(uint ItemId, Supply Supply, int Remaining, uint Target)
{
    /// <summary>Included in the displayed order quantity, but already gathered before this run.</summary>
    public int PreviouslyGathered { get; init; }
}

public static class GatherTargets
{
    /// <summary>Gathered by the run: nodes, fishing, and collectables gathered to be reduced.</summary>
    public static bool IsGatherSupply(Supply s) => s is Supply.Gather or Supply.GatherTimed or Supply.Fish or Supply.Reduce;

    /// <param name="bagCount">Count of the item in the main bags as GatherBuddy Reborn counts it.</param>
    public static List<GatherTarget> Build(Plan plan, Func<uint, int> bagCount)
        => plan.Lines
            .Where(l => IsGatherSupply(l.Supply) && (l.Remaining > 0 || l.TimedProgress > 0))
            .OrderBy(l => l.Supply == Supply.GatherTimed ? 1 : 0)
            .ThenBy(l => l.ItemId)
            .Select(l => new GatherTarget(l.ItemId, l.Supply, l.Remaining + l.TimedProgress, (uint)Math.Max(0, bagCount(l.ItemId) + l.Remaining))
                { PreviouslyGathered = l.TimedProgress })
            .ToList();

    /// <summary>Still to gather for one target: GatherBuddy Reborn's own rule, the bags must hold the target.</summary>
    public static int Left(GatherTarget t, Func<uint, int> bagCount) => Math.Max(0, (int)t.Target - bagCount(t.ItemId));

    /// <summary>The gathering stage is done when the bags hold every target, exactly when GatherBuddy Reborn stops.</summary>
    public static bool AllDone(IEnumerable<GatherTarget> targets, Func<uint, int> bagCount)
        => targets.All(t => Left(t, bagCount) == 0);

    /// <summary>Replace reduction materials with their gatherable or catchable sources, preserving direct requests.</summary>
    public static List<GatherTarget> ExpandReductions(List<GatherTarget> targets, IGameCatalog catalog, bool fishForReduction,
        Dictionary<uint, GatherTarget> reduceFor, IReadOnlySet<uint>? protectedItems = null)
    {
        reduceFor.Clear();
        var direct = targets.Where(t => t.Supply != Supply.Reduce).Select(t => t.ItemId).ToHashSet();
        var list = new List<GatherTarget>();
        foreach (var t in targets)
        {
            if (t.Supply != Supply.Reduce) { list.Add(t); continue; }
            foreach (var source in Reduction.Sources(catalog, t.ItemId, fishForReduction))
            {
                if (direct.Contains(source) || protectedItems?.Contains(source) == true || reduceFor.ContainsKey(source)) continue;
                reduceFor[source] = t;
                // Gathered (regular or timed nodes) or fished (rod or spearfishing), as a collectable.
                var src = catalog.Sources(source);
                var supply = src.Has(Obtain.Gather) ? Supply.Gather : src.Has(Obtain.GatherTimed) ? Supply.GatherTimed : Supply.Fish;
                list.Add(new GatherTarget(source, supply, t.Remaining, 0));
            }
        }
        return list;
    }
}
