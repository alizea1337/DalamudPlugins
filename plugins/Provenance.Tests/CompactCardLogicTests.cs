using System;
using System.Linq;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

public class CompactCardLogicTests
{
    [Theory]
    [InlineData(23 * 60, null, "23 min left")]
    [InlineData(65 * 60, null, "1 h 05 min left")]
    [InlineData(30, null, "under a minute left")]
    [InlineData(null, 12 * 60, "12 min so far")]
    [InlineData(null, 20, "just started")]
    [InlineData(0, 5 * 60, "5 min so far")]
    [InlineData(null, null, "")]
    public void Timing_prefers_the_estimate_then_the_time_so_far(int? leftSeconds, int? elapsedSeconds, string expected)
    {
        TimeSpan? left = leftSeconds is { } l ? TimeSpan.FromSeconds(l) : null;
        TimeSpan? elapsed = elapsedSeconds is { } e ? TimeSpan.FromSeconds(e) : null;
        Assert.Equal(expected, CompactText.Timing(left, elapsed));
    }

    [Theory]
    [InlineData(false, false, false, null)]
    [InlineData(false, false, true, "pausing after this node")]
    [InlineData(false, true, false, "paused")]
    [InlineData(true, false, false, "stopping after this craft")]
    // A stop asked for during a pause on its way is what happens next; a pause in place is over any still on its way.
    [InlineData(true, false, true, "stopping after this craft")]
    [InlineData(false, true, true, "paused")]
    [InlineData(true, true, true, "stopping after this craft")]
    public void What_holds_a_run_is_its_stop_then_its_pause_then_the_pause_on_its_way(bool stopping, bool paused, bool pausing, string? expected)
        => Assert.Equal(expected, CompactText.Held(stopping, paused, pausing, "pausing after this node"));

    private static readonly DateTime T0 = new(2026, 12, 5, 14, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Latest_reads_the_newest_lines_from_an_appended_log()
    {
        var log = new[] { "a", "b", "c" };
        var latest = CompactText.Latest(log, newestFirst: false, 2, t => new CompactLine(T0, t, false));
        Assert.Equal(new[] { "c", "b" }, latest.Select(l => l.Text));
    }

    [Fact]
    public void Latest_reads_the_newest_lines_from_a_newest_first_log()
    {
        var log = new[] { "c", "b", "a" };
        var latest = CompactText.Latest(log, newestFirst: true, 2, t => new CompactLine(T0, t, false));
        Assert.Equal(new[] { "c", "b" }, latest.Select(l => l.Text));
    }

    [Fact]
    public void Latest_of_an_empty_log_is_empty() =>
        Assert.Empty(CompactText.Latest(Array.Empty<string>(), false, 2, t => new CompactLine(T0, t, false)));

    private static void Settle(RowMotion motion, string[] keys, bool reduce = false)
    {
        for (var i = 0; i < 200; i++) motion.Update(keys, 1 / 60f, reduce);
    }

    [Fact]
    public void The_first_rows_show_in_place_at_once()
    {
        var motion = new RowMotion();
        motion.Update(["A", "B"], 1 / 60f, false);
        Assert.All(motion.Rows, r => Assert.Equal(1f, r.Alpha));
        Assert.Equal(new[] { 0f, 1f }, motion.Rows.Select(r => r.Slot));
    }

    [Fact]
    public void A_step_that_moves_up_keeps_its_row_and_glides_to_the_new_slot()
    {
        var motion = new RowMotion();
        Settle(motion, ["A", "B", "C"]);
        var b = motion.Rows.Single(r => r.Key == "B");
        motion.Update(["B", "C", "D"], 1 / 60f, false);
        Assert.Same(b, motion.Rows.Single(r => r.Key == "B"));
        Assert.InRange(b.Slot, 0.01f, 0.99f); // on its way from slot 1 to slot 0
        Settle(motion, ["B", "C", "D"]);
        Assert.Equal(0f, b.Slot);
    }

    [Fact]
    public void A_finished_step_fades_out_drifting_up_and_a_new_one_fades_in()
    {
        var motion = new RowMotion();
        Settle(motion, ["A", "B", "C"]);
        motion.Update(["B", "C", "D"], 1 / 60f, false);
        var a = motion.Rows.Single(r => r.Key == "A");
        var d = motion.Rows.Single(r => r.Key == "D");
        Assert.True(a.Leaving);
        Assert.True(a.Slot < 0f);
        Assert.InRange(d.Alpha, 0.01f, 0.99f);
        Settle(motion, ["B", "C", "D"]);
        Assert.DoesNotContain(motion.Rows, r => r.Key == "A");
        Assert.Equal(1f, motion.Rows.Single(r => r.Key == "D").Alpha);
    }

    [Fact]
    public void Reduce_motion_jumps_rows_to_their_slots_and_keeps_the_fades()
    {
        var motion = new RowMotion();
        Settle(motion, ["A", "B"], reduce: true);
        motion.Update(["B", "C"], 1 / 60f, reduceMotion: true);
        Assert.Equal(0f, motion.Rows.Single(r => r.Key == "B").Slot);
        var a = motion.Rows.Single(r => r.Key == "A");
        Assert.Equal(0f, a.Slot); // fades where it was, no drift
        Assert.InRange(motion.Rows.Single(r => r.Key == "C").Alpha, 0.01f, 0.99f);
    }

    [Fact]
    public void Reset_shows_the_next_list_at_once()
    {
        var motion = new RowMotion();
        Settle(motion, ["A"]);
        motion.Reset();
        motion.Update(["X", "Y"], 1 / 60f, false);
        Assert.Equal(2, motion.Rows.Count);
        Assert.All(motion.Rows, r => Assert.Equal(1f, r.Alpha));
    }
}
