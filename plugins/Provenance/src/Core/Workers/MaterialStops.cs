using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Planning;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Workers;

/// <summary>The places an order or expedition can obtain the materials in its plan.</summary>
internal static class MaterialStops
{
    /// <summary>Monster drops still needed, with spawn areas the combat job can handle and the character can reach.</summary>
    public static List<HuntOrder> Hunts(CoreContext core, Plan plan, Func<uint, int> bagCount, out uint? noSpot)
    {
        noSpot = null;
        var catalog = core.Plans.Catalog!;
        var job = core.Config.Combat.ClassJob;
        var level = job == 0 ? 0 : GameState.JobLevel(job);
        var reach = new Dictionary<uint, bool>();
        var orders = new List<HuntOrder>();
        foreach (var line in plan.Lines.Where(l => l.Supply == Supply.Drop && l.Remaining > 0))
        {
            var spots = catalog.Mobs.For(line.ItemId)
                .Where(s => s.Level <= level + 2)
                .Where(s => reach.TryGetValue(s.TerritoryId, out var r) ? r : reach[s.TerritoryId] = Teleporter.CanReach(s.TerritoryId))
                .ToList();
            if (spots.Count == 0) { noSpot ??= line.ItemId; continue; }
            orders.Add(new HuntOrder(line.ItemId, new Logic.Combat.HuntGoal(bagCount(line.ItemId), line.Remaining), spots));
        }
        return orders;
    }

    /// <summary>
    /// Vendor purchases: for each item, a vendor under the price cap in a zone the character can
    /// teleport to, closest to an aetheryte; a vendor already on the route is reused when it sells it.
    /// </summary>
    public static List<Purchase> Purchases(CoreContext core, Plan plan, Action<string, bool> log)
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
        foreach (var line in plan.Lines.Where(l => l.Supply == Supply.Vendor && l.Remaining > 0))
        {
            var offers = catalog.Vendors.For(line.ItemId)
                .Where(o => cap == 0 || o.Price <= cap)
                .Where(o => reachable.TryGetValue(o.TerritoryId, out var r) ? r : reachable[o.TerritoryId] = Teleporter.CanReach(o.TerritoryId))
                .ToList();
            if (offers.Count == 0)
            {
                log(L($"No vendor you can reach sells {catalog.ItemName(line.ItemId)}; get it yourself."), true);
                continue;
            }
            var onRoute = offers.FirstOrDefault(o => chosen.Any(c => c.Offer.NpcId == o.NpcId));
            var offer = onRoute ?? offers.OrderBy(Score).First();
            chosen.Add(new Purchase(line.ItemId, line.Remaining, offer));
        }
        return chosen;
    }
}
