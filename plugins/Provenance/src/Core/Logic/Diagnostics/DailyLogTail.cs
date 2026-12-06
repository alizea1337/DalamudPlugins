using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Provenance.Core.Logic.Diagnostics;

/// <summary>
/// The part of a day's debug log that no run's log holds: what was written after the last run's log ended (trips and
/// actions outside a run, or everything when the last run was on another day).
/// </summary>
public static class DailyLogTail
{
    private const string TimeFormat = "HH:mm:ss.fff";

    /// <summary>A log line's time, written the same in every language (the reader expects colons).</summary>
    public static string Stamp(DateTime at) => at.ToString(TimeFormat, CultureInfo.InvariantCulture);

    /// <summary>
    /// <see cref="After"/> over several days' logs (oldest day first): the last <paramref name="max"/> lines of them all
    /// written after <paramref name="after"/>, oldest first. Just after midnight the evening before is in yesterday's file.
    /// </summary>
    public static IReadOnlyList<string> Across(IEnumerable<(DateOnly Day, IReadOnlyList<string> Lines)> days, DateTime? after, int max)
    {
        var all = days.SelectMany(d => After(d.Day, d.Lines, after, int.MaxValue).Select(l => (d.Day, Line: l))).ToList();
        var result = new List<string>();
        DateOnly? shown = null;
        // The times alone don't say which day: a date line opens each day's lines.
        foreach (var (day, line) in all.Skip(Math.Max(0, all.Count - max)))
        {
            if (shown != day) result.Add($"---- {day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)} ----");
            shown = day;
            result.Add(line);
        }
        return result;
    }

    /// <summary>How long after midnight yesterday's file is still read (a trip just before midnight).</summary>
    public static readonly TimeSpan AfterMidnight = TimeSpan.FromHours(2);

    /// <summary>
    /// The days whose logs to read, oldest first: today, and yesterday too in the first two hours of the day while the
    /// newest run log (<paramref name="newestRun"/>, null when there's none) is from before today.
    /// </summary>
    public static IReadOnlyList<DateOnly> DaysToRead(DateTime now, DateTime? newestRun)
    {
        var today = DateOnly.FromDateTime(now);
        return now - now.Date < AfterMidnight && !(newestRun >= now.Date) ? new[] { today.AddDays(-1), today } : new[] { today };
    }

    /// <summary>
    /// The lines of <paramref name="day"/>'s log ("HH:mm:ss.fff [area] …") written after <paramref name="after"/> (null:
    /// all of them), the last <paramref name="max"/>, oldest first. A line without a time goes with the line before it.
    /// </summary>
    public static IReadOnlyList<string> After(DateOnly day, IReadOnlyList<string> lines, DateTime? after, int max)
    {
        var kept = new List<string>();
        var newer = after == null;
        foreach (var line in lines)
        {
            if (after is { } end && line.Length >= 12
                && TimeOnly.TryParseExact(line.AsSpan(0, 12), TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
                newer = day.ToDateTime(time) > end;
            if (newer) kept.Add(line);
        }
        return kept.Skip(Math.Max(0, kept.Count - max)).ToList();
    }
}
