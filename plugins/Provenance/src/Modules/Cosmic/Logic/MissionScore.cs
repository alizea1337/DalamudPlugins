using System;
using System.Collections.Generic;
using Provenance.Core.Logic.Gathering;

namespace Provenance.Modules.Cosmic.Logic;

/// <summary>What the score estimate for a chain or boon mission starts from.</summary>
public sealed record ScoreEstimateInput
{
    public GatherGoal Goal { get; init; }
    public int TimeLimitSeconds { get; init; } = 600;
    /// <summary>GP when the mission starts (the run waits for full GP before a chain or boon mission, so usually <see cref="MaxGp"/>).</summary>
    public int StartGp { get; init; }
    public int MaxGp { get; init; }
    /// <summary>GP coming back over time, at the nodes and between them alike: 5 every 3 seconds, up to 8 by level (<see cref="GpBudget.RegenPerSecondAt"/>).</summary>
    public double GpPerSecond { get; init; } = GpBudget.RegenPerSecond;
    /// <summary>Attempts (integrity) a gathering point opens with.</summary>
    public int Attempts { get; init; } = 4;
    /// <summary>Boon chance on the mission's points without the Gifts, in percent (from Perception, see the order run's curve).</summary>
    public int BoonChance { get; init; }
    /// <summary>Gathering actions the character has learned, with their GP cost (Solid Reason, Wise to the World, the Gifts).</summary>
    public IReadOnlyDictionary<GatherAction, int> Learned { get; init; } = new Dictionary<GatherAction, int>();
    /// <summary>The mission lends Greater Reach.</summary>
    public bool GreaterReach { get; init; }
    /// <summary>Seconds from one gathering point to the next (see <see cref="NodeTour.HopSeconds"/>).</summary>
    public double TravelSeconds { get; init; } = 15;
    /// <summary>Seconds per gather or action used in the window.</summary>
    public double SecondsPerAction { get; init; } = 2.5;
    /// <summary>Seconds a visit costs besides its actions (opening and closing the window, landing).</summary>
    public double SecondsPerVisit { get; init; } = 4;
    /// <summary>Visits the mission allows (limited gathering points: 8); 0 for no limit, the points coming back as they're used.</summary>
    public int MaxVisits { get; init; }
    /// <summary>
    /// The chain carries on from one gathering point to the next. Unconfirmed in the game, so off: each point starts a
    /// new chain, which never overestimates (a chain that carried on would only score more).
    /// </summary>
    public bool ChainCarriesOver { get; init; }
}

/// <param name="Score">Expected mission score at the end of the time limit.</param>
/// <param name="Visits">Gathering points visited in the time.</param>
/// <param name="Seconds">Time those visits take.</param>
/// <param name="FirstVisit">The plan for the first point (with full GP), for the plan's reason.</param>
public sealed record ScoreEstimate(double Score, int Visits, double Seconds, ScoreNodePlan FirstVisit);

/// <summary>
/// Stellar mission scores for gatherers: what chains, boons and time left are worth, the tier a score comes to, and
/// the expected score of a chain or boon mission from the character's GP and stats. Pure.
/// </summary>
/// <remarks>
/// Measured by players: chain hits one to three score 50 each, the fourth 150, the fifth to the eighth 200 each (1,100
/// for eight). What comes after the eighth isn't known; it's taken as 200 a hit, the most any hit is known to score.
/// Each Gatherer's Boon scores 200. Time attack scores 10 a second left. Item counts and collectability have no known
/// formula: those missions are judged by what earlier runs scored.
/// </remarks>
public static class MissionScore
{
    public const int BoonPoints = 200;
    public const int PointsPerSecondLeft = 10;
    /// <summary>A score this much above gold counts as reaching it (estimates are averages; luck goes both ways).</summary>
    public const double DefaultMargin = 0.15;

    /// <summary>Points for the <paramref name="hit"/>th gather in a chain (1-based): 50, 50, 50, 150, then 200 each.</summary>
    public static int ChainHitPoints(int hit) => hit switch
    {
        <= 0 => 0,
        <= 3 => 50,
        4 => 150,
        _ => 200,
    };

    /// <summary>Points for a whole chain of <paramref name="hits"/> gathers.</summary>
    public static int ChainPoints(int hits)
    {
        var total = 0;
        for (var i = 1; i <= hits; i++) total += ChainHitPoints(i);
        return total;
    }

    public static int BoonScore(int boons) => Math.Max(0, boons) * BoonPoints;

    /// <summary>A time attack's score: 10 a second left.</summary>
    public static int TimeAttackScore(int secondsLeft) => Math.Max(0, secondsLeft) * PointsPerSecondLeft;

    /// <summary>Seconds that must still be left when a time attack's items are in, for a score.</summary>
    public static int SecondsLeftFor(int score) => score <= 0 ? 0 : (score + PointsPerSecondLeft - 1) / PointsPerSecondLeft;

    /// <summary>
    /// The tier a mission score comes to. With <paramref name="bronze"/> 0, bronze is bringing what the mission asks for,
    /// which a score alone doesn't say: any score above 0 is taken as bronze then (the live rank is the truth).
    /// A gold or silver of 0 (Tool Mastery) isn't reachable.
    /// </summary>
    public static Tier TierOf(int score, int bronze, int silver, int gold)
    {
        if (gold > 0 && score >= gold) return Tier.Gold;
        if (silver > 0 && score >= silver) return Tier.Silver;
        if (bronze > 0 ? score >= bronze : score > 0) return Tier.Bronze;
        return Tier.None;
    }

    /// <summary>
    /// The expected score of a chain, boon or chain-and-boon mission: point after point, each planned the way the run
    /// plans it (<see cref="MissionScorePlanner"/>), with GP coming back over the time limit. Expected values: actual runs
    /// vary with boon luck and Solid Reason's procs.
    /// </summary>
    public static ScoreEstimate Estimate(ScoreEstimateInput input)
    {
        var gp = (double)Math.Clamp(input.StartGp, 0, Math.Max(0, input.MaxGp));
        double clock = 0, score = 0;
        var visits = 0;
        var chain = 0;
        ScoreNodePlan? first = null;
        while (input.MaxVisits <= 0 || visits < input.MaxVisits)
        {
            var arrive = clock + input.TravelSeconds;
            if (arrive >= input.TimeLimitSeconds) break;
            gp = Math.Min(input.MaxGp, gp + input.TravelSeconds * input.GpPerSecond);
            var state = new ScoreNodeState
            {
                Goal = input.Goal,
                Integrity = input.Attempts,
                MaxIntegrity = input.Attempts,
                Gp = (int)gp,
                MaxGp = input.MaxGp,
                BoonChance = input.BoonChance,
                Chain = input.ChainCarriesOver ? chain : 0,
                GreaterReachOnMission = input.GreaterReach,
                Learned = input.Learned,
            };
            var plan = MissionScorePlanner.Plan(state);
            first ??= plan;
            var seconds = input.SecondsPerVisit + (plan.Hits + plan.Actions) * input.SecondsPerAction;
            if (arrive + seconds > input.TimeLimitSeconds)
            {
                // Time runs out at this point: the hits that still fit, at the visit's average points per hit.
                var left = Math.Max(0, input.TimeLimitSeconds - arrive - input.SecondsPerVisit);
                var steps = plan.Hits + plan.Actions;
                if (steps > 0) score += plan.Points * Math.Min(1, left / (steps * input.SecondsPerAction));
                clock = input.TimeLimitSeconds;
                visits++;
                break;
            }
            score += plan.Points;
            chain += (int)Math.Round(plan.Hits);
            gp = Math.Clamp(gp - plan.GpCost + plan.GpBack + seconds * input.GpPerSecond, 0, input.MaxGp);
            clock = arrive + seconds;
            visits++;
        }
        first ??= ScoreNodePlan.Nothing;
        return new ScoreEstimate(score, visits, Math.Min(clock, input.TimeLimitSeconds), first);
    }

    /// <summary>The tier an estimate reliably comes to: gold or silver only with <paramref name="margin"/> to spare.</summary>
    public static Tier EstimatedTier(CosmicMission mission, ScoreEstimate estimate, double margin = DefaultMargin)
    {
        var reliable = (int)Math.Floor(estimate.Score / (1 + Math.Max(0, margin)));
        return mission.TierOf(reliable);
    }

    /// <summary>The estimate reaches gold with <paramref name="margin"/> to spare (a mission without a gold score never does).</summary>
    public static bool CanReachGold(CosmicMission mission, ScoreEstimate estimate, double margin = DefaultMargin)
        => mission.Gold > 0 && estimate.Score >= mission.Gold * (1 + Math.Max(0, margin));
}
