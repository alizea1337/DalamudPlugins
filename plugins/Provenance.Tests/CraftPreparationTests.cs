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
        var request = new CraftSetupRequest(Alchemist, deadline);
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
        var open = new CraftSetupRequest(null, deadline);
        var select = new CraftSetupRequest(37820, deadline);
        Assert.Equal(CraftSetupProgress.Waiting, open.Observe(null, Start));
        Assert.Equal(CraftSetupProgress.TimedOut, open.Observe(null, deadline));
        Assert.Equal(CraftSetupProgress.Applied, open.Observe(0, Start.AddSeconds(1)));
        Assert.Equal(CraftSetupProgress.Waiting, select.Observe(37822, Start.AddSeconds(2)));
        Assert.Equal(CraftSetupProgress.Applied, select.Observe(37820, Start.AddSeconds(3)));
    }
}
