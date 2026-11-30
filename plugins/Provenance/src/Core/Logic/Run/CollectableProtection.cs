using System.Collections.Generic;
using Provenance.Core.Logic.Orders;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Scrips;

namespace Provenance.Core.Logic.Run;

/// <summary>Collectables the current saved order and its scrip-earning plan still own, including stocked targets.</summary>
public static class CollectableProtection
{
    public static void AddOrder(HashSet<uint> keep, Order order, Plan plan, IReadOnlyList<ScripTask> scripTasks)
    {
        foreach (var line in order.Lines) keep.Add(line.ItemId);
        foreach (var line in plan.Lines)
            if (line.IsTarget) keep.Add(line.ItemId);
        foreach (var task in scripTasks) keep.Add(task.Option.ItemId);
    }
}
