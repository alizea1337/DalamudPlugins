using System;
using System.Collections.Generic;
using Provenance.Modules.Logbook.Logic;
using Xunit;

namespace Provenance.Tests;

public partial class LogbookSessionTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;
    private static readonly LogEntry Near = new(1, 200, 16, 5, "Copper Ore");
    private static readonly LogEntry Far = new(2, 201, 16, 6, "Tin Ore");
    private static readonly LogEntry Timed = new(3, 202, 16, 50, "Gold Ore");

    private class Worker : ILogWorker
    {
        public readonly Dictionary<uint, bool?> Credit = [];
        public readonly Dictionary<uint, LogOpportunity> Routes = [];
        public readonly List<(uint Id, int Gil)> Starts = [];
        public bool Stopping, Cancelled;
        public bool TrackKillCredit { get; init; }
        public bool SingleTarget { get; set; }
        public bool InSections { get; init; }
        public bool PausedAfterHunt { get; set; }
        public void ResumeHuntCheck() { PausedAfterHunt = Finished = false; }
        public bool Finished { get; set; }
        public string? Failure { get; set; }
        public bool NeedsReview { get; set; }
        public bool WindowClosed { get; set; }
        public bool TryLater { get; set; }
        public string? DoneText { get; set; }
        public string Status => "Gathering";
        public bool? Recorded(LogEntry entry) => Credit.GetValueOrDefault(entry.Id, false);
        public LogOpportunity Inspect(LogEntry entry, DateTimeOffset now) => Routes.GetValueOrDefault(entry.Id);
        public void Begin(LogEntry entry, int startingGil)
        {
            Starts.Add((entry.Id, startingGil));
            Stopping = Finished = TryLater = false;
            Failure = null;
        }
        public void Tick() { }
        public void RequestStop() => Stopping = true;
        public void Cancel() => Cancelled = true;
    }

    [Theory]
    [InlineData(false, null, 0)]
    [InlineData(true, null, 1)]
    [InlineData(false, "No kill credit", 0)]
    [InlineData(true, "Still under attack", 1)]
    public void HuntingLogStopsAtSelectedTargetAndOnlyRecordsRealCredit(bool credited, string? failure, int added)
    {
        var worker = new Worker { SingleTarget = true };
        var session = Make(worker, Near);
        for (var i = 0; i < 4; i++) session.Tick(Now, 130);
        Assert.Single(worker.Starts);
        worker.Credit[Near.Id] = credited;
        worker.Finished = true;
        worker.Failure = failure;
        session.Tick(Now, 130);
        Assert.False(session.Active);
        Assert.Equal(added, session.Added);
        Assert.Equal(failure != null, session.Problem);
        Assert.Equal(failure ?? worker.Status, session.Status);
    }

    private static LogSession Make(Worker worker, params LogEntry[] entries) =>
        new(worker, entries, 5000);

    [Fact]
    public void Confirmed_kill_survives_an_unreadable_log_during_defence_only_for_this_entry()
    {
        var worker = new Worker { TrackKillCredit = true };
        var session = Make(worker, Near, Far);
        Frames(session, Now);
        var first = Assert.Single(worker.Starts).Id;
        worker.Credit[first] = true;
        session.Tick(Now.AddSeconds(1), 130);
        Assert.True(worker.Stopping);
        worker.Credit[first] = null;
        worker.Finished = worker.NeedsReview = true;
        worker.Failure = "Defence failed";
        Frames(session, Now.AddSeconds(2));
        Assert.True(session.Paused);
        Assert.Equal(1, session.Added);
        Assert.Equal(first, Assert.Single(session.TakeRecorded()).Id);

        worker.Credit[first] = true;
        worker.NeedsReview = false;
        session.Resume(Now.AddSeconds(3));
        Frames(session, Now.AddSeconds(4));
        Assert.NotEqual(first, worker.Starts[^1].Id);
        Assert.False(worker.Stopping);
        worker.Finished = worker.NeedsReview = true;
        Frames(session, Now.AddSeconds(5));
        Assert.Equal(1, session.Added);
        Assert.Empty(session.TakeRecorded());
    }

    [Fact]
    public void Other_workers_still_leave_the_last_action_for_review_before_counting_it()
    {
        var worker = new Worker();
        var session = Make(worker, Near);
        Frames(session, Now);
        worker.Credit[Near.Id] = true;
        worker.Finished = worker.NeedsReview = true;
        Frames(session, Now.AddSeconds(1));
        Assert.True(session.Paused);
        Assert.Equal(0, session.Added);
        Assert.Empty(session.TakeRecorded());
    }

    [Theory]
    [InlineData(true, true, false)]
    [InlineData(false, true, true)]
    [InlineData(false, false, true)]
    public void A_failed_defence_never_restarts_on_the_next_log_target_even_after_credit(bool credited,
        bool unsafeToContinue, bool stillInCombat)
    {
        var worker = new Worker { TrackKillCredit = true };
        var session = Make(worker, Near, Far);
        Frames(session, Now);
        var first = Assert.Single(worker.Starts).Id;
        worker.Credit[first] = credited;
        worker.Finished = true;
        worker.Failure = "Could not fight off the attacker.";
        worker.NeedsReview = HuntingPlan.HoldAfterFailure(true, unsafeToContinue, stillInCombat);
        Frames(session, Now.AddSeconds(1));
        Assert.True(session.Paused);
        Assert.Equal(worker.Failure, session.Status);
        Assert.Single(worker.Starts);
        Assert.Equal(credited ? 1 : 0, session.Added);
        if (credited) Assert.Equal(first, Assert.Single(session.TakeRecorded()).Id);
        else Assert.Empty(session.TakeRecorded());
        Assert.Empty(session.TakeRecorded());
        worker.NeedsReview = false;
        session.Resume(Now.AddSeconds(2));
        Frames(session, Now.AddSeconds(3));
        Assert.Equal(credited ? 1 : 0, session.Added);
        Assert.Empty(session.TakeRecorded());
        if (credited) Assert.NotEqual(first, worker.Starts[^1].Id);
        Assert.False(HuntingPlan.HoldAfterFailure(true, false, false));
        Assert.False(HuntingPlan.HoldAfterFailure(false, true, true)); // Single target reports the failure and ends.
    }

    private sealed class SaleVisit : ILogSaleVisit
    {
        public bool Available = true;
        public bool Finished { get; set; }
        public int Visits, Ticks, Cancels;
        public string? Failure { get; set; }
        public string Status => "Selling Logbook items";
        public readonly List<(int? KeptRecipes, bool Everything)> Asked = [];
        public bool TryBegin(IReadOnlySet<uint>? keepFor, bool everything)
        {
            if (!Available) return false;
            Asked.Add((keepFor?.Count, everything));
            Visits++;
            Available = false;
            return true;
        }
        public void Tick() => Ticks++;
        public void Cancel() => Cancels++;
    }

    [Theory]
    [InlineData(true, 10, 0)]
    [InlineData(false, 9, 0)]
    [InlineData(true, 9, 1)]
    public void Vendor_visit_starts_only_below_ten_slots_when_enabled(bool enabled, int freeSlots, int visits)
    {
        var seller = new SaleVisit();
        var worker = new Worker();
        var run = new LogSession(worker, [Near], 5000, sales: seller);
        run.Tick(Now, 134, sellOutputs: enabled, freeSlots: freeSlots);
        Assert.Equal(visits, seller.Visits);
        Assert.Empty(worker.Starts);
    }

    [Fact]
    public void Finishes_the_current_entry_then_makes_room_and_resumes_with_the_next_entry()
    {
        var seller = new SaleVisit();
        var worker = new Worker();
        var run = new LogSession(worker, [Near, Far], 5000, sales: seller);
        Frames(run, Now);
        run.Tick(Now, 134, securityStop: "Bag reserve", sellOutputs: true, freeSlots: 2);
        Assert.True(worker.Stopping);
        Assert.Equal(0, seller.Visits);
        worker.Credit[Near.Id] = worker.Finished = true;
        run.Tick(Now, 134, securityStop: "Bag reserve", sellOutputs: true, freeSlots: 2);
        run.Tick(Now, 134, securityStop: "Bag reserve", sellOutputs: true, freeSlots: 2);
        Assert.Equal(1, run.Added);
        Assert.Equal(1, seller.Visits);
        Assert.Single(worker.Starts);
        seller.Finished = true;
        run.Tick(Now, 134, sellOutputs: true, freeSlots: 12);
        Frames(run, Now.AddSeconds(1));
        Assert.Equal(Far.Id, worker.Starts[1].Id);
    }

    [Fact]
    public void A_hunt_pause_retains_the_worker_and_rechecks_before_a_sale_or_second_recipe()
    {
        var worker = new Worker();
        var seller = new SaleVisit();
        var run = new LogSession(worker, [Near, Far], 5000, sales: seller);
        Frames(run, Now);
        run.Pause(Now);
        Frames(run, Now.AddSeconds(3));
        Assert.False(run.Paused);
        worker.PausedAfterHunt = worker.Finished = true;
        Frames(run, Now.AddSeconds(10));
        Assert.True(run.Paused);
        Assert.False(worker.Cancelled);
        run.Resume(Now.AddMinutes(2));
        run.Tick(Now.AddMinutes(2), 134, securityStop: "Bag reserve", sellOutputs: true, freeSlots: 2);
        Assert.False(worker.Finished);
        Assert.Equal(0, seller.Visits);
        Assert.Single(worker.Starts);
        worker.Finished = worker.PausedAfterHunt = true;
        run.Tick(Now.AddMinutes(2).AddSeconds(5), 134, securityStop: "Bag reserve", sellOutputs: true, freeSlots: 2);
        Assert.Equal(1, seller.Visits);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_terminal_hunt_failure_while_yielding_holds_both_the_sale_and_second_recipe(bool pause)
    {
        var worker = new Worker();
        var seller = new SaleVisit();
        var run = new LogSession(worker, [Near, Far], 5000, sales: seller);
        Frames(run, Now);
        if (pause) run.Pause(Now);
        run.Tick(Now, 134, securityStop: pause ? null : "Bag reserve", sellOutputs: true, freeSlots: pause ? 15 : 2);
        Assert.True(worker.Stopping);
        Assert.False(run.Paused);
        Assert.Equal(0, seller.Visits);
        worker.NeedsReview = worker.Finished = true;
        worker.Failure = "Combat timed out";
        Frames(run, Now.AddMinutes(1));
        Assert.Equal(worker.Failure, run.Status);
        Assert.True(run.Paused);
        Assert.Single(worker.Starts);
        Assert.Equal(0, seller.Visits);
    }

    [Fact]
    public void Restarts_an_unrecorded_entry_after_selling_intermediate_outputs_at_the_bag_reserve()
    {
        var seller = new SaleVisit();
        var worker = new Worker();
        var run = new LogSession(worker, [Near], 5000, sales: seller);
        Frames(run, Now);
        run.Tick(Now, 134, securityStop: "Bag reserve", sellOutputs: true, freeSlots: 2);
        Assert.True(worker.Stopping);
        worker.Finished = true; // Left the gathering point before finding the log target.
        run.Tick(Now, 134, securityStop: "Bag reserve", sellOutputs: true, freeSlots: 2);
        run.Tick(Now.AddSeconds(1), 134, securityStop: "Bag reserve", sellOutputs: true, freeSlots: 2);
        Assert.Equal(1, seller.Visits);
        seller.Finished = true;
        run.Tick(Now.AddSeconds(2), 134, sellOutputs: true, freeSlots: 12);
        Frames(run, Now.AddSeconds(3));
        Assert.Equal(2, worker.Starts.Count);
        Assert.Equal(Near.Id, worker.Starts[1].Id);
        Assert.Equal(0, run.Added);
    }

    [Fact]
    public void Low_bags_with_nothing_eligible_respect_the_security_reserve()
    {
        var seller = new SaleVisit { Available = false };
        var worker = new Worker();
        var run = new LogSession(worker, [Near], 5000, sales: seller);
        run.Tick(Now, 134, securityStop: "Bag reserve", sellOutputs: true, freeSlots: 2);
        Assert.False(run.Active);
        Assert.Equal("Bag reserve", run.Status);
        Assert.Empty(worker.Starts);
    }

    [Fact]
    public void The_final_entry_can_trigger_a_sale_before_the_expedition_finishes()
    {
        var seller = new SaleVisit { Available = false };
        var worker = new Worker();
        var run = new LogSession(worker, [Near], 5000, sales: seller);
        run.Tick(Now, 134, sellOutputs: true, freeSlots: 9);
        run.Tick(Now, 134, sellOutputs: true, freeSlots: 9);
        Assert.Single(worker.Starts);

        worker.Credit[Near.Id] = worker.Finished = seller.Available = true;
        run.Tick(Now, 134, sellOutputs: true, freeSlots: 8);
        run.Tick(Now, 134, sellOutputs: true, freeSlots: 8);
        Assert.Equal(1, seller.Visits);
        Assert.True(run.Active);
        seller.Finished = true;
        run.Tick(Now, 134, sellOutputs: true, freeSlots: 12);
        Frames(run, Now);
        Assert.False(run.Active);
        Assert.Equal(1, run.Added);
    }

    [Fact]
    public void A_merchant_failure_waits_for_the_player_before_trying_more_work()
    {
        var seller = new SaleVisit { Failure = "The merchant did not confirm the sale." };
        var worker = new Worker();
        var run = new LogSession(worker, [Near], 5000, sales: seller);
        run.Tick(Now, 134, sellOutputs: true, freeSlots: 9);
        Frames(run, Now.AddSeconds(1));
        Assert.True(run.Paused);
        Assert.Equal(seller.Failure, run.Status);
        Assert.Equal(1, seller.Visits);
        Assert.Equal(1, seller.Cancels);
        Assert.Empty(worker.Starts);
    }

    [Theory]
    [InlineData("pause")]
    [InlineData("stop")]
    [InlineData("time limit")]
    [InlineData("disabled")]
    public void An_interrupted_vendor_visit_issues_no_more_sales(string interrupt)
    {
        var seller = new SaleVisit();
        var run = new LogSession(new Worker(), [Near], 5000, sales: seller);
        run.Tick(Now, 134, sellOutputs: true, freeSlots: 9);
        var before = seller.Ticks;
        if (interrupt == "pause") run.Pause(Now);
        if (interrupt == "stop") run.Stop("Stopped", false, false, Now);
        run.Tick(Now, 134, runUntil: interrupt == "time limit" ? Now : null, sellOutputs: interrupt != "disabled", freeSlots: 9);
        Assert.Equal(1, seller.Cancels);
        Assert.Equal(before, seller.Ticks);
    }

    // Several game frames can share a timestamp. Advancing them must never start the same entry twice.
    private static void Frames(LogSession run, DateTimeOffset time, DateTimeOffset? runUntil = null)
    {
        for (var i = 0; i < 8; i++) run.Tick(time, 134, runUntil);
    }

    [Fact]
    public void A_node_that_opens_in_time_still_needs_to_be_reachable_before_the_run_ends()
    {
        var worker = new Worker();
        worker.Routes[Timed.Id] = new(220, Now.AddSeconds(175), DepartsAt: Now.AddSeconds(-45), ArrivesAt: Now.AddSeconds(220));
        var run = Make(worker, Timed);
        Frames(run, Now, Now.AddSeconds(200));
        Assert.True(run.Paused);
        Assert.Empty(worker.Starts);
        Assert.Contains(Timed.Name, run.Status);
        Assert.Contains("reach", run.Status);
    }

    [Fact]
    public void Of_two_openings_it_is_time_to_set_off_for_the_nearer_goes_first()
    {
        var worker = new Worker();
        worker.Routes[Near.Id] = new(25, Now.AddSeconds(1), DepartsAt: Now);
        worker.Routes[Timed.Id] = new(5, Now.AddSeconds(5), DepartsAt: Now);
        var run = Make(worker, Near, Timed);
        run.Tick(Now, 134);
        Frames(run, Now.AddSeconds(2)); // one has opened since the survey
        Assert.Equal(Timed.Id, Assert.Single(worker.Starts).Id);
        worker.Credit[Timed.Id] = worker.Finished = true;
        Frames(run, Now.AddSeconds(20));
        Assert.Equal(Near.Id, worker.Starts[1].Id);
    }

    [Fact]
    public void Sets_off_in_time_for_an_opening_before_doing_nearer_work()
    {
        var worker = new Worker();
        worker.Routes[Near.Id] = new(5);
        worker.Routes[Timed.Id] = new(60, Now.AddSeconds(50), DepartsAt: Now.AddSeconds(-10));
        var run = Make(worker, Near, Timed);
        Frames(run, Now);
        Assert.Equal(Timed.Id, Assert.Single(worker.Starts).Id); // the nearer entry could take the whole window
        worker.Credit[Timed.Id] = worker.Finished = true;
        Frames(run, Now.AddSeconds(70));
        Assert.Equal(Near.Id, worker.Starts[1].Id);
    }

    [Fact]
    public void Works_on_what_can_be_had_until_it_is_time_to_set_off_for_an_opening()
    {
        var worker = new Worker();
        worker.Routes[Near.Id] = new(60);
        worker.Routes[Timed.Id] = new(5, Now.AddMinutes(10), DepartsAt: Now.AddMinutes(9));
        Frames(Make(worker, Timed, Near), Now);
        Assert.Equal(Near.Id, Assert.Single(worker.Starts).Id);
    }

    [Fact]
    public void A_window_about_to_close_goes_before_a_nearer_entry()
    {
        var worker = new Worker();
        worker.Routes[Near.Id] = new(5);
        worker.Routes[Timed.Id] = new(60, ClosesAt: Now.AddMinutes(5));
        Frames(Make(worker, Near, Timed), Now);
        Assert.Equal(Timed.Id, Assert.Single(worker.Starts).Id);
    }

    [Fact]
    public void A_window_open_for_long_leaves_the_nearer_entry_first()
    {
        var worker = new Worker();
        worker.Routes[Near.Id] = new(5);
        worker.Routes[Timed.Id] = new(60, ClosesAt: Now.AddHours(1));
        Frames(Make(worker, Near, Timed), Now);
        Assert.Equal(Near.Id, Assert.Single(worker.Starts).Id);
    }

    [Fact]
    public void Starts_nearest_available_then_verifies_credit_and_reuses_the_original_gil_baseline()
    {
        var worker = new Worker();
        worker.Routes[Near.Id] = new(2);
        worker.Routes[Far.Id] = new(12);
        worker.Routes[Timed.Id] = new(1, Now.AddMinutes(6));
        var run = Make(worker, Far, Timed, Near);
        Frames(run, Now);
        Assert.Equal([(Near.Id, 5000)], worker.Starts);
        worker.Finished = true;
        Frames(run, Now.AddSeconds(1));
        Assert.Equal(0, run.Added);
        worker.Credit[Near.Id] = true;
        Frames(run, Now.AddSeconds(2));
        Assert.Equal(1, run.Added);
        Assert.Equal([(Near.Id, 5000), (Far.Id, 5000)], worker.Starts);
        worker.Credit[Far.Id] = true;
        Frames(run, Now.AddSeconds(3));
        Assert.True(worker.Stopping);
        worker.Finished = true;
        Frames(run, Now.AddSeconds(4));
        Assert.Equal(Now.AddMinutes(6), run.NextWindow);
        Assert.False(run.Paused);
        Frames(run, Now.AddMinutes(6));
        Assert.Equal(Timed.Id, worker.Starts[^1].Id);
    }

    [Fact]
    public void Skips_an_unconfirmed_action_without_repeating_it_and_can_finish_after_manual_credit()
    {
        var worker = new Worker();
        var run = Make(worker, Near, Far);
        Frames(run, Now);
        worker.Finished = true;
        Frames(run, Now.AddSeconds(1));
        Frames(run, Now.AddMinutes(1));
        Assert.Equal([(Near.Id, 5000), (Far.Id, 5000)], worker.Starts);
        worker.Finished = true;
        worker.Credit[Far.Id] = true;
        Frames(run, Now.AddMinutes(2));
        Assert.True(run.Paused);
        Assert.Contains("Copper Ore", run.Status);
        Assert.Equal(1, run.Added);
        worker.Credit[Near.Id] = true;
        run.Resume(Now);
        Frames(run, Now.AddMinutes(3));
        Assert.False(run.Active);
        Assert.Equal(2, worker.Starts.Count);
        Assert.Equal(1, run.Added);
    }

    [Fact]
    public void Waits_within_the_original_run_limit_and_reports_a_later_revised_forecast()
    {
        var worker = new Worker();
        worker.Routes[Timed.Id] = new(0, Now.AddMinutes(45));
        var run = Make(worker, Timed);
        var limit = Now.AddHours(1);
        Frames(run, Now, limit);
        Assert.Equal(Now.AddMinutes(45), run.NextWindow);
        Frames(run, Now.AddMinutes(20), limit);
        Assert.False(run.Paused);
        worker.Routes[Timed.Id] = new(0, Now.AddHours(2));
        Frames(run, Now.AddMinutes(30), limit);
        Assert.True(run.Paused);
        Assert.Equal(Now.AddHours(2), run.NextWindow);
        Assert.Contains(Timed.Name, run.Status);
        Assert.Empty(worker.Starts);
        worker.Routes[Timed.Id] = new(0);
        run.Resume(Now);
        Frames(run, Now.AddMinutes(31), limit);
        Assert.Single(worker.Starts);
    }

    [Fact]
    public void Starts_preparing_in_time_but_checks_the_actual_bite_time_against_the_run_limit()
    {
        var worker = new Worker();
        var opens = Now.AddMinutes(70);
        worker.Routes[Timed.Id] = new(OpensAt: opens, DepartsAt: Now.AddMinutes(50));
        var run = Make(worker, Timed);
        Frames(run, Now, Now.AddHours(1));
        Assert.True(run.Paused);
        Assert.Equal(opens, run.NextWindow);
        Assert.Empty(worker.Starts);
        run.Resume(Now);
        Frames(run, Now, Now.AddHours(2));
        Assert.Equal(opens, run.NextWindow);
        Frames(run, Now.AddMinutes(50), Now.AddHours(2));
        Assert.Equal(Timed.Id, Assert.Single(worker.Starts).Id);
    }

    [Fact]
    public void No_configured_limit_waits_for_a_known_window_until_it_opens()
    {
        var worker = new Worker();
        worker.Routes[Timed.Id] = new(OpensAt: Now.AddDays(2));
        var run = Make(worker, Timed);
        Frames(run, Now);
        Frames(run, Now.AddDays(1));
        Assert.False(run.Paused);
        Assert.Empty(worker.Starts);
        Frames(run, Now.AddDays(2));
        Assert.Equal(Timed.Id, Assert.Single(worker.Starts).Id);
    }

    [Fact]
    public void Unread_or_unavailable_entries_never_report_completion()
    {
        var worker = new Worker();
        worker.Credit[Near.Id] = null;
        worker.Routes[Far.Id] = new(Blocked: "Equip a Miner gearset.");
        var run = Make(worker, Near, Far);
        Frames(run, Now);
        Assert.True(run.Active && run.Paused);
        Assert.Contains("gearset", run.Status);
        Assert.Empty(worker.Starts);
        worker.Credit[Near.Id] = false;
        run.Resume(Now);
        Frames(run, Now);
        Assert.Equal(Near.Id, Assert.Single(worker.Starts).Id);
    }

    [Fact]
    public void A_window_lost_while_travelling_is_rescheduled_after_other_work()
    {
        var worker = new Worker();
        var run = Make(worker, Near, Far);
        Frames(run, Now);
        worker.WindowClosed = worker.Finished = true;
        worker.Routes[Near.Id] = new(OpensAt: Now.AddHours(1));
        Frames(run, Now.AddSeconds(1));
        Assert.Equal([(Near.Id, 5000), (Far.Id, 5000)], worker.Starts);
        worker.WindowClosed = false;
        worker.Credit[Far.Id] = worker.Finished = true;
        Frames(run, Now.AddSeconds(2));
        Assert.Equal(Now.AddHours(1), run.NextWindow);
        Assert.False(run.Paused);
    }

    [Fact]
    public void Releases_the_character_for_ocean_fishing_when_only_voyage_entries_remain()
    {
        var worker = new Worker();
        var voyage = Timed with { Expedition = "Ocean Fishing" };
        var run = Make(worker, Near, voyage);
        Frames(run, Now);
        worker.Credit[Near.Id] = worker.Finished = true;
        Frames(run, Now.AddSeconds(1));
        Assert.False(run.Active);
        Assert.False(run.Problem);
        Assert.Contains("Ocean Fishing", run.Status);
        Assert.DoesNotContain("are complete", run.Status);
        Assert.Single(worker.Starts);
        var progress = new LogScan([Near, voyage]).Advance(2, worker.Recorded)!;
        Assert.Equal(1, progress.Completed);
        Assert.Equal(1, progress.MissingElsewhere);
    }

    [Fact]
    public void Pauses_before_an_entry_if_the_player_takes_the_gear_out_while_waiting()
    {
        var worker = new Worker();
        worker.Routes[Timed.Id] = new(OpensAt: Now.AddHours(1));
        string? busy = null;
        var run = new LogSession(worker, [Timed], 5000, beforeEntry: () => busy);
        Frames(run, Now);
        busy = "Put the rod away first.";
        Frames(run, Now.AddHours(1));
        Assert.True(run.Paused);
        Assert.Equal(busy, run.Status);
        Assert.Empty(worker.Starts);
        busy = null;
        run.Resume(Now);
        Frames(run, Now.AddHours(1));
        Assert.Single(worker.Starts);
    }

    [Fact]
    public void Manual_stop_waits_for_worker_cleanup_and_starts_no_further_entry()
    {
        var worker = new Worker();
        var run = Make(worker, Near, Far);
        Frames(run, Now);
        run.Stop("Stopped.", false, false, Now);
        Assert.True(worker.Stopping);
        Frames(run, Now);
        Assert.True(run.Active);
        worker.Finished = true;
        Frames(run, Now.AddSeconds(2));
        Assert.False(run.Active);
        Assert.Single(worker.Starts);
    }

    [Fact]
    public void Reaching_the_bag_reserve_finishes_the_current_action_and_prevents_another()
    {
        var worker = new Worker();
        var run = Make(worker, Near, Far);
        Assert.Null(LogSession.InventoryBlocker(3, 2));
        Frames(run, Now);
        var reason = LogSession.InventoryBlocker(2, 2);
        Assert.NotNull(reason);
        run.Tick(Now, 134, securityStop: reason);
        Assert.True(worker.Stopping);
        worker.Finished = true;
        run.Tick(Now, 134, securityStop: reason);
        Assert.False(run.Active);
        Assert.Equal(reason, run.Status);
        Assert.Single(worker.Starts);
        Assert.NotNull(LogSession.InventoryBlocker(0, 0));
    }

    [Fact]
    public void Reaching_a_time_limit_prevents_new_work_and_allows_the_worker_to_put_gear_away()
    {
        var worker = new Worker();
        var run = Make(worker, Near, Far);
        Frames(run, Now);
        var limit = Now.AddMinutes(2);
        Frames(run, limit, limit);
        Assert.True(worker.Stopping);
        Assert.True(run.Active);
        Assert.False(worker.Cancelled);
        worker.Finished = true;
        Frames(run, Now.AddMinutes(2));
        Assert.False(run.Active);
        Assert.True(run.Problem);
        Assert.Contains("run time limit", run.Status);
        Assert.Single(worker.Starts);
    }

    [Theory]
    [InlineData("Check your last synthesis.")]
    [InlineData("Still in combat a minute after the last drop came in. Deal with the fight, then start the order again.")]
    [InlineData("The character was knocked out before the hunt could confirm five quiet seconds after the last drop.")]
    [InlineData("The game stayed busy while preparing this recipe.")]
    public void Review_holds_the_second_entry_and_keeps_the_original_reason(string reason)
    {
        var worker = new Worker();
        var run = Make(worker, Near, Far);
        Frames(run, Now);
        worker.Failure = reason;
        worker.NeedsReview = worker.Finished = true;
        Frames(run, Now.AddSeconds(1));
        Assert.True(run.Paused);
        Assert.Equal(reason, run.Status);
        Assert.Single(worker.Starts);
    }
}
