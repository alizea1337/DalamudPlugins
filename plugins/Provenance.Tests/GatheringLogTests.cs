using System;
using System.Collections.Generic;
using System.Numerics;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Gathering;
using Provenance.Modules.Logbook.Logic;
using Xunit;

namespace Provenance.Tests;

public sealed class GatheringLogTests
{
    [Fact]
    public void The_idle_compact_card_and_its_Start_button_follow_the_selected_log_without_old_counts()
    {
        var miner = GatheringLogJobs.Miner;
        var both = GatheringLogJobs.Both;
        Assert.Equal((LogKind.Gathering, false), LogJobs.Compact(LogKind.Gathering, LogKind.Crafting, false, miner, both));
        Assert.Equal((LogKind.Gathering, false), LogJobs.Compact(LogKind.Gathering, LogKind.Gathering, false, miner, both));
        Assert.Equal((LogKind.Gathering, true), LogJobs.Compact(LogKind.Gathering, LogKind.Gathering, false, miner, miner));
        Assert.Equal((LogKind.Crafting, true), LogJobs.Compact(LogKind.Gathering, LogKind.Crafting, true, miner, both));
        Assert.Equal((LogKind.Gathering, true), LogJobs.Compact(LogKind.Fishing, LogKind.Gathering, true, miner, miner));
        Assert.Equal((LogKind.Fishing, true), LogJobs.Compact(null, LogKind.Fishing, false, miner, both));
    }

    [Fact]
    public void The_gathering_job_limits_both_the_log_and_the_sites_for_a_shared_discovery()
    {
        var ore = new GatheringDiscovery(11, 101, 2, "Ore", 101, 0, 0, false);
        var leaf = new GatheringDiscovery(12, 102, 3, "Leaf", 102, 0, 0, false);
        var shard = new GatheringDiscovery(13, 2, 1, "Fire Shard", 2, 0, 0, false);
        var book = new GatheringBook([(0, 0, ore), (80, 0, leaf), (80, 0, shard), (0, 0, shard)]);

        var miners = book.ForJobs(GatheringLogJobs.Miner);
        Assert.Collection(miners, e => Assert.Equal(11u, e.Id), e => Assert.Equal(13u, e.Id));
        Assert.All(miners, e => Assert.Equal((16u, 0u), (e.JobId, e.OtherJobId)));
        var botanists = book.ForJobs(GatheringLogJobs.Botanist);
        Assert.Collection(botanists, e => Assert.Equal(12u, e.Id), e => Assert.Equal(13u, e.Id));
        Assert.All(botanists, e => Assert.Equal((17u, 0u), (e.JobId, e.OtherJobId)));

        var both = book.ForJobs(default);
        Assert.Equal(3, both.Count);
        Assert.Equal((17u, 16u), (both[2].JobId, both[2].OtherJobId));
        var scan = new LogScan(miners).Advance(96, e => e.Id == 13)!;
        Assert.Equal((2, 1, 11u), (scan.Total, scan.Completed, Assert.Single(scan.Missing).Id));
    }

    [Fact]
    public void A_second_discovery_at_a_spent_node_waits_for_the_next_window_or_uses_another_site()
    {
        // Fireheart Cobalt and Brashgold Ore share point 32987, open at 02–04 and 14–16 ET.
        var now = DateTimeOffset.UnixEpoch.AddSeconds(400);
        var site = new GatheringSite(681, 813, Vector3.Zero, 10, true, (3u << 2) | (3u << 14), 16);
        var other = site with { BaseId = 682, TravelSeconds = 25 };
        var windows = new TimedNodeWindows();
        windows.SetCharacter(10, 30);
        windows.Harvested(site.Territory, site.BaseId, site.Mask, now);
        Assert.Equal(other, GatheringRoute.Pick([site, other], now, windows: windows)?.Site);
        var next = GatheringRoute.Pick([site, other], now, new HashSet<uint> { other.BaseId }, windows);
        Assert.Equal(DateTimeOffset.UnixEpoch.AddSeconds(2450), next?.OpensAt);
        Assert.Equal(DateTimeOffset.UnixEpoch.AddSeconds(2440), next?.DepartsAt);
        Assert.Null(GatheringRoute.Pick([site], now.AddSeconds(2050), windows: windows)?.OpensAt);
        windows.SetCharacter(20, 30);
        Assert.Null(GatheringRoute.Pick([site], now, windows: windows)?.OpensAt);
    }

    [Fact]
    public void Credit_before_the_gathering_stance_ends_carries_the_last_swing_into_the_next_survey()
    {
        var now = DateTimeOffset.UnixEpoch.AddSeconds(400);
        var point = new GatherPoint(32987, 681, 813, 16, 80, true, (3u << 2) | (3u << 14), 0, 0, false, true);
        var site = new GatheringSite(681, 813, Vector3.Zero, 10, true, point.Mask, 16);
        var windows = new TimedNodeWindows();
        windows.SetCharacter(10, 30);
        var click = new GatheringInteraction(31, now);
        Assert.Equal(NodeAccess.Owned, click.Observe(now, true, 31));
        var departure = new GatheringDeparture(now, click, onClosed: windows.HarvestOnClose(point, now, finalSwing: true));

        Assert.Equal(LeaveGathering.Wait, departure.Next(now, false, true, true, false, 31));
        Assert.Null(windows.DeferredUntil(813, 681, point.Mask));
        Assert.Equal(LeaveGathering.Done, departure.Next(now.AddSeconds(1), true, false, false, false, null));
        Assert.Equal(DateTimeOffset.UnixEpoch.AddSeconds(2450),
            GatheringRoute.Pick([site], now.AddSeconds(1), windows: windows)?.OpensAt);
    }

    [Theory]
    [InlineData(false, true, false, false)]
    [InlineData(true, false, false, false)]
    [InlineData(true, true, true, false)]
    [InlineData(true, true, false, true)]
    public void Partial_visits_repeatable_sites_unconfirmed_departures_and_different_worlds_do_not_spend_a_window(
        bool finalSwing, bool once, bool replaced, bool worldChanged)
    {
        var now = DateTimeOffset.UnixEpoch.AddSeconds(400);
        var point = new GatherPoint(32987, 681, 813, 16, 80, true, 3u << 2, 0, 0, false, once);
        var windows = new TimedNodeWindows();
        windows.SetCharacter(10, 30);
        var click = new GatheringInteraction(31, now);
        Assert.Equal(NodeAccess.Owned, click.Observe(now, true, 31));
        var departure = new GatheringDeparture(now, click, onClosed: windows.HarvestOnClose(point, now, finalSwing));
        if (worldChanged) windows.SetCharacter(10, 31);
        if (replaced)
            Assert.Equal(LeaveGathering.NeedsReview, departure.Next(now.AddSeconds(1), true, true, true, false, 32));
        else
            Assert.Equal(LeaveGathering.Done, departure.Next(now.AddSeconds(1), true, false, false, false, null));
        Assert.Null(windows.DeferredUntil(813, 681, point.Mask));
    }

    [Fact]
    public void An_empty_sweep_waits_for_confirmation_without_extending_the_window()
    {
        var site = new GatheringSite(683, 816, Vector3.Zero, 4, true, 1);
        var windows = new TimedNodeWindows();
        var now = DateTimeOffset.UnixEpoch.AddSeconds(35);
        Assert.False(windows.RetryAfterSweep(site.Territory, site.BaseId, site.Mask, now));
        Assert.Equal(now.AddSeconds(30), GatheringRoute.Pick([site], now, windows: windows)?.OpensAt);
        Assert.Equal(DateTimeOffset.UnixEpoch.AddSeconds(175), GatheringRoute.Pick([site], now.AddSeconds(30), windows: windows)?.ClosesAt);
        Assert.True(windows.RetryAfterSweep(site.Territory, site.BaseId, site.Mask, now.AddSeconds(30)));
        Assert.Equal(DateTimeOffset.UnixEpoch.AddMinutes(70), GatheringRoute.Pick([site], now.AddSeconds(31), windows: windows)?.OpensAt);
    }

    [Fact]
    public void Trip_estimates_skip_unreachable_windows_without_changing_a_visit_already_under_way()
    {
        var windows = new TimedNodeWindows();
        var now = DateTimeOffset.UnixEpoch.AddSeconds(169);
        var site = new TimedNodeSite(139, 232, 1, [Vector3.Zero], []);
        Assert.Equal(TimeSpan.Zero, windows.TripWait(site, now, 139, Vector3.Zero));
        Assert.Equal(TimeSpan.FromSeconds(4031), windows.TripWait(site, now, 138, Vector3.Zero));
        Assert.Equal(TimeSpan.Zero, windows.Wait(139, 232, 1, now));
        windows.RetryUnconfirmed(139, 232, 1, now);
        Assert.Equal(TimeSpan.FromSeconds(4031), windows.TripWait(site, now, 139, Vector3.Zero));
        Assert.Equal(now.AddSeconds(30), windows.DeferredUntil(139, 232, 1));
        Assert.Null(windows.TripWait(new(139, 232, 0, [], []), now, 139, Vector3.Zero));
    }

    [Fact]
    public void A_new_trip_skips_a_missed_window_but_respects_arrival_and_an_authorised_early_departure()
    {
        var windows = new TimedNodeWindows();
        var now = DateTimeOffset.UnixEpoch.AddSeconds(172);
        var site = new TimedNodeSite(139, 232, 1, [Vector3.Zero], []);
        Assert.Equal(TimeSpan.FromSeconds(4028), windows.TripWait(site, now, 139, Vector3.Zero));
        Assert.Equal(TimeSpan.Zero, windows.TripWait(site, now, 139, Vector3.Zero, onVisit: true));
        windows.RetryUnconfirmed(139, 232, 1, now);
        Assert.Equal(TimeSpan.FromSeconds(4028), windows.TripWait(site, now, 139, Vector3.Zero, onVisit: true));
        Assert.Equal(TimeSpan.FromSeconds(4028), windows.TripWait(site, now, 139, Vector3.Zero, opensAhead: now.AddSeconds(1)));
        var before = now.AddSeconds(4000);
        Assert.Equal(TimeSpan.FromSeconds(28), windows.TripWait(site, before, 138, Vector3.Zero));
        Assert.Equal(TimeSpan.Zero, windows.TripWait(site, before, 138, Vector3.Zero, opensAhead: before.AddSeconds(28)));
        Assert.Equal(TimeSpan.FromSeconds(28), windows.TripWait(site, before, 138, Vector3.Zero, opensAhead: before));
    }

    [Fact]
    public void Trip_windows_allow_the_fastest_approach_to_any_spawn_and_follow_the_current_position()
    {
        var windows = new TimedNodeWindows();
        var now = DateTimeOffset.UnixEpoch.AddSeconds(150); // 25 seconds left.
        var later = TimeSpan.FromSeconds(4050);
        Vector3[] spawns = [new(1_500, 60, 0), new(1_000, 30, 0)];
        var remote = new TimedNodeSite(139, 232, 1, spawns, [Vector3.Zero]);
        Assert.Equal(later, windows.TripWait(remote, now, 138, new Vector3(1_500, 60, 0)));
        Assert.Equal(later, windows.TripWait(remote, now, 139, Vector3.Zero));
        Assert.Equal(TimeSpan.Zero, windows.TripWait(remote, now, 139, new Vector3(990, 0, 0)));
        Assert.Equal(TimeSpan.Zero, windows.TripWait(remote, now, 139, null));
        var near = new TimedNodeSite(139, 232, 1, spawns, [Vector3.Zero, new Vector3(1_002, -30, 0)]);
        Assert.Equal(TimeSpan.Zero, windows.TripWait(near, now, 138, Vector3.Zero));
        Assert.Equal(TimeSpan.Zero, windows.TripWait(near, now, 139, Vector3.Zero));
        var uncertain = new TimedNodeSite(139, 232, 1, spawns, [Vector3.Zero, null]);
        Assert.Equal(TimeSpan.Zero, windows.TripWait(uncertain, now, 138, Vector3.Zero));
        Assert.Equal(TimeSpan.Zero, windows.Wait(139, 232, 1, now));
    }

    [Fact]
    public void A_late_confirmation_needs_enough_time_to_open_the_node()
    {
        var site = new GatheringSite(683, 816, Vector3.Zero, 3, true, 1);
        var windows = new TimedNodeWindows();
        var now = DateTimeOffset.UnixEpoch.AddSeconds(141);
        windows.RetryAfterSweep(site.Territory, site.BaseId, site.Mask, now);
        Assert.Equal(DateTimeOffset.UnixEpoch.AddMinutes(70), GatheringRoute.Pick([site], now, windows: windows)?.OpensAt);
    }

    [Fact]
    public void Reaching_the_precise_end_of_a_window_waits_for_the_next_opening()
    {
        var now = DateTimeOffset.UnixEpoch.AddTicks(5_000);
        var site = new GatheringSite(1, 10, Vector3.Zero, 349.9995, true, 1u << 1);
        Assert.Equal(DateTimeOffset.UnixEpoch.AddSeconds(4_375), GatheringRoute.Pick([site], now)?.OpensAt);
    }

    [Fact]
    public void A_node_open_across_midnight_can_be_reached_in_the_same_window()
    {
        var now = DateTimeOffset.UnixEpoch.AddSeconds(4_180); // Late in the 23rd Eorzean hour.
        var night = new GatheringSite(1, 10, Vector3.Zero, 50, true, (1u << 23) | 1);
        var route = GatheringRoute.Pick([night], now);
        Assert.NotNull(route);
        Assert.Null(route.Value.OpensAt);
        Assert.Null(GatheringRoute.Pick([night with { Mask = 0 }], now));
    }

    [Fact]
    public void Leaves_before_a_short_node_window_and_skips_an_opening_it_cannot_reach()
    {
        var now = DateTimeOffset.UnixEpoch;
        var site = new GatheringSite(1, 10, Vector3.Zero, 60, true, 1u << 1);
        var next = GatheringRoute.Pick([site], now)!.Value;
        Assert.Equal(now.AddSeconds(175), next.OpensAt);
        Assert.Equal(now.AddSeconds(115), next.DepartsAt);

        var late = GatheringRoute.Pick([site with { TravelSeconds = 390 }], now)!.Value;
        Assert.Equal(now.AddSeconds(4_375), late.OpensAt);
        Assert.Equal(now.AddSeconds(3_985), late.DepartsAt);
    }

    [Fact]
    public void A_timed_node_that_closes_before_arrival_waits_for_its_next_window()
    {
        var now = DateTimeOffset.UnixEpoch.AddSeconds(170);
        var site = new GatheringSite(1, 10, Vector3.Zero, 15, true, 1);
        Assert.Equal(DateTimeOffset.UnixEpoch.AddMinutes(70), GatheringRoute.Pick([site], now)?.OpensAt);
    }

    [Fact]
    public void Says_when_the_last_open_node_closes_unless_one_is_always_open()
    {
        var now = DateTimeOffset.UnixEpoch;
        var site = new GatheringSite(1, 10, Vector3.Zero, 15, true, 0b111); // open for three Eorzean hours
        var shorter = new GatheringSite(2, 10, Vector3.Zero, 5, true, 0b1);
        Assert.Equal(now.AddSeconds(525), GatheringRoute.Pick([site], now)?.ClosesAt);
        Assert.Equal(now.AddSeconds(525), GatheringRoute.Pick([site, shorter], now)?.ClosesAt);
        Assert.Null(GatheringRoute.Pick([site, shorter with { Timed = false }], now)?.ClosesAt);
        Assert.Null(GatheringRoute.Pick([site with { Mask = 0b10 }], now)?.ClosesAt);
    }

    [Fact]
    public void Arriving_with_no_time_left_to_open_the_node_waits_for_its_next_window()
    {
        var now = DateTimeOffset.UnixEpoch.AddSeconds(150); // the window closes at 175 s
        var site = new GatheringSite(1, 10, Vector3.Zero, 23, true, 1);
        Assert.Equal(DateTimeOffset.UnixEpoch.AddMinutes(70), GatheringRoute.Pick([site], now)?.OpensAt);
        Assert.Null(GatheringRoute.Pick([site with { TravelSeconds = 15 }], now)?.OpensAt);
    }

    [Fact]
    public void A_place_that_failed_for_the_entry_is_tried_again_only_when_there_is_no_other()
    {
        var now = DateTimeOffset.UnixEpoch;
        var failed = new GatheringSite(1, 10, Vector3.Zero, 5, false, 0);
        var other = new GatheringSite(2, 20, Vector3.Zero, 45, false, 0);
        Assert.Equal(other, GatheringRoute.Pick([failed, other], now, avoid: new HashSet<uint> { 1 })?.Site);
        Assert.Equal(failed, GatheringRoute.Pick([failed], now, avoid: new HashSet<uint> { 1 })?.Site);
    }

    [Fact]
    public void Visits_the_quickest_open_node_and_keeps_a_future_window_when_there_is_no_open_node()
    {
        var now = DateTimeOffset.UnixEpoch; // midnight Eorzea time
        var soon = new GatheringSite(1, 10, Vector3.Zero, 2, true, 1u << 1);
        var far = new GatheringSite(2, 20, Vector3.Zero, 45, false, 0);
        var near = new GatheringSite(3, 10, Vector3.Zero, 7, false, 0);
        Assert.Equal(near, GatheringRoute.Pick([soon, far, near], now)?.Site);
        Assert.Equal(now.AddSeconds(175), GatheringRoute.Pick([soon], now)?.OpensAt);
    }

    [Fact]
    public void Notebook_counts_a_shared_discovery_once_allows_either_job_and_leaves_out_supplemental_rows()
    {
        var shard = new GatheringDiscovery(1, 2, 1, "Fire Shard", 2, 0, 0, false);
        var rarefied = new GatheringDiscovery(10598, 32969, 51, "Rarefied Pyrite", 32969, 0, 0, true);
        var book = new GatheringBook([(0, 0, shard), (40, 0, shard), (80, 0, shard), (2039, 17, shard),
            (2220, 16, rarefied)]);

        var entry = Assert.Single(book.Entries);
        Assert.Equal((1u, 16u, 17u), (entry.Id, entry.JobId, entry.OtherJobId));
    }
}
