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
    public void Repair_after_the_last_confirmed_item_then_advance_without_repeating_it()
    {
        Assert.Equal(RepairStep.Repair, CraftRepair.Next(20, 19.9f, recipeDone: true, queued: false, timedOut: false));
        Assert.Equal(RepairStep.NextRecipe, CraftRepair.Next(20, 100, recipeDone: true, queued: false, timedOut: false));
        Assert.Equal(RepairStep.NextRecipe, CraftRepair.Next(20, 100, recipeDone: true, queued: true, timedOut: false));
    }

    [Fact]
    public void When_repeating_only_below_threshold_gear_needs_a_repair()
    {
        Assert.Equal(RepairStep.Repair, CraftRepair.Next(20, 19, recipeDone: false, queued: false, timedOut: false));
        Assert.Equal(RepairStep.Ready, CraftRepair.Next(20, 20, recipeDone: false, queued: false, timedOut: false));
        Assert.Equal(RepairStep.Ready, CraftRepair.Next(0, 0, recipeDone: false, queued: false, timedOut: false));
        Assert.Equal(RepairStep.Ready, CraftRepair.Next(20, 100, recipeDone: false, queued: false, timedOut: true));
    }

    [Fact]
    public void Missing_dark_matter_after_the_last_craft_warns_without_failing_the_finished_order()
    {
        Assert.Equal(RepairStep.Warn, CraftRepair.Next(20, 1, recipeDone: true, queued: false, timedOut: true));
        Assert.Equal(RepairStep.Fail, CraftRepair.Next(20, 1, recipeDone: true, queued: true, timedOut: true));
        Assert.Equal(RepairStep.Fail, CraftRepair.Next(20, 1, recipeDone: false, queued: false, timedOut: true));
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
