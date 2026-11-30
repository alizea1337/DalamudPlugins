using System.Collections.Generic;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Planning;
using Xunit;
using static Provenance.Tests.FakeCatalog;

namespace Provenance.Tests;

public sealed class ExactRecipePlanTests
{
    [Fact]
    public void A_locked_recipe_stays_blocked_even_when_another_job_a_vendor_and_stock_can_supply_it()
    {
        var catalog = new FakeCatalog();
        var recipe = catalog.AddRecipe(Ingot, Job.Armorer, 40, 1, (Ore, 2));
        catalog.SetSources(Ingot, new ItemSources(Obtain.Vendor, 2));
        var options = new PlannerOptions { CountOwnedTargets = true, RecipeBlocker = r => r.Job == Job.Armorer ? "Needs ARM level 40" : null };

        var plan = Planner.CraftOnce(recipe, catalog, new Dictionary<uint, int> { [Ingot] = 9 }, options);

        Assert.False(plan.CanStart);
        Assert.Equal("Needs ARM level 40", Assert.Single(plan.Missing).ManualReason);
        Assert.Empty(plan.CraftSteps);
    }

    [Theory]
    [InlineData(Job.Armorer)]
    [InlineData(Job.Blacksmith)]
    public void One_synthesis_uses_the_requested_recipe_even_if_the_finished_item_is_owned(Job job)
    {
        var catalog = new FakeCatalog();
        var recipe = catalog.AddRecipe(Ingot, job, 4, 3, (Log, 3), (FancyDye, 2));
        var bags = new Dictionary<uint, int> { [Ingot] = 50, [Log] = 2, [FancyDye] = 1 };

        var plan = Planner.CraftOnce(recipe, catalog, bags, new PlannerOptions { CountOwnedTargets = true });

        var craft = Assert.Single(plan.CraftSteps);
        Assert.Equal(recipe.RecipeId, craft.Recipe!.RecipeId);
        Assert.Equal(1, craft.Crafts);
        Assert.Equal(3, craft.Produced);
        Assert.Equal(Supply.Gather, plan[Log]!.Supply);
        Assert.Equal(1, plan[Log]!.Remaining);
        Assert.Equal(Supply.Vendor, plan[FancyDye]!.Supply);
        Assert.Equal(1, plan[FancyDye]!.Remaining);
    }
}
