using System;
using Provenance.Core.Logic.Diagnostics;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// The owner's report carried a run's log from 2 December and none of the day's trip lines: the bug report also takes
/// the day's log lines written after the last run's log ended.
/// </summary>
public class DailyLogTailTests
{
    private static readonly DateOnly Day = new(2026, 12, 6);

    private static readonly string[] Today =
    {
        "09:58:00.000 [order] earlier run line",
        "10:19:02.120 [travel] going to a place",
        "10:19:05.400 [nav] no path",
        "10:19:06.000 [travel] trip failed",
    };

    [Fact]
    public void A_last_run_from_another_day_brings_the_whole_tail_of_today()
        => Assert.Equal(Today, DailyLogTail.After(Day, Today, new DateTime(2026, 12, 2, 22, 0, 0), 300));

    [Fact]
    public void Only_lines_after_the_last_run_ended_come_along()
        => Assert.Equal(Today[1..], DailyLogTail.After(Day, Today, new DateTime(2026, 12, 6, 10, 0, 0), 300));

    [Fact]
    public void Nothing_comes_when_the_last_run_has_every_line_already()
        => Assert.Empty(DailyLogTail.After(Day, Today, new DateTime(2026, 12, 6, 10, 19, 6), 300));

    [Fact]
    public void Without_any_run_the_last_lines_come_and_no_more_than_asked()
        => Assert.Equal(Today[2..], DailyLogTail.After(Day, Today, null, 2));

    [Fact]
    public void A_line_without_a_time_goes_with_the_line_before_it()
    {
        string[] lines = { "10:00:00.000 [run] before", "10:30:00.000 [run] after", "  continued text" };
        Assert.Equal(lines[1..], DailyLogTail.After(Day, lines, new DateTime(2026, 12, 6, 10, 10, 0), 300));
    }
}
