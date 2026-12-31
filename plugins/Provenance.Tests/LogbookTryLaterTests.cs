using System;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Gathering;
using Provenance.Core.Logic.Timing;
using Provenance.Modules.Logbook.Logic;
using Xunit;

namespace Provenance.Tests;

/// <summary>A node that couldn't be opened or a fishing spot that has to rest kept the Gathering Log and the Fish Guide waiting ten minutes for it.</summary>
public partial class LogbookSessionTests
{
    private const string NoLanding = "Couldn't land next to the Copper Ore node.";

    private static void NoUseNow(Worker worker)
    {
        worker.Failure = NoLanding;
        worker.TryLater = worker.Finished = true;
    }

    [Fact]
    public void An_entry_whose_place_is_no_use_right_now_lets_the_others_go_first()
    {
        var worker = new Worker();
        var run = Make(worker, Near, Far);
        Frames(run, Now);
        NoUseNow(worker);
        Frames(run, Now.AddMinutes(1));

        Assert.Equal([Near.Id, Far.Id], worker.Starts.Select(s => s.Id));

        worker.Credit[Far.Id] = true;
        worker.Finished = true;
        Frames(run, Now.AddMinutes(3));
        Assert.Equal(2, worker.Starts.Count);
        Assert.False(run.Paused);
        Assert.StartsWith("Couldn't get Copper Ore for now. Trying again at ", run.Status);

        Frames(run, Now.AddMinutes(1) + LogSession.TryLaterAfter);
        Assert.Equal([Near.Id, Far.Id, Near.Id], worker.Starts.Select(s => s.Id));
        Assert.Contains(run.Describe(), l => l.StartsWith("tried "));

        worker.TryLater = false;
        worker.Credit[Near.Id] = worker.Finished = true;
        Frames(run, Now.AddMinutes(2) + LogSession.TryLaterAfter);
        Assert.DoesNotContain(run.Describe(), l => l.StartsWith("tried "));
    }

    [Fact]
    public void An_entry_whose_only_place_has_to_rest_is_tried_again_without_a_resume()
    {
        var worker = new Worker();
        worker.Routes[Near.Id] = new(RetryAt: Now.AddMinutes(6));
        var run = Make(worker, Near, Far);
        Frames(run, Now);
        Assert.Equal([Far.Id], worker.Starts.Select(s => s.Id));

        worker.Credit[Far.Id] = worker.Finished = true;
        Frames(run, Now.AddMinutes(2));
        Assert.False(run.Paused);
        Assert.StartsWith("Couldn't get Copper Ore for now. Trying again at ", run.Status);

        Frames(run, Now.AddMinutes(6));
        Assert.Equal([Far.Id, Near.Id], worker.Starts.Select(s => s.Id));
    }

    [Fact]
    public void An_entry_recorded_while_others_were_worked_on_is_not_waited_for()
    {
        var worker = new Worker();
        var run = Make(worker, Near, Far);
        Frames(run, Now);
        NoUseNow(worker);
        Frames(run, Now.AddMinutes(1));
        worker.Credit[Near.Id] = worker.Credit[Far.Id] = true;
        worker.TryLater = false;
        worker.Finished = true;
        Frames(run, Now.AddMinutes(3));

        Assert.False(run.Active);
        Assert.DoesNotContain(run.Describe(), l => l.StartsWith("tried "));
    }

    [Theory]
    [InlineData(300, true)]
    [InlineData(50, false)]
    public void A_departure_that_comes_up_during_the_survey_goes_before_ordinary_work(int chosenAfter, bool timedFirst)
    {
        var worker = new Worker();
        worker.Routes[Timed.Id] = new(5, Now.AddMinutes(1), DepartsAt: Now.AddMilliseconds(100));
        var run = Make(worker, Near, Timed);
        run.Tick(Now, 134);
        Frames(run, Now.AddMilliseconds(chosenAfter));

        Assert.Equal(timedFirst ? Timed.Id : Near.Id, worker.Starts[0].Id);
    }

    [Fact]
    public void Deferring_a_failed_timed_sweep_preserves_the_reason_and_the_session_limit()
    {
        var windows = new TimedNodeWindows();
        var site = new GatherPoint(1, 10, 2, 16, 1, true, Eorzea.Window(0, 400), 0, 0, false, true);
        var worker = new Worker();
        var run = Make(worker, Near);
        var time = DateTimeOffset.UnixEpoch;
        Frames(run, time);
        for (var attempt = 1; attempt <= LogSession.TryLaterTimes; ++attempt)
        {
            Assert.Equal(attempt, worker.Starts.Count);
            windows.FailedApproach(site, new(1, Vector3.Zero), time, NoLanding);
            var sweep = windows.FinishSweep(site, time);
            Assert.True(sweep.Closed);
            Assert.Equal(NoLanding, sweep.Failure);
            Assert.True(windows.Wait(2, 10, site.Mask, time) > TimeSpan.Zero);
            worker.Failure = sweep.Failure;
            worker.TryLater = worker.Finished = true;
            Frames(run, time.AddSeconds(1));
            Frames(run, time = time.AddMinutes(70));
        }
        Assert.Equal(LogSession.TryLaterTimes, worker.Starts.Count);
        Assert.True(run.Paused);
        Assert.Equal($"Copper Ore — {NoLanding}", run.Status);
    }

    [Fact]
    public void The_first_empty_sweep_and_a_natural_closing_do_not_count_as_failed_visits()
    {
        var windows = new TimedNodeWindows();
        var site = new GatherPoint(1, 10, 2, 16, 1, true, Eorzea.Window(0, 400), 0, 0, false, true);
        var time = DateTimeOffset.UnixEpoch;
        Assert.Equal((false, (string?)null), windows.FinishSweep(site, time));
        Assert.Equal((true, (string?)null), windows.FinishSweep(site, time.AddSeconds(30)));
        Assert.Equal((false, (string?)null), windows.FinishSweep(site, time.AddMinutes(13)));
    }

    [Fact]
    public void It_is_left_out_after_three_tries()
    {
        var worker = new Worker();
        var run = Make(worker, Near);
        var time = Now;
        Frames(run, time);
        for (var tries = 1; tries <= LogSession.TryLaterTimes; tries++)
        {
            Assert.Equal(tries, worker.Starts.Count);
            NoUseNow(worker);
            Frames(run, time = time.AddMinutes(1));
            Frames(run, time += LogSession.TryLaterAfter);
        }

        Assert.Equal(LogSession.TryLaterTimes, worker.Starts.Count);
        Assert.True(run.Paused);
        Assert.Equal($"Copper Ore — {NoLanding}", run.Status);
        Assert.DoesNotContain(run.Describe(), l => l.StartsWith("tried "));
    }

    [Fact]
    public void A_next_try_beyond_the_run_time_limit_pauses_and_says_so()
    {
        var worker = new Worker();
        var run = Make(worker, Near);
        Frames(run, Now, Now.AddMinutes(8));
        NoUseNow(worker);
        Frames(run, Now.AddMinutes(1), Now.AddMinutes(8));

        Assert.True(run.Paused);
        Assert.Equal("The next try for Copper Ore would come after your run time limit.", run.Status);
    }
}
