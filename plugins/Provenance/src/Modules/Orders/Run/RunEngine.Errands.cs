using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Workers;

namespace Provenance.Modules.Orders.Run;

// The order run: the stops before gathering (retainers, vendors, monster drops) and what each has to do.
internal sealed partial class RunEngine
{
    private void StartRetainers()
    {
        var work = core.Config.Stock.Retainers ? RetainerWork() : new();
        if (work.Count == 0) { StartLearning(); return; }
        Stage = RunStage.Retainers;
        Headline = "Taking items from retainers";
        Retainers.Begin(work);
        Add($"Taking items from {work.Count} {(work.Count == 1 ? "retainer" : "retainers")}.", false);
    }

    private void StartVendors()
    {
        core.Plans.Invalidate();
        var purchases = Purchases();
        if (purchases.Count == 0) { StartHunt(); return; }
        Stage = RunStage.Vendors;
        Headline = "Buying from vendors";
        Shopper.Begin(purchases);
        var stops = purchases.Select(p => p.Offer.NpcId).Distinct().Count();
        Add($"Buying {purchases.Count} {(purchases.Count == 1 ? "item" : "items")} from {stops} {(stops == 1 ? "vendor" : "vendors")}.", false);
    }

    private List<HuntOrder> HuntOrders(out uint? noSpot) => MaterialStops.Hunts(core, ActivePlan, out noSpot);

    /// <summary>Monster drops after the vendors, before gathering.</summary>
    private void StartHunt()
    {
        var orders = HuntOrders(out _);
        if (orders.Count == 0) { StartGatherOrCraft(); return; }
        Stage = RunStage.Hunt;
        Headline = "Farming monster drops";
        Hunt.Begin(orders, core.Config.Combat.ClassJob);
        Add($"Farming {string.Join(", ", orders.Select(o => $"{o.Amount}× {core.Plans.Catalog!.ItemName(o.ItemId)}"))} as {Core.Logic.Character.ClassJobs.Abbreviation(core.Config.Combat.ClassJob)}.", false);
    }

    /// <summary>
    /// What to take from which retainer: for every item the plan counts as owned, the part that isn't
    /// in the bags or saddlebag, taken from the retainers that hold it (as last seen).
    /// </summary>
    private List<(ulong Retainer, string Name, List<(uint Item, int Amount)> Items)> RetainerWork()
    {
        var result = new Dictionary<ulong, (string Name, List<(uint, int)> Items)>();
        if (!Services.PlayerState.IsLoaded || RetainerCache.For(core.Config, Services.PlayerState.ContentId) is not { } retainers) return new();
        var onHand = Stock.OnHand(core.Config);
        foreach (var line in ActivePlan.Lines)
        {
            var need = Math.Min(line.Needed, line.FromStock) - onHand.GetValueOrDefault(line.ItemId);
            foreach (var (id, stock) in retainers.OrderByDescending(r => r.Value.Items.GetValueOrDefault(line.ItemId)))
            {
                if (need <= 0) break;
                var have = stock.Items.GetValueOrDefault(line.ItemId);
                if (have <= 0) continue;
                var take = Math.Min(have, need);
                if (!result.TryGetValue(id, out var entry)) result[id] = entry = (stock.Name, new List<(uint, int)>());
                entry.Items.Add((line.ItemId, take));
                need -= take;
            }
        }
        return result.Select(kv => (kv.Key, kv.Value.Name, kv.Value.Items)).ToList();
    }

    private List<Purchase> Purchases() => MaterialStops.Purchases(core, ActivePlan, Add);
}
