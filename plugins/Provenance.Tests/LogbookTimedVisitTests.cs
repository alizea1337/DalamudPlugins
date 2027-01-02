using System;
using Provenance.Core.Logic.Gathering;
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
}
