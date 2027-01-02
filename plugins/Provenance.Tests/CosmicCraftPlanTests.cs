using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Crafting;
using Provenance.Modules.Cosmic.Logic;
using Xunit;

namespace Provenance.Tests;

public class CosmicCraftPlanTests
{
    private static CosmicMission Chain(uint id, StellarAction action, int charges,
        uint partRecipe, uint partItem, uint finalRecipe, uint finalItem, int count = 1)
        => new(id, "Mission " + id, Planet.Auxesia, 8, 0, MissionRank.EXPlus, MissionKind.None, 0, 1000, 1080,
            [new(partRecipe, partItem, 48233, 1, 1), new(finalRecipe, finalItem, partItem, 1, 1)], 48233, count,
            [new(finalItem, count)], action, charges, new MissionReward(20, 10, 0));

    private static RecipeInfo Recipe(MissionStep step, int minimum)
        => new(step.RecipeId, step.ItemId, Job.Carpenter, 100, 0, 1, false,
            [new Ingredient(step.IngredientId, step.IngredientAmount)], RequiredQuality: minimum);

    // A replayable Normal plan with the requested length and yield. The first touch earns
    // exactly BaseQuality, then Observe fills the remaining steps before the synthesis.
    private static RaphaelSolution Rotation(int quality, int maximum, int actions = 20)
    {
        var moves = new uint[actions];
        System.Array.Fill(moves, RaphaelSim.Id(SimAction.Observe));
        moves[0] = RaphaelSim.Id(SimAction.BasicTouch);
        moves[^1] = RaphaelSim.Id(SimAction.BasicSynthesis);
        return new(moves, quality, maximum, 0, new(791, 60, 300, maximum, 300, System.Math.Max(1, quality), 100));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void The_same_mission_is_rejudged_when_either_expert_switch_is_turned_off(bool react, bool allow)
    {
        var mission = Chain(586, StellarAction.MaterialMiracle, 1, 37005, 48753, 37006, 48842);
        var frozen = new System.Collections.Generic.Dictionary<string, Judgement>();
        Judgement Ranking(CosmicCraftPolicy policy)
        {
            var key = policy.RankingKey("same board and gear");
            if (frozen.TryGetValue(key, out var previous)) return previous;
            return frozen[key] = CosmicCraftPlan.Judge(mission, null, _ => 1523,
                s => Recipe(s, s.RecipeId == 37005 ? 23000 : 0) with { Expert = true },
                (r, _) => r.RecipeId == 37005 ? Rotation(17305, 23000) : Rotation(32300, 32300),
                policy)!;
        }

        Assert.Equal(Tier.Silver, Ranking(new(true, true)).Tier);
        Assert.Equal(Tier.None, Ranking(new(react, allow)).Tier);
        Assert.Equal(Tier.Silver, Ranking(new(true, true)).Tier);
    }

    [Fact]
    public void Turning_adaptation_off_ignores_past_Miracle_gold_even_when_expert_risk_was_off()
    {
        var m = Chain(45, StellarAction.MaterialMiracle, 1, 36225, 48236, 36227, 48321);
        var record = new MissionRecord { MiracleGoldQuality = 750 };
        var adaptive = new CosmicCraftPolicy(true, false);
        var fixedPlan = new CosmicCraftPolicy(false, false);
        Judgement Rank(CosmicCraftPolicy policy) => CosmicCraftPlan.Judge(m, record, _ => 1523,
            step => Recipe(step, 0), (_, _) => Rotation(750, 1000), policy)!;

        Assert.Equal(Tier.Gold, Rank(adaptive).Tier);
        Assert.NotEqual(adaptive.RankingKey("board"), fixedPlan.RankingKey("board"));
        var decision = Rank(fixedPlan);
        Assert.Equal(Tier.Silver, decision.Tier);
        Assert.Equal(Basis.Estimated, decision.Basis);
        Assert.Equal(Tier.Gold, Rank(adaptive).Tier);
    }

    [Fact]
    public void Gold_from_ordinary_runs_is_not_credited_to_a_mission_just_offering_Material_Miracle()
    {
        var m = Chain(45, StellarAction.MaterialMiracle, 1, 36225, 48236, 36227, 48321);
        Judgement Rank(MissionRecord record) => CosmicCraftPlan.Judge(m, record, _ => 1523,
            step => Recipe(step, 0), (_, _) => Rotation(750, 1000), new(true, false))!;

        var ordinary = Rank(new() { MinGoldQuality = 720, MiracleGoldQuality = 790 });
        Assert.Equal(Tier.Gold, ordinary.Tier);
        Assert.Equal(Basis.Learned, ordinary.Basis);
        Assert.DoesNotContain("Material Miracle", ordinary.Reason);
        Assert.Contains("Material Miracle", Rank(new() { MiracleGoldQuality = 750 }).Reason);
    }

    [Fact]
    public void The_board_cannot_accept_a_risky_mission_after_either_setting_changes_while_waiting()
    {
        var m = Chain(586, StellarAction.MaterialMiracle, 1, 37005, 48753, 37006, 48842);
        var chosen = new CosmicCraftPolicy(true, true);
        var j = CosmicCraftPlan.Judge(m, null, _ => 1523,
            s => Recipe(s, s.RecipeId == 37005 ? 23000 : 0) with { Expert = true },
            (r, _) => r.RecipeId == 37005 ? Rotation(17305, 23000) : Rotation(32300, 32300), chosen)!;
        var plan = Assert.IsType<CosmicCraftPlan>(j.CraftPlan);
        Assert.True(plan.CanAccept(m, chosen));
        Assert.False(plan.CanAccept(m, new(true, false)));
        Assert.False(plan.CanAccept(m, new(false, true)));
        Assert.False(plan.CanAccept(m with { Id = 587 }, chosen));
        Assert.False(plan.CanAccept(m with { ActionCharges = 0 }, chosen));
    }

    [Fact]
    public void A_full_quality_final_cannot_hide_a_required_part_that_falls_short()
    {
        var m = Chain(31, StellarAction.MaterialMiracle, 1, 36205, 48263, 36206, 48310);
        var j = CosmicCraftPlan.Judge(m, null, _ => 1523, step => Recipe(step, step.RecipeId == 36205 ? 14900 : 0),
            (recipe, _) => recipe.RecipeId == 36205 ? Rotation(14899, 14900) : Rotation(24000, 24000));
        Assert.Equal(Tier.None, j!.Tier);
        Assert.Contains("36205", j.Reason);
    }

    [Theory]
    [InlineData(false, Tier.None)]
    [InlineData(true, Tier.Silver)]
    public void The_warning_names_the_part_that_needs_quality_even_when_the_final_reaches_full_quality(bool allowRisk, Tier tier)
    {
        var m = Chain(586, StellarAction.MaterialMiracle, 1, 37005, 48753, 37006, 48842);
        Judgement Result(string? name) => CosmicCraftPlan.Judge(m, null, _ => 1523,
            s => Recipe(s, s.RecipeId == 37005 ? 23000 : 0) with { Expert = true },
            (r, _) => r.RecipeId == 37005 ? Rotation(17305, 23000) : Rotation(32300, 32300),
            new(true, allowRisk), item => item == 48753 ? name : "Finished item")!;

        var result = Result("Sample resin");
        Assert.Equal(tier, result.Tier);
        Assert.Contains("Sample resin", result.Reason);
        Assert.DoesNotContain("37005", result.Reason);
        Assert.Contains("37005", Result(" ").Reason);
        Assert.Contains("37005", Result(null).Reason);
    }

    [Fact]
    public void Neither_a_missing_recipe_nor_a_short_final_is_a_feasible_chain_even_with_a_past_gold()
    {
        var m = Chain(45, StellarAction.MaterialMiracle, 1, 36225, 48236, 36227, 48321);
        var record = new MissionRecord { MiracleGoldQuality = 25000 };
        RecipeInfo Lookup(MissionStep s) => Recipe(s, s.RecipeId == 36225 ? 19500 : 29800);
        RaphaelSolution Solve(RecipeInfo r, int _) => r.RecipeId == 36225 ? Rotation(19500, 19500) : Rotation(29799, 29800);

        Assert.Equal(Tier.None, CosmicCraftPlan.Judge(m, record, _ => 1523, _ => null, Solve)!.Tier);
        Assert.Null(CosmicCraftPlan.Judge(m, record, _ => 1523, Lookup, (_, _) => null));
        var j = CosmicCraftPlan.Judge(m, record, _ => 1523, Lookup, Solve);
        Assert.Equal(Tier.None, j!.Tier);
        Assert.Contains("36227", j.Reason);
    }

    [Fact]
    public void Renewable_fuel_can_save_the_part_with_the_only_Steady_Hand_and_judge_the_wood_without_it()
    {
        var m = Chain(1065, StellarAction.SteadyHand, 1, 37526, 49876, 37527, 49929);
        // The lengths and qualities from the comparison, before reacting to conditions.
        var j = CosmicCraftPlan.Judge(m, null, _ => 1523, step => Recipe(step, step.RecipeId == 37526 ? 21000 : 0),
            (r, charges) => (r.RecipeId, charges) switch
            {
                (37526, 0) => Rotation(18340, 21000, 30),
                (37526, 1) => Rotation(21381, 21000, 24),
                (37527, 0) => Rotation(17210, 27900, 29),
                (37527, 1) => Rotation(22555, 27900, 33),
                _ => throw new System.InvalidOperationException(),
            });
        Assert.Equal(Tier.Bronze, j!.Tier);
        Assert.Equal(187, j.Seconds);
        Assert.Equal(1, j.CraftPlan!.SteadyHandForPart(37526));
        Assert.Equal(29, j.CraftPlan.ActionsFor(37527));

        RecipeInfo Lookup(MissionStep step) => Recipe(step, step.RecipeId == 37526 ? 21000 : 0);
        var jobs = CosmicCraftPlan.Batches(m, j.CraftPlan, Lookup, steadyHand: 1, miracle: 0);
        Assert.Equal(1, jobs[0].SteadyHand);
        Assert.False(jobs[0].ShareSteadyHand);
        Assert.True(jobs[1].ShareSteadyHand);
        // The worker counts actual uses from the start of the queue, so an unused charge carries over.
        Assert.Equal(0, CosmicCraftActions.Allowance(jobs[1].SteadyHand, 1, false));
        Assert.Equal(1, CosmicCraftActions.Allowance(jobs[1].SteadyHand, 0, false));
        Assert.All(CosmicCraftPlan.Batches(m, j.CraftPlan, Lookup, 0, 0), b => Assert.Equal(0, b.SteadyHand));
    }

    [Fact]
    public void One_charge_cannot_rescue_both_minimums_and_a_working_part_preserves_the_charge()
    {
        var m = Chain(1067, StellarAction.SteadyHand, 1, 37530, 49878, 37531, 49922);
        RecipeInfo Lookup(MissionStep s) => Recipe(s, s.RecipeId == 37530 ? 23000 : 33500);
        RaphaelSolution NeedsOne(RecipeInfo r, int charges)
            => Rotation(r.RequiredQuality - 1 + charges, r.RequiredQuality);

        Assert.Equal(Tier.None, CosmicCraftPlan.Judge(m, null, _ => 1523, Lookup, NeedsOne)!.Tier);
        Assert.Equal(Tier.Gold, CosmicCraftPlan.Judge(m with { ActionCharges = 2 }, null, _ => 1523, Lookup, NeedsOne)!.Tier);
        var safe = CosmicCraftPlan.Judge(m, null, _ => 1523, Lookup, (r, charges) => r.RecipeId == 37530
            ? Rotation(23000, 23000) : NeedsOne(r, charges));
        Assert.Equal(Tier.Gold, safe!.Tier);
        Assert.Equal(0, safe.CraftPlan!.SteadyHandForPart(37530));
    }

    [Fact]
    public void The_worker_has_no_partial_queue_for_missing_recipes_and_keeps_the_existing_split_for_tents()
    {
        var m = Chain(1052, StellarAction.SteadyHand, 2, 37510, 49935, 37511, 49907, count: 2);
        Assert.Empty(CosmicCraftPlan.Batches(m, null, s => s.RecipeId == 37511 ? null : Recipe(s, 0), 2, 0));
        var jobs = CosmicCraftPlan.Batches(m, null, s => Recipe(s, 0), 2, 0);
        Assert.Equal(2, jobs.Count);
        Assert.Equal(0, jobs[0].SteadyHand);
        Assert.False(jobs[0].ShareSteadyHand);
        Assert.Equal(2, jobs[1].Crafts);
        Assert.True(jobs[1].ShareSteadyHand);
        Assert.Equal(1, SteadyHandSplit.ForCraft(jobs[1].SteadyHand, jobs[1].Crafts));
    }

    [Fact]
    public void On_resume_Miracle_stays_available_for_the_final_unless_only_the_part_has_a_minimum()
    {
        var m = Chain(21, StellarAction.MaterialMiracle, 1, 36190, 48262, 36191, 48297);
        var optional = CosmicCraftPlan.Batches(m, null, s => Recipe(s, 0), 0, 1);
        Assert.Equal(0, optional[0].MaterialMiracle);
        Assert.Equal(1, optional[1].MaterialMiracle);

        m = Chain(45, StellarAction.MaterialMiracle, 1, 36225, 48236, 36227, 48321);
        var both = CosmicCraftPlan.Batches(m, null, s => Recipe(s, s.RecipeId == 36225 ? 19500 : 29800), 0, 1);
        Assert.Equal(0, both[0].MaterialMiracle);
        Assert.Equal(1, both[1].MaterialMiracle);

        m = Chain(31, StellarAction.MaterialMiracle, 1, 36205, 48263, 36206, 48310);
        RecipeInfo Lookup(MissionStep s) => Recipe(s, s.RecipeId == 36205 ? 14900 : 0);
        var part = CosmicCraftPlan.Batches(m, null, Lookup, 0, 1);
        Assert.Equal(1, part[0].MaterialMiracle);
        Assert.Equal(0, CosmicCraftActions.Allowance(part[1].MaterialMiracle, 1, false));
        Assert.All(CosmicCraftPlan.Batches(m, null, Lookup, 0, 0), b => Assert.Equal(0, b.MaterialMiracle));
        var known = CosmicCraftPlan.Judge(m, null, _ => 1523, Lookup, (_, _) => Rotation(14900, 14900))!.CraftPlan;
        var safe = CosmicCraftPlan.Batches(m, known, Lookup, 0, 1);
        Assert.Equal(0, safe[0].MaterialMiracle);
        Assert.Equal(1, safe[1].MaterialMiracle);
    }

    [Fact]
    public void When_either_stage_is_uncertain_Steady_Hand_goes_where_it_improves_the_whole_chain()
    {
        var m = Chain(1067, StellarAction.SteadyHand, 1, 37530, 49878, 37531, 49922);
        RecipeInfo Lookup(MissionStep s) => Recipe(s, s.RecipeId == 37530 ? 23000 : 33500) with { Expert = true };
        Judgement? Trial(int part, int final) => CosmicCraftPlan.Judge(m, null, _ => 1523, Lookup,
            (r, charges) => Rotation(charges > 0 ? r.RequiredQuality : r.RecipeId == 37530 ? part : final, r.RequiredQuality),
            new(true, true));
        var save = Trial(21500, 19500)!;
        Assert.Equal(0, save.CraftPlan!.SteadyHandForPart(37530));
        Assert.Equal(Tier.Silver, save.Tier);
        var spend = Trial(16500, 31000)!;
        Assert.Equal(1, spend.CraftPlan!.SteadyHandForPart(37530));
        Assert.Equal(Tier.Silver, spend.Tier);
    }

    [Fact]
    public void The_same_recipes_do_not_reuse_the_forecast_across_missions_jobs_or_allowances()
    {
        var m = Chain(1065, StellarAction.SteadyHand, 1, 37526, 49876, 37527, 49929);
        RecipeInfo Lookup(MissionStep s) => Recipe(s, s.RecipeId == 37526 ? 21000 : 0);
        var selected = CosmicCraftPlan.Judge(m, null, _ => 1523, Lookup,
            (r, charges) => Rotation(r.RequiredQuality - 1 + charges, 21000))!.CraftPlan;
        Assert.Equal(1, CosmicCraftPlan.Batches(m, selected, Lookup, 1, 0)[0].SteadyHand);
        Assert.Equal(0, CosmicCraftPlan.Batches(m with { Id = 9000 }, selected, Lookup, 1, 0)[0].SteadyHand);
        Assert.Equal(0, CosmicCraftPlan.Batches(m with { ClassJob = 9 }, selected, Lookup, 1, 0)[0].SteadyHand);
        Assert.Equal(0, CosmicCraftPlan.Batches(m, selected, Lookup, 2, 0)[0].SteadyHand);
    }

    [Fact]
    public void Resin_crystal_risk_is_explicit_and_the_greater_quality_shortfall_gets_the_Miracle()
    {
        var m = Chain(586, StellarAction.MaterialMiracle, 1, 37005, 48753, 37006, 48842);
        RecipeInfo Lookup(MissionStep s) => Recipe(s, s.RecipeId == 37005 ? 23000 : 32300) with { Expert = true };
        var record = new MissionRecord { MiracleGoldQuality = 17000 };
        Judgement? Trial(int finalQuality) => CosmicCraftPlan.Judge(m, record, _ => 1523, Lookup, (r, _) => r.RecipeId == 37005
            ? Rotation(17305, 23000) : Rotation(finalQuality, 32300), new(true, true));
        var both = Trial(17461)!;
        // A past lucky gold does not make either compulsory stage certain.
        Assert.Equal(Tier.Bronze, both.Tier);
        Assert.Equal(Basis.Estimated, both.Basis);
        Assert.Contains("37006", both.Reason);
        var jobs = CosmicCraftPlan.Batches(m, both.CraftPlan, Lookup, 0, 1);
        Assert.Equal(0, jobs[0].MaterialMiracle);
        Assert.Equal(1, jobs[1].MaterialMiracle);

        var part = Trial(32300)!;
        Assert.Equal(Tier.Silver, part.Tier);
        Assert.Contains("37005", part.Reason);
        Assert.Equal(1, CosmicCraftPlan.Batches(m, part.CraftPlan, Lookup, 0, 1)[0].MaterialMiracle);
    }

    [Fact]
    public void Replanning_the_part_leaves_room_for_both_tents_and_reporting()
    {
        // The worker already accounts for repeats of the current recipe. The two later crafts are different.
        Assert.Equal(57, CosmicPicker.SecondsForRecipe(200, [(2, 20)], 2.8, 4));
        Assert.Equal(111, CosmicPicker.SecondsForRecipe(200, [(1, 16), (1, 3)], 3.5, 3.75));
        Assert.Equal(185, CosmicPicker.SecondsForRecipe(200, [], 3, 4));
    }

    [Fact]
    public void An_extra_try_for_gold_must_leave_time_to_finish_all_the_recipes_and_report()
    {
        // A 24-action part and a 29-action final need 167 seconds, plus 15 to report.
        Assert.False(CosmicPicker.CanRepeat(100, [(1, 24), (1, 29)], 3, 4));
        Assert.True(CosmicPicker.CanRepeat(183, [(1, 24), (1, 29)], 3, 4));
        Assert.False(CosmicPicker.CanRepeat(183, [(1, 24), (1, 29)], 3.5, 4));
        Assert.False(CosmicPicker.CanRepeat(null, [(1, 24), (1, 29)], 3, 4));
        Assert.False(CosmicPicker.CanRepeat(60, [(1, 4)], 3, 4));
    }

    [Fact]
    public void On_resume_use_the_board_default_when_a_later_plan_is_missing_and_keep_an_unknown_clock_unknown()
    {
        Assert.Equal(21, CosmicPicker.SecondsForRecipe(100, [(1, null)], 3, 4));
        Assert.Equal(0, CosmicPicker.SecondsForRecipe(70, [(1, 32)], 3, 4));
        Assert.Null(CosmicPicker.SecondsForRecipe(null, [(1, 32)], 3, 4));
    }

    [Fact]
    public void A_resumed_clock_cannot_borrow_the_time_before_the_run_but_untimed_missions_still_work()
    {
        int Budget(int limit, bool resumed, double? game, double? local)
        {
            var clock = CosmicPicker.CraftClock(limit, resumed, game, local);
            var seconds = CosmicPicker.SecondsForRecipe(clock.Seconds, [(1, 20)], 3, 4);
            return Replanning.ActionBudget(seconds, 3, repeats: 1, plannedActions: 65, between: 4, requireClock: true);
        }

        // 15 to report, 64 for the later job and 199 for another copy of this one.
        Assert.Equal(0, Budget(600, true, null, 590));
        Assert.Equal(0, Budget(600, true, 270, 590));
        Assert.Equal(64, Budget(600, true, 472, 590));
        Assert.Equal(65, Budget(600, false, null, 473));
        Assert.Equal(int.MaxValue, Budget(0, true, null, null));
        Assert.Equal(int.MaxValue, Budget(0, false, null, null));
    }

    [Fact]
    public void The_mission_reserves_the_longer_rescue_instead_of_the_short_rotation_that_misses()
    {
        var mission = Chain(1, StellarAction.None, 0, 38252, 1, 38213, 2);
        var plan = new RaphaelSolution([100387, 100323, 19004, 100227, 100002, 100004, 100411, 100467,
            19004, 100227, 100002, 100004, 100411, 260, 19004, 100010, 100411, 260, 100339, 100467, 4631,
            19297, 100403, 100403, 100403, 100203, 100475, 19297, 100403, 100203, 100427, 100203],
            17461, 31520, 0, new(791, 60, 11250, 31520, 332, 346, 100));
        RecipeInfo Lookup(MissionStep step) => Recipe(step, step.RecipeId == 38252 ? 31500 : 0) with { Expert = true };
        var job = CosmicCraftPlan.Judge(mission, null, _ => 1523, Lookup, (_, _) => plan, new(true, true));
        Assert.Equal(65, job!.CraftPlan!.ActionsFor(38252));
        Assert.Equal(65, job.CraftPlan.ActionsFor(38213));
    }

    [Fact]
    public void Repeating_a_single_recipe_needs_a_current_rotation_after_spending_the_charge()
    {
        var m = Chain(1065, StellarAction.SteadyHand, 1, 1, 100, 2, 200) with
        {
            Steps = [new(2, 200, 48233, 1, 1)],
        };
        CosmicCraftPlan? Plan(int charges) => CosmicCraftPlan.Judge(m with { ActionCharges = charges },
            null, _ => 1523, step => Recipe(step, 0), (_, count) => Rotation(1000, 1000, count == 0 ? 30 : 20))?.CraftPlan;
        var charged = Assert.IsType<CosmicCraftPlan>(Plan(1));
        var empty = Assert.IsType<CosmicCraftPlan>(Plan(0));
        Assert.False(charged.Matches(m, 0, 0));
        Assert.True(empty.Matches(m, 0, 0));
        Assert.True(CosmicPicker.CanRepeat(85, [(1, charged.ActionsFor(2))], 3, 4));
        Assert.False(CosmicPicker.CanRepeat(85, [(1, empty.ActionsFor(2))], 3, 4));
        Assert.False(CosmicPicker.CanRepeat(85, [(1, null)], 3, 4));
        Assert.True(CosmicPicker.CanRepeat(110, [(1, empty.ActionsFor(2))], 3, 4));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void A_reported_gold_with_no_verifiable_rotation_is_rejected_before_taking_the_mission(bool part, bool brokenActions)
    {
        var m = Chain(1067, StellarAction.SteadyHand, 2, 37530, 49878, 37531, 49922);
        RecipeInfo Lookup(MissionStep s) => Recipe(s, s.RecipeId == 37530 ? 23000 : 33500);
        RaphaelSolution Solve(RecipeInfo recipe, int charges)
        {
            var n = recipe.RequiredQuality;
            if (charges == 0) return Rotation(n - 1, n);
            var solved = Rotation(n, n);
            if ((recipe.RecipeId == 37530) != part) return solved;
            return brokenActions ? solved with { Actions = [0u] } : solved with { Sim = null };
        }

        var decision = CosmicCraftPlan.Judge(m, new MissionRecord { MinGoldQuality = 1 }, _ => 1523, Lookup, Solve);
        Assert.Equal(Tier.None, decision!.Tier);
        Assert.Null(decision.CraftPlan);
        Assert.Contains(part ? "37530" : "37531", decision.Reason);
    }

    [Fact]
    public void The_board_checks_the_condition_mask_and_waits_for_a_verified_charged_alternative()
    {
        var mission = Chain(1065, StellarAction.SteadyHand, 1, 37526, 49876, 37527, 49929);
        RecipeInfo Lookup(MissionStep s) => Recipe(s, s.RecipeId == 37526 ? 21000 : 0);
        var verified = Rotation(21000, 21000);
        var kept = verified with { Sim = null };
        Judgement? Trial(int mask, RaphaelSolution? assisted)
            => CosmicCraftPlan.Judge(mission, null, _ => mask, Lookup,
                (r, charges) => r.RecipeId == 37527 ? Rotation(27900, 27900) : charges == 0 ? kept : assisted);

        Assert.Null(Trial(1459, null));
        Assert.Equal(Tier.None, Trial(0, verified)!.Tier);
        Assert.Equal(Tier.None, Trial(1459, kept)!.Tier);
        var result = Trial(1459, verified)!;
        Assert.Equal(Tier.Gold, result.Tier);
        Assert.Equal(1, result.CraftPlan!.SteadyHandForPart(37526));
    }
}
