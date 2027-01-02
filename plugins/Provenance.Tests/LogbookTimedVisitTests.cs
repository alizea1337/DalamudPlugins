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

/// <summary>What a visit to a timed gathering point counts for, over several openings.</summary>
public partial class LogbookSessionTests
{
    private static readonly GatheringSite Rare = new(232, 139, default, 15, true, 0x380, 17);
    private static readonly TimeSpan Day = TimeSpan.FromMinutes(70);

    [Fact]
    public void A_visit_counts_as_a_try_only_when_it_used_the_node_up()
    {
        var windows = new TimedNodeWindows();
        Assert.Equal((false, false), Rare.AfterVisit(false, windows, Seven.AddSeconds(60)));
        // The window closed before the node was opened, or with swings still on it.
        Assert.Equal((true, false), Rare.AfterVisit(false, windows, Seven.AddSeconds(526)));

        windows.Harvested(Rare.Territory, Rare.BaseId, Rare.Mask, Seven.AddSeconds(50));
        Assert.Equal((true, true), Rare.AfterVisit(true, windows, Seven.AddSeconds(60)));
        // The last swing can outlast the window.
        Assert.Equal((true, true), Rare.AfterVisit(true, windows, Seven.AddSeconds(526)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Three_nodes_used_up_without_their_entry_leave_it_out_and_closed_windows_do_not(bool usedUp)
    {
        var windows = new TimedNodeWindows();
        var worker = new GatheringWorker { InSections = true };
        var run = InSections(worker, new SaleVisit { Available = false }, Orange, Timed);
        var free = Seven + Day * (LogSession.TryLaterTimes - 1) + TimeSpan.FromMinutes(20);
        worker.Routes[Timed.Id] = new(5, free, DepartsAt: free);

        for (var opening = 0; opening < LogSession.TryLaterTimes; opening++)
        {
            var opens = Seven + Day * opening;
            worker.Routes[Orange.Id] = new(15, ClosesAt: opens.AddSeconds(525));
            Go(run, opens);
            Assert.Equal(Orange, run.Current);
            if (usedUp) windows.Harvested(Rare.Territory, Rare.BaseId, Rare.Mask, opens.AddSeconds(20));
            var end = Rare.AfterVisit(usedUp, windows, opens.AddSeconds(530));
            Assert.True(end.Over);
            if (end.Tried) NoUseNow(worker);
            worker.WindowClosed = worker.Finished = true;
            worker.Routes[Orange.Id] = new(15, opens + Day, DepartsAt: opens + Day - TimeSpan.FromSeconds(15));
            Go(run, opens.AddSeconds(530));
            Assert.Null(run.Current);
        }

        Go(run, free);
        Assert.Equal(Timed, run.Current);
        Complete(worker);
        Go(run, free.AddMinutes(1));
        Assert.Equal(usedUp, run.Paused);
        if (usedUp) Assert.Contains(NoLanding, run.Status);
        else Assert.Equal(Seven + Day * LogSession.TryLaterTimes, run.NextWindow);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_entry_that_fails_at_every_start_still_has_a_try_left_for_the_next_opening(bool missingSlot)
    {
        var site = Rare with { Mask = 0x780 };
        var windows = new TimedNodeWindows();
        var worker = new GatheringWorker { InSections = true };
        var run = InSections(worker, new SaleVisit { Available = false }, Orange, Near);
        worker.Routes[Near.Id] = new(Blocked: "Quest needed");
        DateTimeOffset? lastFailed = null;
        for (var at = Seven; at < Seven.AddMinutes(69); at = at.AddSeconds(5))
        {
            var trip = GatheringRoute.Pick([site], at, windows: windows)!.Value;
            worker.Routes[Orange.Id] = new(5, trip.OpensAt, DepartsAt: trip.DepartsAt, ClosesAt: trip.ClosesAt);
            if (run.Current == Orange)
            {
                NoUseNow(worker);
                worker.RetryDelay = site.AfterFailure(true, missingSlot, lastFailed, windows, at).Delay;
                lastFailed = at;
            }
            Go(run, at);
        }
        Assert.Equal(2, worker.Starts.Count);
        Assert.False(run.Paused);
        Go(run, Seven + Day);
        Assert.Equal(Orange, run.Current);
    }

    [Theory]
    [InlineData(-60, 525)] // on the way to the opening
    [InlineData(0, 525)]
    [InlineData(300, 525)]
    [InlineData(525, 4725)]
    public void A_detour_is_remembered_until_the_opening_the_visit_was_for_closes(int now, int closes)
        => Assert.Equal(Seven.AddSeconds(closes), TimedNodeWindows.Closes(Rare.Mask, Seven.AddSeconds(now)));

    [Theory]
    [InlineData(60, 90, true)]
    [InlineData(510, 540, false)] // the rest outlasts the window
    [InlineData(60, 4200, false)] // used up
    [InlineData(-60, 0, false)]
    [InlineData(-60, 20, false)] // left early: still closed
    public void A_second_look_in_an_open_window_is_not_an_opening(int now, int opens, bool recheck)
        => Assert.Equal(recheck, TimedNodeWindows.IsRecheck(Rare.Mask, Seven.AddSeconds(opens), Seven.AddSeconds(now)));

    [Theory]
    [InlineData(true, false, "Couldn't get Blood Orange for now. Trying again at ")]
    [InlineData(false, false, "Waiting for Blood Orange. The next window opens at ")]
    [InlineData(true, true, "The next try for Blood Orange would come after your run time limit.")]
    [InlineData(false, true, "The next window for Blood Orange opens at ")]
    public void The_status_names_an_opening_only_while_the_window_is_closed(bool resting, bool limit, string status)
    {
        var worker = new GatheringWorker { InSections = true, Resting = resting };
        worker.Routes[Orange.Id] = new(1, Seven.AddSeconds(90), DepartsAt: Seven.AddSeconds(89));
        var run = InSections(worker, new SaleVisit { Available = false }, Orange);
        Go(run, Seven.AddSeconds(60), until: limit ? Seven.AddSeconds(80) : null);
        Assert.StartsWith(status, run.Status);
    }

    [Fact]
    public void A_run_through_one_jobs_entries_ends_with_that_jobs_text()
    {
        Assert.Null(LogJobs.DoneText(GatheringLogJobs.Both));
        Assert.Equal("All Miner entries in this log are complete.", LogJobs.DoneText(GatheringLogJobs.Miner));
        Assert.Equal("All Botanist entries in this log are complete.", LogJobs.DoneText(GatheringLogJobs.Botanist));

        var worker = new GatheringWorker { InSections = true, DoneText = LogJobs.DoneText(GatheringLogJobs.Botanist), Credit = { [Orange.Id] = true } };
        var run = InSections(worker, new SaleVisit { Available = false }, Orange);
        Go(run, Seven);
        Assert.False(run.Active);
        Assert.Equal("All Botanist entries in this log are complete.", run.Status);
    }

    /// <summary>Two rare groups of three spots, each in its own zone and open at the same hours, whose node never shows.</summary>
    private sealed class EmptyGroupsWorker(double leg) : Worker, IGatheringLogWorker
    {
        private const double SpotLeg = 12;
        private static readonly GatheringSpot[] Spots = [new(1, default), new(1, new Vector3(110, 0, 0)), new(1, new Vector3(220, 0, 0))];
        private static readonly GatherPoint[] Groups = [new(1, 232, 139, 17, 50, true, 0x380, 0, 50, false, true), new(1, 3, 134, 16, 50, true, 0x380, 0, 50, false, true)];
        private readonly TimedNodeWindows windows = new();
        private GatherPoint? zone, group;
        private GatheringSpot spot;
        private TimedLanding? landing;
        private DateTimeOffset arrives, opens;
        public DateTimeOffset Clock;

        private static GatherPoint Group(LogEntry entry) => Groups[entry == Orange ? 0 : 1];
        private GatheringWindow Window(LogEntry entry)
        {
            var at = Group(entry);
            return GatheringRoute.Pick([new(at.BaseId, at.TerritoryId, default, at == zone ? SpotLeg : leg, true, at.Mask)], Clock, windows: windows)!.Value;
        }
        LogOpportunity ILogWorker.Inspect(LogEntry entry, DateTimeOffset now) => Window(entry) is var w
            ? new(w.Site.TravelSeconds, w.OpensAt, DepartsAt: w.DepartsAt, ClosesAt: w.ClosesAt, Site: (w.Site.Territory, w.Site.BaseId)) : default;
        public void BeginVisit(LogEntry entry, int startingGil, uint preferredPoint) => ((ILogWorker)this).Begin(entry, startingGil);
        void ILogWorker.Begin(LogEntry entry, int startingGil)
        {
            base.Begin(entry, startingGil);
            WindowClosed = false;
            var window = Window(entry);
            opens = window.OpensAt ?? Clock;
            zone = group = Group(entry);
            GoTo(windows.Remaining(group, Spots, default(Vector3), Clock)[0], window.Site.TravelSeconds);
        }
        private void GoTo(GatheringSpot next, double seconds) => (spot, landing, arrives) = (next, null, Clock.AddSeconds(seconds));
        void ILogWorker.Tick()
        {
            if (Finished || Clock < arrives || Clock < opens) return;
            if (windows.Wait(group!.TerritoryId, group.BaseId, group.Mask, Clock) != TimeSpan.Zero) { WindowClosed = Finished = true; return; }
            landing ??= new(spot.At, Clock.UtcDateTime);
            if (landing.Observe(Clock.UtcDateTime, 1, spot.At, true, false, AirCheck.WindowAge(group.Mask, Clock)) != SpotArrival.Empty) return;
            windows.Arrival(group, spot, Clock, true, null, null);
            if (windows.Remaining(group, Spots, spot.At, Clock) is [var next, ..]) { GoTo(next, SpotLeg); return; }
            if (windows.FinishSweep(group, Clock).Closed) NoUseNow(this);
            else WindowClosed = Finished = true;
        }
        public TimeSpan? RetryDelay => null;
        public LogEntry? ContinueAtNode(IEnumerable<LogEntry> candidates) => null;
        public (uint Territory, uint Group)? WaitingAt => !Finished && Clock >= arrives
            && TimedLanding.MayLeave(AirCheck.WindowAge(group!.Mask, Clock), landing?.LandedFor(Clock.UtcDateTime),
                windows.Remaining(group, Spots, null, Clock).Any(s => s != spot), group.OncePerWindow) ? (group.TerritoryId, group.BaseId) : null;
        public bool Rechecking(LogEntry entry) => false;
        public TimeSpan OpeningLeft => TimedNodeWindows.Closes(group!.Mask, Clock) - Clock;
        public void DeferVisit()
        {
            windows.RetryUnconfirmed(group!.TerritoryId, group.BaseId, group.Mask, Clock);
            WindowClosed = Finished = true;
        }
    }

    [Theory]
    [InlineData(25)]
    [InlineData(45)]
    [InlineData(70)]
    public void Two_groups_that_never_show_a_node_leave_their_entries_out_after_three_openings(int leg)
    {
        var worker = new EmptyGroupsWorker(leg) { InSections = true };
        var run = InSections(worker, new SaleVisit { Available = false }, Orange, Timed);
        var end = Seven + Day * (LogSession.TryLaterTimes - 1) + TimeSpan.FromSeconds(525);
        for (worker.Clock = Seven.AddMinutes(-5); worker.Clock < end && !run.Paused; worker.Clock = worker.Clock.AddSeconds(0.5)) run.Tick(worker.Clock, 134);

        Assert.True(run.Paused);
        Assert.Contains(NoLanding, run.Status);
        // A look round and a second one to be sure, in each opening.
        Assert.All(new[] { Orange, Timed }, e => Assert.Equal(2 * LogSession.TryLaterTimes, worker.Starts.Count(s => s.Id == e.Id)));
    }
}
