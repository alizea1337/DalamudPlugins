using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Crafting;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Run;
using Provenance.Core.Logic.SavedPlaces;
using Provenance.Modules.Logbook.Logic;
using Provenance.Modules.Orders.Logic;
using Xunit;

namespace Provenance.Tests;

/// <summary>The crafting log's session with a worker that plans several entries together (LogSession batch mode).</summary>
public partial class LogbookBatchSessionTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;
    private const uint Ore = 1, Log = 2, TimedLog = 3;
    private static readonly LogEntry File = new(11, 300, 9, 21, "Iron File");
    private static readonly LogEntry Saw = new(12, 301, 9, 22, "Iron Saw");
    private static readonly LogEntry Pick = new(13, 302, 9, 23, "Iron Pick");
    private static readonly LogEntry Cane = new(5, 303, 9, 30, "Elder Cane");

    private static LogBatchFacts Needs(uint[] obtain, uint[]? timed = null, uint stack = 0) => new(null,
        obtain.Concat(timed ?? []).ToHashSet(), (timed ?? []).ToHashSet(), BagStacks.AllAtOnce(stack == 0 ? new HashSet<uint>() : new HashSet<uint> { stack }), 0);

    private sealed class Worker : ILogBatchWorker
    {
        public readonly Dictionary<uint, bool?> Credit = [];
        public readonly Dictionary<uint, LogBatchFacts> Facts = [];
        public readonly List<(uint[] Ids, bool HandBack)> Batches = [];
        public Dictionary<uint, string> Left = [];
        public IReadOnlyCollection<uint> FailedFor { get; set; } = [];
        public IReadOnlyCollection<uint> FailedItems { get; set; } = [];
        public IReadOnlyCollection<uint> ShortAfterCraft { get; set; } = [];
        public IReadOnlyCollection<uint> TryAgain { get; set; } = [];
        public IReadOnlyCollection<uint> Made { get; set; } = [];
        public readonly Dictionary<uint, int> Bags = [];
        public int Held(uint item) => Bags.GetValueOrDefault(item);
        public (DateTimeOffset Opens, IReadOnlyCollection<uint> Items)? HandBack;
        public LogBatchLimits Room = new(100, 5, null);
        public uint CraftingNow;
        public int Progress { get; set; }
        public bool Stopping, Cancelled;
        public int Handoffs;
        public bool PausedAfterHunt { get; set; }
        public void ResumeHuntCheck() { PausedAfterHunt = Finished = false; }
        public bool Finished { get; set; }
        public CraftProgress Craft { get; private set; } = new();
        private RecipeProductionGuard guard = new();
        public string? Failure { get; set; }
        public bool NeedsReview { get; set; }
        public string Status => "Crafting";
        public bool? Recorded(LogEntry entry) => Credit.GetValueOrDefault(entry.Id, false);
        public readonly Dictionary<uint, double> Cost = [];
        public readonly Dictionary<uint, string> Blocked = [];
        public bool SlowProbe;
        public int Snapshots;
        public string? StockError;
        public LogBatchFacts? Combined;
        public string? RefreshStock() { Snapshots++; return StockError; }
        public LogBatchFacts ProbeTogether(IReadOnlyList<LogEntry> entries) => Combined ?? Needs([]);
        public readonly Dictionary<uint, int> ProbeCalls = [];
        public LogBatchFacts? OnRecheck;
        public LogOpportunity Inspect(LogEntry entry, DateTimeOffset now)
            => new(TravelCost: Cost.GetValueOrDefault(entry.Id, entry.Id), Blocked: Blocked.GetValueOrDefault(entry.Id));
        public void Begin(LogEntry entry, int startingGil) => throw new InvalidOperationException("A batch worker begins with a list.");
        public SpaceCraft? Space;
        public void Begin(IReadOnlyList<LogEntry> entries, int startingGil, bool handBack, SpaceCraft? space = null)
        {
            Space = space;
            Batches.Add((entries.Select(e => e.Id).ToArray(), handBack));
            Craft = new();
            guard = new();
            Stopping = Finished = false;
            Failure = null;
            Left = [];
            FailedFor = [];
            FailedItems = [];
            TryAgain = [];
            Made = [];
            HandBack = null;
        }
        public LogBatchFacts Probe(LogEntry entry)
        {
            if (SlowProbe) System.Threading.Thread.Sleep(5); // force the two-millisecond probe budget to yield
            ProbeCalls[entry.Id] = ProbeCalls.GetValueOrDefault(entry.Id) + 1;
            if (ProbeCalls[entry.Id] > 1 && OnRecheck != null) return OnRecheck;
            return Facts.GetValueOrDefault(entry.Id) ?? Needs([Ore]);
        }
        public IReadOnlyDictionary<uint, string> LeftOut => Left;
        public TimeSpan Lead = TimeSpan.FromMinutes(2);
        public uint[] UsedUp = [];
        public WindowHandBack? WindowHandBack
            => HandBack is var (opens, items) ? new(opens, items, Lead) { UsedUp = UsedUp } : null;
        public uint Crafting => CraftingNow;
        public LogBatchLimits Limits() => Room;
        public void Tick() { }
        public void RequestStop() => Stopping = true;
        public void RequestHandoff()
        {
            Handoffs++;
            Stopping = true;
            guard.RequestStop(Now.UtcDateTime, closeCraftingLog: true);
            Craft.RequestYield();
        }
        public void FailCraft(string reason)
        {
            Craft.Fail(reason);
            Failure = Craft.Failure;
            NeedsReview = guard.CraftNeedsReview(Craft.BatchStatus, batch: true);
            Finished = true;
        }
        public void Cancel() => Cancelled = true;
    }

    private static LogSession Make(Worker worker, params LogEntry[] entries) => new(worker, entries, 5000);

    private static void Frames(LogSession run, DateTimeOffset time, DateTimeOffset? runUntil = null, string? securityStop = null,
        bool sell = false, int free = int.MaxValue)
    {
        for (var i = 0; i < 8; i++) run.Tick(time, 134, runUntil, securityStop, sell, free);
    }

    private static uint[] Ids(params LogEntry[] entries) => entries.Select(e => e.Id).ToArray();
    private static LogEntry[] Tools(int count)
        => Enumerable.Range(1, count).Select(i => new LogEntry((uint)i, (uint)(100 + i), 9, 20, $"Tool {i}")).ToArray();

    [Fact]
    public void A_batch_crafts_by_job_then_from_low_to_high_level_whatever_ranked_its_entries()
    {
        // The level-30 cane ranks first (cheapest), yet it is crafted after the level 21-23 tools of the same job; a
        // carpenter entry goes after the blacksmith ones.
        var bowl = new LogEntry(4, 304, 8, 21, "Maple Bowl");
        var worker = new Worker();
        var run = Make(worker, Cane, Pick, bowl, File, Saw);
        Frames(run, Now);
        Assert.Equal(Ids(bowl, File, Saw, Pick, Cane), worker.Batches[0].Ids);
    }

    [Fact]
    public void Upcoming_lists_the_rest_of_the_batch_then_the_solo_retries()
    {
        var bowl = new LogEntry(4, 304, 8, 21, "Maple Bowl");
        var worker = new Worker();
        var run = Make(worker, Cane, Pick, bowl, File, Saw);
        Frames(run, Now);
        Assert.Equal(bowl, run.Current);
        Assert.Equal(Ids(File, Saw, Pick, Cane), Ids([.. run.Upcoming]));

        // Recorded and left-out entries are not coming up.
        worker.Credit[File.Id] = true;
        worker.Left[Saw.Id] = "missing ore";
        Frames(run, Now.AddSeconds(5));
        Assert.Equal(Ids(Pick, Cane), Ids([.. run.Upcoming]));

        // A failed batch's entries come up one at a time, in their order.
        worker.Left = [];
        worker.Failure = "The run could not buy Iron Ore.";
        worker.Finished = true;
        Frames(run, Now.AddMinutes(1));
        Assert.Equal(Ids(bowl), worker.Batches[1].Ids);
        Assert.Equal(Ids(Saw, Pick, Cane), Ids([.. run.Upcoming]));
    }

    [Fact]
    public void A_single_entry_with_a_place_pauses_on_left_out_without_retrying()
    {
        var pin = new SavedPlace { Id = 1, CraftHere = true };
        var required = LogCraftPlace.ForBatch(true, [pin], () => pin);
        Assert.False(LogCraftPlace.UseSingle(batchRequested: false, required));
        var worker = new Worker();
        var run = Make(worker, File);
        Frames(run, Now);
        Assert.Equal(Ids(File), Assert.Single(worker.Batches).Ids);
        worker.Left[File.Id] = "missing ore";
        worker.Finished = true;
        Frames(run, Now.AddMinutes(1));
        Assert.Null(worker.Failure);
        Assert.True(run.Paused);
        Assert.Equal(0, run.Added);
        Assert.Contains("missing ore", run.Status);
        Assert.Single(worker.Batches);
    }

    [Fact]
    public void Early_credit_for_the_last_craft_waits_for_the_log_to_close_before_the_next_batch()
    {
        var worker = new Worker();
        var entries = Tools(11);
        var run = Make(worker, entries);
        Frames(run, Now);
        worker.CraftingNow = entries[9].Id;
        foreach (var entry in entries[..10]) worker.Credit[entry.Id] = true;
        Frames(run, Now.AddSeconds(1));
        Assert.Equal(10, run.Added);
        Assert.Equal(1, worker.Handoffs);

        worker.CraftingNow = 0; // The result is counted but the recipe window is still closing.
        Frames(run, Now.AddSeconds(5));
        Assert.Single(worker.Batches);
        Assert.Equal(1, worker.Handoffs);
        Assert.False(worker.Cancelled);

        worker.Finished = true;
        Frames(run, Now.AddSeconds(6));
        Assert.Equal(2, worker.Batches.Count);
        Assert.Equal([entries[10].Id], worker.Batches[1].Ids);
        Assert.Equal(entries[..10], run.TakeRecorded());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Manual_pause_and_stop_do_not_ask_for_a_batch_handoff(bool pause)
    {
        var worker = new Worker();
        var run = Make(worker, File);
        Frames(run, Now);
        worker.CraftingNow = File.Id;
        if (pause) run.Pause(Now);
        else run.Stop("Stop", false, false, Now);
        worker.Credit[File.Id] = true;
        Frames(run, Now.AddSeconds(1));
        Assert.True(worker.Stopping);
        Assert.Equal(0, worker.Handoffs);
    }

    [Fact]
    public void A_stop_on_its_way_is_told_apart_from_a_pause_on_its_way()
    {
        var worker = new Worker();
        var paused = Make(worker, File);
        Frames(paused, Now);
        worker.CraftingNow = File.Id;
        paused.Pause(Now);
        Assert.True(paused.Pausing);
        Assert.False(paused.Stopping);
        // The stop takes over from the pause: the session ends, it doesn't hold.
        paused.Stop("Stop", false, false, Now);
        Assert.True(paused.Active);
        Assert.True(paused.Stopping);
        paused.Stop("Stop", false, true, Now);
        Assert.False(paused.Active);
        Assert.False(paused.Stopping);
    }

    [Fact]
    public void NextRecipe_blocked_after_an_archive_leaves_out_the_entry_and_continues()
        => CheckFailureAfterArchive("No available gearset.", extracting: false);

    [Fact]
    public void Extraction_failure_after_an_archive_leaves_out_the_entry_and_continues()
        => CheckFailureAfterArchive("Materia extraction failed.", extracting: true);

    private static void CheckFailureAfterArchive(string reason, bool extracting)
    {
        var worker = new Worker();
        var entries = Tools(11);
        var run = Make(worker, entries);
        Frames(run, Now);
        foreach (var entry in entries[..9]) worker.Credit[entry.Id] = true;
        Frames(run, Now.AddSeconds(1));
        Assert.Equal(0, worker.Handoffs);

        worker.Craft.Go(CraftStep.AfterCraft);
        worker.Craft.Go(CraftStep.NextRecipe, done: 1, total: 1);
        if (extracting) worker.Craft.Go(CraftStep.Materia);
        Assert.True(worker.Craft.LogClosePending);
        worker.FailCraft(reason);
        Frames(run, Now.AddSeconds(2));

        Assert.False(run.Paused);
        Assert.Equal(entries[..9], run.TakeRecorded());
        Assert.Equal([entries[10].Id], worker.Batches[1].Ids);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_blocked_return_to_gathering_keeps_the_rest_of_the_batch_on_hold(bool alreadyClosing)
    {
        var worker = new Worker();
        var entries = Tools(11);
        var run = Make(worker, entries);
        Frames(run, Now);
        foreach (var entry in entries[..9]) worker.Credit[entry.Id] = true;
        Frames(run, Now.AddSeconds(1));
        Assert.Equal(0, worker.Handoffs);

        var craft = worker.Craft;
        if (alreadyClosing)
        {
            craft.AfterLeave = CraftStep.SwitchJob;
            craft.Go(CraftStep.LeaveStance);
        }
        else craft.Go(CraftStep.SwitchJob);
        // A timed node can call the worker back directly, without a Logbook stop request.
        craft.RequestYield();
        if (!alreadyClosing) craft.Pause(logOpen: true);
        Assert.Equal(CraftStep.LeaveStance, craft.Step);
        Assert.Equal(RepairReadiness.Wait, craft.Repair.Check(Now.UtcDateTime, false, true, false, false));
        Assert.Equal(RepairReadiness.TimedOut, craft.Repair.Check(Now.AddMinutes(5).UtcDateTime, false, true, false, false));
        worker.FailCraft(craft.BatchStatus.CloseTimeoutMessage);
        Frames(run, Now.AddMinutes(5));

        Assert.True(run.Paused);
        Assert.Equal(worker.Failure, run.Status);
        Assert.Equal(entries[..9], run.TakeRecorded());
        Assert.Single(worker.Batches);
    }

    [Fact]
    public void A_blocked_close_holds_the_session_without_losing_or_retrying_the_recorded_entry()
    {
        var worker = new Worker();
        var run = Make(worker, File);
        Frames(run, Now);
        worker.CraftingNow = File.Id;
        worker.Craft.Go(CraftStep.AfterCraft);
        worker.Credit[File.Id] = true;
        Frames(run, Now.AddSeconds(1));
        Assert.Equal(1, worker.Handoffs);
        worker.Craft.Go(CraftStep.NextRecipe, done: 1, total: 1);
        Assert.True(worker.Craft.ArchiveAndPauseIfRequested(() => worker.CraftingNow = 0, () => true));
        Assert.Equal(CraftStep.LeaveStance, worker.Craft.Step);
        Assert.Null(worker.Craft.CloseFailure(Now.AddSeconds(1).UtcDateTime));
        worker.FailCraft(Assert.IsType<string>(worker.Craft.CloseFailure(Now.AddSeconds(11).UtcDateTime)));
        Assert.True(worker.Craft.LogClosePending);
        Frames(run, Now.AddSeconds(12));

        Assert.True(run.Paused);
        Assert.Equal(worker.Failure, run.Status);
        Assert.Equal([File], run.TakeRecorded());
        run.Resume(Now.AddSeconds(13));
        Frames(run, Now.AddSeconds(14));
        Assert.False(run.Active);
        Assert.Single(worker.Batches);
        Assert.Equal(1, run.Added);
    }

    [Fact]
    public void Twelve_runnable_recipes_gather_for_ten_then_recheck_stock_for_the_last_two()
    {
        var worker = new Worker();
        var entries = Tools(12);
        var run = Make(worker, entries);
        Frames(run, Now);
        Assert.Equal(Ids(entries[..10]), Assert.Single(worker.Batches).Ids);
        foreach (var entry in entries[..10]) worker.Credit[entry.Id] = true;
        worker.Finished = true;
        Frames(run, Now.AddMinutes(2));
        Assert.Equal(2, worker.Batches.Count);
        Assert.Equal(Ids(entries[10..]), worker.Batches[1].Ids);
        Assert.Equal(2, worker.Snapshots);
        foreach (var entry in entries[10..]) worker.Credit[entry.Id] = true;
        worker.Finished = true;
        Frames(run, Now.AddMinutes(3));
        Assert.False(run.Active);
        Assert.Equal(entries, run.TakeRecorded());
    }

    [Theory]
    [InlineData(8, null, "bag space")]
    [InlineData(100, 20L, "gil limit")]
    public void The_log_explains_which_limit_kept_a_batch_small(int slots, long? gil, string reason)
    {
        var worker = new Worker { Room = new(slots, 5, gil) };
        foreach (var e in new[] { File, Saw, Pick })
            worker.Facts[e.Id] = Needs([Ore], stack: e.ItemId) with { Gil = 10 };
        var run = Make(worker, File, Saw, Pick);
        Frames(run, Now);
        Assert.Equal(Ids(File, Saw), Assert.Single(worker.Batches).Ids);
        Assert.Contains(run.TakeNotes(), n => n.Contains(reason, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void The_shared_stack_only_covers_one_recipe_and_buying_more_would_break_the_limit()
    {
        var worker = new Worker { Room = new(100, 5, 25), Combined = Needs([Ore]) with { Gil = 30 } };
        worker.Facts[File.Id] = worker.Facts[Saw.Id] = Needs([]);
        var run = Make(worker, File, Saw);
        Frames(run, Now);
        Assert.Equal(Ids(File), Assert.Single(worker.Batches).Ids);
        Assert.Equal(1, worker.Snapshots);
        Assert.Contains(run.TakeNotes(), n => n.Contains("gil limit", StringComparison.OrdinalIgnoreCase));

        worker.Credit[File.Id] = true;
        worker.Finished = true;
        worker.Facts[Saw.Id] = Needs([Ore]);
        Frames(run, Now.AddMinutes(2));
        Assert.Equal(Ids(Saw), worker.Batches[1].Ids);
        Assert.Equal(2, worker.Snapshots);
        Assert.Equal(2, worker.ProbeCalls[Saw.Id]);
    }

    [Theory]
    [InlineData(2, 0)]
    [InlineData(1, 1)] // it begins within the free slots, and only a craft on the way takes one too many
    public void A_joint_plan_that_needs_an_extra_stack_keeps_the_rest_queued_for_fresh_probes(int start, int rise)
    {
        var worker = new Worker { Room = new(7, 5, null),
            Combined = Needs([]) with { Stacks = BagStacks.AllAtOnce(new[] { Ore, Log }.Take(start).ToHashSet()) with { Rise = rise } } };
        worker.Facts[File.Id] = worker.Facts[Saw.Id] = Needs([], stack: Ore);
        var run = Make(worker, File, Saw);
        Frames(run, Now);
        Assert.Equal(Ids(File), Assert.Single(worker.Batches).Ids);
        worker.Credit[File.Id] = true;
        worker.Finished = true;
        Frames(run, Now.AddMinutes(2));
        Assert.Equal(Ids(Saw), worker.Batches[1].Ids);
        Assert.Equal(2, worker.ProbeCalls[Saw.Id]);
    }

    [Fact]
    public void Unreadable_bags_hold_the_session_before_a_probe_and_resume_with_fresh_stock()
    {
        var worker = new Worker { StockError = "Bags loading" };
        var run = Make(worker, File, Saw);
        Frames(run, Now);
        Assert.True(run.Paused);
        Assert.Empty(worker.ProbeCalls);
        Assert.Empty(worker.Batches);

        worker.StockError = null;
        run.Resume(Now.AddSeconds(1));
        Frames(run, Now.AddSeconds(1));
        Assert.Equal(Ids(File, Saw), Assert.Single(worker.Batches).Ids);
        Assert.Equal(2, worker.Snapshots);
    }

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
    public void Duplicate_survey_entries_are_planned_only_once()
    {
        var worker = new Worker();
        var run = Make(worker, File, File, Saw);
        Frames(run, Now);

        Assert.Equal(Ids(File, Saw), Assert.Single(worker.Batches).Ids);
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
    public void A_confirmed_craft_uses_the_last_ingredient_and_only_the_short_recipe_gets_one_fresh_attempt()
    {
        var worker = new Worker();
        var run = Make(worker, File, Saw, Pick);
        Frames(run, Now);
        worker.Credit[File.Id] = true;
        worker.Left[Saw.Id] = "out of shared ore";
        worker.Left[Pick.Id] = "missing book";
        worker.ShortAfterCraft = [File.Id, Saw.Id];
        worker.Finished = true;
        Frames(run, Now.AddMinutes(2));

        Assert.Equal(1, run.Added);
        Assert.Equal(2, worker.Batches.Count);
        Assert.Equal(Ids(Saw), worker.Batches[1].Ids);
        Assert.Equal(2, worker.ProbeCalls[Saw.Id]);
        worker.Left[Saw.Id] = "still no ore";
        worker.Finished = true;
        Frames(run, Now.AddMinutes(4));
        Assert.True(run.Paused);
        Assert.Equal(2, worker.Batches.Count);
        Assert.Equal(1, run.Added);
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
    public void An_entry_left_out_before_the_start_is_never_shown_as_current_and_the_rest_ends_the_batch()
    {
        var worker = new Worker();
        var run = Make(worker, File, Saw);
        Frames(run, Now);
        worker.Left[File.Id] = "Iron Ore: not sold by any gil vendor a run can reach.";
        Frames(run, Now.AddMinutes(1));
        Assert.Equal(Saw, run.Current);

        worker.Credit[Saw.Id] = true;
        Frames(run, Now.AddMinutes(2));
        Assert.True(worker.Stopping);
    }

    [Fact]
    public void An_entry_that_cannot_be_planned_is_not_planned_again_until_resume()
    {
        var worker = new Worker();
        worker.Facts[Saw.Id] = LogBatchFacts.BlockedBy("Mystery Thing: not sold by any gil vendor a run can reach.");
        var run = Make(worker, File, Saw, Pick);
        Frames(run, Now);
        Assert.Equal(Ids(File, Pick), worker.Batches[0].Ids);
        worker.Credit[File.Id] = worker.Credit[Pick.Id] = true;
        worker.Finished = true;
        Frames(run, Now.AddMinutes(5));

        Assert.True(run.Paused);
        Assert.Contains("Mystery Thing", run.Status);
        Assert.Equal(1, worker.ProbeCalls[Saw.Id]);
        run.Resume(Now.AddMinutes(6));
        Frames(run, Now.AddMinutes(6));
        Assert.Equal(2, worker.ProbeCalls[Saw.Id]);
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
        // Each may hand back for a closed timed node while others are still to try; the last has nothing to turn to.
        Assert.Equal(new[] { true, true, false }, worker.Batches.Skip(1).Select(b => b.HandBack));
    }

    [Fact]
    public void An_entry_that_fails_alone_says_why_it_was_left_out_and_so_do_the_ones_a_repeated_failure_skips()
    {
        // 2026-12-18 report: entries dropped after their solo try went on to the next without a word.
        var worker = new Worker();
        var run = Make(worker, File, Saw, Pick);
        Frames(run, Now);
        worker.Failure = "The run could not buy Iron Ore.";
        worker.Finished = true;
        Frames(run, Now.AddMinutes(1));
        run.TakeNotes();
        Assert.Equal(Ids(File), worker.Batches[1].Ids);
        worker.Failure = "The run could not buy Iron Ore.";
        worker.Finished = true;
        Frames(run, Now.AddMinutes(2));
        Assert.Contains(run.TakeNotes(), n => n == "Iron File left out: The run could not buy Iron Ore.");
        Assert.Equal(Ids(Saw), worker.Batches[2].Ids);
        worker.Failure = "The run could not buy Iron Ore.";
        worker.Finished = true;
        Frames(run, Now.AddMinutes(3));
        Assert.Equal(3, worker.Batches.Count);
        // Two alone, the same way: the cause is the run's, so the last isn't tried, and the log says so.
        Assert.Equal(new[] { "Iron Saw left out: The run could not buy Iron Ore.", "Iron Pick left out: The run could not buy Iron Ore." },
            run.TakeNotes().Where(n => n.Contains("left out")));
    }

    [Fact]
    public void An_entry_tried_alone_after_a_failed_batch_works_on_the_others_while_its_timed_node_is_closed()
    {
        var worker = new Worker();
        var run = Make(worker, File, Saw, Pick);
        Frames(run, Now);
        worker.Failure = "The run could not buy Iron Ore.";
        worker.Finished = true;
        Frames(run, Now.AddMinutes(1));
        Assert.Equal(Ids(File), worker.Batches[1].Ids);
        Assert.True(worker.Batches[1].HandBack);

        worker.HandBack = (Now.AddMinutes(45), new uint[] { Ore });
        worker.Finished = true;
        Frames(run, Now.AddMinutes(2));

        Assert.Contains(run.TakeNotes(), n => n.StartsWith("Only closed timed nodes left for Iron File;"));
        Assert.Equal(Ids(Saw), worker.Batches[2].Ids);
    }

    [Fact]
    public void An_unconfirmed_withdrawal_pauses_before_any_entry_can_try_again()
    {
        var worker = new Worker();
        var run = Make(worker, File, Saw, Pick);
        Frames(run, Now);
        worker.Failure = "Could not confirm the withdrawal from the retainer.";
        worker.NeedsReview = true;
        worker.Finished = true;
        Frames(run, Now.AddMinutes(1));

        Assert.True(run.Paused);
        Assert.Single(worker.Batches);
        Assert.Contains("Could not confirm the withdrawal", run.Status);
        Assert.DoesNotContain(run.TakeNotes(), n => n.Contains("left out"));
    }

    [Fact]
    public void A_purchase_that_fails_leaves_out_only_the_entries_that_need_the_item_and_the_rest_go_on()
    {
        var worker = new Worker();
        var run = Make(worker, File, Saw, Pick);
        Frames(run, Now);
        worker.Failure = "Couldn't talk to Pasdevillet: the game doesn't let the character do that from where it stands.";
        worker.FailedFor = [Saw.Id];
        worker.Finished = true;
        Frames(run, Now.AddMinutes(1));

        var notes = run.TakeNotes();
        Assert.Contains(notes, n => n == "Iron Saw left out: Couldn't talk to Pasdevillet: the game doesn't let the character do that from where it stands.");
        Assert.DoesNotContain(notes, n => n == "Trying the failed batch's entries one at a time.");
        Assert.Equal(Ids(File, Pick), worker.Batches[1].Ids);
        Assert.False(run.Paused);
    }

    [Fact]
    public void A_material_one_entry_tried_alone_could_not_get_is_not_tried_again_for_the_next()
    {
        // 2026-12-22 report: tried one at a time, six entries in a row went for the same Diatomite node nobody could get to.
        const uint diatomite = 900, silver = 901;
        var worker = new Worker { Facts = { [File.Id] = Needs([diatomite]), [Saw.Id] = Needs([diatomite, silver]), [Pick.Id] = Needs([silver]) } };
        var run = Make(worker, File, Saw, Pick);
        Frames(run, Now);
        worker.Failure = "Could not finish the batch.";
        worker.Finished = true;
        Frames(run, Now.AddMinutes(1));
        run.TakeNotes();
        Assert.Equal(Ids(File), worker.Batches[1].Ids);
        worker.Failure = "Can't gather Diatomite: no node you can reach.";
        worker.FailedFor = [File.Id];
        worker.FailedItems = [diatomite];
        worker.Finished = true;
        Frames(run, Now.AddMinutes(2));

        // The saw needs the same material; the pick doesn't and is tried.
        Assert.Equal(Ids(Pick), worker.Batches[2].Ids);
        Assert.Equal(new[] { "Iron File left out: Can't gather Diatomite: no node you can reach.", "Iron Saw left out: Can't gather Diatomite: no node you can reach." },
            run.TakeNotes().Where(n => n.Contains("left out")));
    }

    [Fact]
    public void A_material_a_later_batch_did_get_is_no_longer_out_of_reach()
    {
        const uint diatomite = 900;
        var tools = Tools(5);
        var worker = new Worker { Room = new(9, 5, null) };
        foreach (var tool in tools) worker.Facts[tool.Id] = Needs([tool.Id == 1 ? diatomite : 901], stack: 1000 + tool.Id);
        var run = Make(worker, tools);
        Frames(run, Now);
        worker.Failure = "Could not finish the batch.";
        worker.Finished = true;
        Frames(run, Now.AddMinutes(1));
        worker.Failure = "Can't gather Diatomite: no node you can reach.";
        worker.FailedFor = [1];
        worker.FailedItems = [diatomite];
        worker.Finished = true;
        // The last two need it as well.
        worker.Facts[4] = Needs([diatomite], stack: 1004);
        worker.Facts[5] = Needs([diatomite], stack: 1005);
        Frames(run, Now.AddMinutes(2));
        foreach (var id in new uint[] { 2, 3 })
        {
            Assert.Equal([id], worker.Batches[^1].Ids);
            worker.Credit[id] = true;
            worker.Finished = true;
            Frames(run, Now.AddMinutes(2 + id));
        }

        // The next batch does get it, and its first craft uses it up.
        Assert.Equal([4u, 5u], worker.Batches[^1].Ids);
        worker.Credit[4] = true;
        worker.Left[5] = "out of diatomite";
        worker.ShortAfterCraft = [5];
        worker.Finished = true;
        Frames(run, Now.AddMinutes(7));

        Assert.Equal([5u], worker.Batches[^1].Ids);
    }

    [Fact]
    public void A_purchase_failure_every_entry_needs_fails_them_all_without_trying_each_alone()
    {
        var worker = new Worker();
        var run = Make(worker, File, Saw, Pick);
        Frames(run, Now);
        worker.Failure = "Couldn't talk to Pasdevillet: the game doesn't let the character do that from where it stands.";
        worker.FailedFor = Ids(File, Saw, Pick);
        worker.Finished = true;
        Frames(run, Now.AddMinutes(1));

        Assert.Single(worker.Batches);
        Assert.True(run.Paused);
        Assert.Contains("Couldn't talk to Pasdevillet", run.Status);
    }

    [Fact]
    public void A_due_batch_keeps_priority_over_solo_retries_across_probe_frames()
    {
        var worker = new Worker();
        worker.Cost[Cane.Id] = 100;
        var run = Make(worker, File, Saw, Pick, Cane);
        Frames(run, Now);
        worker.Failure = "Could not finish the batch.";
        worker.Finished = true;
        Frames(run, Now.AddMinutes(1));
        foreach (var minute in new[] { 2, 3 })
        {
            worker.HandBack = (Now.AddMinutes(45), new[] { Ore });
            worker.Finished = true;
            Frames(run, Now.AddMinutes(minute));
        }
        Assert.Equal(Ids(Pick), worker.Batches.Last().Ids);
        worker.SlowProbe = true;
        worker.Credit[Pick.Id] = worker.Finished = true;
        Frames(run, Now.AddMinutes(40));
        Assert.Equal(Ids(File, Saw), worker.Batches.Last().Ids.OrderBy(id => id).ToArray());
        Assert.False(worker.Stopping);
        worker.Credit[File.Id] = worker.Credit[Saw.Id] = worker.Finished = true;
        Frames(run, Now.AddMinutes(46));
        Assert.Equal(Ids(Cane), worker.Batches.Last().Ids);
    }

    [Fact]
    public void A_group_that_falls_due_while_the_next_batch_is_planned_goes_first()
    {
        var worker = new Worker { Room = new LogBatchLimits(FreeSlots: 7, Reserve: 5, GilLeft: null) };
        worker.Facts[Cane.Id] = Needs([], [TimedLog], stack: 900);
        worker.Facts[File.Id] = Needs([Ore], stack: 901);
        foreach (var e in new[] { Saw, Pick }) worker.Facts[e.Id] = Needs([Log], stack: 902);
        var run = Make(worker, Cane, File, Saw, Pick);
        Frames(run, Now);
        worker.HandBack = (Now.AddMinutes(61), new[] { TimedLog });
        worker.Finished = true;
        Frames(run, Now.AddMinutes(1));
        Assert.Equal(Ids(File), worker.Batches[1].Ids);
        worker.SlowProbe = true;
        worker.Credit[File.Id] = worker.Finished = true;
        for (var tick = 0; tick < 2; tick++) run.Tick(Now.AddMinutes(55), 134); // the batch is over and the first candidate planned
        Assert.Equal(2, worker.Batches.Count);

        Frames(run, Now.AddMinutes(56));

        Assert.Equal(Ids(Cane), worker.Batches[2].Ids);
    }

    [Fact]
    public void Travelling_after_a_batch_failure_does_not_queue_the_solo_retries_twice()
    {
        var worker = new Worker();
        var run = Make(worker, File, Saw);
        Frames(run, Now);
        for (var minute = 1; minute <= 3; minute++)
        {
            worker.Failure = $"Failure {minute}";
            worker.Finished = true;
            for (var frame = 0; frame < 8; frame++) run.Tick(Now.AddMinutes(minute), 135);
        }
        Assert.Equal(3, worker.Batches.Count);
        Assert.True(run.Paused);
        Assert.Contains("Failure 2", run.Status);
    }

    [Fact]
    public void The_first_recipe_repeating_a_batch_error_does_not_skip_other_recipes()
    {
        var worker = new Worker();
        worker.Facts[File.Id] = Needs([Ore]);
        worker.Facts[Saw.Id] = Needs([Log]);
        var run = Make(worker, File, Saw);
        Frames(run, Now);
        for (var minute = 1; minute <= 2; minute++)
        {
            worker.Failure = "Could not gather the ore.";
            worker.Finished = true;
            Frames(run, Now.AddMinutes(minute));
        }
        Assert.False(run.Paused);
        Assert.Equal(Ids(Saw), worker.Batches.Last().Ids);
        worker.Credit[Saw.Id] = worker.Finished = true;
        Frames(run, Now.AddMinutes(3));
        Assert.Equal(1, run.Added);
        Assert.True(run.Paused);
        Assert.Contains("Could not gather the ore", run.Status);
    }

    [Fact]
    public void A_shared_failure_stops_after_two_recipes_failed_alone_the_same_way()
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

        Assert.Equal(Ids(Saw), worker.Batches.Last().Ids);
        worker.Failure = "Your Blacksmith gearset is missing.";
        worker.Finished = true;
        Frames(run, Now.AddMinutes(3));
        // File and Saw failed alone the same way: Pick is not tried.
        Assert.Equal(3, worker.Batches.Count);
        Assert.True(run.Paused);
        Assert.Contains("gearset is missing", run.Status);
    }

    [Fact]
    public void Entries_that_fail_alone_for_different_reasons_are_each_tried()
    {
        var worker = new Worker();
        var run = Make(worker, File, Saw, Pick);
        Frames(run, Now);
        for (var i = 1; i <= 3; i++)
        {
            worker.Failure = $"Reason {i}.";
            worker.Finished = true;
            Frames(run, Now.AddMinutes(i));
        }
        Assert.Equal(Ids(Pick), worker.Batches.Last().Ids);
        Assert.Equal(4, worker.Batches.Count);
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
        Assert.Equal(1, worker.Handoffs);
        Assert.Equal(0, seller.Visits);
        worker.Finished = true;
        Frames(run, Now.AddMinutes(2), securityStop: "Bag reserve", sell: true, free: 2);
        Assert.Equal(1, run.Added);
        Assert.Equal(1, seller.Visits);
        seller.Finished = true;
        Frames(run, Now.AddMinutes(3), sell: true, free: 20);
        Assert.Equal(Ids(Saw, Pick), worker.Batches[1].Ids);
    }

    // The cane needs a timed node; the bags hold room for one new stack, so each entry goes alone.
    private static (Worker Worker, LogSession Run) HandedBackForTheCane(DateTimeOffset? runUntil = null, TimeSpan? lead = null,
        params LogEntry[] others)
    {
        var worker = new Worker { Room = new LogBatchLimits(FreeSlots: 7, Reserve: 5, GilLeft: null), Lead = lead ?? TimeSpan.FromMinutes(2) };
        worker.Facts[Cane.Id] = Needs([], [TimedLog], stack: 900);
        worker.Facts[File.Id] = Needs([Ore], stack: 901);
        foreach (var other in others) worker.Facts[other.Id] = Needs([Log], [TimedLog], stack: 1000 + other.Id);
        var run = Make(worker, [Cane, File, .. others]);
        Frames(run, Now, runUntil);
        worker.HandBack = (Now.AddMinutes(61), new[] { TimedLog });
        worker.Finished = true;
        Frames(run, Now.AddMinutes(1), runUntil);
        return (worker, run);
    }

    [Fact]
    public void Waiting_for_a_timed_node_works_on_other_entries_meanwhile()
    {
        var (worker, run) = HandedBackForTheCane();

        Assert.Equal(Ids(Cane), worker.Batches[0].Ids);
        Assert.True(worker.Batches[0].HandBack);
        Assert.Equal(Ids(File), worker.Batches[1].Ids);
        Assert.Contains(run.TakeNotes(), n => n.StartsWith("Only closed timed nodes left for Elder Cane; the next opens at")
                                              && n.EndsWith("Working on other entries meanwhile."));
        Assert.Equal(0, run.Added);
    }

    [Fact]
    public void Only_entries_that_need_the_closed_node_wait_for_it()
    {
        var worker = new Worker { Room = new LogBatchLimits(FreeSlots: 100, Reserve: 5, GilLeft: 100) };
        worker.Facts[Cane.Id] = Needs([], [TimedLog]);
        worker.Facts[File.Id] = Needs([Ore]) with { Gil = 50 };
        worker.Facts[Saw.Id] = Needs([Ore]) with { Gil = 60 };
        var run = Make(worker, Cane, File, Saw);
        Frames(run, Now);
        Assert.Equal(Ids(File, Cane), worker.Batches[0].Ids); // crafted from low to high level
        worker.HandBack = (Now.AddMinutes(61), new[] { TimedLog });
        worker.Finished = true;
        Frames(run, Now.AddMinutes(1));

        Assert.Equal(Ids(File), worker.Batches[1].Ids); // the file needs no timed node: it goes on now
        Assert.Contains(run.TakeNotes(), n => n.StartsWith("Only closed timed nodes left for Elder Cane;"));
    }

    [Fact]
    public void The_return_time_holds_even_when_the_hand_back_is_seen_late()
    {
        var worker = new Worker { Room = new LogBatchLimits(FreeSlots: 7, Reserve: 5, GilLeft: null) };
        worker.Facts[Cane.Id] = Needs([], [TimedLog], stack: 900);
        worker.Facts[File.Id] = Needs([Ore], stack: 901);
        var run = Make(worker, Cane, File);
        Frames(run, Now);
        worker.HandBack = (Now.AddMinutes(61), new[] { TimedLog }); // the run handed back at 0:00
        worker.Finished = true;
        Frames(run, Now.AddMinutes(10)); // and the session only sees it at 0:10

        Frames(run, Now.AddMinutes(56));
        Assert.True(worker.Stopping);
    }

    [Fact]
    public void Returns_to_the_parked_entries_before_their_node_opens()
    {
        var (worker, run) = HandedBackForTheCane();
        // Opens at 1:01; the run sets off 2 minutes early and comes back 3 minutes before that.
        Frames(run, Now.AddMinutes(55));
        Assert.False(worker.Stopping);
        Frames(run, Now.AddMinutes(56));
        Assert.True(worker.Stopping);
        Assert.Equal(1, worker.Handoffs);
        worker.Finished = true;
        Frames(run, Now.AddMinutes(57));

        Assert.Equal(Ids(Cane), worker.Batches[2].Ids);
        Assert.Contains(run.TakeNotes(), n => n.StartsWith("Heading back for Elder Cane: the node opens at"));
    }

    /// <summary>
    /// A rapier that needs two timed nodes (0.60.0 report): the group went back for the first and then stood 37 minutes by the
    /// second. The run itself never hands back on its way to the first (HostedWaitTests.The_way_back_to_a_node...).
    /// </summary>
    [Fact]
    public void A_group_that_needs_two_timed_nodes_works_on_other_entries_before_each()
    {
        var (worker, run) = HandedBackForTheCane();
        Frames(run, Now.AddMinutes(56));
        worker.Finished = true;
        Frames(run, Now.AddMinutes(57)); // back for the first node, four minutes before it opens
        Assert.Equal(Ids(Cane), worker.Batches[2].Ids);
        Assert.True(worker.Batches[2].HandBack);

        worker.HandBack = (Now.AddMinutes(100), new[] { TimedLog }); // the first is gathered; the second opens much later
        worker.Finished = true;
        Frames(run, Now.AddMinutes(63));
        Assert.Equal(Ids(File), worker.Batches[3].Ids);

        Frames(run, Now.AddMinutes(95));
        Assert.True(worker.Stopping);
        worker.Finished = true;
        Frames(run, Now.AddMinutes(96));
        Assert.Equal(Ids(Cane), worker.Batches[4].Ids);
    }

    [Fact]
    public void A_group_that_reaches_its_node_after_the_opening_may_hand_back_again()
    {
        var (worker, run) = HandedBackForTheCane();
        Frames(run, Now.AddMinutes(56));
        Assert.True(worker.Stopping);
        worker.Finished = true; // the last craft took until after the node opened (1:01)
        Frames(run, Now.AddMinutes(62));

        Assert.Equal(Ids(Cane), worker.Batches[2].Ids);
        Assert.True(worker.Batches[2].HandBack); // the window may be over; standing by it again for an hour helps no one
    }

    [Fact]
    public void With_nothing_else_to_do_it_waits_and_says_when_the_window_opens()
    {
        var (worker, run) = HandedBackForTheCane();
        worker.Credit[File.Id] = worker.Finished = true;
        Frames(run, Now.AddMinutes(10));

        Assert.True(run.Active && !run.Paused);
        Assert.Equal(Now.AddMinutes(61), run.NextWindow);
        Assert.StartsWith("Waiting for Elder Cane. The next window opens at", run.Status);
        Assert.Equal(2, worker.Batches.Count);
        Frames(run, Now.AddMinutes(56));
        Assert.Equal(Ids(Cane), worker.Batches[2].Ids);
        Assert.False(worker.Batches[2].HandBack);
    }

    [Fact]
    public void A_window_beyond_the_run_time_limit_holds_with_the_reason()
    {
        var limit = Now.AddMinutes(50);
        var (worker, run) = HandedBackForTheCane(limit);
        worker.Credit[File.Id] = worker.Finished = true;
        Frames(run, Now.AddMinutes(10), limit);

        Assert.True(run.Paused);
        Assert.StartsWith("The next window for Elder Cane opens at", run.Status);
        Assert.EndsWith("beyond your run time limit.", run.Status);
    }

    [Fact]
    public void Parked_entries_stay_parked_through_a_pause()
    {
        var (worker, run) = HandedBackForTheCane();
        run.Pause(Now.AddMinutes(5));
        worker.Finished = true;
        Frames(run, Now.AddMinutes(6));
        Assert.True(run.Paused);
        run.Resume(Now.AddMinutes(7));
        Frames(run, Now.AddMinutes(7));

        Assert.Equal(Ids(File), worker.Batches[2].Ids);
        Frames(run, Now.AddMinutes(56));
        Assert.True(worker.Stopping);
    }

    [Fact]
    public void A_due_entry_ranked_past_the_first_candidates_still_goes_back_for_its_window()
    {
        var worker = new Worker { Room = new LogBatchLimits(FreeSlots: 7, Reserve: 5, GilLeft: null) };
        var fillers = Enumerable.Range(20, 30).Select(i => new LogEntry((uint)i, (uint)(1000 + i), 9, 21, $"Filler {i}")).ToList();
        worker.Facts[Cane.Id] = Needs([], [TimedLog], stack: 900);
        foreach (var f in fillers) worker.Facts[f.Id] = Needs([Ore], stack: f.ItemId);
        worker.Cost[Cane.Id] = 0;
        var run = new LogSession(worker, [Cane, .. fillers], 5000);
        Frames(run, Now);
        worker.HandBack = (Now.AddMinutes(62), new[] { TimedLog });
        worker.Finished = true;
        worker.Cost[Cane.Id] = 500; // its ordinary materials still to get rank it last now
        Frames(run, Now.AddMinutes(1));
        Assert.Equal(2, worker.Batches.Count);

        for (var round = 0; round < 40; round++)
        {
            Frames(run, Now.AddMinutes(58).AddSeconds(round));
            if (worker.Stopping) worker.Finished = true;
        }

        Assert.Equal(Ids(Cane), worker.Batches[2].Ids);
        Assert.Equal(3, worker.Batches.Count); // gone back once, and not stopped again
    }

    [Fact]
    public void A_parked_entry_that_cannot_be_made_any_more_leaves_its_group()
    {
        var (worker, run) = HandedBackForTheCane();
        worker.Blocked[Cane.Id] = "Save a gearset for CRP.";
        Frames(run, Now.AddMinutes(56));
        worker.Finished = true;
        Frames(run, Now.AddMinutes(57));
        for (var round = 0; round < 10; round++)
        {
            Frames(run, Now.AddMinutes(58).AddSeconds(round));
            if (worker.Stopping) worker.Finished = true;
        }

        Assert.Equal(3, worker.Batches.Count);
        Assert.Equal(Ids(File), worker.Batches[2].Ids);
        Assert.False(worker.Stopping);
    }

    [Fact]
    public void Due_entries_turned_away_by_the_bags_do_not_stop_the_batch_that_went_back()
    {
        var worker = new Worker { Room = new LogBatchLimits(FreeSlots: 8, Reserve: 5, GilLeft: null) };
        var saplings = new LogEntry(6, 304, 9, 30, "Elder Saplings");
        worker.Facts[Cane.Id] = Needs([], [TimedLog], stack: 900);
        worker.Facts[saplings.Id] = Needs([], [TimedLog], stack: 902);
        worker.Facts[File.Id] = Needs([Ore], stack: 901);
        var run = Make(worker, Cane, saplings, File);
        Frames(run, Now);
        Assert.Equal(Ids(Cane, saplings), worker.Batches[0].Ids);
        worker.HandBack = (Now.AddMinutes(61), new[] { TimedLog });
        worker.Finished = true;
        Frames(run, Now.AddMinutes(1));
        worker.Room = new LogBatchLimits(FreeSlots: 7, Reserve: 5, GilLeft: null); // room for one new stack now
        Frames(run, Now.AddMinutes(56));
        worker.Finished = true;
        Frames(run, Now.AddMinutes(57));
        Assert.Equal(Ids(Cane), worker.Batches[2].Ids);

        Frames(run, Now.AddMinutes(58));
        Assert.False(worker.Stopping);
        Assert.Equal(3, worker.Batches.Count);
    }

    [Fact]
    public void Due_entries_turned_away_by_the_bags_lead_the_next_batch_before_the_window_closes()
    {
        var worker = new Worker { Room = new LogBatchLimits(FreeSlots: 8, Reserve: 5, GilLeft: null) };
        var saplings = new LogEntry(6, 304, 9, 30, "Elder Saplings");
        worker.Facts[Cane.Id] = Needs([], [TimedLog], stack: 900);
        worker.Facts[saplings.Id] = Needs([], [TimedLog], stack: 902);
        worker.Facts[File.Id] = Needs([Ore], stack: 901);
        var run = Make(worker, Cane, saplings, File);
        Frames(run, Now);
        worker.HandBack = (Now.AddMinutes(61), new[] { TimedLog });
        worker.Finished = true;
        Frames(run, Now.AddMinutes(1));
        worker.Room = new LogBatchLimits(FreeSlots: 7, Reserve: 5, GilLeft: null); // room for one new stack now
        worker.Cost[saplings.Id] = 500; // it ranks last on its own
        Frames(run, Now.AddMinutes(56));
        worker.Finished = true;
        Frames(run, Now.AddMinutes(57));
        Assert.Equal(Ids(Cane), worker.Batches[2].Ids);

        worker.Credit[Cane.Id] = true;
        worker.Finished = true;
        Frames(run, Now.AddMinutes(62));

        Assert.Equal(Ids(saplings), worker.Batches[3].Ids);
    }

    [Fact]
    public void A_due_group_goes_before_entries_being_retried_one_at_a_time()
    {
        var worker = new Worker { Room = new LogBatchLimits(FreeSlots: 7, Reserve: 5, GilLeft: null) };
        worker.Facts[Cane.Id] = Needs([], [TimedLog], stack: 900);
        foreach (var e in new[] { File, Saw, Pick }) worker.Facts[e.Id] = Needs([Ore], stack: 901);
        var run = Make(worker, Cane, File, Saw, Pick);
        Frames(run, Now);
        worker.HandBack = (Now.AddMinutes(61), new[] { TimedLog });
        worker.Finished = true;
        Frames(run, Now.AddMinutes(1));
        Assert.Equal(Ids(File, Saw, Pick), worker.Batches[1].Ids);
        worker.Failure = "The run could not buy Iron Ore.";
        worker.Finished = true;
        Frames(run, Now.AddMinutes(2));
        Assert.Equal(Ids(File), worker.Batches[2].Ids);

        Frames(run, Now.AddMinutes(56));
        Assert.True(worker.Stopping);
        worker.Credit[File.Id] = worker.Finished = true;
        Frames(run, Now.AddMinutes(57));

        Assert.Equal(Ids(Cane), worker.Batches[3].Ids);
        Assert.True(worker.Batches[3].HandBack); // the entries still to be tried alone are work to turn to as well
    }

    /// <summary>
    /// Entries that need the closed node and more: they join its group, but only a batch that has everything else can go back for the node.
    /// </summary>
    [Fact]
    public void With_nothing_else_to_do_the_rest_is_got_for_entries_that_need_the_closed_node_too()
    {
        var saplings = new LogEntry(6, 304, 9, 31, "Elder Saplings");
        var (worker, run) = HandedBackForTheCane(others: saplings);
        worker.Facts[saplings.Id] = Needs([Log], [TimedLog], stack: 902);
        worker.Room = new LogBatchLimits(FreeSlots: 8, Reserve: 5, GilLeft: null); // one slot stays free for the cane
        worker.Finished = true;
        worker.Credit[File.Id] = true;
        Frames(run, Now.AddMinutes(10));

        Assert.Equal(Ids(saplings), worker.Batches[2].Ids);
        Assert.True(worker.Batches[2].HandBack); // it joins the others by the node once it has the rest
        worker.Facts[saplings.Id] = Needs([], [TimedLog], stack: 902);
        worker.HandBack = (Now.AddMinutes(61), new[] { TimedLog });
        worker.Finished = true;
        Frames(run, Now.AddMinutes(20));

        Assert.Equal(3, worker.Batches.Count);
        Assert.StartsWith("Waiting for ", run.Status);
        worker.Room = new LogBatchLimits(FreeSlots: 100, Reserve: 5, GilLeft: null);
        Frames(run, Now.AddMinutes(56));
        Assert.Equal(Ids(Cane, saplings), worker.Batches[3].Ids);
    }

    [Fact]
    public void The_rest_is_not_got_with_the_node_about_to_open_or_beyond_the_run_time_limit()
    {
        var saplings = new LogEntry(6, 304, 9, 31, "Elder Saplings");
        var (worker, run) = HandedBackForTheCane(others: saplings);
        worker.Facts[saplings.Id] = Needs([Log], [TimedLog], stack: 902);
        worker.Room = new LogBatchLimits(FreeSlots: 8, Reserve: 5, GilLeft: null);
        worker.Credit[File.Id] = worker.Finished = true;
        Frames(run, Now.AddMinutes(54)); // back for the node at 0:56
        Assert.Equal(2, worker.Batches.Count);

        var limit = Now.AddMinutes(50);
        (worker, run) = HandedBackForTheCane(limit, others: saplings);
        worker.Facts[saplings.Id] = Needs([Log], [TimedLog], stack: 902);
        worker.Room = new LogBatchLimits(FreeSlots: 8, Reserve: 5, GilLeft: null);
        worker.Credit[File.Id] = worker.Finished = true;
        Frames(run, Now.AddMinutes(10), limit);
        Assert.Equal(2, worker.Batches.Count);
        Assert.True(run.Paused);
    }

    [Fact]
    public void A_node_that_opens_only_after_the_run_time_limit_is_not_gone_back_for()
    {
        var limit = Now.AddMinutes(60);
        var (worker, run) = HandedBackForTheCane(limit); // opens at 1:01, back for it at 0:56
        Frames(run, Now.AddMinutes(57), limit);
        Assert.False(worker.Stopping);
        worker.Credit[File.Id] = worker.Finished = true;
        Frames(run, Now.AddMinutes(58), limit);

        Assert.Equal(2, worker.Batches.Count);
        Assert.True(run.Paused);
        Assert.EndsWith("beyond your run time limit.", run.Status);
    }

    [Fact]
    public void A_sale_for_a_little_more_room_waits_while_a_node_is_about_to_open()
    {
        var seller = new SaleVisit();
        var worker = new Worker { Room = new LogBatchLimits(FreeSlots: 7, Reserve: 5, GilLeft: null) };
        worker.Facts[Cane.Id] = Needs([], [TimedLog], stack: 900);
        worker.Facts[File.Id] = Needs([Ore], stack: 901);
        var run = new LogSession(worker, [Cane, File], 5000, sales: seller);
        Frames(run, Now);
        worker.HandBack = (Now.AddMinutes(61), new[] { TimedLog });
        worker.Finished = true;
        Frames(run, Now.AddMinutes(1));
        Frames(run, Now.AddMinutes(56), sell: true, free: 8);
        Assert.True(worker.Stopping);
        worker.Finished = true;
        Frames(run, Now.AddMinutes(57), sell: true, free: 8);

        Assert.Equal(0, seller.Visits);
        Assert.Equal(Ids(Cane), worker.Batches[2].Ids);

        // The group has gone: the next chance to sell is taken.
        worker.Credit[Cane.Id] = worker.Finished = true;
        Frames(run, Now.AddMinutes(62), sell: true, free: 8);
        Assert.Equal(1, seller.Visits);
    }

    [Fact]
    public void A_group_whose_run_sets_off_long_before_the_opening_is_gone_back_for_in_time()
    {
        var (worker, run) = HandedBackForTheCane(lead: TimeSpan.FromMinutes(20)); // opens at 1:01
        Frames(run, Now.AddMinutes(37));
        Assert.False(worker.Stopping);
        Frames(run, Now.AddMinutes(38));
        Assert.True(worker.Stopping);
    }

    private sealed class SaleVisit : ILogSaleVisit
    {
        public bool Available = true;
        public bool Finished { get; set; }
        public int Visits;
        public string? Failure { get; set; }
        public string Status => "Selling Logbook items";
        public readonly List<(uint[]? KeepFor, bool Everything)> Asked = [];
        public bool TryBegin(IReadOnlySet<uint>? keepFor, bool everything)
        {
            if (!Available) return false;
            Asked.Add((keepFor?.Order().ToArray(), everything));
            Visits++;
            Available = false;
            return true;
        }
        public void Tick() { }
        public void Cancel() { }
    }

    [Fact]
    public void A_batch_that_earns_scrips_gets_more_time_as_long_as_it_gets_on()
    {
        var worker = new Worker();
        var run = Make(worker, File);
        Frames(run, Now);
        worker.Progress = 7;
        Frames(run, Now.AddHours(2.1));
        Assert.True(run.Active);
        Frames(run, Now.AddHours(4));
        Assert.True(run.Active);
        // Nothing more since: now it is stuck.
        Frames(run, Now.AddHours(4.3));
        Assert.False(run.Active);
        Assert.True(run.Problem);
    }
}
