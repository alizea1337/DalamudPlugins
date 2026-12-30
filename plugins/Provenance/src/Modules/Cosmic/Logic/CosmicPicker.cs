using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Cosmic.Logic;

/// <summary>A mission's result: bronze is finishing at all.</summary>
public enum Tier : byte
{
    None = 0,
    Bronze = 1,
    Silver = 2,
    Gold = 3,
}

/// <summary>Whether a judgement comes from what runs of the mission scored, or from the rotation's quality alone.</summary>
public enum Basis : byte
{
    Estimated,
    Learned,
}

/// <summary>One finished run of a gatherer's (or fisher's) own mission: its tier (None: abandoned below bronze), the mission score and its length.</summary>
[Serializable]
public sealed class GatherRun
{
    public Tier Tier { get; set; }
    public int Score { get; set; }
    public double Seconds { get; set; }
}

/// <summary>
/// What runs of one mission came to so far: tries per tier, what they paid, how long they took, and the quality of
/// the final craft that did or didn't reach gold. Kept in the configuration; the picker trusts it over estimates.
/// </summary>
[Serializable]
public sealed class MissionRecord
{
    /// <summary>Finished runs per tier (index = <see cref="Tier"/>).</summary>
    public int[] Runs { get; set; } = new int[4];
    /// <summary>Cosmocredits those runs paid, per tier.</summary>
    public int[] Credits { get; set; } = new int[4];
    /// <summary>
    /// The runs among <see cref="Runs"/> whose pay counts, per tier: one paid at the credit cap doesn't. Null until such a
    /// run, when every run's pay counts (records saved before it).
    /// </summary>
    public int[]? CreditRuns { get; set; }
    /// <summary>Cosmic class score those runs earned, per tier, and how many runs of each tier it was measured on.</summary>
    public int[] Score { get; set; } = new int[4];
    public int[] ScoreRuns { get; set; } = new int[4];
    public double Seconds { get; set; }

    /// <summary>Lowest final-craft quality that reached gold (0: none seen), and the highest that didn't.</summary>
    public int MinGoldQuality { get; set; }
    public int MaxBelowGoldQuality { get; set; }
    /// <summary>The same for silver.</summary>
    public int MinSilverQuality { get; set; }
    public int MaxBelowSilverQuality { get; set; }
    /// <summary>
    /// With Material Miracle used: the lowest rotation quality that still reached gold, and the highest that didn't (its
    /// conditions add quality the rotation alone doesn't have).
    /// </summary>
    public int MiracleGoldQuality { get; set; }
    public int MiracleBelowGoldQuality { get; set; }

    /// <summary>
    /// Legacy Master target without a character identity. Kept for saved settings. The selector uses <see cref="CosmicMasteryHistory"/>.
    /// </summary>
    public int BestMasteryStage { get; set; }

    /// <summary>Legacy unread flag without a character identity.</summary>
    public bool MasteryScoreUnread { get; set; }

    /// <summary>Notes what a run with Material Miracle came to, by the quality its rotation alone was planned to reach.</summary>
    public void AddMiracle(Tier tier, int quality)
    {
        if (quality <= 0) return;
        if (tier == Tier.Gold) MiracleGoldQuality = MiracleGoldQuality == 0 ? quality : Math.Min(MiracleGoldQuality, quality);
        else MiracleBelowGoldQuality = Math.Max(MiracleBelowGoldQuality, quality);
    }

    /// <summary>A gatherer's mission: its latest runs, newest last (at most <see cref="RecentLimit"/>).</summary>
    public List<GatherRun> Recent { get; set; } = new();
    /// <summary>A gatherer's mission: every run that ended below gold, abandoned ones included.</summary>
    public int GoldMisses { get; set; }
    /// <summary>A gatherer's mission: when the latest run below gold ended (UTC), or null.</summary>
    public DateTime? LastMissUtc { get; set; }

    /// <summary>A gatherer's mission that didn't reach bronze in its latest runs gets another try this long after its last miss (better gear may get it there).</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromHours(1);

    /// <summary>How many of a gatherer mission's latest runs are kept and judged by.</summary>
    public const int RecentLimit = 5;
    /// <summary>Misses among the latest runs after which a gatherer's mission is judged by what it reaches instead of gold.</summary>
    public const int MissesToDrop = 2;

    /// <summary>
    /// Notes a gatherer's or fisher's own mission's run (alongside <see cref="Add"/>, which keeps what it paid): its tier,
    /// even None when it was abandoned below bronze, the mission score the game showed at the end, and how long it took.
    /// <see cref="CosmicPicker.JudgeGatherer"/> judges both by these runs alike.
    /// </summary>
    /// <param name="at">When it ended (UTC); now when not given.</param>
    public void AddGatherRun(Tier tier, int missionScore, double seconds, DateTime? at = null)
    {
        Recent ??= new List<GatherRun>();
        Recent.Add(new GatherRun { Tier = tier, Score = Math.Max(0, missionScore), Seconds = Math.Max(0, seconds) });
        if (Recent.Count > RecentLimit) Recent.RemoveRange(0, Recent.Count - RecentLimit);
        if (tier >= Tier.Gold) return;
        GoldMisses++;
        LastMissUtc = at ?? DateTime.UtcNow;
    }

    /// <summary>A gatherer's mission no run has been noted for yet.</summary>
    public bool Untried => (Recent?.Count ?? 0) == 0 && Total == 0;

    /// <summary>Latest runs that ended below gold.</summary>
    public int RecentGoldMisses => Recent?.Count(r => r.Tier < Tier.Gold) ?? 0;

    /// <summary>Missed gold <see cref="MissesToDrop"/> times among the latest runs: it drops down the list.</summary>
    public bool MissesGold => RecentGoldMisses >= MissesToDrop;

    /// <summary>The best mission score among the latest runs, or null with none.</summary>
    public int? BestScore => Recent is { Count: > 0 } r ? r.Max(x => x.Score) : null;

    public int Total => Runs.Sum();
    public double AverageSeconds => Total == 0 ? 0 : Seconds / Total;

    /// <summary>Average Cosmocredits of the runs that ended in <paramref name="tier"/>, or null with none.</summary>
    public double? CreditsAt(Tier tier)
        => (CreditRuns is { Length: 4 } paid ? paid : Runs)[(int)tier] is var runs and > 0 ? (double)Credits[(int)tier] / runs : null;

    /// <summary>Average class score of the runs measured at <paramref name="tier"/>, or null with none.</summary>
    public double? ScoreAt(Tier tier)
        => ScoreRuns is { Length: 4 } runs && Score is { Length: 4 } && runs[(int)tier] > 0 ? (double)Score[(int)tier] / runs[(int)tier] : null;

    /// <summary>Notes a finished run: the tier, what it paid, how long it took and its final craft's quality (0: no craft).</summary>
    /// <param name="score">The class score it earned, or null when it wasn't measured.</param>
    /// <param name="creditsKnown">
    /// False when the wallet reached the cap: the pay was cut short, so it stays out of the credit average; the run's
    /// time, tier, quality and score still count.
    /// </param>
    public void Add(Tier tier, int credits, double seconds, int quality, int? score = null, bool creditsKnown = true)
    {
        if (tier == Tier.None) return;
        AddReward(tier, credits, seconds, score, creditsKnown);
        if (quality <= 0) return;
        if (tier == Tier.Gold) MinGoldQuality = MinGoldQuality == 0 ? quality : Math.Min(MinGoldQuality, quality);
        else MaxBelowGoldQuality = Math.Max(MaxBelowGoldQuality, quality);
        if (tier >= Tier.Silver) MinSilverQuality = MinSilverQuality == 0 ? quality : Math.Min(MinSilverQuality, quality);
        else MaxBelowSilverQuality = Math.Max(MaxBelowSilverQuality, quality);
    }

    /// <summary>A reported Tool Mastery run earns credits and class score without a bronze, silver or gold medal.</summary>
    public void AddMasteryReward(int credits, double seconds, int? score, bool creditsKnown = true)
        => AddReward(Tier.None, credits, seconds, score, creditsKnown);

    private void AddReward(Tier tier, int credits, double seconds, int? score, bool creditsKnown)
    {
        if (!creditsKnown && CreditRuns is not { Length: 4 }) CreditRuns = (int[])Runs.Clone();
        Runs[(int)tier]++;
        Seconds += seconds;
        if (creditsKnown)
        {
            Credits[(int)tier] += credits;
            if (CreditRuns is { Length: 4 } paid) paid[(int)tier]++;
        }
        if (score is > 0 and var earned)
        {
            if (Score is not { Length: 4 }) Score = new int[4];
            if (ScoreRuns is not { Length: 4 }) ScoreRuns = new int[4];
            Score[(int)tier] += earned;
            ScoreRuns[(int)tier]++;
        }
    }
}

/// <param name="Tier">The medal this gear reliably earns. A score-based Master mission and a mission it cannot finish have no medal.</param>
/// <param name="Reason">Why, for the plan: "best rotation reaches 2,900 of 3,400 quality".</param>
/// <param name="Seconds">How long a run of it takes.</param>
public sealed record Judgement(Tier Tier, Basis Basis, string Reason, double Seconds)
{
    /// <summary>Charge and timing estimates for the chosen gear and supplies. Never carried across missions.</summary>
    internal CosmicCraftPlan? CraftPlan { get; init; }

    /// <summary>A workable Tool Mastery mission earns a base reward by score and has no medal.</summary>
    public bool TargetsMastery { get; init; }
}

/// <param name="CreditsPerHour">Cosmocredits per hour at <see cref="Judgement.Tier"/>.</param>
/// <param name="Value">What the run is after, at that tier: Cosmocredits, useful research or class score.</param>
public sealed record MissionChoice(CosmicMission Mission, Judgement Judgement, double Credits, double CreditsPerHour, double Value = 0, double ValuePerHour = 0)
{
    /// <summary>How long a run of it takes, in seconds (from the value per hour).</summary>
    public double Seconds => ValuePerHour > 0 ? Value * 3600 / ValuePerHour : CreditsPerHour > 0 ? Credits * 3600 / CreditsPerHour : 0;
}

public sealed record SkippedMission(CosmicMission Mission, string Reason);

/// <param name="Choices">Best first: all reliably-gold missions, or the silver ones when none reaches gold.</param>
/// <param name="SilverOnly">No mission reaches gold with this gear, so the choices are silver.</param>
public sealed record MissionRanking(IReadOnlyList<MissionChoice> Choices, IReadOnlyList<SkippedMission> Skipped, bool SilverOnly)
{
    public MissionChoice? Best => Choices.Count > 0 ? Choices[0] : null;
}

/// <summary>Judging and ranking stellar missions: pure, so it's tested without the game.</summary>
public static class CosmicPicker
{
    /// <summary>The reason a mission is skipped while its rotation is still being worked out.</summary>
    public static string StillWorking => L("Still working out the best rotation");

    /// <summary>
    /// What a tier pays against the mission's base reward until runs of it say otherwise (community figures:
    /// silver four times, gold five times).
    /// </summary>
    public static double Multiplier(Tier tier) => tier switch
    {
        Tier.Gold => 5,
        Tier.Silver => 4,
        Tier.Bronze => 1,
        _ => 0,
    };

    /// <summary>
    /// The gold count's bonus on Cosmocredits for the <paramref name="nth"/> gold in a row (counted per planet): 5% for the
    /// second, 10% the third, 15% the fourth, 20% the fifth, 30% for the sixth ("Super Star", after which the count starts
    /// again). Measured: research and class score don't get it, Cosmocredits do.
    /// </summary>
    public static double StreakBonus(int nth) => nth switch
    {
        <= 1 => 0,
        2 => 0.05,
        3 => 0.10,
        4 => 0.15,
        5 => 0.20,
        _ => 0.30,
    };

    /// <summary>A mission that keeps the gold count going when it ends in gold: class A and up (anything below resets it).</summary>
    public static bool KeepsStreak(MissionRank rank) => rank >= MissionRank.A;

    /// <summary>
    /// Cosmocredits a run at a tier is worth with the gold count in mind: class A and up at gold earns the next bonus; anything
    /// that ends the count (a mission below class A, or silver or bronze) loses what the next class A gold would have
    /// earned (<paramref name="bestA"/>, its base, times the next bonus). With no count going it's just the Cosmocredits.
    /// </summary>
    public static double CreditsWithStreak(CosmicMission mission, Tier tier, MissionRecord? record, int streak, double bestA)
    {
        var credits = Credits(mission, tier, record);
        if (streak < 0 || mission.Mastery) return credits;
        var next = StreakBonus(streak % 6 + 1);
        if (tier == Tier.Gold && KeepsStreak(mission.Rank)) return credits * (1 + next);
        return streak > 0 ? Math.Max(0, credits - bestA * next) : credits;
    }

    /// <summary>
    /// Whether a mission class is open to a class: its level, and missions of the class below (C needs 3 different D
    /// missions done, B 4 different C, A and its EX ranks 5 different B with 3 of them gold).
    /// </summary>
    public static bool RankOpen(MissionRank rank, int level, Func<MissionRank, int> completed, Func<MissionRank, int> golded) => rank switch
    {
        MissionRank.D => level >= 10,
        MissionRank.C => level >= 50 && completed(MissionRank.D) >= 3,
        MissionRank.B => level >= 90 && completed(MissionRank.C) >= 4,
        _ => level >= 100 && completed(MissionRank.B) >= 5 && golded(MissionRank.B) >= 3,
    };

    /// <summary>"Class B opens at level 90 and after 4 different class C missions".</summary>
    public static string RankRequirement(MissionRank rank) => rank switch
    {
        MissionRank.D => L("Class D opens at level 10"),
        MissionRank.C => L("Class C opens at level 50, after 3 different class D missions"),
        MissionRank.B => L("Class B opens at level 90, after 4 different class C missions"),
        _ => L("Class A opens at level 100, after 5 different class B missions, 3 of them gold"),
    };

    /// <summary>
    /// The tier a craft mission comes to when its final craft reaches <paramref name="quality"/>: from what runs of it
    /// scored when there are any that settle it, else from the quality alone (all of it for gold, 70% for silver).
    /// </summary>
    /// <param name="miracle">The mission lends Material Miracle: runs with it that reached gold from this rotation quality count.</param>
    public static (Tier Tier, Basis Basis) PredictCraft(int quality, int maxQuality, MissionRecord? record, bool miracle = false)
        => PredictCraft(quality, maxQuality, record, miracle, out _);

    internal static (Tier Tier, Basis Basis) PredictCraft(int quality, int maxQuality, MissionRecord? record, bool miracle, out bool miracleGold)
    {
        var estimate = Estimate(quality, maxQuality);
        miracleGold = miracle && record is { MiracleGoldQuality: > 0 } r && quality >= r.MiracleGoldQuality && quality > r.MiracleBelowGoldQuality;
        if (miracleGold) return (Tier.Gold, Basis.Learned);
        if (record != null)
        {
            // Gold from the lowest quality that reached it, but only above every quality that fell short (one lucky run doesn't settle it).
            if (record.MinGoldQuality > 0 && quality >= record.MinGoldQuality && quality > record.MaxBelowGoldQuality) return (Tier.Gold, Basis.Learned);
            // At least silver from the lowest quality that reached it; gold only by the estimate, above all that fell short of it.
            if (record.MinSilverQuality > 0 && quality >= record.MinSilverQuality)
                return estimate == Tier.Gold && quality > record.MaxBelowGoldQuality ? (Tier.Gold, Basis.Estimated) : (Tier.Silver, Basis.Learned);
            if (record.MaxBelowSilverQuality > 0 && quality <= record.MaxBelowSilverQuality) return (Tier.Bronze, Basis.Learned);
        }
        return (estimate, Basis.Estimated);
    }

    /// <summary>The tier from the quality alone: all of it for gold, 70% for silver (nothing to reach: gold).</summary>
    private static Tier Estimate(int quality, int maxQuality)
        => maxQuality <= 0 || quality >= maxQuality ? Tier.Gold : quality * 10 >= maxQuality * 7 ? Tier.Silver : Tier.Bronze;

    /// <summary>Cosmocredits a run at <paramref name="tier"/> pays: what runs at that tier paid, else the base times the tier's multiplier.</summary>
    public static double Credits(CosmicMission mission, Tier tier, MissionRecord? record)
        => record?.CreditsAt(mission.Mastery ? Tier.None : tier) ?? mission.Reward.Cosmocredits * (mission.Mastery ? 1 : Multiplier(tier));

    /// <summary>Class score a run at <paramref name="tier"/> earns: what runs at that tier earned, else the measured base times the multiplier.</summary>
    public static double Score(CosmicMission mission, Tier tier, MissionRecord? record)
        => record?.ScoreAt(mission.Mastery ? Tier.None : tier) ?? mission.Reward.Score * (mission.Mastery ? 1 : Multiplier(tier));

    /// <summary>
    /// Ranks missions for a class by what the run is after per hour (Cosmocredits unless <paramref name="value"/> says
    /// otherwise): every one that reliably reaches gold, or, when none does, every one that reaches silver. The rest
    /// are skipped, each with its reason.
    /// </summary>
    /// <param name="judge">The judgement for a mission with the class's gear, or null while it's still being worked out.</param>
    /// <param name="value">What a run at a tier is worth to the goal; Cosmocredits when null.</param>
    /// <param name="anyTier">Silver and bronze missions compete with gold ones on <paramref name="value"/> (the tool and score
    /// goals: each tier pays its share, and the gold count doesn't matter there); otherwise gold first, silver only when none golds.</param>
    public static MissionRanking Rank(IEnumerable<CosmicMission> missions, Func<CosmicMission, Judgement?> judge, Func<uint, MissionRecord?> record,
        Func<CosmicMission, Tier, MissionRecord?, double>? value = null, bool anyTier = false)
    {
        var judged = new List<MissionChoice>();
        var skipped = new List<SkippedMission>();
        foreach (var m in missions)
        {
            var j = judge(m);
            if (j == null) { skipped.Add(new SkippedMission(m, StillWorking)); continue; }
            if (j.Tier == Tier.None && !j.TargetsMastery) { skipped.Add(new SkippedMission(m, j.Reason)); continue; }
            var rec = record(m.Id);
            var seconds = rec is { Total: > 0 } ? rec.AverageSeconds : j.Seconds;
            var credits = Credits(m, j.Tier, rec);
            // Goal weights use bronze for the base payout. The judgement and the reported run keep their actual tier.
            var worth = value?.Invoke(m, j.TargetsMastery ? Tier.Bronze : j.Tier, rec) ?? credits;
            judged.Add(new MissionChoice(m, j, credits, seconds <= 0 ? 0 : credits * 3600 / seconds, worth, seconds <= 0 ? 0 : worth * 3600 / seconds));
        }
        var gold = judged.Where(c => c.Judgement.Tier == Tier.Gold).ToList();
        var pool = anyTier ? judged.Where(c => c.Value > 0).ToList()
            : judged.Where(c => c.Mission.Mastery || (gold.Count > 0 ? c.Judgement.Tier == Tier.Gold : c.Judgement.Tier == Tier.Silver)).ToList();
        foreach (var c in judged.Except(pool))
            skipped.Add(new SkippedMission(c.Mission, anyTier ? L($"Brings nothing the goal still needs at the tier it reaches: {c.Judgement.Reason}")
                : c.Judgement.Tier == Tier.Silver
                ? L($"Only silver with this gear: {c.Judgement.Reason}")
                : L($"Only bronze with this gear: {c.Judgement.Reason}")));
        return new MissionRanking(pool.OrderByDescending(c => c.ValuePerHour).ThenByDescending(c => c.Value).ThenByDescending(c => c.CreditsPerHour).ToList(), skipped,
            pool.Count > 0 && pool.All(c => !c.Mission.Mastery && c.Judgement.Tier == Tier.Silver));
    }

    /// <summary>A feasible Tool Mastery mission earns its base reward after its first target, whatever the class.</summary>
    public static Judgement JudgeMastery(CosmicMission mission, MissionRecord? record)
        => new(Tier.None, Basis.Estimated, L("Base rewards after the first mastery score target"),
            record is { Total: > 0 } ? record.AverageSeconds : mission.TimeLimitAt(uint.MaxValue)) { TargetsMastery = true };

    /// <summary>
    /// A gatherer's own mission judged (a miner's, a botanist's or a fisher's): kinds the loop doesn't do are skipped with
    /// the reason. Chains and boons go by the score estimate from GP and stats until runs say otherwise; item counts,
    /// collectables, time attack and every fisher kind (no estimate: no bite times) are tried once (judged gold until
    /// then) and then go by what runs scored. Either way, a mission that missed gold
    /// <see cref="MissionRecord.MissesToDrop"/> times among its latest runs is judged by the best tier those misses
    /// reached, which drops it below the missions that reach gold (<see cref="Rank"/>).
    /// </summary>
    /// <param name="estimate">The score estimate for a chain or boon mission (<see cref="MissionScore.Estimate"/>); null when the character's GP or stats aren't known.</param>
    /// <param name="now">The time (UTC) for <see cref="MissionRecord.RetryAfter"/>; now when not given.</param>
    public static Judgement JudgeGatherer(CosmicMission mission, MissionRecord? record, ScoreEstimate? estimate, double margin = MissionScore.DefaultMargin,
        DateTime? now = null)
    {
        var goal = mission.Goal;
        if (mission.WorkProblem is { } problem) return new Judgement(Tier.None, Basis.Estimated, problem, 0);
        if (mission.Mastery) return JudgeMastery(mission, record);
        if (!goal.Supported() && !goal.FisherSupported()) return new Judgement(Tier.None, Basis.Estimated, goal.SkipReason() ?? L("Not a gathering mission"), 0);
        var seconds = GatherSeconds(mission, record);
        var retry = false;
        var reachedBronze = false;
        if (record is { Recent.Count: > 0 } r)
        {
            if (r.MissesGold)
            {
                var reached = r.Recent.Where(x => x.Tier < Tier.Gold).Max(x => x.Tier);
                var why = L($"missed gold in {r.RecentGoldMisses} of the last {r.Recent.Count} runs");
                // Judged by the misses for a while after the last one, then tried again (better gear, or another character).
                var waiting = r.LastMissUtc is not { } last || (now ?? DateTime.UtcNow) - last < MissionRecord.RetryAfter;
                if (reached != Tier.None)
                {
                    if (waiting) return new Judgement(reached, Basis.Learned, why, seconds);
                }
                else if (waiting)
                    return new Judgement(Tier.None, Basis.Learned, L($"Didn't reach bronze in earlier runs: {why}; tried again an hour after the last one"), seconds);
                retry = true;
                reachedBronze = reached != Tier.None;
            }
            else if (r.Recent.Any(x => x.Tier == Tier.Gold)) return new Judgement(Tier.Gold, Basis.Learned, L("gold in earlier runs"), seconds);
        }
        if (retry && !goal.Estimable())
            return new Judgement(Tier.Gold, Basis.Estimated, reachedBronze
                ? L("missed gold in earlier runs; trying again an hour on")
                : L("didn't reach bronze in earlier runs; trying again an hour on"), seconds);
        if (goal.Estimable())
        {
            if (estimate == null) return new Judgement(Tier.None, Basis.Estimated, L("GP and Perception aren't known; check your character on the Character page"), 0);
            var tier = MissionScore.EstimatedTier(mission, estimate, margin);
            var reason = L($"expected score about {estimate.Score:N0}, gold at {mission.Gold:N0}");
            return tier == Tier.None
                ? new Judgement(Tier.None, Basis.Estimated, L($"Can't reach bronze: {reason}"), seconds)
                : new Judgement(tier, Basis.Estimated, reason, seconds);
        }
        return record is { RecentGoldMisses: 1 }
            ? new Judgement(Tier.Gold, Basis.Estimated, L("missed gold once; trying again"), seconds)
            : new Judgement(Tier.Gold, Basis.Estimated, L("not tried yet: one run will tell"), seconds);
    }

    /// <summary>
    /// How long a gatherer's (or fisher's) mission takes: the average of its runs, else its time limit (a kind scoring the
    /// time left: the time gold leaves over), plus getting there and reporting.
    /// </summary>
    public static double GatherSeconds(CosmicMission mission, MissionRecord? record)
    {
        if (record is { Recent.Count: > 0 } r && r.Recent.Average(x => x.Seconds) is var avg and > 0) return avg;
        if (record is { Total: > 0 }) return record.AverageSeconds;
        var limit = Math.Max(0, mission.TimeLimitSeconds);
        var used = mission.Goal.ScoresTime() && mission.Gold > 0 ? Math.Max(30, limit - MissionScore.SecondsLeftFor(mission.Gold)) : limit;
        return used + GatherOverheadSeconds;
    }

    /// <summary>Seconds around a gatherer's mission: flying to its area, and reporting.</summary>
    public const double GatherOverheadSeconds = 40;

    /// <summary>How many crafts of each step make what the objective asks for, in crafting order (steps in between first).</summary>
    public static int[] Crafts(CosmicMission mission)
    {
        var crafts = new int[mission.Steps.Count];
        var need = new Dictionary<uint, int>();
        foreach (var t in mission.Targets) need[t.ItemId] = need.GetValueOrDefault(t.ItemId) + Math.Max(1, t.Count);
        // Last step first: what it needs of an earlier step's result adds to that step's count.
        for (var i = crafts.Length - 1; i >= 0; i--)
        {
            var step = mission.Steps[i];
            var wanted = need.GetValueOrDefault(step.ItemId);
            if (wanted <= 0) continue;
            crafts[i] = (wanted + Math.Max(1, step.Yield) - 1) / Math.Max(1, step.Yield);
            need[step.IngredientId] = need.GetValueOrDefault(step.IngredientId) + crafts[i] * step.IngredientAmount;
        }
        return crafts;
    }

    /// <summary>
    /// The Stellar Steady Hand charges a judgement may count on. A Tool Mastery craft is repeated, and a later craft gets
    /// only what the earlier ones left (a score target's refill isn't certain), so it's judged with none.
    /// </summary>
    public static int JudgedSteadyHand(CosmicMission mission)
        => mission.Action != StellarAction.SteadyHand || mission.Mastery ? 0 : mission.ActionCharges;

    /// <summary>
    /// Once the parts have their required quality, divide the remaining Stellar Steady Hand charges evenly among
    /// the final crafts. Judge only the share every craft can rely on, leaving odd charges for the live split.
    /// </summary>
    /// <param name="charges">The charges remaining after the parts.</param>
    public static int[] SteadyHandPerCraft(CosmicMission mission, int charges)
    {
        var crafts = Crafts(mission);
        var final = FinalSteps(mission);
        var finalCrafts = Enumerable.Range(0, crafts.Length).Where(i => final[i]).Sum(i => crafts[i]);
        var share = finalCrafts <= 0 ? 0 : Math.Max(0, charges) / finalCrafts;
        return Enumerable.Range(0, crafts.Length).Select(i => final[i] ? share : 0).ToArray();
    }

    /// <summary>
    /// Which steps make the item the objective counts (the rest are parts made first). While crafting, the final steps
    /// share the Steady Hand charges with <see cref="Core.Logic.Crafting.SteadyHandSplit"/>, odd ones included.
    /// </summary>
    public static bool[] FinalSteps(CosmicMission mission)
        => mission.Steps.Select(s => mission.Targets.Any(t => t.ItemId == s.ItemId)).ToArray();

    private const int UnknownActions = 20;

    /// <summary>Only a known untimed mission has unlimited time. A resumed run never saw the mission start.</summary>
    internal static (double? Seconds, string Source) CraftClock(int timeLimit, bool resumed, double? game, double? local)
        => timeLimit == 0 ? (double.MaxValue, "untimed")
            : StellarGathering.PickSecondsLeft(game, resumed ? null : local, !resumed);

    /// <summary>An optional attempt for gold needs the usual minute and room to finish the whole queue.</summary>
    internal static bool CanRepeat(double? remaining, IEnumerable<(int Crafts, int? Actions)> jobs,
        double perAction, double between)
    {
        if (remaining is not > 60) return false;
        var batch = jobs.ToArray();
        return batch.Length > 0 && batch.All(j => j.Crafts > 0 && j.Actions > 0)
            && SecondsForRecipe(remaining, batch, perAction, between) > 0;
    }

    /// <summary>
    /// Set aside the report and the rest of the queue. The worker separately allows for repeats of the current
    /// recipe, whose rotation can be quite different. A resumed mission may lack the board's estimates.
    /// </summary>
    internal static double? SecondsForRecipe(double? remaining, IEnumerable<(int Crafts, int? Actions)> later,
        double perAction, double between)
    {
        if (remaining is not { } seconds) return null;
        seconds -= StellarGathering.ReportMarginSeconds;
        foreach (var (crafts, actions) in later)
            seconds -= crafts * ((actions ?? UnknownActions) * Math.Max(3, perAction) + Math.Max(0, between));
        return Math.Max(0, seconds);
    }

    /// <summary>Rough length of a craft mission: every craft's steps at 3 s, 4 s around each craft, 20 s to take it and report it.</summary>
    public static double CraftSeconds(CosmicMission mission, IReadOnlyList<int> stepsPerCraft)
    {
        var crafts = Crafts(mission);
        double seconds = 20;
        for (var i = 0; i < crafts.Length; i++)
            seconds += crafts[i] * ((i < stepsPerCraft.Count ? stepsPerCraft[i] : UnknownActions) * 3.0 + 4);
        return seconds;
    }
}
