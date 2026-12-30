using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Crafting;
using Xunit;

namespace Provenance.Tests;

public class HybridFloorTests
{
    private static readonly RecipeInfo Part = new(1, 21, Job.Carpenter, 100, 0, 1, false, [], RequiredQuality: 500);
    private static readonly RecipeInfo Final = Part with { RecipeId = 2, RequiredQuality = 501 };
    private static readonly RaphaelSolution Plan = new([100002, 100001], 500, 900, 0, new(80, 20, 120, 501, 100, 500, 100));
    private static readonly DateTime Start = new(2026, 12, 30);

    [Fact]
    public void A_blocked_final_stops_the_list_before_any_ingredients_are_crafted()
    {
        var gate = new CraftFloors([new(Part, 500), new(Part, 500), new(Final, 501), new(Part with { RequiredQuality = 0 }, 0)]);
        var calls = new List<uint>();
        var pending = new TaskCompletionSource<RaphaelSolution>();
        Task<RaphaelSolution> Solve(CraftFloor job)
        {
            calls.Add(job.Recipe.RecipeId);
            return job.Recipe == Part ? Task.FromResult(Plan) : pending.Task;
        }
        FloorCheck Check() => gate.Check(Start, Solve, _ => 15, true);
        Assert.Equal(FloorState.Waiting, Check().State);
        Assert.Equal(FloorState.Waiting, Check().State);
        pending.SetResult(Plan);
        var check = Check();
        Assert.Equal(FloorState.Short, check.State);
        Assert.Equal(Final, check.Recipe);
        Assert.Equal(new uint[] { 1, 2 }, calls);
    }

    [Fact]
    public void Rebuilding_while_a_check_is_pending_replaces_the_old_minimum()
    {
        var previous = new TaskCompletionSource<RaphaelSolution>();
        var gate = new CraftFloors([new(Part, 500)]);
        Assert.Equal(FloorState.Waiting, gate.Check(Start, _ => previous.Task, _ => 15, false).State);

        gate = gate.ForCurrentPlan(new([new(Part, 500), new(Final, 501)]));
        previous.SetResult(Plan);
        var check = gate.Check(Start, _ => Task.FromResult(Plan), _ => 15, false);
        Assert.Equal(FloorState.Short, check.State);
        Assert.Equal(Final, check.Recipe);
    }

    [Fact]
    public void Periodic_plan_refreshes_keep_the_same_pending_solve_and_timeout()
    {
        var pending = new TaskCompletionSource<RaphaelSolution>();
        var gate = new CraftFloors([new(Part, 500), new(Final, 501)]);
        Assert.Equal(FloorState.Waiting, gate.Check(Start, _ => pending.Task, _ => 15, false).State);
        var same = gate.ForCurrentPlan(new([new(Final, 501), new(Part, 500), new(Part, 500)]));
        Assert.Same(gate, same);
        Assert.Equal(FloorState.TimedOut, same.Check(Start.AddMinutes(4), _ => throw new Exception(), _ => 15, false).State);
        Assert.NotSame(gate, gate.ForCurrentPlan(new([new(Part, 500)])));
        Assert.NotSame(gate, gate.ForCurrentPlan(new([new(Part, 550), new(Final, 501)])));
    }

    [Theory]
    [InlineData(true, 650, true)]
    [InlineData(false, 650, false)]
    [InlineData(true, 600, false)]
    public void The_last_answer_cannot_approve_an_earlier_recipe_with_changed_specialist_or_food_stats(
        bool specialist, int cp, bool ready)
    {
        var last = Final with { RequiredQuality = 500 };
        var gate = new CraftFloors([new(Part, 500), new(last, 500)]);
        var pending = new TaskCompletionSource<RaphaelSolution>();
        var first = new RaphaelRequest(Part.RecipeId, 100, 5500, 5300, 650, true, true, 500);
        var second = first with { RecipeId = last.RecipeId };
        FloorCheck Check() => gate.CheckCurrent(Start, job => job.Recipe == Part ? first : second,
            request => request == first ? Task.FromResult(Plan) : pending.Task, _ => 15, false);

        Assert.Equal(FloorState.Waiting, Check().State);
        first = first with { Specialist = specialist, Cp = cp };
        pending.SetResult(Plan);
        var result = Check();
        Assert.Equal(ready ? FloorState.Ready : FloorState.Unverified, result.State);
        if (!ready) Assert.Equal(Part, result.Recipe);
    }

    [Fact]
    public void Missing_faulted_or_unverifiable_results_do_not_spend_stock_and_waits_are_bounded()
    {
        CraftFloors Gate() => new([new(Part, 500)]);
        Assert.Equal(FloorState.Unverified, Gate().Check(Start, _ => null, _ => 15, false).State);
        Assert.Equal(FloorState.Unverified, Gate().Check(Start, _ => Task.FromException<RaphaelSolution>(new Exception("solver")), _ => 15, false).State);
        Assert.Equal(FloorState.Unverified, Gate().Check(Start, _ => Task.FromResult(Plan with { Actions = [0] }), _ => 15, false).State);
        Assert.Equal(FloorState.Unverified, Gate().Check(Start, _ => Task.FromResult(Plan), _ => 0, false).State);
        var stuck = Gate();
        Assert.Equal(FloorState.Waiting, stuck.Check(Start, _ => new TaskCompletionSource<RaphaelSolution>().Task, _ => 15, false).State);
        Assert.Equal(FloorState.TimedOut, stuck.Check(Start.AddMinutes(6), _ => throw new Exception(), _ => 15, false).State);
    }

    [Fact]
    public void Only_mandatory_distinct_requests_are_checked()
    {
        var ordinary = Part with { RequiredQuality = 0 };
        var gate = new CraftFloors([new(ordinary, null), new(Part, 500), new(Part, 500), new(Part, 500, Supplies: false)]);
        var calls = 0;
        var check = gate.Check(Start, _ => { calls++; return Task.FromResult(Plan); }, _ => 15, false);
        Assert.Equal(FloorState.Ready, check.State);
        Assert.Equal(2, calls);
    }

    [Fact]
    public void The_window_shows_the_recipe_maximum_even_when_the_job_only_asks_for_its_minimum()
    {
        Assert.True(CraftGoal.MatchesWindow(Plan, 120, 900, 20));
        Assert.False(CraftGoal.MatchesWindow(Plan, 120, 501, 20));
        Assert.False(CraftGoal.MatchesWindow(Plan, 121, 900, 20));
        Assert.False(CraftGoal.MatchesWindow(Plan, 120, 900, 25));
        Assert.False(CraftGoal.MatchesWindow(Plan, 120, 0, 20));
        Assert.False(CraftGoal.MatchesWindow(null, 120, 900, 20));
    }

    [Fact]
    public void A_pending_miracle_still_needs_confirmation_after_the_settings_or_remaining_uses_change()
    {
        Assert.False(MiracleOpening.ShouldCheck(null, false, 1, 700, 900));
        Assert.False(MiracleOpening.ShouldCheck(null, true, 0, 700, 900));
        Assert.False(MiracleOpening.ShouldCheck(null, true, 1, 900, 900));
        Assert.False(MiracleOpening.ShouldCheck(null, true, 1, -1, 900));
        Assert.True(MiracleOpening.ShouldCheck(null, true, 1, 700, 900));
        Assert.True(MiracleOpening.ShouldCheck(1, false, 0, -1, -1));
    }

    [Fact]
    public void A_second_mandatory_craft_cannot_rely_on_a_charge_lent_to_the_first()
    {
        var gate = CraftFloors.ForBatch([(new(Final, 501, Cosmic: true, SteadyHand: 1), 2, true)]);
        var charges = new List<int>();
        var check = gate.Check(Start, job =>
        {
            charges.Add(job.SteadyHand);
            return Task.FromResult(job.SteadyHand == 1
                ? Plan with { FinalQuality = 501, Sim = Plan.Sim! with { BaseQuality = 501 } } : Plan);
        }, _ => 15, false);
        Assert.Equal(new[] { 1, 0 }, charges);
        Assert.Equal(FloorState.Short, check.State);
        Assert.Equal(Final, check.Recipe);
    }

    [Fact]
    public void Preflight_reserves_charges_used_by_earlier_parts_and_other_final_items()
    {
        var optional = Part with { RequiredQuality = 0 };
        var gate = CraftFloors.ForBatch([
            (new(Part, 500, Cosmic: true, SteadyHand: 1), 1, false),
            (new(optional, null, Cosmic: true, SteadyHand: 4), 1, true),
            (new(Final, 501, Cosmic: true, SteadyHand: 4), 3, true)
        ]);
        var observed = new List<(uint, int)>();
        var check = gate.Check(Start, job =>
        {
            observed.Add((job.Recipe.RecipeId, job.SteadyHand));
            return Task.FromResult(Plan with { FinalQuality = 501, Sim = Plan.Sim! with { BaseQuality = 501 } });
        }, _ => 15, false);
        Assert.Equal(new (uint, int)[] { (1, 1), (2, 1), (2, 0) }, observed);
        Assert.Equal(FloorState.Ready, check.State);
    }

    [Fact]
    public void Opting_out_while_the_second_rotation_is_pending_invalidates_an_earlier_rescue()
    {
        var rescue = Part with { Expert = true, RequiredQuality = 1000 };
        var solution = new RaphaelSolution([100001], 0, 1000, 0, new(791, 60, 120, 1000, 100, 100, 100));
        var last = Final with { RequiredQuality = 500 };
        var later = new TaskCompletionSource<RaphaelSolution>();
        var gate = new CraftFloors([new(rescue, 1000), new(last, 500)]);
        FloorCheck Check(bool risk) => gate.Check(Start, job =>
            job.Recipe == rescue ? Task.FromResult(solution) : later.Task, id => id == rescue.RecipeId ? 1523 : 15, risk);

        Assert.Equal(FloorState.Waiting, Check(true).State);
        later.SetResult(Plan);
        var stopped = Check(false);
        Assert.Equal(FloorState.Short, stopped.State);
        Assert.Equal(rescue, stopped.Recipe);
        Assert.Equal(FloorState.Ready, Check(true).State);
    }

    [Fact]
    public void A_normal_plan_with_adverse_conditions_does_not_depend_on_risky_actions()
    {
        var gate = new CraftFloors([new(Part, 500), new(Final with { RequiredQuality = 500 }, 500)]);
        var later = new TaskCompletionSource<RaphaelSolution>();
        FloorCheck Check(bool risk) => gate.Check(Start, job =>
            job.Recipe == Part ? Task.FromResult(Plan) : later.Task, _ => 15, risk);
        Assert.Equal(FloorState.Waiting, Check(true).State);
        later.SetResult(Plan);
        Assert.Equal(FloorState.Ready, Check(false).State);
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(1, null)]
    [InlineData(2, 23000)]
    public void Recheck_old_quality_plans_without_replay_data_even_when_the_mission_lends_charges(int charges, int? target)
    {
        var request = new RaphaelRequest(37530, 100, 5953, 5605, 791, true, false, target, SteadyHand: charges);
        var legacy = new RaphaelSolution([100001], 23000, 23000);
        Assert.False(legacy.ReusableFor(request));
        Assert.False((legacy with { InitialQuality = 0 }).ReusableFor(request));
        Assert.True((legacy with { Sim = new(791, 60, 7800, 23000, 332, 346, 100), InitialQuality = 0 }).ReusableFor(request));
        Assert.True(legacy.ReusableFor(request with { TargetQuality = 0 }));
    }
}
