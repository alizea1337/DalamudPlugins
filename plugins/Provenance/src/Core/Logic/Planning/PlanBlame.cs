using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Catalog;

namespace Provenance.Core.Logic.Planning;

/// <summary>
/// Which crafting-log entries of a batch a problem belongs to, so one entry that can't go (a material no one sells, a
/// craft the gear can't start) is left out and the rest of the batch still goes.
/// </summary>
public static class PlanBlame
{
    /// <summary>Plans these recipes together and says what stops the plan: each problem's item (0: none) and reason.</summary>
    public delegate (Plan Plan, IReadOnlyList<(uint ItemId, string Reason)> Blocks) Prepare(IReadOnlyList<RecipeInfo> recipes);

    /// <param name="Kept">The recipes that go, in the order given.</param>
    /// <param name="LeftOut">Recipe id → why it was left out.</param>
    /// <param name="Plan">The plan for <paramref name="Kept"/>; null when nothing goes.</param>
    /// <param name="Failure">Why nothing goes: every entry was left out, or a problem belongs to no entry.</param>
    public sealed record Result(IReadOnlyList<RecipeInfo> Kept, IReadOnlyDictionary<uint, string> LeftOut, Plan? Plan, string? Failure);

    /// <summary>The ordered items whose material tree uses any of these items (or that are one), in the plan's order.</summary>
    public static IReadOnlyList<uint> TargetsNeeding(Plan plan, IEnumerable<uint> items)
    {
        var found = new HashSet<uint>();
        foreach (var item in items)
        {
            if (item == 0) continue;
            found.UnionWith(plan.TargetsNeeding(item));
            // Books and bait sit beside the tree: they say themselves which items need them.
            if (plan[item] is { } line)
                foreach (var user in line.NeededFor) found.UnionWith(plan.TargetsNeeding(user));
        }
        return plan.Tree.Select(n => n.ItemId).Where(found.Contains).Distinct().ToList();
    }

    /// <summary>
    /// The recipes of a running batch that a problem with these items belongs to (a vendor that turned the run away, in
    /// the order given): the ones whose material tree uses one of them. Empty when none does.
    /// </summary>
    public static IReadOnlyList<uint> RecipesNeeding(Plan plan, IEnumerable<RecipeInfo> recipes, IEnumerable<uint> items)
    {
        var needing = TargetsNeeding(plan, items).ToHashSet();
        return recipes.Where(r => needing.Contains(r.ItemId)).Select(r => r.RecipeId).ToList();
    }

    /// <summary>
    /// A problem with fishing as a whole (no Fisher gearset): it belongs to the fish the plan still catches, so only the
    /// entries that need them are left out. Without such fish it belongs to no entry (item 0).
    /// </summary>
    public static IEnumerable<(uint ItemId, string Reason)> ForFishing(Plan plan, string reason)
    {
        var fish = plan.Lines.Where(l => l.Supply == Supply.Fish && l.Remaining > 0).Select(l => l.ItemId).ToList();
        return fish.Count > 0 ? fish.Select(id => (id, reason)) : [(0u, reason)];
    }

    /// <summary>
    /// Prepares the batch, leaving out every entry a problem belongs to and preparing the rest again, until the plan
    /// can start. Each pass leaves out at least one entry, so it ends. Fails when every entry is left out or a problem
    /// belongs to no entry (the first problem is the reason).
    /// </summary>
    public static Result Settle(IReadOnlyList<RecipeInfo> recipes, Prepare prepare)
    {
        var kept = recipes.ToList();
        var leftOut = new Dictionary<uint, string>();
        while (true)
        {
            var (plan, blocks) = prepare(kept);
            if (blocks.Count == 0) return new Result(kept, leftOut, plan, null);
            var blamed = new List<RecipeInfo>();
            foreach (var recipe in kept)
                if (blocks.FirstOrDefault(b => TargetsNeeding(plan, [b.ItemId]).Contains(recipe.ItemId)) is { Reason: { } why })
                {
                    blamed.Add(recipe);
                    leftOut[recipe.RecipeId] = why;
                }
            if (blamed.Count == 0 || blamed.Count == kept.Count) return new Result([], leftOut, null, blocks[0].Reason);
            kept.RemoveAll(blamed.Contains);
        }
    }
}
