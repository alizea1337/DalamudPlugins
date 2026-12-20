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
