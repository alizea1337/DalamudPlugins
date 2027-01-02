using System;
using System.Collections.Generic;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Crafting;
using Provenance.Core.Logic.Gathering;
using Provenance.Core.Logic.Inventory;
using Provenance.Core.Logic.Planning;
using Provenance.Modules.Workbench.Logic;
using Provenance.Modules.Deliveries.Logic;
using Provenance.Modules.Orders.Logic;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// Reserved items stay out of every other activity's reach: crafting ingredients, crafting food and medicine, and
/// aetherial reduction, at the pure decisions those callers use.
/// </summary>
public class ReservationConsumerTests
{
    private static readonly DateTime Now = new(2026, 12, 15, 12, 0, 0, DateTimeKind.Utc);
    private const uint MapleLumber = 5361;
    private const uint CompetentDraught = 36114;

    /// <summary>Leve 26 was interrupted: its 3 NQ and 1 HQ Maple Lumber stay reserved in the bags.</summary>
    private static ItemReservations InterruptedLeve()
    {
        var book = new ItemReservations(new List<ItemReservation>());
        book.Reserve("levequests", MapleLumber, hq: false, 3, Now);
        book.Reserve("levequests", MapleLumber, hq: true, 1, Now);
        return book;
    }

    [Fact]
    public void An_orders_craft_never_uses_the_lumber_an_interrupted_leve_reserved()
    {
        var book = InterruptedLeve();
        // Bags: 5 NQ, 2 HQ. An Orders crafter has no hand-in limit and keeps no HQ for the order here.
        var nq = IngredientStock.Usable(bag: 5, orderKeptHq: 0, limit: null, held: book.Held(MapleLumber, false, except: null));
        var hq = IngredientStock.Usable(bag: 2, orderKeptHq: 0, limit: null, held: book.Held(MapleLumber, true, except: null));
        Assert.Equal((2, 1), (nq, hq));

        // A recipe needing 4: only 3 are usable, so it's short (the run reports it or gathers more).
        Assert.False(IngredientStock.Enough(4, nq, hq));
        Assert.True(IngredientStock.Enough(3, nq, hq));

        // The game filled in 3 NQ: one of them is reserved, so the crafter swaps to HQ rather than start.
        Assert.Equal(IngredientPick.SwapToHq, CraftStartCheck.Pick(3, (3, 0), (nq, hq), hqFirst: false));
        Assert.False(CraftStartCheck.IngredientsFit(3, (3, 0), (nq, hq)));
        Assert.True(CraftStartCheck.IngredientsFit(3, (2, 1), (nq, hq)));
    }

    [Fact]
    public void A_workbench_craft_aiming_for_hq_never_takes_the_reserved_hq_lumber()
    {
        var book = InterruptedLeve();
        // Bags: 3 NQ, 2 HQ. The order keeps one HQ for itself too.
        var nq = IngredientStock.Usable(bag: 3, orderKeptHq: 0, limit: null, held: book.Held(MapleLumber, false));
        var hq = IngredientStock.Usable(bag: 2, orderKeptHq: 1, limit: null, held: book.Held(MapleLumber, true));
        Assert.Equal((0, 0), (nq, hq));
        Assert.False(IngredientStock.Enough(1, nq, hq));
        // The game put in the 2 HQ: neither may go in.
        Assert.False(CraftStartCheck.IngredientsFit(2, (0, 2), (nq, hq)));
    }

    [Fact]
    public void A_hand_in_callers_own_limit_still_loses_the_reserved_copies()
    {
        var book = InterruptedLeve();
        // Grand Company preparation: its own limit already leaves its hand-in out (5 NQ in the bags, 1 kept for it).
        Assert.Equal(1, IngredientStock.Usable(bag: 5, orderKeptHq: 0, limit: 4, held: book.Held(MapleLumber, false)));
    }

    [Fact]
    public void The_owner_crafts_with_its_own_reservation()
    {
        var book = InterruptedLeve();
        Assert.Equal(5, IngredientStock.Usable(bag: 5, orderKeptHq: 0, limit: null, held: book.Held(MapleLumber, false, except: "levequests")));
    }

    [Fact]
    public void With_nothing_reserved_the_counts_are_as_before()
    {
        // A character with no reservations, through the same calls the crafter, the planner and a batch make.
        var none = new ItemReservations(new List<ItemReservation>());
        Assert.Equal(5, IngredientStock.Usable(bag: 5, orderKeptHq: 0, limit: null, held: none.Held(MapleLumber, false, "orders")));
        Assert.Equal(1, IngredientStock.Usable(bag: 2, orderKeptHq: 1, limit: null, held: none.Held(MapleLumber, true)));
        Assert.Equal(4, IngredientStock.Usable(bag: 9, orderKeptHq: 0, limit: 4, held: none.Held(MapleLumber, false)));
        Assert.Equal(0, IngredientStock.Usable(bag: 0, orderKeptHq: 2, limit: null, held: none.Held(MapleLumber, true)));
        Assert.False(CraftStartCheck.CheckSelection(false, false, new[] { new Ingredient(MapleLumber, 1) }, null, none.HeldItems()));

        var all = new Dictionary<uint, int> { [MapleLumber] = 5 };
        var hq = new Dictionary<uint, int> { [MapleLumber] = 2 };
        none.Subtract(all, hq);
        Assert.Equal((5, 2), (all[MapleLumber], hq[MapleLumber]));

        var bags = new Dictionary<uint, int> { [MapleLumber] = 5 };
        var stock = new RecipeStock(bags, countInventory: true, retainers: null, none.HeldCounts(bags, hq));
        Assert.Same(bags, stock.Available);

        var sorted = ReducibleCollectables.Sort(new[] { 1u, 2u }, new HashSet<uint>(), none.HeldCollectableItems());
        Assert.False(sorted.Blocked);
        Assert.Equal(new[] { 1u, 2u }, sorted.Spare);
    }

    [Fact]
    public void A_reservation_on_an_ingredient_makes_the_crafter_check_the_selection()
    {
        var ingredients = new[] { new Ingredient(MapleLumber, 3), new Ingredient(2, 1) };
        var held = InterruptedLeve().HeldItems();
        Assert.True(CraftStartCheck.CheckSelection(false, false, ingredients, null, held));
        Assert.False(CraftStartCheck.CheckSelection(false, false, ingredients, null, new HashSet<uint>()));
        Assert.False(CraftStartCheck.CheckSelection(false, false, ingredients, null));
    }

    [Fact]
    public void An_unrelated_craft_never_drinks_the_draughts_leve_1633_reserved()
    {
        var book = new ItemReservations(new List<ItemReservation>());
        book.Reserve("levequests", CompetentDraught, hq: false, 3, Now);

        // Exactly the three in the bags: none is free, so the crafter goes on without medicine.
        var normal = ItemReservations.Free(3, book.Held(CompetentDraught, false));
        var high = ItemReservations.Free(0, book.Held(CompetentDraught, true));
        Assert.Equal((false, 0), CraftConsumable.StockFor(preferHq: true, normal, high));

        // A fourth one is free to drink.
        Assert.Equal((false, 1), CraftConsumable.StockFor(preferHq: false, ItemReservations.Free(4, 3), 0));
    }

    [Fact]
    public void A_reserved_nq_draught_doesnt_hold_back_the_hq_ones()
    {
        var book = new ItemReservations(new List<ItemReservation>());
        book.Reserve("levequests", CompetentDraught, hq: false, 3, Now);
        Assert.Equal((true, 2), CraftConsumable.StockFor(preferHq: true, ItemReservations.Free(3, book.Held(CompetentDraught, false)),
            ItemReservations.Free(2, book.Held(CompetentDraught, true))));
    }

    [Fact]
    public void A_paused_relic_runs_collectables_block_an_orders_reduction_and_say_which()
    {
        const uint relicCollectable = 44000, spare = 44001;
        var book = new ItemReservations(new List<ItemReservation>());
        book.Reserve("relics", relicCollectable, hq: false, 2, Now, collectable: true);

        // The game's reduction takes every collectable it lists, so a reserved one in the bags stops it.
        var sorted = ReducibleCollectables.Sort(new[] { relicCollectable, spare, relicCollectable }, new HashSet<uint>(), book.HeldCollectableItems());
        Assert.True(sorted.Blocked);
        Assert.False(sorted.AnyNeeded);
        Assert.Equal(new[] { relicCollectable }, sorted.Held);
        Assert.Equal(new[] { spare }, sorted.Spare);

        // Once the relic run releases them, they're spare like the rest.
        book.Release("relics");
        sorted = ReducibleCollectables.Sort(new[] { relicCollectable, spare }, new HashSet<uint>(), book.HeldCollectableItems());
        Assert.False(sorted.Blocked);
        Assert.Equal(new[] { relicCollectable, spare }, sorted.Spare);
    }

    [Fact]
    public void An_ordinary_reservation_of_the_same_item_doesnt_block_reduction()
    {
        var book = new ItemReservations(new List<ItemReservation>());
        book.Reserve("levequests", 44000, hq: false, 2, Now);
        Assert.False(ReducibleCollectables.Sort(new[] { 44000u }, new HashSet<uint>(), book.HeldCollectableItems()).Blocked);
    }

    [Fact]
    public void Collectables_the_order_needs_still_block_reduction_as_before()
    {
        var sorted = ReducibleCollectables.Sort(new[] { 1u, 2u }, new HashSet<uint> { 2 }, new HashSet<uint>());
        Assert.True(sorted.Blocked);
        Assert.True(sorted.AnyNeeded);
        Assert.Empty(sorted.Held);
        Assert.Equal(new[] { 1u }, sorted.Spare);
    }
    [Fact]
    public void A_crafting_batch_plans_without_the_reserved_lumber()
    {
        var bags = new Dictionary<uint, int> { [MapleLumber] = 7, [2] = 3 };
        var held = new Dictionary<uint, int> { [MapleLumber] = 4 };
        var stock = new RecipeStock(bags, countInventory: true, retainers: null, held);
        Assert.Equal(3, stock.OnHand(MapleLumber));
        Assert.Equal(3, stock.Available[MapleLumber]);
        Assert.Equal(3, stock.Available[2]);
    }

    [Fact]
    public void With_inventory_counting_off_the_reservation_isnt_left_out_twice()
    {
        var held = new Dictionary<uint, int> { [MapleLumber] = 4 };
        var stock = new RecipeStock(new Dictionary<uint, int> { [MapleLumber] = 5 }, countInventory: false, retainers: null, held);
        Assert.Equal(0, stock.OnHand(MapleLumber));
        // Two more arrive (bought for the batch): both count.
        stock.Refresh(new Dictionary<uint, int> { [MapleLumber] = 7 }, afterRetainers: false);
        Assert.Equal(2, stock.OnHand(MapleLumber));
    }
    [Fact]
    public void The_crafter_page_counts_crafts_without_the_reserved_lumber()
    {
        var catalog = new FakeCatalog();
        var bow = catalog.RecipesFor(FakeCatalog.Bow)[0];
        var book = new ItemReservations(new List<ItemReservation>());
        book.Reserve("levequests", FakeCatalog.Lumber, hq: false, 3, Now);
        // 5 lumber (1 HQ), rivets and shards for 4 bows: 2 lumber a bow, 3 NQ reserved.
        var bags = new Dictionary<uint, int> { [FakeCatalog.Lumber] = 5, [FakeCatalog.Rivets] = 4, [FakeCatalog.WindShard] = 4, [FakeCatalog.Log] = 0 };
        var hq = new Dictionary<uint, int> { [FakeCatalog.Lumber] = 1 };
        Assert.Equal(2, BagCrafts.Most(bow, catalog, bags, new PlannerOptions()));

        book.Subtract(bags, hq);

        Assert.Equal(1, BagCrafts.Most(bow, catalog, bags, new PlannerOptions()));
    }
    [Fact]
    public void Custom_deliveries_plan_crafts_and_purchases_without_the_reserved_items()
    {
        const uint windCrystal = 10, lumber = MapleLumber;
        var book = new ItemReservations(new List<ItemReservation>());
        book.Reserve("levequests", windCrystal, hq: false, 6, Now);
        book.Reserve("levequests", lumber, hq: false, 2, Now);

        // 10 crystals in the bags, 6 reserved: 4 free, 2 a craft, so 2 of the 3 wanted.
        var freeCrystals = ItemReservations.Free(10, book.Held(windCrystal, false));
        Assert.Equal(2, DeliveryPlanner.CraftsFromCrystals(3, new[] { (freeCrystals, 2) }));
        Assert.Equal(3, DeliveryPlanner.CraftsFromCrystals(3, new[] { (10, 2) }));

        // 3 lumber in the bags, 2 reserved: 2 crafts need 4, so 3 are bought.
        Assert.Equal(3, DeliveryPlanner.ToBuy(perCraft: 2, crafts: 2, free: ItemReservations.Free(3, book.Held(lumber, false))));
        Assert.Equal(0, DeliveryPlanner.ToBuy(perCraft: 2, crafts: 2, free: 5));
    }

    [Theory]
    [InlineData(3, 2, true)]
    [InlineData(2, 2, false)]
    [InlineData(1, 0, true)]
    public void A_delivery_hands_in_a_collectable_only_past_the_reserved_ones(int have, int held, bool hands)
        => Assert.Equal(hands, ItemReservations.CanSpend(have, held, 1));
    [Fact]
    public void Order_space_counts_reserved_copies_as_filling_slots_but_not_as_usable()
    {
        // 990 of a 999 stack in the bags, 500 of them reserved: the stack has room for 9, the order may use 490.
        var stack = new MaterialStack(990, 0, 999, ReservedNq: 500);
        Assert.Equal(9, stack.Room(false));
        Assert.Equal(490, stack.Available);
        Assert.True(InventorySpace.NeedsSlot(new GatherTarget(MapleLumber, Supply.Gather, 10, 10u), 10, stack));
        Assert.False(InventorySpace.NeedsSlot(new GatherTarget(MapleLumber, Supply.Gather, 9, 9u), 9, stack));
        // Nothing reserved: as before.
        Assert.Equal(990, new MaterialStack(990, 0, 999).Available);
    }

    [Fact]
    public void A_reduce_now_item_in_the_bags_is_seen_among_the_sorted_collectables()
    {
        var sorted = ReducibleCollectables.Sort(new[] { 1u, 2u }, new HashSet<uint>(), new HashSet<uint> { 2 });
        Assert.True(sorted.Holds(new HashSet<uint> { 1 }));
        // A reduce-now item that is reserved isn't waiting to be reduced: the held reason shows.
        Assert.False(sorted.Holds(new HashSet<uint> { 2 }));
        Assert.False(sorted.Holds(new HashSet<uint> { 3 }));
        Assert.False(sorted.Holds(null));
    }
    [Fact]
    public void Reserved_copies_stay_in_their_stacks_so_using_the_rest_frees_no_slot()
    {
        // 10 NQ, 6 reserved: using the 4 others never empties the stack.
        Assert.Equal(4, new MaterialStack(10, 0, 999, ReservedNq: 6).Available);
        Assert.Equal(0, new MaterialStack(10, 0, 999, ReservedNq: 6).ReleasedAtExtremeSplits(4));
        Assert.Equal(1, new MaterialStack(10, 0, 999).ReleasedAtExtremeSplits(10));
        // 6 NQ and 4 HQ, the HQ reserved: the NQ stack empties, the HQ one never does.
        var mixed = new MaterialStack(10, 4, 999, ReservedHq: 4);
        Assert.Equal(6, mixed.Available);
        Assert.Equal(1, mixed.ReleasedAtExtremeSplits(6));
        Assert.Equal(1, mixed.ReleasedAtExtremeSplits(10));
        Assert.Equal(2, new MaterialStack(10, 4, 999).ReleasedAtExtremeSplits(10));
    }

    [Fact]
    public void A_space_batch_counts_only_unreserved_ingredients_and_the_slots_they_really_free()
    {
        var catalog = new FakeCatalog();
        var recipe = catalog.AddRecipe(9001, Job.Alchemist, 50, 1, (9002, 2), (9003, 1));
        MaterialStack Output() => new(20, 10, 999);
        // Without reservations: 5 crafts empty both ingredient stacks.
        var plain = new Dictionary<uint, MaterialStack> { [9001] = Output(), [9002] = new(10, 0, 999), [9003] = new(5, 0, 999) };
        Assert.Equal(5, InventorySpace.Batch(recipe, 10, 5, 2, id => plain[id]));
        // 6 NQ of the first ingredient reserved: 2 crafts would free no slot, so none.
        var nq = new Dictionary<uint, MaterialStack> { [9001] = Output(), [9002] = new(10, 0, 999, ReservedNq: 6), [9003] = new(5, 0, 999) };
        Assert.Equal(0, InventorySpace.Batch(recipe, 10, 5, 2, id => nq[id]));
        // Its 4 HQ reserved instead: 3 crafts empty its NQ stack.
        var hq = new Dictionary<uint, MaterialStack> { [9001] = Output(), [9002] = new(10, 4, 999, ReservedHq: 4), [9003] = new(5, 0, 999) };
        Assert.Equal(3, InventorySpace.Batch(recipe, 10, 5, 2, id => hq[id]));
    }
}
