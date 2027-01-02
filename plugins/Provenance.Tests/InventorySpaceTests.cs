using System;
using System.Collections.Generic;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Inventory;
using Provenance.Core.Logic.Planning;
using Xunit;

namespace Provenance.Tests;

public class InventorySpaceTests
{
    private static readonly RecipeInfo Recipe = new(101, 501, Job.Alchemist, 50, 0, 3, false,
        [new(201, 2), new(202, 2), new(13, 1)]);

    [Theory]
    [InlineData(0, 0, 5, 1)]   // The result needs one new slot.
    [InlineData(0, 0, 3, 0)]   // That slot cannot be the last one above the reserve.
    [InlineData(20, 10, 3, 2)]
    [InlineData(20, 10, 2, 0)]
    [InlineData(999, 0, 4, 1)]
    [InlineData(20, 0, 3, 0)]  // An HQ result still needs room.
    public void One_ready_recipe_counts_only_guaranteed_net_space(int result, int hq, int free, int gain)
    {
        var counts = new Dictionary<uint, int> { [201] = 2, [202] = 2, [13] = 1, [501] = result };
        var stock = new RecipeStock(counts, true, null, bagsHq: new Dictionary<uint, int> { [501] = hq });
        Assert.Equal(gain, stock.SpaceGain(Recipe, new(free, 2, _ => 999, _ => true)));
        Assert.Equal(0, stock.SpaceGain(Recipe, new(free, 2, i => i == 501 ? 0 : 999, _ => true)));
        Assert.Equal(0, stock.SpaceGain(Recipe, new(free, 2, i => i == 501 ? 1 : 999, _ => true)));
    }

    [Theory]
    [InlineData("top-up")]
    [InlineData("reserve")]
    [InlineData("different recipe")]
    [InlineData("no plan")]
    [InlineData("unreadable")]
    [InlineData("excluded")]
    public void A_space_craft_withdraws_on_a_changed_balance_even_on_a_retry(string change)
    {
        RecipeStock Bags(int amount, bool allowed = true) => new(
            new Dictionary<uint, int> { [201] = amount, [202] = amount, [13] = 1 },
            allowed, null, bagsHq: new Dictionary<uint, int>());
        var space = new SpaceCraft(Recipe.RecipeId);
        Assert.True(space.Check(Recipe, Bags(2), new(4, 2, _ => 999, _ => true)));
        Assert.True(space.Check(Recipe, Bags(2), new(4, 2, _ => 999, _ => true)));
        var next = change == "different recipe" ? Recipe with { RecipeId = 99 } : change == "no plan" ? null : Recipe;
        var stock = change == "unreadable" ? null : Bags(change == "top-up" ? 4 : 2, change != "excluded");
        Assert.False(space.Check(next, stock, new(change == "reserve" ? 3 : 4, 2, _ => 999, _ => true)));
        Assert.True(space.Withdrawn);
        Assert.False(space.Check(Recipe, Bags(2), new(4, 2, _ => 999, _ => true)));
    }

    [Theory]
    [InlineData("direct", true)]
    [InlineData("scrips", false)]
    [InlineData("double", false)]
    [InlineData("part", false)]
    [InlineData("buy", false)]
    [InlineData("withdraw", false)]
    [InlineData("missing", false)]
    public void Only_a_single_craft_with_inputs_in_the_bags_can_start_for_space(string kind, bool expected)
    {
        var target = new PlanLine { Recipe = Recipe, ItemId = Recipe.ItemId, Supply = Supply.Craft, Crafts = kind == "double" ? 2 : 1 };
        var ingredient = new PlanLine { ItemId = 201, Needed = 2, FromStock = kind is "buy" or "missing" ? 0 : 2,
            Supply = kind == "missing" ? Supply.Manual : Supply.Vendor };
        var stock = new RecipeStock(new Dictionary<uint, int> { [201] = kind == "withdraw" ? 1 : 2 }, true,
            new Dictionary<uint, int> { [201] = 4 });
        var plan = new Plan(new() { [target.ItemId] = target, [201] = ingredient },
            kind == "part" ? [ingredient, target] : [target], []);
        Assert.Equal(expected ? Recipe : null, stock.DirectCraft(plan, scrips: kind == "scrips"));
    }

    [Fact]
    public void One_nonstacking_result_spends_a_whole_slot_even_if_a_copy_is_already_in_the_bags()
    {
        var gear = Recipe with { Yield = 1 };
        var bags = new Dictionary<uint, int> { [201] = 2, [202] = 2, [13] = 1, [gear.ItemId] = 1 };
        int Limit(uint id) => id == gear.ItemId ? 1 : 999;
        var stock = new RecipeStock(bags, true, null, bagsHq: new Dictionary<uint, int>());
        Assert.Equal(1, stock.SpaceGain(gear, new(4, 2, Limit, _ => true)));
        Assert.Equal(0, stock.SpaceGain(gear, new(3, 2, Limit, _ => true)));
        Assert.Equal(0, stock.SpaceGain(gear, new(4, 2, id => id == gear.ItemId ? 0 : Limit(id), _ => true)));
        Assert.Equal(0, stock.SpaceGain(gear with { Yield = 2 }, new(4, 2, Limit, _ => true)));
        // A running order still only spends spare time on stackable parts.
        Assert.Equal(0, InventorySpace.Batch(gear, 1, 4, 2, id => new(bags[id], 0, Limit(id))));
    }

    [Fact]
    public void Each_unstackable_ingredient_spent_from_the_bags_frees_its_own_slot()
    {
        var bags = new Dictionary<uint, int> { [201] = 4, [202] = 8, [13] = 1 };
        var stock = new RecipeStock(bags, true, null, bagsHq: new Dictionary<uint, int> { [201] = 2 });
        Assert.Equal(1, stock.SpaceGain(Recipe, new(5, 2, id => id == 201 ? 1 : 999, _ => true)));
        var stack = new MaterialStack(4, 2, 1, ReservedNq: 1, ReservedHq: 1);
        Assert.Equal(2, stack.GuaranteedRelease(2));
        Assert.Equal(0, stack.GuaranteedRelease(3));
        Assert.Equal(0, (stack with { GatheringMore = true }).GuaranteedRelease(2));
        Assert.Equal(0, (stack with { Limit = 0 }).GuaranteedRelease(2));
    }

    [Fact]
    public void A_manual_armoury_choice_cannot_promise_to_empty_a_bag_slot()
    {
        var upgrade = Recipe with { Yield = 1, Ingredients = [new(201, 1), new(202, 2)] };
        var stock = new RecipeStock(new Dictionary<uint, int> { [201] = 1, [202] = 2 }, true, null,
            bagsHq: new Dictionary<uint, int>());
        var clear = new BagSpace(4, 2, id => id is 201 or 501 ? 1 : 999, id => id == 201);
        var ambiguous = clear with { OnlyInBags = _ => false }; // Equipped, in the Armoury Chest, or unreadable.
        Assert.Equal(1, stock.SpaceGain(upgrade, clear));
        Assert.Equal(0, stock.SpaceGain(upgrade, ambiguous));
        Assert.Equal(0, ambiguous.InputLimit(201));
        Assert.Equal(999, ambiguous.InputLimit(202));
        var space = new SpaceCraft(upgrade.RecipeId);
        Assert.True(space.Check(upgrade, stock, clear));
        Assert.False(space.Check(upgrade, stock, ambiguous));
        Assert.True(space.Withdrawn);
    }

    [Fact]
    public void Starting_items_reservations_retainers_and_stale_quality_counts_cannot_make_room()
    {
        var bags = new Dictionary<uint, int> { [201] = 2, [202] = 2, [13] = 1 };
        var high = new Dictionary<uint, int>();
        var reserved = new Dictionary<uint, int> { [201] = 1 };
        int Gain(RecipeStock stock) => stock.SpaceGain(Recipe, new(5, 2, _ => 999, _ => true));
        Assert.Equal(0, Gain(new(bags, true, null)));
        Assert.Equal(0, Gain(new(bags, false, null, starting: reserved, bagsHq: high)));
        Assert.Equal(0, Gain(new(bags, true, reserved, held: reserved, bagsHq: high)));
        Assert.Equal(0, Gain(new(reserved, true, bags, bagsHq: high)));
        var stock = new RecipeStock(bags, true, null, bagsHq: high);
        Assert.Equal(1, Gain(stock));
        stock.Refresh(bags, afterRetainers: true);
        Assert.Equal(0, Gain(stock));
    }

    [Fact]
    public void All_valid_ingredient_quality_splits_must_release_the_claimed_slots()
    {
        for (var nq = 0; nq <= 8; nq++)
        for (var hq = 0; hq <= 8; hq++)
        for (var used = 1; used <= nq + hq; used++)
        {
            var stack = new MaterialStack(nq + hq, hq, 3);
            var guaranteed = int.MaxValue;
            for (var n = Math.Max(0, used - hq); n <= Math.Min(nq, used); n++)
                guaranteed = Math.Min(guaranteed, (n == nq ? (nq + 2) / 3 : 0) + (used - n == hq ? (hq + 2) / 3 : 0));
            Assert.Equal(guaranteed, stack.GuaranteedRelease(used));
        }
    }
}
