using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Fishing;
using Xunit;

namespace Provenance.Tests;

public class FishTimerTests
{
    // ------------------------------------------------------------------ the cast clock

    private static CastClock Clock(params (RodPhase Phase, double At)[] frames)
    {
        var clock = new CastClock();
        foreach (var (phase, at) in frames) clock.Observe(phase, at);
        return clock;
    }

    [Fact]
    public void Before_any_cast_the_clock_shows_nothing()
    {
        var clock = Clock((RodPhase.Idle, 0), (RodPhase.Ready, 1));
        Assert.Equal(CastClockState.None, clock.Read(2).State);
    }

    [Fact]
    public void A_cast_starts_the_clock_and_it_runs_while_the_line_is_out()
    {
        var clock = Clock((RodPhase.Ready, 10), (RodPhase.CastingOut, 11), (RodPhase.LineOut, 12));
        var reading = clock.Read(15.5);
        Assert.Equal(CastClockState.Running, reading.State);
        Assert.Equal(4.5, reading.Seconds, 3);
    }

    [Fact]
    public void A_bite_freezes_the_clock_and_hooking_keeps_it_frozen()
    {
        var clock = Clock((RodPhase.Ready, 0), (RodPhase.CastingOut, 1), (RodPhase.LineOut, 2), (RodPhase.Bite, 13), (RodPhase.Busy, 14));
        var reading = clock.Read(20);
        Assert.Equal(CastClockState.Bit, reading.State);
        Assert.Equal(12, reading.Seconds, 3);
    }

    [Fact]
    public void Between_casts_the_last_cast_stays_shown()
    {
        var clock = Clock((RodPhase.Ready, 0), (RodPhase.CastingOut, 1), (RodPhase.Bite, 9), (RodPhase.Busy, 10), (RodPhase.Ready, 14));
        var reading = clock.Read(30);
        Assert.Equal(CastClockState.Bit, reading.State);
        Assert.Equal(8, reading.Seconds, 3);
    }

    [Fact]
    public void Reeling_in_without_a_bite_stops_the_clock_where_it_was()
    {
        var clock = Clock((RodPhase.Ready, 0), (RodPhase.CastingOut, 1), (RodPhase.LineOut, 2), (RodPhase.Busy, 21), (RodPhase.Ready, 23));
        var reading = clock.Read(40);
        Assert.Equal(CastClockState.Ended, reading.State);
        Assert.Equal(20, reading.Seconds, 3);
    }

    [Fact]
    public void A_lure_or_the_line_settling_never_restarts_the_clock()
    {
        // The lure animations read as LineOut; CastingOut to LineOut is the same cast.
        var clock = Clock((RodPhase.Ready, 0), (RodPhase.CastingOut, 1), (RodPhase.LineOut, 2), (RodPhase.LineOut, 6), (RodPhase.LineOut, 8));
        Assert.Equal(9, clock.Read(10).Seconds, 3);
    }

    [Fact]
    public void A_mooch_straight_after_the_catch_is_a_new_cast()
    {
        var clock = Clock((RodPhase.Ready, 0), (RodPhase.CastingOut, 1), (RodPhase.Bite, 9), (RodPhase.Busy, 10), (RodPhase.CastingOut, 15));
        var reading = clock.Read(17);
        Assert.Equal(CastClockState.Running, reading.State);
        Assert.Equal(2, reading.Seconds, 3);
    }

    [Fact]
    public void Nothing_after_a_bite_but_a_new_cast_restarts_the_clock()
    {
        var clock = Clock((RodPhase.Ready, 0), (RodPhase.CastingOut, 1), (RodPhase.Bite, 9), (RodPhase.LineOut, 10), (RodPhase.Busy, 11));
        var reading = clock.Read(20);
        Assert.Equal(CastClockState.Bit, reading.State);
        Assert.Equal(8, reading.Seconds, 3);
    }

    [Fact]
    public void A_missed_casting_frame_still_starts_the_clock_when_the_line_is_out()
    {
        var clock = Clock((RodPhase.Ready, 0), (RodPhase.LineOut, 3));
        Assert.Equal(CastClockState.Running, clock.Read(5).State);
        Assert.Equal(2, clock.Read(5).Seconds, 3);
    }

    [Fact]
    public void Putting_the_rod_away_clears_the_clock()
    {
        var clock = Clock((RodPhase.Ready, 0), (RodPhase.CastingOut, 1), (RodPhase.Bite, 5), (RodPhase.Busy, 6), (RodPhase.Idle, 9));
        Assert.Equal(CastClockState.None, clock.Read(10).State);
    }

    [Fact]
    public void Each_new_cast_is_counted_once()
    {
        var clock = Clock((RodPhase.Ready, 0), (RodPhase.CastingOut, 1), (RodPhase.LineOut, 2), (RodPhase.Bite, 5), (RodPhase.Busy, 6),
            (RodPhase.CastingOut, 8), (RodPhase.LineOut, 9));
        Assert.Equal(2, clock.Casts);
    }

    // ------------------------------------------------------------------ the rows

    private const uint Ragworm = 2585, Lugworm = 2586, Lure = FishingIds.VersatileLure;
    private const long Hour = 175_000; // one Eorzea hour in real milliseconds
    private static readonly (uint, int)[] Table = { (1, 100) };
    private static readonly DateTimeOffset Noon = DateTimeOffset.FromUnixTimeMilliseconds(12 * Hour);

    private static FishInfo Fish(uint id, (float, float)? bite, uint bait = Ragworm, uint[]? mooch = null, int predators = 0,
        Uptime? window = null, bool ocean = false, bool spear = false, uint[]? weather = null)
        => new(id, spear, bait, mooch ?? Array.Empty<uint>(),
            predators > 0 ? new[] { (900u, predators) } : Array.Empty<(uint, int)>(), 0, window, weather ?? Array.Empty<uint>(),
            Array.Empty<uint>(), HookSet.Precise, Tug.Weak, false, "None", SpearSize.Unknown, SpearSpeed.Unknown, 0, ocean, false,
            Array.Empty<uint>(), bite);

    private static FishTimerConditions On(uint bait, bool mooching = false, bool intuition = false, VoyageTime? voyage = null, uint? weather = null)
        => new(bait, mooching, intuition, Noon, Table, voyage, weather);

    private static FishFit FitOf(FishTimerBoard board, uint id) => board.Rows.Single(r => r.Fish.ItemId == id).Fit;

    [Fact]
    public void Rows_go_by_when_the_fish_starts_biting_with_unknown_bite_times_after_the_known_ones()
    {
        var board = FishTimer.Build(new[] { Fish(1, (12, 20)), Fish(2, null), Fish(3, (4, 30)), Fish(4, (4, 9)) }, On(Ragworm));
        Assert.Equal(new uint[] { 4, 3, 1, 2 }, board.Rows.Select(r => r.Fish.ItemId));
    }

    [Fact]
    public void Fish_that_bite_on_other_bait_follow_the_fitting_ones_and_those_that_cannot_bite_come_last()
    {
        var closed = new Uptime(2 * Hour, 22 * Hour, 0); // 00:00-02:00 ET, closed at noon
        var board = FishTimer.Build(new[] { Fish(1, (3, 5), window: closed), Fish(2, (4, 6), bait: Lugworm), Fish(3, (20, 25)) }, On(Ragworm));
        Assert.Equal(new uint[] { 3, 2, 1 }, board.Rows.Select(r => r.Fish.ItemId));
        Assert.Equal(new[] { FishFit.Fits, FishFit.OtherBait, FishFit.WindowClosed }, board.Rows.Select(r => r.Fit));
    }

    [Fact]
    public void Versatile_lure_fits_every_fish_caught_with_tackle()
    {
        var board = FishTimer.Build(new[] { Fish(1, (3, 5), bait: Lugworm), Fish(2, (3, 5), mooch: new uint[] { 1 }) }, On(Lure));
        Assert.Equal(FishFit.Fits, FitOf(board, 1));
        Assert.Equal(FishFit.OtherBait, FitOf(board, 2));
    }

    [Fact]
    public void A_mooch_fits_the_fish_mooched_with_the_fish_on_the_line()
    {
        var fish = new[] { Fish(1, (3, 5)), Fish(2, (8, 12), mooch: new uint[] { 1 }), Fish(3, (8, 12), mooch: new uint[] { 1, 7 }) };
        var board = FishTimer.Build(fish, On(1, mooching: true));
        Assert.Equal(FishFit.OtherBait, FitOf(board, 1));
        Assert.Equal(FishFit.Fits, FitOf(board, 2));
        Assert.Equal(FishFit.OtherBait, FitOf(board, 3));
    }

    [Fact]
    public void A_mooch_with_an_unknown_fish_dims_no_mooched_fish()
    {
        var board = FishTimer.Build(new[] { Fish(1, (3, 5)), Fish(2, (8, 12), mooch: new uint[] { 1 }) }, On(0, mooching: true));
        Assert.Equal(FishFit.OtherBait, FitOf(board, 1));
        Assert.Equal(FishFit.Fits, FitOf(board, 2));
    }

    [Fact]
    public void Unknown_bait_dims_nothing()
    {
        var board = FishTimer.Build(new[] { Fish(1, (3, 5), bait: Lugworm) }, On(0));
        Assert.Equal(FishFit.Fits, FitOf(board, 1));
    }

    [Fact]
    public void A_fish_behind_fishers_intuition_bites_only_while_it_is_up()
    {
        var fish = new[] { Fish(1, (3, 5), predators: 3) };
        Assert.Equal(FishFit.NeedsIntuition, FitOf(FishTimer.Build(fish, On(Ragworm)), 1));
        Assert.Equal(FishFit.Fits, FitOf(FishTimer.Build(fish, On(Ragworm, intuition: true)), 1));
    }

    [Fact]
    public void A_timed_fish_says_when_it_opens_or_how_long_it_stays_open()
    {
        var later = new Uptime(2 * Hour, 22 * Hour, 14 * Hour);  // 14:00-16:00 ET
        var now = new Uptime(4 * Hour, 20 * Hour, 10 * Hour);    // 10:00-14:00 ET
        var board = FishTimer.Build(new[] { Fish(1, (3, 5), window: later), Fish(2, (3, 5), window: now), Fish(3, (3, 5)) }, On(Ragworm));
        var closed = board.Rows.Single(r => r.Fish.ItemId == 1);
        Assert.Equal(FishFit.WindowClosed, closed.Fit);
        Assert.Equal(TimeSpan.FromMilliseconds(2 * Hour), closed.OpensIn);
        var open = board.Rows.Single(r => r.Fish.ItemId == 2);
        Assert.Equal(TimeSpan.FromMilliseconds(2 * Hour), open.Left);
        Assert.Null(open.OpensIn);
        var always = board.Rows.Single(r => r.Fish.ItemId == 3);
        Assert.Null(always.Left);
        Assert.Null(always.OpensIn);
    }

    [Fact]
    public void On_the_boat_the_stops_time_of_day_and_weather_decide()
    {
        var night = Fish(1, (3, 5), ocean: true) with { Voyage = new VoyageCatch(10, VoyageTime.Night, 1) };
        var rainy = Fish(2, (3, 5), ocean: true, weather: new uint[] { 7 });
        var any = Fish(3, (3, 5), ocean: true) with { Voyage = new VoyageCatch(10, VoyageTime.Always, 1) };
        var board = FishTimer.Build(new[] { night, rainy, any }, On(Ragworm, voyage: VoyageTime.Day, weather: 2));
        Assert.Equal(FishFit.WrongVoyageTime, FitOf(board, 1));
        Assert.Equal(FishFit.WindowClosed, FitOf(board, 2));
        Assert.Equal(FishFit.Fits, FitOf(board, 3));
        Assert.Null(board.Rows.Single(r => r.Fish.ItemId == 2).OpensIn);
    }

    [Fact]
    public void Spearfish_need_no_bait()
    {
        var board = FishTimer.Build(new[] { Fish(1, null, bait: 0, spear: true) }, On(Ragworm));
        Assert.Equal(FishFit.Fits, FitOf(board, 1));
    }

    [Fact]
    public void A_row_holds_the_marker_while_it_is_inside_the_fishs_bite_window()
    {
        var row = FishTimer.Build(new[] { Fish(1, (8, 14)) }, On(Ragworm)).Rows[0];
        Assert.False(row.Holds(7.9));
        Assert.True(row.Holds(8));
        Assert.True(row.Holds(14));
        Assert.False(row.Holds(14.1));
        Assert.False(FishTimer.Build(new[] { Fish(2, null) }, On(Ragworm)).Rows[0].Holds(5));
    }

    // ------------------------------------------------------------------ the scale

    [Theory]
    [InlineData(32f, 35f)]
    [InlineData(35f, 35f)]
    [InlineData(9f, 20f)]
    [InlineData(94f, 45f)]
    public void The_scale_covers_the_latest_bite_at_the_spot_in_steps_of_five_within_limits(float latest, float scale)
    {
        var board = FishTimer.Build(new[] { Fish(1, (2, 6)), Fish(2, (3, latest), bait: Lugworm) }, On(Ragworm));
        Assert.Equal(scale, board.Scale);
    }

    [Fact]
    public void A_spot_without_bite_times_gets_a_middle_scale_and_ticks_every_five_seconds()
    {
        var board = FishTimer.Build(new[] { Fish(1, null) }, On(Ragworm));
        Assert.Equal(30f, board.Scale);
        Assert.Equal(new[] { 5, 10, 15, 20, 25 }, board.Ticks);
    }

    [Fact]
    public void Positions_on_the_bar_stay_inside_it()
    {
        var board = FishTimer.Build(new[] { Fish(1, (2, 38)) }, On(Ragworm));
        Assert.Equal(0.5f, board.At(20), 3);
        Assert.Equal(1f, board.At(55));
        Assert.Equal(0f, board.At(-1));
    }
    // ------------------------------------------------------------------ the spot

    private static FishingSpotInfo Spot(uint id, uint territory, params Vector3[] stands)
        => new(id, territory, false, 0, 0, 0, stands.Select(v => (v.X, v.Y, v.Z, 0f)).ToList(), 0);

    [Fact]
    public void The_cast_lines_place_picks_the_spot_of_that_name_in_this_zone()
    {
        var here = Spot(10, 132, new Vector3(0, 0, 0));
        var elsewhere = Spot(11, 400, new Vector3(0, 0, 0));
        Assert.Equal(10u, FishTimerSpot.Pick(new[] { elsewhere, here }, new[] { here }, 132, null)?.Id);
    }

    [Fact]
    public void Two_spots_of_one_name_in_the_zone_go_by_the_nearest_recorded_place_to_stand()
    {
        var a = Spot(20, 132, new Vector3(100, 0, 0));
        var b = Spot(21, 132, new Vector3(-50, 0, 0), new Vector3(5, 0, 0));
        Assert.Equal(21u, FishTimerSpot.Pick(new[] { a, b }, new[] { a, b }, 132, new Vector3(0, 0, 0))?.Id);
        Assert.Equal(20u, FishTimerSpot.Pick(new[] { a, b }, new[] { a, b }, 132, null)?.Id);
    }

    [Fact]
    public void One_spot_of_that_name_elsewhere_in_the_data_still_counts()
    {
        var only = Spot(30, 900, new Vector3(0, 0, 0));
        Assert.Equal(30u, FishTimerSpot.Pick(new[] { only }, Array.Empty<FishingSpotInfo>(), 132, null)?.Id);
    }

    [Fact]
    public void Without_a_cast_line_the_nearest_spot_in_reach_counts()
    {
        var near = Spot(40, 132, new Vector3(10, 0, 0));
        var far = Spot(41, 132, new Vector3(300, 0, 0));
        Assert.Equal(40u, FishTimerSpot.Pick(Array.Empty<FishingSpotInfo>(), new[] { far, near }, 132, new Vector3(0, 0, 0))?.Id);
        Assert.Null(FishTimerSpot.Pick(Array.Empty<FishingSpotInfo>(), new[] { far }, 132, new Vector3(0, 0, 0)));
        Assert.Null(FishTimerSpot.Pick(Array.Empty<FishingSpotInfo>(), new[] { near }, 132, null));
    }

    // ------------------------------------------------------------------ spearfishing

    [Fact]
    public void A_spearfish_row_lights_up_while_a_fish_of_its_size_and_speed_swims_in_a_lane()
    {
        var fish = Fish(1, null, bait: 0, spear: true) with { Size = SpearSize.Large, Speed = SpearSpeed.Fast };
        var row = FishTimer.Build(new[] { fish }, On(0)).Rows[0];
        Assert.True(row.SwimsIn(new[] { (2, 300), (3, 350) }));
        Assert.False(row.SwimsIn(new[] { (3, 300) }));
        Assert.False(FishTimer.Build(new[] { Fish(2, null, bait: 0, spear: true) }, On(0)).Rows[0].SwimsIn(new[] { (0, 0) }));
    }
    // ------------------------------------------------------------------ the uptime note

    [Theory]
    [InlineData(34.0, null, "34 min left")]
    [InlineData(61.0, null, "over 1 h left")]
    [InlineData(0.5, null, "under 1 min left")]
    [InlineData(null, 12.0, "in 12 min")]
    [InlineData(null, 200.0, "in 3 h")]
    [InlineData(null, null, "")]
    public void The_uptime_note_is_short(double? leftMinutes, double? opensInMinutes, string note)
    {
        var row = new FishTimerRow(Fish(1, (3, 5)), opensInMinutes == null ? FishFit.Fits : FishFit.WindowClosed,
            opensInMinutes is { } o ? TimeSpan.FromMinutes(o) : null, leftMinutes is { } l ? TimeSpan.FromMinutes(l) : null);
        Assert.Equal(note, FishTimerText.Uptime(row));
    }
}

