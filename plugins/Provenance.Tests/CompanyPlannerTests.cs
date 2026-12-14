using System;
using System.Linq;
using System.Collections.Generic;
using Provenance.Modules.GrandCompany.Logic;
using Xunit;

namespace Provenance.Tests;

public class CompanyPlannerTests
{
    private static readonly CompanyRequest Carpenter = new(8, 510, 1, false, 300, 1000);
    private static readonly CompanyRequest Miner = new(16, 520, 10, true, 400, 2000);
    private static readonly CompanyRequest Fisher = new(18, 530, 3, true, 200, 800);
    private static readonly CompanyLevel Learning = new(49, 50, 5000);
    private static readonly CompanyLevel Capped = new(50, 50, 0);
    private static readonly CompanySelection All = new(true, true);

    private static CompanyDay Day(params CompanyRequest[] rows) => new(1, DateTimeOffset.UnixEpoch.AddDays(1), rows);

    [Fact]
    public void Stars_jobs_and_levelling_combine_without_letting_locked_or_unrelated_jobs_in()
    {
        var day = Day(Carpenter, Miner, Fisher, Miner with { JobId = 17 }, Miner with { JobId = 19 });
        CompanyLevel Level(uint job) => job switch { 16 => Capped, 17 => default, _ => Learning };
        Assert.Equal([Carpenter, Miner, Fisher], new CompanyPlan(day, All, Level).Requests);
        var starred = All with { BonusOnly = true, ExcludedJobs = CompanySelection.JobBit(18) };
        Assert.Equal(Miner, Assert.Single(new CompanyPlan(day, starred, Level).Requests));
        Assert.False(starred.IncludesJob(18));
        Assert.Empty(new CompanyPlan(day, starred with { Levelling = true }, Level).Requests);
        Assert.Empty(new CompanyPlan(day, starred with { Provisioning = false }, Level).Requests);
    }

    [Fact]
    public void Newly_capped_jobs_are_left_alone_after_preparation_and_new_jobs_are_never_added()
    {
        var level = Learning;
        var plan = new CompanyPlan(Day(Carpenter), All with { Levelling = true }, _ => level);
        Assert.Equal(CompanyStep.Prepare, plan.Next(Day(Carpenter), _ => 0, false).Step);
        level = Capped;
        Assert.Equal(CompanyStep.Done, plan.Next(Day(Carpenter, Miner), _ => 99, true).Step);
        Assert.Equal([Carpenter.JobId], plan.CappedJobs);
        Assert.Equal(0, plan.Total);
        Assert.Empty(plan.Pending);
    }

    [Fact]
    public void Rechecking_a_capped_job_does_not_shrink_the_total_twice_or_drop_a_confirmed_hand_in()
    {
        var level = Learning;
        var plan = new CompanyPlan(Day(Carpenter, Miner, Fisher), All with { Levelling = true },
            id => id == Fisher.JobId ? Learning : level);
        plan.Confirm(Carpenter.JobId);
        level = Capped;
        for (var i = 0; i < 2; i++)
        {
            var next = plan.Next(Day(Carpenter, Miner, Fisher), _ => 99, true);
            Assert.Equal(CompanyStep.HandIn, next.Step);
            Assert.Equal(Fisher, Assert.Single(next.Requests));
            Assert.Equal([Miner.JobId], plan.CappedJobs);
            Assert.Equal(2, plan.Total);
        }
    }

    [Fact]
    public void The_officer_cannot_unstar_a_selected_request_and_still_get_the_item()
    {
        var plan = new CompanyPlan(Day(Miner), All with { BonusOnly = true }, _ => Learning);
        Assert.Equal(CompanyStep.Changed, plan.Next(Day(Miner with { Bonus = false }), _ => 99, true).Step);
    }

    [Fact]
    public void Excluding_every_job_disables_start_even_with_both_categories_ticked()
    {
        var none = All with { ExcludedJobs = Enumerable.Range(8, 11).Sum(j => CompanySelection.JobBit((uint)j)) };
        Assert.False(none.AnyJob);
        Assert.True((none with { ExcludedJobs = none.ExcludedJobs ^ CompanySelection.JobBit(18) }).AnyJob);
    }

    [Fact]
    public void Hand_in_what_fits_defers_an_expensive_ready_job_then_leaves_it_for_a_single_cap_check()
    {
        var expensive = Miner with { Seals = 550 };
        var day = Day(expensive, Carpenter, Fisher);
        CompanyStock Stock(uint item) => item == Fisher.ItemId ? default : new CompanyStock().Add(10, false);
        var normal = new CompanyPlan(day, All, _ => Learning);
        Assert.Equal(expensive, Assert.Single(normal.Next(day, Stock, false, 0, 400).Requests));
        var plan = new CompanyPlan(day, All with { FitsFirst = true }, _ => Learning);
        Assert.Equal(Carpenter, Assert.Single(plan.Next(day, Stock, false, 0, 400).Requests));
        Assert.Equal([Carpenter, expensive, Fisher], plan.Pending);
        plan.Confirm(Carpenter.JobId);
        Assert.Equal(expensive, Assert.Single(plan.Next(day, Stock, false, 0, 100).Requests));
        Assert.Equal([expensive, Fisher], plan.Pending);
        Assert.Equal(CompanyStep.Prepare, plan.Next(Day(Carpenter, Fisher), Stock, false, 0, 100).Step);
    }

    [Fact]
    public void A_full_normal_stack_can_save_HQ_without_combining_fragments_or_downgrading_when_only_HQ_fits()
    {
        var day = Day(Miner with { Seals = 550 }, Carpenter);
        var both = new CompanyStock().Add(10, true).Add(10, false);
        var choices = All with { FitsFirst = true };
        var plan = new CompanyPlan(day, choices, _ => Learning);
        Assert.Equal(Miner.JobId, Assert.Single(plan.Next(day, _ => both, false, 0, 400).Requests).JobId);
        var save = new CompanyPlan(day, choices with { PreferNormal = true }, _ => Learning);
        var next = save.Next(day, _ => both, false, 0, 400);
        Assert.Equal(Carpenter, Assert.Single(next.Requests));
        Assert.False(next.HighQuality);
        var partial = new CompanyStock().Add(2, false).Add(2, false).Add(3, true);
        var larger = Day(Carpenter with { Quantity = 3 });
        Assert.True(new CompanyPlan(larger, choices with { PreferNormal = true }, _ => Learning)
            .Next(larger, _ => partial, false, 0, 1000).HighQuality);
    }

    [Fact]
    public void Starred_seals_are_already_doubled_and_the_projection_counts_HQ_and_allowance_once()
    {
        var stock = new CompanyStock().Add(10, true);
        var estimate = new CompanyEstimate(Carpenter with { Bonus = true }, stock, Learning, 10, false);
        Assert.Equal(330u, estimate.Reward(false).Seals);
        Assert.Equal(660u, estimate.Reward(true).Seals);
        Assert.Equal(40d, estimate.Expected.LevelPercent);
        Assert.Equal(2000L, estimate.Expected.Experience);
        var provision = new CompanyEstimate(Miner, stock, Capped, 10, false);
        Assert.Equal(440u, provision.Expected.Seals);
        Assert.Equal(0L, provision.Expected.Experience);
        Assert.Null(provision.Expected.LevelPercent);
        var unknown = new CompanyEstimate(Carpenter, default, Learning with { FullLevel = 0 }, -1, false);
        Assert.Null(unknown.Expected.LevelPercent);
        Assert.Null(unknown.Expected.Seals);
    }

    [Fact]
    public void Preview_tracks_remaining_room_in_delivery_order_and_never_treats_an_unknown_as_free()
    {
        var ready = new CompanyStock().Add(10, false);
        var rows = new[] { Miner with { Seals = 550 }, Carpenter, Fisher };
        var forecast = CompanyForecast.Build(rows, _ => Learning, _ => ready, All with { FitsFirst = true }, 0, 400);
        Assert.Equal([Carpenter, rows[0], Fisher], forecast.Select(f => f.Estimate.Request));
        Assert.Equal([100L, -450L, -650L], forecast.Select(f => f.RoomAfter));
        var unknown = CompanyForecast.Build(rows, _ => Learning, _ => ready, All with { FitsFirst = true }, -1, 400);
        Assert.Equal(rows, unknown.Select(f => f.Estimate.Request));
        Assert.All(unknown, f => Assert.Null(f.RoomAfter));
    }

    [Fact]
    public void Neither_seals_nor_a_stale_row_alone_confirms_a_hand_in()
    {
        var proof = new CompanyHandIn(Carpenter, true, 3, 500, 10);
        Assert.Null(proof.Verify(Day(Carpenter), 2, 1160, 2500));
        Assert.Null(proof.Verify(Day(), 3, 1160, 2500));
        Assert.Null(proof.Verify(Day(), 2, 500, 1999));
        Assert.Equal(660u, proof.Verify(Day(), 2, 1160, 1999)?.Seals);
        Assert.True(proof.Verify(Day(), 2, 1160, 1999)?.HighQuality);
    }

    [Fact]
    public void A_delayed_officer_list_still_allows_two_seconds_for_the_seal_balance()
    {
        var proof = new CompanyHandIn(Carpenter, true, 1, 500, 0);
        Assert.Null(proof.Verify(Day(Carpenter), 0, 500, 3000));
        Assert.Null(proof.Verify(Day(), 1, 500, 4000));
        Assert.Null(proof.Verify(Day(), 0, 500, 5000));
        Assert.Null(proof.Verify(Day(), 0, 500, 6999));
        Assert.Equal(600u, proof.Verify(Day(), 0, 1100, 7000)?.Seals);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(500)]
    [InlineData(600)]
    [InlineData(1101)]
    public void A_late_or_unrelated_seal_change_yields_an_unconfirmed_payout_without_retrying(int held)
    {
        var proof = new CompanyHandIn(Carpenter, true, 1, 500, 0);
        Assert.Null(proof.Verify(Day(), 0, (uint)held, 2000));
        Assert.Null(proof.Verify(Day(), 0, (uint)held, 3999));
        var receipt = proof.Verify(Day(), 0, (uint)held, 4000);
        Assert.NotNull(receipt);
        Assert.Null(receipt.Seals);
        var plan = new CompanyPlan(Day(Carpenter), All, _ => Learning);
        plan.Confirm(receipt.Request.JobId);
        Assert.Equal(CompanyStep.Done, plan.Next(Day(Carpenter), _ => 99, false).Step);
    }

    [Theory]
    [InlineData(225)]
    [InlineData(226)]
    public void Both_roundings_of_the_allowance_are_valid_receipts(int change)
    {
        var proof = new CompanyHandIn(Carpenter with { Seals = 205 }, false, 1, 500, 10);
        Assert.Equal((uint)change, proof.Verify(Day(), 0, 500u + (uint)change, 1000)?.Seals);
    }

    [Fact]
    public void A_saved_list_is_prepared_from_only_while_the_seals_are_as_when_it_was_saved()
    {
        // A hand-in made by hand (or seals earned or spent since) changes the seals: the run then reads the officer's list first.
        const ulong character = ulong.MaxValue - 11;
        var day = Day(Carpenter) with { Reset = DateTimeOffset.UnixEpoch.AddDays(2).AddHours(20), HeldSeals = 12_000 };
        var restored = DalamudConfigJson.Reload(new Dictionary<ulong, CompanyDay> { [character] = day });
        var visit = CompanyDay.Recall(restored, character, day.Company, day.Reset.ToUnixTimeSeconds() - 1)!;
        Assert.True(visit.SealsUnchanged(12_000));
        Assert.False(visit.SealsUnchanged(12_205));
        Assert.False(visit.SealsUnchanged(null));
        Assert.False((visit with { HeldSeals = null }).SealsUnchanged(12_000));
    }

    [Fact]
    public void Officer_visits_survive_the_Dalamud_config_round_trip()
    {
        const ulong character = ulong.MaxValue - 10;
        var day = Day(Carpenter, Miner) with { Reset = DateTimeOffset.UnixEpoch.AddDays(2).AddHours(20) };
        var cache = new Dictionary<ulong, CompanyDay> { [character] = day, [20] = day with { Requests = [] } };
        var restored = DalamudConfigJson.Reload(cache);
        var now = day.Reset.ToUnixTimeSeconds() - 1;
        var visit = Assert.IsType<CompanyDay>(CompanyDay.Recall(restored, character, day.Company, now));
        Assert.Equal(day.Reset, visit.Reset);
        Assert.Equal([Carpenter, Miner], visit.Requests);
        Assert.Empty(CompanyDay.Recall(restored, 20, day.Company, now)!.Requests);
        Assert.Null(CompanyDay.Recall(DalamudConfigJson.Reload(new Dictionary<ulong, CompanyDay>()), character, day.Company, now));
        Assert.Null(CompanyDay.Recall(null, character, day.Company, now));
    }

    [Fact]
    public void The_last_confirmed_visit_is_only_shown_for_its_character_company_and_allowance()
    {
        var day = Day(Carpenter) with { Reset = DateTimeOffset.UnixEpoch.AddDays(2).AddHours(20) };
        var cache = new Dictionary<ulong, CompanyDay> { [10] = day, [20] = day with { Requests = [] } };
        var reset = day.Reset.ToUnixTimeSeconds();
        Assert.Null(CompanyDay.Recall(cache, 0, 1, reset - 1));
        Assert.Null(CompanyDay.Recall(cache, 30, 1, reset - 1));
        Assert.Null(CompanyDay.Recall(cache, 10, 2, reset - 1));
        Assert.Null(CompanyDay.Recall(cache, 10, 1, reset));
        Assert.Null(CompanyDay.Recall(cache, 10, 1, reset - 86401));
        Assert.Equal(day, CompanyDay.Recall(cache, 10, 1, reset - 86400));
        Assert.Empty(CompanyDay.Recall(cache, 20, 1, reset - 1)!.Requests);
        cache[10] = day with { Requests = [Carpenter, Carpenter] };
        Assert.Null(CompanyDay.Recall(cache, 10, 1, reset - 1));
        cache[10] = day with { Requests = [Carpenter with { ItemId = 0 }] };
        Assert.Null(CompanyDay.Recall(cache, 10, 1, reset - 1));
    }

    [Fact]
    public void Only_selected_rows_count_towards_totals_and_an_unknown_allowance_is_not_zero()
    {
        var day = Day(Carpenter, Miner, Fisher);
        CompanyLevel Level(uint job) => job == Miner.JobId ? Capped : Learning;
        CompanyStock Stock(uint item) => new CompanyStock().Add(10, true);
        var selected = All with { ExcludedJobs = CompanySelection.JobBit(Fisher.JobId) };
        var known = CompanyPreview.Build(day, Level, Stock, selected, 10, 500);
        Assert.Equal(1100L, known.Seals);
        Assert.Equal(2000L, known.Experience);
        Assert.Equal(2, known.Rows.Count);
        Assert.Equal(-600L, known.Rows[^1].RoomAfter);
        var unknown = CompanyPreview.Build(day, Level, Stock, selected, -1, null);
        Assert.Null(unknown.Seals);
        Assert.Null(unknown.Rows[0].RoomAfter);
        var none = CompanyPreview.Build(day, Level, Stock, selected with { BonusOnly = true, Levelling = true }, 0, null);
        Assert.Empty(none.Rows);
        Assert.Equal(0L, none.Experience);
    }
}
