using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Catalog;

namespace Provenance.Core.Logic.Planning;

/// <summary>Arrange whole recipe lines. Strict HQ units and the ordinary remainder never split during scheduling.</summary>
internal static class CraftSequence
{
    /// <summary>Keep each ordered product in place. Only its uninterrupted block of ordinary parts can change order.</summary>
    public static void GroupParts(List<PlanLine> steps)
    {
        var start = 0;
        for (var end = 0; end <= steps.Count; end++)
        {
            if (end < steps.Count && !steps[end].IsTarget && steps[end].RequiredHqCrafts == 0
                && steps[end].Recipe is { Expert: false, RequiredQuality: 0 }) continue;
            if (end - start >= 2)
            {
                var parts = steps.GetRange(start, end - start);
                var before = start > 0 ? steps[start - 1].Recipe?.Job : null;
                var after = end < steps.Count ? steps[end].Recipe?.Job : null;
                var grouped = ByJob(parts, [], before, after);
                if (Changes(grouped, before, after) < Changes(parts, before, after))
                    for (var i = 0; i < grouped.Count; i++) steps[start + i] = grouped[i];
            }
            start = end + 1;
        }
    }

    private static int Changes(List<PlanLine> items, Job? previous, Job? after)
    {
        var changes = 0;
        foreach (var line in items)
        {
            var job = line.Recipe!.Job;
            if (previous != null && previous != job) changes++;
            previous = job;
        }
        return after != null && previous != after ? changes + 1 : changes;
    }

    /// <summary>
    /// The crafts with those of one job together as far as their parts allow: ingredients still come before what needs them, and the recipes
    /// asked for keep their order within a job.
    /// </summary>
    /// <param name="steps">Ingredients before what needs them.</param>
    /// <param name="asked">The recipes asked for, in order.</param>
    public static List<PlanLine> ByJob(List<PlanLine> steps, IReadOnlyList<uint> asked, Job? before = null, Job? after = null)
    {
        // What each craft is made from, directly or through its parts.
        var parts = new Dictionary<uint, HashSet<uint>>();
        if (asked.Count != 0)
            foreach (var s in steps)
                parts[s.ItemId] = s.Recipe!.Ingredients.Where(i => i.ItemId != s.ItemId && parts.ContainsKey(i.ItemId))
                    .SelectMany(i => parts[i.ItemId].Append(i.ItemId)).ToHashSet();
        var rank = asked.Distinct().Select((id, at) => (id, at)).ToDictionary(r => r.id, r => r.at);
        var open = steps.ToList();
        var result = new List<PlanLine>(steps.Count);
        var items = open.Select(s => s.ItemId).ToHashSet();
        while (open.Count > 0)
        {
            var nextOfJob = asked.Count == 0 ? null : open.Where(s => s.IsTarget
                    && !open.Any(o => o.IsTarget && o.Recipe!.Job == s.Recipe!.Job && parts[s.ItemId].Contains(o.ItemId)))
                .OrderBy(s => rank[s.ItemId]).DistinctBy(s => s.Recipe!.Job).ToHashSet();
            var ready = open.Where(s => (!s.IsTarget || nextOfJob!.Contains(s))
                && !s.Recipe!.Ingredients.Any(i => i.ItemId != s.ItemId && items.Contains(i.ItemId))).ToList();
            var job = result.Count > 0 ? result[^1].Recipe!.Job : before;
            var next = ready.FirstOrDefault(s => s.Recipe!.Job == job)
                ?? ready.FirstOrDefault(s => s.Recipe!.Job != after) ?? ready.FirstOrDefault();
            if (next == null) return steps; // An inconsistent dependency graph must not change the supplied order.
            items.Remove(next.ItemId);
            result.Add(next);
            open.Remove(next);
        }
        return result;
    }
}
