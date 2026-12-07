using System;
using System.Collections.Generic;
using Provenance.Core.Logic.Run;

namespace Provenance.Core.Game;

/// <summary>
/// The automation plugins that get in a run's way. YesAlready and TextAdvance are asked to stand aside through the
/// stop list each of them shares with other plugins: while a list has a name in it, its plugin does nothing, and a
/// plugin puts its own name in and takes it out again. Provenance's is in both while a run works and the Security
/// tab's setting is on, and in YesAlready's while custom deliveries are handed in, setting or not. Questionable can't
/// be paused from outside without stopping its work, so it's only asked whether it runs: a run won't start then
/// (<see cref="StartBlocker"/>), and everything stops when it starts while a run works (<see cref="Workers.Guard"/>).
/// <para>
/// Then the plugins that act on their own. AutoHook hooks every bite and answers the collectable prompt by itself
/// (it declines one below the scrip appraiser's minimum, so a fish caught for aetherial reduction comes in as a normal
/// fish): it's switched off through its own call once a working run fishes, and back on afterwards; switched on again
/// meanwhile, the run stops. AutoRetainer's multi-mode logs characters in and out and walks to the bell by itself:
/// it's held back through its own call while a run works. GatherBuddy Reborn's auto-gather and Artisan's lists drive
/// the character like Questionable: a run won't start while they work, and stops when they start.
/// </para>
/// What follows from what is in <see cref="PluginConflicts"/>.
/// </summary>
/// <remarks>
/// Facts only, own code: the lists' names and how they're used (YesAlready's from xiv-mcp, MIT; TextAdvance has no
/// licence), and the two questions asked, TextAdvance.IsEnabled and Questionable.IsRunning (Questionable is AGPL).
/// The calls of AutoHook (Get/SetPluginState), AutoRetainer (Get/SetSuppressed), Artisan (IsListRunning,
/// IsListPaused, GetEnduranceStatus; all three BSD-3) and GatherBuddy Reborn (IsAutoGatherEnabled, Apache-2.0) are
/// their published IPC names, read from their sources. AutoHook's auto-gig (spearfishing) stops with its on/off
/// setting too (its gig module returns while the plugin is off), so its own SetAutoGigState isn't called: it has no
/// getter, and switching it back on blindly would switch it on for players who keep it off.
/// The plugins are looked at about once a second, and a plugin that isn't loaded is never asked (that throws); a
/// question or a list that fails isn't tried again for a few seconds.
/// </remarks>
internal static class OtherPlugins
{
    /// <summary>The name Provenance goes by in the stop lists.</summary>
    private const string Me = "Provenance";
    /// <summary>How often the plugins are looked at, and an entry a plugin cleared is put back.</summary>
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(1);
    /// <summary>A question or a list that failed isn't tried again for this long.</summary>
    private static readonly TimeSpan Unavailable = TimeSpan.FromSeconds(5);

    private static readonly StopList YesAlreadyList = new("YesAlready.StopRequests");
    private static readonly StopList TextAdvanceList = new("TextAdvance.StopRequests");
    private static readonly Question TextAdvanceIsEnabled = new("TextAdvance.IsEnabled");
    private static readonly Question QuestionableIsRunning = new("Questionable.IsRunning");
    private static readonly Question AutoHookIsOn = new("AutoHook.GetPluginState");
    private static readonly Question AutoGatherIsOn = new("GatherBuddyReborn.IsAutoGatherEnabled");
    private static readonly Question ArtisanListRuns = new("Artisan.IsListRunning");
    private static readonly Question ArtisanListPaused = new("Artisan.IsListPaused");
    private static readonly Question ArtisanEndurance = new("Artisan.GetEnduranceStatus");
    private static readonly Question AutoRetainerIsSuppressed = new("AutoRetainer.GetSuppressed");

    private static DateTime nextLook;
    /// <summary>The setting, whether a run works, and whether a working run fishes, as of the last frame.</summary>
    private static bool pauseOthers, runWorking, fishing;
    /// <summary>
    /// Provenance switched AutoHook off and hasn't switched it back on; <see cref="autoHookTried"/>: the pause has had
    /// its chance for the fishing going on now (done, tried, or AutoHook found off), so AutoHook on is a reason to stop.
    /// </summary>
    private static bool autoHookPaused, autoHookTried;
    /// <summary>Switching AutoHook off failed for the fishing going on now (the run stops), or switching it back on failed.</summary>
    private static bool autoHookPauseFailed, autoHookStuck;
    /// <summary>Provenance holds AutoRetainer back and hasn't let go.</summary>
    private static bool autoRetainerPaused;
    /// <summary>The settings (for the AutoHook pause kept in the file), from the first frame on.</summary>
    private static Configuration? config;
    /// <summary>
    /// Calls made again and again: AutoHook switched back on after a failure, AutoRetainer held back again after
    /// something lifted its hold (or a hold that failed). Logged once, then tried at most every 30 seconds.
    /// </summary>
    private static readonly RetryGate AutoHookRetry = new(TimeSpan.FromSeconds(30)), AutoRetainerRetry = new(TimeSpan.FromSeconds(30));
    /// <summary>Custom deliveries are being handed in (<see cref="HoldForHandIn"/>).</summary>
    private static bool handingIn;

    /// <summary>The three plugins as last looked at.</summary>
    public static OtherPluginState State { get; private set; }

    /// <summary>The stop lists "Provenance" is in right now.</summary>
    public static StopListHolds Held => new(YesAlreadyList.Held, TextAdvanceList.Held);

    /// <summary>The plugins Provenance has paused through their own call right now.</summary>
    public static PluginPauses Paused => new(autoHookPaused, autoRetainerPaused, autoHookStuck);

    /// <summary>
    /// Every frame, before the runs: "Provenance" goes into the stop lists, or out of them, the moment a run starts or
    /// stops working or the setting changes. About once a second the three plugins are looked at again, and an entry
    /// a plugin cleared meanwhile is put back (TextAdvance empties its list when it loads).
    /// </summary>
    public static void Tick(CoreContext core)
    {
        try
        {
            var now = DateTime.UtcNow;
            if (config == null)
            {
                config = core.Config;
                // A pause from before a crash or a reload: switched back on once AutoHook is there and no run fishes.
                autoHookPaused = config.Security.AutoHookSwitchedOff;
            }
            var setting = core.Config.Security.PauseOtherPlugins;
            var working = core.Activities.AnyWorking;
            // Provenance's own rod counts too: a stopped run still reels in.
            var fishes = (core.Activities.WorkingWork & RunWork.Fishing) != 0 || core.Angler.Active;
            var due = now >= nextLook;
            if (!due && setting == pauseOthers && working == runWorking && fishes == fishing) return;
            pauseOthers = setting;
            runWorking = working;
            if (fishes != fishing) autoHookTried = autoHookPauseFailed = false;
            fishing = fishes;
            if (due)
            {
                nextLook = now + Every;
                Look(now);
            }
            Sync(now);
            Pause(now);
        }
        catch (Exception e)
        {
            // Never into the frame: the runs tick right after this.
            Services.Log.Debug("Other plugins: {Message}", e.Message);
        }
    }

    /// <summary>
    /// Looks at the three plugins now instead of going by the last look: for the moment Start is pressed, never
    /// every frame.
    /// </summary>
    public static void Look() => Look(DateTime.UtcNow);

    /// <summary>Which of the three are loaded, whether TextAdvance is switched on, and whether Questionable runs.</summary>
    private static void Look(DateTime now)
    {
        try
        {
            var yesAlready = Ipc.IsLoaded(PluginConflicts.YesAlready);
            var textAdvance = Ipc.IsLoaded(PluginConflicts.TextAdvance);
            var questionable = Ipc.IsLoaded(PluginConflicts.Questionable);
            var autoHook = Ipc.IsLoaded(PluginConflicts.AutoHook);
            var gatherBuddy = Ipc.IsLoaded(PluginConflicts.GatherBuddy);
            var artisan = Ipc.IsLoaded(PluginConflicts.Artisan);
            var autoRetainer = Ipc.IsLoaded(PluginConflicts.AutoRetainer);
            State = new OtherPluginState(yesAlready, textAdvance, TextAdvanceIsEnabled.Ask(textAdvance, now),
                questionable, QuestionableIsRunning.Ask(questionable, now))
            {
                AutoHook = autoHook,
                AutoHookOn = AutoHookIsOn.Ask(autoHook, now),
                GatherBuddy = gatherBuddy,
                AutoGatherOn = AutoGatherIsOn.Ask(gatherBuddy, now),
                Artisan = artisan,
                ArtisanCrafting = ArtisanCrafts(artisan, now),
                AutoRetainer = autoRetainer,
                AutoRetainerSuppressed = AutoRetainerIsSuppressed.Ask(autoRetainer, now),
            };
        }
        catch (Exception e)
        {
            // What was known stays; the stop lists are kept up all the same.
            Services.Log.Debug("Other plugins: {Message}", e.Message);
        }
    }

    /// <summary>Artisan crafts on its own: its Endurance mode is on, or a list runs and isn't paused. Null when it didn't answer.</summary>
    private static bool? ArtisanCrafts(bool loaded, DateTime now)
    {
        var endurance = ArtisanEndurance.Ask(loaded, now);
        var list = ArtisanListRuns.Ask(loaded, now);
        if (endurance == true) return true;
        if (endurance == null || list == null) return null;
        if (list == false) return false;
        return ArtisanListPaused.Ask(loaded, now) is { } paused ? !paused : null;
    }

    /// <summary>
    /// AutoHook is switched off or back on, and AutoRetainer held back or let go, as the rules say for now
    /// (<see cref="PluginConflicts.AutoHookStep"/>, <see cref="PluginConflicts.AutoRetainerStep"/>). What a call
    /// changed is written into the known state at once, so the frame's later checks go by it.
    /// </summary>
    private static void Pause(DateTime now)
    {
        switch (PluginConflicts.AutoHookStep(fishing, State, autoHookPaused, autoHookTried))
        {
            case PauseStep.Pause:
                autoHookTried = true;
                var blind = State.AutoHookOn == null;
                if (Ipc.Action("AutoHook.SetPluginState", false))
                {
                    SetAutoHookPaused(true);
                    State = State with { AutoHookOn = false };
                    DebugLog.Write("plugins", blind ? "AutoHook switched off (it doesn't say whether it was on): a run fishes" : "AutoHook switched off: a run fishes");
                }
                else
                {
                    autoHookPauseFailed = true;
                    DebugLog.Write("plugins", "[!] AutoHook couldn't be paused: its call failed");
                }
                break;
            case PauseStep.Resume:
                if (!AutoHookRetry.Due(now)) break;
                if (Ipc.Action("AutoHook.SetPluginState", true))
                {
                    SetAutoHookPaused(false);
                    autoHookStuck = false;
                    AutoHookRetry.Reset();
                    State = State with { AutoHookOn = true };
                    DebugLog.Write("plugins", "AutoHook switched back on: no run fishes");
                }
                else
                {
                    autoHookStuck = true;
                    if (AutoHookRetry.Tried(now)) DebugLog.Write("plugins", "[!] AutoHook couldn't be switched back on; trying again every 30 s");
                }
                break;
            case PauseStep.LetGo:
                SetAutoHookPaused(false);
                autoHookStuck = false;
                AutoHookRetry.Reset();
                DebugLog.Write("plugins", "AutoHook let go: switched on again by the player (or another plugin)");
                break;
        }
        // Once AutoHook has had its pause for the fishing, it being on is the player's doing: the run stops (StopReason).
        if (fishing && (autoHookPaused || State.AutoHookOn != null)) autoHookTried = true;

        switch (PluginConflicts.AutoRetainerStep(runWorking, State, autoRetainerPaused))
        {
            case PauseStep.Pause:
                if (!AutoRetainerRetry.Due(now)) break;
                var again = autoRetainerPaused;
                // Lifted by something else while held: put back, but at most every 30 s and logged once.
                if (again && AutoRetainerRetry.Tried(now)) DebugLog.Write("plugins", "AutoRetainer's hold was lifted by something else; held back again (at most every 30 s)");
                if (Ipc.Action("AutoRetainer.SetSuppressed", true))
                {
                    autoRetainerPaused = true;
                    State = State with { AutoRetainerSuppressed = true };
                    if (!again) DebugLog.Write("plugins", "AutoRetainer held back: a run works");
                }
                else if (AutoRetainerRetry.Tried(now)) DebugLog.Write("plugins", "[!] AutoRetainer couldn't be held back; trying again every 30 s");
                break;
            case PauseStep.Resume:
                if (Ipc.Action("AutoRetainer.SetSuppressed", false))
                {
                    autoRetainerPaused = false;
                    AutoRetainerRetry.Reset();
                    State = State with { AutoRetainerSuppressed = false };
                    DebugLog.Write("plugins", "AutoRetainer let go: no run works");
                }
                break;
            case PauseStep.LetGo:
                autoRetainerPaused = false;
                AutoRetainerRetry.Reset();
                break;
        }
    }

    /// <summary>The AutoHook pause, also in the settings file, so it outlives a crash or AutoHook being unloaded first.</summary>
    private static void SetAutoHookPaused(bool paused)
    {
        autoHookPaused = paused;
        if (config == null || config.Security.AutoHookSwitchedOff == paused) return;
        config.Security.AutoHookSwitchedOff = paused;
        config.Save();
    }

    /// <summary>Each stop list gets the entry it should have now, or loses it; a change goes into the debug log.</summary>
    private static void Sync(DateTime now)
    {
        var want = PluginConflicts.Holds(pauseOthers, runWorking, handingIn);
        // Both, whatever the first one did.
        var changed = YesAlreadyList.Set(want.YesAlready, now) | TextAdvanceList.Set(want.TextAdvance, now);
        if (changed)
            DebugLog.Write("plugins", $"stop lists now: YesAlready {(want.YesAlready ? "held" : "not held")}, TextAdvance {(want.TextAdvance ? "held" : "not held")}"
                                      + $" (run working {runWorking}, handing in {handingIn}, setting {pauseOthers})");
    }

    /// <summary>
    /// Custom deliveries are being handed in, or no longer: YesAlready stands aside for that whatever the setting
    /// (its own turn-in races the run's). At once, not at the next look; the entry stays while a run's pause wants it.
    /// </summary>
    public static void HoldForHandIn(bool hold)
    {
        if (handingIn == hold) return;
        handingIn = hold;
        Sync(DateTime.UtcNow);
    }

    /// <summary>
    /// Why a run can't start because of another plugin (one drives the character on its own, or the run fishes and
    /// AutoHook can't be paused), or null.
    /// </summary>
    /// <param name="work">What the run is about to do, from its plan.</param>
    /// <param name="lookFirst">Ask now instead of going by the last look (see <see cref="Look()"/>).</param>
    public static string? StartBlocker(RunWork work = RunWork.None, bool lookFirst = false)
    {
        if (lookFirst) Look();
        return PluginConflicts.StartBlocker(State, work);
    }

    /// <summary>Why everything stops because of another plugin while a run works, or null.</summary>
    /// <param name="work">What the working runs do between them.</param>
    public static string? StopReason(bool working, RunWork work) => PluginConflicts.StopReason(State, working, work, autoHookTried, autoHookPauseFailed);

    /// <summary>The three plugins, the entries held and the setting in one line, for a bug report.</summary>
    public static string Describe(bool setting) => PluginConflicts.Describe(State, setting, Held);

    /// <summary>The plugins that act on their own and what Provenance paused, in one line, for a bug report.</summary>
    public static string DescribeMore() => PluginConflicts.DescribeMore(State, Paused);

    /// <summary>Unload: out of both stop lists, whatever was going on.</summary>
    public static void Dispose()
    {
        runWorking = handingIn = fishing = false;
        var now = DateTime.UtcNow;
        YesAlreadyList.Set(false, now);
        TextAdvanceList.Set(false, now);
        // What Provenance paused goes back as it was, unless it was switched on again meanwhile. AutoHook already gone
        // (Dalamud unloads plugins in its own order) keeps the pause in the settings file: switched on at the next load.
        try
        {
            if (autoHookPaused && Ipc.IsLoaded(PluginConflicts.AutoHook))
            {
                var answered = Ipc.TryFunc<bool>("AutoHook.GetPluginState", out var on);
                if ((answered && on) || Ipc.Action("AutoHook.SetPluginState", true)) SetAutoHookPaused(false);
            }
            if (autoRetainerPaused && Ipc.IsLoaded(PluginConflicts.AutoRetainer))
                Ipc.Action("AutoRetainer.SetSuppressed", false);
        }
        catch (Exception e)
        {
            Services.Log.Debug("Other plugins: {Message}", e.Message);
        }
        autoHookPaused = autoHookTried = autoHookPauseFailed = autoHookStuck = autoRetainerPaused = false;
        config = null;
    }

    /// <summary>A yes-or-no question to another plugin over IPC.</summary>
    private sealed class Question(string name)
    {
        private DateTime retryAt;

        /// <summary>The answer; null when the plugin isn't loaded, or didn't answer (then or a moment ago).</summary>
        public bool? Ask(bool loaded, DateTime now)
        {
            if (!loaded)
            {
                retryAt = default;
                return null;
            }
            if (now < retryAt) return null;
            if (Ipc.TryFunc<bool>(name, out var answer)) return answer;
            retryAt = now + Unavailable;
            return null;
        }
    }

    /// <summary>
    /// One plugin's stop list in Dalamud's data share. It's fetched when the entry goes in and let go of when the
    /// entry comes out, as the data share counts who uses it.
    /// </summary>
    private sealed class StopList(string tag)
    {
        private HashSet<string>? list;
        private DateTime retryAt;

        /// <summary>"Provenance" is in the list right now.</summary>
        public bool Held
        {
            get
            {
                if (list is not { } names) return false;
                lock (names) return names.Contains(Me);
            }
        }

        /// <summary>
        /// Puts the entry in (again, when the plugin cleared its list meanwhile), or takes it out and lets go of the
        /// list. True when that changed the list.
        /// </summary>
        public bool Set(bool hold, DateTime now)
        {
            try
            {
                if (hold)
                {
                    if (list == null)
                    {
                        if (now < retryAt) return false;
                        list = Services.PluginInterface.GetOrCreateData(tag, () => new HashSet<string>());
                    }
                    lock (list) return list.Add(Me);
                }
                if (list is not { } names) return false;
                list = null;
                bool removed;
                lock (names) removed = names.Remove(Me);
                Services.PluginInterface.RelinquishData(tag);
                return removed;
            }
            catch (Exception e)
            {
                retryAt = now + Unavailable;
                Services.Log.Debug("{List}: {Message}", tag, e.Message);
                return false;
            }
        }
    }
}
