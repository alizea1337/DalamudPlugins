using System;
using System.Collections.Generic;
using System.Linq;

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

    /// <summary>What it is doing right now, in a line, for the server info bar. Null when it has no such line.</summary>
    string? StatusLine => null;

    /// <summary>A cutscene showing now may be skipped for it.</summary>
    bool SkipCutscenesNow => false;

    void Tick();

    /// <summary>Stops it. <paramref name="now"/>: at once, even where it would otherwise finish something first.</summary>
    void Stop(string reason = "Stopped.", bool problem = false, bool now = false);

    /// <summary>Provenance is being unloaded: stop and let go of everything.</summary>
    void Unload();

    /// <summary>A line for its log from outside (the security checks).</summary>
    void Note(string text);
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
        => Current is { } a ? (a.Paused ? "paused" : "running", a.StatusLine) : (null, null);

    public bool AnyActive => all.Any(a => a.Active);

    public bool AnyWorking => all.Any(a => a.Working);

    public bool SkipCutscenesNow => all.Any(a => a.SkipCutscenesNow);

    /// <summary>Why <paramref name="starting"/> can't start: another activity is under way. Null when none is.</summary>
    public string? Blocker(IActivity starting) => all.FirstOrDefault(a => a != starting && a.Active)?.BusyMessage;

    /// <summary>Ticks in a row that threw before the activity is stopped: a one-off error passes, one on every frame doesn't.</summary>
    public const int FailuresBeforeStop = 5;

    /// <summary>What an activity that keeps failing is stopped with.</summary>
    public const string FailedReason = "Stopped: it ran into an error on every try (the game may have been updated; /prov selfcheck says what broke).";

    private readonly Dictionary<IActivity, int> failuresInARow = new();

    /// <summary>
    /// Ticks each in turn. One that throws doesn't keep the others (or what comes after the activities in the frame)
    /// from their turn: <paramref name="failed"/> hears of each error, and one that throws on
    /// <see cref="FailuresBeforeStop"/> ticks in a row (a game function gone after an update throws every time) is
    /// stopped at once as a problem, with a plain reason, instead of failing on every frame.
    /// </summary>
    public void Tick(Action<IActivity, Exception> failed)
    {
        foreach (var a in all)
        {
            try
            {
                a.Tick();
                failuresInARow.Remove(a);
            }
            catch (Exception e)
            {
                failed(a, e);
                var n = failuresInARow.GetValueOrDefault(a) + 1;
                failuresInARow[a] = n;
                if (n < FailuresBeforeStop) continue;
                failuresInARow.Remove(a);
                try { a.Stop(FailedReason, problem: true, now: true); }
                catch (Exception stop) { failed(a, stop); }
            }
        }
    }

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
