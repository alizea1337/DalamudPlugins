using System;
using System.Collections.Generic;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Combat;
using Provenance.Core.Logic.Crafting;
using Provenance.Core.Logic.Inventory;
using Provenance.Core.Logic.Planning;
using Provenance.Modules.Orders.Logic;
using Xunit;

namespace Provenance.Tests;

public sealed class RecipeProductionGuardTests
{
    private static readonly DateTime Start = new(2026, 1, 1);

    [Theory]
    [InlineData("steady")]
    [InlineData("vendor")]
    [InlineData("bell")]
    [InlineData("scrips")]
    [InlineData("last slot")]
    [InlineData("ordinary")]
    public void A_quality_wait_cannot_turn_a_space_craft_into_a_shopping_trip(string change)
    {
        var recipe = new RecipeInfo(101, 501, Job.Alchemist, 50, 0, 1, false,
            [new(201, 2), new(202, 2)], RequiredQuality: 150);
        var product = new PlanLine { Recipe = recipe, ItemId = 501, Supply = Supply.Craft, Needed = 1, Crafts = 1 };
        var material = new PlanLine { ItemId = 201, Needed = 2, FromStock = change is "vendor" or "ordinary" ? 1 : 2, Supply = Supply.Vendor };
        var plan = new Plan(new() { [501] = product, [201] = material }, [product], []);
        var held = new Dictionary<uint, int> { [201] = 2, [202] = 2 };
        var stock = new RecipeStock(held, true, null, bagsHq: new Dictionary<uint, int>());
        var bags = new BagSpace(4, 2, _ => 999, _ => true);
        var guard = new SpaceCraft(recipe.RecipeId);
        Assert.True(guard.Check(recipe, stock, bags));
        if (change == "last slot") bags = bags with { Free = 3 };
        if (change == "bell")
            stock = new RecipeStock(new Dictionary<uint, int> { [201] = 1, [202] = 2 }, true,
                new Dictionary<uint, int> { [201] = 1 }, bagsHq: new Dictionary<uint, int>());
        bool Check(RecipeInfo? next) => guard.Check(next, stock, bags);
        var actual = RecipeProductionGuard.AfterQuality(change == "ordinary" ? null : Check, stock, plan, change == "scrips");
        Assert.Equal(change switch
        {
            "ordinary" => RecipeDispatch.Source,
            "steady" => RecipeDispatch.Craft,
            _ => RecipeDispatch.HandBack,
        }, actual);
        Assert.Equal(change is not ("ordinary" or "steady"), guard.Withdrawn);
    }

    [Fact]
    public void A_knockout_during_a_hosted_hunt_yield_holds_with_the_hunt_reason()
    {
        var guard = new RecipeProductionGuard();
        guard.RequestStop(Start, resumeAfterHunt: true);
        var calm = new CombatCalm(TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(1));
        calm.Begin(Start);
        Assert.Equal(ProductionAction.FinishHunt, guard.Next(Start, false, false, false, postDrop: true));
        calm.Interrupted(Start.AddSeconds(5), CalmInterruption.Knockout);
        Assert.False(calm.Expired(Start.AddMinutes(2)));
        Assert.Equal(ProductionAction.HuntTimedOut, guard.Next(Start.AddMinutes(2), false, false, false, postDrop: true));
        Assert.Contains("knocked out", calm.UnconfirmedReason);
    }

    [Fact]
    public void A_stop_waits_until_the_shop_has_settled_the_purchase_under_way()
    {
        var guard = new RecipeProductionGuard();
        Assert.Equal(ProductionAction.Run, guard.Next(Start, false, false, false, buying: true)); // nobody asked for a stop
        guard.RequestStop(Start);
        Assert.Equal(ProductionAction.FinishBuying, guard.Next(Start, false, false, false, buying: true));
        // The game's scene tasks go first: nothing is sent to the shop meanwhile.
        Assert.Equal(ProductionAction.Wait, guard.Next(Start.AddSeconds(40), true, false, false, buying: true));
        Assert.Equal(ProductionAction.FinishBuying, guard.Next(Start.AddSeconds(41), false, false, false, buying: true));
        Assert.Equal(ProductionAction.Stop, guard.Next(Start.AddSeconds(42), false, false, false, buying: false));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_purchase_that_never_settles_ends_the_stop_for_the_player_to_check(bool busy)
    {
        var guard = new RecipeProductionGuard();
        guard.RequestStop(Start);
        Assert.Equal(ProductionAction.BuyingTimedOut, guard.Next(Start.AddMinutes(2), busy, false, false, buying: true));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_busy_scene_after_the_drop_requires_review_even_while_yielding(bool stopping)
    {
        var guard = new RecipeProductionGuard();
        if (stopping) guard.RequestStop(Start);
        Assert.Equal(ProductionAction.Wait, guard.Next(Start, true, false, false, postDrop: true));
        Assert.Equal(ProductionAction.HuntTimedOut, guard.Next(Start.AddSeconds(30), true, false, false, postDrop: true));
    }

    [Fact]
    public void A_sale_or_pause_request_finishes_only_the_post_drop_check()
    {
        var guard = new RecipeProductionGuard();
        guard.RequestStop(Start);
        Assert.Equal(ProductionAction.FinishHunt, guard.Next(Start, false, false, false, postDrop: true));
    }

    [Fact]
    public void A_non_resuming_owner_releases_its_child_at_the_quiet_boundary()
    {
        var guard = new RecipeProductionGuard();
        guard.RequestStop(Start);
        Assert.Equal(ProductionAction.FinishHunt, guard.Next(Start, false, false, false, postDrop: true));
        Assert.Equal(ProductionAction.Wait, guard.AfterHuntTick(paused: false));
        Assert.Equal(ProductionAction.Stop, guard.AfterHuntTick(paused: true));
    }

    [Fact]
    public void Logbook_can_retain_the_quiet_hunter_for_resume()
    {
        var guard = new RecipeProductionGuard();
        guard.RequestStop(Start, resumeAfterHunt: true);
        Assert.Equal(ProductionAction.YieldHunt, guard.AfterHuntTick(paused: true));
    }

    [Fact]
    public void A_sale_request_during_a_defensive_fight_before_the_final_drop_waits_and_then_sells()
    {
        var guard = new RecipeProductionGuard();
        guard.RequestStop(Start, resumeAfterHunt: true);
        Assert.Equal(ProductionAction.FinishFight, guard.Next(Start, false, false, false, defending: true));
        Assert.Equal(ProductionAction.Wait, guard.AfterFightTick(defending: true, postDrop: false));
        Assert.Equal(ProductionAction.FinishFight, guard.Next(Start.AddSeconds(90), false, false, false, defending: true));
        Assert.Equal(ProductionAction.Stop, guard.AfterFightTick(defending: false, postDrop: false));
        Assert.Equal(ProductionAction.Stop, guard.Next(Start.AddSeconds(91), false, false, false, defending: false));
    }

    [Fact]
    public void A_defensive_fight_that_outlasts_the_limit_ends_terminal_rather_than_stopping()
    {
        var guard = new RecipeProductionGuard();
        guard.RequestStop(Start);
        Assert.Equal(ProductionAction.FinishFight, guard.Next(Start.AddSeconds(119), false, false, false, defending: true));
        Assert.Equal(ProductionAction.FightTimedOut, guard.Next(Start.AddMinutes(2), false, false, false, defending: true));
    }

    [Fact]
    public void A_busy_scene_during_a_defensive_fight_ends_terminal_after_the_scene_wait()
    {
        var guard = new RecipeProductionGuard();
        guard.RequestStop(Start);
        Assert.Equal(ProductionAction.Wait, guard.Next(Start, true, false, false, defending: true));
        Assert.Equal(ProductionAction.FightTimedOut, guard.Next(Start.AddSeconds(30), true, false, false, defending: true));
    }

    [Fact]
    public void A_defensive_fight_that_brings_the_last_drop_in_hands_over_to_the_post_drop_check()
    {
        var guard = new RecipeProductionGuard();
        guard.RequestStop(Start, resumeAfterHunt: true);
        Assert.Equal(ProductionAction.FinishFight, guard.Next(Start, false, false, false, defending: true));
        Assert.Equal(ProductionAction.Wait, guard.AfterFightTick(defending: false, postDrop: true));
        Assert.Equal(ProductionAction.FinishHunt, guard.Next(Start.AddSeconds(1), false, false, false, postDrop: true, defending: true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Without_a_stop_request_or_a_defensive_fight_nothing_changes(bool defending)
    {
        var running = new RecipeProductionGuard();
        Assert.Equal(ProductionAction.Run, running.Next(Start, false, false, false, defending: defending));
        Assert.Equal(ProductionAction.Wait, running.Next(Start, true, false, false, defending: defending));
        Assert.Equal(ProductionAction.SceneTimedOut, running.Next(Start.AddSeconds(30), true, false, false, defending: defending));

        var stopping = new RecipeProductionGuard();
        stopping.RequestStop(Start);
        Assert.Equal(ProductionAction.Stop, stopping.Next(Start, false, false, false, defending: false));
    }

    [Fact]
    public void Logbook_keeps_the_crafter_running_until_it_has_closed_the_log_even_after_archiving_the_result()
    {
        var guard = new RecipeProductionGuard();
        guard.RequestStop(Start, closeCraftingLog: true);
        Assert.Equal(ProductionAction.FinishCraft, guard.Next(Start, false, synthesis: true, fishing: false));
        Assert.Equal(ProductionAction.FinishCraft, guard.Next(Start.AddSeconds(4), false, false, false, finalRepair: true));
        Assert.Equal(ProductionAction.Wait, guard.Next(Start.AddSeconds(5), true, false, false));
        Assert.Equal(ProductionAction.FinishCraft, guard.Next(Start.AddSeconds(6), false, false, false));
        Assert.Equal(ProductionAction.Stop, guard.Next(Start.AddSeconds(7), false, false, false, craftReleased: true));
    }

    [Fact]
    public void A_handoff_that_catches_an_already_failed_crafter_preserves_the_failure()
    {
        var guard = new RecipeProductionGuard();
        guard.RequestStop(Start, closeCraftingLog: true);
        Assert.Equal(ProductionAction.Stop, guard.Next(Start, false, false, false, craftReleased: true));
        var craft = new CraftProgress();
        Assert.False(guard.CraftNeedsReview(craft.BatchStatus));
        craft.Go(CraftStep.Materia);
        craft.Fail("Extraction failed");
        Assert.False(craft.LogClosePending);
        Assert.True(guard.CraftNeedsReview(craft.BatchStatus));
    }

    [Fact]
    public void The_batch_observes_one_frame_without_exposing_the_live_crafter()
    {
        var guard = new RecipeProductionGuard();
        var craft = new CraftProgress { AfterLeave = CraftStep.Finished };
        craft.Go(CraftStep.LeaveStance);
        Assert.Null(craft.CloseFailure(Start));
        var closing = craft.BatchStatus;
        craft.Fail(Assert.IsType<string>(craft.CloseFailure(Start.AddSeconds(10))));

        Assert.False(guard.CraftNeedsReview(closing, batch: true));
        Assert.Equal(ProductionAction.Wait, guard.Next(Start.AddSeconds(1), true, false, false, logbookCraft: closing));
        Assert.True(guard.CraftNeedsReview(craft.BatchStatus, batch: true));
        Assert.Equal(ProductionAction.Stop, guard.Next(Start.AddSeconds(10), true, false, false, logbookCraft: craft.BatchStatus));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_real_close_failure_holds_an_ordinary_batch_at_a_job_change_or_at_queue_end(bool jobChange)
    {
        var guard = new RecipeProductionGuard();
        Assert.False(guard.Stopping);
        var craft = new CraftProgress { AfterLeave = jobChange ? CraftStep.SwitchJob : CraftStep.Finished };
        craft.Go(CraftStep.LeaveStance);
        Assert.False(guard.CraftNeedsReview(craft.BatchStatus, batch: true));
        Assert.Null(craft.CloseFailure(Start));
        craft.Fail(Assert.IsType<string>(craft.CloseFailure(Start.AddSeconds(10))));
        Assert.False(guard.CraftNeedsReview(craft.BatchStatus));
        Assert.True(guard.CraftNeedsReview(craft.BatchStatus, batch: true));
        // The failure can land between the run's half-second stage checks, just before a busy scene.
        Assert.Equal(ProductionAction.Stop, guard.Next(Start.AddSeconds(10), true, false, false, craftReleased: true, logbookCraft: craft.BatchStatus));
        Assert.Equal("Couldn't close the crafting log.", craft.Failure);
    }

    [Fact]
    public void A_busy_scene_during_the_last_close_holds_the_batch_even_without_a_handoff()
    {
        var guard = new RecipeProductionGuard();
        var craft = new CraftProgress { AfterLeave = CraftStep.Finished };
        craft.Go(CraftStep.LeaveStance);
        Assert.Equal(ProductionAction.Wait, guard.Next(Start, true, false, false, logbookCraft: craft.BatchStatus));
        Assert.Equal(ProductionAction.CloseTimedOut, guard.Next(Start.AddSeconds(30), true, false, false, logbookCraft: craft.BatchStatus));
    }

    [Fact]
    public void Closing_for_setup_or_upkeep_keeps_the_ordinary_scene_timeout()
    {
        foreach (var next in new[] { CraftStep.SwitchJob, CraftStep.Repair, CraftStep.Consumables, CraftStep.Materia })
        {
            var guard = new RecipeProductionGuard();
            var craft = new CraftProgress { AfterLeave = next };
            craft.Go(CraftStep.LeaveStance);
            Assert.True(craft.LogClosePending);
            Assert.Equal(ProductionAction.Wait, guard.Next(Start, true, false, false, logbookCraft: craft.BatchStatus));
            Assert.Equal(ProductionAction.SceneTimedOut,
                guard.Next(Start.AddSeconds(30), true, false, false, logbookCraft: craft.BatchStatus));
        }
    }

    [Fact]
    public void An_open_synthesis_during_a_job_change_does_not_turn_an_ordinary_batch_failure_into_a_blocked_close()
    {
        var guard = new RecipeProductionGuard();
        var craft = new CraftProgress { AfterLeave = CraftStep.SwitchJob };
        craft.Go(CraftStep.LeaveStance);
        Assert.Equal(RepairReadiness.Wait, craft.Repair.Check(Start, false, true, false, false));
        Assert.Equal(RepairReadiness.TimedOut, craft.Repair.Check(Start.AddMinutes(5), false, true, false, false));
        craft.Fail(craft.BatchStatus.CloseTimeoutMessage);

        Assert.Contains("synthesis", craft.Failure);
        Assert.False(guard.CraftNeedsReview(craft.BatchStatus, batch: true));
        Assert.Equal(ProductionAction.Wait, guard.Next(Start.AddMinutes(5), true, false, false, logbookCraft: craft.BatchStatus));
        guard.RequestStop(Start.AddMinutes(5), closeCraftingLog: true);
        Assert.True(guard.CraftNeedsReview(craft.BatchStatus, batch: true));
    }

    [Fact]
    public void A_synthesis_still_open_at_the_end_of_the_queue_holds_the_batch()
    {
        var guard = new RecipeProductionGuard();
        var craft = new CraftProgress { AfterLeave = CraftStep.Finished };
        craft.Go(CraftStep.LeaveStance);
        Assert.Equal(RepairReadiness.Wait, craft.Repair.Check(Start, false, true, false, false));
        Assert.Equal(RepairReadiness.TimedOut, craft.Repair.Check(Start.AddMinutes(5), false, true, false, false));
        craft.Fail(craft.BatchStatus.CloseTimeoutMessage);
        Assert.True(guard.CraftNeedsReview(craft.BatchStatus, batch: true));
    }

    [Fact]
    public void A_busy_scene_after_credit_can_block_the_batch_before_the_log_close_step_starts()
    {
        var guard = new RecipeProductionGuard();
        Assert.Equal(ProductionAction.Wait, guard.Next(Start, true, false, false, finalRepair: true));
        Assert.Equal(ProductionAction.SceneTimedOut, guard.Next(Start.AddSeconds(30), true, false, false, finalRepair: true));
        Assert.True(RecipeProductionGuard.ReviewTimeout(synthesis: false, fishing: false, craftingBatch: true, finalRepair: true));
        Assert.False(RecipeProductionGuard.ReviewTimeout(synthesis: false, fishing: false, craftingBatch: false, finalRepair: true));
        Assert.False(RecipeProductionGuard.ReviewTimeout(synthesis: false, fishing: false, craftingBatch: true, finalRepair: false));
    }

    [Fact]
    public void A_busy_scene_after_successful_close_does_not_hold_setup_for_the_next_job()
    {
        var guard = new RecipeProductionGuard();
        var craft = new CraftProgress { AfterLeave = CraftStep.SwitchJob };
        craft.Go(CraftStep.LeaveStance);
        Assert.Equal(ProductionAction.Run, guard.Next(Start, false, false, false, logbookCraft: craft.BatchStatus));
        craft.Go(craft.AfterLeave);
        Assert.Equal(ProductionAction.Wait, guard.Next(Start.AddSeconds(1), true, false, false, logbookCraft: craft.BatchStatus));
        Assert.Equal(ProductionAction.SceneTimedOut, guard.Next(Start.AddSeconds(31), true, false, false, logbookCraft: craft.BatchStatus));
        Assert.False(RecipeProductionGuard.ReviewTimeout(synthesis: false, fishing: false, craftingBatch: true, finalRepair: false));
    }

    [Fact]
    public void Crafting_between_windows_does_not_start_the_shorter_gathering_departure_timer()
    {
        var guard = new RecipeProductionGuard();
        guard.RequestStop(Start, closeCraftingLog: true, gathering: true);
        Assert.False(guard.LeavingNode);
        Assert.Equal(ProductionAction.Wait, guard.Next(Start.AddSeconds(13), true, synthesis: true, fishing: false));
        Assert.Equal(ProductionAction.FinishCraft, guard.Next(Start.AddSeconds(14), false, synthesis: true, fishing: false));

        var atNode = new RecipeProductionGuard();
        atNode.RequestStop(Start, gathering: true);
        Assert.True(atNode.LeavingNode);
        Assert.False(atNode.CraftHandoffRequested);
    }

    [Fact]
    public void A_handoff_stalled_during_setup_reports_preparation_even_before_any_attempt_to_close_the_log()
    {
        foreach (var step in new[] { CraftStep.SwitchJob, CraftStep.OpenRecipe, CraftStep.Ingredients, CraftStep.Synthesize })
        {
            var guard = new RecipeProductionGuard();
            var craft = new CraftProgress();
            craft.Go(step);
            guard.RequestStop(Start, closeCraftingLog: true);
            craft.RequestYield();
            Assert.Equal(ProductionAction.Wait, guard.Next(Start, true, false, false, logbookCraft: craft.BatchStatus));
            Assert.Equal(ProductionAction.CloseTimedOut, guard.Next(Start.AddMinutes(2), true, false, false, logbookCraft: craft.BatchStatus));
            Assert.Equal("The game stayed busy while preparing this recipe.", craft.BatchStatus.CloseTimeoutMessage);
        }
    }

    [Fact]
    public void The_handoff_timeout_names_the_step_that_did_not_finish()
    {
        var craft = new CraftProgress();
        craft.Go(CraftStep.AfterCraft);
        Assert.Contains("synthesis", craft.BatchStatus.CloseTimeoutMessage);
        craft.Go(CraftStep.Repair);
        Assert.Contains("repair", craft.BatchStatus.CloseTimeoutMessage);
        craft.Go(CraftStep.Materia);
        Assert.Contains("Materia extraction", craft.BatchStatus.CloseTimeoutMessage);
        craft.Go(CraftStep.LeaveStance);
        Assert.Equal("Couldn't close the crafting log.", craft.BatchStatus.CloseTimeoutMessage);
        Assert.Equal(RepairReadiness.Wait, craft.Repair.Check(Start, false, true, false, false));
        Assert.Contains("synthesis", craft.BatchStatus.CloseTimeoutMessage);
        Assert.Equal(RepairReadiness.Ready, craft.Repair.Check(Start.AddSeconds(1), false, false, false, false));
        Assert.Equal("Couldn't close the crafting log.", craft.BatchStatus.CloseTimeoutMessage);
    }

    private static ProductionAction TickClose(RecipeProductionGuard guard, CraftProgress craft, int second, bool busy)
    {
        var now = Start.AddSeconds(second);
        return guard.Next(now, busy, false, false, logbookCraft: craft.ObserveScene(now, busy));
    }

    [Fact]
    public void The_log_close_counts_only_unblocked_time_across_busy_scenes()
    {
        var guard = new RecipeProductionGuard();
        var craft = new CraftProgress { AfterLeave = CraftStep.Finished };
        craft.Go(CraftStep.LeaveStance);

        Assert.Null(craft.CloseFailure(Start));
        Assert.Equal(ProductionAction.Wait, TickClose(guard, craft, 3, true));
        Assert.Equal(ProductionAction.Wait, TickClose(guard, craft, 12, true));
        Assert.Equal(ProductionAction.Run, TickClose(guard, craft, 17, false));
        Assert.Null(craft.CloseFailure(Start.AddSeconds(17)));
        Assert.Equal(ProductionAction.Wait, TickClose(guard, craft, 19, true));
        Assert.Equal(ProductionAction.Run, TickClose(guard, craft, 21, false));
        Assert.Null(craft.CloseFailure(Start.AddSeconds(25.9)));
        Assert.Equal("Couldn't close the crafting log.", craft.CloseFailure(Start.AddSeconds(26)));
    }

    [Fact]
    public void Intermittent_scenes_cannot_extend_the_last_close_beyond_two_minutes_even_without_a_handoff()
    {
        var guard = new RecipeProductionGuard();
        var craft = new CraftProgress { AfterLeave = CraftStep.Finished };
        craft.Go(CraftStep.LeaveStance);
        Assert.Null(craft.CloseFailure(Start));
        for (var second = 1; second < 100; second += 25)
        {
            Assert.Equal(ProductionAction.Wait, TickClose(guard, craft, second, true));
            Assert.Equal(ProductionAction.Run, TickClose(guard, craft, second + 24, false));
            Assert.Null(craft.CloseFailure(Start.AddSeconds(second + 24)));
        }
        Assert.Equal(ProductionAction.Wait, TickClose(guard, craft, 101, true));
        Assert.Equal(ProductionAction.Wait, TickClose(guard, craft, 119, true));
        Assert.Equal(ProductionAction.CloseTimedOut, TickClose(guard, craft, 120, true));
    }

    [Fact]
    public void A_blocked_logbook_handoff_expires_without_marking_the_craft_as_unconfirmed()
    {
        var guard = new RecipeProductionGuard();
        guard.RequestStop(Start, closeCraftingLog: true);
        var craft = new CraftProgress();
        craft.RequestYield();
        craft.Pause(logOpen: true);
        Assert.Null(craft.CloseFailure(Start));
        Assert.Equal(ProductionAction.Wait, TickClose(guard, craft, 1, true));
        Assert.Equal(ProductionAction.Wait, TickClose(guard, craft, 119, true));
        Assert.Equal(ProductionAction.CloseTimedOut, TickClose(guard, craft, 120, true));
    }

    [Fact]
    public void A_handoff_during_an_unconfirmed_synthesis_keeps_the_result_safeguard_and_original_deadline()
    {
        var guard = new RecipeProductionGuard();
        guard.RequestStop(Start, closeCraftingLog: true);
        Assert.Equal(ProductionAction.Wait, guard.Next(Start.AddSeconds(119), true, synthesis: true, fishing: false));
        Assert.Equal(ProductionAction.StopTimedOut, guard.Next(Start.AddMinutes(2), true, synthesis: true, fishing: false));
    }

    [Fact]
    public void Stopping_after_the_last_result_keeps_ticking_the_repair_without_reopening_synthesis()
    {
        var guard = new RecipeProductionGuard();
        guard.RequestStop(Start);
        Assert.Equal(ProductionAction.FinishCraft, guard.Next(Start, false, synthesis: true, fishing: false));
        Assert.Equal(ProductionAction.FinishCraft, guard.Next(Start.AddSeconds(1), false, false, false, finalRepair: true));
        Assert.Equal(ProductionAction.Wait, guard.Next(Start.AddSeconds(2), true, false, false, finalRepair: true));
        Assert.Equal(ProductionAction.Stop, guard.Next(Start.AddSeconds(3), false, false, false, finalRepair: false));
    }

    [Fact]
    public void The_final_repair_cannot_extend_the_stop_deadline_or_invalidate_a_confirmed_result()
    {
        var guard = new RecipeProductionGuard();
        guard.RequestStop(Start);
        Assert.Equal(ProductionAction.Stop, guard.Next(Start.AddMinutes(2), true, false, false, finalRepair: true));
    }

    [Fact]
    public void Stopping_an_errand_releases_it_immediately_even_in_a_busy_scene()
    {
        var guard = new RecipeProductionGuard();
        guard.RequestStop(Start);
        Assert.Equal(ProductionAction.Stop, guard.Next(Start, sceneBusy: true, synthesis: false, fishing: false));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Only_the_existing_craft_or_catch_runs_until_it_finishes(bool synthesis, bool fishing)
    {
        var guard = new RecipeProductionGuard();
        var action = synthesis ? ProductionAction.FinishCraft : ProductionAction.ReelIn;
        guard.RequestStop(Start);
        Assert.Equal(action, guard.Next(Start, false, synthesis, fishing));
        Assert.Equal(ProductionAction.Wait, guard.Next(Start.AddSeconds(1), true, synthesis, fishing));
        Assert.Equal(action, guard.Next(Start.AddSeconds(5), false, synthesis, fishing));
        Assert.Equal(ProductionAction.Stop, guard.Next(Start.AddSeconds(6), false, false, false));
    }

    [Fact]
    public void A_catch_that_never_reels_in_has_a_deadline_even_after_another_stop_request()
    {
        var guard = new RecipeProductionGuard();
        guard.RequestStop(Start);
        guard.RequestStop(Start.AddMinutes(1));
        Assert.Equal(ProductionAction.StopTimedOut, guard.Next(Start.AddMinutes(2), false, false, true));
    }

    [Fact]
    public void A_busy_scene_sends_no_work_and_times_out_only_after_an_uninterrupted_wait()
    {
        var guard = new RecipeProductionGuard();
        Assert.Equal(ProductionAction.Wait, guard.Next(Start, true, false, false));
        Assert.Equal(ProductionAction.Run, guard.Next(Start.AddSeconds(20), false, false, false));
        Assert.Equal(ProductionAction.Wait, guard.Next(Start.AddMinutes(1), true, false, false));
        Assert.Equal(ProductionAction.SceneTimedOut, guard.Next(Start.AddMinutes(2), true, false, false));
    }

    [Fact]
    public void Stopping_waits_for_an_active_synthesis_until_the_stop_deadline()
    {
        var guard = new RecipeProductionGuard();
        guard.RequestStop(Start);
        Assert.Equal(ProductionAction.Wait, guard.Next(Start, true, true, false));
        Assert.Equal(ProductionAction.Wait, guard.Next(Start.AddSeconds(40), true, true, false));
        Assert.Equal(ProductionAction.StopTimedOut, guard.Next(Start.AddMinutes(2), true, true, false));
    }
}
