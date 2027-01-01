using System;
using System.Linq;
using Provenance.Core.Logic.Gathering;
using Provenance.Core.Logic.Timing;
using Provenance.Modules.Logbook.Logic;
using Xunit;

namespace Provenance.Tests;

public partial class LogbookSessionTests
{
    private sealed class GatheringWorker : Worker, IGatheringLogWorker
    {
        public bool SiteDeferred { get; set; }
    }

    // GatheringPoint 31026 in territory 139, 07:00 to 10:00 ET.
    private static readonly LogEntry Orange = new(275, 7595, 17, 50, "Blood Orange");
    private static readonly DateTimeOffset Seven = DateTimeOffset.UnixEpoch.AddSeconds(7 * Eorzea.RealSecondsPerHour);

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
    public void An_unavailable_timed_site_yields_to_available_work_then_retries_on_its_own_clock()
    {
        var worker = new GatheringWorker { InSections = true, SiteDeferred = true };
        worker.Routes[Orange.Id] = new(8, ClosesAt: Seven.AddMinutes(6));
        worker.Routes[Near.Id] = new(5);
        var run = InSections(worker, new SaleVisit { Available = false }, Orange, Near);
        Go(run, Seven);
        NoUseNow(worker);
        worker.Routes[Orange.Id] = new(8, Seven.AddSeconds(35), DepartsAt: Seven.AddSeconds(27));
        Go(run, Seven.AddSeconds(5));
        Assert.Equal(Near.Id, worker.Starts[^1].Id);
        Complete(worker);
        Go(run, Seven.AddSeconds(15));
        Assert.Equal(Seven.AddSeconds(35), run.NextWindow);
        Go(run, Seven.AddSeconds(27));
        Assert.Equal([Orange.Id, Near.Id, Orange.Id], worker.Starts.Select(s => s.Id));

        for (var attempt = 2; attempt <= LogSession.TryLaterTimes; ++attempt)
        {
            NoUseNow(worker);
            worker.Routes[Orange.Id] = new(8, Seven.AddSeconds(35 * attempt), DepartsAt: Seven.AddSeconds(35 * attempt - 8));
            Go(run, Seven.AddSeconds(35 * (attempt - 1)));
            Go(run, Seven.AddSeconds(35 * attempt - 8));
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
    public void A_reachable_node_that_closes_first_beats_a_closer_trip_to_a_longer_window()
    {
        var worker = new GatheringWorker { InSections = true };
        worker.Routes[Orange.Id] = new(45, ClosesAt: Seven.AddSeconds(75));
        worker.Routes[Timed.Id] = new(10, ClosesAt: Seven.AddMinutes(6));
        Go(InSections(worker, new SaleVisit(), Timed, Orange), Seven);
        Assert.Equal(Orange.Id, Assert.Single(worker.Starts).Id);
    }
}
