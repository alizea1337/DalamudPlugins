using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Modules.Logbook.Logic;
using Xunit;

namespace Provenance.Tests;

/// <summary>The crafting log's session with a worker that plans several entries together (LogSession batch mode).</summary>
public class LogbookBatchSessionTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;
    private const uint Ore = 1, Log = 2, TimedLog = 3;
    private static readonly LogEntry File = new(11, 300, 9, 20, "Iron File");
    private static readonly LogEntry Saw = new(12, 301, 9, 21, "Iron Saw");
    private static readonly LogEntry Pick = new(13, 302, 9, 22, "Iron Pick");
    private static readonly LogEntry Cane = new(14, 303, 9, 50, "Elder Cane");

    private static LogBatchFacts Needs(uint[] obtain, uint[]? timed = null, uint stack = 0) => new(null,
        obtain.Concat(timed ?? []).ToHashSet(), (timed ?? []).ToHashSet(), stack == 0 ? new HashSet<uint>() : new HashSet<uint> { stack }, 0);

    private sealed class Worker : ILogBatchWorker
    {
        public readonly Dictionary<uint, bool?> Credit = [];
        public readonly Dictionary<uint, LogBatchFacts> Facts = [];
        public readonly List<(uint[] Ids, bool HandBack)> Batches = [];
        public Dictionary<uint, string> Left = [];
        public (TimeSpan Wait, IReadOnlyCollection<uint> Items)? HandBack;
        public LogBatchLimits Room = new(100, 5, null);
        public uint CraftingNow;
        public bool Stopping, Cancelled;
        public bool PausedAfterHunt { get; set; }
        public void ResumeHuntCheck() { PausedAfterHunt = Finished = false; }
        public bool Finished { get; set; }
        public string? Failure { get; set; }
        public bool NeedsReview { get; set; }
        public string Status => "Crafting";
        public bool? Recorded(LogEntry entry) => Credit.GetValueOrDefault(entry.Id, false);
        public LogOpportunity Inspect(LogEntry entry, DateTimeOffset now) => new(TravelCost: entry.Id);
        public void Begin(LogEntry entry, int startingGil) => throw new InvalidOperationException("A batch worker begins with a list.");
        public void Begin(IReadOnlyList<LogEntry> entries, int startingGil, bool handBack)
        {
            Batches.Add((entries.Select(e => e.Id).ToArray(), handBack));
            Stopping = Finished = false;
            Failure = null;
            Left = [];
            HandBack = null;
        }
        public LogBatchFacts Probe(LogEntry entry) => Facts.GetValueOrDefault(entry.Id) ?? Needs([Ore]);
        public IReadOnlyDictionary<uint, string> LeftOut => Left;
        public (TimeSpan Wait, IReadOnlyCollection<uint> Items)? WindowHandBack => HandBack;
        public uint Crafting => CraftingNow;
        public LogBatchLimits Limits() => Room;
        public TimeSpan TimedLead => TimeSpan.FromMinutes(2);
        public void Tick() { }
        public void RequestStop() => Stopping = true;
        public void Cancel() => Cancelled = true;
    }

    private static LogSession Make(Worker worker, params LogEntry[] entries) => new(worker, entries, 5000);

    private static void Frames(LogSession run, DateTimeOffset time, DateTimeOffset? runUntil = null, string? securityStop = null,
        bool sell = false, int free = int.MaxValue)
    {
        for (var i = 0; i < 8; i++) run.Tick(time, 134, runUntil, securityStop, sell, free);
    }

    private static uint[] Ids(params LogEntry[] entries) => entries.Select(e => e.Id).ToArray();

    [Fact]
    public void Several_entries_that_share_materials_start_as_one_batch()
    {
        var worker = new Worker();
        var run = Make(worker, File, Saw, Pick);
        Frames(run, Now);

        Assert.Equal(Ids(File, Saw, Pick), Assert.Single(worker.Batches).Ids);
        Assert.False(worker.Batches[0].HandBack);
        Assert.Contains(run.TakeNotes(), n => n.StartsWith("Planning 3 entries together"));
    }

    [Fact]
    public void Each_entry_in_a_batch_counts_as_recorded_as_soon_as_the_game_confirms_it()
    {
        var worker = new Worker();
        var run = Make(worker, File, Saw, Pick);
        Frames(run, Now);

        worker.Credit[Saw.Id] = true;
        Frames(run, Now.AddMinutes(5));
        Assert.Equal(1, run.Added);
        Assert.Equal([Saw], run.TakeRecorded());
        Assert.False(worker.Stopping);

        worker.Credit[File.Id] = worker.Credit[Pick.Id] = true;
        Frames(run, Now.AddMinutes(6));
        Assert.Equal(3, run.Added);
        Assert.Equal(2, run.TakeRecorded().Count);
        Assert.True(worker.Stopping); // all recorded: the worker is let go
        worker.Finished = true;
        Frames(run, Now.AddMinutes(7));
        Assert.Equal(3, run.Added);
        Assert.False(run.Active);
    }

    [Fact]
    public void The_entry_being_crafted_is_the_current_one()
    {
        var worker = new Worker();
        var run = Make(worker, File, Saw);
        Frames(run, Now);
        Assert.Equal(File, run.Current);
        worker.CraftingNow = Saw.Id;
        Frames(run, Now.AddMinutes(1));
        Assert.Equal(Saw, run.Current);
    }

    [Fact]
    public void A_recipe_the_crafter_skipped_fails_alone_and_the_rest_of_the_batch_counts()
    {
        var worker = new Worker();
        var run = Make(worker, File, Saw, Pick);
        Frames(run, Now);

        worker.Credit[File.Id] = worker.Credit[Pick.Id] = true;
        worker.Left[Saw.Id] = "missing 2× Iron Ingot in your bags";
        worker.Finished = true;
        Frames(run, Now.AddMinutes(10));

        Assert.Equal(2, run.Added);
        Assert.Contains(run.TakeNotes(), n => n == "Iron Saw left out: missing 2× Iron Ingot in your bags.");
        Assert.Single(worker.Batches); // the saw isn't tried again in this pass
        Assert.True(run.Paused);
        Assert.Contains("missing 2× Iron Ingot", run.Status);
    }

    [Fact]
    public void A_failed_batch_retries_its_entries_one_at_a_time()
    {
        var worker = new Worker();
        var run = Make(worker, File, Saw, Pick);
        Frames(run, Now);
        worker.Failure = "The run could not buy Iron Ore.";
        worker.Finished = true;
        Frames(run, Now.AddMinutes(1));

        Assert.Contains(run.TakeNotes(), n => n == "Trying the failed batch's entries one at a time.");
        Assert.Equal(Ids(File), worker.Batches[1].Ids);
        worker.Credit[File.Id] = worker.Finished = true;
        Frames(run, Now.AddMinutes(2));
        Assert.Equal(Ids(Saw), worker.Batches[2].Ids);
        worker.Failure = "Saw: no rotation finishes this craft.";
        worker.Finished = true;
        Frames(run, Now.AddMinutes(3));
        Assert.Equal(Ids(Pick), worker.Batches[3].Ids);
        Assert.All(worker.Batches.Skip(1), b => Assert.False(b.HandBack));
    }

    [Fact]
    public void A_failed_batch_whose_first_entry_fails_alone_the_same_way_fails_them_all()
    {
        var worker = new Worker();
        var run = Make(worker, File, Saw, Pick);
        Frames(run, Now);
        worker.Failure = "Your Blacksmith gearset is missing.";
        worker.Finished = true;
        Frames(run, Now.AddMinutes(1));
        worker.Failure = "Your Blacksmith gearset is missing.";
        worker.Finished = true;
        Frames(run, Now.AddMinutes(2));

        Assert.Equal(2, worker.Batches.Count);
        Assert.True(run.Paused);
        Assert.Contains("gearset is missing", run.Status);
    }

    [Fact]
    public void Pause_mid_batch_finishes_the_current_action_and_resume_plans_again_from_the_bags()
    {
        var worker = new Worker();
        var run = Make(worker, File, Saw, Pick);
        Frames(run, Now);
        worker.Credit[File.Id] = true;
        run.Pause(Now.AddMinutes(1));
        Assert.True(worker.Stopping);
        Assert.False(run.Paused);
        worker.Finished = true;
        Frames(run, Now.AddMinutes(2));
        Assert.True(run.Paused);
        Assert.Equal(1, run.Added);

        worker.Facts[Saw.Id] = Needs([]); // the bags now hold what it needs
        run.Resume(Now.AddMinutes(3));
        Frames(run, Now.AddMinutes(3));
        Assert.Equal(Ids(Saw, Pick), worker.Batches[1].Ids);
    }

    [Fact]
    public void A_batch_that_keeps_recording_entries_is_not_stopped_by_the_action_time_limit()
    {
        var worker = new Worker();
        var run = Make(worker, File, Saw, Pick);
        Frames(run, Now);
        worker.Credit[File.Id] = true;
        Frames(run, Now.AddMinutes(110));
        worker.Credit[Saw.Id] = true;
        Frames(run, Now.AddMinutes(220));
        Frames(run, Now.AddMinutes(300));

        Assert.False(worker.Stopping);
        Assert.True(run.Active);
        Assert.DoesNotContain("too long", run.Status);
        Frames(run, Now.AddMinutes(341));
        Assert.False(run.Active);
        Assert.Contains("too long", run.Status);
    }

    [Fact]
    public void Low_bags_mid_batch_stop_after_the_current_action_sell_and_plan_a_new_batch()
    {
        var seller = new SaleVisit();
        var worker = new Worker();
        var run = new LogSession(worker, [File, Saw, Pick], 5000, sales: seller);
        Frames(run, Now);
        worker.Credit[File.Id] = true;
        run.Tick(Now.AddMinutes(1), 134, securityStop: "Bag reserve", sellOutputs: true, freeSlots: 2);
        Assert.True(worker.Stopping);
        Assert.Equal(0, seller.Visits);
        worker.Finished = true;
        Frames(run, Now.AddMinutes(2), securityStop: "Bag reserve", sell: true, free: 2);
        Assert.Equal(1, run.Added);
        Assert.Equal(1, seller.Visits);
        seller.Finished = true;
        Frames(run, Now.AddMinutes(3), sell: true, free: 20);
        Assert.Equal(Ids(Saw, Pick), worker.Batches[1].Ids);
    }

    private sealed class SaleVisit : ILogSaleVisit
    {
        public bool Available = true;
        public bool Finished { get; set; }
        public int Visits;
        public string? Failure { get; set; }
        public string Status => "Selling Logbook items";
        public bool TryBegin()
        {
            if (!Available) return false;
            Visits++;
            Available = false;
            return true;
        }
        public void Tick() { }
        public void Cancel() { }
    }
}
