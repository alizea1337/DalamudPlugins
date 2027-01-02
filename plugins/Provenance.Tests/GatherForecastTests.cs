using System;
using System.Collections.Frozen;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Gathering;
using Xunit;

namespace Provenance.Tests;

public class GatherForecastTests
{
    private static GatherForecastInput Node(params (GatherAction Action, int Cost)[] learned) => new()
    {
        ItemId = 101, Job = 16, Level = 100, MaxGp = 800, Gp = 795, Integrity = 4, Yield = 2,
        SuccessChance = 100, BountifulYield = 3, Learned = learned.ToFrozenDictionary(t => t.Action, t => t.Cost),
    };

    [Fact]
    public async Task Fresh_node_caps_GP_and_starts_each_sample_at_the_same_point()
    {
        var forecast = await GatherForecast.Prepare(Node(), CancellationToken.None);
        var random = new Random(41);
        Assert.Equal(new GatherForecastSample(8, 0, 800), forecast.Sample(random));
        Assert.Equal(new GatherForecastSample(8, 0, 800), forecast.Sample(random));
    }

    [Theory]
    [InlineData(100, 14, 200, 18)]
    [InlineData(0, 0, 100, 94)]
    public async Task A_missed_hit_does_not_pay_for_the_next_Bountiful(int chance, int quantity, int spent, int gp)
    {
        var node = Node((GatherAction.Bountiful, 100)) with { Gp = 194, SuccessChance = chance };
        var forecast = await GatherForecast.Prepare(node, default);
        Assert.Equal(new GatherForecastSample(quantity, spent, gp), forecast.Sample(new Random(5)));
    }

    [Theory]
    [InlineData(false, 16, 400, 224)]
    [InlineData(true, 18, 600, 24)]
    public async Task Regular_nodes_favour_GP_efficiency_and_timed_nodes_spend_for_total_yield(bool timed, int quantity, int spent, int gp)
    {
        var node = Node((GatherAction.Bountiful, 100), (GatherAction.Yield2, 500)) with { Gp = 600, MaxGp = 600, BountifulYield = 2, Timed = timed };
        var forecast = await GatherForecast.Prepare(node, default);
        Assert.Equal(new GatherForecastSample(quantity, spent, gp), forecast.Sample(new Random(5)));
    }

    [Fact]
    public async Task Gifts_and_Tidings_improve_only_hits_eligible_for_a_boon()
    {
        var node = Node((GatherAction.Gift1, 50), (GatherAction.Gift2, 100), (GatherAction.Tidings, 200))
            with { Timed = true, Gp = 350, BoonChance = 60 };
        var cap = await GatherForecast.Prepare(node, default);
        Assert.Equal(new GatherForecastSample(16, 350, 24), cap.Sample(new Roll(99)));
        var none = await GatherForecast.Prepare(node with { BoonChance = 0 }, default);
        Assert.Equal(new GatherForecastSample(8, 0, 374), none.Sample(new Roll(0)));
    }

    [Theory]
    [InlineData(true, 49, 12, 36)]
    [InlineData(true, 50, 10, 30)]
    [InlineData(false, 0, 10, 30)]
    public async Task Restoring_a_hit_can_unlock_one_free_Wise_when_learned(bool wise, int roll, int quantity, int gp)
    {
        var node = Node((GatherAction.SolidAge, 300)) with { Timed = true, Gp = 300, Wise = wise };
        var forecast = await GatherForecast.Prepare(node, default);
        Assert.Equal(new GatherForecastSample(quantity, 300, gp), forecast.Sample(new Roll(roll)));
    }

    [Fact]
    public async Task A_boon_and_extra_attempts_always_replay_with_the_same_seed()
    {
        var node = Node((GatherAction.Yield1, 400), (GatherAction.SolidAge, 300))
            with { Timed = true, Gp = 700, Wise = true, BoonChance = 43, SuccessChance = 75 };
        var forecast = await GatherForecast.Prepare(node, default);
        var left = new Random(341);
        var right = new Random(341);
        for (var i = 0; i < 200; i++)
            Assert.Equal(forecast.Sample(left), forecast.Sample(right));
    }

    [Fact]
    public async Task Missing_with_Bountiful_uses_it_up_even_if_the_next_hit_succeeds()
    {
        var node = Node((GatherAction.Bountiful, 100)) with { Gp = 100, SuccessChance = 50 };
        var forecast = await GatherForecast.Prepare(node, default);
        Assert.Equal(new GatherForecastSample(6, 100, 18), forecast.Sample(new Roll(0, first: 99)));
    }

    private sealed class Roll(int value, int? first = null) : Random
    {
        private bool started;

        public override int Next(int maxValue)
        {
            if (started) return value;
            started = true;
            return first ?? value;
        }
    }

    [Fact]
    public async Task Out_of_range_settings_do_not_reach_the_solver()
    {
        var node = Node();
        foreach (var invalid in new[]
        {
            node with { ItemId = 2 }, node with { Job = 18 }, node with { Level = 0 }, node with { Gp = -1 }, node with { Gp = 801 },
            node with { MaxGp = 9999 }, node with { Yield = 0 }, node with { Yield = 21 }, node with { Integrity = 9 },
            node with { SuccessChance = 101 }, node with { BoonChance = -1 }, node with { BountifulYield = 4 },
            Node((GatherAction.SolidAge, 150)), Node((GatherAction.SolidAge, 0)),
        })
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => GatherForecast.Prepare(invalid, default));
    }

    [Fact]
    public async Task Cancelled_regular_filler_does_not_skip_cancellation()
    {
        var node = Node((GatherAction.Bountiful, 100));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => GatherForecast.Prepare(node, new CancellationToken(true)));
    }

    [Theory]
    [InlineData(79, 20)]
    [InlineData(80, 24)]
    public async Task Only_successful_hits_restore_GP_at_the_players_level(int level, int endGp)
    {
        var node = Node() with { Level = level, Gp = 0, BoonChance = 100, SuccessChance = 60 };
        var forecast = await GatherForecast.Prepare(node, default);
        Assert.Equal(new GatherForecastSample(12, 0, endGp), forecast.Sample(new Roll(59)));
        Assert.Equal(new GatherForecastSample(0, 0, 0), forecast.Sample(new Roll(60)));
    }

    [Fact]
    public void Node_selection_keeps_the_job_and_the_matching_item_level_together()
    {
        var miner = new GatherPoint(1, 21, 100, 16, 20, false, 0, 0, 26, false);
        var timed = new GatherPoint(3, 25, 115, 17, 25, true, 0, 0, 28, false);
        var botanist = timed with { PointId = 4, Level = 30, GatheringItemLevel = 32, Timed = false };
        GatherPoint[] points = [miner, timed, botanist, miner with { PointId = 2, Level = 5, Hidden = true }];
        Assert.Equal(miner, GatherForecastSource.Find(points, 16));
        Assert.Equal(botanist, GatherForecastSource.Find(points, 17));
        Assert.Equal(timed, GatherForecastSource.Find(points, 17, 25));
        Assert.Null(GatherForecastSource.Find(points, 16, 15));
        Assert.Null(GatherForecastSource.Find(points, 18));
        Assert.Null(GatherForecastSource.Find([miner with { GatheringItemLevel = 0 }], 16));
    }

    [Fact]
    public void Off_job_estimates_require_reliable_stats_for_that_job_at_the_current_level()
    {
        var saved = new JobStats { ClassJobId = 17, Level = 75, GearsetNumber = 1, Source = StatSource.GearAndBase, Stats = [500, 450, 600] };
        Assert.True(JobStats.CanForecast(saved, 17, 75));
        Assert.False(JobStats.CanForecast(saved, 16, 75));
        Assert.False(JobStats.CanForecast(saved, 17, 76));
        saved.Source = StatSource.GearOnly;
        Assert.False(JobStats.CanForecast(saved, 17, 75));
        saved.Source = StatSource.Measured;
        Assert.True(JobStats.CanForecast(saved, 17, 75));
        saved.Stats = [500, 450];
        Assert.False(JobStats.CanForecast(saved, 17, 75));
    }

    [Fact]
    public void No_visits_have_no_yield_or_GP_statistics()
        => Assert.Equal(default(GatherSummary), GatherSummary.From([]));

    [Fact]
    public void A_single_visit_reports_gross_GP_spending_even_if_hits_partly_refilled_it()
    {
        // The player entered with 500 GP, spent 100, regained 24 and left with 424.
        var summary = GatherSummary.From([new GatherForecastSample(11, 100, 424)]);
        Assert.Equal(new GatherSummary(11, 11, 11, 100, 424), summary);
    }

    [Fact]
    public void Misses_count_in_the_limits_and_mean_and_the_GP_means_are_independent()
    {
        var summary = GatherSummary.From([new(5, 100, 406), new(0, 100, 400), new(12, 200, 324), new(10, 0, 524)]);
        Assert.Equal(new GatherSummary(0, 12, 6.75, 100, 413.5), summary);
    }

    [Fact]
    public void The_crafting_snapshot_also_requires_matching_measured_or_complete_stats()
    {
        var job = new JobStats { ClassJobId = 10, Level = 100, GearsetNumber = 3, Source = StatSource.Measured, Stats = [5400, 4900, 690] };
        Assert.True(JobStats.CanForecast(job, 10, 100));
        Assert.False(JobStats.CanForecast(job, 14, 100));
        Assert.False(JobStats.CanForecast(job, 10, 99));
        job.Stats[0] = 0;
        Assert.False(JobStats.CanForecast(job, 10, 100));
    }
}
