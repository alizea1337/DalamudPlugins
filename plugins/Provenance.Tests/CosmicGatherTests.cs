using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Gathering;
using Provenance.Modules.Cosmic.Logic;
using Xunit;

namespace Provenance.Tests;

/// <summary>Miners' and botanists' own stellar missions: what they score, the planner's mission-score mode, the estimate, learning.</summary>
public class CosmicGatherTests
{
    internal static CosmicMission Gatherer(uint id, GatherGoal goal, int bronze = 650, int silver = 850, int gold = 1050, uint classJob = 16, int credits = 30,
        int timeLimit = 600, uint marker = 4)
    {
        var text = goal switch
        {
            GatherGoal.LimitedPoints => 103u, GatherGoal.TimeAttack => 104u, GatherGoal.Items => 105u, GatherGoal.Chains => 106u,
            GatherGoal.Boons => 107u, GatherGoal.ChainsAndBoons => 108u, GatherGoal.Collectables => 109u, GatherGoal.CollectablesAndItems => 111u,
            GatherGoal.Reduction => 110u, GatherGoal.ToolMastery => 312u, GatherGoal.Critical => 139u, _ => 0u,
        };
        var objective = new MissionObjective(text, goal, 1, bronze, marker, new MissionMarker(-475, 135, 120), Array.Empty<MissionTarget>(),
            Array.Empty<uint>(), StellarAction.None, 0);
        return new CosmicMission(id, "Mission " + id, Planet.SinusArdorum, classJob, 0, MissionRank.B, MissionKind.None, timeLimit, silver, gold,
            Array.Empty<MissionStep>(), 0, 0, Array.Empty<MissionTarget>(), StellarAction.None, 0, new MissionReward(credits, 10, 0),
            Marker: objective.Marker, Objectives: new[] { objective });
    }

    private static readonly Dictionary<GatherAction, int> SolidOnly = new() { [GatherAction.SolidAge] = 300 };
    private static readonly Dictionary<GatherAction, int> SolidAndWise = new() { [GatherAction.SolidAge] = 300, [GatherAction.Wise] = 0 };
    private static readonly Dictionary<GatherAction, int> Gifts = new() { [GatherAction.Gift1] = 50, [GatherAction.Gift2] = 100 };

    // ------------------------------------------------------------------ kinds

    [Theory]
    [InlineData(103u, GatherGoal.LimitedPoints, true)]
    [InlineData(104u, GatherGoal.TimeAttack, true)]
    [InlineData(105u, GatherGoal.Items, true)]
    [InlineData(106u, GatherGoal.Chains, true)]
    [InlineData(107u, GatherGoal.Boons, true)]
    [InlineData(108u, GatherGoal.ChainsAndBoons, true)]
    [InlineData(109u, GatherGoal.Collectables, true)]
    [InlineData(111u, GatherGoal.CollectablesAndItems, true)]
    [InlineData(110u, GatherGoal.Reduction, true)]
    [InlineData(112u, GatherGoal.Reduction, true)]
    [InlineData(312u, GatherGoal.ToolMastery, true)]
    [InlineData(314u, GatherGoal.ToolMastery, true)]
    [InlineData(139u, GatherGoal.Critical, false)]
    [InlineData(144u, GatherGoal.Critical, false)]
    [InlineData(141u, GatherGoal.Critical, false)]
    [InlineData(113u, GatherGoal.FishVariety, false)]
    [InlineData(122u, GatherGoal.FishCollectables, false)]
    [InlineData(316u, GatherGoal.FishToolMastery, false)]
    [InlineData(123u, GatherGoal.TwoClass, false)]
    [InlineData(138u, GatherGoal.TwoClass, false)]
    [InlineData(99u, GatherGoal.None, false)]
    [InlineData(0u, GatherGoal.None, false)]
    public void Mission_text_rows_say_what_is_scored(uint text, GatherGoal goal, bool supported)
    {
        Assert.Equal(goal, GatherGoals.FromText(text));
        Assert.Equal(supported, goal.Supported());
        if (!supported && goal is not GatherGoal.TwoClass && !goal.FisherSupported()) Assert.False(string.IsNullOrEmpty(goal.SkipReason()));
    }

    [Fact]
    public void A_crafting_mission_has_no_gather_goal()
    {
        var craft = CosmicPickerTestsAccess.Craft(1);
        Assert.Equal(GatherGoal.None, craft.Goal);
        Assert.False(craft.IsGatherMission);
        var chains = Gatherer(2, GatherGoal.Chains);
        Assert.True(chains.IsGatherMission);
        Assert.Equal(650, chains.Bronze);
        Assert.Equal(4u, chains.MapMarker);
        Assert.False(Gatherer(3, GatherGoal.Reduction).IsGatherMission);
        Assert.False(Gatherer(4, GatherGoal.Chains, classJob: 18).IsGatherMission);
    }

    // ------------------------------------------------------------------ score

    [Fact]
    public void Chain_hits_score_50_50_50_150_then_200()
    {
        Assert.Equal(new[] { 50, 50, 50, 150, 200, 200, 200, 200, 200, 200 }, Enumerable.Range(1, 10).Select(MissionScore.ChainHitPoints));
        Assert.Equal(0, MissionScore.ChainHitPoints(0));
        Assert.Equal(300, MissionScore.ChainPoints(4));
        Assert.Equal(1100, MissionScore.ChainPoints(8));
        Assert.Equal(1500, MissionScore.ChainPoints(10));
        Assert.Equal(600, MissionScore.BoonScore(3));
    }

    [Fact]
    public void Time_attack_scores_ten_a_second_left()
    {
        Assert.Equal(5020, MissionScore.TimeAttackScore(502));
        Assert.Equal(0, MissionScore.TimeAttackScore(-3));
        Assert.Equal(502, MissionScore.SecondsLeftFor(5020));
        Assert.Equal(503, MissionScore.SecondsLeftFor(5021));
    }

    [Theory]
    [InlineData(1100, 650, 850, 1050, Tier.Gold)]
    [InlineData(900, 650, 850, 1050, Tier.Silver)]
    [InlineData(700, 650, 850, 1050, Tier.Bronze)]
    [InlineData(600, 650, 850, 1050, Tier.None)]
    [InlineData(10, 0, 1550, 1700, Tier.Bronze)]     // bronze by the items: any score is taken as bronze
    [InlineData(0, 0, 1550, 1700, Tier.None)]
    [InlineData(9000, 2250, 0, 0, Tier.Bronze)]      // Tool Mastery: no gold or silver score
    public void A_score_comes_to_a_tier(int score, int bronze, int silver, int gold, Tier tier)
        => Assert.Equal(tier, MissionScore.TierOf(score, bronze, silver, gold));

    // ------------------------------------------------------------------ planner

    private static ScoreNodeState Node(GatherGoal goal, int gp, IReadOnlyDictionary<GatherAction, int> learned, int integrity = 4, int boon = 0,
        int chain = 0, bool reach = false) => new()
    {
        Goal = goal, Integrity = integrity, MaxIntegrity = 4, Gp = gp, MaxGp = 1000, BoonChance = boon, Chain = chain,
        GreaterReachOnMission = reach, Learned = learned,
    };

    [Fact]
    public void Chains_without_gp_are_just_the_attempts()
    {
        var plan = MissionScorePlanner.Plan(Node(GatherGoal.Chains, 0, SolidOnly));
        Assert.Equal(300, plan.Points, 6);
        Assert.Equal(4, plan.Hits, 6);
        Assert.Equal(0, plan.SolidReasons);
    }

    [Fact]
    public void Chains_buy_attempts_with_solid_reason()
    {
        var plan = MissionScorePlanner.Plan(Node(GatherGoal.Chains, 650, SolidOnly));
        Assert.Equal(2, plan.SolidReasons);
        Assert.Equal(600, plan.GpCost);
        Assert.Equal(MissionScore.ChainPoints(6), plan.Points, 6);
        Assert.Equal(new[] { GatherAction.SolidAge, GatherAction.SolidAge }, plan.Uses);

        // Wise to the World on half the Solid Reasons: 6, 7 or 8 gathers (1 in 4, 2 in 4, 1 in 4).
        var wise = MissionScorePlanner.Plan(Node(GatherGoal.Chains, 650, SolidAndWise));
        Assert.Equal(0.25 * 700 + 0.5 * 900 + 0.25 * 1100, wise.Points, 6);
        Assert.Equal(7, wise.Hits, 6);
    }

    [Fact]
    public void Solid_reason_waits_for_the_last_attempt()
    {
        Assert.Equal(GatherAction.Gather, MissionScorePlanner.Next(Node(GatherGoal.Chains, 650, SolidOnly)));
        Assert.Equal(GatherAction.Gather, MissionScorePlanner.Next(Node(GatherGoal.Chains, 650, SolidOnly, integrity: 2, chain: 2)));
        Assert.Equal(GatherAction.SolidAge, MissionScorePlanner.Next(Node(GatherGoal.Chains, 650, SolidOnly, integrity: 1, chain: 3)));
        // Nothing to pay with: gather.
        Assert.Equal(GatherAction.Gather, MissionScorePlanner.Next(Node(GatherGoal.Chains, 200, SolidOnly, integrity: 1, chain: 3)));
        // A proc on and an attempt to give back: Wise to the World first.
        Assert.Equal(GatherAction.Wise, MissionScorePlanner.Next(Node(GatherGoal.Chains, 650, SolidAndWise, integrity: 2, chain: 3) with { Eureka = true }));
    }

    [Fact]
    public void Greater_reach_lights_up_on_every_fourth_chain()
    {
        Assert.True(MissionScorePlanner.GreaterReachUsable(4, 1, false));
        Assert.True(MissionScorePlanner.GreaterReachUsable(16, 2, false));
        Assert.False(MissionScorePlanner.GreaterReachUsable(5, 1, false));
        Assert.False(MissionScorePlanner.GreaterReachUsable(20, 1, false));
        Assert.False(MissionScorePlanner.GreaterReachUsable(4, 0, false));
        Assert.False(MissionScorePlanner.GreaterReachUsable(8, 2, true));
        Assert.True(MissionScorePlanner.GreaterReachWorthIt(1, 4, 900, 1000));
        Assert.True(MissionScorePlanner.GreaterReachWorthIt(4, 4, 500, 1000));
        Assert.False(MissionScorePlanner.GreaterReachWorthIt(4, 4, 950, 1000));

        var lit = Node(GatherGoal.Chains, 0, SolidOnly, integrity: 1, chain: 4, reach: true) with { GreaterReachReady = true };
        Assert.Equal(GatherAction.GreaterReach, MissionScorePlanner.Next(lit));
        Assert.Equal(GatherAction.Gather, MissionScorePlanner.Next(lit with { Chain = 5 }));
    }

    [Fact]
    public void One_solid_reason_keeps_the_point_open_for_greater_reach()
    {
        // 4 attempts: the 4th gather would close the point; one Solid Reason before it leaves one attempt for Greater
        // Reach at chain 4, which gives back 3 (up to 4) and 200 GP: 8 gathers.
        var plan = MissionScorePlanner.Plan(Node(GatherGoal.Chains, 300, SolidOnly, reach: true));
        Assert.Equal(1, plan.SolidReasons);
        Assert.Equal(8, plan.Hits, 6);
        Assert.Equal(1100, plan.Points, 6);
        Assert.Equal(200, plan.GpBack, 6);
        Assert.Equal(300, MissionScorePlanner.Plan(Node(GatherGoal.Chains, 0, SolidOnly, reach: true)).Points, 6);
    }

    [Fact]
    public void Boons_take_both_gifts_strongest_first()
    {
        var plan = MissionScorePlanner.Plan(Node(GatherGoal.Boons, 150, Gifts, boon: 30));
        Assert.True(plan.Gift1);
        Assert.True(plan.Gift2);
        Assert.Equal(4 * 0.7 * 200, plan.Points, 6);
        Assert.Equal(GatherAction.Gift2, MissionScorePlanner.Next(Node(GatherGoal.Boons, 150, Gifts, boon: 30)));
        var afterGift2 = Node(GatherGoal.Boons, 50, Gifts, boon: 60) with { Active = new HashSet<GatherAction> { GatherAction.Gift2 } };
        Assert.Equal(GatherAction.Gift1, MissionScorePlanner.Next(afterGift2));
        var both = afterGift2 with { Gp = 0, BoonChance = 70, Active = new HashSet<GatherAction> { GatherAction.Gift1, GatherAction.Gift2 } };
        Assert.Equal(GatherAction.Gather, MissionScorePlanner.Next(both));
        // Only enough for one: the bigger one.
        Assert.True(MissionScorePlanner.Plan(Node(GatherGoal.Boons, 100, Gifts, boon: 30)).Gift2);
        // A sure boon needs nothing.
        Assert.Equal(GatherAction.Gather, MissionScorePlanner.Next(Node(GatherGoal.Boons, 150, Gifts, boon: 100)));
    }

    [Fact]
    public void Chains_and_boons_weigh_attempts_against_gifts()
    {
        var learned = new Dictionary<GatherAction, int> { [GatherAction.SolidAge] = 300, [GatherAction.Gift1] = 50, [GatherAction.Gift2] = 100 };
        // 400 GP: Solid Reason and Gift II (5 gathers at 60%) beats both Gifts (4 at 70%) and Solid Reason with Gift I.
        var plan = MissionScorePlanner.Plan(Node(GatherGoal.ChainsAndBoons, 400, learned, boon: 30));
        Assert.Equal(1, plan.SolidReasons);
        Assert.True(plan.Gift2);
        Assert.False(plan.Gift1);
        Assert.Equal(MissionScore.ChainPoints(5) + 5 * 0.6 * 200, plan.Points, 6);
    }

    [Fact]
    public void Item_kinds_go_to_the_yield_planner_spending_freely()
    {
        var input = MissionScorePlanner.ForItems(new GatherSolverInput { RegularNode = true, SpendGpOnBestNodesOnly = true, Gp = 500 });
        Assert.False(input.RegularNode);
        Assert.False(input.SpendGpOnBestNodesOnly);
        Assert.Equal(500, input.Gp);
        Assert.Equal(GatherAction.Gather, MissionScorePlanner.Next(Node(GatherGoal.Items, 500, SolidOnly)));
    }

    // ------------------------------------------------------------------ estimate

    private static ScoreEstimateInput Estimate(GatherGoal goal, IReadOnlyDictionary<GatherAction, int>? learned = null, int gp = 0, int boon = 0) => new()
    {
        Goal = goal, TimeLimitSeconds = 600, StartGp = gp, MaxGp = 1000, GpPerSecond = 0, Attempts = 4, BoonChance = boon,
        Learned = learned ?? new Dictionary<GatherAction, int>(), TravelSeconds = 15, SecondsPerAction = 2.5, SecondsPerVisit = 4,
    };

    [Fact]
    public void A_chain_mission_adds_up_point_after_point()
    {
        // 29 s a point (15 travel, 4 around it, 4 gathers at 2.5): 20 points fit, the 21st gets 1 s of its 10.
        var e = MissionScore.Estimate(Estimate(GatherGoal.Chains));
        Assert.Equal(21, e.Visits);
        Assert.Equal(20 * 300 + 30, e.Score, 6);
        Assert.Equal(600, e.Seconds, 6);

        var limited = MissionScore.Estimate(Estimate(GatherGoal.Chains) with { MaxVisits = 8 });
        Assert.Equal(8, limited.Visits);
        Assert.Equal(2400, limited.Score, 6);
    }

    [Fact]
    public void Gp_coming_back_pays_for_more_attempts()
    {
        var without = MissionScore.Estimate(Estimate(GatherGoal.Chains, SolidOnly, gp: 1000) with { MaxVisits = 4 });
        // 1,000 GP: three Solid Reasons on the first point (7 gathers), nothing after.
        Assert.Equal(MissionScore.ChainPoints(7) + 3 * 300, without.Score, 6);
        Assert.Equal(3, without.FirstVisit.SolidReasons);
        var regen = MissionScore.Estimate(Estimate(GatherGoal.Chains, SolidOnly, gp: 1000) with { MaxVisits = 4, GpPerSecond = 10 });
        Assert.True(regen.Score > without.Score);
    }

    [Fact]
    public void A_boon_mission_expects_its_chance_in_boons()
    {
        var e = MissionScore.Estimate(Estimate(GatherGoal.Boons, boon: 40) with { MaxVisits = 5 });
        Assert.Equal(5 * 4 * 0.4 * 200, e.Score, 6);
    }

    [Fact]
    public void Gold_needs_a_margin_over_the_estimate()
    {
        var m = Gatherer(1, GatherGoal.Chains);
        ScoreEstimate E(double score) => new(score, 10, 600, ScoreNodePlan.Nothing);
        Assert.True(MissionScore.CanReachGold(m, E(1300)));
        Assert.False(MissionScore.CanReachGold(m, E(1150)));
        Assert.True(MissionScore.CanReachGold(m, E(1150), margin: 0.05));
        Assert.Equal(Tier.Gold, MissionScore.EstimatedTier(m, E(1300)));
        Assert.Equal(Tier.Silver, MissionScore.EstimatedTier(m, E(1150)));
        Assert.Equal(Tier.None, MissionScore.EstimatedTier(m, E(500)));
        Assert.False(MissionScore.CanReachGold(Gatherer(2, GatherGoal.Chains, gold: 0), E(99999)));
    }

    // ------------------------------------------------------------------ learning and judging

    [Fact]
    public void Untried_item_missions_are_tried_once()
    {
        var m = Gatherer(1, GatherGoal.Items, bronze: 0, silver: 1550, gold: 1700);
        var j = CosmicPicker.JudgeGatherer(m, null, null);
        Assert.Equal(Tier.Gold, j.Tier);
        Assert.Equal(Basis.Estimated, j.Basis);
        Assert.Equal(600 + CosmicPicker.GatherOverheadSeconds, j.Seconds, 6);
        Assert.True(new MissionRecord().Untried);
    }

    [Fact]
    public void Missing_gold_twice_drops_a_mission_down()
    {
        var m = Gatherer(1, GatherGoal.Collectables);
        var r = new MissionRecord();
        r.AddGatherRun(Tier.Silver, 900, 610);
        Assert.False(r.Untried);
        Assert.False(r.MissesGold);
        var once = CosmicPicker.JudgeGatherer(m, r, null);
        Assert.Equal(Tier.Gold, once.Tier);
        Assert.Equal(610, once.Seconds, 6);

        r.AddGatherRun(Tier.Bronze, 700, 590);
        Assert.True(r.MissesGold);
        Assert.Equal(2, r.GoldMisses);
        var twice = CosmicPicker.JudgeGatherer(m, r, null);
        Assert.Equal(Tier.Silver, twice.Tier);
        Assert.Equal(Basis.Learned, twice.Basis);
        Assert.Equal(900, r.BestScore);

        // Gold again and again: the old misses age out of the latest runs.
        for (var i = 0; i < MissionRecord.RecentLimit; i++) r.AddGatherRun(Tier.Gold, 1100, 600);
        Assert.Equal(MissionRecord.RecentLimit, r.Recent.Count);
        Assert.False(r.MissesGold);
        Assert.Equal(2, r.GoldMisses);
        var back = CosmicPicker.JudgeGatherer(m, r, null);
        Assert.Equal(Tier.Gold, back.Tier);
        Assert.Equal(Basis.Learned, back.Basis);
    }

    [Fact]
    public void Abandoned_twice_is_skipped()
    {
        var r = new MissionRecord();
        r.AddGatherRun(Tier.None, 100, 600);
        r.AddGatherRun(Tier.None, 200, 600);
        var j = CosmicPicker.JudgeGatherer(Gatherer(1, GatherGoal.Items), r, null);
        Assert.Equal(Tier.None, j.Tier);
        Assert.StartsWith("Didn't reach bronze", j.Reason);
    }

    [Fact]
    public void Chain_and_boon_missions_go_by_the_estimate_until_runs_say_otherwise()
    {
        var m = Gatherer(1, GatherGoal.Chains);
        var good = new ScoreEstimate(2000, 20, 600, ScoreNodePlan.Nothing);
        var poor = new ScoreEstimate(1000, 20, 600, ScoreNodePlan.Nothing);
        Assert.Equal(Tier.Gold, CosmicPicker.JudgeGatherer(m, null, good).Tier);
        Assert.Equal(Tier.Silver, CosmicPicker.JudgeGatherer(m, null, poor).Tier);
        Assert.Equal(Tier.None, CosmicPicker.JudgeGatherer(m, null, null).Tier);

        var golded = new MissionRecord();
        golded.AddGatherRun(Tier.Gold, 1200, 600);
        Assert.Equal((Tier.Gold, Basis.Learned), (CosmicPicker.JudgeGatherer(m, golded, poor).Tier, CosmicPicker.JudgeGatherer(m, golded, poor).Basis));

        var missed = new MissionRecord();
        missed.AddGatherRun(Tier.Silver, 900, 600);
        missed.AddGatherRun(Tier.Silver, 950, 600);
        Assert.Equal(Tier.Silver, CosmicPicker.JudgeGatherer(m, missed, good).Tier);
    }

    [Fact]
    public void A_mission_that_missed_gold_at_silver_is_tried_again_an_hour_after_the_last_miss()
    {
        var missedAt = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
        var missed = new MissionRecord();
        missed.AddGatherRun(Tier.Silver, 900, 600, missedAt);
        missed.AddGatherRun(Tier.Bronze, 700, 600, missedAt);
        var chain = Gatherer(1, GatherGoal.Chains);
        var good = new ScoreEstimate(2000, 20, 600, ScoreNodePlan.Nothing);

        // Within the hour the misses stand.
        Assert.Equal((Tier.Silver, Basis.Learned), Verdict(CosmicPicker.JudgeGatherer(chain, missed, good, now: missedAt.AddMinutes(30))));
        // An hour on, a chain goes by the estimate again (better gear, or another character)...
        Assert.Equal((Tier.Gold, Basis.Estimated), Verdict(CosmicPicker.JudgeGatherer(chain, missed, good, now: missedAt.AddHours(1))));
        // ...and a kind with no estimate gets one more try.
        Assert.Equal((Tier.Gold, Basis.Estimated), Verdict(CosmicPicker.JudgeGatherer(Gatherer(2, GatherGoal.Items), missed, null, now: missedAt.AddHours(1))));

        static (Tier, Basis) Verdict(Judgement j) => (j.Tier, j.Basis);
    }

    [Fact]
    public void Kinds_left_out_are_skipped_with_their_reason()
    {
        var j = CosmicPicker.JudgeGatherer(Gatherer(1, GatherGoal.Critical), null, null);
        Assert.Equal(Tier.None, j.Tier);
        Assert.Equal(GatherGoal.Critical.SkipReason(), j.Reason);
        Assert.Equal(Tier.None, CosmicPicker.JudgeGatherer(Gatherer(2, GatherGoal.Reduction), null, null).Tier);
        Assert.Equal(Tier.None, CosmicPicker.JudgeGatherer(Gatherer(3, GatherGoal.ToolMastery), null, null).Tier);
    }

    [Fact]
    public void A_time_attack_is_reckoned_as_long_as_gold_allows()
    {
        var m = Gatherer(1, GatherGoal.TimeAttack, bronze: 0, silver: 4920, gold: 5020);
        Assert.Equal(600 - 502 + CosmicPicker.GatherOverheadSeconds, CosmicPicker.GatherSeconds(m, null), 6);
    }

    [Fact]
    public void Rank_puts_a_mission_that_misses_gold_below_the_ones_that_reach_it()
    {
        var steady = Gatherer(1, GatherGoal.Items, credits: 20);
        var flaky = Gatherer(2, GatherGoal.Items, credits: 40);
        var records = new Dictionary<uint, MissionRecord> { [2] = new() };
        records[2].AddGatherRun(Tier.Silver, 1600, 600);
        records[2].AddGatherRun(Tier.Silver, 1600, 600);
        var r = CosmicPicker.Rank(new[] { flaky, steady }, m => CosmicPicker.JudgeGatherer(m, records.GetValueOrDefault(m.Id), null),
            id => records.GetValueOrDefault(id));
        Assert.Equal(1u, r.Best!.Mission.Id);
        Assert.Contains(r.Skipped, s => s.Mission.Id == 2 && s.Reason.StartsWith("Only silver"));
    }

    // ------------------------------------------------------------------ node order

    [Fact]
    public void The_order_is_the_shortest_path_through_every_point()
    {
        var random = new Random(7);
        for (var round = 0; round < 25; round++)
        {
            var n = 2 + round % 6;
            var points = Enumerable.Range(0, n).Select(_ => new Vector3(random.Next(-200, 200), random.Next(0, 40), random.Next(-200, 200))).ToList();
            var start = new Vector3(random.Next(-200, 200), 10, random.Next(-200, 200));
            var order = NodeTour.Order(start, points);
            Assert.Equal(Enumerable.Range(0, n), order.OrderBy(i => i));
            var best = Permutations(Enumerable.Range(0, n).ToList()).Min(p => NodeTour.Length(start, points, p));
            Assert.Equal(best, NodeTour.Length(start, points, order), 2);
        }
    }

    [Fact]
    public void Used_up_points_are_left_out()
    {
        var points = new[] { new Vector3(10, 0, 0), new Vector3(20, 0, 0), new Vector3(30, 0, 0), new Vector3(40, 0, 0) };
        Assert.Equal(new[] { 0, 2, 3 }, NodeTour.Order(Vector3.Zero, points, new HashSet<int> { 1 }));
        Assert.Equal(new[] { 3, 2, 1, 0 }, NodeTour.Order(new Vector3(50, 0, 0), points));
        Assert.Empty(NodeTour.Order(Vector3.Zero, points, new[] { 0, 1, 2, 3 }));
    }

    [Fact]
    public void Many_points_get_a_short_order_too()
    {
        var random = new Random(11);
        var points = Enumerable.Range(0, 16).Select(_ => new Vector3(random.Next(-300, 300), 0, random.Next(-300, 300))).ToList();
        var order = NodeTour.Order(Vector3.Zero, points);
        Assert.Equal(Enumerable.Range(0, 16), order.OrderBy(i => i));
        // No worse than going to the nearest point each time.
        var at = Vector3.Zero;
        var left = Enumerable.Range(0, 16).ToList();
        var greedy = new List<int>();
        while (left.Count > 0)
        {
            var next = left.MinBy(i => Vector3.Distance(at, points[i]));
            greedy.Add(next);
            left.Remove(next);
            at = points[next];
        }
        Assert.True(NodeTour.Length(Vector3.Zero, points, order) <= NodeTour.Length(Vector3.Zero, points, greedy) + 1e-3f);

        // On a line, the order is the line.
        var line = Enumerable.Range(0, 14).Select(i => new Vector3((i * 5 % 14) * 10, 0, 0)).ToList();
        var along = NodeTour.Order(new Vector3(-10, 0, 0), line);
        Assert.Equal(line.Select(p => p.X).OrderBy(x => x), along.Select(i => line[i].X));
    }

    [Fact]
    public void Hop_seconds_come_from_the_round_through_the_points()
    {
        var square = new[] { new Vector3(0, 0, 0), new Vector3(100, 0, 0), new Vector3(100, 0, 100), new Vector3(0, 0, 100) };
        Assert.Equal(400.0 / 4 / 20 + 4, NodeTour.HopSeconds(square), 3);
        Assert.Equal(4, NodeTour.HopSeconds(new[] { Vector3.Zero }), 6);
    }

    private static IEnumerable<List<int>> Permutations(List<int> items)
    {
        if (items.Count <= 1) { yield return new List<int>(items); yield break; }
        for (var i = 0; i < items.Count; i++)
        {
            var rest = items.Where((_, k) => k != i).ToList();
            foreach (var p in Permutations(rest)) yield return new List<int> { items[i] }.Concat(p).ToList();
        }
    }
}

/// <summary>A plain crafting mission, as the picker tests build them.</summary>
internal static class CosmicPickerTestsAccess
{
    public static CosmicMission Craft(uint id)
        => new(id, "Mission " + id, Planet.SinusArdorum, 8, 0, MissionRank.A, MissionKind.None, 0, 700, 1500,
            new[] { new MissionStep(100 + id, 200 + id, 48233, 1, 1) }, 48233, 5, new[] { new MissionTarget(200 + id, 1) },
            StellarAction.None, 0, new MissionReward(10, 10, 0),
            Objectives: new[] { new MissionObjective(99, GatherGoal.None, 1, 0, 0, null, Array.Empty<MissionTarget>(), Array.Empty<uint>(), StellarAction.None, 0) });
}

/// <summary>The shipped cosmicroutes.json.</summary>
public class CosmicRoutesShippedTests
{
    private static readonly Lazy<CosmicRouteTable> Table = new(() =>
    {
        using var stream = File.OpenRead(RoutesJson());
        return CosmicRouteTable.Parse(stream);
    });

    private static readonly uint[] PlanetTerritories = { 1237, 1291, 1310, 1319 };

    [Fact]
    public void Every_area_has_its_gathering_points()
    {
        var t = Table.Value;
        Assert.Equal(116, t.Routes.Count);
        foreach (var r in t.Routes)
        {
            Assert.Contains(r.Territory, PlanetTerritories);
            Assert.True(r.ClassJob is 16 or 17, $"route {r.Marker}: job {r.ClassJob}");
            Assert.InRange(r.Nodes.Count, 1, NodeTour.ExactLimit);
            Assert.Equal(r.Nodes.Count, r.Nodes.Select(n => n.Id).Distinct().Count());
            foreach (var n in r.Nodes)
            {
                Assert.True(n.Id > 0);
                Assert.InRange(n.Position.X, -1024f, 1024f);
                Assert.InRange(n.Position.Z, -1024f, 1024f);
                Assert.True(Vector3.Distance(n.Position, n.Landing) <= 15, $"route {r.Marker} point {n.Id}: landing {Vector3.Distance(n.Position, n.Landing):F1} away");
            }
        }
        // Map marker 1 (Sinus Ardorum's Cosmoor, miners): eight points.
        var first = t.Route(1)!;
        Assert.Equal(1237u, first.Territory);
        Assert.Equal(16u, first.ClassJob);
        Assert.Equal(8, first.Nodes.Count);
        Assert.Null(t.Route(0));
    }

    [Fact]
    public void Every_supported_area_has_a_route_or_is_listed_missing()
    {
        var t = Table.Value;
        Assert.DoesNotContain(t.Missing, m => t.Route(m) != null);
        // Built against the game data of 7.4: every map marker of a supported miner or botanist mission has a route.
        Assert.Empty(t.Missing);
        Assert.False(string.IsNullOrEmpty(t.Generated));
    }

    [Fact]
    public void Fishers_spots_belong_to_their_map_markers()
    {
        var t = Table.Value;
        Assert.Equal(36, t.Fishing.Count);
        foreach (var a in t.Fishing)
        {
            Assert.Contains(a.Territory, PlanetTerritories);
            Assert.NotEmpty(a.Markers);
            Assert.NotEmpty(a.Stands);
            foreach (var s in a.Stands) Assert.True(Vector3.Distance(s.Position, s.Facing) < 10);
        }
        var spot = t.FishingAt(29)!;
        Assert.Equal(1237u, spot.Territory);
        Assert.Equal(11, spot.Stands.Count);
        Assert.Null(t.FishingAt(1));
    }

    [Fact]
    public void Hop_times_on_the_shipped_routes_are_sensible()
    {
        foreach (var r in Table.Value.Routes)
        {
            var hop = NodeTour.HopSeconds(r.Nodes.Select(n => n.Position).ToList());
            Assert.InRange(hop, 4, 30);
        }
    }

    private static string RoutesJson()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            foreach (var path in new[] { Path.Combine(dir.FullName, "Provenance", "Resources", "cosmicroutes.json"), Path.Combine(dir.FullName, "plugins", "Provenance", "Resources", "cosmicroutes.json") })
                if (File.Exists(path)) return path;
        throw new FileNotFoundException("Provenance/Resources/cosmicroutes.json wasn't found above " + AppContext.BaseDirectory);
    }
}
