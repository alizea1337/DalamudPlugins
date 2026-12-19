using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Provenance.Core.Game;

/// <summary>
/// A detailed log for bug reports: every step and decision of the runs (orders and the Cosmic loop) and the crafter,
/// with the numbers they went by. Each run gets its own file (logs/session-…), so the bug report can carry the whole
/// run that's going and the one before it, even after a crash; a file per day keeps everything besides (a week's
/// worth). No character names go in plain, like the bug report: the one exception, the player who set the Security
/// tripwire off, goes in base64-encoded ("ref …"), which hides it at a glance but decodes for debugging.
/// </summary>
internal static class DebugLog
{
    private const int Kept = 600;
    /// <summary>Most lines of a run the bug report carries (the rest stay in its file).</summary>
    public const int ReportLines = 5000;

    private static readonly object Lock = new();
    private static readonly Queue<string> Lines = new();
    private static string? folder;
    private static bool prepared;
    private static string? current;
    private static string? previous;

    /// <summary>Notes a line: "23:21:35.120 [crafter] …".</summary>
    public static void Write(string area, string text)
    {
        var now = DateTime.Now;
        var line = $"{Logic.Diagnostics.DailyLogTail.Stamp(now)} [{area}] {text}";
        lock (Lock)
        {
            Lines.Enqueue(line);
            while (Lines.Count > Kept) Lines.Dequeue();
            try
            {
                Prepare();
                if (folder == null) return;
                File.AppendAllText(DayFile(folder, now), line + Environment.NewLine);
                if (current != null) File.AppendAllText(current, line + Environment.NewLine);
            }
            catch
            {
                // A log that can't be written mustn't stop anything.
            }
        }
    }

    /// <summary>A run starts: from here its lines go to a file of its own ("order", "cosmic").</summary>
    public static void BeginSession(string what)
    {
        lock (Lock)
        {
            try
            {
                Prepare();
                if (folder == null) return;
                if (current != null) previous = current;
                current = Path.Combine(folder, $"session-{DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture)}-{what}.log");
            }
            catch
            {
                current = null;
            }
        }
        EmptySpotEvidence.Log.Clear(); // the report's empty-spot evidence belongs to this run
        Write("session", $"{what} started, Provenance {CoreContext.Version}");
    }

    /// <summary>The last lines in memory, oldest first.</summary>
    public static IReadOnlyList<string> Recent(int count)
    {
        lock (Lock) return Lines.Skip(Math.Max(0, Lines.Count - count)).ToList();
    }

    /// <summary>
    /// The run going (or the last one this session) and the one before it, each with its name and lines (the last
    /// <see cref="ReportLines"/>). After a restart the newest file on disk is the one before, so a run that ended in
    /// a crash comes along too.
    /// </summary>
    public static List<(string Name, IReadOnlyList<string> Lines, int Total)> Sessions()
    {
        var result = new List<(string, IReadOnlyList<string>, int)>();
        lock (Lock)
        {
            try
            {
                Prepare();
                foreach (var file in new[] { current, previous }.Where(f => f != null && File.Exists(f)).Distinct())
                {
                    var all = File.ReadAllLines(file!);
                    result.Add((Path.GetFileNameWithoutExtension(file!), all.Skip(Math.Max(0, all.Length - ReportLines)).ToList(), all.Length));
                }
            }
            catch
            {
                // Without the files there's still the lines in memory.
            }
        }
        return result;
    }

    /// <summary>
    /// The day's lines that no run's file holds: those written after the newest run file was last written to (all of
    /// them when there's none), the last <paramref name="max"/>, oldest first, yesterday's too in the first two hours of a day
    /// while the newest run file is from before today (a report just after midnight). Trips and actions outside a run only go to the day's file.
    /// </summary>
    public static IReadOnlyList<string> TodayAfterLastRun(int max)
    {
        lock (Lock)
        {
            try
            {
                Prepare();
                if (folder == null) return Array.Empty<string>();
                var now = DateTime.Now;
                var newest = new[] { current, previous }.Where(f => f != null && File.Exists(f))
                    .Select(f => (DateTime?)File.GetLastWriteTime(f!)).Max();
                var days = new List<(DateOnly, IReadOnlyList<string>)>();
                foreach (var day in Logic.Diagnostics.DailyLogTail.DaysToRead(now, newest))
                {
                    var file = DayFile(folder, day.ToDateTime(TimeOnly.MinValue));
                    if (File.Exists(file)) days.Add((day, File.ReadAllLines(file)));
                }
                return Logic.Diagnostics.DailyLogTail.Across(days, newest, max);
            }
            catch
            {
                return Array.Empty<string>();
            }
        }
    }

    /// <summary>The day's log file (the date written the same in every language).</summary>
    private static string DayFile(string folder, DateTime day)
        => Path.Combine(folder, $"provenance-{day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.log");

    /// <summary>The log folder; old files cleared out, and the newest run's file from before (a restart, a crash) remembered.</summary>
    private static void Prepare()
    {
        if (prepared) return;
        prepared = true;
        var dir = Path.Combine(Services.PluginInterface.ConfigDirectory.FullName, "logs");
        Directory.CreateDirectory(dir);
        folder = dir; // a file that can't be cleared out (locked by a viewer) must not turn the log off
        foreach (var f in Directory.GetFiles(dir, "*.log"))
            if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-7)) TryDelete(f);
        var sessions = Directory.GetFiles(dir, "session-*.log").OrderBy(f => f).ToList();
        // Keep the last 40 runs' files.
        foreach (var f in sessions.Take(Math.Max(0, sessions.Count - 40))) TryDelete(f);
        previous = sessions.LastOrDefault(File.Exists);
    }

    private static void TryDelete(string file)
    {
        try { File.Delete(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
