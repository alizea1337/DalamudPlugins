using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Scrips;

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

    /// <summary>A failed bell visit blocks outstanding withdrawals. A completed visit with fewer items
    /// than expected can use other sources. In either case check the remaining recipes together with
    /// the actual delivery, keeping the batch's starting inventory and completed syntheses.</summary>
    internal static Result AfterDelivery(IReadOnlyList<RecipeInfo> recipes, RecipeStock stock,
        IReadOnlyDictionary<uint, int> bags, Prepare prepare, Func<uint, string>? failedWithdrawal = null)
    {
        Result? visit = null;
        if (failedWithdrawal != null)
        {
            visit = Settle(recipes, selected =>
            {
                var plan = prepare(selected).Plan;
                return (plan, plan.Lines.Where(l => stock.WithdrawalMissing(l, bags))
                    .Select(l => (l.ItemId, failedWithdrawal(l.ItemId))).ToList());
            }, withdrawals: true);
        }
        stock.Refresh(bags, afterRetainers: true);
        if (visit?.Failure != null) return visit;
        var result = Settle(visit?.Kept ?? recipes, prepare);
        return visit == null ? result : result with { LeftOut = visit.LeftOut.Concat(result.LeftOut).ToDictionary() };
    }

    /// <summary>The round's ingredients belong to collectables, not directly to log recipes.
    /// Trace a short delivery to the currency each affected collectable would have earned.</summary>
    internal static IReadOnlyDictionary<uint, uint> MissingScripMaterials(Plan round, IReadOnlyList<ScripTask> tasks,
        RecipeStock stock, IReadOnlyDictionary<uint, int> bags)
    {
        var missing = new Dictionary<uint, uint>();
        foreach (var line in round.Lines.Where(l => stock.WithdrawalMissing(l, bags)))
        {
            var targets = TargetsNeeding(round, [line.ItemId]);
            foreach (var task in tasks)
                if (targets.Contains(task.Option.ItemId)) missing.TryAdd(task.Option.Currency, line.ItemId);
        }
        return missing;
    }

    internal static IEnumerable<(uint Item, uint Ingredient)> BlockedExchanges(IEnumerable<ScripCost> costs,
        IReadOnlyDictionary<uint, uint> missing, Func<uint, int> buyNow)
    {
        foreach (var cost in costs)
            if (missing.TryGetValue(cost.Currency, out var item) && cost.Amount > buyNow(cost.ItemId))
                yield return (cost.ItemId, item);
    }

    /// <summary>A failed purchase or hunt only blocks recipes that still need more of the failed item.</summary>
    public static IReadOnlyCollection<uint> StillShort(IReadOnlyList<RecipeInfo> recipes, IReadOnlyCollection<uint> items,
        string reason, Func<IReadOnlyList<RecipeInfo>, Plan> make)
        => Settle(recipes, selected =>
        {
            var plan = make(selected);
            return (plan, items.Where(id => plan[id] is { Remaining: > 0 }).Select(id => (id, reason)).ToList());
        }).LeftOut.Keys.ToArray();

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
    /// Prepares the batch, keeping the first recipes that fit when several compete for a limited material.
    /// Each pass removes at least one recipe. The last successful preparation is the one the run will start.
    /// </summary>
    public static Result Settle(IReadOnlyList<RecipeInfo> recipes, Prepare prepare, bool withdrawals = false)
    {
        var kept = recipes.ToList();
        var leftOut = new Dictionary<uint, string>();
        while (true)
        {
            var (plan, blocks) = prepare(kept);
            if (blocks.Count == 0) return new Result(kept, leftOut, plan, null);
            // A missing extra ingot affects its consumers. The log recipe that makes the first
            // ingot can still supply one of them, even if it comes last in the batch.
            var problems = blocks.Select(b => (Users: TargetsNeeding(plan, [b.ItemId])
                .Where(id => !withdrawals || id != b.ItemId).ToList(), b.Reason)).ToList();
            if (problems.Any(p => p.Users.Count == 0)) return new Result([], leftOut, null, blocks[0].Reason);

            // A shared shortage need not block every user. Try each against the stock left by earlier
            // entries, including any parts they make. At most one trial per entry in this small batch.
            // Even an unaffected entry later in the list can supply a part by a different recipe.
            var accepted = kept.Where(r => problems.All(p => !p.Users.Contains(r.ItemId))).ToList();
            foreach (var recipe in kept)
            {
                var problem = problems.FirstOrDefault(p => p.Users.Contains(recipe.ItemId));
                if (problem.Users == null) continue;
                if (problem.Users.Count == 1) { leftOut[recipe.RecipeId] = problem.Reason; continue; }
                var trial = prepare([.. accepted, recipe]);
                if (trial.Blocks.Count == 0) accepted.Add(recipe);
                else leftOut[recipe.RecipeId] = trial.Blocks[0].Reason;
            }
            if (kept.RemoveAll(r => leftOut.ContainsKey(r.RecipeId)) == 0 || kept.Count == 0)
                return new Result([], leftOut, null, blocks[0].Reason);
        }
    }
}
