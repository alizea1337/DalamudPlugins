using System;
using System.Collections.Generic;
using Provenance.Core.Logic.Gathering;
using Xunit;

namespace Provenance.Tests;

public class TimedGpReserveTests
{
    [Fact]
    public void TheEarliestWindowIsTakenAmongTheCurrentJobsItemsOnly()
    {
        (uint, TimeSpan)[] windows = [(1, TimeSpan.FromMinutes(2)), (2, TimeSpan.FromMinutes(8)), (3, TimeSpan.FromMinutes(5))];
        Assert.Equal(3u, TimedGpReserve.Earliest(windows, id => id != 1)!.Value.ItemId);
        Assert.Equal(1u, TimedGpReserve.Earliest(windows, _ => true)!.Value.ItemId);
        Assert.Null(TimedGpReserve.Earliest(windows, _ => false));
    }

    private static readonly TimeSpan Soon = TimeSpan.FromMinutes(5);

    [Fact]
    public void No_timed_node_in_the_plan_keeps_nothing()
        => Assert.Equal(GpReserve.Free(700), TimedGpReserve.Decide(true, null, 600, 700, 900));

    [Fact]
    public void A_window_beyond_fifteen_minutes_keeps_nothing()
        => Assert.Equal(GpReserve.Free(700), TimedGpReserve.Decide(true, TimeSpan.FromMinutes(15) + TimeSpan.FromSeconds(1), 600, 700, 900));

    [Fact]
    public void A_window_within_fifteen_minutes_spends_only_the_surplus()
    {
        // Opens now: nothing regenerates, 800 GP now, 600 needed.
        var r = TimedGpReserve.Decide(true, TimeSpan.Zero, 600, 800, 900);
        Assert.Equal(new GpReserve(ReserveKind.Kept, 200, 600), r);
        // Exactly at the horizon counts as within.
        Assert.Equal(ReserveKind.None, TimedGpReserve.Decide(true, TimedGpReserve.Horizon, 600, 800, 900).Kind);
    }

    [Fact]
    public void Regeneration_until_the_window_reduces_what_is_kept()
    {
        // 60 s gives 100 GP: 800 + 100 - 600 = 300 may go, 500 are kept.
        var r = TimedGpReserve.Decide(true, TimeSpan.FromSeconds(60), 600, 800, 900);
        Assert.Equal(new GpReserve(ReserveKind.Kept, 300, 500), r);
    }

    [Fact]
    public void Spendable_never_exceeds_the_current_gp()
    {
        // 500 GP now, 10 minutes gives 1000: the need is covered, all 500 may go, nothing is kept.
        Assert.Equal(GpReserve.Free(500), TimedGpReserve.Decide(true, TimeSpan.FromMinutes(10), 600, 500, 900));
    }

    [Fact]
    public void When_regeneration_covers_the_need_everything_is_spendable()
        => Assert.Equal(GpReserve.Free(0), TimedGpReserve.Decide(true, TimeSpan.FromMinutes(10), 600, 0, 900));

    [Fact]
    public void A_rotation_above_the_maximum_gp_keeps_nothing_and_says_so()
        => Assert.Equal(new GpReserve(ReserveKind.Unaffordable, 700, 0), TimedGpReserve.Decide(true, Soon, 950, 700, 900));

    [Fact]
    public void A_need_that_regeneration_cannot_reach_by_the_window_keeps_nothing_and_says_so()
    {
        // Opens in 30 s: 50 GP back, 100 + 50 < 600.
        Assert.Equal(new GpReserve(ReserveKind.Unaffordable, 100, 0), TimedGpReserve.Decide(true, TimeSpan.FromSeconds(30), 600, 100, 900));
    }

    [Fact]
    public void The_setting_off_keeps_nothing()
        => Assert.Equal(GpReserve.Free(800), TimedGpReserve.Decide(false, TimeSpan.Zero, 600, 800, 900));

    [Fact]
    public void A_window_already_open_counts_as_now()
        => Assert.Equal(new GpReserve(ReserveKind.Kept, 200, 600), TimedGpReserve.Decide(true, TimeSpan.FromSeconds(-40), 600, 800, 900));

    [Fact]
    public void A_rotation_with_no_gp_cost_needs_nothing()
        => Assert.Equal(GpReserve.Free(800), TimedGpReserve.Decide(true, Soon, 0, 800, 900));

    [Fact]
    public void Rotation_need_is_the_peak_cost_less_what_each_gather_gives_back()
    {
        var costs = new Dictionary<GatherAction, int> { [GatherAction.Yield2] = 500, [GatherAction.Bountiful] = 100, [GatherAction.Gift2] = 100 };
        // Yield2 (500), gather (-5), Bountiful (+100: 595), gather: peak 595.
        var rotation = new[] { GatherAction.Yield2, GatherAction.Gather, GatherAction.Bountiful, GatherAction.Gather, GatherAction.Gather };
        Assert.Equal(595, TimedGpReserve.RotationNeed(rotation, costs, 5));
        Assert.Equal(0, TimedGpReserve.RotationNeed(new[] { GatherAction.Gather, GatherAction.Gather }, costs, 5));
        // Gathers before the buff pay for part of it.
        Assert.Equal(490, TimedGpReserve.RotationNeed(new[] { GatherAction.Gather, GatherAction.Yield2, GatherAction.Gather }, costs, 10));
    }
}
