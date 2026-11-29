using System;
using System.Collections.Generic;
using System.Numerics;
using Provenance.Modules.Cosmic.Logic;
using Xunit;

namespace Provenance.Tests;

/// <summary>A miner's or botanist's own mission under way: stop rules, slot choice, Collector's Stellar Standard, report guards, the route.</summary>
public class StellarGatheringTests
{
    private static StellarState State(GatherGoal goal, Tier rank, double? left = 300, int visits = 0, int max = 0, bool noPoints = false)
        => new() { Goal = goal, Rank = rank, SecondsLeft = left, Visits = visits, MaxVisits = max, NoPointsLeft = noPoints };

    private static CosmicMission Mission(GatherGoal goal, IReadOnlyList<MissionTarget> targets, IReadOnlyList<uint> scored)
    {
        var objective = new MissionObjective(0, goal, 1, 0, 1, new MissionMarker(0, 0, 100), targets, scored, StellarAction.None, 0);
        return new CosmicMission(1, "M", Planet.SinusArdorum, 16, 0, MissionRank.B, MissionKind.None, 600, 1550, 1700,
            Array.Empty<MissionStep>(), 0, 0, targets, StellarAction.None, 0, new MissionReward(30, 10, 0), Objectives: new[] { objective });
    }

    // ------------------------------------------------------------------ stop rules

    [Theory]
    [InlineData(GatherGoal.Chains)]
    [InlineData(GatherGoal.Items)]
    [InlineData(GatherGoal.Collectables)]
    [InlineData(GatherGoal.LimitedPoints)]
    public void Gold_is_reported_right_away(GatherGoal goal)
        => Assert.Equal(StellarVerdict.Report, StellarGathering.Decide(State(goal, Tier.Gold)).Verdict);

    [Fact]
    public void Silver_with_time_left_keeps_gathering()
        => Assert.Equal(StellarVerdict.KeepGathering, StellarGathering.Decide(State(GatherGoal.Boons, Tier.Silver, 200)).Verdict);

    [Fact]
    public void A_time_attack_is_reported_as_soon_as_the_items_are_in()
    {
        Assert.Equal(StellarVerdict.Report, StellarGathering.Decide(State(GatherGoal.TimeAttack, Tier.Bronze, 400)).Verdict);
        Assert.Equal(StellarVerdict.KeepGathering, StellarGathering.Decide(State(GatherGoal.TimeAttack, Tier.None, 400)).Verdict);
    }

    [Fact]
    public void An_item_count_isnt_reported_at_bronze_while_time_is_left()
        => Assert.Equal(StellarVerdict.KeepGathering, StellarGathering.Decide(State(GatherGoal.Items, Tier.Bronze, 400)).Verdict);

    [Fact]
    public void Time_nearly_up_reports_whatever_medal_or_abandons_below_bronze()
    {
        Assert.Equal(StellarVerdict.Report, StellarGathering.Decide(State(GatherGoal.Chains, Tier.Bronze, StellarGathering.ReportMarginSeconds)).Verdict);
        Assert.Equal(StellarVerdict.Report, StellarGathering.Decide(State(GatherGoal.Chains, Tier.Silver, 3)).Verdict);
        Assert.Equal(StellarVerdict.Abandon, StellarGathering.Decide(State(GatherGoal.Chains, Tier.None, 10)).Verdict);
        Assert.Equal(StellarVerdict.KeepGathering, StellarGathering.Decide(State(GatherGoal.Chains, Tier.None, StellarGathering.ReportMarginSeconds + 1)).Verdict);
    }

    [Fact]
    public void Unknown_time_left_never_stops_it_by_time()
        => Assert.Equal(StellarVerdict.KeepGathering, StellarGathering.Decide(State(GatherGoal.Chains, Tier.None, null)).Verdict);

    [Fact]
    public void Limited_points_stop_once_the_visits_are_spent()
    {
        var max = StellarGathering.MaxVisits(GatherGoal.LimitedPoints);
        Assert.Equal(8, max);
        Assert.Equal(0, StellarGathering.MaxVisits(GatherGoal.Items));
        Assert.Equal(StellarVerdict.KeepGathering, StellarGathering.Decide(State(GatherGoal.LimitedPoints, Tier.Bronze, 300, max - 1, max)).Verdict);
        Assert.Equal(StellarVerdict.Report, StellarGathering.Decide(State(GatherGoal.LimitedPoints, Tier.Bronze, 300, max, max)).Verdict);
        Assert.Equal(StellarVerdict.Abandon, StellarGathering.Decide(State(GatherGoal.LimitedPoints, Tier.None, 300, max, max)).Verdict);
    }

    [Fact]
    public void No_points_left_ends_it_too()
    {
        Assert.Equal(StellarVerdict.Report, StellarGathering.Decide(State(GatherGoal.Items, Tier.Silver, noPoints: true)).Verdict);
        Assert.Equal(StellarVerdict.Abandon, StellarGathering.Decide(State(GatherGoal.Items, Tier.None, noPoints: true)).Verdict);
    }

    // ------------------------------------------------------------------ what to gather

    [Fact]
    public void Wanted_puts_what_the_objective_still_needs_first()
    {
        var m = Mission(GatherGoal.Items, new[] { new MissionTarget(10, 15), new MissionTarget(20, 15), new MissionTarget(30, 20) }, new uint[] { 10, 20, 30 });
        var have = new Dictionary<uint, int> { [10] = 15, [20] = 5, [30] = 18 };
        Assert.Equal(new uint[] { 20, 30, 10 }, StellarGathering.Wanted(m, id => have.GetValueOrDefault(id)));
    }

    [Fact]
    public void A_time_attack_wants_only_the_missing_items()
    {
        var m = Mission(GatherGoal.TimeAttack, new[] { new MissionTarget(10, 24) }, Array.Empty<uint>());
        Assert.Equal(new uint[] { 10 }, StellarGathering.Wanted(m, _ => 3));
        Assert.Empty(StellarGathering.Wanted(m, _ => 24));
    }

    private static readonly MissionSlot[] Slots =
    {
        new(0, 10, 20, false),
        new(1, 20, 45, false),
        new(2, 30, 0, true),
        new(3, 40, 30, false),
    };

    [Fact]
    public void Item_kinds_take_the_wanted_items_in_order()
    {
        Assert.Equal(3, StellarGathering.PickSlot(GatherGoal.Items, Slots, new uint[] { 40, 10 }));
        Assert.Equal(-1, StellarGathering.PickSlot(GatherGoal.Items, Slots, new uint[] { 99 }));
        Assert.Equal(0, StellarGathering.PickSlot(GatherGoal.LimitedPoints, Slots, Array.Empty<uint>()));
        Assert.Equal(-1, StellarGathering.PickSlot(GatherGoal.TimeAttack, Slots, Array.Empty<uint>()));
        // A collectable slot never counts for an item count.
        Assert.Equal(-1, StellarGathering.PickSlot(GatherGoal.Items, Slots, new uint[] { 30 }));
    }

    [Fact]
    public void Collectables_take_the_collectable_slot()
    {
        Assert.Equal(2, StellarGathering.PickSlot(GatherGoal.Collectables, Slots, new uint[] { 30 }));
        Assert.Equal(2, StellarGathering.PickSlot(GatherGoal.CollectablesAndItems, Slots, new uint[] { 10, 30 }));
        Assert.Equal(0, StellarGathering.PickSlot(GatherGoal.CollectablesAndItems, Slots, new uint[] { 10 }));
        Assert.Equal(-1, StellarGathering.PickSlot(GatherGoal.Collectables, Slots, new uint[] { 10 }));
    }

    [Fact]
    public void Boons_take_the_best_boon_chance_and_chains_any_plain_slot()
    {
        Assert.Equal(1, StellarGathering.PickSlot(GatherGoal.Boons, Slots, Array.Empty<uint>()));
        Assert.Equal(1, StellarGathering.PickSlot(GatherGoal.ChainsAndBoons, Slots, new uint[] { 10 }));
        Assert.Equal(0, StellarGathering.PickSlot(GatherGoal.Chains, Slots, Array.Empty<uint>()));
        Assert.Equal(3, StellarGathering.PickSlot(GatherGoal.Chains, Slots, new uint[] { 40 }));
        Assert.Equal(-1, StellarGathering.PickSlot(GatherGoal.Chains, new[] { new MissionSlot(0, 30, 0, true) }, Array.Empty<uint>()));
    }

    // ------------------------------------------------------------------ Collector's Stellar Standard

    [Fact]
    public void Stellar_standard_goes_on_only_when_a_single_step_falls_short()
    {
        Assert.True(StellarGathering.UseStellarStandard(2, false, 100, 800, 4, 150, 200));
        Assert.False(StellarGathering.UseStellarStandard(0, false, 100, 800, 4, 150, 200));
        Assert.False(StellarGathering.UseStellarStandard(2, true, 100, 800, 4, 150, 200));
        Assert.False(StellarGathering.UseStellarStandard(2, false, 650, 800, 4, 150, 200));
        Assert.False(StellarGathering.UseStellarStandard(2, false, 100, 800, 1, 150, 200));
        Assert.False(StellarGathering.UseStellarStandard(2, false, 800, 800, 4, 150, 200));
    }

    // ------------------------------------------------------------------ report and abandon guards

    [Fact]
    public void A_gatherer_report_waits_for_windows_actions_scenes_and_bronze()
    {
        Assert.Null(StellarGathering.ReportBlocker(false, false, false, Tier.Bronze, true));
        Assert.NotNull(StellarGathering.ReportBlocker(true, false, false, Tier.Gold, true));
        Assert.NotNull(StellarGathering.ReportBlocker(false, true, false, Tier.Gold, true));
        Assert.NotNull(StellarGathering.ReportBlocker(false, false, true, Tier.Gold, true));
        Assert.NotNull(StellarGathering.ReportBlocker(false, false, false, Tier.None, true));
        Assert.Null(StellarGathering.AbandonBlocker(false, false, false, true));
        Assert.NotNull(StellarGathering.AbandonBlocker(false, true, false, true));
        Assert.NotNull(StellarGathering.AbandonBlocker(false, false, true, true));
    }

    [Fact]
    public void A_crafting_report_waits_only_for_windows_and_scenes()
    {
        // The crafting stance and the moment after a craft count as busy; they never held a crafting report up.
        Assert.Null(StellarGathering.ReportBlocker(false, true, false, Tier.None, false));
        Assert.NotNull(StellarGathering.ReportBlocker(true, false, false, Tier.Gold, false));
        Assert.NotNull(StellarGathering.ReportBlocker(false, false, true, Tier.Gold, false));
        Assert.Null(StellarGathering.AbandonBlocker(false, true, false, false));
    }

    [Fact]
    public void The_games_timer_is_used_while_it_agrees_with_the_local_clock()
    {
        Assert.Equal((300.0, "game"), StellarGathering.PickSecondsLeft(300, 310, true));
        var (left, source) = StellarGathering.PickSecondsLeft(300, 500, true);
        Assert.Equal(500, left);
        Assert.StartsWith("local clock", source);
        // Counted from when the run took the mission up: the game's timer wins whatever it says.
        Assert.Equal((300.0, "game"), StellarGathering.PickSecondsLeft(300, 590, false));
        Assert.Equal(590, StellarGathering.PickSecondsLeft(null, 590, false).Seconds);
        Assert.Equal(0, StellarGathering.PickSecondsLeft(null, -20, true).Seconds);
        Assert.Equal((null, "unknown"), StellarGathering.PickSecondsLeft(null, null, true));
    }

    // ------------------------------------------------------------------ learning

    [Fact]
    public void Below_bronze_twice_leaves_a_mission_out_for_an_hour_then_tries_it_again()
    {
        var m = Mission(GatherGoal.Items, new[] { new MissionTarget(10, 25) }, new uint[] { 10 });
        var record = new MissionRecord();
        var t0 = new DateTime(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);
        record.AddGatherRun(Tier.None, 0, 640, t0.AddMinutes(-20));
        record.AddGatherRun(Tier.None, 0, 640, t0);
        Assert.Equal(t0, record.LastMissUtc);
        Assert.Equal(Tier.None, CosmicPicker.JudgeGatherer(m, record, null, now: t0.AddMinutes(30)).Tier);
        var again = CosmicPicker.JudgeGatherer(m, record, null, now: t0 + MissionRecord.RetryAfter);
        Assert.Equal(Tier.Gold, again.Tier);
        Assert.Equal(Basis.Estimated, again.Basis);
        // Another miss starts the hour again.
        record.AddGatherRun(Tier.None, 0, 640, t0.AddHours(2));
        Assert.Equal(Tier.None, CosmicPicker.JudgeGatherer(m, record, null, now: t0.AddHours(2.5)).Tier);
    }

    [Fact]
    public void Missing_gold_with_a_medal_still_ranks_it_by_that_medal()
    {
        var m = Mission(GatherGoal.Items, new[] { new MissionTarget(10, 25) }, new uint[] { 10 });
        var record = new MissionRecord();
        record.AddGatherRun(Tier.Silver, 1600, 600);
        record.AddGatherRun(Tier.None, 0, 640);
        Assert.Equal(Tier.Silver, CosmicPicker.JudgeGatherer(m, record, null).Tier);
        record.AddGatherRun(Tier.Gold, 1800, 600);
        Assert.Null(new MissionRecord().LastMissUtc);
    }

    [Fact]
    public void Time_left_from_the_game_is_trusted_only_within_the_time_limit()
    {
        Assert.Equal(120, StellarGathering.SecondsLeft(1_000_120, 1_000_000, 600));
        Assert.Equal(0, StellarGathering.SecondsLeft(999_998, 1_000_000, 600));
        Assert.Null(StellarGathering.SecondsLeft(0, 1_000_000, 600));
        Assert.Null(StellarGathering.SecondsLeft(1_005_000, 1_000_000, 600));
        Assert.Null(StellarGathering.SecondsLeft(990_000, 1_000_000, 600));
    }

    [Theory]
    [InlineData(MissionRank.D, 10)]
    [InlineData(MissionRank.B, 560)]
    [InlineData(MissionRank.EXPlus, 730)]
    public void Item_levels_by_mission_class(MissionRank rank, int glvl) => Assert.Equal(glvl, StellarGathering.GatheringItemLevel(rank));

    // ------------------------------------------------------------------ the route

    [Fact]
    public void The_route_goes_nearest_first_skips_done_points_and_starts_over()
    {
        var route = new MissionRoute(new[] { new Vector3(100, 0, 0), new Vector3(10, 0, 0), new Vector3(50, 0, 0) });
        Assert.Equal(1, route.Next(Vector3.Zero));
        route.Done(1);
        Assert.Equal(2, route.Next(new Vector3(10, 0, 0)));
        route.Done(2);
        route.Done(0);
        Assert.Equal(-1, route.Next(Vector3.Zero));
        route.NewRound();
        Assert.Equal(1, route.Rounds);
        Assert.Equal(1, route.Next(Vector3.Zero));
    }
}
