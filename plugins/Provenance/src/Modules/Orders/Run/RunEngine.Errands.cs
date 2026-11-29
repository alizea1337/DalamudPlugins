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

    /// <summary>Monster drops still needed, with spawn areas the combat job can handle and the character can reach.</summary>
    private List<HuntOrder> HuntOrders(out uint? noSpot)
    {
        noSpot = null;
        var catalog = core.Plans.Catalog!;
        var job = core.Config.Combat.ClassJob;
        var level = job == 0 ? 0 : GameState.JobLevel(job);
        var reach = new Dictionary<uint, bool>();
        var orders = new List<HuntOrder>();
        foreach (var line in ActivePlan.Lines.Where(l => l.Supply == Supply.Drop && l.Remaining > 0))
        {
            var spots = catalog.Mobs.For(line.ItemId)
                .Where(s => s.Level <= level + 2)
                .Where(s => reach.TryGetValue(s.TerritoryId, out var r) ? r : reach[s.TerritoryId] = Teleporter.CanReach(s.TerritoryId))
                .ToList();
            if (spots.Count == 0) { noSpot ??= line.ItemId; continue; }
            orders.Add(new HuntOrder(line.ItemId, line.Remaining, spots));
        }
        return orders;
    }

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

    /// <summary>
    /// Vendor purchases: for each item, a vendor under the price cap in a zone the character can
    /// teleport to, closest to an aetheryte; a vendor already on the route is reused when it sells it.
    /// </summary>
    private List<Purchase> Purchases()
    {
        var catalog = core.Plans.Catalog!;
        var cap = core.Config.Buying.VendorMaxPrice;
        var unlocked = Teleporter.Unlocked();
        var here = Services.ClientState.TerritoryType;
        float Score(VendorOffer o)
        {
            if (o.TerritoryId == here && Services.Objects.LocalPlayer is { } me)
                return System.Numerics.Vector2.Distance(new System.Numerics.Vector2(me.Position.X, me.Position.Z), o.Position) - 10000;
            var best = float.MaxValue;
            foreach (var d in unlocked.Where(d => d.TerritoryId == o.TerritoryId))
                if (Teleporter.Position(d.AetheryteId) is { } a)
                    best = Math.Min(best, System.Numerics.Vector2.Distance(new System.Numerics.Vector2(a.X, a.Z), o.Position));
            // Areas reached through the aethernet: a bit further than a direct teleport.
            return best == float.MaxValue ? 5000 : best;
        }

        var chosen = new List<Purchase>();
        var reachable = new Dictionary<uint, bool>();
        foreach (var line in ActivePlan.Lines.Where(l => l.Supply == Supply.Vendor && l.Remaining > 0))
        {
            var offers = catalog.Vendors.For(line.ItemId)
                .Where(o => cap == 0 || o.Price <= cap)
                .Where(o => reachable.TryGetValue(o.TerritoryId, out var r) ? r : reachable[o.TerritoryId] = Teleporter.CanReach(o.TerritoryId))
                .ToList();
            if (offers.Count == 0)
            {
                Add($"No vendor you can reach sells {catalog.ItemName(line.ItemId)}; get it yourself.", true);
                continue;
            }
            var onRoute = offers.FirstOrDefault(o => chosen.Any(c => c.Offer.NpcId == o.NpcId));
            var offer = onRoute ?? offers.OrderBy(Score).First();
            chosen.Add(new Purchase(line.ItemId, line.Remaining, offer));
        }
        return chosen;
    }
}
