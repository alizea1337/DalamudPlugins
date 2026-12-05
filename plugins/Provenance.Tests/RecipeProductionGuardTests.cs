using System;
using Provenance.Modules.Orders.Logic;
using Xunit;

namespace Provenance.Tests;

public sealed class RecipeProductionGuardTests
{
    private static readonly DateTime Start = new(2026, 1, 1);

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
