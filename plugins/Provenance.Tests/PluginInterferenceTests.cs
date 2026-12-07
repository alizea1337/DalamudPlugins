using System.Linq;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// The plugins that act on their own and would get in the way of what a run does: AutoHook while a run fishes (paused
/// for it), GatherBuddy Reborn's auto-gather and Artisan's lists (a run doesn't start while they work, and stops when
/// they start), AutoRetainer (held back while a run works).
/// </summary>
public class PluginInterferenceTests
{
    private static readonly OtherPluginState Nothing = default;

    private static OtherPluginState AutoHook(bool? on) => Nothing with { AutoHook = true, AutoHookOn = on };
    private static OtherPluginState AutoGather(bool? on) => Nothing with { GatherBuddy = true, AutoGatherOn = on };
    private static OtherPluginState Artisan(bool? crafting) => Nothing with { Artisan = true, ArtisanCrafting = crafting };
    private static OtherPluginState AutoRetainer(bool? suppressed) => Nothing with { AutoRetainer = true, AutoRetainerSuppressed = suppressed };

    // ------------------------------------------------------------------ starting

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    // Not answering: it's paused blindly, and a pause that fails stops the run instead.
    [InlineData(null)]
    public void AutoHookNeverBlocksAStart(bool? on)
        => Assert.Null(PluginConflicts.StartBlocker(AutoHook(on), RunWork.Fishing));

    [Fact]
    public void ARunThatDoesNotFishIsLeftAloneByAutoHook()
    {
        Assert.Null(PluginConflicts.StartBlocker(AutoHook(null), RunWork.None));
        Assert.Null(PluginConflicts.StartBlocker(AutoHook(null)));
    }

    [Fact]
    public void AnAnswerFromBeforeAutoHookWasUnloadedDoesNotCount()
        => Assert.Null(PluginConflicts.StartBlocker(Nothing with { AutoHookOn = null }, RunWork.Fishing));

    [Theory]
    [InlineData(RunWork.None)]
    [InlineData(RunWork.Fishing)]
    public void NoRunStartsWhileGatherBuddyAutoGathers(RunWork work)
        => Assert.Equal("GatherBuddy Reborn's auto-gather is switched on and moves the character by itself; switch it off first.",
            PluginConflicts.StartBlocker(AutoGather(true), work));

    [Theory]
    [InlineData(RunWork.None)]
    [InlineData(RunWork.Fishing)]
    public void NoRunStartsWhileArtisanCrafts(RunWork work)
        => Assert.Equal("Artisan is crafting a list or in Endurance mode; stop it first.", PluginConflicts.StartBlocker(Artisan(true), work));

    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    public void IdleOrSilentGatherBuddyAndArtisanDoNotBlock(bool? state)
    {
        Assert.Null(PluginConflicts.StartBlocker(AutoGather(state), RunWork.Fishing));
        Assert.Null(PluginConflicts.StartBlocker(Artisan(state), RunWork.Fishing));
    }

    [Fact]
    public void AutoRetainerNeverBlocksAStart()
    {
        Assert.Null(PluginConflicts.StartBlocker(AutoRetainer(null), RunWork.Fishing));
        Assert.Null(PluginConflicts.StartBlocker(AutoRetainer(false), RunWork.None));
    }

    [Fact]
    public void QuestionableIsNamedFirst()
        => Assert.Equal(PluginConflicts.QuestionableBlocksStart,
            PluginConflicts.StartBlocker(new OtherPluginState(false, false, null, true, true) with { GatherBuddy = true, AutoGatherOn = true }, RunWork.None));

    // ------------------------------------------------------------------ stopping

    [Fact]
    public void AutoHookSwitchedBackOnStopsAFishingRun()
        => Assert.Equal("AutoHook was switched on while the run fishes; it would hook the fish and keep or throw back the catches itself. "
                        + "Switch it off before starting again.",
            PluginConflicts.StopReason(AutoHook(true), runWorking: true, RunWork.Fishing, autoHookPaused: true));

    [Fact]
    public void AutoHookThatCouldNotBePausedStopsAFishingRun()
    {
        Assert.Equal("AutoHook couldn't be paused while the run fishes; it would hook the fish and keep or throw back the catches itself. "
                     + "Switch it off yourself before starting again.",
            PluginConflicts.StopReason(AutoHook(true), runWorking: true, RunWork.Fishing, autoHookPaused: true, autoHookPauseFailed: true));
        Assert.NotNull(PluginConflicts.StopReason(AutoHook(null), runWorking: true, RunWork.Fishing, true, autoHookPauseFailed: true));
        // Off after all (the player switched it off meanwhile): nothing in the way.
        Assert.Null(PluginConflicts.StopReason(AutoHook(false), runWorking: true, RunWork.Fishing, true, autoHookPauseFailed: true));
    }

    [Fact]
    public void AutoHookOnBeforeItsPauseWasTriedIsNoReasonToStop()
        => Assert.Null(PluginConflicts.StopReason(AutoHook(true), runWorking: true, RunWork.Fishing, autoHookPaused: false));

    [Theory]
    [InlineData(false, RunWork.Fishing)]
    [InlineData(true, RunWork.None)]
    public void AutoHookLeavesRunsThatDoNotFishOrDoNotWorkAlone(bool working, RunWork work)
        => Assert.Null(PluginConflicts.StopReason(AutoHook(true), working, work, autoHookPaused: true));

    [Fact]
    public void GatherBuddyAutoGatherStartingStopsAWorkingRun()
    {
        Assert.Equal("GatherBuddy Reborn's auto-gather was switched on; two plugins can't drive the character at once.",
            PluginConflicts.StopReason(AutoGather(true), runWorking: true, RunWork.None));
        Assert.Null(PluginConflicts.StopReason(AutoGather(true), runWorking: false, RunWork.None));
    }

    [Fact]
    public void ArtisanStartingToCraftStopsAWorkingRun()
    {
        Assert.Equal("Artisan started crafting on its own; two plugins can't work the character at once.",
            PluginConflicts.StopReason(Artisan(true), runWorking: true, RunWork.None));
        Assert.Null(PluginConflicts.StopReason(Artisan(false), runWorking: true, RunWork.Fishing));
    }

    // ------------------------------------------------------------------ AutoHook's pause

    [Fact]
    public void AutoHookIsPausedOnceARunFishes()
        => Assert.Equal(PauseStep.Pause, PluginConflicts.AutoHookStep(fishing: true, AutoHook(true), paused: false));

    [Fact]
    public void AutoHookOffIsNotTouched()
        => Assert.Equal(PauseStep.Keep, PluginConflicts.AutoHookStep(fishing: true, AutoHook(false), paused: false));

    [Fact]
    public void AutoHookThatDoesNotSayIsPausedBlindly()
        => Assert.Equal(PauseStep.Pause, PluginConflicts.AutoHookStep(fishing: true, AutoHook(null), paused: false));

    [Fact]
    public void AutoHookSwitchedBackOnDuringTheRunIsTheirsAgain()
        // The player took over: not switched off again (the run stops instead), nor switched on for them later.
        => Assert.Equal(PauseStep.LetGo, PluginConflicts.AutoHookStep(fishing: true, AutoHook(true), paused: true));

    [Fact]
    public void AutoHookStillOffDuringTheRunStaysPaused()
        => Assert.Equal(PauseStep.Keep, PluginConflicts.AutoHookStep(fishing: true, AutoHook(false), paused: true));

    [Fact]
    public void AutoHookSwitchedOnAfterItWasFoundOffIsNotPausedLate()
        // Found off when the fishing began, then switched on: the player's choice, so the run stops instead.
        => Assert.Equal(PauseStep.Keep, PluginConflicts.AutoHookStep(fishing: true, AutoHook(true), paused: false, tried: true));

    [Fact]
    public void AutoHookIsSwitchedBackOnWhenTheFishingEnds()
        => Assert.Equal(PauseStep.Resume, PluginConflicts.AutoHookStep(fishing: false, AutoHook(false), paused: true));

    [Fact]
    public void AutoHookAlreadyBackOnIsOnlyLetGo()
        => Assert.Equal(PauseStep.LetGo, PluginConflicts.AutoHookStep(fishing: false, AutoHook(true), paused: true));

    [Fact]
    public void AutoHookThatDoesNotSayIsSwitchedBackOnBlindly()
        => Assert.Equal(PauseStep.Resume, PluginConflicts.AutoHookStep(fishing: false, AutoHook(null), paused: true));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void APauseIsKeptWhileAutoHookIsNotLoaded(bool fishing)
        // Unloaded before Provenance, or not loaded yet after a restart: it's switched back on once it's there.
        => Assert.Equal(PauseStep.Keep, PluginConflicts.AutoHookStep(fishing, Nothing with { AutoHookOn = false }, paused: true));

    [Fact]
    public void AutoHookIsLeftAloneWithoutFishing()
        => Assert.Equal(PauseStep.Keep, PluginConflicts.AutoHookStep(fishing: false, AutoHook(true), paused: false));

    // ------------------------------------------------------------------ AutoRetainer's hold

    [Fact]
    public void AutoRetainerIsHeldBackWhileARunWorks()
        => Assert.Equal(PauseStep.Pause, PluginConflicts.AutoRetainerStep(runWorking: true, AutoRetainer(false), paused: false));

    [Fact]
    public void AutoRetainerReleasedByAnotherDuringTheRunIsHeldAgain()
        => Assert.Equal(PauseStep.Pause, PluginConflicts.AutoRetainerStep(runWorking: true, AutoRetainer(false), paused: true));

    [Fact]
    public void AutoRetainerHeldByAnotherPluginIsNotTakenOver()
    {
        Assert.Equal(PauseStep.Keep, PluginConflicts.AutoRetainerStep(runWorking: true, AutoRetainer(true), paused: false));
        // ...nor released when the run ends.
        Assert.Equal(PauseStep.Keep, PluginConflicts.AutoRetainerStep(runWorking: false, AutoRetainer(true), paused: false));
    }

    [Fact]
    public void AutoRetainerIsReleasedWhenNoRunWorks()
    {
        Assert.Equal(PauseStep.Resume, PluginConflicts.AutoRetainerStep(runWorking: false, AutoRetainer(true), paused: true));
        Assert.Equal(PauseStep.LetGo, PluginConflicts.AutoRetainerStep(runWorking: false, AutoRetainer(false), paused: true));
        Assert.Equal(PauseStep.LetGo, PluginConflicts.AutoRetainerStep(runWorking: false, Nothing, paused: true));
    }

    // ------------------------------------------------------------------ the pages

    [Fact]
    public void GatherBuddyAndArtisanAtWorkWarnOnTheRunPages()
    {
        var notices = PluginConflicts.Notices(Nothing with { GatherBuddy = true, AutoGatherOn = true, Artisan = true, ArtisanCrafting = true }, pauseOthers: true);
        Assert.Equal(new[] { "GatherBuddy Reborn's auto-gather is on", "Artisan is crafting" }, notices.Select(n => n.Title));
        Assert.All(notices, n => Assert.True(n.BlocksStart));
    }

    [Fact]
    public void AutoHookAndAutoRetainerAtRestGiveNoWarning()
        => Assert.Empty(PluginConflicts.Notices(AutoHook(true) with { AutoRetainer = true, AutoRetainerSuppressed = false }, pauseOthers: true));

    [Fact]
    public void TheSecurityTabSaysWhatHappensToEach()
    {
        var all = Nothing with
        {
            AutoHook = true, AutoHookOn = true, GatherBuddy = true, AutoGatherOn = false,
            Artisan = true, ArtisanCrafting = false, AutoRetainer = true, AutoRetainerSuppressed = false,
        };
        var lines = PluginConflicts.Statuses(all, pauseOthers: true, default);
        Assert.Equal(new[] { "AutoHook", "GatherBuddy Reborn", "Artisan", "AutoRetainer" }, lines.Select(l => l.Plugin));
        Assert.Equal(new PluginStatus("AutoHook", "paused while a run fishes", StatusTone.Fine), lines[0]);
        Assert.Equal(StatusTone.Plain, lines[1].Tone);
        Assert.Equal(StatusTone.Plain, lines[2].Tone);
        Assert.Equal(new PluginStatus("AutoRetainer", "paused while a run is going", StatusTone.Fine), lines[3]);
    }

    [Fact]
    public void TheSecurityTabSaysWhatIsPausedNow()
    {
        var lines = PluginConflicts.Statuses(AutoHook(false) with { AutoRetainer = true, AutoRetainerSuppressed = true }, pauseOthers: false, default,
            new PluginPauses(AutoHook: true, AutoRetainer: true));
        Assert.Equal(new PluginStatus("AutoHook", "paused now", StatusTone.Fine, "Switched back on once the run stops fishing."), lines[0]);
        Assert.Equal(new PluginStatus("AutoRetainer", "paused now", StatusTone.Fine, "Until the run pauses, finishes or stops."), lines[1]);
    }

    [Fact]
    public void TheSecurityTabSaysWhenAutoHookDoesNotAnswer()
    {
        var line = Assert.Single(PluginConflicts.Statuses(AutoHook(null), pauseOthers: true, default));
        Assert.Equal(new PluginStatus("AutoHook", "not answering", StatusTone.Plain,
            "Provenance can't tell whether it's on. It's switched off while a run fishes all the same, and back on afterwards."), line);
    }

    [Fact]
    public void TheSecurityTabWarnsWhenAutoHookCouldNotBeSwitchedBackOn()
    {
        var line = Assert.Single(PluginConflicts.Statuses(AutoHook(false), pauseOthers: true, default, new PluginPauses(true, false, AutoHookStuck: true)));
        Assert.Equal(new PluginStatus("AutoHook", "still switched off", StatusTone.Warning,
            "Provenance switched it off for a run and couldn't switch it back on. Switch it on yourself if you use it."), line);
    }

    [Fact]
    public void TheBugReportNamesTheNewPlugins()
    {
        var line = PluginConflicts.DescribeMore(AutoHook(false) with { AutoRetainer = true, AutoRetainerSuppressed = true },
            new PluginPauses(AutoHook: true, AutoRetainer: false));
        Assert.Contains("AutoHook loaded, off, paused by Provenance", line);
        Assert.Contains("AutoRetainer loaded, suppressed, not paused by Provenance", line);
        Assert.Contains("GatherBuddyReborn not loaded", line);
        Assert.Contains("Artisan not loaded", line);
    }

    // ------------------------------------------------------------------ the activities

    private sealed class Fake(RunWork work, bool working) : IActivity
    {
        public string Name => "fake";
        public string BusyMessage => "";
        public bool Active => working;
        public bool Working => working;
        public bool Paused => false;
        public RunWork Work => work;
        public void Tick() { }
        public void Stop(string? reason = null, bool problem = false, bool now = false) { }
        public void Unload() { }
        public void Note(string text) { }
    }

    [Fact]
    public void TheHostSaysWhatTheWorkingRunsDo()
    {
        var host = new ActivityHost();
        host.Add(new Fake(RunWork.Fishing, working: false));
        host.Add(new Fake(RunWork.None, working: true));
        Assert.Equal(RunWork.None, host.WorkingWork);
        host.Add(new Fake(RunWork.Fishing, working: true));
        Assert.Equal(RunWork.Fishing, host.WorkingWork);
    }

    [Fact]
    public void AnActivityDoesNoSpecialWorkUnlessItSays()
    {
        IActivity plain = new Plain();
        Assert.Equal(RunWork.None, plain.Work);
    }

    private sealed class Plain : IActivity
    {
        public string Name => "plain";
        public string BusyMessage => "";
        public bool Active => true;
        public bool Working => true;
        public bool Paused => false;
        public void Tick() { }
        public void Stop(string? reason = null, bool problem = false, bool now = false) { }
        public void Unload() { }
        public void Note(string text) { }
    }
}
