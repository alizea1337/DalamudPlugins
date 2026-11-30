using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Orders;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Run;
using Provenance.Core.Logic.Scrips;
using Provenance.Modules.GrandCompany.Logic;
using Xunit;
using static Provenance.Tests.FakeCatalog;

namespace Provenance.Tests;

public class CompanyFieldWorkTests
{
    [Fact]
    public void One_missing_gearset_leaves_the_other_job_free_to_finish_its_remaining_units()
    {
        var retries = new CompanySourceRetries();
        var requests = new[] { new CompanyRequest(17, Log, 10, false, 1, 1), new CompanyRequest(16, Ore, 10, false, 1, 1) };
        var bags = new Dictionary<uint, int> { [Ore] = 4 };
        var blocked = new HashSet<uint>();
        List<GatherTarget> Next()
        {
            var plan = CompanyMaterials.Build(requests, new FakeCatalog(), bags, new PlannerOptions(),
                unavailable: l => blocked.Contains(l.ItemId) ? "No gearset." : null).Plan;
            return retries.Select(GatherTargets.Build(plan, id => bags.GetValueOrDefault(id)), t => t.ItemId);
        }

        var batch = Next();
        Assert.Equal(2, batch.Count);
        bags[Ore] += 2; // The miner made progress before the botanist stopped the batch.
        Assert.False(retries.BlockAfterFailure(Log, batch.Count));
        Assert.False(retries.BlockAfterFailure(Ore, batch.Count));
        Assert.Equal(Log, Assert.Single(Next()).ItemId);
        Assert.True(retries.BlockAfterFailure(Log, 1));
        blocked.Add(Log);
        var miner = Assert.Single(Next());
        Assert.Equal(Ore, miner.ItemId);
        Assert.Equal(4, miner.Remaining);
    }

    [Fact]
    public void Saved_collectables_and_scrips_are_excluded_from_forced_reduction_even_after_the_order_changes()
    {
        var catalog = new FakeCatalog();
        catalog.SetReducedFrom(Mystery, Log, Ore, TimedLog);
        var order = new Order();
        order.Add(Log, 1);
        var target = new Order();
        target.Add(Ore, 1);
        var plan = Planner.Build(target, catalog, new Dictionary<uint, int>(), new PlannerOptions());
        var task = new ScripTask(new CollectableOption(Fish, 18, 1, 1, 1, 1, 1, 1, 1, 1, 1, false), 1, 1);
        var protection = new HashSet<uint> { Trout };
        void ReadCurrentOrder() => CollectableProtection.AddOrder(protection, order, plan, [task]);
        List<uint> Sources()
        {
            var reductions = new Dictionary<uint, GatherTarget>();
            return GatherTargets.ExpandReductions([new(Mystery, Supply.Reduce, 2, 2)], catalog, true, reductions, protection)
                .Select(t => t.ItemId).ToList();
        }

        ReadCurrentOrder();
        Assert.True(protection.SetEquals([Trout, Log, Ore, Fish]));
        Assert.Equal(new[] { TimedLog }, Sources());
        order.Add(TimedLog, 1);
        ReadCurrentOrder();
        Assert.Empty(Sources());
    }

    [Fact]
    public void The_fisher_can_cast_the_last_exchange_bait_even_if_the_estimate_costs_more_than_the_purse()
    {
        var catalog = new FakeCatalog();
        catalog.SetSources(BruteLeech, new(Obtain.Exchange, 0));
        var requests = new[] { new CompanyRequest(18, Trout, 3, false, 1, 1) };
        var bags = new Dictionary<uint, int> { [BruteLeech] = 1 };
        var affordable = 0;
        var restocks = new CompanyBaitRestocks();
        CompanyMaterials Plan()
        {
            var options = new PlannerOptions { FishBaits = _ => [(BruteLeech, 4)], BuyExchange = (_, _) => new(false, "More scrips needed") };
            options = restocks.ForPlan(options, id => id == BruteLeech ? (affordable, "Scrip Exchange") : null, id => bags.GetValueOrDefault(id));
            return CompanyMaterials.Build(requests, catalog, bags, options);
        }

        var firstCast = Plan();
        Assert.Empty(firstCast.Skipped);
        Assert.Equal(0, restocks.ToBuy(BruteLeech, firstCast.Plan[BruteLeech]!.Remaining, bags[BruteLeech], affordable));
        bags.Clear();
        affordable = 3;
        restocks.Request(BruteLeech);
        var nextTrip = Plan();
        Assert.Empty(nextTrip.Skipped);
        Assert.True(nextTrip.Plan[BruteLeech]!.WillBuy);
        Assert.True(CompanyBaitRestocks.IsExchangeBait(nextTrip.Plan[BruteLeech]!));
        Assert.Equal(3, restocks.ToBuy(BruteLeech, nextTrip.Plan[BruteLeech]!.Remaining, 0, affordable));
        affordable = 0;
        Assert.Contains(Trout, Plan().Skipped.Keys);
    }

    [Fact]
    public void Exchange_bait_uses_stock_then_buys_only_affordable_casts_and_limits_return_trips()
    {
        const uint exchangeBait = BruteLeech;
        var bait = new CompanyBaitRestocks();
        Assert.Equal(0, bait.ToBuy(exchangeBait, estimated: 12, inBags: 2, affordable: 4));
        Assert.Equal(4, bait.ToBuy(exchangeBait, estimated: 12, inBags: 0, affordable: 4));
        Assert.False(bait.CanRequest(exchangeBait, affordable: 0));
        for (var trip = 0; trip < 3; trip++)
        {
            Assert.True(bait.CanRequest(exchangeBait, affordable: 4));
            bait.Request(exchangeBait);
            Assert.Equal(4, bait.ToBuy(exchangeBait, estimated: 12, inBags: 0, affordable: 4));
            bait.FinishRequest();
        }
        Assert.False(bait.CanRequest(exchangeBait, affordable: 4));
        Assert.Equal(0, bait.ToBuy(exchangeBait, estimated: 12, inBags: 0, affordable: 4));
        Assert.True(bait.CanRequest(Lugworm, affordable: 1));
    }
}
