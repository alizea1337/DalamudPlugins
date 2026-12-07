using System;
using System.Collections.Generic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Run;

/// <summary>
/// What's known about the three automation plugins that get in a run's way, as last looked at (about once a second).
/// </summary>
/// <param name="YesAlready">YesAlready is loaded.</param>
/// <param name="TextAdvance">TextAdvance is loaded.</param>
/// <param name="TextAdvanceEnabled">TextAdvance says it's switched on; null when it couldn't be asked.</param>
/// <param name="Questionable">Questionable is loaded.</param>
/// <param name="QuestionableRunning">Questionable says it's running its quests; null when it couldn't be asked.</param>
public readonly record struct OtherPluginState(bool YesAlready, bool TextAdvance, bool? TextAdvanceEnabled, bool Questionable, bool? QuestionableRunning)
{
    /// <summary>AutoHook is loaded.</summary>
    public bool AutoHook { get; init; }
    /// <summary>AutoHook says it's switched on (it then hooks every bite and answers the collectable prompt); null when it couldn't be asked.</summary>
    public bool? AutoHookOn { get; init; }
    /// <summary>GatherBuddy Reborn is loaded.</summary>
    public bool GatherBuddy { get; init; }
    /// <summary>GatherBuddy Reborn says its auto-gather is switched on; null when it couldn't be asked.</summary>
    public bool? AutoGatherOn { get; init; }
    /// <summary>Artisan is loaded.</summary>
    public bool Artisan { get; init; }
    /// <summary>Artisan says it crafts a list (not paused) or in Endurance mode; null when it couldn't be asked.</summary>
    public bool? ArtisanCrafting { get; init; }
    /// <summary>AutoRetainer is loaded.</summary>
    public bool AutoRetainer { get; init; }
    /// <summary>AutoRetainer says it's held back by some plugin (Provenance or another); null when it couldn't be asked.</summary>
    public bool? AutoRetainerSuppressed { get; init; }

    /// <summary>Questionable drives the character right now.</summary>
    public bool QuestionableDrives => Questionable && QuestionableRunning == true;

    /// <summary>AutoHook acts on bites right now.</summary>
    public bool AutoHookActs => AutoHook && AutoHookOn == true;

    /// <summary>GatherBuddy Reborn's auto-gather drives the character right now.</summary>
    public bool AutoGatherDrives => GatherBuddy && AutoGatherOn == true;

    /// <summary>Artisan crafts on its own right now.</summary>
    public bool ArtisanCrafts => Artisan && ArtisanCrafting == true;

    /// <summary>TextAdvance acts on what the game shows, as far as can be told: loaded, and not known to be switched off.</summary>
    public bool TextAdvanceActs => TextAdvance && TextAdvanceEnabled != false;
}

/// <summary>The stop lists "Provenance" is in (or belongs in): YesAlready's and TextAdvance's.</summary>
public readonly record struct StopListHolds(bool YesAlready, bool TextAdvance);

/// <summary>
/// What a run does that a plugin acting on its own can get in the way of, beyond what every run does (moving the
/// character, answering windows). A run says it from its plan at the start, before it knows every step.
/// </summary>
[Flags]
public enum RunWork
{
    None = 0,
    /// <summary>The run may fish (rod or spear): AutoHook would hook the bites and answer the collectable prompt itself.</summary>
    Fishing = 1,
}

/// <summary>The plugins Provenance has paused itself right now (and so switches back on afterwards).</summary>
/// <param name="AutoHookStuck">AutoHook is still off from Provenance's pause and switching it back on failed.</param>
public readonly record struct PluginPauses(bool AutoHook, bool AutoRetainer, bool AutoHookStuck = false);

/// <summary>What to do about a plugin Provenance pauses through its own call (AutoHook, AutoRetainer).</summary>
public enum PauseStep
{
    /// <summary>Leave it as it is.</summary>
    Keep,
    /// <summary>Pause it now, and remember that Provenance did.</summary>
    Pause,
    /// <summary>Switch it back on, and forget the pause.</summary>
    Resume,
    /// <summary>Forget the pause without touching it (it's on again already, or gone).</summary>
    LetGo,
}

/// <summary>A warning for the top of the run pages while a plugin is in a run's way.</summary>
/// <param name="BlocksStart">A run won't start while it lasts (a page that says why a run can't start says it already).</param>
/// <param name="InSettings">Turning the Security tab's setting on settles it.</param>
public sealed record PluginNotice(string Title, string Text, bool BlocksStart, bool InSettings);

/// <summary>How a plugin's line on the Security tab reads: all is taken care of, a plain fact, or something in a run's way.</summary>
public enum StatusTone { Fine, Plain, Warning }

/// <summary>One plugin's line on the Security tab: its state in a few words, and a sentence more where that helps.</summary>
public sealed record PluginStatus(string Plugin, string State, StatusTone Tone, string? Note = null);

/// <summary>
/// The rules for the automation plugins that get in a run's way. YesAlready and TextAdvance can be asked to stand
/// aside (each has a stop list other plugins put their name in): they are while a run works and the setting is on, and
/// YesAlready also while custom deliveries are handed in, setting or not. Questionable can't be paused from outside:
/// a run doesn't start while it runs its quests, and stops when it starts.
/// </summary>
public static class PluginConflicts
{
    public const string YesAlready = "YesAlready";
    public const string TextAdvance = "TextAdvance";
    public const string Questionable = "Questionable";
    public const string AutoHook = "AutoHook";
    /// <summary>GatherBuddy Reborn's internal name (what Dalamud and its calls go by).</summary>
    public const string GatherBuddy = "GatherBuddyReborn";
    public const string Artisan = "Artisan";
    public const string AutoRetainer = "AutoRetainer";

    /// <summary>The setting's name, the same wherever it's shown.</summary>
    public static string PauseSetting => L("Pause YesAlready and TextAdvance while a run is going");

    /// <summary>Why a run doesn't start while Questionable runs.</summary>
    public static string QuestionableBlocksStart => L("Questionable is running its own quests; stop it first.");

    /// <summary>Why a run that works stops once Questionable runs.</summary>
    public static string QuestionableStarted => L("Questionable started running; two plugins can't drive the character at once.");

    /// <summary>
    /// Whose stop list "Provenance" belongs in. Either reason keeps the entry in YesAlready's: the hand-in's goes
    /// when the hand-in is over, the run's when no run works any more, and the entry only when neither is left.
    /// </summary>
    /// <param name="pauseOthers">The setting.</param>
    /// <param name="runWorking">A run acts on its own right now (not paused, finished or stopped).</param>
    /// <param name="handingIn">Custom deliveries are being handed in.</param>
    public static StopListHolds Holds(bool pauseOthers, bool runWorking, bool handingIn)
    {
        var forRun = pauseOthers && runWorking;
        return new StopListHolds(forRun || handingIn, forRun);
    }

    /// <summary>
    /// Why a run can't start because of another plugin, or null: one drives or works the character on its own
    /// (Questionable, GatherBuddy Reborn's auto-gather, Artisan's list or Endurance). AutoHook is paused while a run
    /// fishes (blindly when it doesn't say whether it's on), and AutoRetainer is held back while any run works, so
    /// neither blocks; a pause that fails stops the run instead (<see cref="StopReason"/>).
    /// </summary>
    /// <param name="work">What the run is about to do, from its plan.</param>
    public static string? StartBlocker(OtherPluginState s, RunWork work = RunWork.None)
    {
        if (s.QuestionableDrives) return QuestionableBlocksStart;
        if (s.AutoGatherDrives) return L("GatherBuddy Reborn's auto-gather is switched on and moves the character by itself; switch it off first.");
        if (s.ArtisanCrafts) return L("Artisan is crafting a list or in Endurance mode; stop it first.");
        return null;
    }

    /// <summary>
    /// Why everything stops because of another plugin, or null: while a run works, Questionable, GatherBuddy Reborn's
    /// auto-gather or Artisan starts, or while the run fishes AutoHook couldn't be paused, or is on again though its
    /// pause had its chance.
    /// </summary>
    /// <param name="working">What the working runs do (<see cref="ActivityHost.WorkingWork"/>).</param>
    /// <param name="autoHookPaused">
    /// Provenance has paused AutoHook for this fishing, or tried to: before that, AutoHook still being on is no reason
    /// (the pause comes the next frame).
    /// </param>
    /// <param name="autoHookPauseFailed">Switching AutoHook off for this fishing failed.</param>
    public static string? StopReason(OtherPluginState s, bool runWorking, RunWork working = RunWork.None, bool autoHookPaused = false,
        bool autoHookPauseFailed = false)
    {
        if (!runWorking) return null;
        if (s.QuestionableDrives) return QuestionableStarted;
        if (s.AutoGatherDrives) return L("GatherBuddy Reborn's auto-gather was switched on; two plugins can't drive the character at once.");
        if (s.ArtisanCrafts) return L("Artisan started crafting on its own; two plugins can't work the character at once.");
        if ((working & RunWork.Fishing) != 0 && autoHookPauseFailed && s.AutoHook && s.AutoHookOn != false)
            return L("AutoHook couldn't be paused while the run fishes; it would hook the fish and keep or throw back the catches itself. Switch it off yourself before starting again.");
        if ((working & RunWork.Fishing) != 0 && autoHookPaused && s.AutoHookActs)
            return L("AutoHook was switched on while the run fishes; it would hook the fish and keep or throw back the catches itself. Switch it off before starting again.");
        return null;
    }

    /// <summary>
    /// AutoHook's pause: switched off (its own on/off setting) once a run fishes, back on when no working run fishes
    /// any more. Only what Provenance switched off is switched back on. One that doesn't say whether it's on is switched
    /// off (and back on) blindly. Switched on during the fishing (after it was paused, or found off), the player has taken
    /// over: the pause is let go, so it isn't switched on for them later, and the run stops (<see cref="StopReason"/>).
    /// While AutoHook isn't loaded, a pause is kept (Dalamud may unload it first, or load it later): it's switched back on
    /// once it's there again.
    /// </summary>
    /// <param name="fishing">A working run fishes (or Provenance's rod is out).</param>
    /// <param name="paused">Provenance switched it off and hasn't switched it back on.</param>
    /// <param name="tried">The pause has had its chance for this fishing: AutoHook was paused, or tried, or found off.</param>
    public static PauseStep AutoHookStep(bool fishing, OtherPluginState s, bool paused, bool tried = false)
    {
        if (!s.AutoHook) return PauseStep.Keep;
        if (fishing)
        {
            if (paused) return s.AutoHookOn == true ? PauseStep.LetGo : PauseStep.Keep;
            return !tried && s.AutoHookOn != false ? PauseStep.Pause : PauseStep.Keep;
        }
        if (!paused) return PauseStep.Keep;
        return s.AutoHookOn == true ? PauseStep.LetGo : PauseStep.Resume;
    }

    /// <summary>
    /// AutoRetainer's hold: held back while a run works (its multi-mode logs characters in and out and walks to the
    /// bell by itself), let go when none does. A hold another plugin lifted is put back, as with the stop lists; one
    /// another plugin made is left to it.
    /// </summary>
    /// <param name="paused">Provenance holds it back and hasn't let go.</param>
    public static PauseStep AutoRetainerStep(bool runWorking, OtherPluginState s, bool paused)
    {
        if (!s.AutoRetainer) return paused ? PauseStep.LetGo : PauseStep.Keep;
        if (runWorking) return s.AutoRetainerSuppressed == false ? PauseStep.Pause : PauseStep.Keep;
        if (!paused) return PauseStep.Keep;
        return s.AutoRetainerSuppressed switch { true => PauseStep.Resume, false => PauseStep.LetGo, null => PauseStep.Keep };
    }

    /// <summary>
    /// The warnings for the run pages, only for what's in the way right now: Questionable running, and YesAlready or
    /// TextAdvance (when it's switched on) loaded while the setting is off. None otherwise.
    /// </summary>
    public static IReadOnlyList<PluginNotice> Notices(OtherPluginState s, bool pauseOthers)
    {
        var notPaused = pauseOthers ? null : NotPaused(s.YesAlready, s.TextAdvanceActs);
        if (!s.QuestionableDrives && !s.AutoGatherDrives && !s.ArtisanCrafts && notPaused == null) return Array.Empty<PluginNotice>();
        var list = new List<PluginNotice>(4);
        if (s.QuestionableDrives) list.Add(QuestionableRuns);
        if (s.AutoGatherDrives) list.Add(new PluginNotice(L("GatherBuddy Reborn's auto-gather is on"),
            L("It moves the character and gathers by itself, so a run won't start until its auto-gather is switched off."), BlocksStart: true, InSettings: false));
        if (s.ArtisanCrafts) list.Add(new PluginNotice(L("Artisan is crafting"),
            L("It crafts its list or in Endurance mode by itself, so a run won't start until it's stopped."), BlocksStart: true, InSettings: false));
        if (notPaused != null) list.Add(notPaused);
        return list;
    }

    private static PluginNotice QuestionableRuns => new(L("Questionable is running"),
        L("Two plugins can't drive the character at once, so a run won't start until Questionable is stopped."), BlocksStart: true, InSettings: false);

    private static PluginNotice BothNotPaused => new(L("YesAlready and TextAdvance aren't paused"),
        L($"While a run is going they still answer the game's windows and click through its dialogue by themselves, including the ones the run is working with. Turn on \"{PauseSetting}\" on the Security page, or switch them off yourself for the run."),
        BlocksStart: false, InSettings: true);

    private static PluginNotice YesAlreadyNotPaused => new(L("YesAlready isn't paused"),
        L($"While a run is going it still answers the game's windows by itself, including the ones the run is working with. Turn on \"{PauseSetting}\" on the Security page, or switch it off yourself for the run."),
        BlocksStart: false, InSettings: true);

    private static PluginNotice TextAdvanceNotPaused => new(L("TextAdvance isn't paused"),
        L($"While a run is going it still clicks through dialogue and quest windows by itself, including the ones the run is working with. Turn on \"{PauseSetting}\" on the Security page, or switch it off yourself for the run."),
        BlocksStart: false, InSettings: true);

    private static PluginNotice? NotPaused(bool yesAlready, bool textAdvance)
        => yesAlready && textAdvance ? BothNotPaused : yesAlready ? YesAlreadyNotPaused : textAdvance ? TextAdvanceNotPaused : null;

    /// <summary>
    /// The Security tab's lines, one for each of the three that's loaded (none for the others): what Provenance does
    /// about it, and what it's doing right now.
    /// </summary>
    /// <param name="held">The stop lists "Provenance" is in right now.</param>
    /// <param name="paused">The plugins Provenance has paused through their own call right now.</param>
    public static IReadOnlyList<PluginStatus> Statuses(OtherPluginState s, bool pauseOthers, StopListHolds held, PluginPauses paused = default)
    {
        var list = new List<PluginStatus>(7);
        if (s.YesAlready)
            list.Add(held.YesAlready ? new PluginStatus(YesAlready, L("paused now"), StatusTone.Fine,
                    pauseOthers ? UntilTheRunRests : L("While custom deliveries are handed in."))
                : pauseOthers ? new PluginStatus(YesAlready, PausedForRuns, StatusTone.Fine)
                : new PluginStatus(YesAlready, L("not paused"), StatusTone.Warning,
                    L("It stays active while a run is going, except while custom deliveries are handed in.")));
        if (s.TextAdvance)
            list.Add(held.TextAdvance ? new PluginStatus(TextAdvance, L("paused now"), StatusTone.Fine, UntilTheRunRests)
                : pauseOthers ? new PluginStatus(TextAdvance, PausedForRuns, StatusTone.Fine)
                : s.TextAdvanceActs ? new PluginStatus(TextAdvance, L("not paused"), StatusTone.Warning, L("It stays active while a run is going."))
                : new PluginStatus(TextAdvance, L("not paused"), StatusTone.Plain, L("It's switched off right now, so it isn't in a run's way.")));
        if (s.Questionable)
            list.Add(s.QuestionableRunning switch
            {
                true => new PluginStatus(Questionable, L("running now"), StatusTone.Warning, L("A run won't start until it's stopped.")),
                false => new PluginStatus(Questionable, L("can't be paused"), StatusTone.Plain,
                    L("A run won't start while it's running. If it starts during a run, the run stops.")),
                // Loaded, but it doesn't say (an older version, or still starting up): nothing is promised then.
                null => new PluginStatus(Questionable, L("not answering"), StatusTone.Plain,
                    L("Provenance can't tell whether it's running, so stop it yourself before a run.")),
            });
        if (s.AutoHook)
            list.Add(paused.AutoHookStuck ? new PluginStatus(AutoHook, L("still switched off"), StatusTone.Warning,
                    L("Provenance switched it off for a run and couldn't switch it back on. Switch it on yourself if you use it."))
                : paused.AutoHook ? new PluginStatus(AutoHook, L("paused now"), StatusTone.Fine, L("Switched back on once the run stops fishing."))
                : s.AutoHookOn switch
                {
                    true => new PluginStatus(AutoHook, L("paused while a run fishes"), StatusTone.Fine),
                    false => new PluginStatus(AutoHook, L("switched off"), StatusTone.Plain, L("It isn't in a run's way.")),
                    null => new PluginStatus(AutoHook, L("not answering"), StatusTone.Plain,
                        L("Provenance can't tell whether it's on. It's switched off while a run fishes all the same, and back on afterwards.")),
                });
        if (s.GatherBuddy)
            list.Add(s.AutoGatherOn switch
            {
                true => new PluginStatus(GatherBuddyName, L("auto-gather on"), StatusTone.Warning, L("A run won't start until it's switched off.")),
                false => new PluginStatus(GatherBuddyName, L("can't be paused"), StatusTone.Plain,
                    L("A run won't start while its auto-gather is on. If it's switched on during a run, the run stops.")),
                null => new PluginStatus(GatherBuddyName, L("not answering"), StatusTone.Plain,
                    L("Provenance can't tell whether its auto-gather is on, so switch it off yourself before a run.")),
            });
        if (s.Artisan)
            list.Add(s.ArtisanCrafting switch
            {
                true => new PluginStatus(Artisan, L("crafting now"), StatusTone.Warning, L("A run won't start until it's stopped.")),
                false => new PluginStatus(Artisan, L("can't be paused"), StatusTone.Plain,
                    L("A run won't start while it crafts a list or in Endurance mode. If it starts during a run, the run stops.")),
                null => new PluginStatus(Artisan, L("not answering"), StatusTone.Plain,
                    L("Provenance can't tell whether it's crafting, so stop its list or Endurance yourself before a run.")),
            });
        if (s.AutoRetainer)
            list.Add(paused.AutoRetainer ? new PluginStatus(AutoRetainer, L("paused now"), StatusTone.Fine, UntilTheRunRests)
                : s.AutoRetainerSuppressed == null ? new PluginStatus(AutoRetainer, L("not answering"), StatusTone.Plain,
                    L("Provenance can't pause it, so switch off its multi-mode yourself before a run."))
                : new PluginStatus(AutoRetainer, PausedForRuns, StatusTone.Fine));
        return list;
    }

    /// <summary>GatherBuddy Reborn as the player knows it (its internal name has no space).</summary>
    private const string GatherBuddyName = "GatherBuddy Reborn";

    private static string PausedForRuns => L("paused while a run is going");
    private static string UntilTheRunRests => L("Until the run pauses, finishes or stops.");

    /// <summary>The three plugins and the setting in one line, for a bug report.</summary>
    public static string Describe(OtherPluginState s, bool pauseOthers, StopListHolds held)
    {
        static string Held(bool inList) => inList ? "held by Provenance" : "not held";
        static string Asked(bool? answer, string yes, string no) => answer switch { true => yes, false => no, _ => yes + " unknown" };
        var yesAlready = $"{YesAlready} {(s.YesAlready ? "loaded" : "not loaded")}, {Held(held.YesAlready)}";
        var textAdvance = $"{TextAdvance} {(s.TextAdvance ? "loaded, " + Asked(s.TextAdvanceEnabled, "enabled", "disabled") : "not loaded")}, {Held(held.TextAdvance)}";
        var questionable = $"{Questionable} {(s.Questionable ? "loaded, " + Asked(s.QuestionableRunning, "running", "not running") : "not loaded")}";
        return $"Other plugins: {yesAlready}; {textAdvance}; {questionable}; pause while a run is going {(pauseOthers ? "on" : "off")}";
    }

    /// <summary>AutoHook, GatherBuddy Reborn, Artisan and AutoRetainer in one line, for a bug report.</summary>
    public static string DescribeMore(OtherPluginState s, PluginPauses paused)
    {
        static string Asked(bool? answer, string yes, string no) => answer switch { true => yes, false => no, _ => yes + " unknown" };
        static string ByMe(bool mine) => mine ? "paused by Provenance" : "not paused by Provenance";
        var autoHook = $"{AutoHook} {(s.AutoHook ? "loaded, " + Asked(s.AutoHookOn, "on", "off") + ", " + ByMe(paused.AutoHook) : "not loaded")}";
        var gatherBuddy = $"{GatherBuddy} {(s.GatherBuddy ? "loaded, auto-gather " + Asked(s.AutoGatherOn, "on", "off") : "not loaded")}";
        var artisan = $"{Artisan} {(s.Artisan ? "loaded, " + Asked(s.ArtisanCrafting, "crafting", "not crafting") : "not loaded")}";
        var autoRetainer = $"{AutoRetainer} {(s.AutoRetainer ? "loaded, " + Asked(s.AutoRetainerSuppressed, "suppressed", "not suppressed") + ", " + ByMe(paused.AutoRetainer) : "not loaded")}";
        return $"Plugins acting on their own: {autoHook}; {gatherBuddy}; {artisan}; {autoRetainer}";
    }
}
