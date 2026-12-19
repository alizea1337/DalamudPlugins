using System;
using Provenance.Core.Logic.Crafting;
using Xunit;

namespace Provenance.Tests;

public sealed class CraftRepairTests
{
    private static readonly DateTime Start = new(2026, 12, 12, 16, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Going_to_the_next_recipe_archives_the_confirmed_result_before_the_step_changes(bool repaired)
    {
        var craft = new CraftProgress();
        craft.Go(repaired ? CraftStep.Repair : CraftStep.AfterCraft);
        craft.Go(CraftStep.NextRecipe, done: 1, total: 1);
        Assert.Equal(CraftStep.NextRecipe, craft.Step);
        Assert.True(craft.LogClosePending);
        craft.StartRecipe();
        Assert.False(craft.LogClosePending);
        craft.Fail("Missing HQ material");
        Assert.False(craft.LogClosePending);
    }

    [Fact]
    public void The_outgoing_recipe_count_decides_whether_cleanup_is_pending_before_the_step_changes()
    {
        var craft = new CraftProgress();
        craft.Go(CraftStep.AfterCraft);
        craft.Go(CraftStep.NextRecipe, done: 1, total: 2);
        Assert.False(craft.LogClosePending);
        craft.Go(CraftStep.Repair);
        craft.Go(CraftStep.NextRecipe, done: 2, total: 2);
        Assert.True(craft.LogClosePending);
        craft.Go(CraftStep.Finished);
        craft.Go(CraftStep.NextRecipe, done: 2, total: 2);
        Assert.False(craft.LogClosePending);
    }

    [Fact]
    public void A_yield_waits_for_the_archive_then_leaves_stance_before_pausing()
    {
        var craft = new CraftProgress();
        craft.Go(CraftStep.AfterCraft);
        craft.RequestYield();
        Assert.Equal(RepairStep.NextRecipe, CraftRepair.AfterCraft(RepairStep.NextRecipe,
            craft.PauseRequested, craft.LeaveStanceOnPause, () => false));
        craft.Go(CraftStep.NextRecipe, done: 1, total: 1);
        var archived = false;
        Assert.True(craft.ArchiveAndPauseIfRequested(
            () => { Assert.Equal(CraftStep.NextRecipe, craft.Step); archived = true; },
            () => { Assert.True(archived); return true; }));
        Assert.Equal(CraftStep.LeaveStance, craft.Step);
        Assert.True(craft.LogClosePending);
        craft.Go(craft.AfterLeave);
        Assert.Equal(CraftStep.Paused, craft.Step);
        Assert.False(craft.LogClosePending);
    }

    [Fact]
    public void Archiving_without_a_yield_can_continue_without_inspecting_the_notebook()
    {
        var craft = new CraftProgress();
        craft.Go(CraftStep.NextRecipe, done: 1, total: 1);
        var archives = 0;
        Assert.False(craft.ArchiveAndPauseIfRequested(() => archives++,
            () => throw new InvalidOperationException("No pause was requested.")));
        Assert.Equal(1, archives);
        Assert.Equal(CraftStep.NextRecipe, craft.Step);
    }

    [Fact]
    public void A_failure_during_final_repair_still_blocks_travel()
    {
        var craft = new CraftProgress();
        craft.Go(CraftStep.Repair);
        craft.Fail("Final repair failed", done: 1, total: 1);
        Assert.Equal(CraftStep.Failed, craft.Step);
        Assert.True(craft.LogClosePending);
    }

    [Fact]
    public void Skipping_an_unavailable_recipe_keeps_an_outstanding_close_but_never_creates_one()
    {
        var craft = new CraftProgress();
        craft.Go(CraftStep.NextRecipe);
        craft.Go(CraftStep.NextRecipe);
        Assert.False(craft.LogClosePending);
        craft.Go(CraftStep.AfterCraft);
        craft.Go(CraftStep.NextRecipe, done: 1, total: 1);
        craft.Go(CraftStep.NextRecipe);
        craft.Go(CraftStep.NextRecipe);
        Assert.True(craft.LogClosePending);
    }

    [Theory]
    [InlineData(1, true)]  // The queue's last result archived: the open synthesis still holds the session.
    [InlineData(2, false)] // More of the recipe to make: ordinary setup, so a lingering synthesis lets go.
    public void A_synthesis_left_open_during_the_materia_check_after_the_last_archive_still_holds(int total, bool holds)
    {
        var craft = new CraftProgress();
        craft.Go(CraftStep.AfterCraft);
        craft.Go(CraftStep.NextRecipe, done: 1, total: total);
        craft.Go(CraftStep.Materia);
        craft.AfterLeave = CraftStep.Materia;
        craft.Go(CraftStep.LeaveStance);
        Assert.Equal(RepairReadiness.Wait, craft.Repair.Check(Start, pending: false, synthesis: true, quick: false, executing: false));
        craft.Fail("A synthesis is still open.");
        Assert.Equal(holds, craft.LogClosePending);
    }

    [Fact]
    public void The_materia_check_after_archiving_keeps_the_log_pending_only_until_stance_is_released()
    {
        var craft = new CraftProgress();
        craft.Go(CraftStep.AfterCraft);
        craft.Go(CraftStep.NextRecipe, done: 1, total: 1);
        craft.Go(CraftStep.Materia);
        Assert.True(craft.LogClosePending);
        craft.AfterLeave = CraftStep.Materia;
        craft.Go(CraftStep.LeaveStance);
        Assert.True(craft.LogClosePending);
        craft.Go(craft.AfterLeave);
        Assert.False(craft.LogClosePending);
        craft.Go(CraftStep.NextRecipe);
        craft.Go(CraftStep.Materia);
        Assert.False(craft.LogClosePending);
    }

    [Theory]
    [InlineData(true, false, false, false)] // The button was clicked but the window has not opened yet.
    [InlineData(false, true, false, false)] // Between synthesis actions.
    [InlineData(false, false, true, false)] // Quick synthesis.
    [InlineData(false, false, false, true)] // The window closed while the last action is still running.
    public void No_log_close_or_repair_until_synthesis_has_settled(bool pending, bool synthesis, bool quick, bool executing)
    {
        var repair = new CraftRepair();
        Assert.Equal(RepairReadiness.Wait, repair.Check(Start, pending, synthesis, quick, executing));
        Assert.Equal(RepairReadiness.Wait, repair.Check(Start.AddSeconds(40), pending, synthesis, quick, executing));
        Assert.Equal(RepairReadiness.Wait, repair.Check(Start.AddSeconds(40.2), false, false, false, false));
        Assert.Equal(RepairReadiness.Ready, repair.Check(Start.AddSeconds(41), false, false, false, false));
    }

    [Theory]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, true, false)]
    [InlineData(false, false, false, true)]
    public void A_blocked_synthesis_times_out_at_the_original_five_minute_deadline(bool pending, bool synthesis, bool quick, bool executing)
    {
        var guard = new CraftRepair();
        RepairReadiness Check(DateTime now) => guard.Check(now, pending, synthesis, quick, executing);

        var deadline = Start.AddMinutes(5);
        Assert.Equal(RepairReadiness.Wait, Check(Start));
        Assert.Equal(RepairReadiness.Wait, Check(deadline.AddMilliseconds(-1)));
        Assert.Equal(RepairReadiness.TimedOut, Check(deadline));
        Assert.Equal(RepairReadiness.TimedOut, Check(deadline.AddSeconds(1)));
    }

    [Fact]
    public void The_idle_log_can_be_closed_immediately_but_an_unfinished_synthesis_never_authorises_a_repair()
    {
        var repair = new CraftRepair();
        Assert.Equal(RepairReadiness.Ready, repair.Check(Start, false, false, false, false));
        Assert.Equal(RepairReadiness.Wait, repair.Check(Start.AddSeconds(1), false, true, false, false));
        Assert.Equal(RepairReadiness.Wait, repair.Check(Start.AddSeconds(1.2), false, false, false, false));
        Assert.Equal(RepairReadiness.Wait, repair.Check(Start.AddSeconds(1.4), false, false, false, true));
        Assert.Equal(RepairReadiness.TimedOut, repair.Check(Start.AddMinutes(5).AddSeconds(1), false, true, false, false));
    }

    [Theory]
    [InlineData(true, true, true, false)]   // A stop supersedes a yield during the craft or its final repair.
    [InlineData(true, false, true, true)]   // A soft pause keeps the requested handover.
    [InlineData(true, true, false, true)]   // An extraction in progress keeps its own handover.
    [InlineData(false, true, true, false)]
    [InlineData(false, false, false, false)]
    public void Only_stopping_a_craft_cancels_an_existing_handover(bool requested, bool stopping, bool finishing, bool keep)
        => Assert.Equal(keep, CraftRepair.KeepHandover(requested, stopping, finishing));

    [Fact]
    public void A_pending_pause_or_gathering_window_waits_for_the_last_repair_only()
    {
        Assert.Equal(CraftHandoff.Pause, CraftRepair.Handoff(1, 2, pauseRequested: true));
        Assert.Equal(CraftHandoff.Continue, CraftRepair.Handoff(1, 2, pauseRequested: false));
        Assert.Equal(CraftHandoff.FinishRecipe, CraftRepair.Handoff(2, 2, pauseRequested: true));
        Assert.Equal(RepairStep.Repair, CraftRepair.Next(20, 19, recipeDone: true));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(20, 20)]
    [InlineData(20, 100)]
    public void Pausing_after_the_last_piece_with_no_repair_due_archives_before_checking_for_synthesis(int threshold, int condition)
    {
        var next = CraftRepair.Next(threshold, condition, recipeDone: true);
        var step = CraftRepair.AfterCraft(next, pauseRequested: true, leaveStanceOnPause: false,
            () => throw new InvalidOperationException("A plain pause must not start a synthesis wait."));
        Assert.Equal(RepairStep.ArchiveAndPause, step);
    }

    [Fact]
    public void A_repair_handover_or_continuation_still_waits_for_quick_synthesis()
    {
        var guard = new CraftRepair();
        bool Busy() => guard.Check(Start, false, false, true, false) == RepairReadiness.Wait;
        var repair = CraftRepair.Next(20, 19, recipeDone: true);
        var repeat = CraftRepair.Next(20, 20, recipeDone: false);
        var finished = CraftRepair.Next(20, 20, recipeDone: true);
        Assert.Equal(RepairStep.Wait, CraftRepair.AfterCraft(repair, pauseRequested: true, leaveStanceOnPause: false, Busy));
        Assert.Equal(RepairStep.Wait, CraftRepair.AfterCraft(repeat, pauseRequested: true, leaveStanceOnPause: false, Busy));
        Assert.Equal(RepairStep.Wait, CraftRepair.AfterCraft(repeat, pauseRequested: false, leaveStanceOnPause: false, Busy));
        Assert.Equal(RepairStep.Wait, CraftRepair.AfterCraft(finished, pauseRequested: false, leaveStanceOnPause: false, Busy));
        Assert.Equal(RepairStep.Wait, CraftRepair.AfterCraft(finished, pauseRequested: true, leaveStanceOnPause: true, Busy));
    }

    [Fact]
    public void Settling_the_window_releases_the_original_repair_handover_or_repeat()
    {
        var guard = new CraftRepair();
        var now = Start;
        bool Busy() => guard.Check(now, false, false, now == Start, false) != RepairReadiness.Ready;
        Assert.Equal(RepairStep.Wait, CraftRepair.AfterCraft(RepairStep.Repair, true, false, Busy));
        now = Start.AddMilliseconds(599);
        Assert.Equal(RepairStep.Wait, CraftRepair.AfterCraft(RepairStep.Repair, true, false, Busy));
        now = Start.AddMilliseconds(600);
        Assert.Equal(RepairStep.Repair, CraftRepair.AfterCraft(RepairStep.Repair, true, false, Busy));
        Assert.Equal(RepairStep.NextRecipe, CraftRepair.AfterCraft(RepairStep.NextRecipe, true, true, Busy));
        Assert.Equal(RepairStep.Ready, CraftRepair.AfterCraft(RepairStep.Ready, false, false, Busy));
    }

    [Fact]
    public void A_stop_can_supersede_a_waiting_handover_even_at_the_synthesis_deadline()
    {
        var guard = new CraftRepair();
        var now = Start;
        var leave = true;
        var next = CraftRepair.Next(20, 20, recipeDone: true);
        var checks = 0;
        bool Busy()
        {
            checks++;
            return guard.Check(now, false, true, false, false) != RepairReadiness.Ready;
        }

        Assert.Equal(RepairStep.Wait, CraftRepair.AfterCraft(next, true, leave, Busy));
        Assert.Equal(1, checks);
        now = Start.AddMinutes(5);
        leave = CraftRepair.KeepHandover(leave, stopping: true, finishing: true);
        Assert.Equal(RepairStep.ArchiveAndPause, CraftRepair.AfterCraft(next, true, leave, Busy));
        Assert.Equal(1, checks);
    }

    [Fact]
    public void A_failed_final_repair_is_archived_before_pausing_and_cannot_repeat_on_resume()
    {
        Assert.Equal(RepairStep.Warn, CraftRepair.Failure(recipeDone: true));
        Assert.Equal(CraftHandoff.FinishRecipe, CraftRepair.Handoff(1, 1, pauseRequested: true));
        // NextRecipe archives the completed job and clears Current, leaving no target count.
        Assert.Equal(CraftHandoff.Pause, CraftRepair.Handoff(1, null, pauseRequested: true));
        Assert.Equal(CraftHandoff.Continue, CraftRepair.Handoff(1, null, pauseRequested: false));
    }

    [Fact]
    public void Repair_after_the_last_confirmed_item_then_advance_without_repeating_it()
    {
        Assert.Equal(RepairStep.Repair, CraftRepair.Next(20, 19.9f, recipeDone: true));
        Assert.Equal(RepairStep.NextRecipe, CraftRepair.Next(20, 100, recipeDone: true));
    }

    [Fact]
    public void When_repeating_only_below_threshold_gear_needs_a_repair()
    {
        Assert.Equal(RepairStep.Repair, CraftRepair.Next(20, 19, recipeDone: false));
        Assert.Equal(RepairStep.Ready, CraftRepair.Next(20, 20, recipeDone: false));
        Assert.Equal(RepairStep.Ready, CraftRepair.Next(0, 0, recipeDone: false));
        Assert.Equal(RepairStep.Ready, CraftRepair.Next(20, 100, recipeDone: false));
    }

    [Fact]
    public void Missing_dark_matter_after_the_last_craft_warns_without_failing_the_finished_order()
    {
        var repair = new CraftRepair();
        Assert.Equal(RepairReadiness.Ready, repair.BeforeInput(Start, sceneBusy: false, default));
        var deadline = CraftRepair.OnInput(Start, default);
        Assert.Equal(RepairReadiness.TimedOut, repair.BeforeInput(Start.AddSeconds(16), sceneBusy: false, deadline));
        Assert.Equal(RepairStep.Warn, CraftRepair.Failure(recipeDone: true));
        Assert.Equal(RepairStep.Fail, CraftRepair.Failure(recipeDone: false));
    }

    [Fact]
    public void A_blocked_repair_prompt_allows_a_finished_recipe_to_advance_and_the_next_job_to_check_its_own_gear()
    {
        Assert.Equal(RepairStep.Warn, CraftRepair.Failure(recipeDone: true));
        Assert.Equal(RepairStep.Fail, CraftRepair.Failure(recipeDone: false));
        Assert.Equal(RepairStep.Ready, CraftRepair.Next(20, 100, recipeDone: false));
    }

    [Fact]
    public void A_blocked_scene_times_out_even_without_an_input_deadline()
    {
        var repair = new CraftRepair();
        Assert.Equal(RepairReadiness.Wait, repair.BeforeInput(Start, sceneBusy: true, default));
        Assert.Equal(RepairReadiness.TimedOut, repair.BeforeInput(Start.AddSeconds(16), sceneBusy: false, default));
    }

    [Fact]
    public void A_late_first_input_gets_time_to_confirm_but_retries_cannot_extend_the_repair()
    {
        var repair = new CraftRepair();
        Assert.Equal(RepairReadiness.Wait, repair.BeforeInput(Start, sceneBusy: true, default));
        Assert.Equal(RepairReadiness.Ready, repair.BeforeInput(Start.AddSeconds(14), sceneBusy: false, default));
        var deadline = CraftRepair.OnInput(Start.AddSeconds(14), default);
        Assert.Equal(RepairReadiness.Ready, repair.BeforeInput(Start.AddSeconds(16), sceneBusy: false, deadline));
        deadline = CraftRepair.OnInput(Start.AddSeconds(16), deadline);
        Assert.Equal(RepairReadiness.TimedOut, repair.BeforeInput(Start.AddSeconds(30), sceneBusy: false, deadline));
    }

    [Fact]
    public void Resuming_with_other_gear_or_on_a_mount_never_defers_a_finished_job()
    {
        Assert.True(CraftRepair.SkipFinal(recipeDone: true, sameJob: false, mounted: false));
        Assert.True(CraftRepair.SkipFinal(recipeDone: true, sameJob: true, mounted: true));
        Assert.False(CraftRepair.SkipFinal(recipeDone: false, sameJob: true, mounted: true));
        Assert.False(CraftRepair.SkipFinal(recipeDone: true, sameJob: true, mounted: false));
    }
}
