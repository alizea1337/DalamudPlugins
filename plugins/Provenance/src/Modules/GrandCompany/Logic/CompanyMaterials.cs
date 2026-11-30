using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Orders;
using Provenance.Core.Logic.Planning;

namespace Provenance.Modules.GrandCompany.Logic;

/// <summary>The officer takes existing stock of either quality. Set a quality goal only for the crafts still needed.</summary>
internal sealed record CompanyMaterials(Plan Plan, IReadOnlyDictionary<uint, string> Skipped, IReadOnlySet<uint> NormalTargets)
{
    /// <summary>Ingredients a recipe can consume while leaving the officer a full stack of a single quality.</summary>
    public static (int Nq, int Hq) Spare(CompanyStock stock, int requested, bool canCraftHq)
    {
        var normal = stock.Ingredients(false);
        var high = stock.Ingredients(true);
        return PreferHq(stock, requested, canCraftHq)
            ? (normal, Math.Min(high, Math.Max(0, stock.LargestHighStack - requested)))
            : (Math.Min(normal, Math.Max(0, stock.LargestNormalStack - requested)), high);
    }

    private static bool PreferHq(CompanyStock stock, int requested, bool canCraftHq)
        => stock.LargestHighStack >= requested && stock.LargestNormalStack < requested ||
           canCraftHq && (stock.LargestHighStack >= requested || stock.LargestHighStack >= stock.LargestNormalStack);

    public static CompanyMaterials Build(IReadOnlyList<CompanyRequest> requests, IGameCatalog catalog,
        IReadOnlyDictionary<uint, int> bags, PlannerOptions options,
        Func<uint, CompanyStock>? deliverable = null, Func<PlanLine, string?>? unavailable = null)
    {
        var order = new Order();
        var stock = new Dictionary<uint, int>(bags);
        var skipped = new Dictionary<uint, string>();
        var targetStock = new Dictionary<uint, int>();
        var normalTargets = new HashSet<uint>();
        foreach (var group in requests.GroupBy(r => r.ItemId))
        {
            var id = group.Key;
            var quantity = group.Sum(r => r.Quantity);
            var makeHq = group.Any(r => ClassJobs.IsCrafter(r.JobId)) &&
                catalog.RecipesFor(id).Any(r => r.CanHq && options.RecipeBlocker?.Invoke(r) == null);
            if (deliverable != null)
            {
                var safe = deliverable(id);
                // A daily needs one stack. Top up the quality the character can produce even if the other
                // quality would bring the combined count above the request. Both qualities can be ingredients.
                var useHq = PreferHq(safe, quantity, makeHq);
                targetStock[id] = useHq ? safe.LargestHighStack : safe.LargestNormalStack;
                // The recipe window selects a quality, not a bag slot. It may draw from the largest stack first.
                var spare = Spare(safe, quantity, makeHq);
                stock[id] = Math.Min(quantity, targetStock[id]) + spare.Nq + spare.Hq;
                makeHq &= useHq;
            }
            if (!makeHq) normalTargets.Add(id);
            order.Add(id, quantity, hq: makeHq);
        }

        var policy = options with { CountOwnedTargets = true, HqOwned = null,
            OwnedForTarget = deliverable == null ? null : id => targetStock.GetValueOrDefault(id) };
        while (!order.IsEmpty)
        {
            var plan = Planner.Build(order, catalog, stock, policy);
            var blocked = plan.Lines.Select(line => (Line: line, Why: Why(line))).FirstOrDefault(x => x.Why != null);
            if (blocked.Why == null) return new(plan, skipped, normalTargets);

            var source = blocked.Line;
            var users = plan.TargetsNeeding(source.ItemId).Concat(source.NeededFor.SelectMany(plan.TargetsNeeding)).ToHashSet();
            // If two requests compete for the same stock, leave one out and try the others with what remains.
            // A target that has already been acquired keeps its share even when another row is blocked.
            var affected = order.Lines.Where(l => users.Contains(l.ItemId)).Reverse().ToList();
            if (affected.Count == 0) affected.AddRange(order.Lines);
            var remove = affected.FirstOrDefault(l =>
                Planner.Build(new Order { Lines = [l] }, catalog, stock, policy)[source.ItemId] is { } own && Why(own) != null)
                ?? affected[0];
            order.Lines.Remove(remove);
            stock[remove.ItemId] = Math.Max(0, stock.GetValueOrDefault(remove.ItemId) - remove.Quantity);
            skipped[remove.ItemId] = blocked.Why;
        }
        return new(Plan.Empty, skipped, normalTargets);

        string? Why(PlanLine line)
        {
            if (line.Remaining <= 0 && line.MissingBait == 0 && line.Supply != Supply.Learn) return null;
            if (!line.WillBuy && line.ManualReason != null) return $"{catalog.ItemName(line.ItemId)}: {line.ManualReason}.";
            return unavailable?.Invoke(line);
        }
    }
}
