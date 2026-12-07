using System;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Cosmic.Logic;

/// <summary>
/// What to do next: wait for the game, craft another, report the score, give the mission up (no target yet), leave it
/// running with a problem (no readable clock), or stop the run and leave it running (the run's own time limit).
/// </summary>
public enum MasteryCraftAction { Wait, Craft, Report, Abandon, Leave, Stop }

/// <summary>After the mission's time ran out: go on (report, choose), let the craft under way end, or give up waiting.</summary>
public enum MasteryExpiry { Proceed, FinishCraft, GiveUp }

/// <summary>One Tool Mastery recipe at a time. The game's cumulative score awards the stages and their extra time.</summary>
public sealed class CraftMasterySession(CosmicMission mission, DateTime began, bool bothTargetsOnly)
{
    /// <summary>How long a craft's score may lag behind its result (generous: on lag, an early end costs a target).</summary>
    private static readonly TimeSpan ScoreGrace = TimeSpan.FromSeconds(15);
    /// <summary>How long an unreadable mission clock is waited out.</summary>
    private static readonly TimeSpan ClockGrace = TimeSpan.FromSeconds(5);
    /// <summary>How long a Synthesis window open when the mission ran out may take to close.</summary>
    private static readonly TimeSpan SynthesisCloseWait = TimeSpan.FromSeconds(90);
    private DateTime? expiredAt;
    private DateTime started;
    private DateTime? synthesisStarted;
    private DateTime? finished;
    private DateTime? clockMissing;
    private uint beforeCraft;
    private double craftSeconds = 60;
    private double synthesisSeconds = 60;
    private string? failure;

    public uint Score { get; private set; }
    public bool SynthesisWasStarted => synthesisStarted.HasValue;

    public void Started(uint score, DateTime now)
    {
        beforeCraft = Score = Math.Max(Score, score);
        started = now;
        synthesisStarted = null;
        finished = null;
    }

    public void SynthesisStarted(DateTime now) => synthesisStarted ??= now;

    public void Finished(DateTime now, string? failure = null)
    {
        finished = now;
        this.failure = failure;
        craftSeconds = Math.Max(1, (now - started).TotalSeconds);
        synthesisSeconds = Math.Max(1, (now - (synthesisStarted ?? started)).TotalSeconds);
    }

    /// <param name="runOver">The run's own time limit (Cosmic Exploration page) has been reached.</param>
    public (MasteryCraftAction Action, string Reason) Next(uint score, double? secondsLeft, bool supplies, DateTime now, bool runOver = false)
        => Decide(score, secondsLeft, supplies, craftSeconds, now, runOver);

    public (MasteryCraftAction Action, string Reason) BeforeSynthesis(uint score, double? secondsLeft, double plannedSeconds, DateTime now, bool runOver = false)
        => Decide(score, secondsLeft, true, Math.Max(synthesisSeconds, plannedSeconds), now, runOver);

    /// <summary>Whether another craft has its supplied ingredient; a recipe with none supplied never runs short.</summary>
    public static bool HasSupplies(CosmicMission mission, Func<uint, int> bagCount)
        => mission.SuppliedItem == 0 || mission.Steps.Count == 0 || bagCount(mission.SuppliedItem) >= mission.Steps[0].IngredientAmount;

    /// <summary>The mission ran out: a Synthesis window still open is given <see cref="SynthesisCloseWait"/> to close.</summary>
    public MasteryExpiry Expired(bool synthesisOpen, DateTime now)
    {
        if (!synthesisOpen) { expiredAt = null; return MasteryExpiry.Proceed; }
        expiredAt ??= now;
        return now - expiredAt <= SynthesisCloseWait ? MasteryExpiry.FinishCraft : MasteryExpiry.GiveUp;
    }

    internal static bool StopWhenGone(StellarObservation observation, bool stopRequested, bool reportSent)
        => stopRequested && (observation == StellarObservation.Changed || observation == StellarObservation.Expired && !reportSent);

    private (MasteryCraftAction Action, string Reason) Decide(uint score, double? secondsLeft, bool supplies, double requiredSeconds, DateTime now, bool runOver)
    {
        Score = Math.Max(Score, score);
        var stage = mission.MasteryStage(Score);
        if (bothTargetsOnly && stage == CosmicMission.TopMasteryStage)
            return (MasteryCraftAction.Report, L("Both targets reached"));

        if (secondsLeft is not { } left)
        {
            clockMissing ??= now;
            if (now - clockMissing < ClockGrace) return (MasteryCraftAction.Wait, "");
            return (stage > 0 ? MasteryCraftAction.Report : MasteryCraftAction.Leave, L("The remaining mission time could not be read"));
        }
        clockMissing = null;
        left = Math.Min(left, mission.TimeLimitAt(Score) - (now - began).TotalSeconds);
        // The pouch and completed craft's score can arrive a few frames after the mission or synthesis changed.
        var noGain = finished.HasValue && Score <= beforeCraft;
        var waitingForScore = noGain && now - finished < ScoreGrace;
        if (waitingForScore && (stage == 0 || left > StellarGathering.ReportMarginSeconds)
            || left > ScoreGrace.TotalSeconds && !supplies && now - began < ScoreGrace)
            return (MasteryCraftAction.Wait, "");
        // The run's time is up: a reached target is reported; below it the mission is left running for the player.
        if (runOver)
            return (stage > 0 ? MasteryCraftAction.Report : MasteryCraftAction.Stop, L("The run's time limit was reached"));

        var why = failure ?? (!supplies ? L("No supplies left for another craft")
            : noGain ? L("The last craft added no mastery points")
            : left <= requiredSeconds + StellarGathering.ReportMarginSeconds ? L("Too little time for another craft")
            : null);
        return why == null ? (MasteryCraftAction.Craft, "")
            : (stage > 0 ? MasteryCraftAction.Report : MasteryCraftAction.Abandon, why);
    }
}
