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
        var stock = new RecipeStock(counts, true, null, bagHq: new Dictionary<uint, int> { [501] = hq });
        Assert.Equal(gain, stock.SpaceGain(Recipe, free, 2, _ => 999));
        Assert.Equal(0, stock.SpaceGain(Recipe, free, 2, i => i == 501 ? 0 : 999));
        Assert.Equal(0, stock.SpaceGain(Recipe, free, 2, i => i == 501 ? 1 : 999));
    }

    [Fact]
    public void One_nonstacking_result_spends_a_whole_slot_even_if_a_copy_is_already_in_the_bags()
    {
        var gear = Recipe with { Yield = 1 };
        var bags = new Dictionary<uint, int> { [201] = 2, [202] = 2, [13] = 1, [gear.ItemId] = 1 };
        int Limit(uint id) => id == gear.ItemId ? 1 : 999;
        var stock = new RecipeStock(bags, true, null, bagHq: new Dictionary<uint, int>());
        Assert.Equal(1, stock.SpaceGain(gear, 4, 2, Limit));
        Assert.Equal(0, stock.SpaceGain(gear, 3, 2, Limit));
        Assert.Equal(0, stock.SpaceGain(gear, 4, 2, id => id == gear.ItemId ? 0 : Limit(id)));
        Assert.Equal(0, stock.SpaceGain(gear with { Yield = 2 }, 4, 2, Limit));
        // A running order still only spends spare time on stackable parts.
        Assert.Equal(0, InventorySpace.Batch(gear, 1, 4, 2, id => new(bags[id], 0, Limit(id))));
    }

    [Fact]
    public void Each_unstackable_ingredient_spent_from_the_bags_frees_its_own_slot()
    {
        var bags = new Dictionary<uint, int> { [201] = 4, [202] = 8, [13] = 1 };
        var stock = new RecipeStock(bags, true, null, bagHq: new Dictionary<uint, int> { [201] = 2 });
        Assert.Equal(1, stock.SpaceGain(Recipe, 5, 2, id => id == 201 ? 1 : 999));
        var stack = new MaterialStack(4, 2, 1, ReservedNq: 1, ReservedHq: 1);
        Assert.Equal(2, stack.GuaranteedRelease(2));
        Assert.Equal(0, stack.GuaranteedRelease(3));
        Assert.Equal(0, (stack with { GatheringMore = true }).GuaranteedRelease(2));
        Assert.Equal(0, (stack with { Limit = 0 }).GuaranteedRelease(2));
    }

    [Fact]
    public void Starting_items_reservations_retainers_and_stale_quality_counts_cannot_make_room()
    {
        var bags = new Dictionary<uint, int> { [201] = 2, [202] = 2, [13] = 1 };
        var high = new Dictionary<uint, int>();
        var reserved = new Dictionary<uint, int> { [201] = 1 };
        int Gain(RecipeStock stock) => stock.SpaceGain(Recipe, 5, 2, _ => 999);
        Assert.Equal(0, Gain(new(bags, true, null)));
        Assert.Equal(0, Gain(new(bags, false, null, starting: reserved, bagHq: high)));
        Assert.Equal(0, Gain(new(bags, true, reserved, held: reserved, bagHq: high)));
        Assert.Equal(0, Gain(new(reserved, true, bags, bagHq: high)));
        var stock = new RecipeStock(bags, true, null, bagHq: high);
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
