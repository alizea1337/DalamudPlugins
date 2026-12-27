using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Combat;
using Provenance.Core.Logic.Planning;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Workers;

/// <summary>The places an order or expedition can obtain the materials in its plan.</summary>
internal static class MaterialStops
{
    /// <summary>
    /// Monster drops still needed, with spawn areas the combat job can handle and the character can reach: by level (an area
    /// shared with another drop may come first), and all of a zone's areas before the next zone's.
    /// </summary>
    public static List<HuntOrder> Hunts(CoreContext core, Plan plan, Func<uint, int> bagCount, out uint? noSpot)
    {
        noSpot = null;
        var catalog = core.Plans.Catalog!;
        var job = core.Config.Combat.ClassJob;
        var level = job == 0 ? 0 : GameState.JobLevel(job);
        var reach = new Dictionary<uint, bool>();
        var orders = new List<DropRoute<MobSpot>>();
        foreach (var line in plan.Lines.Where(l => l.Supply == Supply.Drop && l.Remaining > 0))
        {
            var spots = catalog.Mobs.For(line.ItemId)
                .Where(s => s.Level <= level + 2)
                .Where(s => reach.TryGetValue(s.TerritoryId, out var r) ? r : reach[s.TerritoryId] = Teleporter.CanReach(s.TerritoryId))
                .ToList();
            if (spots.Count == 0) { noSpot ??= line.ItemId; continue; }
            orders.Add(new DropRoute<MobSpot>(line.ItemId, new HuntGoal(bagCount(line.ItemId), line.Remaining), spots));
        }
        return SharedDrops.Prefer(orders, spot => spot.TerritoryId, spot => spot.Level)
            .Select(route => new HuntOrder(route.Item, route.Goal, StopOrder.ByZone(route.Spots, spot => spot.TerritoryId))).ToList();
    }

    /// <summary>
    /// Vendor purchases: for each item, a vendor under the price cap in a zone the character can
    /// get to, closest by <see cref="StopOrder.Vendor"/>, in the preferred city when it sells the item (<see cref="ShopCities"/>);
    /// a vendor already on the route is reused when it sells it.
    /// Vendors that turned a shopper away (<paramref name="avoid"/>) are used only when no other sells the item.
    /// </summary>
    public static List<Purchase> Purchases(CoreContext core, Plan plan, Action<string, bool> log, IReadOnlySet<uint>? avoid = null)
    {
        var catalog = core.Plans.Catalog!;
        var choice = new VendorChoice(core);
        var chosen = new List<Purchase>();
        foreach (var line in plan.Lines.Where(l => l.Supply == Supply.Vendor && l.Remaining > 0))
        {
            var offers = choice.Offers(line.ItemId);
            if (offers.Count == 0)
            {
                log(L($"No vendor you can reach sells {catalog.ItemName(line.ItemId)}; get it yourself."), true);
                continue;
            }
            if (avoid is { Count: > 0 } && offers.Any(o => !avoid.Contains(o.NpcId))) offers = offers.Where(o => !avoid.Contains(o.NpcId)).ToList();
            var onRoute = offers.FirstOrDefault(o => chosen.Any(c => c.Offer.NpcId == o.NpcId));
            var offer = onRoute ?? choice.Best(offers)!;
            chosen.Add(new Purchase(line.ItemId, line.Remaining, offer));
        }
        return chosen;
    }

    /// <summary>The best vendor for an item other than the NPCs named (the same rules as <see cref="Purchases"/>); null when none.</summary>
    public static VendorOffer? OtherVendor(CoreContext core, uint itemId, IReadOnlySet<uint> leaveOut)
    {
        var choice = new VendorChoice(core);
        return choice.Best(choice.Offers(itemId).Where(o => !leaveOut.Contains(o.NpcId)).ToList());
    }

    /// <summary>The vendor the plan names for an item: the cheapest, in the preferred city when it sells it.</summary>
    public static VendorOffer? Named(CoreContext core, uint itemId)
        => ShopCities.Prefer(core.Plans.Catalog!.Vendors.For(itemId), core.Config.Navigation.ShopCity, o => o.TerritoryId, _ => false)
            .OrderBy(o => o.Price).FirstOrDefault();

    /// <summary>Which vendors can sell an item (under the price cap, in a zone the character can get to), and how far each is.</summary>
    private sealed class VendorChoice(CoreContext core)
    {
        private readonly uint cap = core.Config.Buying.VendorMaxPrice;
        private readonly List<Teleporter.Destination> unlocked = Teleporter.Unlocked();
        private readonly uint here = Services.ClientState.TerritoryType;
        private readonly Dictionary<uint, bool> reachable = new();
        private readonly Dictionary<uint, uint> cities = new();

        public List<VendorOffer> Offers(uint itemId) => core.Plans.Catalog!.Vendors.For(itemId)
            .Where(o => cap == 0 || o.Price <= cap)
            .Where(o => reachable.TryGetValue(o.TerritoryId, out var r) ? r : reachable[o.TerritoryId] = Teleporter.CanReach(o.TerritoryId))
            .ToList();

        public VendorOffer? Best(IReadOnlyCollection<VendorOffer> offers)
            => ShopCities.Prefer(offers, core.Config.Navigation.ShopCity, o => o.TerritoryId, Nearby).OrderBy(Score).FirstOrDefault();

        private bool Nearby(uint zone) => zone == here || City(zone) is var city and not 0 && city == City(here);

        private float Score(VendorOffer o)
        {
            float? fromMe = o.TerritoryId == here && Services.Objects.LocalPlayer is { } me
                ? System.Numerics.Vector2.Distance(new System.Numerics.Vector2(me.Position.X, me.Position.Z), o.Position) : null;
            float? best = null;
            foreach (var d in unlocked.Where(d => d.TerritoryId == o.TerritoryId))
                if (Teleporter.Position(d.AetheryteId) is { } a)
                    best = Math.Min(best ?? float.MaxValue, System.Numerics.Vector2.Distance(new System.Numerics.Vector2(a.X, a.Z), o.Position));
            return StopOrder.Vendor(fromMe, City(o.TerritoryId) is var city and not 0 && city == City(here), best);
        }

        /// <summary>The zone with the aetheryte of the city a zone belongs to (the zone itself when it has one); 0 when none leads there.</summary>
        private uint City(uint zone) => cities.TryGetValue(zone, out var city) ? city
            : cities[zone] = unlocked.Any(d => d.TerritoryId == zone && d.Estate == null) ? zone : Teleporter.AethernetRoute(zone)?.Main.TerritoryId ?? 0;
    }
}
