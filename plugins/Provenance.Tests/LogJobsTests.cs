using System;
using System.Linq;
using Provenance.Modules.Logbook.Logic;
using Xunit;

namespace Provenance.Tests;

public class LogJobsTests
{
    private const uint Carpenter = 8, Blacksmith = 9, Weaver = 13;
    private static LogEntry Entry(uint id, uint job, uint other = 0) => new(id, 1000 + id, job, 10, "Item " + id, other);

    private static readonly LogEntry[] Log =
    [
        Entry(1, Carpenter), Entry(2, Carpenter), Entry(3, Blacksmith), Entry(4, Weaver), Entry(5, Weaver),
    ];

    [Fact]
    public void Picking_no_job_works_through_the_whole_log() =>
        Assert.Equal(5, LogJobs.Pick(Log, Array.Empty<uint>()).Count);

    [Fact]
    public void Picking_jobs_works_only_through_their_logs()
    {
        var picked = LogJobs.Pick(Log, new[] { Carpenter, Weaver });
        Assert.Equal(new uint[] { 1, 2, 4, 5 }, picked.Select(e => e.Id));
    }

    [Fact]
    public void An_entry_shared_by_two_jobs_counts_for_either()
    {
        var shared = new[] { Entry(9, Blacksmith, other: Carpenter) };
        Assert.Single(LogJobs.Pick(shared, new[] { Carpenter }));
    }

    [Fact]
    public void The_tally_counts_each_jobs_entries_and_what_is_missing()
    {
        var tally = LogJobs.Tally(Log, new[] { Log[1], Log[4] }, new[] { Carpenter, Blacksmith, Weaver, 15u });
        Assert.Equal(new JobTally(Carpenter, 2, 1), tally[0]);
        Assert.Equal(new JobTally(Blacksmith, 1, 0), tally[1]);
        Assert.Equal(new JobTally(Weaver, 2, 1), tally[2]);
        Assert.Equal(new JobTally(15, 0, 0), tally[3]);
        Assert.Equal(1, tally[0].Completed);
    }

    [Fact]
    public void Entries_the_game_gave_no_record_for_are_not_shown_as_done()
    {
        var scan = new LogScan(Log);
        var progress = scan.Advance(10, e => e.Id switch { 1 => null, 2 => false, _ => true })!;
        Assert.Equal(1, progress.Unread);
        var tally = LogJobs.Tally(Log, progress.Missing, new[] { Carpenter, Weaver }, progress.UnreadEntries);
        Assert.Equal(new JobTally(Carpenter, 2, 1, Unread: 1), tally[0]);
        Assert.Equal(0, tally[0].Completed);
        Assert.False(tally[0].Complete);
        Assert.True(tally[1].Complete);
        Assert.False(new JobTally(15, 0, 0).Complete);
    }

    [Fact]
    public void An_entry_shared_by_two_jobs_counts_for_both_in_the_tally()
    {
        var shared = new[] { Entry(9, Blacksmith, other: Carpenter) };
        var tally = LogJobs.Tally(shared, shared, new[] { Carpenter, Blacksmith });
        Assert.Equal(new JobTally(Carpenter, 1, 1), tally[0]);
        Assert.Equal(new JobTally(Blacksmith, 1, 1), tally[1]);
    }

    [Fact]
    public void A_run_can_start_only_when_the_picked_jobs_have_something_missing()
    {
        var progress = new LogProgress(5, 4, 0, new[] { Log[3] });
        Assert.True(LogJobs.CanStart(progress, new[] { Weaver }));
        Assert.False(LogJobs.CanStart(progress, new[] { Carpenter }));
        Assert.True(LogJobs.CanStart(progress, Array.Empty<uint>()));
    }

    [Fact]
    public void Leaving_out_voyages_drops_only_the_ocean_fishing_catches()
    {
        LogEntry[] log = [Entry(1, 18), Entry(2, 18) with { Expedition = "Ocean Fishing" }, Entry(3, 18)];
        Assert.Equal(new uint[] { 1, 3 }, LogFilter.Ashore(log, leaveOutVoyages: true).Select(e => e.Id).ToArray());
        Assert.Same(log, LogFilter.Ashore(log, leaveOutVoyages: false));
    }

    [Fact]
    public void The_compact_count_is_the_class_being_worked_on_else_the_first_picked()
    {
        JobTally[] tally = [new(Carpenter, 400, 100), new(Blacksmith, 380, 0), new(Weaver, 390, 20)];
        Assert.Equal(Weaver, LogJobs.Shown(tally, current: Weaver, picked: [Carpenter, Weaver])!.Value.JobId);
        Assert.Equal(Carpenter, LogJobs.Shown(tally, current: 0, picked: [Carpenter, Weaver])!.Value.JobId);
        Assert.Null(LogJobs.Shown(tally, current: 0, picked: []));
        Assert.Null(LogJobs.Shown(tally, current: 16, picked: []));
    }
}
