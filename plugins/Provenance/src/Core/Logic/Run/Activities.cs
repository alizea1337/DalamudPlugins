using System;
using System.Collections.Generic;
using System.Linq;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Run;

/// <summary>
/// Something Provenance does on its own with the character: the order run, the Cosmic Exploration loop, the custom
/// deliveries, the allied society run. Only one is under way at a time (<see cref="ActivityHost"/>).
/// </summary>
public interface IActivity
{
    /// <summary>A short word for logs: "run", "cosmic", "deliveries", "tribes".</summary>
    string Name { get; }

    /// <summary>What another activity says when this one is in its way: "An order run is going; stop it first."</summary>
    string BusyMessage { get; }

    /// <summary>Under way: started and not yet finished or stopped (paused counts).</summary>
    bool Active { get; }

    /// <summary>Acts on its own right now (under way and not paused).</summary>
    bool Working { get; }

    /// <summary>Under way and paused (by the player's Pause; a pause still waited for doesn't count).</summary>
    bool Paused { get; }

    /// <summary>A stopped activity still owns a fishing session while it puts the gear away.</summary>
    bool ReelingIn => false;

    /// <summary>What it is doing right now, in a line, for the server info bar. Null when it has no such line.</summary>
    string? StatusLine => null;

    /// <summary>A cutscene showing now may be skipped for it.</summary>
    bool SkipCutscenesNow => false;

    /// <summary>
    /// What it does, as planned at its start, that a plugin acting on its own would get in the way of (fishing:
    /// AutoHook is paused while it works). None for an activity that never does such work.
    /// </summary>
    RunWork Work => RunWork.None;

    void Tick();

    /// <summary>Stops it. <paramref name="now"/>: at once, even where it would otherwise finish something first.</summary>
    void Stop(string? reason = null, bool problem = false, bool now = false);

    /// <summary>Provenance is being unloaded: stop and let go of everything.</summary>
    void Unload();

    /// <summary>A line for its log from outside (the security checks).</summary>
    void Note(string text);

    /// <summary>
    /// Pauses it from outside, as its Pause button does, with the reason in its log, keeping its progress for a resume. False
    /// when it can't pause or a stop is already on its way (the stand-up check then stops it at once).
    /// </summary>
    bool PauseFor(string reason) => false;

    /// <summary>It has a Pause of its own (<see cref="PauseFor"/> and <see cref="ResumeFor"/> can work), and no stop is on its way that a pause would do nothing to.</summary>
    bool Pausable => false;

    /// <summary>A pause was asked for and waits for what is under way to finish (the item being crafted); not yet <see cref="Paused"/>.</summary>
    bool Pausing => false;

    /// <summary>
    /// Resumes it from outside, as its Resume button does, with the reason in its log. False when it wasn't paused or didn't carry
    /// on (still paused afterwards).
    /// </summary>
    bool ResumeFor(string reason) => false;

    /// <summary>
    /// Its own workers put it to the player when another plugin steers the character (<see cref="ActivityHost.SteeredByOther"/>), and it
    /// carries on from there: it isn't stopped for it.
    /// </summary>
    bool AsksWhenSteered => false;
}

/// <summary>
/// The activities Provenance has, in the order they tick. It answers what each used to ask the others by name:
/// is anything under way, what's in the way of a start, stop whatever works.
/// </summary>
public sealed class ActivityHost
{
    private readonly List<IActivity> all = new();

    public IReadOnlyList<IActivity> All => all;

    public void Add(IActivity activity) => all.Add(activity);

    /// <summary>The one under way, if any.</summary>
    public IActivity? Current => all.FirstOrDefault(a => a.Active);

    /// <summary>
    /// What the server info bar says about the one under way: "running" or "paused" and its status line (it may
    /// have none); nothing at all while none is.
    /// </summary>
    public (string? State, string? Line) Status
        => Current is { } a ? (a.Paused ? L("paused") : L("running"), a.StatusLine) : (null, null);

    public bool AnyActive => all.Any(a => a.Active);

    public bool AnyWorking => all.Any(a => a.Working);

    /// <summary>What the working activities do between them (<see cref="IActivity.Work"/>).</summary>
    public RunWork WorkingWork => all.Where(a => a.Working).Aggregate(RunWork.None, (work, a) => work | a.Work);

    public bool SkipCutscenesNow => all.Any(a => a.SkipCutscenesNow);

    internal Func<string?>? PendingReview { private get; set; }

    /// <summary>Check before departure, including unconfirmed actions for runs that can buy or hand in.</summary>
    public string? Blocker(IActivity starting, bool usesJournal = false) => all.FirstOrDefault(a => a != starting && a.Active)?.BusyMessage
        ?? (all.Any(a => a.ReelingIn) ? L("Wait for the fishing rod to be put away.") : null)
        ?? (usesJournal ? PendingReview?.Invoke() : null);

    /// <summary>Errors within <see cref="FailureWindow"/> before an activity is stopped (and at least half its ticks there).</summary>
    public const int FailuresBeforeStop = 10;

    /// <summary>How far back the errors are counted.</summary>
    public static readonly TimeSpan FailureWindow = TimeSpan.FromSeconds(3);

    /// <summary>What an activity that keeps failing is stopped with.</summary>
    public static string FailedReason => L("Stopped: it ran into an error again and again (the game may have been updated; /prov selfcheck says what broke).");

    /// <summary>After a start, a loading screen, a cutscene or a log-in, errors aren't counted for this long (things settle).</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromSeconds(2);

    /// <summary>Each activity's recent ticks: when, and whether it threw.</summary>
    private readonly Dictionary<IActivity, Queue<(DateTime At, bool Failed)>> recent = new();
    /// <summary>Each activity's grace: from its start, or from the end of the last pause, until then.</summary>
    private readonly Dictionary<IActivity, DateTime> graceUntil = new();
    private readonly HashSet<IActivity> wasActive = new();

    /// <summary>
    /// Ticks each in turn. One that throws doesn't keep the others (or what comes after the activities in the frame)
    /// from their turn: <paramref name="failed"/> hears of each error. One that keeps throwing (a game function gone
    /// after an update throws every time, or every other time) is stopped at once as a problem with a plain reason:
    /// at least <see cref="FailuresBeforeStop"/> errors in the last <see cref="FailureWindow"/>, and at least half of
    /// its ticks there. A short burst passes. Nothing is counted during a pause (<paramref name="pause"/>: a loading
    /// screen, a cutscene, logged out), what came before it is forgotten, and for <see cref="Grace"/> after it, or
    /// after the activity starts, errors aren't counted either.
    /// </summary>
    public void Tick(Action<IActivity, Exception> failed, DateTime now, TickPause pause)
    {
        if (pause.Any)
        {
            recent.Clear();
            foreach (var a in all) graceUntil[a] = now + Grace;
        }
        foreach (var a in all)
        {
            if (a.Active && wasActive.Add(a)) graceUntil[a] = Max(graceUntil.GetValueOrDefault(a), now + Grace);
            else if (!a.Active) wasActive.Remove(a);
            var threw = false;
            try { a.Tick(); }
            catch (Exception e)
            {
                threw = true;
                failed(a, e);
            }
            if (pause.Any || now < graceUntil.GetValueOrDefault(a)) continue;
            if (!recent.TryGetValue(a, out var ticks)) recent[a] = ticks = new Queue<(DateTime, bool)>();
            ticks.Enqueue((now, threw));
            while (ticks.Count > 0 && now - ticks.Peek().At > FailureWindow) ticks.Dequeue();
            if (!threw) continue;
            var failures = ticks.Count(t => t.Failed);
            if (failures < FailuresBeforeStop || failures * 2 < ticks.Count) continue;
            recent.Remove(a);
            try { a.Stop(FailedReason, problem: true, now: true); }
            catch (Exception stop) { failed(a, stop); }
        }
    }

    private static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;

    /// <summary>Stops the one under way the way its own Stop button does. False when nothing was.</summary>
    public bool StopCurrent()
    {
        if (Current is not { } a) return false;
        a.Stop();
        return true;
    }

    /// <summary>Stops everything that works right now, at once, as a problem.</summary>
    public void StopWorking(string reason)
    {
        foreach (var a in all)
            if (a.Working) a.Stop(reason, problem: true, now: true);
    }

    /// <summary>
    /// Pauses everything that works right now with <paramref name="pauseReason"/>, keeping its progress; one that can't pause is
    /// stopped at once as a problem with <paramref name="stopReason"/>.
    /// </summary>
    public void PauseWorking(string pauseReason, string stopReason)
    {
        foreach (var a in all)
            if (a.Working && !a.PauseFor(pauseReason)) a.Stop(stopReason, problem: true, now: true);
    }

    /// <summary>What a paused activity says when another plugin moved the character.</summary>
    public static string SteeredPause => L("Paused: another plugin is moving the character. Stop it there, then resume.");

    /// <summary>What an activity that can't pause says when it is stopped for it.</summary>
    public static string SteeredStop => L("Stopped: another plugin is moving the character. Stop it there, then start again.");

    /// <summary>
    /// A trip gave way to another plugin moving the character. What works is paused (stopped where it can't pause) before its worker sees
    /// the trip's end, which would put it down to the node, spot or place and set off for the next one against the other plugin. Nothing
    /// for a pause already on its way, nor for one that asks the player itself (<see cref="IActivity.AsksWhenSteered"/>).
    /// </summary>
    public void SteeredByOther()
    {
        foreach (var a in all)
            if (a.Working && !a.Pausing && !a.AsksWhenSteered && !a.PauseFor(SteeredPause)) a.Stop(SteeredStop, problem: true, now: true);
    }

    /// <summary>Whose log gets a note while nothing is under way (null: nobody's).</summary>
    public IActivity? NotesWhenIdle { get; set; }

    /// <summary>
    /// A line from outside (the security checks) for the log of the activity it concerns: the one under way, and
    /// with none under way <see cref="NotesWhenIdle"/>.
    /// </summary>
    public void Note(string text) => (Current ?? NotesWhenIdle)?.Note(text);

    /// <summary>"run working False, cosmic working True, ..." for the logs.</summary>
    public string DescribeWorking() => string.Join(", ", all.Select(a => $"{a.Name} working {a.Working}"));

    /// <summary>
    /// Unloads every activity, the last added first (what an earlier one owns, a later one may still be using); one
    /// that throws doesn't keep the others from unloading.
    /// </summary>
    public void Unload(Action<IActivity, Exception> failed)
    {
        for (var i = all.Count - 1; i >= 0; i--)
        {
            try { all[i].Unload(); }
            catch (Exception e) { failed(all[i], e); }
        }
    }
}

/// <summary>What keeps the activities' errors from being counted this frame: a loading screen or zone change, a cutscene, being logged out.</summary>
public readonly record struct TickPause(bool Loading = false, bool Cutscene = false, bool LoggedOut = false)
{
    public bool Any => Loading || Cutscene || LoggedOut;
}
