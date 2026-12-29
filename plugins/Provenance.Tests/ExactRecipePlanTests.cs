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

    private const uint Gorget = 600, Rivet = 752;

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
    public void Eight_entries_share_one_gather_list_and_the_next_batch_sees_what_they_spent()
    {
        var catalog = new FakeCatalog();
        var recipes = Enumerable.Range(0, 8).Select(i =>
            catalog.AddRecipe((uint)(700 + i), Job.Armorer, 5, 1, (Ore, 2), (Log, 1))).ToList();
        var bags = new Dictionary<uint, int> { [Ore] = 4, [Log] = 3 };
        var plan = Planner.CraftEachOnce(recipes, catalog, bags, new PlannerOptions());
        var live = new GatherStock(id => bags.GetValueOrDefault(id));
        var targets = GatherTargets.Build(plan, live.Counted);
        Assert.Equal(2, targets.Count);
        var ore = targets.Single(t => t.ItemId == Ore);
        var logs = targets.Single(t => t.ItemId == Log);
        Assert.Equal(12, ore.Remaining);
        Assert.Equal(5, logs.Remaining);

        void Craft(RecipeInfo recipe)
        {
            foreach (var ingredient in recipe.Ingredients)
            {
                Assert.True(bags[ingredient.ItemId] >= ingredient.Amount);
                bags[ingredient.ItemId] -= ingredient.Amount;
            }
            live.Crafted(recipe, targets);
        }

        foreach (var recipe in recipes.Take(2)) Craft(recipe);
        bags[Ore] += GatherTargets.Left(ore, live.Counted);
        Assert.False(GatherTargets.AllDone(targets, live.Counted));
        bags[Log] += GatherTargets.Left(logs, live.Counted);
        Assert.True(GatherTargets.AllDone(targets, live.Counted));
        foreach (var recipe in recipes.Skip(2)) Craft(recipe);
        Assert.All(bags.Values, count => Assert.Equal(0, count));

        var next = catalog.AddRecipe(708, Job.Armorer, 5, 1, (Ore, 2), (Log, 1));
        var nextPlan = Planner.CraftOnce(next, catalog, bags, new PlannerOptions());
        Assert.Equal(2, nextPlan[Ore]!.Remaining);
        Assert.Equal(1, nextPlan[Log]!.Remaining);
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
    public void Log_entries_and_the_parts_made_for_them_never_ask_for_high_quality()
    {
        // The log needs a synthesis, not an HQ item: every step gets the fastest rotation (2026-12-20 owner request).
        var catalog = new FakeCatalog();
        var plan = Planner.CraftEachOnce(new[] { catalog.RecipesFor(Rivets)[0] }, catalog, new Dictionary<uint, int>(), new PlannerOptions());

        Assert.NotEmpty(plan.CraftSteps);
        Assert.All(plan.CraftSteps, step => Assert.False(step.Hq));
        Assert.All(plan.CraftSteps, step => Assert.Equal(0, step.RequiredHqCrafts));
    }

    [Fact]
    public void Parts_of_one_job_are_made_together_so_the_gearset_changes_as_rarely_as_it_can()
    {
        // Two armours that each need a part of another job: smith, armourer, smith, armourer without this.
        var catalog = new FakeCatalog();
        const uint partA = 700, partB = 701, armourA = 710, armourB = 711;
        catalog.AddRecipe(partA, Job.Blacksmith, 5, 1, (Ore, 1));
        catalog.AddRecipe(partB, Job.Blacksmith, 5, 1, (Ore, 2));
        var a = catalog.AddRecipe(armourA, Job.Armorer, 5, 1, (partA, 1));
        var b = catalog.AddRecipe(armourB, Job.Armorer, 5, 1, (partB, 1));

        var plan = Planner.CraftEachOnce(new[] { a, b }, catalog, new Dictionary<uint, int>(), new PlannerOptions());

        Assert.Equal(new[] { partA, partB, armourA, armourB }, plan.CraftSteps.Select(s => s.ItemId));
    }

    [Fact]
    public void Recipes_of_one_job_keep_their_order_when_another_job_needs_the_later_one()
    {
        // The armour needs the later smithing entry. The smith's entries are still made in the order asked for, in one go.
        var catalog = new FakeCatalog();
        const uint early = 700, late = 701, armour = 710;
        var a = catalog.AddRecipe(early, Job.Blacksmith, 5, 1, (Ore, 1));
        var b = catalog.AddRecipe(late, Job.Blacksmith, 6, 1, (Ore, 2));
        var t = catalog.AddRecipe(armour, Job.Armorer, 5, 1, (late, 1));

        var plan = Planner.CraftEachOnce(new[] { t, a, b }, catalog, new Dictionary<uint, int>(), new PlannerOptions());

        Assert.Equal(new[] { early, late, armour }, plan.CraftSteps.Select(s => s.ItemId));
    }

    [Fact]
    public void Recipes_of_one_job_keep_their_order_when_one_waits_for_another_jobs_part()
    {
        var catalog = new FakeCatalog();
        const uint part = 700, first = 710, second = 711, third = 712, otherJobs = 713;
        catalog.AddRecipe(part, Job.Armorer, 5, 1, (Ore, 1));
        var a = catalog.AddRecipe(first, Job.Blacksmith, 51, 1, (Ore, 1));
        var b = catalog.AddRecipe(second, Job.Blacksmith, 52, 1, (part, 1));
        var c = catalog.AddRecipe(third, Job.Blacksmith, 53, 1, (Ore, 1));
        var d = catalog.AddRecipe(otherJobs, Job.Armorer, 51, 1, (Ore, 1));

        var plan = Planner.CraftEachOnce(new[] { a, b, c, d }, catalog, new Dictionary<uint, int>(), new PlannerOptions());

        // The armourer's own recipe goes with the part: that saves a change of job.
        Assert.Equal(new[] { first, part, otherJobs, second, third }, plan.CraftSteps.Select(s => s.ItemId));
    }

    [Fact]
    public void A_part_is_still_made_before_what_needs_it_when_that_costs_another_change_of_job()
    {
        var catalog = new FakeCatalog();
        const uint nails = 700, plate = 701, handle = 702, axe = 703;
        catalog.AddRecipe(nails, Job.Blacksmith, 5, 1, (Ore, 1));
        catalog.AddRecipe(plate, Job.Armorer, 5, 1, (nails, 1));
        catalog.AddRecipe(handle, Job.Blacksmith, 5, 1, (plate, 1));
        var recipe = catalog.AddRecipe(axe, Job.Armorer, 5, 1, (handle, 1));

        var plan = Planner.CraftEachOnce(new[] { recipe }, catalog, new Dictionary<uint, int>(), new PlannerOptions());

        Assert.Equal(new[] { nails, plate, handle, axe }, plan.CraftSteps.Select(s => s.ItemId));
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
        Assert.Equal(3, Make(stock.Refresh(bags, afterRetainers: true))[Ore]!.Remaining);
        Assert.Equal(1, Make(stock.Refresh(new Dictionary<uint, int> { [Ore] = 1, [Ingot] = 1 }, afterRetainers: true))[Ore]!.Remaining);
        Assert.Equal(0, Make(stock.Refresh(new Dictionary<uint, int> { [Ingot] = 2 }, afterRetainers: true))[Ingot]!.Crafts);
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
    public void A_shared_shortage_can_pass_through_a_skipped_part_even_when_the_job_made_some()
    {
        var catalog = new FakeCatalog();
        var first = catalog.AddRecipe(601, Job.Armorer, 4, 1, (Ore, 3));
        var ingot = catalog.RecipesFor(Ingot)[0];
        var last = catalog.AddRecipe(Gorget, Job.Armorer, 5, 1, (Ingot, 2));
        var history = new[] { (first, 1, false), (ingot, 1, true), (last, 0, true) };
        var bags = new Dictionary<uint, int> { [Ingot] = 1 };
        Assert.Equal(last.RecipeId, Assert.Single(RecipeStock.ShortAfterCraft(history, bags)));
        // The ingot job's own first synthesis can have used the last ore.
        Assert.Equal(last.RecipeId, Assert.Single(RecipeStock.ShortAfterCraft(history.Skip(1), bags)));
        Assert.Contains(last.RecipeId, RecipeStock.ShortAfterCraft([(first, 1, false), (ingot, 0, true), (last, 0, true)], bags));
        bags[Ingot]++;
        Assert.Empty(RecipeStock.ShortAfterCraft(history, bags));
    }

    [Fact]
    public void A_replan_after_a_retainer_visit_will_not_withdraw_the_same_ore_twice()
    {
        var stock = new RecipeStock(new Dictionary<uint, int>(), true, new Dictionary<uint, int> { [Ore] = 2 });
        var bags = new Dictionary<uint, int> { [Ore] = 1 };
        Assert.Equal(1, stock.Refresh(bags, afterRetainers: true)[Ore]);
        Assert.Equal(1, stock.OnHand(Ore));
        Assert.Equal(1, stock.Available[Ore]);
        var catalog = new FakeCatalog();
        var plan = Planner.CraftOnce(catalog.RecipesFor(Ingot)[0], catalog, stock.Available, new PlannerOptions());
        Assert.Equal(0, stock.ToWithdraw(plan[Ore]!));
        Assert.Equal(1, plan[Ore]!.Remaining);
    }

    [Fact]
    public void Exchange_rounds_count_each_purchase_and_retainer_stock_only_until_the_first_visit()
    {
        var catalog = new FakeCatalog();
        catalog.SetSources(Mystery, new ItemSources(Obtain.Exchange, 0, Places: Place.OpenWorld));
        var recipe = catalog.AddRecipe(Gorget, Job.Armorer, 5, 1, (Mystery, 5), (Ore, 2));
        var options = new PlannerOptions { BuyExchange = (_, _) => new BookPurchase(true, "bought with scrips") };
        var stock = new RecipeStock(new Dictionary<uint, int>(), true, new Dictionary<uint, int> { [Ore] = 2 });
        Plan Make(int bought, bool visited) => Planner.CraftOnce(recipe, catalog,
            stock.Refresh(new Dictionary<uint, int> { [Mystery] = bought }, visited), options);

        var first = Make(2, false);
        Assert.Equal(3, first[Mystery]!.Remaining);
        Assert.Equal(0, first[Ore]!.Remaining);
        Assert.Equal(2, stock.ToWithdraw(first[Ore]!));
        Assert.Equal(0, Make(5, false)[Mystery]!.Remaining);
        Assert.Equal(2, Make(5, true)[Ore]!.Remaining);
        Assert.Equal(2, Make(5, false)[Ore]!.Remaining);
    }

    [Fact]
    public void Withdrawals_need_space_even_beside_an_existing_stack_but_crystals_do_not()
    {
        var catalog = new FakeCatalog();
        var recipe = catalog.AddRecipe(Gorget, Job.Armorer, 5, 1, (Ore, 3), (Log, 1), (Lumber, 1), (FireShard, 2));
        var bags = new Dictionary<uint, int> { [Ore] = 1, [Log] = 1 };
        var stock = new RecipeStock(bags, true, new Dictionary<uint, int> { [Ore] = 2, [Lumber] = 1, [FireShard] = 2 });
        var plan = Planner.CraftOnce(recipe, catalog, stock.Available, new PlannerOptions());
        Assert.Equal(new[] { Ore, Lumber, Gorget }.Order(), stock.NewStacks(plan).Order());
        Assert.Equal(2, stock.ToWithdraw(plan[Ore]!));
    }

    [Fact]
    public void Finished_gear_the_game_puts_in_the_armoury_chest_takes_no_bag_slot()
    {
        // 0.60.0 report: with 7 free slots the batches shrank to 4 and 3 pieces of jewellery, one slot each for the piece itself.
        var catalog = new FakeCatalog();
        var gorget = catalog.AddRecipe(Gorget, Job.Armorer, 5, 1, (Ore, 3));
        var other = catalog.AddRecipe(Mystery, Job.Armorer, 6, 1, (Ore, 1), (Gorget, 1));
        var stock = new RecipeStock(new Dictionary<uint, int>(), true, null);
        var alone = Planner.CraftEachOnce([gorget], catalog, stock.Available, new PlannerOptions());
        var together = Planner.CraftEachOnce([gorget, other], catalog, stock.Available, new PlannerOptions());

        Assert.Equal(new[] { Ore, Gorget }.Order(), stock.NewStacks(alone).Order());
        Assert.Equal([Ore], stock.NewStacks(alone, armoury: id => id == Gorget ? (1, 1) : null));
        // A piece another recipe uses up can't be taken from there, so it is kept in the count.
        Assert.Equal(new[] { Ore, Gorget }.Order(), stock.NewStacks(together, armoury: _ => (1, 50)).Order());
    }

    [Fact]
    public void Gear_beyond_the_room_left_in_its_part_of_the_armoury_chest_needs_a_bag_slot()
    {
        var catalog = new FakeCatalog();
        var gorget = catalog.AddRecipe(Gorget, Job.Armorer, 5, 1, (Ore, 1));
        var lumber = catalog.RecipesFor(Lumber)[0];
        var stock = new RecipeStock(new Dictionary<uint, int>(), true, null);
        var plan = Planner.CraftEachOnce([gorget, lumber], catalog, stock.Available, new PlannerOptions());
        var materials = stock.NewStacks(plan, armoury: _ => (1, 2));
        Assert.DoesNotContain(Gorget, materials);
        Assert.DoesNotContain(Lumber, materials);
        Assert.Single(stock.NewStacks(plan, armoury: _ => (1, 1)).Except(materials)); // one part, one place left
        Assert.Equal(materials, stock.NewStacks(plan, armoury: id => (id == Gorget ? 1 : 2, 1))); // a place left in each part
        Assert.Equal(2, stock.NewStacks(plan, armoury: _ => (1, 0)).Except(materials).Count());
    }

    /// <summary>Inventory counting off: five ore are the player's own, two came in for an entry that then waits for its next node.</summary>
    [Fact]
    public void What_an_earlier_batch_brought_in_counts_for_the_next_one_and_the_players_own_never_does()
    {
        var starting = new StartingBags();
        var first = new Dictionary<uint, int> { [Ore] = 5 };
        Assert.Equal(0, new RecipeStock(first, false, null, starting: starting.In(first)).OnHand(Ore));
        var later = new Dictionary<uint, int> { [Ore] = 7, [Log] = 1 };
        var stock = new RecipeStock(later, false, null, starting: starting.In(later));
        Assert.Equal(2, stock.Available[Ore]);
        Assert.Equal(1, stock.Available[Log]);
        Assert.Equal(7, new RecipeStock(later, countInventory: true, null, starting: starting.In(later)).Available[Ore]);
    }

    [Fact]
    public void Starting_bags_shrink_with_what_the_player_takes_out_and_begin_anew_after_a_pause()
    {
        var starting = new StartingBags();
        starting.In(new Dictionary<uint, int> { [Ore] = 5 });
        // The player took four out: whatever comes in from here on is the run's.
        Assert.Equal(1, starting.In(new Dictionary<uint, int> { [Ore] = 1 })[Ore]);
        Assert.Equal(1, starting.In(new Dictionary<uint, int> { [Ore] = 3 })[Ore]);
        starting.Forget();
        Assert.Equal(3, starting.In(new Dictionary<uint, int> { [Ore] = 3 })[Ore]);
    }

    /// <summary>Inventory counting off: a reduction takes whatever it lists, so the collectables the player had before are known too.</summary>
    [Fact]
    public void Collectables_from_before_the_run_are_the_players_own()
    {
        var starting = new StartingBags();
        var bags = new Dictionary<uint, int>();
        Dictionary<uint, int> Some(int count) => new() { [Ore] = count };
        starting.In(bags, collectables: Some(1));
        starting.In(bags, collectables: Some(3));
        Assert.Equal(1, starting.Collectable(Ore));
        starting.In(bags, collectables: bags);
        starting.In(bags, collectables: Some(2)); // put away meanwhile: these are the run's
        Assert.Equal(0, starting.Collectable(Ore));
    }

    /// <summary>Inventory counting off: what the planner leaves out, the crafter may not spend either, in the quality the player has it.</summary>
    [Fact]
    public void The_players_own_materials_are_known_by_quality()
    {
        var starting = new StartingBags();
        var bags = new Dictionary<uint, int> { [Ore] = 5, [Log] = 1 };
        var own = starting.In(bags, new Dictionary<uint, int> { [Ore] = 2 });
        var stock = new RecipeStock(bags, false, null, starting: own, startingHq: starting.Hq);
        Assert.Equal((3, 2), (stock.PlayersOwn(Ore, false), stock.PlayersOwn(Ore, true)));
        Assert.Equal((1, 0), (stock.PlayersOwn(Log, false), stock.PlayersOwn(Log, true)));

        // A high-quality one the player took out makes no room among the normal ones.
        own = starting.In(new Dictionary<uint, int> { [Ore] = 5 }, new Dictionary<uint, int> { [Ore] = 1 });
        Assert.Equal((4, 1), (own[Ore], starting.Hq.GetValueOrDefault(Ore)));

        Assert.Equal(0, new RecipeStock(bags, countInventory: true, null, starting: own, startingHq: starting.Hq).PlayersOwn(Ore, false));
    }

    [Fact]
    public void Gear_already_in_the_bags_doesnt_make_room_for_the_next_piece()
    {
        var catalog = new FakeCatalog();
        var gorget = catalog.AddRecipe(Gorget, Job.Armorer, 5, 1, (Ore, 1));
        var lumber = catalog.RecipesFor(Lumber)[0];
        var stock = new RecipeStock(new Dictionary<uint, int> { [Gorget] = 1 }, true, null);
        var plan = Planner.CraftEachOnce([gorget, lumber], catalog, stock.Available, new PlannerOptions());
        var materials = stock.NewStacks(plan, armoury: _ => (1, 2));
        Assert.Single(stock.NewStacks(plan, armoury: _ => (1, 1)).Except(materials)); // both are made, one place is left
        Assert.Equal(2, stock.NewStacks(plan, armoury: _ => (1, 0)).Except(materials).Count());
    }

    // ---- the most slots in use at any one moment of a batch

    /// <summary>
    /// Two pieces, each from three parts, each part from raw materials nothing else uses: eleven materials, six parts, two pieces. One part
    /// of each piece is a goldsmith's, so the run crafts the parts grouped by class.
    /// </summary>
    private static (RecipeStock Stock, Plan Plan) TwoPieces(Supply materials)
    {
        var catalog = new FakeCatalog();
        var source = materials == Supply.Vendor ? new ItemSources(Obtain.Vendor, 5) : new ItemSources(Obtain.Gather, 0);
        for (uint id = 700; id < 711; id++) catalog.SetSources(id, source);
        catalog.AddRecipe(720, Job.Armorer, 5, 1, (700, 1), (701, 1));
        catalog.AddRecipe(721, Job.Goldsmith, 5, 1, (702, 1), (703, 1));
        catalog.AddRecipe(722, Job.Armorer, 5, 1, (704, 1), (705, 1));
        catalog.AddRecipe(723, Job.Armorer, 5, 1, (706, 1), (707, 1));
        catalog.AddRecipe(724, Job.Goldsmith, 5, 1, (708, 1), (709, 1));
        catalog.AddRecipe(725, Job.Armorer, 5, 1, (710, 1));
        var first = catalog.AddRecipe(730, Job.Armorer, 6, 1, (720, 1), (721, 1), (722, 1));
        var second = catalog.AddRecipe(731, Job.Armorer, 6, 1, (723, 1), (724, 1), (725, 1));
        var stock = new RecipeStock(new Dictionary<uint, int>(), true, null);
        return (stock, Planner.CraftEachOnce([first, second], catalog, stock.Available, new PlannerOptions()));
    }

    [Fact]
    public void Bought_materials_leave_the_bags_as_they_are_used_up()
    {
        var (stock, plan) = TwoPieces(Supply.Vendor);

        Assert.Equal(19, stock.NewStacks(plan).Count);
        // Eleven materials are in before the first craft, and its part comes in before they are gone. Every later craft leaves no more than that.
        Assert.Equal(12, stock.StacksOf(plan).Peak);
    }

    [Fact]
    public void Gathered_materials_keep_their_slot_as_the_last_node_brings_more_than_the_batch_uses()
    {
        var (stock, plan) = TwoPieces(Supply.Gather);

        // The eleven stay. With the parts grouped by class all six lie beside them when the first piece comes in.
        Assert.Equal(new uint[] { 720, 722, 723, 725, 721, 724, 730, 731 }, plan.CraftSteps.Select(s => s.ItemId));
        Assert.Equal(11 + 7, stock.StacksOf(plan).Peak);
    }

    [Theory]
    [InlineData(Supply.GatherTimed)] // the rivets may be made while the node is closed
    [InlineData(Supply.Fish)]
    [InlineData(Supply.Reduce)] // the collectables fill slots of their own
    [InlineData(Supply.Exchange)] // earning the scrips does too
    public void A_batch_that_may_craft_out_of_order_is_counted_as_if_all_were_in_the_bags_at_once(Supply supply)
    {
        const uint Rare = 750, Part = 751;
        var catalog = new FakeCatalog();
        catalog.SetSources(Rare, new ItemSources(supply switch
        {
            Supply.GatherTimed => Obtain.GatherTimed, Supply.Fish => Obtain.Fish, Supply.Exchange => Obtain.Exchange, _ => Obtain.None,
        }, 0, Places: Place.OpenWorld));
        if (supply == Supply.Reduce) catalog.SetReducedFrom(Rare, Log);
        catalog.AddRecipe(Part, Job.Carpenter, 50, 1, (Rare, 1));
        var bow = catalog.AddRecipe(Gorget, Job.Carpenter, 51, 1, (Part, 1), (Rivets, 1));
        var stock = new RecipeStock(new Dictionary<uint, int> { [Ingot] = 1 }, true, null);
        var plan = Planner.CraftOnce(bow, catalog, stock.Available, new PlannerOptions { BuyExchange = (_, _) => new BookPurchase(true, "bought with scrips") });

        Assert.Equal(supply, plan[Rare]!.Supply);
        // The rare material, its part, the rivets and the piece. In the plan's order it would be fewer.
        Assert.Equal(4, stock.StacksOf(plan).Peak);
    }

    [Fact]
    public void A_part_that_comes_from_a_retainer_is_in_the_bags_from_the_start()
    {
        var catalog = new FakeCatalog();
        catalog.SetSources(Ore, new ItemSources(Obtain.Vendor, 5));
        var gorget = catalog.AddRecipe(Gorget, Job.Armorer, 5, 1, (Ingot, 2));
        var bags = new Dictionary<uint, int>();
        var stock = new RecipeStock(bags, true, new Dictionary<uint, int> { [Ingot] = 1 }, bagsHq: bags);
        var plan = Planner.CraftOnce(gorget, catalog, stock.Available, new PlannerOptions());

        Assert.Equal(1, plan[Ingot]!.Crafts);
        Assert.Contains(Ingot, stock.StacksOf(plan).Start);
        // The retainer's ingot and the ore; then both ingots, which may differ in quality, or the piece beside them. Never above all at once.
        Assert.Equal(3, stock.StacksOf(plan).Peak);
    }

    /// <summary>
    /// Whole stacks come from a retainer and what the crafts leave of them stays in the bags, so no slot is counted as free again. How many
    /// stacks an amount lies in isn't known beforehand either.
    /// </summary>
    [Theory]
    [InlineData(3)] // just what is needed
    [InlineData(99)]
    public void With_materials_from_a_retainer_all_counts_as_if_it_were_in_the_bags_at_once(int stored)
    {
        var catalog = new FakeCatalog();
        var shelf = new Dictionary<uint, int>();
        var pieces = new List<RecipeInfo>();
        for (uint k = 700; k < 703; k++)
        {
            shelf[k] = shelf[k + 10] = stored;
            catalog.AddRecipe(k + 20, Job.Armorer, 4, 1, (k, 3));
            pieces.Add(catalog.AddRecipe(k + 30, Job.Armorer, 5, 1, (k + 20, 1), (k + 10, 3)));
        }
        var stock = new RecipeStock(new Dictionary<uint, int>(), true, shelf);
        var plan = Planner.CraftEachOnce(pieces, catalog, stock.Available, new PlannerOptions());

        Assert.Equal(6, plan.Lines.Count(l => stock.ToWithdraw(l) > 0));
        Assert.Equal(6 + 3 + 3, stock.StacksOf(plan).Peak);
    }

    /// <summary>What the choice of a batch adds up from the single plans is what the one plan for all of them is measured by.</summary>
    [Fact]
    public void Beside_a_recipe_with_materials_from_a_retainer_the_single_plans_add_up_to_the_joint_one()
    {
        var catalog = new FakeCatalog();
        var pieces = new List<RecipeInfo>();
        for (uint k = 700; k < 703; k++)
        {
            catalog.SetSources(k, new ItemSources(Obtain.Vendor, 5));
            catalog.AddRecipe(k + 20, Job.Armorer, 4, 1, (k, 3));
            pieces.Add(catalog.AddRecipe(k + 30, Job.Armorer, 5, 1, (k + 20, 1)));
        }
        var stock = new RecipeStock(new Dictionary<uint, int>(), true, new Dictionary<uint, int> { [701] = 99 });
        BagStacks Of(params RecipeInfo[] recipes) => stock.StacksOf(Planner.CraftEachOnce(recipes, catalog, stock.Available, new PlannerOptions()));

        Assert.Equal(2, Of(pieces[0]).Peak);
        Assert.Equal(9, Of([.. pieces]).Peak);
        Assert.Equal(9, BagStacks.Together([.. pieces.Select(p => Of(p))]));
    }

    [Fact]
    public void Crystals_from_a_retainer_take_no_slot_and_change_nothing_in_the_count()
    {
        var catalog = new FakeCatalog();
        catalog.SetSources(Ore, new ItemSources(Obtain.Vendor, 5));
        catalog.AddRecipe(Rivet, Job.Armorer, 4, 1, (Ore, 1), (FireShard, 1));
        var gorget = catalog.AddRecipe(Gorget, Job.Armorer, 5, 1, (Rivet, 1));
        var stock = new RecipeStock(new Dictionary<uint, int>(), true, new Dictionary<uint, int> { [FireShard] = 50 });
        var plan = Planner.CraftOnce(gorget, catalog, stock.Available, new PlannerOptions());

        Assert.True(stock.ToWithdraw(plan[FireShard]!) > 0);
        Assert.Equal(2, stock.StacksOf(plan).Peak); // the ore, then the rivet beside it, then the piece beside the rivet
    }

    /// <summary>A piece made from one part, and the part's bought material, with one part more needed than held.</summary>
    [Theory]
    [InlineData(0, 0, 1, 2)] // material, then the part, then the piece beside it: two at a time
    [InlineData(0, 0, 2, 3)] // one of two may come out in high quality
    [InlineData(1, 1, 2, 2)] // held in high quality only: the new one takes a slot, first beside the material, then beside the piece
    [InlineData(1, 0, 2, 2)] // held in normal quality: a high-quality one may take a slot, but never more than all at once
    [InlineData(2, 1, 3, 1)] // both are there: the new one goes onto one of them
    public void Parts_of_both_qualities_take_a_slot_each(int held, int high, int needed, int peak)
    {
        var catalog = new FakeCatalog();
        catalog.SetSources(Ore, new ItemSources(Obtain.Vendor, 5));
        catalog.AddRecipe(Rivet, Job.Armorer, 4, 1, (Ore, 1));
        var gorget = catalog.AddRecipe(Gorget, Job.Armorer, 5, 1, (Rivet, needed));
        var bags = new Dictionary<uint, int> { [Rivet] = held };
        var stock = new RecipeStock(bags, true, null, bagsHq: new Dictionary<uint, int> { [Rivet] = high });
        var plan = Planner.CraftOnce(gorget, catalog, stock.Available, new PlannerOptions());

        Assert.Equal(needed - held, plan[Rivet]!.Crafts);
        Assert.Equal(peak, stock.StacksOf(plan).Peak);
    }

    /// <summary>Chance alone never makes a batch smaller than counting everything at once did.</summary>
    [Fact]
    public void A_part_that_may_come_out_in_high_quality_never_counts_above_all_at_once()
    {
        var catalog = new FakeCatalog();
        catalog.AddRecipe(Rivet, Job.Armorer, 4, 1, (Ore, 1));
        var gorget = catalog.AddRecipe(Gorget, Job.Armorer, 5, 1, (Rivet, 2));
        var stock = new RecipeStock(new Dictionary<uint, int> { [Ore] = 5, [Rivet] = 1 }, true, null);
        var plan = Planner.CraftOnce(gorget, catalog, stock.Available, new PlannerOptions());

        Assert.Equal(1, plan[Rivet]!.Crafts);
        Assert.Single(stock.NewStacks(plan)); // the piece
        Assert.Equal(1, stock.StacksOf(plan).Peak);
    }

    [Fact]
    public void Both_stacks_of_a_part_leave_with_its_last_one()
    {
        var catalog = new FakeCatalog();
        catalog.SetSources(Ore, new ItemSources(Obtain.Vendor, 5));
        catalog.AddRecipe(Rivet, Job.Armorer, 4, 1, (Ore, 1));
        var gorget = catalog.AddRecipe(Gorget, Job.Armorer, 5, 1, (Rivet, 2));
        var others = Enumerable.Range(0, 3).Select(i => catalog.AddRecipe((uint)(9001 + i), Job.Armorer, 6, 1, (Log, 1)));
        var stock = new RecipeStock(new Dictionary<uint, int> { [Log] = 5 }, true, null);
        var plan = Planner.CraftEachOnce([gorget, .. others], catalog, stock.Available, new PlannerOptions());

        Assert.Equal([Rivet, Gorget, 9001u, 9002u, 9003u], plan.CraftSteps.Select(s => s.ItemId));
        Assert.Equal(4, stock.StacksOf(plan).Peak); // the four pieces: the rivets of either quality are gone by then
    }

    [Fact]
    public void A_bought_material_held_in_high_quality_only_takes_a_slot_from_the_start()
    {
        var catalog = new FakeCatalog();
        catalog.SetSources(Ore, new ItemSources(Obtain.Vendor, 5));
        var gorget = catalog.AddRecipe(Gorget, Job.Armorer, 5, 1, (Ore, 3));
        var one = new Dictionary<uint, int> { [Ore] = 1 };
        int Peak(Dictionary<uint, int> high)
        {
            var stock = new RecipeStock(one, true, null, bagsHq: high);
            return stock.StacksOf(Planner.CraftOnce(gorget, catalog, stock.Available, new PlannerOptions())).Peak;
        }

        Assert.Equal(1, Peak(new())); // onto the stack there is; the piece is the only new one
        Assert.Equal(2, Peak(one));
    }

    [Fact]
    public void Gear_of_another_quality_needs_no_second_slot()
    {
        var catalog = new FakeCatalog();
        catalog.SetSources(Ore, new ItemSources(Obtain.Vendor, 5));
        var gorget = catalog.AddRecipe(Gorget, Job.Armorer, 5, 1, (Ore, 1));
        var bags = new Dictionary<uint, int> { [Gorget] = 1, [Ore] = 1 };
        var stock = new RecipeStock(bags, true, null, bagsHq: bags);

        Assert.Equal(1, stock.StacksOf(Planner.CraftOnce(gorget, catalog, stock.Available, new PlannerOptions()), armoury: id => id == Gorget ? (1, 0) : null).Peak);
    }

    [Fact]
    public void Materials_from_the_bags_make_room_once_the_last_one_is_used_but_crystals_and_the_players_own_never_do()
    {
        var catalog = new FakeCatalog();
        var gorget = catalog.AddRecipe(Gorget, Job.Armorer, 5, 1, (Ore, 3), (FireShard, 2));
        var other = catalog.AddRecipe(Mystery, Job.Armorer, 6, 1, (Log, 1));
        int Peak(int ore, bool counted = true)
        {
            var bags = new Dictionary<uint, int> { [Ore] = ore, [Log] = 1, [FireShard] = 2 };
            var own = counted ? null : new Dictionary<uint, int> { [Ore] = ore - 3 };
            var stock = new RecipeStock(bags, counted, null, starting: own);
            return stock.StacksOf(Planner.CraftEachOnce([gorget, other], catalog, stock.Available, new PlannerOptions())).Peak;
        }

        Assert.Equal(1, Peak(ore: 3)); // the first piece takes the place its ore leaves, the second comes in beside it before the log is gone
        Assert.Equal(2, Peak(ore: 4)); // one ore stays behind
        Assert.Equal(2, Peak(ore: 5, counted: false));
    }

    [Fact]
    public void Hunted_materials_leave_room_for_what_else_the_monsters_drop()
    {
        var catalog = new FakeCatalog();
        var gorget = catalog.AddRecipe(Gorget, Job.Armorer, 5, 1, (Fang, 1), (FancyDye, 1), (Ingot, 1));
        var stock = new RecipeStock(new Dictionary<uint, int> { [Ore] = 2 }, true, null);
        var plan = Planner.CraftOnce(gorget, catalog, stock.Available, new PlannerOptions { VendorMaxPrice = 9999 });

        Assert.Equal(Supply.Drop, plan[Fang]!.Supply);
        Assert.Equal(4, stock.NewStacks(plan).Count); // fang, dye, ingot, gorget
        // Fang and dye, the ingot (its ore makes room), the gorget before the ingot is gone, and one more for the monsters' other drops.
        Assert.Equal(4, stock.StacksOf(plan).Peak);
    }

    [Fact]
    public void Ignoring_inventory_still_counts_materials_actually_brought_to_the_bags()
    {
        var bags = new Dictionary<uint, int> { [Ore] = 9 };
        var stock = new RecipeStock(bags, countInventory: false, new Dictionary<uint, int> { [Ore] = 3 });
        Assert.Equal(3, stock.Available[Ore]);
        Assert.Equal(0, stock.Refresh(bags, afterRetainers: true).GetValueOrDefault(Ore));
        Assert.Equal(2, stock.Refresh(new Dictionary<uint, int> { [Ore] = 11 }, afterRetainers: true)[Ore]);
        Assert.Equal(0, stock.Refresh(new Dictionary<uint, int> { [Ore] = 7 }, afterRetainers: true).GetValueOrDefault(Ore));
    }

    [Fact]
    public void Replanning_after_an_exchange_keeps_starting_ore_excluded()
    {
        var catalog = new FakeCatalog();
        var ingot = catalog.RecipesFor(Ingot)[0];
        var gorget = catalog.AddRecipe(Gorget, Job.Armorer, 5, 1, (Ore, 3));
        var initial = new Dictionary<uint, int> { [Ore] = 2, [Log] = 4 };
        var stock = new RecipeStock(initial, countInventory: false, null);
        stock.Refresh(new Dictionary<uint, int> { [Ore] = 4, [Log] = 4 }, afterRetainers: false);
        stock.Crafted(ingot);

        // Two more ore arrived and two went into the ingot. The four logs haven't been touched.
        var bags = new Dictionary<uint, int> { [Ore] = 2, [Log] = 4, [Ingot] = 1 };
        var held = stock.Refresh(bags, afterRetainers: true);
        var plan = Planner.CraftEachOnce([ingot, gorget], catalog, held, new PlannerOptions(), stock.Completed);
        Assert.Equal(3, plan[Ore]!.Remaining);
        Assert.Equal(0, stock.OnHand(Ore));
        Assert.Equal(0, stock.OnHand(Log));
        Assert.Equal(2, initial[Ore]);
        Assert.Equal(gorget, Assert.Single(plan.CraftSteps).Recipe);
    }

    [Fact]
    public void Starting_stock_stays_untouched_when_counting_is_off()
    {
        var bags = new Dictionary<uint, int> { [Ore] = 2 };
        var stock = new RecipeStock(bags, false, null);
        bags[Ore] += 3;
        stock.Crafted(new FakeCatalog().RecipesFor(Ingot)[0]);
        bags[Ore] -= 2;

        Assert.Equal(1, stock.Refresh(bags, afterRetainers: true)[Ore]);
    }

    [Fact]
    public void A_craft_for_scrips_keeps_starting_ore_excluded_without_completing_a_log_entry()
    {
        var catalog = new FakeCatalog();
        var ingot = catalog.RecipesFor(Ingot)[0];
        var gorget = catalog.AddRecipe(Gorget, Job.Armorer, 5, 1, (Ore, 3));
        var stock = new RecipeStock(new Dictionary<uint, int> { [Ore] = 2 }, false, null);
        stock.Crafted(ingot, forScrips: true);
        var held = stock.Refresh(new Dictionary<uint, int> { [Ore] = 2 }, afterRetainers: false);

        Assert.Empty(stock.Completed);
        Assert.Equal(3, Planner.CraftOnce(gorget, catalog, held, new PlannerOptions())[Ore]!.Remaining);
    }

    [Fact]
    public void Confirmed_final_crafts_finish_the_log_even_when_one_part_is_crafted_twice()
    {
        var catalog = new FakeCatalog();
        var ingot = catalog.RecipesFor(Ingot)[0];
        var gorget = catalog.AddRecipe(Gorget, Job.Armorer, 5, 1, (Ingot, 2));
        var stock = new RecipeStock(new Dictionary<uint, int> { [Ore] = 3 }, countInventory: false, null);
        stock.Crafted(ingot);
        stock.Crafted(ingot);
        stock.Crafted(gorget);
        var held = stock.Refresh(new Dictionary<uint, int> { [Ore] = 1 }, afterRetainers: true);

        Assert.Equal(0, stock.OnHand(Ore));
        Assert.Empty(Planner.CraftEachOnce([ingot, gorget], catalog, held, new PlannerOptions(), stock.Completed).CraftSteps);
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
