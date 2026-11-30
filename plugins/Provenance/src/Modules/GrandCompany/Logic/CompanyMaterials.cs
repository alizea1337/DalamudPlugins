using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Orders;
using Provenance.Core.Logic.Planning;

namespace Provenance.Modules.GrandCompany.Logic;

/// <summary>The officer takes existing stock of either quality. Set a quality goal only for the crafts still needed.</summary>
public sealed record CompanyMaterials(Plan Plan, IReadOnlyDictionary<uint, string> Skipped)
{
    public static CompanyMaterials Build(IReadOnlyList<CompanyRequest> requests, IGameCatalog catalog,
        IReadOnlyDictionary<uint, int> bags, PlannerOptions options,
        Func<uint, (int Nq, int Hq, int Largest)>? deliverable = null, Func<PlanLine, string?>? unavailable = null)
    {
        var order = new Order();
        var stock = new Dictionary<uint, int>(bags);
        var skipped = new Dictionary<uint, string>();
        foreach (var group in requests.GroupBy(r => r.ItemId))
        {
            var id = group.Key;
            var quantity = group.Sum(r => r.Quantity);
            var makeHq = group.Any(r => ClassJobs.IsCrafter(r.JobId));
            if (deliverable != null)
            {
                var (nq, hq, largest) = deliverable(id);
                var total = nq + hq;
                // Each mission needs one ordinary stack of one quality. Leave split stock for the officer,
                // allowing other recipes to use any surplus beyond the full quantity requested.
                if (group.Any(r => largest < r.Quantity && total >= r.Quantity))
                {
                    stock[id] = Math.Max(0, total - quantity);
                    skipped[id] = $"{catalog.ItemName(id)} needs one stack of the same quality for hand-in.";
                    continue;
                }
                // A partial stack saves work when the new crafts match its quality. Gathering produces NQ.
                makeHq = makeHq && hq >= nq;
                stock[id] = largest >= group.Max(r => r.Quantity) ? total : makeHq ? hq : nq;
            }
            order.Add(id, quantity, hq: makeHq);
        }

        var policy = options with { CountOwnedTargets = true, HqOwned = null };
        while (!order.IsEmpty)
        {
            var plan = Planner.Build(order, catalog, stock, policy);
            var blocked = plan.Lines.Select(line => (Line: line, Why: Why(line))).FirstOrDefault(x => x.Why != null);
            if (blocked.Why == null) return new(plan, skipped);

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
        return new(Plan.Empty, skipped);

        string? Why(PlanLine line)
        {
            if (line.Remaining <= 0 && line.MissingBait == 0 && line.Supply != Supply.Learn) return null;
            if (!line.WillBuy && line.ManualReason != null) return $"{catalog.ItemName(line.ItemId)}: {line.ManualReason}.";
            return unavailable?.Invoke(line);
        }
    }
}
