using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Planning;

namespace Provenance.Core.Logic.Run;

/// <summary>One gathering goal, measured in the same units at dispatch and throughout the run.</summary>
/// <param name="Target">What the bags hold at dispatch plus the amount still needed.</param>
public readonly record struct GatherTarget(uint ItemId, Supply Supply, int Remaining, uint Target)
{
    /// <summary>Included in the displayed order quantity, but already gathered before this run.</summary>
    public int PreviouslyGathered { get; init; }
}

/// <summary>Items gathered of the total the run gathers, and the kinds of material complete.</summary>
public readonly record struct GatherProgress(int Got, int Total, int KindsDone, int Kinds)
{
    public float Fraction => Total > 0 ? Got / (float)Total : 1f;
}

/// <summary>One gathering stage. A confirmed craft moves ingredients from the bags into the used count.
/// A recipe that can use either quality must count both from the start.</summary>
internal sealed class GatherStock(Func<uint, int> gathered, Func<uint, int>? highQuality = null)
{
    private readonly Dictionary<uint, int> used = new();
    private readonly Dictionary<uint, int> startingHq = new();

    public int Used(uint itemId) => used.GetValueOrDefault(itemId);
    public int AtDispatch(uint itemId)
    {
        var hq = highQuality?.Invoke(itemId) ?? 0;
        if (hq > 0) startingHq[itemId] = hq;
        return gathered(itemId) + hq;
    }

    // Cleanup only handles NQ. Offset at most the HQ stock counted at dispatch.
    public int KeepNormal(GatherTarget t)
    {
        var held = startingHq.TryGetValue(t.ItemId, out var initial) ? Math.Min(initial, highQuality?.Invoke(t.ItemId) ?? 0) : 0;
        return Math.Max(0, (int)t.Target - Used(t.ItemId) - held);
    }

    public int Counted(uint itemId) => gathered(itemId) + (highQuality?.Invoke(itemId) ?? 0) + Used(itemId);

    public void Crafted(RecipeInfo recipe, IReadOnlyList<GatherTarget> targets)
    {
        foreach (var ing in recipe.Ingredients)
            if (targets.Any(t => t.ItemId == ing.ItemId))
                used[ing.ItemId] = Used(ing.ItemId) + ing.Amount;
    }
}

public static class GatherTargets
{
    /// <summary>Gathered by the run: nodes, fishing, and collectables gathered to be reduced.</summary>
    public static bool IsGatherSupply(Supply s) => s is Supply.Gather or Supply.GatherTimed or Supply.Fish or Supply.Reduce;

    /// <param name="bagCount">The same count the gathering worker will use to check progress.</param>
    public static List<GatherTarget> Build(Plan plan, Func<uint, int> bagCount)
        => plan.Lines
            .Where(l => IsGatherSupply(l.Supply) && (l.Remaining > 0 || l.TimedProgress > 0))
            .OrderBy(l => l.Supply == Supply.GatherTimed ? 1 : 0)
            .ThenBy(l => l.ItemId)
            .Select(l => new GatherTarget(l.ItemId, l.Supply, l.Remaining + l.TimedProgress, (uint)Math.Max(0, bagCount(l.ItemId) + l.Remaining))
                { PreviouslyGathered = l.TimedProgress })
            .ToList();

    /// <summary>Still to gather, including credit for ingredients used while waiting for a node.</summary>
    public static int Left(GatherTarget t, Func<uint, int> bagCount) => Math.Max(0, (int)t.Target - bagCount(t.ItemId));

    /// <summary>The gathering stage is done when every target has been met.</summary>
    public static bool AllDone(IEnumerable<GatherTarget> targets, Func<uint, int> bagCount)
        => targets.All(t => Left(t, bagCount) == 0);

    /// <summary>
    /// How far the gathering has come, counted in items rather than kinds ("6 of 159 gathered"), and how many kinds are complete.
    /// The Run page and the compact card both show this, so they always agree.
    /// </summary>
    public static GatherProgress Progress(IReadOnlyCollection<GatherTarget> targets, Func<GatherTarget, int> left)
    {
        int got = 0, total = 0, kindsDone = 0;
        foreach (var t in targets)
        {
            var l = left(t);
            total += t.Remaining;
            got += Math.Clamp(t.Remaining - l, 0, Math.Max(0, t.Remaining));
            if (l == 0) kindsDone++;
        }
        return new GatherProgress(got, total, kindsDone, targets.Count);
    }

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

    /// <summary>Only the fisher can get it: a fish, or something reduced from fish alone.</summary>
    /// <param name="reduceFor">Each collectable gathered to be reduced, and the target it is for.</param>
    public static bool NeedsFisher(GatherTarget target, IReadOnlyCollection<GatherTarget> work, IReadOnlyDictionary<uint, GatherTarget> reduceFor)
        => target.Supply == Supply.Fish || target.Supply == Supply.Reduce
            && work.Where(w => reduceFor.TryGetValue(w.ItemId, out var result) && result.ItemId == target.ItemId).All(w => w.Supply == Supply.Fish);

    /// <summary>What these gathered items are wanted for: a collectable gathered to be reduced stands for what it is reduced to.</summary>
    public static IReadOnlyCollection<uint> Results(IEnumerable<uint> gathered, IReadOnlyDictionary<uint, GatherTarget> reduceFor)
        => gathered.Select(id => reduceFor.TryGetValue(id, out var result) ? result.ItemId : id).Distinct().ToArray();

    /// <summary>What the failed items were wanted for and nothing else can bring: a reduction with another collectable still to be had isn't among them.</summary>
    /// <param name="reachable">Whether a worker can still get this target.</param>
    public static IReadOnlyCollection<uint> Lost(IReadOnlyCollection<uint> failed, IReadOnlyCollection<GatherTarget> work,
        IReadOnlyDictionary<uint, GatherTarget> reduceFor, Func<GatherTarget, bool> reachable)
        => Results(failed, reduceFor).Except(work.Where(w => !failed.Contains(w.ItemId) && reduceFor.ContainsKey(w.ItemId) && reachable(w))
            .Select(w => reduceFor[w.ItemId].ItemId)).ToArray();
}
