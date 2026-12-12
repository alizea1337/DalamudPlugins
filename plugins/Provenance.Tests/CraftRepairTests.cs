using System;
using Provenance.Core.Logic.Crafting;
using Xunit;

namespace Provenance.Tests;

public sealed class CraftRepairTests
{
    private static readonly DateTime Start = new(2026, 12, 12, 16, 0, 0, DateTimeKind.Utc);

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
    public void Stopping_after_the_last_confirmed_piece_can_archive_even_with_an_open_synthesis(int threshold, int condition)
    {
        var next = CraftRepair.Next(threshold, condition, recipeDone: true);
        Assert.True(CraftRepair.CanArchiveOnPause(next, pauseRequested: true, leaveStanceOnPause: false));
    }

    [Fact]
    public void Only_a_plain_pause_can_archive_without_waiting_for_synthesis()
    {
        var repair = CraftRepair.Next(20, 19, recipeDone: true);
        var repeat = CraftRepair.Next(20, 20, recipeDone: false);
        var finished = CraftRepair.Next(20, 20, recipeDone: true);
        Assert.False(CraftRepair.CanArchiveOnPause(repair, pauseRequested: true, leaveStanceOnPause: false));
        Assert.False(CraftRepair.CanArchiveOnPause(repeat, pauseRequested: true, leaveStanceOnPause: false));
        Assert.False(CraftRepair.CanArchiveOnPause(repeat, pauseRequested: false, leaveStanceOnPause: false));
        Assert.False(CraftRepair.CanArchiveOnPause(finished, pauseRequested: false, leaveStanceOnPause: false));
        Assert.False(CraftRepair.CanArchiveOnPause(finished, pauseRequested: true, leaveStanceOnPause: true));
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
