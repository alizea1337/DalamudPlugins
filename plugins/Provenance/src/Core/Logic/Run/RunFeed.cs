using System;
using System.Collections.Generic;
using System.Globalization;

namespace Provenance.Core.Logic.Run;

/// <summary>A log line as the Run page lists it: the time only where the minute changes from the line above.</summary>
public readonly record struct RunFeedRow(string Time, string Text, bool Problem);

/// <summary>How much of an activity the Run page shows, and its log as rows.</summary>
public static class RunFeed
{
    /// <summary>
    /// How many next steps a compact view hands over (<c>CompactDetails.Next</c>): the Run page lists them all, the compact
    /// card the first three.
    /// </summary>
    public const int NextSteps = 8;

    /// <summary>How many log lines a compact view hands over: the Run page lists them all, the compact card the first few.</summary>
    public const int LogLines = 30;

    /// <summary>
    /// The newest <see cref="LogLines"/> lines of a run's log kept oldest first (as every module but the order run keeps
    /// it), newest first, for <c>CompactDetails.Log</c>.
    /// </summary>
    public static IReadOnlyList<CompactLine> Latest(IReadOnlyList<CompactLine> appended)
        => CompactText.Latest(appended, newestFirst: false, LogLines, l => l);

    /// <summary>The newest <paramref name="max"/> lines of a log kept newest first, each with its local time ("14:02") where the minute changes.</summary>
    public static IReadOnlyList<RunFeedRow> Rows(IReadOnlyList<CompactLine> newestFirst, int max)
    {
        var rows = new List<RunFeedRow>();
        var last = "";
        for (var i = 0; i < newestFirst.Count && i < max; i++)
        {
            var line = newestFirst[i];
            var time = line.At.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);
            rows.Add(new RunFeedRow(time == last ? "" : time, line.Text, line.Problem));
            last = time;
        }
        return rows;
    }
}

/// <summary>
/// A run's log for the Run page, in the player's words (<c>L</c> texts, never debug lines): oldest first, the last
/// <see cref="Kept"/> lines, a line said twice in a row kept once unless <c>keepRepeats</c>. Each line is stamped
/// in UTC; readers show it in local time. Framework thread.
/// </summary>
public sealed class RunLog(bool keepRepeats = false)
{
    public const int Kept = 50;

    private readonly List<CompactLine> lines = new();

    public IReadOnlyList<CompactLine> Lines => lines;

    public void Add(string text, bool problem = false)
    {
        if (text.Length == 0 || !keepRepeats && lines.Count > 0 && lines[^1].Text == text) return;
        lines.Add(new(DateTime.UtcNow, text, problem));
        if (lines.Count > Kept) lines.RemoveAt(0);
    }

    public void Clear() => lines.Clear();
}
