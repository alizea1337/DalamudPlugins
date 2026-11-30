using System;
using System.Collections.Generic;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

public class ActivityHostTests
{
    private sealed class Fake(string name, List<string>? order = null) : IActivity
    {
        public string Name => name;
        public string BusyMessage => $"{name} is going; stop it first.";
        public bool Active { get; set; }
        public bool Paused { get; set; }
        public bool Working => Active && !Paused;
        public bool Skips { get; set; }
        public bool SkipCutscenesNow => Skips;
        public string? Line { get; set; }
        public string? StatusLine => Line;
        public bool ThrowsOnUnload { get; set; }
        public bool Unloaded { get; private set; }
        public List<string>? UnloadOrder { get; set; }
        public (string Reason, bool Problem, bool Now)? Stopped { get; private set; }
        public List<string> Notes { get; } = new();

        public int Throws { get; set; }

        public void Tick()
        {
            order?.Add(name);
            if (Throws > 0)
            {
                Throws--;
                throw new InvalidOperationException(name + " broke");
            }
        }

        public void Stop(string reason = "Stopped.", bool problem = false, bool now = false)
        {
            Stopped = (reason, problem, now);
            Active = false;
        }

        public void Unload()
        {
            UnloadOrder?.Add(name);
            if (ThrowsOnUnload) throw new InvalidOperationException(name);
            Unloaded = true;
        }

        public void Note(string text) => Notes.Add(text);
    }

    private static (ActivityHost Host, Fake Run, Fake Cosmic, Fake Tribes) Three(List<string>? order = null)
    {
        var host = new ActivityHost();
        var run = new Fake("run", order);
        var cosmic = new Fake("cosmic", order);
        var tribes = new Fake("tribes", order);
        host.Add(run);
        host.Add(cosmic);
        host.Add(tribes);
        return (host, run, cosmic, tribes);
    }

    [Fact]
    public void NothingIsInTheWayWhileNothingIsUnderWay()
    {
        var (host, run, _, _) = Three();
        Assert.Null(host.Blocker(run));
        Assert.False(host.AnyActive);
        Assert.Null(host.Current);
    }

    [Fact]
    public void AnotherActivityUnderWayIsInTheWayWithItsOwnMessage()
    {
        var (host, run, cosmic, _) = Three();
        cosmic.Active = true;
        Assert.Equal("cosmic is going; stop it first.", host.Blocker(run));
        Assert.Same(cosmic, host.Current);
    }

    [Fact]
    public void AnActivityIsNeverInItsOwnWay()
    {
        var (host, _, cosmic, _) = Three();
        cosmic.Active = true;
        Assert.Null(host.Blocker(cosmic));
    }

    [Fact]
    public void APausedActivityStillBlocksButDoesNotWork()
    {
        var (host, run, _, tribes) = Three();
        tribes.Active = tribes.Paused = true;
        Assert.NotNull(host.Blocker(run));
        Assert.True(host.AnyActive);
        Assert.False(host.AnyWorking);
    }

    [Fact]
    public void TicksInTheOrderAdded()
    {
        var order = new List<string>();
        var (host, _, _, _) = Three(order);
        host.Tick((_, _) => { });
        Assert.Equal(new[] { "run", "cosmic", "tribes" }, order);
    }

    [Fact]
    public void StopCurrentStopsTheOneUnderWayLikeItsOwnButton()
    {
        var (host, run, cosmic, _) = Three();
        cosmic.Active = true;
        Assert.True(host.StopCurrent());
        Assert.Equal(("Stopped.", false, false), cosmic.Stopped);
        Assert.Null(run.Stopped);
    }

    [Fact]
    public void StopCurrentSaysWhenNothingWasUnderWay()
    {
        var (host, _, _, _) = Three();
        Assert.False(host.StopCurrent());
    }

    [Fact]
    public void StopWorkingStopsAtOnceAsAProblemAndLeavesPausedOnesAlone()
    {
        var (host, run, cosmic, tribes) = Three();
        run.Active = true;
        tribes.Active = tribes.Paused = true;
        host.StopWorking("Someone moved you.");
        Assert.Equal(("Someone moved you.", true, true), run.Stopped);
        Assert.Null(cosmic.Stopped);
        Assert.Null(tribes.Stopped);
    }

    [Fact]
    public void CutscenesAreSkippedWhenAnyActivitySaysSo()
    {
        var (host, _, _, tribes) = Three();
        Assert.False(host.SkipCutscenesNow);
        tribes.Skips = true;
        Assert.True(host.SkipCutscenesNow);
    }

    [Fact]
    public void DescribesWhoWorksForTheLog()
    {
        var (host, _, cosmic, _) = Three();
        cosmic.Active = true;
        Assert.Equal("run working False, cosmic working True, tribes working False", host.DescribeWorking());
    }

    [Fact]
    public void ANoteGoesToTheActivityUnderWayOnly()
    {
        var (host, run, cosmic, tribes) = Three();
        host.NotesWhenIdle = run;
        cosmic.Active = cosmic.Paused = true;
        host.Note("Declined a trade request.");
        Assert.Equal(new[] { "Declined a trade request." }, cosmic.Notes);
        Assert.Empty(run.Notes);
        Assert.Empty(tribes.Notes);
    }

    [Fact]
    public void WithNothingUnderWayANoteGoesToTheOneNamedForIt()
    {
        var (host, run, cosmic, tribes) = Three();
        host.Note("Nobody keeps this.");
        Assert.Empty(run.Notes);
        host.NotesWhenIdle = run;
        host.Note("Declined a trade request.");
        Assert.Equal(new[] { "Declined a trade request." }, run.Notes);
        Assert.Empty(cosmic.Notes);
        Assert.Empty(tribes.Notes);
    }

    [Fact]
    public void TheServerBarSaysNothingWhileNothingIsUnderWay()
    {
        var (host, run, cosmic, _) = Three();
        // A status line or a pause left over from an earlier run doesn't count.
        run.Paused = true;
        cosmic.Line = "Crafting";
        Assert.Equal((null, null), host.Status);
    }

    [Fact]
    public void TheServerBarSaysRunningOrPausedWithTheStatusLineOfTheOneUnderWay()
    {
        var (host, _, cosmic, tribes) = Three();
        cosmic.Line = "On the way to the mission board";
        tribes.Line = "left over from the last run";
        cosmic.Active = true;
        Assert.Equal(("running", "On the way to the mission board"), host.Status);
        cosmic.Paused = true;
        Assert.Equal(("paused", "On the way to the mission board"), host.Status);
    }

    [Fact]
    public void AnActivityWithoutAStatusLineOnlySaysRunningOrPaused()
    {
        var (host, run, _, _) = Three();
        run.Active = true;
        Assert.Equal(("running", null), host.Status);
        run.Paused = true;
        Assert.Equal(("paused", null), host.Status);
    }

    [Fact]
    public void OneFailingUnloadDoesNotKeepTheOthersFromUnloading()
    {
        var (host, run, cosmic, tribes) = Three();
        run.ThrowsOnUnload = true;
        var failed = new List<string>();
        host.Unload((a, _) => failed.Add(a.Name));
        Assert.Equal(new[] { "run" }, failed);
        Assert.True(cosmic.Unloaded);
        Assert.True(tribes.Unloaded);
    }

    [Fact]
    public void UnloadsTheLastAddedFirstSoTheFirstGoesLast()
    {
        var (host, run, cosmic, tribes) = Three();
        var order = new List<string>();
        run.UnloadOrder = cosmic.UnloadOrder = tribes.UnloadOrder = order;
        host.Unload((_, _) => { });
        Assert.Equal(new[] { "tribes", "cosmic", "run" }, order);
    }

    [Fact]
    public void AnActivityThatThrowsOnceKeepsGoingAndTheOthersStillTick()
    {
        var order = new List<string>();
        var (host, run, _, _) = Three(order);
        run.Active = true;
        run.Throws = 1;
        var failures = new List<string>();
        host.Tick((a, e) => failures.Add($"{a.Name}: {e.Message}"));
        Assert.Equal(new[] { "run", "cosmic", "tribes" }, order);
        Assert.Equal(new[] { "run: run broke" }, failures);
        Assert.Null(run.Stopped);
        host.Tick((a, e) => failures.Add(a.Name));
        Assert.Single(failures);
        Assert.True(run.Active);
    }

    [Fact]
    public void AnActivityThatKeepsThrowingIsStoppedAtOnceAsAProblemWithAPlainReason()
    {
        var (host, run, _, _) = Three();
        run.Active = true;
        run.Throws = 100;
        var failures = 0;
        for (var i = 0; i < ActivityHost.FailuresBeforeStop; i++) host.Tick((_, _) => failures++);
        Assert.NotNull(run.Stopped);
        Assert.True(run.Stopped!.Value.Problem);
        Assert.True(run.Stopped.Value.Now);
        Assert.Contains("ran into an error", run.Stopped.Value.Reason);
        Assert.Equal(ActivityHost.FailuresBeforeStop, failures);
    }

    [Fact]
    public void ATickWithoutAnErrorStartsTheCountAgain()
    {
        var (host, run, _, _) = Three();
        run.Active = true;
        for (var i = 0; i < 3; i++)
        {
            run.Throws = ActivityHost.FailuresBeforeStop - 1;
            for (var j = 0; j < ActivityHost.FailuresBeforeStop - 1; j++) host.Tick((_, _) => { });
            host.Tick((_, _) => { });
        }
        Assert.Null(run.Stopped);
    }
}
