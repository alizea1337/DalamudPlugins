using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Run;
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

    private const uint Gorget = 600;

    [Theory]
    [InlineData(0, 2)]
    [InlineData(1, 1)]
    [InlineData(2, 0)]
    public void Using_shared_ore_during_a_wait_does_not_reduce_what_is_still_to_gather(int nq, int hq)
    {
        var catalog = new FakeCatalog();
        var ingot = catalog.RecipesFor(Ingot)[0];
        var gorget = catalog.AddRecipe(Gorget, Job.Armorer, 5, 1, (Ore, 3));
        var bags = new Dictionary<uint, int> { [Ore] = nq + hq, [FireShard] = 1 };
        var plan = Planner.CraftEachOnce([ingot, gorget], catalog, bags, new PlannerOptions());
        var stock = new GatherStock(_ => nq, _ => hq);
        var target = Assert.Single(GatherTargets.Build(plan, stock.Counted));
        Assert.Equal(3, target.Remaining);
        Assert.Equal(3, GatherTargets.Left(target, stock.Counted));

        // The ingot used both pieces of ore. Only the gorget is left.
        nq = hq = 0;
        stock.Crafted(ingot, [target]);
        Assert.Equal(3, GatherTargets.Left(target, stock.Counted));
        nq = 2;
        Assert.Equal(1, GatherTargets.Left(target, stock.Counted));
        nq++;
        Assert.Equal(0, GatherTargets.Left(target, stock.Counted));
    }

    [Fact]
    public void Two_log_recipes_that_need_the_same_ore_gather_it_in_one_amount()
    {
        var catalog = new FakeCatalog();
        var ingot = catalog.RecipesFor(Ingot)[0];
        var gorget = catalog.AddRecipe(Gorget, Job.Armorer, 5, 1, (Ore, 3));

        var plan = Planner.CraftEachOnce(new[] { ingot, gorget }, catalog, new Dictionary<uint, int>(), new PlannerOptions());

        Assert.Equal(5, plan[Ore]!.Remaining);
        Assert.Equal(2, plan.CraftSteps.Count);
        Assert.All(plan.CraftSteps, s => Assert.Equal(1, s.Crafts));
    }

    [Fact]
    public void A_log_recipe_another_log_recipe_needs_is_crafted_once_and_used_for_both()
    {
        var catalog = new FakeCatalog();
        var rivets = catalog.RecipesFor(Rivets)[0];
        var ingot = catalog.RecipesFor(Ingot)[0];

        var plan = Planner.CraftEachOnce(new[] { rivets, ingot }, catalog, new Dictionary<uint, int>(), new PlannerOptions());

        Assert.Equal(new[] { Ingot, Rivets }, plan.CraftSteps.Select(s => s.ItemId));
        Assert.Equal(1, plan[Ingot]!.Crafts);
        Assert.Equal(1, plan[Rivets]!.Crafts);
        Assert.Equal(2, plan[Ore]!.Remaining);
    }

    [Fact]
    public void Each_log_recipe_is_crafted_once_even_when_its_item_is_in_the_bags()
    {
        var catalog = new FakeCatalog();
        var rivets = catalog.RecipesFor(Rivets)[0];
        var ingot = catalog.RecipesFor(Ingot)[0];
        var gorget = catalog.AddRecipe(Gorget, Job.Armorer, 5, 1, (Ingot, 2));
        var bags = new Dictionary<uint, int> { [Ingot] = 5, [Rivets] = 10, [Gorget] = 1 };

        var plan = Planner.CraftEachOnce(new[] { rivets, ingot, gorget }, catalog, bags, new PlannerOptions { CountOwnedTargets = true });

        Assert.Equal(1, plan[Rivets]!.Crafts);
        Assert.Equal(1, plan[Gorget]!.Crafts);
        // Three ingots go into the rivets and the gorget: one is crafted for the log, the bags give the other two.
        Assert.Equal(1, plan[Ingot]!.Crafts);
        Assert.Equal(2, plan[Ingot]!.FromStock);
        Assert.Equal(0, plan[Ore]!.FromStock);
        Assert.Equal(2, plan[Ore]!.Remaining);
    }

    [Fact]
    public void A_part_missing_after_the_retainer_visit_exposes_the_whole_shared_ore_shortage()
    {
        var catalog = new FakeCatalog();
        var rivets = catalog.RecipesFor(Rivets)[0];
        var gorget = catalog.AddRecipe(Gorget, Job.Armorer, 5, 1, (Ingot, 1));
        var bags = new Dictionary<uint, int> { [Ore] = 1 };
        var retainers = new Dictionary<uint, int> { [Ingot] = 2 };
        var stock = new RecipeStock(bags, countInventory: true, retainers);
        Plan Make(IReadOnlyDictionary<uint, int> held)
            => Planner.CraftEachOnce([rivets, gorget], catalog, held, new PlannerOptions());

        Assert.Equal(0, Make(stock.Available)[Ingot]!.Crafts);
        Assert.Equal(3, Make(stock.AfterVisit(bags))[Ore]!.Remaining);
        Assert.Equal(1, Make(stock.AfterVisit(new Dictionary<uint, int> { [Ore] = 1, [Ingot] = 1 }))[Ore]!.Remaining);
        Assert.Equal(0, Make(stock.AfterVisit(new Dictionary<uint, int> { [Ingot] = 2 }))[Ingot]!.Crafts);
    }

    [Fact]
    public void Only_unfinished_recipes_short_of_a_material_spent_earlier_in_the_batch_can_regather()
    {
        var catalog = new FakeCatalog();
        var ingot = catalog.RecipesFor(Ingot)[0];
        var gorget = catalog.AddRecipe(Gorget, Job.Armorer, 5, 1, (Ore, 3));
        var lumber = catalog.RecipesFor(Lumber)[0];
        var history = new[] { (ingot, 1, false), (gorget, 0, true), (lumber, 0, true) };
        var bags = new Dictionary<uint, int> { [Ore] = 2 };

        Assert.Equal(gorget.RecipeId, Assert.Single(RecipeStock.ShortAfterCraft(history, bags)));
        Assert.Empty(RecipeStock.ShortAfterCraft(history.Reverse(), bags));
        Assert.Empty(RecipeStock.ShortAfterCraft([(ingot, 1, false), (gorget, 1, true)], bags));
        bags[Ore]++;
        Assert.Empty(RecipeStock.ShortAfterCraft(history, bags));
    }

    [Fact]
    public void Ignoring_inventory_still_counts_materials_actually_brought_to_the_bags()
    {
        var bags = new Dictionary<uint, int> { [Ore] = 9 };
        var stock = new RecipeStock(bags, countInventory: false, new Dictionary<uint, int> { [Ore] = 3 });
        Assert.Equal(3, stock.Available[Ore]);
        Assert.Equal(0, stock.AfterVisit(bags).GetValueOrDefault(Ore));
        Assert.Equal(2, stock.AfterVisit(new Dictionary<uint, int> { [Ore] = 11 })[Ore]);
        Assert.Equal(0, stock.AfterVisit(new Dictionary<uint, int> { [Ore] = 7 }).GetValueOrDefault(Ore));
    }

    [Fact]
    public void Replanning_after_crafting_during_a_wait_does_not_repeat_the_finished_entry()
    {
        var catalog = new FakeCatalog();
        var ingot = catalog.RecipesFor(Ingot)[0];
        var gorget = catalog.AddRecipe(Gorget, Job.Armorer, 5, 1, (Ore, 3));
        var bags = new Dictionary<uint, int> { [Ingot] = 1, [Ore] = 1 };
        var completed = new HashSet<uint> { ingot.RecipeId };
        var plan = Planner.CraftEachOnce([ingot, gorget], catalog, bags, new PlannerOptions(), completed);
        Assert.Equal(2, plan[Ore]!.Remaining);
        Assert.Equal(gorget, Assert.Single(plan.CraftSteps).Recipe);

        var part = catalog.AddRecipe(Ingot, Job.Armorer, 4, 1, (Ore, 3));
        var other = catalog.AddRecipe(Gorget, Job.Armorer, 5, 1, (Ingot, 2));
        var more = Planner.CraftEachOnce([part, other], catalog, bags, new PlannerOptions(), new HashSet<uint> { part.RecipeId });
        Assert.Equal(part, more[Ingot]!.Recipe);
        Assert.Equal(1, more[Ingot]!.Crafts);
        Assert.Equal(2, more[Ore]!.Remaining);
    }

    [Fact]
    public void The_log_only_fetches_parts_that_the_planned_syntheses_do_not_already_supply()
    {
        var catalog = new FakeCatalog();
        var rivets = catalog.RecipesFor(Rivets)[0]; // three at a time
        var gorget = catalog.AddRecipe(Gorget, Job.Armorer, 5, 1, (Rivets, 3));
        var bags = new Dictionary<uint, int> { [Rivets] = 2 };

        var plan = Planner.CraftEachOnce([gorget, rivets], catalog, bags, new PlannerOptions());

        Assert.Equal(0, plan[Rivets]!.FromStock);
        Assert.Equal(1, plan[Rivets]!.Crafts);
        Assert.Equal(2, plan[Ore]!.Remaining);
        var shield = catalog.RecipesFor(Shield)[0]; // another two
        var more = Planner.CraftEachOnce([gorget, rivets, shield], catalog, bags, new PlannerOptions());
        Assert.Equal(2, more[Rivets]!.FromStock);
        Assert.Equal(1, more[Rivets]!.Crafts);
    }

    [Fact]
    public void A_locked_log_recipe_in_a_batch_stays_blocked_without_another_jobs_recipe()
    {
        var catalog = new FakeCatalog();
        var locked = catalog.AddRecipe(Ingot, Job.Armorer, 40, 1, (Ore, 2));
        var lumber = catalog.RecipesFor(Lumber)[0];
        var options = new PlannerOptions { RecipeBlocker = r => r.Job == Job.Armorer ? "Needs ARM level 40" : null };

        var plan = Planner.CraftEachOnce(new[] { locked, lumber }, catalog, new Dictionary<uint, int>(), options);

        Assert.Equal("Needs ARM level 40", Assert.Single(plan.Missing).ManualReason);
        Assert.Equal(Lumber, Assert.Single(plan.CraftSteps).ItemId);
    }

    [Fact]
    public void Two_recipes_for_the_same_item_cannot_be_planned_together()
    {
        var catalog = new FakeCatalog();
        var ingot = catalog.RecipesFor(Ingot)[0];
        var other = catalog.AddRecipe(Ingot, Job.Armorer, 4, 1, (Ore, 2));

        Assert.Throws<System.ArgumentException>(() =>
            Planner.CraftEachOnce(new[] { ingot, other }, catalog, new Dictionary<uint, int>(), new PlannerOptions()));
    }
}
