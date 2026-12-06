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
                && TimeOnly.TryParseExact(line.AsSpan(0, 12), "HH:mm:ss.fff", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
                newer = day.ToDateTime(time) > end;
            if (newer) kept.Add(line);
        }
        return kept.Skip(Math.Max(0, kept.Count - max)).ToList();
    }
}
