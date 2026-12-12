using System.Linq;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Crafting;
using Xunit;

namespace Provenance.Tests;

public sealed class CraftAvailabilityTests
{
    private static readonly RecipeInfo Draught = Recipe(49235, Job.Alchemist);
    private static readonly RecipeInfo Cloth = Recipe(101, Job.Weaver);

    [Fact]
    public void A_blocked_job_leaves_other_work_available_and_gets_a_retry_after_gathering()
    {
        var jobs = new CraftAvailability();
        jobs.Begin(betweenWindows: true);
        Assert.True(jobs.Defer(Draught, "No alchemist gearset.", [Draught, Cloth]));
        Assert.False(jobs.CanTry(Draught));
        Assert.True(jobs.CanTry(Cloth));
        Assert.True(jobs.BetweenWindows);
        jobs.RetryDeferred();
        Assert.True(jobs.CanTry(Draught));
    }

    [Fact]
    public void Check_repeat_ingredients_before_refreshing_food_or_solving_only_while_more_supplies_are_expected()
    {
        var jobs = new CraftAvailability();
        jobs.Begin(betweenWindows: true);
        Assert.True(jobs.CheckMaterialsBeforeSetup(usingItem: false, solving: false));
        // Once started, finish observing the submitted action or outstanding solver result.
        Assert.False(jobs.CheckMaterialsBeforeSetup(usingItem: true, solving: false));
        Assert.False(jobs.CheckMaterialsBeforeSetup(usingItem: false, solving: true));
        jobs.FinalPass();
        Assert.False(jobs.CheckMaterialsBeforeSetup(usingItem: false, solving: false));
        jobs.Begin(betweenWindows: false);
        Assert.False(jobs.CheckMaterialsBeforeSetup(usingItem: false, solving: false));
    }

    [Fact]
    public void The_final_order_tries_again_then_runs_other_ready_recipes_before_reporting_the_blocker()
    {
        var jobs = new CraftAvailability();
        jobs.Begin(betweenWindows: true);
        jobs.Defer(Draught, "Switch refused during gathering.", [Draught, Cloth]);
        jobs.FinalPass();
        Assert.True(jobs.CanTry(Draught));
        Assert.False(jobs.ReadyRecipesOnly);
        Assert.True(jobs.Defer(Draught, "Save an alchemist gearset.", [Draught, Cloth]));
        Assert.True(jobs.ReadyRecipesOnly);
        Assert.True(jobs.CanTry(Cloth));
        Assert.False(jobs.CanTry(Draught));
        jobs.FinalPass();
        Assert.Equal("Save an alchemist gearset.", jobs.BlockedReason);
        Assert.False(jobs.BetweenWindows);
    }

    [Fact]
    public void A_new_expedition_keeps_its_normal_failure_handling()
    {
        var jobs = new CraftAvailability();
        jobs.FinalPass();
        jobs.Defer(Draught, "Wrong job.", [Draught]);
        jobs.Begin(betweenWindows: false);
        Assert.True(jobs.CanTry(Draught));
        Assert.False(jobs.Defer(Draught, "Wrong job.", [Draught]));
        Assert.False(jobs.ReadyRecipesOnly);
    }

    [Fact]
    public void Keep_owned_ingredients_when_an_unfinished_recipe_for_them_is_blocked()
    {
        var reagent = Recipe(100, Job.Alchemist, 5);
        var cloth = Recipe(101, Job.Weaver, 100);
        var coat = Recipe(102, Job.Leatherworker, 101);
        var ink = Recipe(103, Job.Culinarian, 5);
        var jobs = new CraftAvailability();
        jobs.FinalPass();
        jobs.Defer(reagent, "Save an alchemist gearset.", [coat, ink, cloth, reagent]);
        Assert.False(jobs.CanTry(cloth));
        Assert.False(jobs.CanTry(coat));
        Assert.True(jobs.CanTry(ink));
    }

    [Fact]
    public void One_unsolved_rotation_leaves_an_independent_recipe_on_the_same_job_available()
    {
        var reagent = Recipe(100, Job.Alchemist);
        var ink = Recipe(103, Job.Alchemist);
        var dye = Recipe(104, Job.Alchemist, 100);
        var jobs = new CraftAvailability();
        jobs.FinalPass();
        jobs.Defer(reagent, "No rotation for the reagent.", [reagent, ink, dye], onlyThisRecipe: true);
        Assert.False(jobs.CanTry(reagent));
        Assert.True(jobs.CanTry(ink));
        Assert.False(jobs.CanTry(dye));
    }

    private static RecipeInfo Recipe(uint item, Job job, params uint[] ingredients)
        => new(item, item, job, 100, 0, 1, false, ingredients.Select(id => new Ingredient(id, 1)).ToArray());
}
