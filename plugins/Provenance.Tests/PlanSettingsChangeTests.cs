using System;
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

    private static readonly DateTime T0 = new(2026, 12, 6, 10, 0, 0);

    [Fact]
    public void A_setting_change_is_applied_once_it_stays_put()
    {
        // Typing 2500 into the vendor cap passes 2, 25 and 250 first: only the value it rests at is planned with.
        var watch = new PlanningSettingsWatch();
        Assert.False(watch.Settled(Settings(), T0));                       // the first look is no change
        Assert.False(watch.Settled(Settings(vendorCap: 2), T0.AddSeconds(1)));
        Assert.False(watch.Settled(Settings(vendorCap: 25), T0.AddSeconds(1.2)));
        Assert.False(watch.Settled(Settings(vendorCap: 2500), T0.AddSeconds(1.4)));
        Assert.True(watch.Settled(Settings(vendorCap: 2500), T0.AddSeconds(2)));
        Assert.False(watch.Settled(Settings(vendorCap: 2500), T0.AddSeconds(3)));
    }

    [Fact]
    public void A_change_to_fishing_for_scrips_replans()
    {
        var watch = new PlanningSettingsWatch();
        watch.Settled(Settings(), T0);
        Assert.False(watch.Settled(Settings() with { FishForScrips = true }, T0.AddSeconds(1)));
        Assert.True(watch.Settled(Settings() with { FishForScrips = true }, T0.AddSeconds(2)));
    }

    [Fact]
    public void A_change_and_back_before_it_settles_is_no_change()
    {
        var watch = new PlanningSettingsWatch();
        watch.Settled(Settings(), T0);
        Assert.False(watch.Settled(Settings(countOwned: false), T0.AddSeconds(1)));
        Assert.False(watch.Settled(Settings(), T0.AddSeconds(1.1)));
        Assert.False(watch.Settled(Settings(), T0.AddSeconds(5)));
    }

    [Fact]
    public void A_run_is_out_of_date_only_while_the_settings_differ_from_those_it_planned_with()
    {
        // A revision count called A, B, A two changes; the value comparison sees the run is as planned.
        var run = new PlannedSettings();
        run.Take(Settings());
        Assert.True(run.OutOfDate(Settings(countOwned: false)));
        Assert.False(run.OutOfDate(Settings()));
        // A stage that took its amounts from the rebuilt plan (after a scrip round, say) is up to date with it.
        run.Take(Settings(countOwned: false));
        Assert.False(run.OutOfDate(Settings(countOwned: false)));
    }

    [Fact]
    public void The_note_comes_once_while_the_run_is_out_of_date()
    {
        var run = new PlannedSettings();
        run.Take(Settings());
        Assert.True(run.NoteDue(Settings(vendorCap: 2)));
        Assert.False(run.NoteDue(Settings(vendorCap: 25)));    // more keystrokes in the same box
        Assert.False(run.NoteDue(Settings(vendorCap: 250)));
        Assert.False(run.NoteDue(Settings()));                 // back as planned: no note, and the next change notes again
        Assert.True(run.NoteDue(Settings(countOwned: false)));
        run.Take(Settings(countOwned: false));
        Assert.True(run.NoteDue(Settings(countOwned: false, vendorCap: 0)));
    }

    [Theory]
    // 4 bows ordered, the option off, 3 bows on a retainer, 2 crafted into the bags since the start.
    [InlineData(2)]   // "Retainers" unticked when planning again: the plan counts 2 owned
    [InlineData(5)]   // ticked: the plan counts 5 owned
    public void Planning_again_mid_run_counts_what_the_run_gained_whatever_the_stock_sources(int ownedNow)
    {
        // Counted everywhere (bags, saddlebag, retainers) whatever the settings: 3 at the start, 5 now.
        var gains = new StockGains(new Dictionary<uint, int> { [Bow] = 3 }, new Dictionary<uint, int>(),
            new Dictionary<uint, int> { [Bow] = 5 }, new Dictionary<uint, int>());
        var owned = new Dictionary<uint, int> { [Bow] = ownedNow };
        var options = new PlannerOptions { CountOwnedTargets = false, TargetGained = gains.Of };
        Assert.Equal(2, Planner.Build(Bows(4), Catalog, owned, options)[Bow]!.Crafts);
        // Without a run behind it the order still starts in full on top of what's owned.
        Assert.Equal(4, Planner.Build(Bows(4), Catalog, owned, new PlannerOptions())[Bow]!.Crafts);
    }

    [Fact]
    public void What_the_bags_gained_counts_only_while_the_stock_settings_still_count_it()
    {
        // 2 crafted, then moved where the stock settings no longer look: the plan doesn't count what it can't see.
        var gains = new StockGains(new Dictionary<uint, int>(), new Dictionary<uint, int>(),
            new Dictionary<uint, int> { [Bow] = 2 }, new Dictionary<uint, int>());
        var options = new PlannerOptions { TargetGained = gains.Of };
        Assert.Equal(3, Planner.Build(Bows(4), Catalog, new Dictionary<uint, int> { [Bow] = 1 }, options)[Bow]!.Crafts);
    }

    [Fact]
    public void Taken_from_a_retainer_then_the_count_option_switched_off_gives_the_whole_order()
    {
        // The tester's flow: 4 bows, the option on, 3 on a retainer which the run takes into the bags; paused, the
        // option switched off, resumed. Moving them is no gain: all 4 are still to be made.
        var everywhere = new Dictionary<uint, int> { [Bow] = 3 };
        var gains = new StockGains(everywhere, new Dictionary<uint, int>(), everywhere, new Dictionary<uint, int>());
        var owned = new Dictionary<uint, int> { [Bow] = 3 };
        var options = new PlannerOptions { CountOwnedTargets = false, TargetGained = gains.Of };
        Assert.Equal(4, Planner.Build(Bows(4), Catalog, owned, options)[Bow]!.Crafts);
    }

    [Theory]
    [InlineData(5, 0, 5, 3, 0)]
    [InlineData(5, 0, 6, 3, 1)]
    [InlineData(5, 3, 8, 0, 0)]
    [InlineData(5, 3, 9, 0, 1)]
    [InlineData(5, 0, 2, 3, 0)]
    public void Newly_seen_retainer_stock_and_transfers_are_no_gain(int before, int oldCache, int after, int cache, int expected)
    {
        static Dictionary<uint, int> Bows(int n) => new() { [Bow] = n };
        var gains = new StockGains(Bows(before + oldCache), Bows(0), Bows(after + cache), Bows(0), Bows(oldCache), Bows(cache));
        Assert.Equal(expected, gains.Of(Bow, hqOnly: false));
    }

    [Theory]
    [InlineData(10, 5, 0, 5)] // 5 made, then put in a retainer the run knew at its start: still progress.
    [InlineData(10, 5, 5, 0)] // Nothing made, a retainer first seen later holds 5: no gain.
    [InlineData(13, 5, 3, 5)] // 5 made, 2 put in a known retainer, 3 found in a new one.
    public void Items_put_in_a_known_retainer_keep_counting_but_a_retainer_first_seen_later_does_not(
        int now, int inRetainers, int firstSeen, int expected)
    {
        static Dictionary<uint, int> Bows(int n) => new() { [Bow] = n };
        var gains = new StockGains(Bows(5), Bows(0), Bows(now), Bows(0), Bows(0), Bows(inRetainers), NewRetainers: Bows(firstSeen));
        Assert.Equal(expected, gains.Of(Bow, hqOnly: false));
    }

    [Fact]
    public void A_retainer_first_seen_later_cannot_hide_high_quality_ones_taken_from_a_known_retainer()
    {
        static Dictionary<uint, int> Bows(int n) => new() { [Bow] = n };
        // 5 HQ taken from a known retainer into the bags while a new retainer with 5 shows up.
        var gains = new StockGains(Bows(5), Bows(0), Bows(10), Bows(5), Bows(5), Bows(5), NewRetainers: Bows(5));
        Assert.Equal(0, gains.Of(Bow, hqOnly: true));
        Assert.Equal(0, gains.Of(Bow, hqOnly: false));
    }

    [Fact]
    public void Stock_seen_in_a_new_retainer_and_then_taken_out_is_no_gain()
    {
        static Dictionary<uint, int> Bows(int n) => new() { [Bow] = n };
        // The run began without retainer 2 remembered. It is opened holding 5 old bows, then they are taken into the bags.
        var most = new Dictionary<ulong, Dictionary<uint, int>>();
        StockGains.Observe(most, 2, Bows(5));
        StockGains.Observe(most, 2, Bows(0));
        var byRetainer = new Dictionary<ulong, IReadOnlyDictionary<uint, int>> { [2] = Bows(0) };
        var gains = new StockGains(Bows(0), Bows(0), Bows(5), Bows(5), Bows(0), Bows(0),
            NewRetainers: StockGains.FirstSeen(byRetainer, []), SeenNewRetainers: StockGains.SeenTotals(most, byRetainer, []));
        Assert.Equal(0, gains.Of(Bow, hqOnly: false));
        Assert.Equal(0, gains.Of(Bow, hqOnly: true));
    }

    [Fact]
    public void Items_made_after_a_new_retainer_was_emptied_still_count()
    {
        static Dictionary<uint, int> Bows(int n) => new() { [Bow] = n };
        var most = new Dictionary<ulong, Dictionary<uint, int>>();
        StockGains.Observe(most, 2, Bows(5));
        var byRetainer = new Dictionary<ulong, IReadOnlyDictionary<uint, int>> { [2] = Bows(0) };
        // 5 taken out, then 3 made: 8 in the bags.
        var gains = new StockGains(Bows(0), Bows(0), Bows(8), Bows(0), Bows(0), Bows(0),
            NewRetainers: StockGains.FirstSeen(byRetainer, []), SeenNewRetainers: StockGains.SeenTotals(most, byRetainer, []));
        Assert.Equal(3, gains.Of(Bow, hqOnly: false));
    }

    [Fact]
    public void The_most_a_new_retainer_held_is_kept_per_retainer_and_never_counts_a_known_one()
    {
        var most = new Dictionary<ulong, Dictionary<uint, int>>();
        StockGains.Observe(most, 2, new Dictionary<uint, int> { [Bow] = 2 });
        StockGains.Observe(most, 2, new Dictionary<uint, int> { [Bow] = 4, [7] = 1 });
        StockGains.Observe(most, 2, new Dictionary<uint, int> { [Bow] = 1 });
        var now = new Dictionary<ulong, IReadOnlyDictionary<uint, int>>
        {
            [1] = new Dictionary<uint, int> { [Bow] = 9 },
            [2] = new Dictionary<uint, int> { [Bow] = 1 },
            [3] = new Dictionary<uint, int> { [Bow] = 3 },
        };
        var seen = StockGains.SeenTotals(most, now, [1]);
        Assert.Equal(7, seen[Bow]); // 4 at most in retainer 2, 3 in retainer 3 seen only now; known retainer 1 left out.
        Assert.Equal(1, seen[7]);
    }

    [Fact]
    public void First_seen_retainer_stock_sums_only_retainers_unknown_at_the_start()
    {
        var byRetainer = new Dictionary<ulong, IReadOnlyDictionary<uint, int>>
        {
            [1] = new Dictionary<uint, int> { [Bow] = 2 },
            [2] = new Dictionary<uint, int> { [Bow] = 3, [7] = 1 },
            [3] = new Dictionary<uint, int> { [Bow] = 4 },
        };
        var fresh = StockGains.FirstSeen(byRetainer, [1]);
        Assert.Equal(7, fresh[Bow]);
        Assert.Equal(1, fresh[7]);
    }

    [Fact]
    public void High_quality_ones_taken_from_a_retainer_are_no_gain_either()
    {
        // The retainers aren't told apart by quality: 3 HQ bows taken from one show up as HQ in the bags only.
        var everywhere = new Dictionary<uint, int> { [Bow] = 3 };
        var gains = new StockGains(everywhere, new Dictionary<uint, int>(), everywhere, new Dictionary<uint, int> { [Bow] = 3 },
            StartRetainers: new Dictionary<uint, int> { [Bow] = 3 }, NowRetainers: new Dictionary<uint, int>());
        Assert.Equal(0, gains.Of(Bow, hqOnly: true));
    }

    [Fact]
    public void High_quality_ones_made_while_normal_ones_were_used_up_are_still_a_gain()
    {
        // 4 HQ lumber ordered with a bow; 10 NQ in the bags at the start. The run crafts 4 HQ and the bow uses 4 NQ:
        // the total stays at 10, but the 4 HQ ones are this run's and must not be crafted again on resuming.
        var gains = new StockGains(new Dictionary<uint, int> { [Lumber] = 10 }, new Dictionary<uint, int>(),
            new Dictionary<uint, int> { [Lumber] = 10 }, new Dictionary<uint, int> { [Lumber] = 4 },
            StartRetainers: new Dictionary<uint, int>(), NowRetainers: new Dictionary<uint, int>());
        Assert.Equal(4, gains.Of(Lumber, hqOnly: true));
    }

    [Fact]
    public void Bags_that_lost_items_or_could_not_be_read_gain_nothing()
    {
        var start = new Dictionary<uint, int> { [Bow] = 5 };
        Assert.Equal(0, new StockGains(start, start, new Dictionary<uint, int> { [Bow] = 3 }, new Dictionary<uint, int>()).Of(Bow, false));
        Assert.Equal(0, new StockGains(start, start, null, null).Of(Bow, false));
    }

    [Fact]
    public void Planning_again_mid_run_counts_high_quality_lines_by_their_high_quality_ones()
    {
        var order = new Order();
        order.Add(Bow, 4, hq: true);
        var owned = new Dictionary<uint, int> { [Bow] = 9 };
        var hq = new Dictionary<uint, int> { [Bow] = 4 };
        // 1 HQ bow in the bags at the start, 4 now: 3 HQ ones made since; the NQ ones never count for an HQ line.
        var gains = new StockGains(new Dictionary<uint, int> { [Bow] = 2 }, new Dictionary<uint, int> { [Bow] = 1 },
            new Dictionary<uint, int> { [Bow] = 9 }, new Dictionary<uint, int> { [Bow] = 4 });
        var options = new PlannerOptions { HqOwned = id => hq.GetValueOrDefault(id), TargetGained = gains.Of };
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
        var gains = new StockGains(new Dictionary<uint, int> { [TimedLog] = 40 }, new Dictionary<uint, int>(), owned, new Dictionary<uint, int>());
        var options = new PlannerOptions { TimedGatheringCharacter = 1, TargetGained = gains.Of };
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

    private static readonly CollectableOption Other = Rarefied with { ItemId = 901, LowReward = 60 };
    private static readonly Dictionary<uint, int> NothingShort = new();

    /// <summary>A round of one collectable, as rounds were before several could earn together.</summary>
    private static ScripPool Pool(ScripTask task) => new(task.Option.Currency, task.Expected, new[] { task });

    [Fact]
    public void A_round_under_way_keeps_its_collectables_whatever_the_settings_until_the_run_asks()
    {
        // Earning switched off and nothing short any more: a running round still finishes what it set out to make.
        var held = new[] { Pool(new ScripTask(Rarefied, 4, 120)) };
        Assert.Equal(held, ScripHold.Pools(held, recount: false, earnScrips: false, NothingShort, (_, _) => null));
    }

    [Fact]
    public void An_order_edit_can_protect_the_previous_recipe_and_leave_another_one_available()
    {
        var held = new[] { Pool(new ScripTask(Rarefied, 4, 120)) };
        var alternative = Pool(new ScripTask(Other, 1, 60));
        var pools = ScripHold.Pools(held, recount: true, earnScrips: true, new Dictionary<uint, int> { [1] = 60 },
            (_, _) => alternative, _ => [1000], protectedItem: item => item == Rarefied.ItemId);
        Assert.Equal(alternative, Assert.Single(pools));
    }

    [Fact]
    public void Asked_to_count_again_the_round_keeps_its_collectable_for_the_new_shortfall()
    {
        var held = new[] { Pool(new ScripTask(Rarefied, 4, 120)) };
        var pools = ScripHold.Pools(held, recount: true, earnScrips: true, new Dictionary<uint, int> { [1] = 200 },
            (_, _) => Pool(new ScripTask(Other, 1, 60)));
        Assert.Equal(new[] { new ScripTask(Rarefied, 7, 210) }, Assert.Single(pools).Kinds);
    }

    [Fact]
    public void Asked_to_count_again_with_nothing_short_or_earning_off_the_round_ends()
    {
        var held = new[] { Pool(new ScripTask(Rarefied, 4, 120)) };
        Assert.Empty(ScripHold.Pools(held, recount: true, earnScrips: true, NothingShort, (_, _) => null));
        Assert.Empty(ScripHold.Pools(held, recount: true, earnScrips: false, new Dictionary<uint, int> { [1] = 200 }, (_, _) => null));
    }

    [Fact]
    public void Without_a_round_under_way_the_easiest_collectable_is_picked_while_earning_is_on()
    {
        var short60 = new Dictionary<uint, int> { [1] = 60 };
        var pick = Pool(new ScripTask(Other, 1, 60));
        Assert.Equal(new[] { pick }, ScripHold.Pools(Array.Empty<ScripPool>(), false, true, short60, (_, _) => pick));
        Assert.Empty(ScripHold.Pools(Array.Empty<ScripPool>(), false, false, short60, (_, _) => pick));
    }

    [Fact]
    public void A_round_whose_collectables_the_appraiser_took_none_of_stops_the_run()
        => Assert.Equal((ScripRoundStep.StopNoneTaken, 0), ScripRoundEnd.After(turnedInAny: false, leftover: false, stillShort: true, rounds: 0, buysNow: false));

    [Fact]
    public void Leftover_collectables_the_appraiser_takes_none_of_are_no_reason_to_stop()
    {
        // Turned in once after the round was dropped on resume: below the appraiser's minimum, the run carries on.
        Assert.Equal((ScripRoundStep.OnToOrder, 0), ScripRoundEnd.After(false, leftover: true, stillShort: false, rounds: 0, buysNow: false));
        Assert.Equal((ScripRoundStep.AnotherRound, 2), ScripRoundEnd.After(false, leftover: true, stillShort: true, rounds: 2, buysNow: false));
    }

    [Fact]
    public void A_leftover_turn_in_is_not_a_round()
    {
        // Two rounds without buying anything, then the leftover turn-in: a normal third round would stop the run.
        Assert.Equal((ScripRoundStep.StopNoProgress, 3), ScripRoundEnd.After(true, leftover: false, stillShort: true, rounds: 2, buysNow: false));
        Assert.Equal((ScripRoundStep.AnotherRound, 2), ScripRoundEnd.After(true, leftover: true, stillShort: true, rounds: 2, buysNow: false));
        Assert.Equal((ScripRoundStep.BookStop, 2), ScripRoundEnd.After(true, leftover: true, stillShort: true, rounds: 2, buysNow: true));
        Assert.Equal((ScripRoundStep.OnToOrder, 1), ScripRoundEnd.After(true, leftover: false, stillShort: false, rounds: 1, buysNow: false));
    }

    [Fact]
    public void Collectables_of_a_dropped_round_still_in_the_bags_are_turned_in_first()
    {
        var held = new[] { Pool(new ScripTask(Rarefied, 4, 120)) };
        var inBags = new Dictionary<uint, int> { [900] = 3 };
        Assert.Equal(new[] { 900u }, ScripHold.TurnInFirst(held, Array.Empty<ScripPool>(), id => inBags.GetValueOrDefault(id)));
        Assert.Empty(ScripHold.TurnInFirst(held, new[] { Pool(new ScripTask(Rarefied, 7, 210)) }, id => inBags.GetValueOrDefault(id)));
        Assert.Empty(ScripHold.TurnInFirst(held, Array.Empty<ScripPool>(), _ => 0));
    }
}
