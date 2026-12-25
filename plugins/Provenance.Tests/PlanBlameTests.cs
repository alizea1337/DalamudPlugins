using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Scrips;
using Xunit;
using static Provenance.Tests.FakeCatalog;

namespace Provenance.Tests;

public sealed class PlanBlameTests
{
    private const uint Charm = 610, Ring = 611;

    // Prepares the way the run does: the planner's plan, and every material it can't get with the reason it gives.
    private static PlanBlame.Prepare PlanWith(FakeCatalog catalog, Dictionary<uint, int>? stock = null) => recipes =>
    {
        var plan = Planner.CraftEachOnce(recipes, catalog, stock ?? new(), new PlannerOptions());
        return (plan, plan.Missing.Select(l => (l.ItemId, $"{catalog.ItemName(l.ItemId)}: {l.ManualReason}.")).ToList());
    };

    [Theory]
    [InlineData(2, 2, Charm, Ring)]
    [InlineData(3, 1, Ring, Charm)]
    public void A_shared_material_shortage_keeps_the_first_recipe_that_the_remaining_stock_can_cover(
        int charmCost, int ringCost, uint kept, uint omitted)
    {
        var catalog = new FakeCatalog();
        var charm = catalog.AddRecipe(Charm, Job.Goldsmith, 5, 1, (Mystery, charmCost));
        var ring = catalog.AddRecipe(Ring, Job.Goldsmith, 6, 1, (Mystery, ringCost));
        var lumber = catalog.RecipesFor(Lumber)[0];
        var batch = new[] { charm, ring, lumber };
        var prepare = PlanWith(catalog, new() { [Mystery] = 2 });

        var result = PlanBlame.Settle(batch, prepare);

        Assert.Null(result.Failure);
        Assert.Equal(new[] { kept, Lumber }, result.Kept.Select(r => r.ItemId));
        Assert.Equal(batch.Single(r => r.ItemId == omitted).RecipeId, Assert.Single(result.LeftOut).Key);
        Assert.True(result.Plan!.CanStart);
        Assert.Equal(result.Kept.Select(r => r.ItemId), result.Plan.CraftSteps.Select(s => s.ItemId));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Sharing_stock_keeps_the_exact_recipe_for_a_part_already_in_the_batch(bool partFirst)
    {
        var catalog = new FakeCatalog();
        const uint part = 612, clasp = 613;
        catalog.AddRecipe(part, Job.Goldsmith, 1, 1, (Mystery, 1));
        var exact = catalog.AddRecipe(part, Job.Goldsmith, 2, 1, (Ore, 1));
        var charm = catalog.AddRecipe(Charm, Job.Goldsmith, 5, 1, (part, 1), (Mystery, 1));
        var ring = catalog.AddRecipe(Ring, Job.Goldsmith, 6, 1, (Mystery, 1));
        var last = catalog.AddRecipe(clasp, Job.Goldsmith, 7, 1, (Mystery, 1));

        RecipeInfo[] batch = partFirst ? [exact, charm, ring, last] : [charm, ring, last, exact];
        var result = PlanBlame.Settle(batch, PlanWith(catalog, new() { [Mystery] = 2 }));

        Assert.Equal(batch.Where(r => r != last), result.Kept);
        Assert.Equal(last.RecipeId, Assert.Single(result.LeftOut).Key);
        Assert.Equal(exact.RecipeId, result.Plan![part]!.Recipe!.RecipeId);
    }

    [Fact]
    public void An_entry_whose_material_cannot_be_bought_is_left_out_and_the_others_still_go()
    {
        var catalog = new FakeCatalog();
        var charm = catalog.AddRecipe(Charm, Job.Goldsmith, 5, 1, (Mystery, 1), (Ore, 1));
        var ingot = catalog.RecipesFor(Ingot)[0];
        var lumber = catalog.RecipesFor(Lumber)[0];

        var result = PlanBlame.Settle(new[] { ingot, charm, lumber }, PlanWith(catalog));

        Assert.Null(result.Failure);
        Assert.Equal(new[] { Ingot, Lumber }, result.Kept.Select(r => r.ItemId));
        Assert.StartsWith("Mystery Thing:", Assert.Single(result.LeftOut, kv => kv.Key == charm.RecipeId).Value);
        Assert.Single(result.LeftOut);
        Assert.True(result.Plan!.CanStart);
    }

    [Fact]
    public void An_entry_that_uses_a_left_out_entry_is_left_out_with_it()
    {
        var catalog = new FakeCatalog();
        var charm = catalog.AddRecipe(Charm, Job.Goldsmith, 5, 1, (Mystery, 1));
        var ring = catalog.AddRecipe(Ring, Job.Goldsmith, 6, 1, (Charm, 1), (Ingot, 1));
        var lumber = catalog.RecipesFor(Lumber)[0];

        var result = PlanBlame.Settle(new[] { ring, charm, lumber }, PlanWith(catalog));

        Assert.Equal(new[] { Lumber }, result.Kept.Select(r => r.ItemId));
        Assert.Equal(new[] { ring.RecipeId, charm.RecipeId }.OrderBy(i => i), result.LeftOut.Keys.OrderBy(i => i));
    }

    [Fact]
    public void A_single_entry_that_cannot_go_fails_with_the_material_and_its_reason()
    {
        var catalog = new FakeCatalog();
        var charm = catalog.AddRecipe(Charm, Job.Goldsmith, 5, 1, (Mystery, 1));

        var result = PlanBlame.Settle(new[] { charm }, PlanWith(catalog));

        Assert.Empty(result.Kept);
        Assert.StartsWith("Mystery Thing:", result.Failure);
    }

    [Fact]
    public void A_missing_fishing_gearset_leaves_out_only_the_entries_that_fish()
    {
        var catalog = new FakeCatalog();
        var stew = catalog.RecipesFor(TroutStew)[0];
        var ingot = catalog.RecipesFor(Ingot)[0];
        const string noRod = "No gearset saved for FSH; save one so the run can change into it to fish.";

        var result = PlanBlame.Settle(new[] { stew, ingot }, recipes =>
        {
            var plan = Planner.CraftEachOnce(recipes, catalog, new Dictionary<uint, int>(), new PlannerOptions());
            var fishes = plan.Lines.Any(l => l.Supply == Supply.Fish && l.Remaining > 0);
            return (plan, fishes ? PlanBlame.ForFishing(plan, noRod).ToList() : new List<(uint, string)>());
        });

        Assert.Null(result.Failure);
        Assert.Equal(new[] { Ingot }, result.Kept.Select(r => r.ItemId));
        Assert.Equal(noRod, result.LeftOut[stew.RecipeId]);
    }

    [Fact]
    public void Missing_scrip_ingredients_only_block_purchases_that_still_need_that_currency()
    {
        var catalog = new FakeCatalog();
        const uint purple = 33913, orange = 41784;
        var option = new CollectableOption(Ingot, 9, 1, purple, 10, 12, 14, 500, 650, 800, 0, true);
        ScripTask[] tasks = [new(option, 1, 10)];
        var bags = new Dictionary<uint, int> { [Ore] = 1, [FireShard] = 1 };
        var stock = new RecipeStock(new Dictionary<uint, int>(bags), true, new Dictionary<uint, int> { [Ore] = 1 });
        var round = ScripPlanner.PlanRound(tasks, catalog, stock.Available, new PlannerOptions());
        var missing = PlanBlame.MissingScripMaterials(round, tasks, stock, bags);
        Assert.Equal(Ore, missing[purple]);
        ScripCost[] costs = [new(Charm, purple, 100, 2), new(Ring, orange, 100, 1), new(FancyDye, purple, 50, 1)];
        var problem = Assert.Single(PlanBlame.BlockedExchanges(costs, missing, _ => 1));
        Assert.Equal((Charm, Ore), problem);

        bags[Ore]++;
        Assert.Empty(PlanBlame.MissingScripMaterials(round, tasks, stock, bags));
    }

    [Fact]
    public void Scrip_delivery_counts_only_ore_that_arrived_during_the_visit()
    {
        var stock = new RecipeStock(new Dictionary<uint, int>(), true, new Dictionary<uint, int> { [Ore] = 5 });
        // Three ore arrived since the last plan, then the retainer delivered two.
        var before = new Dictionary<uint, int> { [Ore] = 3 };
        stock.ReceiveScripDelivery(new Dictionary<uint, int> { [Ore] = 5 }, before, new Dictionary<uint, int> { [Ore] = 3 });

        Assert.Equal(5, stock.OnHand(Ore));
        Assert.Equal(8, stock.Available[Ore]);
    }

    [Fact]
    public void The_scrip_craft_counts_a_delivered_stack_once_and_keeps_unrequested_ore_for_later()
    {
        var catalog = new FakeCatalog();
        var option = new CollectableOption(Ingot, 9, 1, 33913, 10, 12, 14, 500, 650, 800, 0, true);
        ScripTask[] tasks = [new(option, 1, 10)];
        var initial = new Dictionary<uint, int> { [Ore] = 3 };
        var stock = new RecipeStock(initial, false, new Dictionary<uint, int> { [Ore] = 7 });
        var bags = new Dictionary<uint, int> { [Ore] = 8 };
        // The game moved a stack of five for a request of two. Another retainer still holds two.
        stock.ReceiveScripDelivery(bags, initial, new Dictionary<uint, int> { [Ore] = 2 });
        var round = ScripPlanner.PlanRound(tasks, catalog, stock.Available, new PlannerOptions());
        Assert.Equal(0, round[Ore]!.Remaining);
        Assert.Equal(0, stock.ToWithdraw(round[Ore]!));
        Assert.Equal(7, stock.Available[Ore]);
        Assert.Equal(5, stock.OnHand(Ore));
    }

    [Fact]
    public void What_a_skipped_retainer_held_is_asked_of_another_that_holds_it()
    {
        var catalog = new FakeCatalog();
        var ring = catalog.AddRecipe(Ring, Job.Goldsmith, 5, 1, (Ore, 7));
        // One retainer holds 9, another 6: all is asked of the first, which can't be called.
        var stock = new RecipeStock(new Dictionary<uint, int>(), true, new Dictionary<uint, int> { [Ore] = 15 });
        var none = new Dictionary<uint, int>();
        var line = Planner.CraftOnce(ring, catalog, stock.Available, new PlannerOptions())[Ore]!;
        Assert.True(stock.WithdrawalMissing(line, none));

        stock.ReceiveScripDelivery(none, new Dictionary<uint, int> { [Ore] = 0 }, new Dictionary<uint, int> { [Ore] = 6 });
        var again = Planner.CraftOnce(ring, catalog, stock.Available, new PlannerOptions())[Ore]!;
        Assert.Equal(6, stock.ToWithdraw(again));
        Assert.Equal(1, again.Remaining); // got some other way
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(3, 3)]
    [InlineData(8, 5)]
    public void A_short_scrip_delivery_only_keeps_ore_still_in_the_retainer_cache(int cachedAfterVisit, int stillToFetch)
    {
        var catalog = new FakeCatalog();
        var ring = catalog.AddRecipe(Ring, Job.Goldsmith, 5, 1, (Ore, 7));
        var stock = new RecipeStock(new Dictionary<uint, int>(), true, new Dictionary<uint, int> { [Ore] = 7 });
        var promised = Planner.CraftOnce(ring, catalog, stock.Available, new PlannerOptions());
        var after = new Dictionary<uint, int>();
        if (cachedAfterVisit > 0) after[Ore] = cachedAfterVisit;

        stock.ReceiveScripDelivery(new Dictionary<uint, int> { [Ore] = 2 }, new Dictionary<uint, int> { [Ore] = 0 }, after);

        Assert.Equal(stillToFetch, stock.ToWithdraw(promised[Ore]!));
        Assert.Equal(2 + stillToFetch, stock.Available[Ore]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void One_collectable_still_funds_one_exchange_and_the_later_log_visit_keeps_its_own_items(int ignoredOre)
    {
        var catalog = new FakeCatalog();
        catalog.SetSources(FancyDye, new ItemSources(Obtain.Exchange, 0, Places: Place.OpenWorld));
        const uint purple = 33913;
        var option = new CollectableOption(Ingot, 9, 1, purple, 10, 12, 14, 500, 650, 800, 0, true);
        var charm = catalog.AddRecipe(Charm, Job.Goldsmith, 5, 1, (FancyDye, 1));
        var ring = catalog.AddRecipe(Ring, Job.Goldsmith, 5, 1, (FancyDye, 1));
        var independent = catalog.AddRecipe(612, Job.Goldsmith, 5, 1, (Mystery, 1));
        var expected = new Dictionary<uint, int> { [Ore] = 4, [FireShard] = 2, [Mystery] = 1 };
        var stock = new RecipeStock(new Dictionary<uint, int> { [Ore] = ignoredOre }, false, expected);
        var bags = new Dictionary<uint, int> { [Ore] = ignoredOre + 2, [FireShard] = 2 };
        var options = new PlannerOptions { BuyExchange = (_, _) => new BookPurchase(true, "earned with collectables") };
        var promised = ScripPlanner.PlanRound([new ScripTask(option, 2, 20)], catalog, stock.Available, options);
        Assert.Equal(4, stock.ToWithdraw(promised[Ore]!));
        var result = PlanBlame.Settle([charm, ring, independent], selected =>
        {
            var (plan, problems) = PrepareDelivery(catalog, stock, options)(selected);
            var needed = plan[FancyDye]?.Remaining ?? 0;
            ScripTask[] tasks = [new(option, needed, needed * 10)];
            var round = ScripPlanner.PlanRound(tasks, catalog, stock.Available, options);
            var missing = PlanBlame.MissingScripMaterials(round, tasks, stock, bags);
            var blocks = problems.ToList();
            var costs = new[] { new ScripCost(FancyDye, purple, 10, needed) };
            foreach (var (item, ingredient) in PlanBlame.BlockedExchanges(costs, missing, _ => 0))
                blocks.Add((item, catalog.ItemName(ingredient)));
            return (plan, blocks);
        });

        stock.ReceiveScripDelivery(bags, new Dictionary<uint, int> { [Ore] = ignoredOre, [FireShard] = 0 },
            new Dictionary<uint, int> { [Ore] = 2, [Mystery] = 1 });
        Assert.Equal(2, stock.ToWithdraw(promised[Ore]!));
        Assert.Equal(4, stock.Available[Ore]);
        Assert.Equal(new[] { charm, independent }, result.Kept);
        Assert.Equal(ring.RecipeId, Assert.Single(result.LeftOut).Key);
        Assert.Equal(catalog.ItemName(Ore), result.LeftOut[ring.RecipeId]);
        Assert.Equal(Supply.Exchange, result.Plan![FancyDye]!.Supply);
        Assert.Equal(1, stock.ToWithdraw(result.Plan[Mystery]!));
        // Only the ordinary visit retires the balance if the other retainer cannot deliver.
        stock.Refresh(bags, afterRetainers: true);
        Assert.Equal(0, stock.ToWithdraw(promised[Ore]!));
        Assert.Equal(2, stock.Available[Ore]);
    }

    [Fact]
    public void A_short_delivery_keeps_the_first_recipe_and_can_still_gather_the_missing_ore()
    {
        var catalog = new FakeCatalog();
        var charm = catalog.AddRecipe(Charm, Job.Goldsmith, 5, 1, (Mystery, 1), (Ore, 2));
        var ring = catalog.AddRecipe(Ring, Job.Goldsmith, 6, 1, (Mystery, 1));
        var stock = new RecipeStock(new Dictionary<uint, int> { [Mystery] = 3 }, false,
            new Dictionary<uint, int> { [Mystery] = 2, [Ore] = 2 });
        var bags = new Dictionary<uint, int> { [Mystery] = 4, [Ore] = 1 };
        var result = PlanBlame.AfterDelivery([charm, ring], stock, bags, PrepareDelivery(catalog, stock, new PlannerOptions()));

        Assert.Equal(charm, Assert.Single(result.Kept));
        Assert.Equal(ring.RecipeId, Assert.Single(result.LeftOut).Key);
        Assert.Contains(catalog.ItemName(Mystery), result.LeftOut[ring.RecipeId]);
        Assert.Equal(1, result.Plan![Ore]!.Remaining);
        Assert.Equal(1, stock.Available[Mystery]);
        Assert.Equal(0, stock.ToWithdraw(result.Plan[Mystery]!));
    }

    private static PlanBlame.Prepare PrepareDelivery(FakeCatalog catalog, RecipeStock stock, PlannerOptions options) => recipes =>
    {
        var plan = Planner.CraftEachOnce(recipes, catalog, stock.Available, options, stock.Completed);
        return (plan, plan.Missing.Select(l => (l.ItemId, catalog.ItemName(l.ItemId))).ToList());
    };

    private static IReadOnlyDictionary<uint, string> FailedVisit(IReadOnlyList<RecipeInfo> recipes, FakeCatalog catalog,
        PlannerOptions options, RecipeStock stock, Dictionary<uint, int> bags)
        => PlanBlame.AfterDelivery(recipes, stock, bags, PrepareDelivery(catalog, stock, options), catalog.ItemName).LeftOut;

    [Fact]
    public void A_failed_retainer_visit_keeps_the_entries_covered_by_a_partial_withdrawal()
    {
        var catalog = new FakeCatalog();
        var charm = catalog.AddRecipe(Charm, Job.Goldsmith, 5, 1, (Ore, 2), (FancyDye, 1));
        var ring = catalog.AddRecipe(Ring, Job.Goldsmith, 6, 1, (Ore, 2));
        var lumber = catalog.RecipesFor(Lumber)[0];
        var stock = new RecipeStock(new Dictionary<uint, int> { [Ore] = 1 }, true,
            new Dictionary<uint, int> { [Ore] = 3, [FancyDye] = 1 });
        var bags = new Dictionary<uint, int> { [Ore] = 2, [FancyDye] = 1 };

        var blocked = FailedVisit([charm, ring, lumber], catalog, new PlannerOptions(), stock, bags);

        Assert.Equal(ring.RecipeId, Assert.Single(blocked).Key);
        Assert.Equal(catalog.ItemName(Ore), blocked[ring.RecipeId]);
    }

    [Fact]
    public void A_trial_reports_the_missing_dye_even_if_both_recipes_compete_for_ore()
    {
        var catalog = new FakeCatalog();
        var charm = catalog.AddRecipe(Charm, Job.Goldsmith, 5, 1, (Ore, 1), (FancyDye, 1));
        var ring = catalog.AddRecipe(Ring, Job.Goldsmith, 5, 1, (Ore, 1));
        var stock = new RecipeStock(new Dictionary<uint, int> { [Ore] = 4 }, false,
            new Dictionary<uint, int> { [Ore] = 2, [FancyDye] = 1 });
        var bags = new Dictionary<uint, int> { [Ore] = 5 };
        var blocked = FailedVisit([charm, ring], catalog, new PlannerOptions(), stock, bags);

        Assert.Equal(charm.RecipeId, Assert.Single(blocked).Key);
        Assert.Equal(catalog.ItemName(FancyDye), blocked[charm.RecipeId]);
        Assert.Equal(1, stock.Available[Ore]);
        Assert.DoesNotContain(FancyDye, stock.Available.Keys);
        Assert.Equal(0, stock.ToWithdraw(Planner.CraftOnce(ring, catalog, stock.Available, new PlannerOptions())[Ore]!));
    }

    [Fact]
    public void The_log_synthesis_itself_does_not_depend_on_an_extra_ingot_from_the_retainer()
    {
        var catalog = new FakeCatalog();
        var ingot = catalog.RecipesFor(Ingot)[0];
        var charm = catalog.AddRecipe(Charm, Job.Goldsmith, 5, 1, (Ingot, 2));
        var bags = new Dictionary<uint, int> { [Ingot] = 4 };
        RecipeStock StartingStock() => new(bags, countInventory: false, new Dictionary<uint, int> { [Ingot] = 1 });
        var blocked = FailedVisit([charm, ingot], catalog, new PlannerOptions(), StartingStock(), bags);

        Assert.Equal(charm.RecipeId, Assert.Single(blocked).Key);
        Assert.Equal(catalog.ItemName(Ingot), blocked[charm.RecipeId]);
        var arrived = new Dictionary<uint, int> { [Ingot] = 5 };
        Assert.Empty(FailedVisit([charm, ingot], catalog, new PlannerOptions(), StartingStock(), arrived));
    }

    [Fact]
    public void When_the_ingot_entry_comes_last_its_yield_still_covers_the_first_consumer()
    {
        var catalog = new FakeCatalog();
        var ingot = catalog.RecipesFor(Ingot)[0];
        var first = catalog.RecipesFor(Spinnerbait)[0];
        var second = catalog.RecipesFor(CrowFly)[0];
        var bags = new Dictionary<uint, int> { [Ore] = 2, [FireShard] = 1 };
        var stock = new RecipeStock(bags, true, new Dictionary<uint, int> { [Ingot] = 1 });
        var blocked = FailedVisit([first, second, ingot], catalog, new PlannerOptions(), stock, bags);

        Assert.Equal(second.RecipeId, Assert.Single(blocked).Key);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void A_failed_bell_cannot_block_a_fish_recipe_using_bait_in_the_bags(int spareBait)
    {
        var catalog = new FakeCatalog();
        var stew = catalog.RecipesFor(TroutStew)[0];
        var charm = catalog.AddRecipe(Charm, Job.Goldsmith, 5, 1, (FancyDye, 1));
        var bags = new Dictionary<uint, int> { [Lugworm] = 2 };
        var stock = new RecipeStock(bags, false, new Dictionary<uint, int> { [FancyDye] = 1, [Lugworm] = spareBait });
        var options = new PlannerOptions { FishBaits = _ => [(Lugworm, 1.0)], BaitOnHand = id => bags.GetValueOrDefault(id) };
        var before = Planner.CraftOnce(stew, catalog, stock.Available, options);
        Assert.Equal(2, before[Lugworm]!.FromStock);
        Assert.Equal(0, stock.ToWithdraw(before[Lugworm]!));

        var blocked = FailedVisit([charm, stew], catalog, options, stock, bags);
        Assert.Equal(charm.RecipeId, Assert.Single(blocked).Key);
    }

    [Fact]
    public void A_failed_bell_does_not_blame_unrelated_materials_or_a_completed_entry()
    {
        var catalog = new FakeCatalog();
        var ingot = catalog.RecipesFor(Ingot)[0];
        var charm = catalog.AddRecipe(Charm, Job.Goldsmith, 5, 1, (FancyDye, 1));
        var lumber = catalog.RecipesFor(Lumber)[0];
        var initial = new Dictionary<uint, int> { [Log] = 3 };
        var stock = new RecipeStock(initial, true, new Dictionary<uint, int> { [Ore] = 2, [FancyDye] = 1 });
        stock.Crafted(ingot);

        var blocked = FailedVisit([ingot, charm, lumber], catalog, new PlannerOptions(),
            stock, new Dictionary<uint, int>());
        Assert.Equal(charm.RecipeId, Assert.Single(blocked).Key);
        Assert.Equal(catalog.ItemName(FancyDye), blocked[charm.RecipeId]);
    }

    [Fact]
    public void Failed_shopping_leaves_the_recipe_covered_by_the_last_dye_in_the_queue()
    {
        var catalog = new FakeCatalog();
        var charm = catalog.AddRecipe(Charm, Job.Goldsmith, 5, 1, (FancyDye, 1));
        var ring = catalog.AddRecipe(Ring, Job.Goldsmith, 6, 1, (FancyDye, 1));
        var batch = new[] { charm, ring };
        var stock = new Dictionary<uint, int> { [FancyDye] = 1 };
        Plan Make(IReadOnlyList<RecipeInfo> entries) => Planner.CraftEachOnce(entries, catalog, stock, new PlannerOptions());
        var failed = PlanBlame.StillShort(batch, [FancyDye], "No vendor", Make);
        Assert.Equal(ring.RecipeId, Assert.Single(failed));
        stock[FancyDye] = 0;
        Assert.Equal(new[] { charm.RecipeId, ring.RecipeId }, PlanBlame.StillShort(batch, [FancyDye], "No vendor", Make));
        stock[FancyDye] = 2;
        Assert.Empty(PlanBlame.StillShort(batch, [FancyDye], "No vendor", Make));
    }

    [Fact]
    public void A_vendor_that_turns_the_run_away_blames_only_the_entries_that_need_what_it_sells()
    {
        var catalog = new FakeCatalog();
        var charm = catalog.AddRecipe(Charm, Job.Goldsmith, 5, 1, (FancyDye, 1), (Ingot, 1));
        var ingot = catalog.RecipesFor(Ingot)[0];
        var lumber = catalog.RecipesFor(Lumber)[0];
        var batch = new[] { ingot, charm, lumber };
        var plan = Planner.CraftEachOnce(batch, catalog, new Dictionary<uint, int>(), new PlannerOptions());

        Assert.Equal(new[] { charm.RecipeId }, PlanBlame.RecipesNeeding(plan, batch, [FancyDye]));
        // Ore goes into the ingot and, through it, into the charm: both need it, the lumber doesn't.
        Assert.Equal(new[] { ingot.RecipeId, charm.RecipeId }, PlanBlame.RecipesNeeding(plan, batch, [Ore]));
        Assert.Empty(PlanBlame.RecipesNeeding(plan, batch, []));
    }

    [Fact]
    public void A_problem_no_entry_can_be_blamed_for_fails_the_whole_batch()
    {
        var catalog = new FakeCatalog();
        var ingot = catalog.RecipesFor(Ingot)[0];
        var lumber = catalog.RecipesFor(Lumber)[0];

        var result = PlanBlame.Settle(new[] { ingot, lumber },
            recipes => (Planner.CraftEachOnce(recipes, catalog, new Dictionary<uint, int>(), new PlannerOptions()),
                new List<(uint, string)> { (0, "No gearset saved for FSH.") }));

        Assert.Equal("No gearset saved for FSH.", result.Failure);
        Assert.Empty(result.LeftOut);
    }
}
