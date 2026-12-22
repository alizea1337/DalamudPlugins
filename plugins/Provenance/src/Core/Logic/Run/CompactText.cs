using System;
using System.Collections.Generic;
using System.Linq;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Run;

/// <summary>A line of a run's log as the compact card shows it.</summary>
public readonly record struct CompactLine(DateTime At, string Text, bool Problem);

/// <summary>The words and lists the compact card shows, worked out the same way for every module.</summary>
public static class CompactText
{
    /// <summary>
    /// "23 min left" while an estimate stands, else "12 min so far" while the run has a start, else "". Under a
    /// minute reads "under a minute left" or "just started".
    /// </summary>
    public static string Timing(TimeSpan? left, TimeSpan? elapsed)
    {
        if (left is { } l && l > TimeSpan.Zero) return l.TotalSeconds < 60 ? L("under a minute left") : L($"{Span(l)} left");
        if (elapsed is { } e && e >= TimeSpan.Zero) return e.TotalSeconds < 60 ? L("just started") : L($"{Span(e)} so far");
        return "";
    }

    /// <summary>
    /// What holds a run: the stop waiting for its craft, else the pause, else the pause on its way (<paramref name="pausingText"/>,
    /// as each run finishes something else first). Null while it simply works.
    /// </summary>
    public static string? Held(bool stopping, bool paused, bool pausing, string pausingText)
        => stopping ? L("stopping after this craft") : paused ? L("paused") : pausing ? pausingText : null;

    /// <summary>"7 min", "1 h 05 min".</summary>
    public static string Span(TimeSpan span)
    {
        var minutes = Math.Max(1, (int)Math.Round(span.TotalMinutes));
        return minutes < 60 ? L($"{minutes} min") : L($"{minutes / 60} h {minutes % 60:00} min");
    }

    /// <summary>
    /// The newest <paramref name="count"/> lines, newest first, from a log kept in either order
    /// (<paramref name="newestFirst"/>: the order run keeps its newest first, the other modules append).
    /// </summary>
    public static IReadOnlyList<CompactLine> Latest<T>(IReadOnlyList<T> lines, bool newestFirst, int count, Func<T, CompactLine> line)
    {
        if (lines.Count == 0 || count <= 0) return [];
        var take = Math.Min(count, lines.Count);
        var result = new CompactLine[take];
        for (var i = 0; i < take; i++) result[i] = line(lines[newestFirst ? i : lines.Count - 1 - i]);
        return result;
    }

    /// <summary>The first <paramref name="count"/> of a sequence of steps, read only as far as needed.</summary>
    public static IReadOnlyList<T> First<T>(IEnumerable<T> steps, int count) => steps.Take(count).ToArray();
}
