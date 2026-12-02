using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Crafting;
using Xunit;

namespace Provenance.Tests;

public sealed class CraftAvailabilityTests
{
    [Fact]
    public void A_blocked_job_leaves_other_work_available_and_gets_a_retry_after_gathering()
    {
        var jobs = new CraftAvailability();
        jobs.Begin(betweenWindows: true);
        Assert.True(jobs.Defer(Job.Alchemist, "No alchemist gearset."));
        Assert.False(jobs.CanTry(Job.Alchemist));
        Assert.True(jobs.CanTry(Job.Weaver));
        Assert.True(jobs.BetweenWindows);
        jobs.RetryDeferred();
        Assert.True(jobs.CanTry(Job.Alchemist));
    }

    [Fact]
    public void The_final_order_tries_again_then_runs_other_ready_recipes_before_reporting_the_blocker()
    {
        var jobs = new CraftAvailability();
        jobs.Begin(betweenWindows: true);
        jobs.Defer(Job.Alchemist, "Switch refused during gathering.");
        jobs.FinalPass();
        Assert.True(jobs.CanTry(Job.Alchemist));
        Assert.False(jobs.ReadyRecipesOnly);
        Assert.True(jobs.Defer(Job.Alchemist, "Save an alchemist gearset."));
        Assert.True(jobs.ReadyRecipesOnly);
        Assert.True(jobs.CanTry(Job.Weaver));
        Assert.False(jobs.CanTry(Job.Alchemist));
        jobs.FinalPass();
        Assert.Equal("Save an alchemist gearset.", jobs.BlockedReason);
        Assert.False(jobs.BetweenWindows);
    }

    [Fact]
    public void A_new_expedition_keeps_its_normal_failure_handling()
    {
        var jobs = new CraftAvailability();
        jobs.FinalPass();
        jobs.Defer(Job.Alchemist, "Wrong job.");
        jobs.Begin(betweenWindows: false);
        Assert.True(jobs.CanTry(Job.Alchemist));
        Assert.False(jobs.Defer(Job.Alchemist, "Wrong job."));
        Assert.False(jobs.ReadyRecipesOnly);
    }
}
