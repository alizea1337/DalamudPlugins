using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Provenance.Core.Logic.Nav.Move;

namespace Provenance.Core.Game.Nav;

/// <summary>
/// <c>/prov nav soak</c> (a developer command): repeats one trip between two points and judges each run, to measure the failure
/// rate after a patch or a change to the way trips move. A run counts as ok when its trip arrives and as failed when it fails or
/// takes longer than <see cref="RunLimit"/> (it is stopped then). It ends on its own after the last run, at the first failure
/// (unless <c>--keep-going</c>), when the character is moved by the player, a fight starts, the zone changes, the trip is stopped
/// by anything else, or <c>/prov stop</c> is typed. Each run is one line in the chat and in the debug log (with the cause, the
/// distance from the goal and the trip's seed); the summary comes at the end. Framework thread only; no names are logged.
/// </summary>
internal sealed class NavSoak
{
    private const string Area = "soak";
    private static readonly TimeSpan RunLimit = TimeSpan.FromMinutes(3);
    /// <summary>The first point counts as reached this close; farther, the character walks there first (a run that isn't counted).</summary>
    private const float StartNear = 5f;
    private const float Range = 1.5f;

    private OwnNavigator? mover;
    private SoakArgs args = null!;
    private Vector3 from, to;
    private uint zone;
    private int number;
    private Vector3 goal;
    private readonly Stopwatch clock = new();
    private readonly List<SoakRun> runs = new();
    private (NavEnd End, int? Seed)? pending;

    public bool On => mover != null;

    /// <summary>Starts a soak; says why not in the chat when it can't.</summary>
    public void Start(OwnNavigator navigator, SoakArgs asked, bool otherWork)
    {
        if (On) { Say("a soak is already running; /prov stop ends it."); return; }
        if (otherWork || navigator.Busy) { Say("something else is moving the character; stop it first."); return; }
        if (Services.Objects.LocalPlayer is not { } me) { Say("the character isn't there."); return; }
        if (Services.Condition[ConditionFlag.InCombat]) { Say("not in combat."); return; }
        args = asked;
        from = asked.From ?? me.Position;
        to = asked.To;
        zone = Services.ClientState.TerritoryType;
        runs.Clear();
        pending = null;
        number = 0;
        mover = navigator;
        mover.TripEnded += OnEnded;
        DebugLog.Write(Area, $"soak start: {args.Runs} runs between ({NavText.Where(from)}) and ({NavText.Where(to)}), zone {zone}, "
                             + $"{(args.KeepGoing ? "keeps going after a failure" : "stops at the first failure")}, exact mode {(navigator.Exact ? "on" : "off")}");
        Say($"{args.Runs} runs between ({NavText.Where(from)}) and ({NavText.Where(to)}); /prov stop ends it.");
        if (Vector3.Distance(me.Position, from) > StartNear) Begin(0, from);
        else Begin(1, SoakArgs.Goal(1, from, to));
    }

    /// <summary>Ends the soak and the trip it started, with what finished so far.</summary>
    public void Abort(string why)
    {
        if (mover is not { } m) return;
        if (m.Busy) m.Stop();
        Finish("stopped: " + why);
    }

    public void Tick()
    {
        if (mover is not { } m) return;
        if (Services.Objects.LocalPlayer is not { } me) { Abort("the character isn't there"); return; }
        if (Services.Condition[ConditionFlag.InCombat]) { Abort("combat started"); return; }
        if (Services.ClientState.TerritoryType != zone) { Abort("the zone changed"); return; }
        if (pending is { } done)
        {
            pending = null;
            Judge(done.End, done.Seed, me.Position);
            return;
        }
        if (clock.Elapsed > RunLimit)
        {
            m.Stop();
            Record(false, new[] { "timed out" }, me.Position, m.PlanSeed, $"over {RunLimit.TotalSeconds:0} s");
            return;
        }
        // The trip is gone without saying how it ended: something else stopped it.
        if (!m.Busy && clock.ElapsedMilliseconds > 2000) Abort("the trip was stopped by something else");
    }

    private void OnEnded(NavEnd end, int? seed) => pending = (end, seed);

    private void Judge(NavEnd end, int? seed, Vector3 at)
    {
        if (end.Failure is { ByPlayer: true }) { Finish("stopped: you moved the character"); return; }
        if (number == 0)
        {
            if (!end.Arrived) { Finish("stopped: couldn't reach the first point (" + end.Text + ")"); return; }
            Begin(1, SoakArgs.Goal(1, from, to));
            return;
        }
        Record(end.Arrived, SoakCauses.Of(end), at, seed, end.Arrived ? null : end.Text);
    }

    private void Record(bool success, IReadOnlyList<string> causes, Vector3 at, int? seed, string? note)
    {
        var run = new SoakRun(number, success, clock.Elapsed.TotalSeconds, causes, Vector3.Distance(at, goal), seed, note);
        runs.Add(run);
        DebugLog.Write(Area, SoakSummary.RunLine(run, args.Runs));
        Say(SoakSummary.RunLine(run with { Note = null }, args.Runs));
        if (!success && !args.KeepGoing) { Finish("stopped at the first failure"); return; }
        if (number >= args.Runs) { Finish(null); return; }
        Begin(number + 1, SoakArgs.Goal(number + 1, from, to));
    }

    private void Begin(int run, Vector3 target)
    {
        var m = mover!;
        number = run;
        goal = target;
        clock.Restart();
        var c = Services.Condition;
        var fly = c[ConditionFlag.InFlight] || c[ConditionFlag.Diving] || Travel.MayFlyHere();
        if (m.Go(target, fly, Range, mayMount: true, announce: false, rules: default)) return;
        var why = m.Failure?.Text ?? "the trip couldn't start";
        if (run == 0) { Finish("stopped: couldn't start the walk to the first point (" + why + ")"); return; }
        var at = Services.Objects.LocalPlayer?.Position ?? target;
        runs.Add(new SoakRun(run, false, 0, new[] { "could not start" }, Vector3.Distance(at, target), m.PlanSeed, why));
        DebugLog.Write(Area, SoakSummary.RunLine(runs[^1], args.Runs));
        Say(SoakSummary.RunLine(runs[^1] with { Note = null }, args.Runs));
        Finish("stopped: the trip couldn't start");
    }

    private void Finish(string? why)
    {
        if (mover is { } m) m.TripEnded -= OnEnded;
        mover = null;
        pending = null;
        var text = SoakSummary.Of(runs).Line;
        if (why != null) text += " (" + why + ")";
        DebugLog.Write(Area, text);
        Say(text);
    }

    private static void Say(string text) => Services.Chat.Print("[Provenance] Soak: " + text);
}
