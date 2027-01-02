using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Gathering;
using Provenance.Core.Logic.Timing;
using Provenance.Modules.Logbook.Logic;
using Xunit;

namespace Provenance.Tests;

public partial class LogbookSessionTests
{
    private sealed class GatheringWorker : Worker, IGatheringLogWorker
    {
        public TimeSpan? RetryDelay { get; set; }
        public bool WaitingAtEmptySite;
        public int Yielded;
        public uint PreferredPoint;
        public void BeginVisit(LogEntry entry, int startingGil, uint preferredPoint)
        {
            PreferredPoint = preferredPoint;
            Begin(entry, startingGil);
        }
        private static (uint, uint) Site(uint id) => id == Orange.Id || id == Bamboo.Id ? (139u, 232u) : (134u, id);
        public (uint Territory, uint Group)? WaitingAt => WaitingAtEmptySite ? Site(Starts[^1].Id) : null;
        public LogEntry? LastInspected { get; private set; }
        LogOpportunity ILogWorker.Inspect(LogEntry entry, DateTimeOffset now)
        {
            LastInspected = entry;
            return Inspect(entry, now) with { Site = Site(entry.Id) };
        }
        public void DeferVisit()
        {
            Assert.True(WaitingAtEmptySite);
            WaitingAtEmptySite = false;
            Yielded++;
            WindowClosed = Finished = true;
        }
        public TimeSpan OpeningLeft { get; set; } = TimeSpan.FromMinutes(6);
        public bool Resting;
        public bool Rechecking(LogEntry entry) => Resting;
        public readonly HashSet<uint> Offered = [];
        public int Checks;
        public LogEntry? ContinueAtNode(IEnumerable<LogEntry> candidates)
        {
            Checks++;
            return candidates.FirstOrDefault(e => Offered.Contains(e.ItemId) && Recorded(e) == false);
        }
    }

    // GatheringPoint 31026 in territory 139, 07:00 to 10:00 ET.
    private static readonly LogEntry Orange = new(275, 7595, 17, 50, "Blood Orange");
    private static readonly LogEntry Bamboo = new(283, 5365, 17, 50, "Bamboo Stick");
    private static readonly DateTimeOffset Seven = DateTimeOffset.UnixEpoch.AddSeconds(7 * Eorzea.RealSecondsPerHour);

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void A_confirmed_discovery_always_reports_its_own_section_once(bool timed, bool pause)
    {
        var worker = new GatheringWorker { InSections = true };
        worker.Routes[Orange.Id] = new(8, ClosesAt: timed ? Seven.AddMinutes(6) : null, Land: new(31026, true, true));
        var seller = new SaleVisit();
        var run = InSections(worker, seller, Orange);
        Go(run, Seven);
        Assert.Equal(Orange, run.Current);
        worker.Finished = true;
        if (pause)
        {
            Go(run, Seven.AddSeconds(2));
            run.Pause(Seven.AddSeconds(3));
            Assert.True(run.Paused);
            Assert.Empty(run.TakeNotes());
            Assert.Equal(0, seller.Visits);
            run.Resume(Seven.AddSeconds(4));
        }
        worker.Credit[Orange.Id] = true;
        Go(run, Seven.AddSeconds(5));
        Assert.Single(worker.Starts);
        Assert.Equal(1, run.Added);
        Assert.Equal([Orange], run.TakeRecorded());
        Assert.Equal(["Levels 41 to 50 are done for now."], run.TakeNotes());
        Assert.Equal(1, seller.Visits);
        EndVisit(seller);
        Go(run, Seven.AddSeconds(6));
        Assert.Empty(run.TakeNotes());
        Assert.False(run.Active);
    }

    [Fact]
    public void A_short_detour_does_not_trigger_a_sale_before_the_ordinary_route()
    {
        var worker = new GatheringWorker { InSections = true };
        worker.Routes[Orange.Id] = new(8, ClosesAt: Seven.AddMinutes(5), Land: new(31026, true, true));
        worker.Routes[Near.Id] = new(8, Land: new(10, true, true));
        var seller = new SaleVisit();
        var run = InSections(worker, seller, Orange, Near);
        Go(run, Seven);
        Assert.Equal(Orange, run.Current);
        Complete(worker);
        Go(run, Seven.AddSeconds(6));
        Assert.Equal(Near, run.Current);
        Assert.Empty(run.TakeNotes());
        Assert.Equal(0, seller.Visits);
        Complete(worker);
        Go(run, Seven.AddSeconds(12));
        Assert.Equal(["Levels 1 to 10 are done for now.", "Levels 41 to 50 are done for now."], run.TakeNotes());
        Assert.Equal(1, seller.Visits);
    }

    [Fact]
    public void Gathering_finishes_local_discoveries_across_levels_without_selling_or_reporting_early()
    {
        var worker = new GatheringWorker { InSections = true };
        worker.Routes[Near.Id] = new(27, Land: new(110, Local: false, SameJob: true));
        worker.Routes[Quartz.Id] = new(8, Land: new(111, Local: true, SameJob: false));
        worker.Routes[Mythril.Id] = new(13, Land: new(112, Local: true, SameJob: true));
        var seller = new SaleVisit();
        var run = InSections(worker, seller, Near, Quartz, Mythril);
        Go(run, Seven);
        Assert.Equal(Mythril, run.Current);
        Complete(worker);
        Go(run, Seven.AddMinutes(1));
        Assert.Equal(Quartz, run.Current);
        Assert.Empty(run.TakeNotes());
        Complete(worker);
        Go(run, Seven.AddMinutes(2));
        Assert.Equal(Near, run.Current);
        Assert.Empty(run.TakeNotes());
        Assert.Equal(0, seller.Visits);
        Complete(worker);
        Go(run, Seven.AddMinutes(3));
        Assert.Equal(1, seller.Visits);
        Assert.Equal(["Levels 1 to 10 are done for now.", "Levels 11 to 20 are done for now.",
            "Levels 21 to 30 are done for now."], run.TakeNotes());
        EndVisit(seller);
        Go(run, Seven.AddMinutes(4));
        Assert.Empty(run.TakeNotes());
        Assert.False(run.Active);
    }

    [Fact]
    public void A_lower_group_first_credited_on_retry_is_reported_once_even_after_higher_levels()
    {
        var worker = new GatheringWorker { InSections = true, RetryDelay = TimeSpan.FromSeconds(30) };
        worker.Routes[Near.Id] = new(8, Land: new(210, Local: true, SameJob: true));
        worker.Routes[Mythril.Id] = new(13, Land: new(211, Local: true, SameJob: true));
        var run = InSections(worker, new SaleVisit { Available = false }, Near, Mythril);
        Go(run, Seven);
        Assert.Equal(Near, run.Current);
        NoUseNow(worker);
        Go(run, Seven.AddSeconds(1));
        Assert.Equal(Mythril, run.Current);
        Complete(worker);
        Go(run, Seven.AddSeconds(3));
        var notes = run.TakeNotes();
        Assert.Contains("Levels 21 to 30 are done for now.", notes);
        Assert.DoesNotContain("Levels 1 to 10 are done for now.", notes);
        Go(run, Seven.AddSeconds(32));
        Assert.Equal(Near, run.Current);
        Complete(worker);
        Go(run, Seven.AddSeconds(34));
        Assert.Equal(["Levels 1 to 10 are done for now."], run.TakeNotes());
        Assert.Equal(2, run.Added);
        Assert.False(run.Active);
    }

    [Fact]
    public void A_higher_level_discovery_on_an_extra_swing_reports_both_ranges_at_the_end_of_the_route()
    {
        var worker = new GatheringWorker { InSections = true, Offered = { Quartz.ItemId } };
        worker.Routes[Near.Id] = worker.Routes[Quartz.Id] = new(8, Land: new(210, Local: true, SameJob: true));
        var seller = new SaleVisit();
        var run = InSections(worker, seller, Near, Quartz);
        Go(run, Seven);
        Assert.Equal(Near, run.Current);
        worker.Credit[Near.Id] = true;
        Go(run, Seven.AddSeconds(1));
        Assert.Equal(Quartz, run.Current);
        Assert.Empty(run.TakeNotes());
        worker.Credit[Quartz.Id] = true;
        worker.Finished = true;
        Go(run, Seven.AddSeconds(2));
        Assert.Equal(2, run.Added);
        Assert.Single(worker.Starts);
        Assert.Equal(1, seller.Visits);
        Assert.Equal(["Levels 1 to 10 are done for now.", "Levels 11 to 20 are done for now."], run.TakeNotes());
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public void Shared_timed_points_compete_by_server_deadline_across_frames(int extraSeconds, bool shared)
    {
        var worker = new GatheringWorker { InSections = true };
        var closes = Seven.AddMinutes(6);
        var local = Seven.AddHours(1);
        worker.Routes[Near.Id] = GatheringRoute.LocalTime(new(8, ClosesAt: closes, Land: new(210, true, true)), Seven, local);
        worker.Routes[Quartz.Id] = worker.Routes[Mythril.Id] = GatheringRoute.LocalTime(
            new(8, ClosesAt: closes.AddSeconds(extraSeconds), Land: new(211, true, true)), Seven, local.AddMilliseconds(100));
        Assert.Equal(local.AddMinutes(6).AddSeconds(extraSeconds).AddMilliseconds(100), worker.Routes[Quartz.Id].ClosesAt);
        var run = InSections(worker, new SaleVisit(), Near, Mythril, Quartz);
        Go(run, local.AddMilliseconds(100));
        Assert.Equal(shared ? Quartz : Near, run.Current);
        Assert.Equal(shared ? 211u : 0u, worker.PreferredPoint);
    }

    [Fact]
    public void The_cheaper_trip_wins_when_the_same_opening_is_observed_in_different_frames()
    {
        var worker = new GatheringWorker { InSections = true };
        var opens = Seven.AddSeconds(12);
        var local = Seven.AddHours(1);
        worker.Routes[Orange.Id] = GatheringRoute.LocalTime(
            new(50, opens, DepartsAt: opens.AddSeconds(-50), Land: new(210, false, true)), Seven, local);
        worker.Routes[Timed.Id] = GatheringRoute.LocalTime(
            new(20, opens, DepartsAt: opens.AddSeconds(-20), Land: new(310, false, true)), Seven, local.AddMilliseconds(100));
        var run = InSections(worker, new SaleVisit(), Orange, Timed);
        Go(run, local.AddMilliseconds(100));
        Assert.Equal(Timed, run.Current);
        Assert.Single(worker.Starts);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public void A_later_departure_only_holds_an_early_trip_for_an_earlier_server_opening(int seconds, bool leave)
    {
        var worker = new GatheringWorker { InSections = true };
        var opens = Seven.AddSeconds(12);
        var local = Seven.AddHours(1);
        worker.Routes[Orange.Id] = GatheringRoute.LocalTime(
            new(6, opens, DepartsAt: opens.AddSeconds(-6), Land: new(210, true, true)), Seven, local);
        worker.Routes[Timed.Id] = GatheringRoute.LocalTime(
            new(20, opens.AddSeconds(seconds), DepartsAt: opens.AddSeconds(seconds - 20), Land: new(310, false, true)),
            Seven, local.AddMilliseconds(100));
        var run = InSections(worker, new SaleVisit(), Orange, Timed);
        Go(run, local.AddMilliseconds(100));
        Assert.Equal(local.AddSeconds(12), run.NextWindow);
        if (leave) Assert.Equal(Timed, run.Current);
        else Assert.Empty(worker.Starts);
    }

    [Fact]
    public void The_next_departure_uses_the_server_opening_then_the_local_departure_time()
    {
        var worker = new GatheringWorker { InSections = true };
        var opens = Seven.AddSeconds(60);
        var local = Seven.AddHours(1);
        worker.Routes[Orange.Id] = GatheringRoute.LocalTime(
            new(6, opens, DepartsAt: opens.AddSeconds(-6), Land: new(210, true, true)), Seven, local);
        worker.Routes[Timed.Id] = GatheringRoute.LocalTime(
            new(20, opens, DepartsAt: opens.AddSeconds(-20), Land: new(310, false, true)), Seven, local.AddMilliseconds(100));
        var run = InSections(worker, new SaleVisit(), Orange, Timed);
        Go(run, local.AddMilliseconds(100));
        Assert.Empty(worker.Starts);
        Assert.Equal(local.AddSeconds(60).AddMilliseconds(100), run.NextWindow);
        Go(run, local.AddSeconds(41));
        Assert.Equal(Timed, run.Current);
    }

    private static (LogSession Run, GatheringWorker Worker) SurveySharedStop()
    {
        var worker = new GatheringWorker { InSections = true };
        worker.Routes[Near.Id] = new(8, Land: new(121, true, true));
        worker.Routes[Quartz.Id] = worker.Routes[Mythril.Id] = new(8, Land: new(210, true, true));
        var run = InSections(worker, new SaleVisit(), Near, Quartz, Mythril);
        for (var i = 0; i < 8 && worker.LastInspected != Mythril; i++) run.Tick(Seven, 134);
        Assert.Equal(Mythril, worker.LastInspected);
        Assert.Empty(worker.Starts);
        return (run, worker);
    }

    [Theory]
    [InlineData("recorded")]
    [InlineData("blocked")]
    [InlineData("different point")]
    [InlineData("retry")]
    [InlineData("window")]
    public void A_discovery_that_is_no_longer_eligible_cannot_promote_a_shared_point(string change)
    {
        var (run, worker) = SurveySharedStop();
        var stale = worker.Routes[Mythril.Id];
        if (change == "recorded") worker.Credit[Mythril.Id] = true;
        worker.Routes[Mythril.Id] = change switch
        {
            "blocked" => new(Blocked: "Locked."),
            "different point" => new(8, Land: new(211, true, true)),
            "retry" => stale with { RetryAt = Seven.AddMinutes(1) },
            "window" => stale with { OpensAt = Seven.AddMinutes(1) },
            _ => stale,
        };
        Go(run, Seven);
        Assert.Equal(Near.Id, Assert.Single(worker.Starts).Id);
        Assert.Equal(0u, worker.PreferredPoint);
    }

    [Theory]
    [InlineData("recorded")]
    [InlineData("blocked")]
    [InlineData("later")]
    public void Losing_the_lead_of_a_shared_stop_refreshes_the_other_trips(string change)
    {
        var (run, worker) = SurveySharedStop();
        worker.Routes[Mythril.Id] = new(7, Land: new(210, true, true));
        if (change == "recorded") worker.Credit[Quartz.Id] = true;
        if (change == "blocked") worker.Routes[Quartz.Id] = new(Blocked: "Locked.");
        if (change == "later") worker.Routes[Quartz.Id] = new(RetryAt: Seven.AddMinutes(1));
        Go(run, Seven);
        Assert.Equal(Mythril.Id, Assert.Single(worker.Starts).Id);
        Assert.Equal(0u, worker.PreferredPoint);
    }

    [Fact]
    public void A_second_gathering_slot_is_not_offered_until_its_local_opening()
    {
        var worker = new GatheringWorker { InSections = true, Offered = { Timed.ItemId } };
        var local = Seven.AddHours(1);
        worker.Routes[Near.Id] = new(8, Land: new(210, true, true));
        worker.Routes[Timed.Id] = GatheringRoute.LocalTime(
            new(20, Seven.AddSeconds(12), DepartsAt: Seven.AddSeconds(-8), Land: new(210, true, true)), Seven, local);
        var run = InSections(worker, new SaleVisit { Available = false }, Near, Timed);
        Go(run, local);
        Assert.Equal(Near, run.Current);
        worker.Credit[Near.Id] = true;
        Go(run, local.AddSeconds(1));
        Assert.Equal(Near, run.Current);
        Assert.True(worker.Stopping);
    }

    [Fact]
    public void Equal_trips_favour_the_exact_point_with_another_missing_item_but_never_over_a_short_opening()
    {
        var worker = new GatheringWorker { InSections = true };
        worker.Routes[Near.Id] = new(8, Land: new(210, Local: true, SameJob: true));
        worker.Routes[Quartz.Id] = worker.Routes[Mythril.Id] = new(8, Land: new(211, Local: true, SameJob: true));
        worker.Routes[Timed.Id] = new(60, ClosesAt: Seven.AddMinutes(5), Land: new(212, Local: false, SameJob: false));
        var run = InSections(worker, new SaleVisit(), Near, Mythril, Quartz, Timed);
        Go(run, Seven);
        Assert.Equal(Timed, run.Current);
        Assert.Equal(0u, worker.PreferredPoint);
        Complete(worker);
        Go(run, Seven.AddMinutes(1));
        Assert.Equal(Quartz, run.Current);
        Assert.Equal(211u, worker.PreferredPoint);
        Assert.Equal(1, run.Added);
        Assert.Equal([Timed], run.TakeRecorded());
    }

    [Theory]
    [InlineData(0, 0, false)]
    [InlineData(210, 211, false)]
    [InlineData(210, 210, true)]
    public void No_bonus_for_sibling_or_unshareable_or_already_recorded_discoveries(int first, int second, bool recorded)
    {
        var worker = new GatheringWorker { InSections = true };
        worker.Routes[Near.Id] = new(8, Land: new(121, true, true));
        worker.Routes[Quartz.Id] = new(8, Land: new((uint)first, true, true));
        worker.Routes[Mythril.Id] = new(8, Land: new((uint)second, true, true));
        worker.Credit[Mythril.Id] = recorded;
        Go(InSections(worker, new SaleVisit(), Near, Mythril, Quartz), Seven);
        Assert.Equal(Near.Id, Assert.Single(worker.Starts).Id);
        Assert.Equal(0u, worker.PreferredPoint);
    }

    [Fact]
    public void One_arr_visit_uses_remaining_swings_and_credits_each_discovery_once()
    {
        var worker = new GatheringWorker { InSections = true, Offered = { Orange.ItemId, Bamboo.ItemId } };
        worker.Routes[Orange.Id] = worker.Routes[Bamboo.Id] = new(15, ClosesAt: Seven.AddMinutes(6));
        var run = InSections(worker, new SaleVisit { Available = false }, Orange, Bamboo, Near);
        Go(run, Seven);
        Assert.Equal(Orange, run.Current);
        Assert.Equal(0, worker.Checks);
        worker.Credit[Orange.Id] = true;
        Go(run, Seven.AddSeconds(1));
        Assert.Equal(Bamboo, run.Current);
        Assert.False(worker.Stopping);
        Assert.Single(worker.Starts);
        Assert.Equal([Orange], run.TakeRecorded());
        Assert.Equal(1, run.Added);
        worker.Credit[Bamboo.Id] = true;
        Go(run, Seven.AddSeconds(2));
        Assert.True(worker.Stopping);
        worker.Finished = true;
        Go(run, Seven.AddSeconds(3));
        Assert.Equal([Bamboo], run.TakeRecorded());
        Assert.Equal(2, run.Added);
        Assert.Equal([Orange.Id, Near.Id], worker.Starts.Select(s => s.Id));
    }

    [Theory]
    [InlineData("pause")]
    [InlineData("stop")]
    [InlineData("bags")]
    [InlineData("review")]
    [InlineData("run limit")]
    [InlineData("no swings")]
    public void Stops_and_bag_limits_win_over_an_extra_discovery(string reason)
    {
        var worker = new GatheringWorker { InSections = true, Offered = { Bamboo.ItemId } };
        var run = InSections(worker, new SaleVisit(), Orange, Bamboo);
        Go(run, Seven);
        worker.Credit[Orange.Id] = true;
        if (reason == "pause") run.Pause(Seven);
        if (reason == "stop") run.Stop("Stop", false, false, Seven);
        if (reason == "review") worker.NeedsReview = true;
        if (reason == "no swings") worker.Finished = true;
        run.Tick(Seven, 134, reason == "run limit" ? Seven : null, sellOutputs: true, freeSlots: reason == "bags" ? 6 : 25);
        Assert.Equal(0, worker.Checks);
        Assert.NotEqual(Bamboo, run.Current);
    }

    [Fact]
    public void Blocked_and_closed_items_cannot_join_an_open_window_even_if_the_slot_is_visible()
    {
        var worker = new GatheringWorker { InSections = true, Offered = { Bamboo.ItemId, Timed.ItemId } };
        worker.Routes[Bamboo.Id] = new(Blocked: "Quest needed");
        worker.Routes[Timed.Id] = new(40, Seven.AddSeconds(20), DepartsAt: Seven.AddSeconds(-20));
        var run = InSections(worker, new SaleVisit(), Orange, Bamboo, Timed);
        Go(run, Seven);
        Assert.Equal(Orange, run.Current);
        worker.Credit[Orange.Id] = true;
        Go(run, Seven.AddSeconds(1));
        Assert.True(worker.Stopping);
        Assert.Equal(Orange, run.Current);
    }

    [Fact]
    public void Open_arr_node_goes_before_setting_off_early_or_finishing_a_lower_section()
    {
        var worker = new GatheringWorker { InSections = true };
        var open = GatheringRoute.Pick([new(232, 139, default, 45, true, 0x380, 17)], Seven)!.Value;
        Assert.Equal(Seven.AddSeconds(525), open.ClosesAt);
        worker.Routes[Orange.Id] = new(45, ClosesAt: open.ClosesAt);
        worker.Routes[Timed.Id] = new(10, Seven.AddSeconds(9), DepartsAt: Seven.AddSeconds(-1));
        worker.Routes[Near.Id] = new(1);
        var seller = new SaleVisit();
        var run = InSections(worker, seller, Near, Timed, Orange, Quartz);

        Go(run, Seven);
        Assert.Equal(Orange.Id, Assert.Single(worker.Starts).Id);
        Complete(worker);
        worker.Routes[Timed.Id] = new(10, ClosesAt: Seven.AddMinutes(6));
        Go(run, Seven.AddSeconds(60));
        Assert.Equal(Timed.Id, worker.Starts[^1].Id);
        Complete(worker);
        Go(run, Seven.AddSeconds(80));
        Assert.Equal(Near.Id, worker.Starts[^1].Id);
        Assert.Equal(0, seller.Visits);
        Complete(worker);
        Go(run, Seven.AddSeconds(90));
        Assert.Equal(1, seller.Visits);
        Assert.Contains("Levels 1 to 10 are done for now.", run.TakeNotes());
    }

    [Fact]
    public void Only_the_first_missing_slot_of_an_opening_gets_a_second_look_in_it()
    {
        var windows = new TimedNodeWindows();
        var site = new GatheringSite(232, 139, default, 8, true, 0x380, 17);
        var at = Seven.AddSeconds(60);
        Assert.Equal((TimedNodeWindows.RecheckAfter, true), site.AfterFailure(true, missingSlot: true, null, windows, at));
        Assert.Equal((TimedNodeWindows.RecheckAfter, true), site.AfterFailure(true, missingSlot: true, at - Day, windows, at));
        Assert.Equal((null, true), site.AfterFailure(true, missingSlot: true, Seven.AddSeconds(5), windows, at));
        Assert.Equal((null, true), site.AfterFailure(true, missingSlot: false, null, windows, at));

        // Four hours are longer than the usual rest. The next try still belongs to the next opening.
        var fourHours = site with { Mask = 0x780 };
        Assert.Equal((TimeSpan.FromSeconds(640), true), fourHours.AfterFailure(true, missingSlot: true, Seven.AddSeconds(5), windows, at));
        Assert.Equal((null, true), fourHours.AfterFailure(true, missingSlot: false, null, windows, at));
        // Without a window there is nothing to wait for.
        Assert.Equal((null, true), (site with { Mask = Eorzea.AllHours }).AfterFailure(true, missingSlot: true, Seven.AddSeconds(5), windows, at));

        // A resting group is out for everyone already, so it isn't held against this entry.
        windows.RetryUnconfirmed(139, 232, site.Mask, at);
        Assert.Equal((null, false), site.AfterFailure(true, missingSlot: false, null, windows, at));
        Assert.Equal((null, true), (site with { Territory = 140 }).AfterFailure(true, missingSlot: false, null, windows, at));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Ordinary_or_final_failures_leave_the_normal_retry_policy_in_place(bool timed, bool retryable)
    {
        var windows = new TimedNodeWindows();
        var site = new GatheringSite(232, 139, default, 8, timed, 0x380, 17);
        windows.RetryUnconfirmed(139, 232, site.Mask, Seven);
        var failure = site.AfterFailure(retryable, missingSlot: true, null, windows, Seven);
        Assert.Null(failure.Delay);
        Assert.True(failure.AvoidGroup);
    }

    [Fact]
    public void A_missing_slot_rests_only_its_own_item_then_retries_during_the_same_window()
    {
        var site = new GatheringSite(232, 139, default, 8, true, 0x380, 17);
        var worker = new GatheringWorker { InSections = true, RetryDelay = site.AfterFailure(true, missingSlot: true, null, new(), Seven).Delay };
        worker.Routes[Orange.Id] = worker.Routes[Bamboo.Id] = new(8, ClosesAt: Seven.AddMinutes(6));
        var run = InSections(worker, new SaleVisit { Available = false }, Orange, Bamboo);
        Go(run, Seven);
        Assert.Equal(Orange, run.Current);
        NoUseNow(worker);
        Go(run, Seven.AddSeconds(5));
        Assert.Equal(Bamboo, run.Current);
        worker.Offered.Add(Orange.ItemId);
        worker.Credit[Bamboo.Id] = true;
        Go(run, Seven.AddSeconds(8));
        Assert.True(worker.Stopping);
        Assert.Equal(Bamboo, run.Current);
        Complete(worker);
        Go(run, Seven.AddSeconds(10));
        Assert.Equal(Seven.AddSeconds(35), run.NextWindow);
        Go(run, Seven.AddSeconds(34));
        Assert.Equal(2, worker.Starts.Count);
        Go(run, Seven.AddSeconds(35));
        Assert.Equal(Orange, run.Current);
        Assert.Equal(1, run.Added);
    }

    [Fact]
    public void A_retry_becoming_due_during_the_visit_can_use_a_spare_swing_after_credit()
    {
        var worker = new GatheringWorker { InSections = true, RetryDelay = TimeSpan.FromSeconds(30) };
        worker.Routes[Orange.Id] = worker.Routes[Bamboo.Id] = new(8, ClosesAt: Seven.AddMinutes(6));
        var run = InSections(worker, new SaleVisit { Available = false }, Orange, Bamboo);
        Go(run, Seven);
        NoUseNow(worker);
        Go(run, Seven.AddSeconds(5));
        Assert.Equal(Bamboo, run.Current);
        worker.Offered.Add(Orange.ItemId);
        worker.Credit[Bamboo.Id] = true;
        Go(run, Seven.AddSeconds(36));
        Assert.False(worker.Stopping);
        Assert.Equal(Orange, run.Current);
        Assert.Equal([Bamboo], run.TakeRecorded());
        worker.Credit[Orange.Id] = true;
        Go(run, Seven.AddSeconds(38));
        Complete(worker);
        Go(run, Seven.AddSeconds(40));
        Assert.Equal([Orange], run.TakeRecorded());
        Assert.Equal(2, worker.Starts.Count);
        Assert.Equal(2, run.Added);
    }

    [Fact]
    public void An_unavailable_timed_site_yields_to_available_work_then_retries_at_its_later_openings()
    {
        var worker = new GatheringWorker { InSections = true };
        worker.Routes[Orange.Id] = new(8, ClosesAt: Seven.AddMinutes(6));
        worker.Routes[Near.Id] = new(5);
        var run = InSections(worker, new SaleVisit { Available = false }, Orange, Near);
        Go(run, Seven);
        NoUseNow(worker);
        Go(run, Seven.AddSeconds(5));
        Assert.Equal(Near.Id, worker.Starts[^1].Id);
        Complete(worker);
        Go(run, Seven.AddSeconds(15));
        Assert.Equal(Seven.AddSeconds(5) + LogSession.TryLaterAfter, run.NextWindow);

        for (var opening = 1; opening < LogSession.TryLaterTimes; opening++)
        {
            var opens = Seven + Day * opening;
            worker.Routes[Orange.Id] = new(8, opens, DepartsAt: opens.AddSeconds(-8));
            Go(run, opens.AddMinutes(-30));
            Assert.Equal(opens, run.NextWindow);
            Go(run, opens.AddSeconds(-8));
            Assert.Equal(Orange, run.Current);
            NoUseNow(worker);
            Go(run, opens.AddSeconds(35));
        }
        Assert.Equal(LogSession.TryLaterTimes, worker.Starts.Count(s => s.Id == Orange.Id));
        Assert.True(run.Paused);
        Assert.Contains(NoLanding, run.Status);
    }

    [Fact]
    public void Unsettled_arrival_defers_the_whole_site_temporarily_without_claiming_an_empty_sweep()
    {
        var windows = new TimedNodeWindows();
        var spot = new GatheringSite(232, 139, default, 8, true, 0x380, 17);
        var other = spot with { BaseId = 999, TravelSeconds = 25 };
        windows.RetryUnconfirmed(139, 232, spot.Mask, Seven);
        Assert.Equal(Seven.AddSeconds(30), GatheringRoute.Pick([spot], Seven, windows: windows)?.OpensAt);
        Assert.Equal(other, GatheringRoute.Pick([spot, other], Seven, windows: windows)?.Site);
        Assert.Equal(TimeSpan.Zero, windows.Wait(139, 232, spot.Mask, Seven.AddSeconds(30)));
        Assert.False(windows.RetryAfterSweep(139, 232, spot.Mask, Seven.AddSeconds(35)));
        windows.Harvested(139, 232, spot.Mask, Seven.AddSeconds(70));
        windows.RetryUnconfirmed(139, 232, spot.Mask, Seven.AddSeconds(75));
        Assert.Equal(Seven.AddMinutes(70), GatheringRoute.Pick([spot], Seven.AddSeconds(80), windows: windows)?.OpensAt);
    }

    [Fact]
    public void Sharing_is_possible_when_two_items_at_the_same_node_open_during_travel()
    {
        var worker = new GatheringWorker { InSections = true, Offered = { Bamboo.ItemId } };
        worker.Routes[Orange.Id] = worker.Routes[Bamboo.Id] = new(25, Seven.AddSeconds(12), DepartsAt: Seven.AddSeconds(-13));
        var run = InSections(worker, new SaleVisit(), Orange, Bamboo);
        Go(run, Seven);
        Assert.Equal(Orange, run.Current);
        worker.Routes[Orange.Id] = worker.Routes[Bamboo.Id] = new(0, ClosesAt: Seven.AddMinutes(6));
        worker.Credit[Orange.Id] = true;
        Go(run, Seven.AddSeconds(28));
        Assert.Equal(Bamboo, run.Current);
        Assert.Single(worker.Starts);
        Assert.Equal(1, run.Added);
    }

    [Fact]
    public void A_trip_already_due_at_departure_can_open_while_the_first_node_is_still_empty()
    {
        var worker = new GatheringWorker { InSections = true };
        worker.Routes[Orange.Id] = new(15, ClosesAt: Seven.AddMinutes(6));
        worker.Routes[Timed.Id] = new(30, Seven.AddSeconds(24), DepartsAt: Seven.AddSeconds(-6));
        var run = InSections(worker, new SaleVisit(), Orange, Timed);
        Go(run, Seven);
        Assert.Equal(Orange, run.Current);
        worker.WaitingAtEmptySite = true;
        Go(run, Seven.AddSeconds(21));
        Assert.Equal(0, worker.Yielded);
        worker.Routes[Timed.Id] = new(30, ClosesAt: Seven.AddMinutes(5));
        worker.Routes[Orange.Id] = new(1, Seven.AddSeconds(54), DepartsAt: Seven.AddSeconds(53));
        Go(run, Seven.AddSeconds(24));
        Assert.Equal(1, worker.Yielded);
        Assert.Equal(Timed, run.Current);
    }

    [Fact]
    public void An_empty_landing_can_yield_before_the_search_moves_to_another_spawn()
    {
        var worker = new GatheringWorker { InSections = true };
        worker.Routes[Orange.Id] = new(45, ClosesAt: Seven.AddMinutes(6));
        worker.Routes[Near.Id] = new(8);
        var run = InSections(worker, new SaleVisit { Available = false }, Orange, Near);
        Go(run, Seven);
        Assert.Equal(Orange, run.Current);

        var arrival = Seven.AddSeconds(45);
        var landing = new TimedLanding(default, arrival.UtcDateTime);
        for (var frame = 0; frame <= 24 && worker.Yielded == 0; frame++)
        {
            var now = arrival.AddMilliseconds(frame * 250);
            // After spawn grace an empty spot moves the gatherer on, clearing this landing before the next poll.
            if (landing.Observe(now.UtcDateTime, 1, default, true, false, now - Seven) == SpotArrival.Empty) break;
            worker.WaitingAtEmptySite = TimedLanding.MayLeave(now - Seven, landing.LandedFor(now.UtcDateTime), otherSpotsLeft: false, opensOnce: false);
            if (now - arrival < AirCheck.Settle) Assert.False(worker.WaitingAtEmptySite);
            run.Tick(now, 134);
        }
        Assert.Equal(1, worker.Yielded);
        worker.Routes[Orange.Id] = new(2, arrival.AddSeconds(35), DepartsAt: arrival.AddSeconds(33));
        Go(run, arrival.AddSeconds(6));
        Assert.Equal(Near, run.Current);
    }

    [Fact]
    public void Travel_can_bring_a_previously_unreachable_window_back_into_range()
    {
        var worker = new GatheringWorker { InSections = true };
        worker.Routes[Orange.Id] = new(25, ClosesAt: Seven.AddMinutes(6));
        // The distant site would close during the original journey. That survey picked the next opening.
        worker.Routes[Timed.Id] = new(90, Seven.AddMinutes(70), DepartsAt: Seven.AddMinutes(68.5));
        var run = InSections(worker, new SaleVisit { Available = false }, Orange, Timed);
        Go(run, Seven);
        Assert.Equal(Orange, run.Current);
        worker.WaitingAtEmptySite = true;
        worker.Routes[Timed.Id] = new(5, ArrivesAt: Seven.AddSeconds(35), ClosesAt: Seven.AddMinutes(1));
        worker.Routes[Orange.Id] = new(1, Seven.AddSeconds(60), DepartsAt: Seven.AddSeconds(59));
        Go(run, Seven.AddSeconds(30));
        Assert.Equal(1, worker.Yielded);
        Assert.Equal(Timed, run.Current);
    }

    [Fact]
    public void A_first_empty_spot_leads_to_the_second_spawn_before_any_other_work()
    {
        var worker = new GatheringWorker { InSections = true };
        worker.Routes[Orange.Id] = new(25, ClosesAt: Seven.AddMinutes(6));
        worker.Routes[Near.Id] = new(8);
        var run = InSections(worker, new SaleVisit { Available = false }, Orange, Near);
        Go(run, Seven);
        Assert.Equal(Orange, run.Current);

        var windows = new TimedNodeWindows();
        var site = new GatherPoint(31026, 232, 139, 17, 50, true, 0x380, 0, 50, false, true);
        var first = new GatheringSpot(site.PointId, Vector3.Zero);
        var second = new GatheringSpot(site.PointId, new Vector3(110, 0, 0));
        var at = Seven.AddSeconds(25);
        var landing = new TimedLanding(first.At, at.UtcDateTime);
        var now = at;
        for (; landing.Observe(now.UtcDateTime, 1, first.At, true, false, now - Seven) != SpotArrival.Empty; now = now.AddMilliseconds(250))
        {
            Assert.True(now < at.AddSeconds(20));
            foreach (var opensOnce in new[] { false, true })
            {
                worker.WaitingAtEmptySite = TimedLanding.MayLeave(now - Seven, landing.LandedFor(now.UtcDateTime),
                    windows.Remaining(site, [first, second], first.At, now).Any(s => s != first), opensOnce);
                run.Tick(now, 134);
            }
        }
        Assert.Equal(SpotArrival.Empty, windows.Arrival(site, first, now, true, null, null));
        Assert.Equal(second, Assert.Single(windows.Remaining(site, [first, second], first.At, now)));
        Assert.Equal(0, worker.Yielded);
        Assert.Equal(Orange, run.Current);
    }

    [Fact]
    public void An_empty_site_is_left_for_other_work_only_once_in_each_opening()
    {
        var worker = new GatheringWorker { InSections = true };
        void EndVisit() => (worker.WaitingAtEmptySite, worker.WindowClosed, worker.Finished) = (false, true, true);
        worker.Routes[Orange.Id] = new(25, ClosesAt: Seven.AddSeconds(525));
        worker.Routes[Near.Id] = new(8);
        worker.Routes[Timed.Id] = new(5, Seven.AddSeconds(65), DepartsAt: Seven.AddSeconds(60));
        var run = InSections(worker, new SaleVisit { Available = false }, Orange, Near, Timed);
        Go(run, Seven);
        worker.WaitingAtEmptySite = true;
        worker.OpeningLeft = TimeSpan.FromSeconds(495);
        worker.Routes[Orange.Id] = new(20, Seven.AddSeconds(60), DepartsAt: Seven.AddSeconds(40));
        Go(run, Seven.AddSeconds(30));
        Assert.Equal(Near, run.Current);
        worker.WindowClosed = false;
        Complete(worker);
        Go(run, Seven.AddSeconds(47));
        Assert.Equal(Orange, run.Current);

        // Back while the site still rests: this opening has had its detour, so the search is finished first.
        worker.WaitingAtEmptySite = true;
        worker.Routes[Timed.Id] = new(3, ClosesAt: Seven.AddSeconds(500));
        worker.Routes[Orange.Id] = new(1, Seven.AddSeconds(85), DepartsAt: Seven.AddSeconds(84));
        Go(run, Seven.AddSeconds(55));
        Assert.Equal(1, worker.Yielded);
        Assert.Equal(Orange, run.Current);

        // That search ends the visit by itself, and the other work goes then.
        EndVisit();
        worker.Routes[Orange.Id] = new(1, Seven.AddSeconds(100), DepartsAt: Seven.AddSeconds(99));
        Go(run, Seven.AddSeconds(70));
        Assert.Equal(Timed, run.Current);
        EndVisit();
        worker.Routes[Orange.Id] = new(1, ClosesAt: Seven.AddSeconds(499));
        Go(run, Seven.AddSeconds(100));
        Assert.Equal(Orange, run.Current);
        worker.WaitingAtEmptySite = true;
        Go(run, Seven.AddSeconds(110));
        Assert.Equal(1, worker.Yielded);
        Assert.Equal(Orange, run.Current);

        // The next opening has a detour of its own.
        worker.Routes[Timed.Id] = new(3);
        worker.Routes[Orange.Id] = new(1, Seven.AddSeconds(555), DepartsAt: Seven.AddSeconds(554));
        Go(run, Seven.AddSeconds(525));
        Assert.Equal(2, worker.Yielded);
        Assert.Equal(Timed, run.Current);
    }

    [Fact]
    public void An_ordinary_entry_can_take_over_when_the_only_arr_node_is_missing()
    {
        var worker = new GatheringWorker { InSections = true };
        worker.Routes[Orange.Id] = new(25, ClosesAt: Seven.AddMinutes(6));
        worker.Routes[Near.Id] = new(8);
        var run = InSections(worker, new SaleVisit { Available = false }, Orange, Near);
        Go(run, Seven);
        Assert.Equal(Orange, run.Current);
        worker.WaitingAtEmptySite = true;
        worker.Routes[Orange.Id] = new(2, Seven.AddSeconds(70), DepartsAt: Seven.AddSeconds(68));
        Go(run, Seven.AddSeconds(40));
        Assert.Equal(Near, run.Current);
        Assert.Equal(1, worker.Yielded);
        Complete(worker);
        Go(run, Seven.AddSeconds(62));
        Assert.Equal(Seven.AddSeconds(70), run.NextWindow);
    }

    [Fact]
    public void An_expired_item_retry_can_take_over_during_the_next_empty_visit()
    {
        var worker = new GatheringWorker { InSections = true, RetryDelay = TimeSpan.FromSeconds(30) };
        worker.Routes[Orange.Id] = new(10, ClosesAt: Seven.AddMinutes(4));
        worker.Routes[Timed.Id] = new(35, ClosesAt: Seven.AddMinutes(6));
        var run = InSections(worker, new SaleVisit { Available = false }, Orange, Timed);
        Go(run, Seven);
        Assert.Equal(Orange, run.Current);
        NoUseNow(worker);
        Go(run, Seven.AddSeconds(5));
        Assert.Equal(Timed, run.Current);
        worker.WaitingAtEmptySite = true;
        Go(run, Seven.AddSeconds(33));
        Assert.Equal(0, worker.Yielded);
        worker.Routes[Timed.Id] = new(1, Seven.AddSeconds(65), DepartsAt: Seven.AddSeconds(64));
        Go(run, Seven.AddSeconds(35));
        Assert.Equal(1, worker.Yielded);
        Assert.Equal(Orange, run.Current);
    }

    [Fact]
    public void A_second_item_at_the_same_empty_node_does_not_count_as_another_destination()
    {
        var worker = new GatheringWorker { InSections = true };
        worker.Routes[Orange.Id] = worker.Routes[Bamboo.Id] = new(20, ClosesAt: Seven.AddMinutes(5));
        var run = InSections(worker, new SaleVisit(), Orange, Bamboo);
        Go(run, Seven);
        worker.WaitingAtEmptySite = true;
        Go(run, Seven.AddSeconds(25));
        Assert.Equal(0, worker.Yielded);
        Assert.Single(worker.Starts);
        Assert.Equal(Orange, run.Current);
    }

    [Theory]
    [InlineData("recorded")]
    [InlineData("blocked")]
    [InlineData("closed")]
    public void An_outdated_alternative_does_not_interrupt_a_wait(string reason)
    {
        var worker = new GatheringWorker { InSections = true };
        worker.Routes[Orange.Id] = new(25, ClosesAt: Seven.AddMinutes(4));
        worker.Routes[Timed.Id] = new(35, ClosesAt: Seven.AddMinutes(5));
        var run = InSections(worker, new SaleVisit(), Orange, Timed);
        Go(run, Seven);
        worker.WaitingAtEmptySite = true;
        if (reason == "recorded") worker.Credit[Timed.Id] = true;
        if (reason == "blocked") worker.Routes[Timed.Id] = new(Blocked: "Can't get there");
        if (reason == "closed") worker.Routes[Timed.Id] = new(1, Seven.AddMinutes(70));
        Go(run, Seven.AddSeconds(47));
        Assert.Equal(0, worker.Yielded);
        Assert.Single(worker.Starts);
    }

    [Fact]
    public void When_another_timed_node_opens_a_waiting_worker_yields_once_without_failing_the_entry()
    {
        var worker = new GatheringWorker { InSections = true };
        worker.Routes[Orange.Id] = new(25, ClosesAt: Seven.AddMinutes(6));
        worker.Routes[Timed.Id] = new(5, Seven.AddSeconds(35), DepartsAt: Seven.AddSeconds(30));
        var run = InSections(worker, new SaleVisit { Available = false }, Orange, Timed);
        Go(run, Seven);
        Assert.Equal(Orange, run.Current);
        worker.WaitingAtEmptySite = true;
        Go(run, Seven.AddSeconds(31));
        Assert.Equal(0, worker.Yielded);

        worker.Routes[Timed.Id] = new(5, ClosesAt: Seven.AddMinutes(6));
        worker.Routes[Orange.Id] = new(0, Seven.AddSeconds(65), DepartsAt: Seven.AddSeconds(65));
        Go(run, Seven.AddSeconds(35));
        Assert.Equal(1, worker.Yielded);
        Assert.Equal(Timed, run.Current);
        Assert.Equal(0, run.Added);
        Assert.DoesNotContain(run.Describe(), line => line.StartsWith("tried "));
        worker.WindowClosed = false;
        Complete(worker);
        Go(run, Seven.AddSeconds(40));
        worker.Routes[Orange.Id] = new(25, ClosesAt: Seven.AddMinutes(6));
        Go(run, Seven.AddSeconds(65));
        Assert.Equal(Orange, run.Current);
        Assert.Equal(1, run.Added);
    }

    [Fact]
    public void Two_missing_sites_do_not_bounce_between_each_other_while_waiting_for_a_spawn()
    {
        var worker = new GatheringWorker { InSections = true };
        worker.Routes[Orange.Id] = new(25, ClosesAt: Seven.AddMinutes(6));
        worker.Routes[Timed.Id] = new(35, ClosesAt: Seven.AddMinutes(6));
        var run = InSections(worker, new SaleVisit { Available = false }, Orange, Timed);
        Go(run, Seven);
        Assert.Equal(Orange, run.Current);
        worker.WaitingAtEmptySite = true;
        worker.Routes[Orange.Id] = new(20, Seven.AddSeconds(60), DepartsAt: Seven.AddSeconds(40));
        Go(run, Seven.AddSeconds(30));
        Assert.Equal(Timed, run.Current);
        worker.WaitingAtEmptySite = true;
        worker.Routes[Orange.Id] = new(25, ClosesAt: Seven.AddMinutes(6));
        worker.Routes[Timed.Id] = new(10, Seven.AddSeconds(90), DepartsAt: Seven.AddSeconds(80));
        Go(run, Seven.AddSeconds(60));
        Assert.Equal(Orange, run.Current);
        worker.WaitingAtEmptySite = true;
        Go(run, Seven.AddSeconds(90));
        Assert.Equal(2, worker.Yielded);
        Assert.Equal([Orange.Id, Timed.Id, Orange.Id], worker.Starts.Select(s => s.Id));
    }

    [Fact]
    public void Another_opening_does_not_interrupt_a_visit_in_progress()
    {
        var worker = new GatheringWorker { InSections = true };
        worker.Routes[Orange.Id] = new(5, ClosesAt: Seven.AddMinutes(6));
        worker.Routes[Timed.Id] = new(5, Seven.AddSeconds(12), DepartsAt: Seven.AddSeconds(7));
        var run = InSections(worker, new SaleVisit(), Orange, Timed);
        Go(run, Seven);
        Go(run, Seven.AddSeconds(13));
        Assert.Equal(0, worker.Yielded);
        Assert.False(worker.Stopping);
        Assert.Equal(Orange, run.Current);
    }

    [Fact]
    public void A_node_that_opened_during_the_survey_overtakes_ordinary_work()
    {
        var worker = new GatheringWorker { InSections = true };
        worker.Routes[Orange.Id] = new(25, Seven.AddSeconds(1), DepartsAt: Seven.AddSeconds(-24));
        worker.Routes[Near.Id] = new(3);
        var run = InSections(worker, new SaleVisit(), Orange, Near);
        run.Tick(Seven, 134);
        Assert.Empty(worker.Starts);
        worker.Routes[Orange.Id] = new(25, ClosesAt: Seven.AddMinutes(8));
        Go(run, Seven.AddSeconds(1));
        Assert.Equal(Orange, run.Current);
    }

    [Fact]
    public void An_open_node_that_became_a_closed_early_trip_during_the_survey_loses_priority()
    {
        var worker = new GatheringWorker { InSections = true };
        worker.Routes[Orange.Id] = new(25, ClosesAt: Seven.AddMinutes(4));
        worker.Routes[Timed.Id] = new(10, ClosesAt: Seven.AddMinutes(5));
        var run = InSections(worker, new SaleVisit(), Orange, Timed);
        run.Tick(Seven, 134);
        Assert.Empty(worker.Starts);
        worker.Routes[Orange.Id] = new(25, Seven.AddSeconds(30), DepartsAt: Seven.AddSeconds(5));
        Go(run, Seven.AddSeconds(6));
        Assert.Equal(Timed, run.Current);
    }

    [Fact]
    public void A_third_further_trip_cannot_hide_the_first_actual_opening()
    {
        var worker = new GatheringWorker { InSections = true };
        worker.Routes[Orange.Id] = new(65, Seven.AddSeconds(60), DepartsAt: Seven.AddSeconds(-5));
        worker.Routes[Timed.Id] = new(95, Seven.AddSeconds(100), DepartsAt: Seven.AddSeconds(5));
        worker.Routes[Bamboo.Id] = new(5, Seven.AddSeconds(20), DepartsAt: Seven.AddSeconds(15));
        var run = InSections(worker, new SaleVisit(), Orange, Timed, Bamboo);
        Go(run, Seven);
        Assert.Empty(worker.Starts);
        Assert.Equal(Seven.AddSeconds(20), run.NextWindow);
        Go(run, Seven.AddSeconds(15));
        Assert.Equal(Bamboo, run.Current);
    }

    [Fact]
    public void A_closed_node_never_pins_the_character_while_a_regular_target_is_available()
    {
        var worker = new GatheringWorker { InSections = true };
        worker.Routes[Orange.Id] = new(75, Seven.AddSeconds(50), DepartsAt: Seven.AddSeconds(-25));
        worker.Routes[Near.Id] = new(4);
        var run = InSections(worker, new SaleVisit(), Orange, Near);
        Go(run, Seven);
        Assert.Equal(Near.Id, Assert.Single(worker.Starts).Id);
        Complete(worker);
        Go(run, Seven.AddSeconds(10));
        Assert.Equal(Orange.Id, worker.Starts[^1].Id);
    }

    [Fact]
    public void A_later_window_with_a_long_trip_cannot_hide_a_nearer_opening()
    {
        var worker = new GatheringWorker { InSections = true };
        worker.Routes[Orange.Id] = new(90, Seven.AddSeconds(70), DepartsAt: Seven.AddSeconds(-20));
        worker.Routes[Timed.Id] = new(10, Seven.AddSeconds(30), DepartsAt: Seven.AddSeconds(20));
        var run = InSections(worker, new SaleVisit(), Orange, Timed);
        Go(run, Seven);
        Assert.Empty(worker.Starts);
        Assert.Equal(Seven.AddSeconds(30), run.NextWindow);
        Go(run, Seven.AddSeconds(20));
        Assert.Equal(Timed.Id, Assert.Single(worker.Starts).Id);
    }

    [Fact]
    public void Earlier_opening_wins_when_two_timed_trips_are_due()
    {
        var worker = new GatheringWorker { InSections = true };
        worker.Routes[Orange.Id] = new(100, Seven.AddSeconds(20), DepartsAt: Seven.AddSeconds(-80));
        worker.Routes[Timed.Id] = new(45, Seven.AddSeconds(40), DepartsAt: Seven.AddSeconds(-5));
        Go(InSections(worker, new SaleVisit(), Timed, Orange), Seven);
        Assert.Equal(Orange.Id, Assert.Single(worker.Starts).Id);
    }

    [Fact]
    public void Comparable_trips_favour_the_item_with_only_one_source_and_the_equipped_job()
    {
        var single = new GatheringSite(232, 139, default, 18, false, 0, 17);
        var closer = single with { BaseId = 265, TravelSeconds = 13 };
        var otherJob = single with { BaseId = 236, JobId = 16, TravelSeconds = 16 };
        Assert.True(single.RankCost(17, false) < closer.RankCost(17, true));
        Assert.True(single.RankCost(17, false) < otherJob.RankCost(17, false));
        Assert.True(single.RankCost(16, false) > otherJob.RankCost(16, false));
        Assert.True((single with { TravelSeconds = 40 }).RankCost(17, false) > closer.RankCost(17, true));
        Assert.True(single.RankCost(17, true) > single.RankCost(17, false));
        var scheduled = new GatheringWindow(otherJob with { Timed = true, Mask = 0x380 }, Seven);
        Assert.Equal(Seven.AddSeconds(-16), scheduled.DepartsAt);
    }

    [Fact]
    public void A_reachable_node_that_closes_first_beats_a_closer_trip_to_a_longer_window()
    {
        var worker = new GatheringWorker { InSections = true };
        worker.Routes[Orange.Id] = new(45, ClosesAt: Seven.AddSeconds(75));
        worker.Routes[Timed.Id] = new(10, ClosesAt: Seven.AddMinutes(6));
        Go(InSections(worker, new SaleVisit(), Timed, Orange), Seven);
        Assert.Equal(Orange.Id, Assert.Single(worker.Starts).Id);
    }
}
