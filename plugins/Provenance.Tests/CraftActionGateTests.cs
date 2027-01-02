using System;
using Provenance.Core.Logic.Crafting;
using Xunit;

namespace Provenance.Tests;

public sealed class CraftActionGateTests
{
    private static readonly DateTime Start = new(2026, 12, 30, 0, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void The_opening_waits_for_step_one_and_cannot_begin_earlier(int step)
    {
        var gate = new CraftActionGate(new CraftResult(90, 99));
        var action = RaphaelSim.Id(SimAction.BasicSynthesis);
        Assert.False(gate.Begin(action, Start));
        Assert.Equal(CraftActionDecision.Wait, gate.Observe(99, step, Start));
        Assert.False(gate.Begin(action, Start));
        Assert.Equal(CraftActionDecision.Ready, gate.Observe(99, 1, Start.AddSeconds(1)));
        Assert.True(gate.Begin(action, Start.AddSeconds(1)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_craft_that_has_already_advanced_cannot_adopt_the_opening_rotation(bool locked)
    {
        var gate = new CraftActionGate(new CraftResult(90, 99));
        Assert.Equal(CraftActionDecision.Stop, gate.Observe(99, 2, Start, locked));
        Assert.False(gate.Begin(RaphaelSim.Id(SimAction.BasicSynthesis), Start));
        Assert.Equal(CraftActionDecision.Stop, gate.Observe(99, 1, Start.AddSeconds(1)));
    }

    [Fact]
    public void The_same_deadline_covers_partial_and_stale_opening_reads()
    {
        var gate = new CraftActionGate(new CraftResult(90, 99));
        Assert.Equal(CraftActionDecision.Wait, gate.Observe(0, -1, Start));
        Assert.Equal(CraftActionDecision.Wait, gate.Observe(99, 1, Start.AddSeconds(3), locked: true));
        Assert.Equal(CraftActionDecision.Wait, gate.Observe(99, 0, Start.AddSeconds(5)));
        Assert.Equal(CraftActionDecision.Stop, gate.Observe(99, 1, Start.AddSeconds(7)));
    }

    [Fact]
    public void A_queue_blocks_the_opening_even_when_the_animation_is_idle()
    {
        var gate = new CraftActionGate(new CraftResult(90, 99));
        var action = RaphaelSim.Id(SimAction.BasicSynthesis);
        Assert.Equal(CraftActionDecision.Wait, gate.Observe(99, 1, Start, queued: true));
        Assert.False(gate.Begin(action, Start));
        Assert.Equal(CraftActionDecision.Ready, gate.Observe(99, 1, Start.AddSeconds(1)));
        Assert.True(gate.Begin(action, Start.AddSeconds(1)));
    }

    [Fact]
    public void A_queued_move_cannot_release_another_input_or_extend_a_pending_deadline()
    {
        var gate = new CraftActionGate(new CraftResult(90, 99));
        var action = RaphaelSim.Id(SimAction.Innovation);
        Assert.Equal(CraftActionDecision.Ready, gate.Observe(99, 1, Start));
        Assert.True(gate.Begin(action, Start));
        var effect = new CraftSignal(2189, 4);
        Assert.Equal(CraftActionDecision.Wait, gate.Observe(99, 2, Start.AddSeconds(2), seen: effect, queued: true));
        Assert.False(gate.Begin(action, Start.AddSeconds(2)));
        Assert.Equal(action, gate.Pending);
        Assert.Equal(CraftActionDecision.Wait, gate.Observe(99, 2, Start.AddSeconds(5), locked: true));
        Assert.Equal(CraftActionDecision.Stop, gate.Observe(99, 2, Start.AddSeconds(6), seen: effect));
        Assert.False(gate.Begin(action, Start.AddSeconds(6)));
    }

    [Theory]
    [InlineData(99u, 2)]
    [InlineData(100u, 1)]
    public void A_changed_step_or_recipe_while_busy_cannot_be_hidden_by_a_later_read(uint recipe, int step)
    {
        var gate = new CraftActionGate(new CraftResult(90, 99));
        Assert.Equal(CraftActionDecision.Ready, gate.Observe(99, 1, Start));
        Assert.Equal(CraftActionDecision.Stop, gate.Observe(recipe, step, Start.AddSeconds(1), locked: true, queued: true));
        Assert.Equal(CraftActionDecision.Stop, gate.Observe(99, 1, Start.AddSeconds(2)));
    }

    [Fact]
    public void A_receipt_between_observation_and_submission_cancels_the_input()
    {
        var receipt = new CraftResult(90, 99);
        var gate = new CraftActionGate(receipt);
        Assert.Equal(CraftActionDecision.Ready, gate.Observe(99, 1, Start));
        receipt.Observe(1177, 0, CraftSource.Self);
        Assert.False(gate.Begin(RaphaelSim.Id(SimAction.BasicSynthesis), Start));
        Assert.Equal(CraftActionDecision.Result, gate.Observe(0, -1, Start.AddSeconds(1), queued: true));
    }

    [Fact]
    public void One_input_cannot_account_for_a_jump_from_four_to_six()
    {
        var gate = new CraftActionGate(new CraftResult(90, 99), openingStep: 4);
        Assert.Equal(CraftActionDecision.Ready, gate.Observe(99, 4, Start));
        Assert.True(gate.Begin(RaphaelSim.Id(SimAction.BasicSynthesis), Start));
        Assert.Equal(CraftActionDecision.Stop, gate.Observe(99, 6, Start.AddSeconds(1)));
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(3, false)]
    [InlineData(4, false)]
    [InlineData(5, true)]
    public void Missing_confirmation_and_stuck_locks_never_release_the_next_action(int step, bool locked)
    {
        var gate = new CraftActionGate(new CraftResult(90, 99), openingStep: 4);
        Assert.Equal(CraftActionDecision.Ready, gate.Observe(99, 4, Start));
        Assert.True(gate.Begin(RaphaelSim.Id(SimAction.BasicSynthesis), Start));
        Assert.Equal(CraftActionDecision.Wait, gate.Observe(99, step, Start.AddSeconds(5), locked));
        Assert.False(gate.Begin(RaphaelSim.Id(SimAction.BasicSynthesis), Start.AddSeconds(5)));
        Assert.Equal(CraftActionDecision.Stop, gate.Observe(99, step, Start.AddSeconds(6), locked));
        Assert.Equal(CraftActionDecision.Stop, gate.Observe(99, 5, Start.AddSeconds(7)));
    }

    [Fact]
    public void An_opening_lock_has_a_limit_even_before_a_move_is_sent()
    {
        var gate = new CraftActionGate(new CraftResult(90, 99));
        Assert.Equal(CraftActionDecision.Wait, gate.Observe(99, 1, Start, locked: true));
        Assert.Equal(CraftActionDecision.Stop, gate.Observe(99, 1, Start.AddSeconds(6), locked: true));
    }

    [Fact]
    public void A_lagging_step_can_catch_up_but_more_progress_while_a_plan_is_pending_stops_the_craft()
    {
        var gate = new CraftActionGate(new CraftResult(90, 99), openingStep: 4);
        Assert.Equal(CraftActionDecision.Ready, gate.Observe(99, 4, Start));
        Assert.True(gate.Begin(RaphaelSim.Id(SimAction.BasicSynthesis), Start));
        Assert.Equal(CraftActionDecision.Wait, gate.Observe(99, 3, Start.AddSeconds(1)));
        Assert.Equal(CraftActionDecision.Ready, gate.Observe(99, 5, Start.AddSeconds(2)));
        Assert.Equal(CraftActionDecision.Stop, gate.Observe(99, 6, Start.AddSeconds(3)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Innovation_needs_both_the_new_step_and_its_status_in_either_order(bool statusFirst)
    {
        var gate = new CraftActionGate(new CraftResult(90, 99), openingStep: 4);
        Assert.Equal(CraftActionDecision.Ready, gate.Observe(99, 4, Start));
        Assert.True(gate.Begin(RaphaelSim.Id(SimAction.Innovation), Start));
        var buff = new CraftSignal(2189, 4);
        Assert.Equal(CraftActionDecision.Wait, gate.Observe(99, statusFirst ? 4 : 5, Start.AddSeconds(1),
            seen: statusFirst ? buff : default));
        Assert.Equal(CraftActionDecision.Ready, gate.Observe(99, 5, Start.AddSeconds(2), seen: buff));
    }

    [Fact]
    public void A_lingering_buff_cannot_confirm_its_own_refresh()
    {
        var gate = new CraftActionGate(new CraftResult(90, 99), openingStep: 4);
        Assert.Equal(CraftActionDecision.Ready, gate.Observe(99, 4, Start));
        var old = new CraftSignal(2189, 1, Cp: 120);
        Assert.False(gate.Begin(RaphaelSim.Id(SimAction.Innovation), Start, old));
        Assert.True(gate.Begin(RaphaelSim.Id(SimAction.Innovation), Start, old, CraftCondition.Normal));
        Assert.Equal(CraftActionDecision.Wait, gate.Observe(99, 5, Start.AddSeconds(1), seen: old));
        Assert.Equal(CraftActionDecision.Ready, gate.Observe(99, 5, Start.AddSeconds(2), seen: new CraftSignal(2189, 4, Cp: 102)));
    }

    [Theory]
    [InlineData(SimAction.WasteNot, 252u, 257u)]
    [InlineData(SimAction.WasteNot2, 257u, 252u)]
    [InlineData(SimAction.GreatStrides, 254u, 2189u)]
    [InlineData(SimAction.Veneration, 2226u, 254u)]
    [InlineData(SimAction.MuscleMemory, 2191u, 2226u)]
    [InlineData(SimAction.Manipulation, 1164u, 257u)]
    [InlineData(SimAction.TrainedPerfection, 3813u, 252u)]
    [InlineData(SimAction.StellarSteadyHand, 4839u, 4220u)]
    public void The_effect_must_match_the_submitted_action(SimAction action, uint required, uint other)
    {
        var gate = new CraftActionGate(new CraftResult(90, 99));
        Assert.Equal(CraftActionDecision.Ready, gate.Observe(99, 1, Start));
        Assert.True(gate.Begin(RaphaelSim.Id(action), Start));
        Assert.Equal(CraftActionDecision.Wait, gate.Observe(99, 2, Start.AddSeconds(1), seen: new CraftSignal(other)));
        Assert.Equal(CraftActionDecision.Ready, gate.Observe(99, 2, Start.AddSeconds(2), seen: new CraftSignal(required)));
    }

    [Theory]
    [InlineData(SimAction.QuickInnovation, 2189u)]
    [InlineData(SimAction.HeartAndSoul, 2665u)]
    public void A_same_step_specialist_move_needs_its_own_effect_and_one_known_spend(SimAction action, uint required)
    {
        var gate = new CraftActionGate(new CraftResult(90, 99), openingStep: 4);
        Assert.Equal(CraftActionDecision.Ready, gate.Observe(99, 4, Start));
        Assert.True(gate.Begin(RaphaelSim.Id(action), Start, new CraftSignal(Stock: 1)));
        Assert.Equal(CraftActionDecision.Wait, gate.Observe(99, 4, Start.AddSeconds(1), seen: new CraftSignal(required)));
        Assert.Equal(CraftActionDecision.Wait, gate.Observe(99, 4, Start.AddSeconds(2), seen: new CraftSignal(required, Stock: 1)));
        Assert.Equal(CraftActionDecision.Wait, gate.Observe(99, 4, Start.AddSeconds(3), seen: new CraftSignal(Stock: 0)));
        Assert.Equal(CraftActionDecision.Ready, gate.Observe(99, 4, Start.AddSeconds(4), seen: new CraftSignal(required, Stock: 0)));
    }

    [Fact]
    public void An_unknown_delineation_count_cannot_be_used_as_zero_even_at_the_deadline()
    {
        var gate = new CraftActionGate(new CraftResult(90, 99), openingStep: 4);
        Assert.Equal(CraftActionDecision.Ready, gate.Observe(99, 4, Start));
        Assert.True(gate.Begin(RaphaelSim.Id(SimAction.QuickInnovation), Start, new CraftSignal(Stock: 1)));
        Assert.Equal(CraftActionDecision.Stop, gate.Observe(99, 4, Start.AddSeconds(6), seen: new CraftSignal(2189)));
    }

    [Fact]
    public void A_player_step_during_an_off_step_input_stops_even_with_the_expected_buff_and_spend()
    {
        var gate = new CraftActionGate(new CraftResult(90, 99), openingStep: 4);
        Assert.Equal(CraftActionDecision.Ready, gate.Observe(99, 4, Start));
        Assert.True(gate.Begin(RaphaelSim.Id(SimAction.QuickInnovation), Start, new CraftSignal(Stock: 2)));
        Assert.Equal(CraftActionDecision.Stop, gate.Observe(99, 5, Start.AddSeconds(1), seen: new CraftSignal(2189, Stock: 1)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    public void A_specialist_input_cannot_begin_without_known_stock(int? stock)
    {
        var gate = new CraftActionGate(new CraftResult(90, 99), openingStep: 4);
        Assert.Equal(CraftActionDecision.Ready, gate.Observe(99, 4, Start));
        Assert.False(gate.Begin(RaphaelSim.Id(SimAction.HeartAndSoul), Start, new CraftSignal(Stock: stock)));
    }

    [Fact]
    public void A_receipt_precedes_a_missing_step_but_cannot_replace_the_inventory_check()
    {
        var receipt = new CraftResult(90, 99, requiredCount: 2);
        var gate = new CraftActionGate(receipt, openingStep: 4);
        Assert.Equal(CraftActionDecision.Ready, gate.Observe(99, 4, Start));
        Assert.True(gate.Begin(RaphaelSim.Id(SimAction.BasicSynthesis), Start));
        receipt.Observe(1158, 90, CraftSource.Self, highQuality: true);
        Assert.Equal(CraftActionDecision.Result, gate.Observe(0, -1, Start.AddSeconds(7), locked: true));
        Assert.Equal(ResultStep.Wait, receipt.Resolve(false, true, false, 1));
        Assert.Equal(ResultStep.Count, receipt.Resolve(false, true, false, 2));
    }

    [Fact]
    public void A_disappearing_window_needs_a_result_and_never_licenses_another_input()
    {
        var receipt = new CraftResult(90, 99);
        var gate = new CraftActionGate(receipt, openingStep: 4);
        Assert.Equal(CraftActionDecision.Ready, gate.Observe(99, 4, Start));
        Assert.Equal(CraftActionDecision.Result, gate.Observe(0, -1, Start.AddSeconds(1), open: false));
        Assert.False(gate.Begin(RaphaelSim.Id(SimAction.BasicSynthesis), Start.AddSeconds(2)));
        Assert.Equal(ResultStep.Unconfirmed, receipt.Resolve(false, true, true));
    }

    [Fact]
    public void A_manual_finish_after_handover_cannot_restart_a_batch()
    {
        var receipt = new CraftResult(90, 99);
        var gate = new CraftActionGate(receipt, openingStep: 4);
        Assert.Equal(CraftActionDecision.Ready, gate.Observe(99, 4, Start));
        Assert.True(gate.Begin(RaphaelSim.Id(SimAction.BasicSynthesis), Start));
        Assert.Equal(CraftActionDecision.Stop, gate.Observe(100, 5, Start.AddSeconds(1)));
        receipt.Observe(1158, 90, CraftSource.Self);
        Assert.Equal(CraftActionDecision.Stop, gate.Observe(99, 5, Start.AddSeconds(2)));
        Assert.False(gate.Begin(RaphaelSim.Id(SimAction.BasicSynthesis), Start.AddSeconds(2)));
    }

    [Fact]
    public void A_readable_step_without_an_active_recipe_needs_another_read()
    {
        var gate = new CraftActionGate(new CraftResult(90, 99), openingStep: 4);
        Assert.Equal(CraftActionDecision.Wait, gate.Observe(0, 4, Start));
        Assert.Equal(CraftActionDecision.Ready, gate.Observe(99, 4, Start.AddSeconds(1)));
        Assert.True(gate.Begin(RaphaelSim.Id(SimAction.BasicSynthesis), Start.AddSeconds(1)));
        Assert.Equal(CraftActionDecision.Wait, gate.Observe(0, 5, Start.AddSeconds(2)));
        Assert.Equal(CraftActionDecision.Stop, gate.Observe(0, 5, Start.AddSeconds(7)));
    }

    [Fact]
    public void The_next_poll_cannot_resume_a_stale_action_after_an_unobserved_long_lock()
    {
        var gate = new CraftActionGate(new CraftResult(90, 99), openingStep: 4);
        Assert.Equal(CraftActionDecision.Ready, gate.Observe(99, 4, Start));
        Assert.True(gate.Begin(RaphaelSim.Id(SimAction.BasicSynthesis), Start));
        Assert.Equal(CraftActionDecision.Stop, gate.Observe(99, 5, Start.AddSeconds(12)));
    }

    [Theory]
    [InlineData(SimAction.Innovation, CraftCondition.Normal, 4, 18)]
    [InlineData(SimAction.Innovation, CraftCondition.Pliant, 4, 9)]
    [InlineData(SimAction.Innovation, CraftCondition.Primed, 6, 18)]
    [InlineData(SimAction.WasteNot, CraftCondition.Primed, 6, 56)]
    [InlineData(SimAction.WasteNot2, CraftCondition.Pliant, 8, 49)]
    [InlineData(SimAction.Manipulation, CraftCondition.Primed, 10, 96)]
    [InlineData(SimAction.Veneration, CraftCondition.Normal, 4, 18)]
    [InlineData(SimAction.GreatStrides, CraftCondition.Primed, 5, 32)]
    public void Refresh_requires_new_duration_and_exact_CP_even_if_another_move_costs_the_same(
        SimAction action, CraftCondition condition, int turns, int cost)
    {
        var gate = new CraftActionGate(new CraftResult(90, 99));
        var id = RaphaelSim.Id(action);
        var effect = CraftEffects.For(id);
        var before = new CraftSignal(effect, 2, Cp: 120);
        Assert.Equal(CraftActionDecision.Ready, gate.Observe(99, 1, Start));
        Assert.True(gate.Begin(id, Start, before, condition));
        var applied = new CraftSignal(effect, turns, Cp: 120 - cost);
        // An unrelated action ticks the old effect. A Basic Touch costs exactly as much as Innovation.
        Assert.Equal(CraftActionDecision.Wait, gate.Observe(99, 2, Start.AddSeconds(1), seen: applied with { Turns = 1 }));
        Assert.Equal(CraftActionDecision.Wait, gate.Observe(99, 2, Start.AddSeconds(2), seen: applied with { Cp = 119 }));
        Assert.Equal(CraftActionDecision.Wait, gate.Observe(99, 2, Start.AddSeconds(3), seen: applied with { Cp = null }));
        Assert.Equal(CraftActionDecision.Ready, gate.Observe(99, 2, Start.AddSeconds(4), seen: applied));
    }

    [Theory]
    [InlineData(SimAction.Innovation, 6)]
    [InlineData(SimAction.Veneration, 6)]
    [InlineData(SimAction.GreatStrides, 5)]
    [InlineData(SimAction.Manipulation, 10)]
    [InlineData(SimAction.WasteNot, 6)]
    [InlineData(SimAction.WasteNot2, 10)]
    [InlineData(SimAction.MuscleMemory, 7)]
    public void The_simulator_and_confirmation_gate_agree_on_Primed_durations(SimAction action, int turns)
    {
        var settings = new SimSettings(791, 60, 11250, 31500, 332, 346, 100);
        var before = SimState.Start(settings);
        before.Durability = 35;
        Assert.True(RaphaelSim.TryUse(before, action, CraftCondition.Primed, settings, out var after));
        var applied = action switch
        {
            SimAction.Innovation => after.Innovation,
            SimAction.Veneration => after.Veneration,
            SimAction.GreatStrides => after.GreatStrides,
            SimAction.Manipulation => after.Manipulation,
            SimAction.MuscleMemory => after.MuscleMemory,
            _ => after.WasteNot,
        };
        Assert.Equal(turns, applied);
        Assert.Equal(RaphaelSim.BuffDuration(action, CraftCondition.Primed), applied);
        if (action == SimAction.Manipulation) Assert.Equal(before.Durability, after.Durability);
    }


    [Fact]
    public void A_manual_step_after_a_rejected_touch_cannot_authorise_the_next_combo_action()
    {
        var gate = new CraftActionGate(new CraftResult(90, 99));
        Assert.Equal(CraftActionDecision.Ready, gate.Observe(99, 1, Start));
        Assert.True(gate.Begin(RaphaelSim.Id(SimAction.BasicTouch), Start));
        gate.Rejected();
        Assert.Equal(CraftActionDecision.Wait, gate.Observe(99, 2, Start.AddSeconds(1)));
        Assert.False(gate.Begin(RaphaelSim.Id(SimAction.StandardTouch), Start.AddSeconds(2)));
        Assert.Equal(CraftActionDecision.Stop, gate.Observe(99, 2, Start.AddSeconds(6)));
    }

    [Fact]
    public void A_late_terminal_receipt_can_still_resolve_an_ambiguous_submission()
    {
        var gate = new CraftActionGate(new CraftResult(90, 99));
        Assert.Equal(CraftActionDecision.Ready, gate.Observe(99, 1, Start));
        Assert.True(gate.Begin(RaphaelSim.Id(SimAction.BasicSynthesis), Start));
        gate.Rejected();
        Assert.Equal(CraftActionDecision.Wait, gate.Observe(99, 1, Start.AddSeconds(2)));
        Assert.Equal(CraftActionDecision.Result, gate.Observe(0, -1, Start.AddSeconds(3), open: false));
    }
}
