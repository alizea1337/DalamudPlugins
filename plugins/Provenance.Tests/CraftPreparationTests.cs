using System;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Crafting;
using Xunit;

namespace Provenance.Tests;

public sealed class CraftPreparationTests
{
    private static readonly DateTime Start = new(2026, 12, 2, 17, 38, 15, DateTimeKind.Utc);
    private static readonly uint Alchemist = Job.Alchemist.ClassJobId();
    private static readonly int[] RotationStats = [5933, 5470, 645];

    [Theory]
    [InlineData(16u)] // Miner
    [InlineData(17u)] // Botanist, as in the Calamus Root report
    [InlineData(18u)] // Fisher
    public void Return_to_the_recipe_job_before_using_its_saved_rotation(uint gatheringJob)
    {
        var preparation = new CraftPreparation();
        Assert.Equal(CraftReadiness.EquipJob, preparation.Check(gatheringJob, Alchemist, [0, 0, 0], RotationStats, Start));
        Assert.Equal(CraftReadiness.UseRotation, preparation.Check(Alchemist, Alchemist, RotationStats, RotationStats, Start.AddSeconds(3)));
    }

    [Fact]
    public void Identical_stats_on_another_crafting_job_cannot_authorise_the_recipe()
    {
        var preparation = new CraftPreparation();
        Assert.Equal(CraftReadiness.EquipJob, preparation.Check(Job.Culinarian.ClassJobId(), Alchemist, RotationStats, RotationStats, Start));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Missing_or_continually_changing_stats_have_one_deadline(bool missing)
    {
        var preparation = new CraftPreparation();
        for (var second = 0; second <= 15; second++)
        {
            int[] stats = missing ? [0, 0, 0] : [5500 + second, 5000, 620];
            var decision = preparation.Check(Alchemist, Alchemist, stats, RotationStats, Start.AddSeconds(second));
            Assert.Equal(second < 15 ? CraftReadiness.Wait : CraftReadiness.Unavailable, decision);
        }
    }

    [Fact]
    public void The_next_recipe_of_the_same_class_with_the_same_stats_is_planned_at_once()
    {
        var preparation = new CraftPreparation();
        Assert.Equal(CraftReadiness.PlanRotation, preparation.Check(Alchemist, Alchemist, [5933, 5470, 645], null, Start, (Alchemist, RotationStats)));
    }

    [Fact]
    public void A_recipe_after_a_change_of_stats_or_class_still_waits_for_them_to_settle()
    {
        int[] changed = [5605, 4932, 345];
        (uint, int[]) lastPlan = (Alchemist, RotationStats);
        var stats = new CraftPreparation();
        Assert.Equal(CraftReadiness.Wait, stats.Check(Alchemist, Alchemist, changed, null, Start, lastPlan));
        Assert.Equal(CraftReadiness.Wait, stats.Check(Alchemist, Alchemist, changed, null, Start.AddSeconds(1.4), lastPlan));
        Assert.Equal(CraftReadiness.PlanRotation, stats.Check(Alchemist, Alchemist, changed, null, Start.AddSeconds(1.5), lastPlan));

        // The same numbers, but they were another class's.
        var job = new CraftPreparation();
        var culinarian = Job.Culinarian.ClassJobId();
        Assert.Equal(CraftReadiness.Wait, job.Check(culinarian, culinarian, RotationStats, null, Start, lastPlan));
        Assert.Equal(CraftReadiness.PlanRotation, job.Check(culinarian, culinarian, RotationStats, null, Start.AddSeconds(1.5), lastPlan));

        // The class isn't known yet while it loads.
        Assert.Equal(CraftReadiness.Wait, new CraftPreparation().Check(0, Alchemist, RotationStats, null, Start, lastPlan));
    }

    [Fact]
    public void A_job_still_loading_cannot_reuse_old_stats_or_count_as_time_settled()
    {
        var preparation = new CraftPreparation();
        Assert.Equal(CraftReadiness.Wait, preparation.Check(0, Alchemist, RotationStats, RotationStats, Start));
        int[] changed = [5605, 4932, 345];
        Assert.Equal(CraftReadiness.Wait, preparation.Check(Alchemist, Alchemist, changed, RotationStats, Start.AddSeconds(1)));
        Assert.Equal(CraftReadiness.Wait, preparation.Check(0, Alchemist, changed, RotationStats, Start.AddSeconds(2)));
        Assert.Equal(CraftReadiness.Wait, preparation.Check(Alchemist, Alchemist, changed, RotationStats, Start.AddSeconds(3)));
        Assert.Equal(CraftReadiness.Wait, preparation.Check(Alchemist, Alchemist, changed, RotationStats, Start.AddSeconds(4)));
        Assert.Equal(CraftReadiness.PlanRotation, preparation.Check(Alchemist, Alchemist, changed, RotationStats, Start.AddSeconds(4.5)));
    }

    [Fact]
    public void A_submitted_gearset_or_recipe_waits_for_its_own_id_until_the_deadline()
    {
        var deadline = Start.AddSeconds(10);
        var request = new CraftSetupRequest(Alchemist, Start, TimeSpan.FromSeconds(10));
        const uint botanist = 17;
        Assert.Equal(CraftSetupProgress.Waiting, request.Observe(null, Start));
        Assert.Equal(CraftSetupProgress.Waiting, request.Observe(botanist, Start.AddSeconds(9)));
        Assert.Equal(CraftSetupProgress.TimedOut, request.Observe(botanist, deadline));
        Assert.Equal(CraftSetupProgress.Applied, request.Observe(Alchemist, deadline));
    }

    [Fact]
    public void Opening_the_mission_notebook_is_acknowledged_before_selecting_its_recipe()
    {
        var deadline = Start.AddSeconds(12);
        var open = new CraftSetupRequest(null, Start, TimeSpan.FromSeconds(12));
        var select = new CraftSetupRequest(37820, Start.AddSeconds(1), TimeSpan.FromSeconds(12));
        Assert.Equal(CraftSetupProgress.Waiting, open.Observe(null, Start));
        Assert.Equal(CraftSetupProgress.TimedOut, open.Observe(null, deadline));
        Assert.Equal(CraftSetupProgress.Applied, open.Observe(0, Start.AddSeconds(1)));
        Assert.Equal(CraftSetupProgress.Waiting, select.Observe(37822, Start.AddSeconds(2)));
        Assert.Equal(CraftSetupProgress.Applied, select.Observe(37820, Start.AddSeconds(3)));
    }

    [Fact]
    public void A_late_acceptance_gets_its_full_confirmation_window()
    {
        var accepted = Start.AddSeconds(12.5);
        var request = new CraftSetupRequest(Alchemist, accepted, TimeSpan.FromSeconds(15));
        Assert.Equal(CraftSetupProgress.Waiting, request.Observe(17, Start.AddSeconds(16)));
        Assert.Equal(CraftSetupProgress.Applied, request.Observe(Alchemist, Start.AddSeconds(16)));
        Assert.Equal(CraftSetupProgress.TimedOut, request.Observe(17, accepted.AddSeconds(15)));
    }

    [Fact]
    public void The_first_response_cannot_release_an_outstanding_retry()
    {
        var retry = new CraftSetupRequest(37820, Start, TimeSpan.FromSeconds(10), Repeated: true);
        Assert.Equal(CraftSetupProgress.Waiting, retry.Observe(37820, Start.AddSeconds(2)));
        Assert.Equal(CraftSetupProgress.Applied, retry.Observe(37820, Start.AddSeconds(10)));
        Assert.Equal(CraftSetupProgress.TimedOut, retry.Observe(37822, Start.AddSeconds(10)));
    }

    [Fact]
    public void Reopening_a_confirmed_mission_list_preserves_the_unanswered_row_selection()
    {
        var setup = new MissionRecipeSetup(Start);
        Assert.True(setup.TrySubmit(MissionRecipeInput.OpenList, Start, out var repeatOpen));
        Assert.False(repeatOpen);
        setup.Confirm(MissionRecipeInput.OpenList);
        Assert.True(setup.TrySubmit(MissionRecipeInput.SelectRow, Start.AddSeconds(1), out var repeatRow));
        Assert.False(repeatRow);
        Assert.True(setup.TrySubmit(MissionRecipeInput.OpenList, Start.AddSeconds(14), out repeatOpen));
        Assert.False(repeatOpen);
        setup.Confirm(MissionRecipeInput.OpenList);
        Assert.True(setup.TrySubmit(MissionRecipeInput.SelectRow, Start.AddSeconds(15), out repeatRow));
        Assert.True(repeatRow);
        Assert.False(setup.TrySubmit(MissionRecipeInput.OpenList, Start.AddSeconds(16), out _));
        Assert.False(setup.TrySubmit(MissionRecipeInput.SelectRow, Start.AddSeconds(16), out _));
    }

    [Fact]
    public void A_mission_setup_has_a_last_submission_time_even_with_unused_inputs()
    {
        var setup = new MissionRecipeSetup(Start);
        Assert.False(setup.TrySubmit(MissionRecipeInput.OpenList, Start.AddMinutes(2), out _));
        Assert.False(setup.TrySubmit(MissionRecipeInput.SelectRow, Start.AddMinutes(2), out _));
    }
}
