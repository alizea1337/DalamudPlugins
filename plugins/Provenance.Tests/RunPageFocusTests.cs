using System;
using System.Linq;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

public class RunPageFocusTests
{
    // The modules' views in the order the modules are added: the order run first, then two expedition activities.
    private const int Order = 0, Diadem = 1, Ocean = 2;

    private static CompactClaim[] Claims(bool order = false, bool diadem = false, bool ocean = false) =>
    [
        new CompactClaim(order, Holds: false, LastLoop: null, SetUp: true),
        new CompactClaim(diadem, Holds: false, LastLoop: "diadem", SetUp: true),
        new CompactClaim(ocean, Holds: false, LastLoop: "ocean", SetUp: false),
    ];

    [Fact]
    public void An_order_run_under_way_keeps_the_page()
    {
        var focus = RunFocus.Pick(Claims(order: true, ocean: true), Order, orderBusy: true, orderShowing: true);
        Assert.Equal(new RunFocus(RunShows.Order, Order), focus);
    }

    [Fact]
    public void Another_activity_under_way_shows_in_the_order_runs_place()
    {
        Assert.Equal(new RunFocus(RunShows.Activity, Ocean), RunFocus.Pick(Claims(ocean: true), Order, false, false));
        // A finished order run's result gives way to the activity that started after it.
        Assert.Equal(new RunFocus(RunShows.Activity, Diadem), RunFocus.Pick(Claims(diadem: true), Order, false, orderShowing: true));
    }

    [Fact]
    public void Of_two_activities_under_way_the_later_module_shows()
    {
        Assert.Equal(new RunFocus(RunShows.Activity, Ocean), RunFocus.Pick(Claims(diadem: true, ocean: true), Order, false, false));
    }

    [Fact]
    public void A_finished_order_run_shows_its_result_while_nothing_else_runs()
    {
        Assert.Equal(new RunFocus(RunShows.Order, Order), RunFocus.Pick(Claims(), Order, orderBusy: false, orderShowing: true));
    }

    [Fact]
    public void With_nothing_under_way_the_page_shows_how_to_start()
    {
        // Set up or run last is not enough: only an activity under way takes the page from the order run's preview.
        Assert.Equal(new RunFocus(RunShows.Preview, -1), RunFocus.Pick(Claims(), Order, false, false));
    }

    [Fact]
    public void The_order_runs_own_view_never_counts_as_another_activity()
    {
        // The order view says it is under way a frame before the run's phase does.
        Assert.Equal(new RunFocus(RunShows.Preview, -1), RunFocus.Pick(Claims(order: true), Order, false, false));
    }

    private static readonly DateTime T0 = new(2026, 12, 20, 14, 0, 0, DateTimeKind.Local);

    [Fact]
    public void The_log_shows_a_time_only_where_the_minute_changes()
    {
        var log = new[]
        {
            new CompactLine(T0.AddSeconds(150), "Caught a fish", false),
            new CompactLine(T0.AddSeconds(125), "Cast", false),
            new CompactLine(T0.AddSeconds(70), "Bait changed", true),
            new CompactLine(T0.AddSeconds(10), "Boarded", false),
        };
        var rows = RunFeed.Rows(log, 10);
        Assert.Equal(["14:02", "", "14:01", "14:00"], rows.Select(r => r.Time).ToArray());
        Assert.Equal(["Caught a fish", "Cast", "Bait changed", "Boarded"], rows.Select(r => r.Text).ToArray());
        Assert.True(rows[2].Problem);
    }

    [Fact]
    public void The_log_keeps_the_newest_lines_up_to_the_limit()
    {
        var log = Enumerable.Range(0, 8).Select(i => new CompactLine(T0.AddMinutes(-i), $"line {i}", false)).ToArray();
        var rows = RunFeed.Rows(log, 3);
        Assert.Equal(["line 0", "line 1", "line 2"], rows.Select(r => r.Text).ToArray());
        Assert.Empty(RunFeed.Rows([], 5));
    }
}
