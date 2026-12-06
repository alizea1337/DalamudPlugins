using System;
using System.Collections.Generic;
using System.Globalization;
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
    public void Just_after_midnight_yesterdays_lines_after_the_last_run_come_too()
    {
        // A report at 00:10 on a trip at 23:50: the trip is in yesterday's file.
        string[] yesterday = { "22:00:00.000 [order] run line", "23:50:00.000 [travel] going to a place" };
        string[] today = { "00:05:00.000 [nav] no path" };
        var days = new[] { (Day.AddDays(-1), (IReadOnlyList<string>)yesterday), (Day, (IReadOnlyList<string>)today) };
        // The times alone don't say which day: a date line opens each day.
        Assert.Equal(new[] { "---- 2026-12-05 ----", yesterday[1], "---- 2026-12-06 ----", today[0] },
            DailyLogTail.Across(days, new DateTime(2026, 12, 5, 22, 30, 0), 300));
        Assert.Equal(new[] { "---- 2026-12-06 ----", today[0] }, DailyLogTail.Across(days, new DateTime(2026, 12, 6, 0, 1, 0), 300));
        Assert.Equal(new[] { "---- 2026-12-06 ----", today[0] }, DailyLogTail.Across(days, null, 1));
    }

    [Fact]
    public void Yesterdays_file_is_read_only_in_the_first_two_hours_of_a_day_after_a_run_from_before_it()
    {
        var yesterdayRun = new DateTime(2026, 12, 5, 22, 0, 0);
        Assert.Equal(new[] { Day.AddDays(-1), Day }, DailyLogTail.DaysToRead(new DateTime(2026, 12, 6, 0, 10, 0), yesterdayRun));
        Assert.Equal(new[] { Day.AddDays(-1), Day }, DailyLogTail.DaysToRead(new DateTime(2026, 12, 6, 0, 10, 0), null));
        // An ordinary afternoon without a run: today only, not 250 of yesterday's lines.
        Assert.Equal(new[] { Day }, DailyLogTail.DaysToRead(new DateTime(2026, 12, 6, 15, 0, 0), yesterdayRun));
        Assert.Equal(new[] { Day }, DailyLogTail.DaysToRead(new DateTime(2026, 12, 6, 0, 10, 0), new DateTime(2026, 12, 6, 0, 5, 0)));
    }

    [Fact]
    public void Times_are_written_the_same_in_every_language_and_read_back()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            // Finnish writes the time with dots ("10.19.02"), which the log reader wouldn't know.
            CultureInfo.CurrentCulture = new CultureInfo("fi-FI");
            Assert.NotEqual(":", CultureInfo.CurrentCulture.DateTimeFormat.TimeSeparator);
            var stamp = DailyLogTail.Stamp(new DateTime(2026, 12, 6, 10, 19, 2, 120));
            Assert.Equal("10:19:02.120", stamp);
            Assert.Single(DailyLogTail.After(Day, new[] { stamp + " [travel] trip" }, new DateTime(2026, 12, 6, 10, 0, 0), 300));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void A_line_without_a_time_goes_with_the_line_before_it()
    {
        string[] lines = { "10:00:00.000 [run] before", "10:30:00.000 [run] after", "  continued text" };
        Assert.Equal(lines[1..], DailyLogTail.After(Day, lines, new DateTime(2026, 12, 6, 10, 10, 0), 300));
    }
}
