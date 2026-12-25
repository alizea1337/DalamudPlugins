using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Orders;
using Provenance.Core.Logic.Planning;

namespace Provenance.Modules.Orders.Logic;

/// <summary>Original requests remain separate for progress and for splitting the plan again.</summary>
public sealed class PreparedOrders
{
    public List<Order> Originals { get; set; } = new();
    public Order Combined { get; set; } = new();
    public HashSet<uint> HqOnly { get; set; } = new();

    public bool Matches(Order order) => Originals is { Count: > 1 } && Combined?.Lines != null
        && Combined.PreparationId != null && Combined.PreparationId == order.PreparationId && QueuePrep.SameLines(Combined, order);

    // Splitting puts the original lines back into the editor. A checkpoint needs its own copies.
    internal PreparedOrders Copy() => new()
    {
        Combined = QueuePrep.Copy(Combined),
        Originals = Originals.Select(QueuePrep.Copy).ToList(),
        HqOnly = new(HqOnly),
    };

    public Order? Undo(Order current, OrderQueue queue)
    {
        if (queue.Prepared != this || !Matches(current) || current.Lines.Any(l => l.Done || l.TimedGathered is { Count: > 0 })) return null;
        queue.Pending.InsertRange(0, Originals.Skip(1));
        queue.Prepared = null;
        return Originals[0];
    }

    /// <summary>Show net gains in queue order. Never credit the same output to two favourites.</summary>
    public IReadOnlyList<(long Have, long Want)> Progress(Func<uint, bool, int> gained, Order? current = null, ulong character = 0)
    {
        var left = new Dictionary<uint, int>();
        var result = new List<(long, long)>();
        foreach (var order in Originals)
        {
            long have = 0, want = 0;
            foreach (var line in order.Lines)
            {
                if (!left.TryGetValue(line.ItemId, out var available))
                {
                    // Saved gathering slot credit already includes this run. Never add it to bag gains.
                    var slots = current?.Lines.FirstOrDefault(l => l.ItemId == line.ItemId)?.TimedGathered;
                    available = slots != null && character != 0 ? slots.GetValueOrDefault(character)
                        : Math.Max(0, gained(line.ItemId, HqOnly.Contains(line.ItemId)));
                }
                var taken = Math.Min(available, line.Quantity);
                have += taken;
                want += line.Quantity;
                left[line.ItemId] = available - taken;
            }
            result.Add((have, want));
        }
        return result;
    }
}

internal sealed record SharedMaterial(uint Item, int Remaining, Supply Source);

/// <summary>Try only the next order. The normal planner reserves stock, prices and yields once for the combined run.</summary>
internal sealed record QueuePrep(Order Current, Order Next, Order Combined, IReadOnlyList<SharedMaterial> Shared, HashSet<uint> HqOnly)
{
    internal static bool Same(Order a, Order b) => a.Name == b.Name && a.PreparationId == b.PreparationId && SameLines(a, b);

    internal static bool SameLines(Order a, Order b) => a.Lines.Count == b.Lines.Count
        && a.Lines.Zip(b.Lines).All(p => p.First.Quantity == p.Second.Quantity && Compatible(p.First, p.Second));

    private static bool Compatible(OrderLine a, OrderLine b)
        => a.ItemId == b.ItemId && a.Mode == b.Mode && a.RecipeId == b.RecipeId && a.Source == b.Source && a.Hq == b.Hq;

    /// <summary>The same order, with what is done on it still done.</summary>
    internal static Order Copy(Order order)
    {
        var lines = Favourites.CopyLines(order.Lines);
        foreach (var (copy, line) in lines.Zip(order.Lines.Where(l => l.Quantity > 0))) copy.Done = line.Done;
        return new() { Name = order.Name, PreparationId = order.PreparationId, Lines = lines };
    }

    public static QueuePrep? Preview(Order current, OrderQueue queue, bool countFinished, Func<Order, Plan> build)
    {
        if (countFinished || current.IsEmpty || queue.Pending.FirstOrDefault() is not { IsEmpty: false } next) return null;
        var lines = current.Lines.Concat(next.Lines).ToList();
        if (lines.Any(l => l.ItemId == 0 || l.Done || l.TimedGathered is { Count: > 0 } || l.Mode != OrderMode.MakeMore || l.Quantity <= 0)) return null;
        foreach (var group in lines.GroupBy(l => l.ItemId))
            if (group.Sum(l => (long)l.Quantity) > 9999 || !group.All(l => Compatible(group.First(), l))) return null;

        var together = new Order { Name = current.Name + " + " + next.Name, PreparationId = Guid.NewGuid().ToString("N") };
        together.Merge(lines);
        var plan = build(together);
        if (!Safe(plan)) return null;
        // An ordered output must not also be consumed by another recipe. Check the full tree, even if stock covers it.
        var targets = together.Lines.Select(l => l.ItemId).ToHashSet();
        bool ConsumesTarget(PlanTreeNode node) => node.Children.Any(c => targets.Contains(c.ItemId) || ConsumesTarget(c));
        if (plan.Tree.Any(ConsumesTarget)) return null;
        var first = build(current);
        var second = build(next);
        if (!Safe(first) || !Safe(second)) return null;
        // Combining must not change an existing recipe or how its materials are obtained.
        if (first.Lines.Concat(second.Lines).Any(l => l.Remaining > 0 && (plan[l.ItemId] is not { } p
            || p.Supply != l.Supply || p.Recipe?.RecipeId != l.Recipe?.RecipeId))) return null;
        var shared = plan.Lines.Where(l => l.Remaining > 0 && first[l.ItemId]?.Needed > 0 && second[l.ItemId]?.Needed > 0)
            .Select(l => new SharedMaterial(l.ItemId, l.Remaining, l.Supply)).OrderBy(l => l.Item).ToList();
        if (shared.Count == 0) return null;
        return new(Copy(current), Copy(next), together, shared, plan.Lines.Where(l => l.HqTarget > 0).Select(l => l.ItemId).ToHashSet());
    }

    private static bool Safe(Plan plan) => plan.CanStart && plan.Lines.All(l => l.TimedProgress == 0 && l.PreferenceWhyNot == null
        && l.Supply is not (Supply.Exchange or Supply.Learn or Supply.Reduce) && l.MissingBait == 0);

    public Order? Apply(Order current, OrderQueue queue)
    {
        if (!Same(Current, current) || queue.Pending.FirstOrDefault() is not { } next || !Same(Next, next)
            || current.Lines.Concat(next.Lines).Any(l => l.TimedGathered is { Count: > 0 })) return null;
        var original = queue.Prepared is { } previous && previous.Matches(current)
            ? previous.Originals.Select(Copy).ToList() : [Copy(current)];
        original.Add(Copy(next));
        queue.Prepared = new PreparedOrders { Originals = original, Combined = Copy(Combined), HqOnly = HqOnly };
        queue.Pending.RemoveAt(0);
        return Copy(Combined);
    }
}
