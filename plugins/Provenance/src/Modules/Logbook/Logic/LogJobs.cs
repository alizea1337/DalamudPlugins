using System.Collections.Generic;
using System.Linq;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Logbook.Logic;

/// <summary>One job's share of a log: how many entries it has, how many are still missing and how many the game gave no record for.</summary>
internal readonly record struct JobTally(uint JobId, int Total, int Missing, int Unread = 0)
{
    public int Completed => Total - Missing - Unread;
    public bool Complete => Total > 0 && Completed == Total;
}

/// <summary>The selected log and jobs, and progress on each crafter.</summary>
internal static class LogJobs
{
    // Sightseeing is another activity. Keep the last Logbook selection while its tab is open.
    public static (LogKind Kind, bool SameRun) Compact(LogKind? selected, LogKind run, bool active,
        GatheringLogJobs picked, GatheringLogJobs started)
    {
        var kind = active ? run : selected ?? run;
        return (kind, active || kind == run && (kind != LogKind.Gathering || picked == started));
    }

    /// <summary>The crafter jobs (Carpenter to Culinarian), in the game's order.</summary>
    public static readonly uint[] Crafters = [8, 9, 10, 11, 12, 13, 14, 15];

    /// <summary>
    /// The entries of the picked jobs; every entry when none are picked. An entry shared by two jobs counts for
    /// either.
    /// </summary>
    public static IReadOnlyList<LogEntry> Pick(IReadOnlyList<LogEntry> entries, IReadOnlyCollection<uint> picked)
        => picked.Count == 0 ? entries
            : entries.Where(e => picked.Contains(e.JobId) || e.OtherJobId != 0 && picked.Contains(e.OtherJobId)).ToArray();

    /// <summary>
    /// Each of <paramref name="jobs"/> with its total entries and the ones still missing, from the whole log
    /// (<paramref name="entries"/>) and its missing part. Entries whose state couldn't be read count as neither; an
    /// entry shared by two jobs counts for each.
    /// </summary>
    public static IReadOnlyList<JobTally> Tally(IReadOnlyList<LogEntry> entries, IReadOnlyList<LogEntry> missing, IEnumerable<uint> jobs,
        IReadOnlyList<LogEntry>? unread = null)
    {
        // An entry shared by two jobs counts for both, as it does when picking (Pick).
        static IEnumerable<uint> Jobs(LogEntry e) => e.OtherJobId != 0 && e.OtherJobId != e.JobId ? [e.JobId, e.OtherJobId] : [e.JobId];
        static Dictionary<uint, int> Count(IReadOnlyList<LogEntry> of) => of.SelectMany(Jobs).GroupBy(j => j).ToDictionary(g => g.Key, g => g.Count());
        var (totals, open, unknown) = (Count(entries), Count(missing), Count(unread ?? []));
        return jobs.Select(j => new JobTally(j, totals.GetValueOrDefault(j), open.GetValueOrDefault(j), unknown.GetValueOrDefault(j))).ToArray();
    }

    /// <summary>
    /// The one class a compact count shows: the class of the entry being worked on, else the first picked; null when
    /// neither is a crafter in <paramref name="tally"/> (the count then covers the whole log).
    /// </summary>
    public static JobTally? Shown(IReadOnlyList<JobTally> tally, uint current, IReadOnlyList<uint> picked)
    {
        foreach (var job in picked.Count == 0 ? [current] : (IEnumerable<uint>)[current, .. picked])
            if (job != 0 && tally.FirstOrDefault(t => t.JobId == job) is { JobId: not 0 } hit) return hit;
        return null;
    }

    /// <summary>What to say once the picked job's part of the Gathering Log is done; null with both, which cover the whole log.</summary>
    public static string? DoneText(GatheringLogJobs picked)
        => (picked switch { GatheringLogJobs.Miner => L("Miner"), GatheringLogJobs.Botanist => L("Botanist"), _ => null }) is { } job
            ? L($"All {job} entries in this log are complete.") : null;

    /// <summary>Whether the picked jobs still have a missing entry a run can work on (not one that needs a voyage).</summary>
    public static bool CanStart(LogProgress progress, IReadOnlyCollection<uint> picked)
        => Pick(progress.Missing, picked).Any(e => e.Expedition == null);
}
