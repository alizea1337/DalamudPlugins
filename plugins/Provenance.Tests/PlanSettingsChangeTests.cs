using System.Collections.Generic;
using Provenance.Core.Logic.Orders;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Scrips;
using Xunit;
using static Provenance.Tests.FakeCatalog;

namespace Provenance.Tests;

/// <summary>
/// A tester's report: an order planned with "Count ordered items I already have" on kept its amounts after the option
/// was switched off, and a paused run resumed with the old numbers. These pin what the plan service and a resumed run
/// go by: the planning settings as a value that is seen to change, the amounts they give, and what a run that plans
/// again mid-way keeps.
/// </summary>
public class PlanSettingsChangeTests
{
    private static readonly FakeCatalog Catalog = new();

    private static PlanningSettings Settings(bool countOwned = true, uint vendorCap = 2000) => new(
        StockInventory: true, StockSaddlebag: true, StockRetainers: true, CountFinishedItems: countOwned,
        PreferVendor: true, VendorMaxPrice: vendorCap, FishForReduction: true, BuyBait: true, SpareBait: 10,
        VersatileLureFallback: true, EarnScrips: true);

    private static Order Bows(int quantity)
    {
        var order = new Order();
        order.Add(Bow, quantity, hq: false);
        return order;
    }

    [Fact]
    public void Switching_count_owned_off_gives_the_whole_order_again()
    {
        var owned = new Dictionary<uint, int> { [Bow] = 3 };
        var on = Planner.Build(Bows(4), Catalog, owned, Settings(countOwned: true).ApplyTo(new PlannerOptions()));
        var off = Planner.Build(Bows(4), Catalog, owned, Settings(countOwned: false).ApplyTo(new PlannerOptions()));
        Assert.Equal(1, on[Bow]!.Crafts);
        Assert.Equal(4, off[Bow]!.Crafts);
    }

    [Fact]
    public void The_vendor_settings_reach_the_planner()
    {
        var options = Settings(vendorCap: 150).ApplyTo(new PlannerOptions { PreferVendor = false });
        Assert.Equal(150u, options.VendorMaxPrice);
        Assert.True(options.PreferVendor);
    }

    [Fact]
    public void A_planning_setting_change_is_seen_once_and_counts_a_new_revision()
    {
        var watch = new PlanningSettingsWatch();
        Assert.False(watch.Changed(Settings()));          // the first look is no change
        Assert.False(watch.Changed(Settings()));
        Assert.True(watch.Changed(Settings(countOwned: false)));
        Assert.False(watch.Changed(Settings(countOwned: false)));
        Assert.True(watch.Changed(Settings(countOwned: false, vendorCap: 0)));
        Assert.Equal(2, watch.Revision);
    }

    [Fact]
    public void Planning_again_mid_run_with_count_owned_off_keeps_what_the_run_already_made()
    {
        // 3 bows in the bags when the run began, 2 crafted since: with the option off, 4 more than the 3 means 2 to go.
        var owned = new Dictionary<uint, int> { [Bow] = 5 };
        var options = new PlannerOptions { CountOwnedTargets = false, TargetOwnedAtStart = (id, _) => id == Bow ? 3 : 0 };
        Assert.Equal(2, Planner.Build(Bows(4), Catalog, owned, options)[Bow]!.Crafts);
        // Without a run behind it the order still starts in full on top of the bags.
        Assert.Equal(4, Planner.Build(Bows(4), Catalog, owned, new PlannerOptions())[Bow]!.Crafts);
    }

    [Fact]
    public void Planning_again_mid_run_counts_high_quality_lines_by_their_high_quality_ones()
    {
        var order = new Order();
        order.Add(Bow, 4, hq: true);
        var owned = new Dictionary<uint, int> { [Bow] = 9 };
        var hq = new Dictionary<uint, int> { [Bow] = 4 };
        // 1 HQ bow at the start, 3 HQ ones made since; the NQ ones never count for an HQ line.
        var options = new PlannerOptions
        {
            HqOwned = id => hq.GetValueOrDefault(id),
            TargetOwnedAtStart = (id, hqOnly) => id != Bow ? 0 : hqOnly ? 1 : 2,
        };
        Assert.Equal(1, Planner.Build(order, Catalog, owned, options)[Bow]!.Crafts);
    }

    [Fact]
    public void Planning_again_mid_run_leaves_timed_progress_to_the_saved_count()
    {
        // Timed lines keep their per-character progress on the order; the bags gained since the start don't add to it.
        var order = new Order();
        order.Add(TimedLog, 20);
        order.Lines[0].TimedGathered = new() { [1] = 7 };
        var owned = new Dictionary<uint, int> { [TimedLog] = 47 };
        var options = new PlannerOptions { TimedGatheringCharacter = 1, TargetOwnedAtStart = (id, _) => id == TimedLog ? 40 : 0 };
        var line = Planner.Build(order, Catalog, owned, options)[TimedLog]!;
        Assert.Equal(7, line.Covered);
        Assert.Equal(13, line.Remaining);
    }

    private static readonly CollectableOption Rarefied = new(900, 8, 50, 1, LowReward: 30, MidReward: 40, HighReward: 50,
        LowCollectability: 100, MidCollectability: 200, HighCollectability: 300, Tab: 0, Crafted: true);

    [Fact]
    public void A_run_earning_scrips_keeps_its_collectable_and_counts_it_for_the_new_shortfall()
    {
        var held = new ScripTask(Rarefied, Count: 4, Expected: 120);
        var recounted = ScripPlanner.Recount(held, missing: 200)!;
        Assert.Same(Rarefied, recounted.Option);
        Assert.Equal(7, recounted.Count);
        Assert.Equal(210, recounted.Expected);
    }

    [Fact]
    public void A_scrip_no_longer_short_is_no_longer_earned()
        => Assert.Null(ScripPlanner.Recount(new ScripTask(Rarefied, 4, 120), missing: 0));
}
