using System;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Cosmic.Logic;

public enum MasteryCraftAction { Wait, Craft, Report, Abandon, Leave }

/// <summary>One Tool Mastery recipe at a time. The game's cumulative score awards the stages and their extra time.</summary>
public sealed class CraftMasterySession(CosmicMission mission, DateTime began, bool bothTargetsOnly)
{
    private static readonly TimeSpan ScoreGrace = TimeSpan.FromSeconds(5);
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

    public (MasteryCraftAction Action, string Reason) Next(uint score, double? secondsLeft, bool supplies, DateTime now)
        => Decide(score, secondsLeft, supplies, craftSeconds, now);

    public (MasteryCraftAction Action, string Reason) BeforeSynthesis(uint score, double? secondsLeft, double plannedSeconds, DateTime now)
        => Decide(score, secondsLeft, true, Math.Max(synthesisSeconds, plannedSeconds), now);

    internal static bool StopWhenGone(StellarObservation observation, bool stopRequested, bool reportSent)
        => stopRequested && (observation == StellarObservation.Changed || observation == StellarObservation.Expired && !reportSent);

    private (MasteryCraftAction Action, string Reason) Decide(uint score, double? secondsLeft, bool supplies, double requiredSeconds, DateTime now)
    {
        Score = Math.Max(Score, score);
        var stage = mission.MasteryStage(Score);
        if (bothTargetsOnly && stage == CosmicMission.TopMasteryStage)
            return (MasteryCraftAction.Report, L("Both targets reached"));

        if (secondsLeft is not { } left)
        {
            clockMissing ??= now;
            if (now - clockMissing < ScoreGrace) return (MasteryCraftAction.Wait, "");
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

        var why = failure ?? (!supplies ? L("No supplies left for another craft")
            : noGain ? L("The last craft added no mastery points")
            : left <= requiredSeconds + StellarGathering.ReportMarginSeconds ? L("Too little time for another craft")
            : null);
        return why == null ? (MasteryCraftAction.Craft, "")
            : (stage > 0 ? MasteryCraftAction.Report : MasteryCraftAction.Abandon, why);
    }
}
