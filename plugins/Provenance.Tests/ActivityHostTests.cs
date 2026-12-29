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
        public bool ReelingIn { get; set; }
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

        public void Stop(string? reason = null, bool problem = false, bool now = false)
        {
            Stopped = (reason ?? "Stopped.", problem, now);
            Active = false;
        }

        public void Unload()
        {
            UnloadOrder?.Add(name);
            if (ThrowsOnUnload) throw new InvalidOperationException(name);
            Unloaded = true;
        }

        public void Note(string text) => Notes.Add(text);

        public bool CanPause { get; set; }
        public bool Pausing { get; set; }
        public bool AsksWhenSteered { get; set; }
        public string? PausedFor { get; private set; }
        public int Pauses { get; private set; }

        public bool PauseFor(string reason)
        {
            if (!CanPause) return false;
            PausedFor = reason;
            Pauses++;
            Paused = true;
            return true;
        }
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
    public void A_pending_action_blocks_shopping_runs_before_departure_and_clears_after_review()
    {
        var (host, ocean, logbook, tribes) = Three();
        var journal = new ActionJournal { Enabled = true };
        var receipt = new PendingAction(ActionKind.Purchase, 1, 2, 0, 18, 123);
        Assert.True(journal.TryRecord(21, receipt));
        host.PendingReview = () => journal.For(21) == null ? null : "Check the purchase.";
        Assert.Equal("Check the purchase.", host.Blocker(ocean, usesJournal: true));
        Assert.Equal("Check the purchase.", host.Blocker(logbook, usesJournal: true));
        Assert.Null(host.Blocker(tribes));
        Assert.True(journal.Resolve(21, receipt));
        Assert.Null(host.Blocker(ocean, usesJournal: true));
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
    public void Reeling_in_holds_the_character_until_the_rod_is_put_away()
    {
        var (host, run, cosmic, _) = Three();
        run.ReelingIn = true;
        Assert.NotNull(host.Blocker(cosmic));
        run.ReelingIn = false;
        Assert.Null(host.Blocker(cosmic));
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
        host.Tick((_, _) => { }, Start, default);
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
    public void PauseWorkingPausesWhatCanPauseAndStopsOnlyWhatCant()
    {
        var (host, run, cosmic, tribes) = Three();
        run.Active = true;
        run.CanPause = true;
        cosmic.Active = true;
        tribes.Active = tribes.Paused = true;
        host.PauseWorking("Stand up, then resume.", "Stand up, then start again.");
        // The run keeps its progress, paused; one that can't pause (a voyage under way can't) is stopped as a problem.
        Assert.Equal("Stand up, then resume.", run.PausedFor);
        Assert.Null(run.Stopped);
        Assert.True(run.Active);
        Assert.Equal(("Stand up, then start again.", true, true), cosmic.Stopped);
        Assert.Null(tribes.Stopped);
        Assert.Null(tribes.PausedFor);
    }

    [Fact]
    public void WhatAnotherPluginSteeredAwayPausesAndIsStoppedOnlyWhereItCantPause()
    {
        var (host, run, cosmic, tribes) = Three();
        run.Active = run.CanPause = true;
        cosmic.Active = true;
        tribes.Active = tribes.Paused = true;
        host.SteeredByOther();
        Assert.Equal(ActivityHost.SteeredPause, run.PausedFor);
        Assert.Null(run.Stopped);
        Assert.Equal((ActivityHost.SteeredStop, true, true), cosmic.Stopped);
        Assert.Null(tribes.Stopped);
        Assert.Null(tribes.PausedFor);
        // Another end by the same steering finds nothing at work: said once.
        host.SteeredByOther();
        Assert.Equal(1, run.Pauses);
    }

    [Fact]
    public void AnotherPluginsSteeringAddsNothingToAPauseOnItsWay()
    {
        var (host, run, _, _) = Three();
        run.Active = run.CanPause = run.Pausing = true;
        host.SteeredByOther();
        Assert.Equal(0, run.Pauses);
        Assert.Null(run.Stopped);
    }

    [Fact]
    public void AnActivityThatAsksThePlayerItselfWhenSteeredIsLeftToAsk()
    {
        var (host, run, _, _) = Three();
        run.Active = run.AsksWhenSteered = true;
        host.SteeredByOther();
        Assert.Null(run.Stopped);
        Assert.Null(run.PausedFor);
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

    private static readonly DateTime Start = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan Frame = TimeSpan.FromMilliseconds(16);

    /// <summary>A fake that throws on the ticks its rule says.</summary>
    private sealed class Flaky : IActivity
    {
        public Func<int, bool> ThrowsOn { get; set; } = _ => false;
        public int Ticks { get; private set; }
        public string Name => "run";
        public string BusyMessage => "";
        public bool Active { get; set; } = true;
        public bool Paused => false;
        public bool Working => Active;
        public (string Reason, bool Problem, bool Now)? Stopped { get; private set; }
        public void Tick()
        {
            var n = Ticks++;
            if (ThrowsOn(n)) throw new InvalidOperationException("broke");
        }
        public void Stop(string? reason = null, bool problem = false, bool now = false)
        {
            Stopped = (reason ?? "Stopped.", problem, now);
            Active = false;
        }
        public void Unload() { }
        public void Note(string text) { }
    }

    /// <summary>
    /// Ticks every 16 ms for the given number of frames; the frames for which <paramref name="loading"/> says so are a
    /// loading screen (or whatever <paramref name="pause"/> makes of them). The activity's first tick is its start.
    /// </summary>
    private static int Run(ActivityHost host, Flaky a, int frames, Func<int, bool>? loading = null, Func<bool, TickPause>? pause = null)
    {
        pause ??= on => new TickPause(Loading: on);
        var failures = 0;
        for (var i = 0; i < frames && a.Stopped == null; i++) host.Tick((_, _) => failures++, Start + i * Frame, pause(loading?.Invoke(i) ?? false));
        return failures;
    }

    /// <summary>Frames in the grace after a start or a pause (2 s at 16 ms).</summary>
    private static readonly int GraceFrames = (int)(ActivityHost.Grace / Frame) + 1;

    private static (ActivityHost, Flaky) One(Func<int, bool> throwsOn)
    {
        var host = new ActivityHost();
        var a = new Flaky { ThrowsOn = throwsOn };
        host.Add(a);
        return (host, a);
    }

    [Fact]
    public void AnActivityThatThrowsOnceKeepsGoingAndTheOthersStillTick()
    {
        var order = new List<string>();
        var (host, run, _, _) = Three(order);
        run.Active = true;
        run.Throws = 1;
        var failures = new List<string>();
        host.Tick((a, e) => failures.Add($"{a.Name}: {e.Message}"), Start, default);
        Assert.Equal(new[] { "run", "cosmic", "tribes" }, order);
        Assert.Equal(new[] { "run: run broke" }, failures);
        Assert.Null(run.Stopped);
    }

    [Fact]
    public void AnActivityThatThrowsOnEveryFrameIsStoppedAsAProblemWithAPlainReasonOnceItsGraceIsOver()
    {
        var (host, a) = One(_ => true);
        var failures = Run(host, a, 600);
        Assert.NotNull(a.Stopped);
        Assert.True(a.Stopped!.Value.Problem);
        Assert.True(a.Stopped.Value.Now);
        Assert.Contains("ran into an error", a.Stopped.Value.Reason);
        Assert.Equal(GraceFrames + ActivityHost.FailuresBeforeStop - 1, failures);
    }

    [Fact]
    public void ErrorsJustAfterAStartDontStopIt()
    {
        // Inactive for a second, then started, then failing for most of the grace, then fine.
        var (host, a) = One(n => n is >= 60 and < 60 + 100);
        a.Active = false;
        var failures = 0;
        for (var i = 0; i < 600 && a.Stopped == null; i++)
        {
            if (i == 60) a.Active = true;
            host.Tick((_, _) => failures++, Start + i * Frame, default);
        }
        Assert.Equal(100, failures);
        Assert.Null(a.Stopped);
    }

    [Fact]
    public void ErrorsJustAfterALoadingScreenDontStopARun()
    {
        // A healthy run, a loading screen, then errors for most of the grace (the zone is still settling), then fine.
        var (host, a) = One(n => n is >= 300 and < 300 + 100);
        Run(host, a, 900, loading: n => n is >= 200 and < 300);
        Assert.Null(a.Stopped);
    }

    [Fact]
    public void ErrorsThatGoOnPastTheGraceAfterALoadingScreenStillStopIt()
    {
        var (host, a) = One(n => n >= 300);
        Run(host, a, 900, loading: n => n is >= 200 and < 300);
        Assert.NotNull(a.Stopped);
    }

    [Theory]
    [InlineData("cutscene")]
    [InlineData("logged out")]
    public void CutscenesAndLoggingOutArePausesLikeALoadingScreen(string what)
    {
        TickPause Pause(bool on) => what == "cutscene" ? new TickPause(Cutscene: on) : new TickPause(LoggedOut: on);
        var (host, a) = One(n => n < 400);
        Run(host, a, 900, loading: n => n < 300, pause: Pause);
        Assert.Null(a.Stopped);
    }

    [Fact]
    public void AnActivityThatThrowsOnEveryOtherFrameIsStoppedToo()
    {
        var (host, a) = One(n => n % 2 == 0);
        Run(host, a, 600);
        Assert.NotNull(a.Stopped);
    }

    [Fact]
    public void AShortBurstOfErrorsPasses()
    {
        var (host, a) = One(n => n is >= 100 and < 105);
        Run(host, a, 600);
        Assert.Null(a.Stopped);
    }

    [Fact]
    public void AnErrorNowAndThenPasses()
    {
        var (host, a) = One(n => n % 3 == 0);
        Run(host, a, 600);
        Assert.Null(a.Stopped);
    }

    [Fact]
    public void ErrorsDuringALoadingScreenDontCount()
    {
        var (host, a) = One(n => n < 300);
        Run(host, a, 600, loading: n => n < 300);
        Assert.Null(a.Stopped);
    }

    [Fact]
    public void ErrorsBeforeALoadingScreenArentAddedToThoseAfterIt()
    {
        // Nine failures, a zone change, then nine more: never ten within the window of one zone.
        var (host, a) = One(n => n is < 9 or (>= 20 and < 29));
        Run(host, a, 60, loading: n => n is >= 9 and < 20);
        Assert.Null(a.Stopped);
    }
}
