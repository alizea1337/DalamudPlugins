using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Planning;
using Provenance.Modules.Workbench.Logic;
using Xunit;
using static Provenance.Tests.FakeCatalog;

namespace Provenance.Tests;

/// <summary>The Crafter page: the recipe open in the crafting log, made from what's in the bags and nothing else.</summary>
public sealed class BagCraftsTests
{
    private static RecipeInfo LumberRecipe(FakeCatalog catalog) => catalog.RecipesFor(Lumber)[0];

    [Fact]
    public void The_bags_allow_as_many_crafts_as_their_materials_cover()
    {
        var catalog = new FakeCatalog();
        // Maple Lumber: 3 logs and a wind shard a craft.
        var bags = new Dictionary<uint, int> { [Log] = 10, [WindShard] = 5 };

        Assert.Equal(3, BagCrafts.Most(LumberRecipe(catalog), catalog, bags, new PlannerOptions()));
    }

    [Fact]
    public void The_open_recipe_is_crafted_as_often_as_asked_even_with_the_item_in_the_bags_and_an_easier_recipe_for_it()
    {
        var catalog = new FakeCatalog();
        var open = catalog.AddRecipe(Ingot, Job.Armorer, 30, yield: 2, (Ore, 3), (FireShard, 1));
        var bags = new Dictionary<uint, int> { [Ingot] = 40, [Ore] = 30, [FireShard] = 9 };

        var plan = BagCrafts.For(open, 4, catalog, bags, new PlannerOptions { CountOwnedTargets = true });

        var craft = Assert.Single(plan.Plan.CraftSteps);
        Assert.Equal(open.RecipeId, craft.Recipe!.RecipeId);
        Assert.Equal(4, craft.Crafts);
        Assert.Equal(12, plan.Plan[Ore]!.Needed);
        Assert.Empty(plan.Short);
    }

    [Fact]
    public void Intermediate_parts_are_crafted_from_the_bags_first()
    {
        var catalog = new FakeCatalog();
        var bow = catalog.RecipesFor(Bow)[0];
        // A bow: 2 lumber (3 logs each), 1 rivets (from an ingot), a wind shard. The rivets are in the bags already.
        var bags = new Dictionary<uint, int> { [Log] = 6, [WindShard] = 3, [Rivets] = 1 };

        var plan = BagCrafts.For(bow, 1, catalog, bags, new PlannerOptions());

        Assert.Equal(new[] { Lumber, Bow }, plan.Plan.CraftSteps.Select(s => s.ItemId));
        Assert.Equal(2, plan.Plan[Lumber]!.Crafts);
        Assert.Empty(plan.Short);
        Assert.Equal(1, BagCrafts.Most(bow, catalog, bags, new PlannerOptions()));
    }

    [Fact]
    public void A_material_the_bags_lack_is_short_and_never_gathered_or_bought()
    {
        var catalog = new FakeCatalog();
        var bags = new Dictionary<uint, int> { [Log] = 4, [WindShard] = 5 };

        var plan = BagCrafts.For(LumberRecipe(catalog), 2, catalog, bags, new PlannerOptions());

        var shortfall = Assert.Single(plan.Short);
        Assert.Equal(Log, shortfall.ItemId);
        Assert.Equal(2, shortfall.Missing);
        Assert.Equal(0, BagCrafts.Most(catalog.RecipesFor(Bow)[0], catalog, bags, new PlannerOptions()));
    }

    [Fact]
    public void A_locked_recipe_is_short_of_itself_with_the_reason_even_when_another_job_could_make_the_item()
    {
        var catalog = new FakeCatalog();
        var open = catalog.AddRecipe(Lumber, Job.Weaver, 40, yield: 1, (Log, 1));
        var options = new PlannerOptions { RecipeBlocker = r => r.Job == Job.Weaver ? "Needs WVR level 40" : null };
        var bags = new Dictionary<uint, int> { [Log] = 50, [WindShard] = 50 };

        var plan = BagCrafts.For(open, 1, catalog, bags, options);

        Assert.Empty(plan.Plan.CraftSteps);
        var shortfall = Assert.Single(plan.Short);
        Assert.Equal(Lumber, shortfall.ItemId);
        Assert.Equal("Needs WVR level 40", shortfall.Reason);
        Assert.Equal(0, BagCrafts.Most(open, catalog, bags, options));
    }

    [Fact]
    public void A_master_book_still_to_read_is_short_even_when_it_is_in_the_bags()
    {
        var catalog = new FakeCatalog();
        const uint book = 900;
        var open = catalog.RecipesFor(Ingot)[0];
        var options = new PlannerOptions { MissingBook = r => r.ItemId == Ingot ? book : 0 };
        var bags = new Dictionary<uint, int> { [Ore] = 20, [FireShard] = 20, [book] = 1 };

        var shortfall = Assert.Single(BagCrafts.For(open, 1, catalog, bags, options).Short);

        Assert.Equal(book, shortfall.ItemId);
        Assert.NotNull(shortfall.Reason);
    }

    [Fact]
    public void The_materials_list_says_what_a_craft_takes_what_the_bags_hold_and_what_is_crafted_first()
    {
        var catalog = new FakeCatalog();
        var bow = catalog.RecipesFor(Bow)[0];
        var bags = new Dictionary<uint, int> { [Log] = 12, [WindShard] = 4, [Rivets] = 3, [Lumber] = 1 };

        var rows = BagCrafts.Materials(BagCrafts.For(bow, 2, catalog, bags, new PlannerOptions()), bags);

        Assert.Equal(new[] { Lumber, Rivets, WindShard }, rows.Select(r => r.ItemId));
        var lumber = rows[0];
        Assert.Equal((2, 1, 3), (lumber.PerCraft, lumber.InBags, lumber.CraftedFirst));
        Assert.Equal((1, 3, 0), (rows[1].PerCraft, rows[1].InBags, rows[1].CraftedFirst));
        Assert.Equal((1, 4, 0), (rows[2].PerCraft, rows[2].InBags, rows[2].CraftedFirst));
    }

    [Fact]
    public void Plenty_in_the_bags_stops_at_the_limit()
    {
        var catalog = new FakeCatalog();
        var bags = new Dictionary<uint, int> { [Log] = 1_000_000, [WindShard] = 1_000_000 };

        Assert.Equal(BagCrafts.Limit, BagCrafts.Most(LumberRecipe(catalog), catalog, bags, new PlannerOptions()));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(500)]
    public void The_most_crafts_come_out_the_same_whatever_the_last_answer_was(int lastAnswer)
    {
        var catalog = new FakeCatalog();
        var bags = new Dictionary<uint, int> { [Log] = 10, [WindShard] = 5 };

        Assert.Equal(3, BagCrafts.Most(LumberRecipe(catalog), catalog, bags, new PlannerOptions(), lastAnswer));
    }

    [Fact]
    public void A_last_answer_the_bags_no_longer_cover_still_finds_zero()
    {
        var catalog = new FakeCatalog();
        var bags = new Dictionary<uint, int> { [Log] = 2, [WindShard] = 5 };

        Assert.Equal(0, BagCrafts.Most(LumberRecipe(catalog), catalog, bags, new PlannerOptions(), 4));
    }

    [Fact]
    public void The_items_that_matter_are_the_recipes_materials_all_the_way_down()
    {
        var catalog = new FakeCatalog();

        var items = BagCrafts.TreeItems(catalog.RecipesFor(Bow)[0], catalog);

        Assert.Equal(new[] { WindShard, FireShard, Log, Lumber, Rivets, Ore, Ingot }.Order(), items.Order());
    }
}

/// <summary>The Crafter page takes the recipe the player picks in the crafting log, never one a run left it on.</summary>
public sealed class CraftingLogFollowerTests
{
    [Fact]
    public void A_recipe_open_in_the_log_is_taken()
    {
        var follower = new CraftingLogFollower();

        Assert.Equal(12u, follower.Look(12, busy: false));
        Assert.Null(follower.Look(12, busy: false));
        Assert.Equal(30u, follower.Look(30, busy: false));
    }

    [Fact]
    public void Nothing_is_taken_while_a_run_crafts()
    {
        var follower = new CraftingLogFollower();

        Assert.Null(follower.Look(12, busy: true));
        Assert.Null(follower.Look(13, busy: true));
    }

    [Fact]
    public void The_recipe_a_run_left_the_log_on_is_not_taken_but_the_next_pick_is()
    {
        var follower = new CraftingLogFollower();
        follower.Look(50, busy: false);
        follower.Look(7, busy: true); // the run crafted a part

        Assert.Null(follower.Look(7, busy: false));
        Assert.Null(follower.Look(7, busy: false));
        Assert.Equal(50u, follower.Look(50, busy: false));
    }

    [Fact]
    public void Closing_and_opening_the_log_on_the_same_recipe_takes_nothing()
    {
        var follower = new CraftingLogFollower();
        follower.Look(7, busy: true);
        follower.Look(7, busy: false);

        Assert.Null(follower.Look(0, busy: false));
        Assert.Null(follower.Look(7, busy: false));
    }
}