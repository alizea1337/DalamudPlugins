using System.Collections.Generic;
using Provenance.Core.Logic.Planning;
using Provenance.Modules.GrandCompany.Logic;
using Xunit;
using static Provenance.Tests.FakeCatalog;

namespace Provenance.Tests;

public class CompanyMaterialsTests
{
    [Fact]
    public void Prepares_only_the_shortfall_and_keeps_requested_ingredients_for_the_officer()
    {
        var requests = new[] { Request(8, Bow, 2), Request(8, Lumber, 3), Request(16, Ore, 10), Request(18, Trout, 3) };
        var bags = new Dictionary<uint, int> { [Bow] = 1, [Lumber] = 1, [Ore] = 8, [Trout] = 2 };
        var options = new PlannerOptions { CountOwnedTargets = false, HqOwned = _ => 0 };

        var plan = CompanyMaterials.Build(requests, new FakeCatalog(), bags, options).Plan;

        Assert.Equal(1, plan[Bow]!.Crafts);
        Assert.True(plan[Bow]!.Hq);
        Assert.Equal(4, plan[Lumber]!.Crafts); // Three for the officer, two for the bow, one already held.
        Assert.Equal(4, plan[Ore]!.Remaining); // Ten for the officer plus two for an ingot.
        Assert.Equal(1, plan[Trout]!.Remaining);
        Assert.Equal(Supply.Fish, plan[Trout]!.Supply);
        Assert.Equal(12, plan[Log]!.Remaining);
    }

    [Fact]
    public void Protected_gear_and_legacy_hq_ore_do_not_hide_the_top_up_needed_for_hand_in()
    {
        var requests = new[] { Request(8, Bow, 1), Request(16, Ore, 10), Request(18, Trout, 3) };
        var bags = new Dictionary<uint, int> { [Bow] = 1, [Ore] = 12, [Trout] = 2 };
        var result = CompanyMaterials.Build(requests, new FakeCatalog(), bags, new PlannerOptions(), item => item switch
        {
            Bow => new CompanyStock(),
            Ore => new CompanyStock(7, 5, 7, 5),
            _ => new CompanyStock(2, 0, 2, 0),
        });

        Assert.Equal(1, result.Plan[Bow]!.Crafts);
        Assert.Equal(1, result.Plan[Trout]!.Remaining);
        Assert.Equal(3, result.Plan[Ore]!.Remaining); // Three gathered ore finish the NQ stack. Two old HQ ores can go into the bow.
        Assert.Empty(result.Skipped);
    }

    [Fact]
    public void Two_normal_eggs_and_one_hq_egg_need_one_more_craft_to_make_a_stack_of_three()
    {
        var catalog = new FakeCatalog();
        catalog.AddRecipe(900, Provenance.Core.Logic.Catalog.Job.Culinarian, 1, 3, (Log, 1));
        var result = CompanyMaterials.Build([Request(15, 900, 3)], catalog, new Dictionary<uint, int>(),
            new PlannerOptions(), _ => new CompanyStock(2, 1, 2, 1));

        Assert.Empty(result.Skipped);
        Assert.Equal(1, result.Plan[900]!.Crafts);
        Assert.False(result.Plan[900]!.Hq);
        Assert.Equal(1, result.Plan[Log]!.Remaining);
    }

    [Fact]
    public void A_recipe_cannot_choose_between_a_spare_copy_and_protected_gear_of_the_same_quality()
    {
        var copies = new CompanyStock().Add(2, false).Add(1, true).Protect(false);
        Assert.Equal(0, copies.Ingredients(false));
        Assert.Equal(1, copies.Ingredients(true));
        Assert.Equal((0, 1), CompanyMaterials.Spare(copies, 2, false));
        var plan = CompanyMaterials.Build([Request(8, Lumber, 2), Request(8, Bow, 1)], new FakeCatalog(),
            new Dictionary<uint, int>(), new PlannerOptions(), id => id == Lumber ? copies : default).Plan;
        Assert.Equal(1, plan[Lumber]!.Remaining);
    }

    [Fact]
    public void A_recipe_can_use_only_what_the_largest_reserved_stack_can_spare()
    {
        var ore = new CompanyStock(7, 0, 5, 0); // Five in one bag slot and two in another.
        Assert.Equal((0, 0), CompanyMaterials.Spare(ore, 5, false));
        var materials = CompanyMaterials.Build([Request(16, Ore, 5), Request(8, Bow, 1)], new FakeCatalog(),
            new Dictionary<uint, int> { [Ore] = 7 }, new PlannerOptions(), id => id == Ore ? ore : default);
        Assert.Equal(2, materials.Plan[Ore]!.Remaining); // Whichever stack the recipe uses, five must survive.
    }

    [Fact]
    public void An_unavailable_material_skips_only_the_requests_that_still_need_it()
    {
        var requests = new[] { Request(8, Bow, 1), Request(8, RareLumber, 2), Request(18, Trout, 3) };
        var result = CompanyMaterials.Build(requests, new FakeCatalog(), new Dictionary<uint, int>(),
            new PlannerOptions(), unavailable: line => line.ItemId == TimedLog ? "No reachable node." : null);

        Assert.Equal("No reachable node.", result.Skipped[RareLumber]);
        Assert.Null(result.Plan[RareLumber]);
        Assert.Equal(1, result.Plan[Bow]!.Crafts);
        Assert.Equal(3, result.Plan[Trout]!.Remaining);
    }

    [Fact]
    public void A_master_book_the_character_can_buy_stays_on_the_production_plan()
    {
        var options = new PlannerOptions
        {
            MissingBook = recipe => recipe.ItemId == Bow ? 900u : 0,
            BuyBook = _ => new BookPurchase(true, "From the scrip exchange"),
        };
        var result = CompanyMaterials.Build([Request(8, Bow, 1)], new FakeCatalog(), new Dictionary<uint, int>(), options);

        Assert.Empty(result.Skipped);
        Assert.True(result.Plan[900]!.WillBuy);
        Assert.Equal(1, result.Plan[Bow]!.Crafts);
    }

    [Theory]
    [InlineData(8, 4, 5, 3, 4)]
    [InlineData(8, 6, 5, 8, 1)]
    [InlineData(2, 2, 5, 2, 0)]
    public void Crafting_leaves_a_complete_stack_for_the_officer(int nq, int hq, int requested, int spareNq, int spareHq)
    {
        Assert.Equal((spareNq, spareHq), CompanyMaterials.Spare(new CompanyStock(nq, hq, nq, hq), requested, true));
    }

    private static CompanyRequest Request(uint job, uint item, int quantity) => new(job, item, quantity, false, 0, 0);
}
