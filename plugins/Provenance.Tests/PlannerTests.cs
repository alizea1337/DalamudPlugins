using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Orders;
using Provenance.Core.Logic.Planning;
using Xunit;
using static Provenance.Tests.FakeCatalog;

namespace Provenance.Tests;

public class PlannerTests
{
    private static readonly FakeCatalog Catalog = new();
    private static readonly Dictionary<uint, int> Nothing = new();

    private static Plan Build(Order order, Dictionary<uint, int>? owned = null, PlannerOptions? options = null)
        => Planner.Build(order, Catalog, owned ?? Nothing, options ?? new PlannerOptions());

    private static Order OrderOf(params (uint Id, int Qty)[] lines)
    {
        var o = new Order();
        foreach (var (id, qty) in lines) o.Add(id, qty);
        return o;
    }

    [Fact]
    public void HQ_reservations_protect_net_gains_and_credit_saddlebag_restock()
    {
        var order = OrderOf((Bow, 1), (Lumber, 1));
        var options = new PlannerOptions { HqOwned = id => id == Lumber ? 2 : 0 };
        var makeMore = Build(order, options: options)[Lumber]!;
        Assert.Equal(2, makeMore.HqToKeepInBags(1, 1));
        var replanned = Build(order, options: options with { TargetGained = (_, _) => 1 })[Lumber]!;
        Assert.Equal(2, replanned.HqToKeepInBags(2, 0));
        order.Lines.Single(l => l.ItemId == Lumber).Mode = OrderMode.RestockTo;
        var restock = Build(order, options: options)[Lumber]!;
        Assert.Equal(0, restock.HqToKeepInBags(1, 1));
        Assert.Equal(1, restock.HqToKeepInBags(2, 0));
    }

    [Fact]
    public void Only_outstanding_HQ_targets_are_required_even_when_also_used_as_parts()
    {
        var order = OrderOf((Bow, 2), (Rivets, 1));
        order.Add(Rivets, 5, hq: false);
        var plan = Build(order);
        Assert.Equal(0, plan[Lumber]!.RequiredHqCrafts);
        Assert.Equal(3, plan[Rivets]!.Crafts); // eight needed, three per synthesis
        Assert.Equal(1, plan[Rivets]!.RequiredHqCrafts);
        Assert.Equal(1, plan[Rivets]!.HqTarget);
        Assert.Equal(2, plan[Bow]!.RequiredHqCrafts);
    }

    [Fact]
    public void Stock_covers_HQ_restock_but_not_HQ_make_more()
    {
        var order = OrderOf((Rivets, 4));
        order.Add(Rivets, 2, hq: true, mode: OrderMode.RestockTo);
        order.Add(Rivets, 5, hq: false, mode: OrderMode.RestockTo);
        var plan = Build(order, options: new PlannerOptions { HqOwned = _ => 6 });
        Assert.Equal(2, plan[Rivets]!.RequiredHqCrafts);
        var covered = Build(order, options: new PlannerOptions { HqOwned = _ => 6, CountOwnedTargets = true });
        Assert.Equal(0, covered[Rivets]!.RequiredHqCrafts);
    }

    [Fact]
    public void Expands_the_full_tree_with_yields()
    {
        // 2 bows: 4 lumber (12 logs, 4 wind), 2 rivets -> 1 craft yields 3 (1 ingot -> 2 ore, 1 fire; +1 fire)
        var plan = Build(OrderOf((Bow, 2)));

        Assert.Equal(2, plan[Bow]!.Crafts);
        Assert.Equal(4, plan[Lumber]!.Crafts);
        Assert.Equal(12, plan[Log]!.Needed);
        Assert.Equal(1, plan[Rivets]!.Crafts);
        Assert.Equal(3, plan[Rivets]!.Produced);
        Assert.Equal(1, plan[Ingot]!.Crafts);
        Assert.Equal(2, plan[Ore]!.Needed);
        Assert.Equal(2, plan[FireShard]!.Needed);
        Assert.Equal(4 + 2, plan[WindShard]!.Needed);
        Assert.True(plan.CanStart);
    }

    [Fact]
    public void Materials_below_an_hq_item_are_made_hq()
    {
        // HQ bow: the lumber, rivets and the ingot below them are made HQ; logs and ore aren't crafted.
        var hq = Build(OrderOf((Bow, 1)));
        Assert.True(hq[Bow]!.Hq);
        Assert.True(hq[Lumber]!.Hq);
        Assert.True(hq[Rivets]!.Hq);
        Assert.True(hq[Ingot]!.Hq);
        Assert.False(hq[Log]!.Hq);
        Assert.False(hq[Ore]!.Hq);

        // NQ bow: nothing is made HQ.
        var nq = new Order();
        nq.Add(Bow, 1, hq: false);
        Assert.All(Build(nq).Lines, l => Assert.False(l.Hq));
    }

    [Fact]
    public void A_crafter_far_above_an_hq_recipe_makes_its_materials_nq()
    {
        // Carpenter 90 is 10+ levels above the bow: lumber and rivets stay NQ, the bow itself is still HQ.
        var levels = new PlannerOptions { CrafterLevel = job => job == Job.Carpenter ? 90 : 50 };
        var plan = Build(OrderOf((Bow, 1)), options: levels);
        Assert.True(plan[Bow]!.Hq);
        Assert.True(plan[Bow]!.HqFromNqMaterials);
        Assert.False(plan[Lumber]!.Hq);
        Assert.False(plan[Rivets]!.Hq);
        Assert.False(plan[Ingot]!.Hq);

        // Each recipe is judged with its own crafter: carpenter 50 keeps the rivets HQ, blacksmith 90 makes the ingot NQ.
        var deeper = Build(OrderOf((Bow, 1)), options: new PlannerOptions { CrafterLevel = job => job == Job.Carpenter ? 50 : 90 });
        Assert.False(deeper[Bow]!.HqFromNqMaterials);
        Assert.True(deeper[Lumber]!.Hq);
        Assert.True(deeper[Rivets]!.Hq);
        Assert.True(deeper[Rivets]!.HqFromNqMaterials);
        Assert.False(deeper[Ingot]!.Hq);

        // No levels known: every crafted part under an HQ item is made HQ, as before.
        var unknown = Build(OrderOf((Bow, 1)));
        Assert.True(unknown[Rivets]!.Hq);
        Assert.True(unknown[Ingot]!.Hq);
        Assert.False(unknown[Bow]!.HqFromNqMaterials);
    }

    [Fact]
    public void A_part_shared_with_an_hq_recipe_that_needs_hq_materials_stays_hq()
    {
        // Rivets (blacksmith 90) take NQ ingots, spinnerbait (goldsmith 50) needs HQ ones: the ingot is made HQ.
        var options = new PlannerOptions { CrafterLevel = job => job == Job.Blacksmith ? 90 : 50 };
        Assert.True(Build(OrderOf((Rivets, 1), (Spinnerbait, 1)), options: options)[Ingot]!.Hq);
        Assert.True(Build(OrderOf((Spinnerbait, 1), (Rivets, 1)), options: options)[Ingot]!.Hq);
    }

    [Theory]
    [InlineData(90, 80, false, false, true)]
    [InlineData(80, 70, false, false, true)]
    [InlineData(89, 80, false, false, false)] // only 9 levels above
    [InlineData(79, 60, false, false, false)] // crafter below 80
    [InlineData(100, 50, true, false, false)] // expert recipe
    [InlineData(100, 50, false, true, false)] // needs a minimum quality
    public void Nq_materials_suffice_only_well_above_the_recipe(int crafter, int recipeLevel, bool expert, bool qualityRequired, bool expected)
    {
        var recipe = new RecipeInfo(1, Bow, Job.Carpenter, recipeLevel, 0, 1, expert, Array.Empty<Ingredient>(), RequiredQuality: qualityRequired ? 1 : 0);
        Assert.Equal(expected, HqMaterials.NqSuffice(recipe, crafter));
    }

    [Fact]
    public void Hq_materials_count_only_hq_stock()
    {
        // 2 lumber owned, 1 of them HQ; a bow takes 2.
        var owned = new Dictionary<uint, int> { [Lumber] = 2 };
        var hqOwned = new Dictionary<uint, int> { [Lumber] = 1 };
        var options = new PlannerOptions { HqOwned = id => hqOwned.GetValueOrDefault(id) };

        var hq = Build(OrderOf((Bow, 1)), owned, options);
        Assert.Equal(1, hq[Lumber]!.FromStock);
        Assert.Equal(1, hq[Lumber]!.Crafts);

        // An NQ bow, or no HQ counts given: every one owned counts.
        var nq = new Order();
        nq.Add(Bow, 1, hq: false);
        Assert.Equal(2, Build(nq, owned, options)[Lumber]!.FromStock);
        Assert.Equal(2, Build(OrderOf((Bow, 1)), owned)[Lumber]!.FromStock);
    }

    [Fact]
    public void Shared_intermediates_are_summed_before_rounding_up()
    {
        // bow needs 1 rivet, shield needs 2: 3 rivets is exactly one craft, not two.
        var plan = Build(OrderOf((Bow, 1), (Shield, 1)));
        Assert.Equal(3, plan[Rivets]!.Needed);
        Assert.Equal(1, plan[Rivets]!.Crafts);
    }

    [Fact]
    public void Items_only_gathered_in_special_content_are_got_by_hand()
    {
        var catalog = new FakeCatalog();
        const uint Special = 9100;
        catalog.SetSources(Special, new ItemSources(Obtain.GatherElsewhere, 0, Places: Place.CosmicExploration));
        var plan = Planner.Build(OrderOf((Special, 3)), catalog, new Dictionary<uint, int>(), new PlannerOptions());
        Assert.Equal(Supply.Manual, plan[Special]!.Supply);
        Assert.Equal("Only gathered in Cosmic Exploration, available under Expeditions", plan[Special]!.ManualReason);
        Assert.False(plan.CanStart);
        Assert.Equal(new[] { Special }, plan.TargetsNeeding(Special));

        // Gatherable in the open world as well: gathered there.
        catalog.SetSources(Special, new ItemSources(Obtain.Gather | Obtain.GatherElsewhere, 0, Places: Place.OpenWorld | Place.Diadem));
        Assert.Equal(Supply.Gather, Planner.Build(OrderOf((Special, 3)), catalog, new Dictionary<uint, int>(), new PlannerOptions())[Special]!.Supply);
    }

    [Theory]
    [InlineData(Obtain.FishElsewhere, Place.Diadem, "Only fished in the Diadem, available under Expeditions")]
    [InlineData(Obtain.FishElsewhere, Place.OceanFishing, "Only fished in Ocean Fishing, available under Expeditions")]
    [InlineData(Obtain.CraftElsewhere, Place.CosmicExploration, "Only crafted in Cosmic Exploration, available under Expeditions")]
    [InlineData(Obtain.GatherElsewhere | Obtain.FishElsewhere, Place.Diadem | Place.Other,
        "Only gathered or fished in the Diadem, available under Expeditions")]
    [InlineData(Obtain.GatherElsewhere, Place.Other, "Only gathered during quests or in content that's no longer in the game")]
    [InlineData(Obtain.GatherElsewhere, Place.Diadem | Place.CosmicExploration,
        "Only gathered in the Diadem or Cosmic Exploration, available under Expeditions")]
    [InlineData(Obtain.None, Place.CosmicExploration, "Only from Cosmic Exploration, available under Expeditions")]
    public void Special_content_is_named_in_the_reason(Obtain how, Place where, string reason)
    {
        var catalog = new FakeCatalog();
        const uint Special = 9101;
        catalog.SetSources(Special, new ItemSources(how, 0, Places: where));
        Assert.Equal(reason, Planner.Build(OrderOf((Special, 1)), catalog, new Dictionary<uint, int>(), new PlannerOptions())[Special]!.ManualReason);
    }

    [Fact]
    public void A_vendor_over_the_cap_is_named_before_special_content()
    {
        var catalog = new FakeCatalog();
        const uint Special = 9102;
        catalog.SetSources(Special, new ItemSources(Obtain.Vendor | Obtain.GatherElsewhere, 5000, Places: Place.Diadem));
        var line = Planner.Build(OrderOf((Special, 1)), catalog, new Dictionary<uint, int>(), new PlannerOptions { VendorMaxPrice = 1000 })[Special]!;
        Assert.Contains("above your cap", line.ManualReason);
    }

    [Fact]
    public void Finds_the_ordered_items_that_need_a_material()
    {
        var plan = Build(OrderOf((Bow, 1), (Shield, 1), (Ore, 5)));
        Assert.Equal(new[] { Bow, Shield }, plan.TargetsNeeding(Rivets));   // both use rivets
        Assert.Equal(new[] { Bow, Shield, Ore }, plan.TargetsNeeding(Ore)); // ore deep down, and ordered itself
        Assert.Equal(new[] { Shield }, plan.TargetsNeeding(Shield));
        Assert.Empty(plan.TargetsNeeding(Log + 999));
    }

    [Fact]
    public void Craft_steps_put_ingredients_before_products()
    {
        var plan = Build(OrderOf((Bow, 1)));
        var order = plan.CraftSteps.Select(l => l.ItemId).ToList();
        Assert.True(order.IndexOf(Ingot) < order.IndexOf(Rivets));
        Assert.True(order.IndexOf(Rivets) < order.IndexOf(Bow));
        Assert.True(order.IndexOf(Lumber) < order.IndexOf(Bow));
    }

    [Fact]
    public void Independent_parts_of_one_order_line_share_gearsets_without_changing_quantities_or_hq()
    {
        var catalog = new FakeCatalog();
        const uint partA = 700, trim = 701, partB = 702, armour = 710, next = 711;
        catalog.AddRecipe(partA, Job.Blacksmith, 5, 1, (Ore, 1));
        catalog.AddRecipe(trim, Job.Goldsmith, 5, 1, (Ore, 1));
        catalog.AddRecipe(partB, Job.Blacksmith, 5, 1, (Ore, 2));
        catalog.AddRecipe(armour, Job.Armorer, 5, 1, (partA, 1), (trim, 1), (partB, 2));
        catalog.AddRecipe(next, Job.Blacksmith, 5, 1, (Ore, 1));
        var order = OrderOf((armour, 2), (next, 1));
        var plan = Planner.Build(order, catalog, Nothing, new());

        Assert.Equal([partA, partB, trim, armour, next], plan.CraftSteps.Select(s => s.ItemId));
        Assert.Equal(4, plan[partB]!.Crafts);
        Assert.Equal(13, plan[Ore]!.Remaining);
        Assert.Equal(2, plan[armour]!.RequiredHqCrafts);
        Assert.All(plan.CraftSteps, s => Assert.True(s.Hq));
    }

    [Fact]
    public void A_craft_never_jumps_a_prerequisite_or_an_ordered_part_to_stay_on_the_same_job()
    {
        var catalog = new FakeCatalog();
        const uint first = 700, plate = 701, handle = 702, tool = 703;
        catalog.AddRecipe(first, Job.Blacksmith, 5, 1, (Ore, 1));
        catalog.AddRecipe(plate, Job.Armorer, 5, 1, (Ore, 2));
        catalog.AddRecipe(handle, Job.Blacksmith, 5, 1, (plate, 1));
        catalog.AddRecipe(tool, Job.Armorer, 5, 1, (first, 1), (handle, 1));
        var plan = Planner.Build(OrderOf((tool, 1)), catalog, Nothing, new());
        var ids = plan.CraftSteps.Select(s => s.ItemId).ToList();
        Assert.True(ids.IndexOf(plate) < ids.IndexOf(handle));
        Assert.Equal(tool, ids.Last());

        var explicitPart = Planner.Build(OrderOf((plate, 1), (tool, 1)), catalog, Nothing, new());
        Assert.Equal([plate, first, handle, tool], explicitPart.CraftSteps.Select(s => s.ItemId));
    }

    [Fact]
    public void A_tie_in_gear_changes_including_the_finished_product_keeps_the_original_order()
    {
        var catalog = new FakeCatalog();
        const uint previous = 699, partA = 700, trim = 701, partB = 702, armour = 710;
        catalog.AddRecipe(previous, Job.Blacksmith, 5, 1, (Ore, 1));
        catalog.AddRecipe(partA, Job.Blacksmith, 5, 1, (Ore, 1));
        catalog.AddRecipe(trim, Job.Armorer, 5, 1, (Ore, 1));
        catalog.AddRecipe(partB, Job.Blacksmith, 5, 1, (Ore, 1));
        catalog.AddRecipe(armour, Job.Blacksmith, 5, 1, (partA, 1), (trim, 1), (partB, 1));
        var plan = Planner.Build(OrderOf((previous, 1), (armour, 1)), catalog, Nothing, new());
        Assert.Equal([previous, partA, trim, partB, armour], plan.CraftSteps.Select(s => s.ItemId));
    }

    [Fact]
    public void An_order_is_crafted_line_by_line_even_when_that_changes_job_more_often()
    {
        // Two armours that each need a smith's part. Log entries group the parts (ExactRecipePlanTests); an order keeps the player's order.
        var catalog = new FakeCatalog();
        const uint partA = 700, partB = 701, armourA = 710, armourB = 711;
        catalog.AddRecipe(partA, Job.Blacksmith, 5, 1, (Ore, 1));
        catalog.AddRecipe(partB, Job.Blacksmith, 5, 1, (Ore, 2));
        catalog.AddRecipe(armourA, Job.Armorer, 5, 1, (partA, 1));
        catalog.AddRecipe(armourB, Job.Armorer, 5, 1, (partB, 1));

        var plan = Planner.Build(OrderOf((armourA, 1), (armourB, 1)), catalog, new Dictionary<uint, int>(), new PlannerOptions());

        Assert.Equal(new[] { partA, armourA, partB, armourB }, plan.CraftSteps.Select(s => s.ItemId));
    }

    [Fact]
    public void Owned_intermediates_cut_the_tree_below_them()
    {
        var plan = Build(OrderOf((Bow, 1)), new Dictionary<uint, int> { [Lumber] = 2, [Rivets] = 5 });
        Assert.Equal(0, plan[Lumber]!.Crafts);
        Assert.Equal(0, plan[Rivets]!.Crafts);
        Assert.Null(plan[Log]);
        Assert.Null(plan[Ingot]);
        Assert.Single(plan.CraftSteps);
    }

    [Fact]
    public void Owned_finished_items_are_ignored_unless_asked()
    {
        var owned = new Dictionary<uint, int> { [Bow] = 1 };
        Assert.Equal(1, Build(OrderOf((Bow, 1)), owned)[Bow]!.Crafts);
        Assert.Equal(0, Build(OrderOf((Bow, 1)), owned, new PlannerOptions { CountOwnedTargets = true })[Bow]!.Crafts);
    }

    [Fact]
    public void Timed_only_materials_are_marked_timed()
    {
        var plan = Build(OrderOf((RareLumber, 1)));
        Assert.Equal(Supply.GatherTimed, plan[TimedLog]!.Supply);
        Assert.Equal(1, plan.Count(Supply.GatherTimed));
    }

    [Fact]
    public void Items_only_from_reduction_plan_as_reduce()
    {
        const uint Sand = 12936, Moraine = 5214;
        var catalog = new FakeCatalog();
        catalog.SetSources(Moraine, new ItemSources(Obtain.Gather, 0, Places: Place.OpenWorld));
        catalog.SetReducedFrom(Sand, Moraine);
        var plan = Planner.Build(OrderOf((Sand, 5)), catalog, new Dictionary<uint, int>(), new PlannerOptions());
        Assert.Equal(Supply.Reduce, plan[Sand]!.Supply);
        Assert.Equal(5, plan[Sand]!.Remaining);
        Assert.True(plan.CanStart);
        // Another source the run can use comes first.
        catalog.SetSources(Sand, new ItemSources(Obtain.Gather | Obtain.Reduce, 0, Places: Place.OpenWorld));
        Assert.Equal(Supply.Gather, Planner.Build(OrderOf((Sand, 5)), catalog, new Dictionary<uint, int>(), new PlannerOptions())[Sand]!.Supply);
    }

    [Fact]
    public void An_exchange_item_to_restock_buys_only_what_is_missing()
    {
        // The materia helper puts materia on the order to hold the plan's whole amount: what you have counts.
        const uint Materia = 41760;
        var catalog = new FakeCatalog();
        catalog.SetSources(Materia, new ItemSources(Obtain.Exchange, 0, Places: Place.OpenWorld));
        var asked = 0;
        var options = new PlannerOptions { BuyExchange = (_, amount) => { asked = amount; return new BookPurchase(true, "bought with scrips"); } };
        var order = new Order();
        order.Add(Materia, 9, hq: false, mode: OrderMode.RestockTo);
        var plan = Planner.Build(order, catalog, new Dictionary<uint, int> { [Materia] = 4 }, options);
        Assert.Equal(Supply.Exchange, plan[Materia]!.Supply);
        Assert.Equal(5, asked);
        Assert.True(plan[Materia]!.WillBuy);
    }

    [Fact]
    public void A_run_with_scrips_of_its_own_does_not_go_by_what_another_plan_buys()
    {
        const uint Corn = 49229;
        var catalog = new FakeCatalog();
        catalog.SetSources(Corn, new ItemSources(Obtain.Exchange, 0, Places: Place.OpenWorld));
        var order = new PlannerOptions { BuyExchange = (_, _) => new BookPurchase(false, "not on that order"), BuyBook = _ => new BookPurchase(false, "nor that") };
        Plan With(PlannerOptions options) => Planner.Build(OrderOf((Corn, 10)), catalog, new Dictionary<uint, int>(), options);
        Assert.NotEmpty(With(order).Missing);
        Assert.Empty(With(order.WithOwnScrips((id, amount) => id == Corn && amount == 10)).Missing);
        // What it can't pay for or earn either keeps its reason, and what no exchange sells stays unknown.
        Assert.Equal("not on that order", Assert.Single(With(order.WithOwnScrips((_, _) => false)).Missing).ManualReason);
        Assert.Null((order with { BuyBook = _ => null }).WithOwnScrips((_, _) => true).BuyBook!(1));
        Assert.True(order.WithOwnScrips((_, amount) => amount == 1).BuyBook!(1)!.CanBuy);
        // Nor does what that plan buys with its scrips count as paid for here.
        var buys = new PlannerOptions { BuyExchange = (_, _) => new BookPurchase(true, "bought for that order") }.WithOwnScrips((_, _) => false, "spoken for");
        Assert.Equal("spoken for", Assert.Single(With(buys).Missing).ManualReason);
    }

    [Fact]
    public void Items_only_from_a_scrip_exchange_are_bought_there()
    {
        const uint Corn = 49229;
        var catalog = new FakeCatalog();
        catalog.SetSources(Corn, new ItemSources(Obtain.Exchange, 0, Places: Place.OpenWorld));
        var asked = 0;
        var options = new PlannerOptions { CountOwnedTargets = true, BuyExchange = (id, amount) => { asked = amount; return new BookPurchase(true, "bought with scrips"); } };
        var plan = Planner.Build(OrderOf((Corn, 10)), catalog, new Dictionary<uint, int> { [Corn] = 3 }, options);
        Assert.Equal(Supply.Exchange, plan[Corn]!.Supply);
        Assert.Equal(7, asked);              // asked for what's still missing
        Assert.True(plan[Corn]!.WillBuy);
        Assert.True(plan.CanStart);

        // The run can't buy it (no scrips and earning is off): it's one to get yourself, with the reason.
        options = new PlannerOptions { BuyExchange = (_, _) => new BookPurchase(false, "costs 15 Orange Crafters' Scrips each") };
        plan = Planner.Build(OrderOf((Corn, 10)), catalog, new Dictionary<uint, int>(), options);
        Assert.False(plan[Corn]!.WillBuy);
        Assert.Contains(plan.Missing, l => l.ItemId == Corn);
        Assert.Contains("Orange Crafters' Scrips", plan[Corn]!.ManualReason);

        // Anything else that supplies it comes first.
        catalog.SetSources(Corn, new ItemSources(Obtain.Gather | Obtain.Exchange, 0, Places: Place.OpenWorld));
        Assert.Equal(Supply.Gather, Planner.Build(OrderOf((Corn, 10)), catalog, new Dictionary<uint, int>(), options)[Corn]!.Supply);
    }

    [Theory]
    [InlineData(Place.None, "collectables a run can't get")]
    [InlineData(Place.Diadem, "the Diadem")]
    public void Reduction_a_run_cant_do_says_why(Place where, string named)
    {
        const uint Sand = 12940;
        var catalog = new FakeCatalog();
        catalog.SetSources(Sand, new ItemSources(Obtain.ReduceElsewhere, 0, Places: where));
        var plan = Planner.Build(OrderOf((Sand, 2)), catalog, new Dictionary<uint, int>(), new PlannerOptions());
        Assert.Equal(Supply.Manual, plan[Sand]!.Supply);
        Assert.Contains("aetherial reduction", plan[Sand]!.ManualReason);
        Assert.Contains(named, plan[Sand]!.ManualReason);
        Assert.False(plan.CanStart);
    }

    [Fact]
    public void Vendor_over_the_cap_becomes_manual_and_blocks_start()
    {
        var order = OrderOf((FancyDye, 2));
        var capped = Build(order, options: new PlannerOptions { VendorMaxPrice = 1000 });
        Assert.Equal(Supply.Manual, capped[FancyDye]!.Supply);
        Assert.False(capped.CanStart);
        Assert.Contains("above your cap", capped.Missing.Single().ManualReason);

        var uncapped = Build(order, options: new PlannerOptions { VendorMaxPrice = 0 });
        Assert.Equal(Supply.Vendor, uncapped[FancyDye]!.Supply);
        Assert.Equal(10000, uncapped.VendorGil);
        Assert.True(uncapped.CanStart);
    }

    /// <summary>The gil vendors of these items don't sell to this character yet.</summary>
    private static PlannerOptions Closed(params uint[] items)
        => new() { VendorBlocker = id => items.Contains(id) ? "Sold by the moogle, who wants a quest first" : null };

    [Fact]
    public void An_item_its_vendors_do_not_sell_yet_is_got_another_way()
        => Assert.Equal(Supply.Fish, Build(OrderOf((Fish, 1)), options: Closed(Fish))[Fish]!.Supply);

    [Fact]
    public void Without_another_way_the_plan_says_what_the_vendor_wants()
    {
        var line = Build(OrderOf((FancyDye, 1)), options: Closed(FancyDye) with { VendorMaxPrice = 1000 })[FancyDye]!;
        Assert.Equal(Supply.Manual, line.Supply);
        Assert.Equal("Sold by the moogle, who wants a quest first", line.ManualReason);
    }

    [Fact]
    public void Bait_its_vendors_do_not_sell_yet_goes_to_the_stand_in_unless_that_is_closed_too()
    {
        var fishing = Fishing(new() { [Trout] = new[] { (Lugworm, 1.0) } }, fallback: VersatileLure);
        var stoodIn = Build(OrderOf((Trout, 5)), options: fishing with { VendorBlocker = Closed(Lugworm).VendorBlocker });
        Assert.Equal(Supply.Vendor, stoodIn[VersatileLure]!.Supply);
        Assert.Equal(5, stoodIn[VersatileLure]!.Needed);

        var none = Build(OrderOf((Trout, 5)), options: fishing with { VendorBlocker = Closed(Lugworm, VersatileLure).VendorBlocker });
        Assert.Null(none[VersatileLure]);
        Assert.Equal(Supply.Manual, none[Lugworm]!.Supply);
        Assert.Equal("Sold by the moogle, who wants a quest first", none[Lugworm]!.ManualReason);
    }

    [Fact]
    public void Prefer_vendor_switches_fish_to_buying()
    {
        Assert.Equal(Supply.Vendor, Build(OrderOf((Fish, 1)), options: new PlannerOptions { PreferVendor = true })[Fish]!.Supply);
        Assert.Equal(Supply.Fish, Build(OrderOf((Fish, 1)), options: new PlannerOptions { PreferVendor = false })[Fish]!.Supply);
    }

    [Fact]
    public void Items_without_a_source_block_until_owned()
    {
        Assert.False(Build(OrderOf((Mystery, 1))).CanStart);
        var owned = Build(OrderOf((Mystery, 1)), options: new PlannerOptions { CountOwnedTargets = true }, owned: new Dictionary<uint, int> { [Mystery] = 1 });
        Assert.True(owned.CanStart);
    }

    [Fact]
    public void Drops_are_a_source()
    {
        Assert.Equal(Supply.Drop, Build(OrderOf((Fang, 3)))[Fang]!.Supply);
    }

    [Fact]
    public void Tree_shows_branch_quantities()
    {
        var plan = Build(OrderOf((Bow, 2)));
        var root = Assert.Single(plan.Tree);
        Assert.Equal(Bow, root.ItemId);
        var lumber = root.Children.Single(c => c.ItemId == Lumber);
        Assert.Equal(4, lumber.Quantity);
        Assert.Equal(12, lumber.Children.Single(c => c.ItemId == Log).Quantity);
    }

    [Fact]
    public void Explicit_recipe_id_is_respected()
    {
        var catalog = new FakeCatalog();
        var alt = catalog.AddRecipe(Lumber, Provenance.Core.Logic.Catalog.Job.Weaver, 90, 1, (Ore, 1));
        var order = new Order();
        order.Add(Lumber, 1, alt.RecipeId);
        var plan = Planner.Build(order, catalog, Nothing, new PlannerOptions());
        Assert.Equal(alt.RecipeId, plan[Lumber]!.Recipe!.RecipeId);
        Assert.Null(plan[Log]);
    }

    [Fact]
    public void Empty_order_gives_empty_plan()
    {
        var plan = Build(new Order());
        Assert.False(plan.CanStart);
        Assert.Empty(plan.Lines);
    }

    // ------------------------------------------------------------------ bait

    /// <summary>Fishing options: bait per catch by fish, spare bait, a stand-in and the bags' bait counts.</summary>
    private static PlannerOptions Fishing(Dictionary<uint, (uint Bait, double PerCatch)[]> baits, int spare = 0, uint fallback = 0,
        Dictionary<uint, int>? bags = null, uint cap = 2000, Func<uint, string?>? source = null, bool preferVendor = false)
        => new()
        {
            PreferVendor = preferVendor,
            VendorMaxPrice = cap,
            FishBaits = id => baits.TryGetValue(id, out var b) ? b : Array.Empty<(uint, double)>(),
            SpareBait = spare,
            FallbackBait = fallback,
            BaitOnHand = bags == null ? null : id => bags.GetValueOrDefault(id),
            BaitSource = source,
        };

    [Fact]
    public void Bait_sold_only_for_scrips_is_bought_at_the_exchange()
    {
        const uint Maggots = 43858;
        var catalog = new FakeCatalog();
        catalog.SetSources(Maggots, new ItemSources(Obtain.Exchange, 0, Places: Place.OpenWorld));
        var options = new PlannerOptions
        {
            FishBaits = id => id == Trout ? new[] { (Maggots, 2.0) } : Array.Empty<(uint, double)>(),
            SpareBait = 10,
            FallbackBait = VersatileLure,
            ScripBait = _ => true,
            BuyExchange = (_, _) => new BookPurchase(true, "5 Orange Gatherers' Scrips each"),
        };
        var plan = Planner.Build(OrderOf((Trout, 10)), catalog, Nothing, options);
        var bait = plan[Maggots]!;
        Assert.Equal(Supply.Exchange, bait.Supply);
        Assert.Equal(20 + 10, bait.Needed);            // the catches plus the spare
        Assert.True(bait.WillBuy);
        Assert.Equal(new[] { Trout }, bait.NeededFor);
        Assert.Null(plan[VersatileLure]);              // no stand-in needed
        // Bait is no material that may be sold as left over, and neither is anything the plan no longer knows.
        Assert.False(plan.BuysAsMaterial(Maggots));
        Assert.True(plan.BuysAsMaterial(Trout));
        Assert.False(plan.BuysAsMaterial(999_999));

        // Not affordable (no scrips, earning off): Versatile Lure stands in for all of it, as for other bait the run can't buy.
        options = new PlannerOptions
        {
            FishBaits = options.FishBaits, FallbackBait = VersatileLure,
            ScripBait = _ => false,
            BuyExchange = (_, _) => new BookPurchase(false, "costs 5 Orange Gatherers' Scrips each"),
        };
        plan = Planner.Build(OrderOf((Trout, 10)), catalog, Nothing, options);
        Assert.Null(plan[Maggots]);
        Assert.Equal(new[] { Trout }, plan[VersatileLure]!.NeededFor);
    }

    [Fact]
    public void Fishing_for_a_reduction_is_off_unless_asked_for()
    {
        // A fish can take hours of bad luck; gathering can be planned. Fishing for reduction stays an opt-in.
        Assert.False(new PlannerOptions().FishForReduction);
    }

    [Fact]
    public void Fish_caught_for_a_reduction_bring_their_bait_unless_fishing_for_it_is_off()
    {
        const uint Sand = 46246, Quartz = 46247, Palate = 46249, Maggots = 43858;
        var catalog = new FakeCatalog();
        catalog.SetSources(Quartz, new ItemSources(Obtain.GatherTimed, 0, Places: Place.OpenWorld));
        catalog.SetSources(Palate, new ItemSources(Obtain.Fish, 0, Places: Place.OpenWorld));
        catalog.SetSources(Maggots, new ItemSources(Obtain.Exchange, 0, Places: Place.OpenWorld));
        catalog.SetReducedFrom(Sand, Quartz, Palate);
        PlannerOptions Options(bool fishing) => new()
        {
            FishForReduction = fishing,
            FishBaits = id => id == Palate ? new[] { (Maggots, 1.5) } : Array.Empty<(uint, double)>(),
            ScripBait = _ => true,
            BuyExchange = (_, _) => new BookPurchase(true, "5 Orange Gatherers' Scrips each"),
        };

        var plan = Planner.Build(OrderOf((Sand, 20)), catalog, Nothing, Options(fishing: true));
        Assert.Equal(Supply.Reduce, plan[Sand]!.Supply);
        var bait = plan[Maggots]!;
        Assert.Equal(Supply.Exchange, bait.Supply);
        Assert.Equal(30, bait.Needed);                 // all 20 could come from the fish, 1.5 bait each
        Assert.Equal(new[] { Palate }, bait.NeededFor);

        // Fishing for reductions off: only the quartz counts, and no bait.
        plan = Planner.Build(OrderOf((Sand, 20)), catalog, Nothing, Options(fishing: false));
        Assert.Equal(Supply.Reduce, plan[Sand]!.Supply);
        Assert.Null(plan[Maggots]);

        // Only from the fish, and fishing for it off: got by hand, with the reason.
        var fishOnly = new FakeCatalog();
        fishOnly.SetSources(Palate, new ItemSources(Obtain.Fish, 0, Places: Place.OpenWorld));
        fishOnly.SetReducedFrom(Sand, Palate);
        plan = Planner.Build(OrderOf((Sand, 20)), fishOnly, Nothing, Options(fishing: false));
        Assert.Equal(Supply.Manual, plan[Sand]!.Supply);
        Assert.Contains("fishing for reductions is off", plan[Sand]!.ManualReason);
        Assert.Equal(Supply.Reduce, Planner.Build(OrderOf((Sand, 20)), fishOnly, Nothing, Options(fishing: true))[Sand]!.Supply);
    }

    [Fact]
    public void Timed_fish_are_left_out_of_reductions()
    {
        const uint Sand = 46246, Quartz = 46247, Palate = 46249, Maggots = 43858;
        var catalog = new FakeCatalog();
        catalog.SetSources(Quartz, new ItemSources(Obtain.GatherTimed, 0, Places: Place.OpenWorld));
        catalog.SetSources(Palate, new ItemSources(Obtain.Fish, 0, Places: Place.OpenWorld));
        catalog.SetSources(Maggots, new ItemSources(Obtain.Exchange, 0, Places: Place.OpenWorld));
        catalog.SetReducedFrom(Sand, Quartz, Palate);
        catalog.SetTimedFish(Palate);
        var options = new PlannerOptions
        {
            FishForReduction = true,
            FishBaits = id => id == Palate ? new[] { (Maggots, 1.5) } : Array.Empty<(uint, double)>(),
            ScripBait = _ => true,
            BuyExchange = (_, _) => new BookPurchase(true, "5 Orange Gatherers' Scrips each"),
        };
        Assert.Equal(new[] { Quartz }, Reduction.Sources(catalog, Sand, true));

        // The gathered quartz still makes it; the timed fish isn't fished, so no bait for it.
        var plan = Planner.Build(OrderOf((Sand, 20)), catalog, Nothing, options);
        Assert.Equal(Supply.Reduce, plan[Sand]!.Supply);
        Assert.Null(plan[Maggots]);

        // Only from the timed fish: got by hand, with the reason.
        var fishOnly = new FakeCatalog();
        fishOnly.SetSources(Palate, new ItemSources(Obtain.Fish, 0, Places: Place.OpenWorld));
        fishOnly.SetReducedFrom(Sand, Palate);
        fishOnly.SetTimedFish(Palate);
        plan = Planner.Build(OrderOf((Sand, 20)), fishOnly, Nothing, options);
        Assert.Equal(Supply.Manual, plan[Sand]!.Supply);
        Assert.Contains("time window or weather", plan[Sand]!.ManualReason);
    }

    [Fact]
    public void Fish_lines_bring_their_bait_bought_from_a_vendor()
    {
        var plan = Build(OrderOf((Trout, 10)), options: Fishing(new() { [Trout] = new[] { (Lugworm, 1.5) } }, spare: 20));
        Assert.Equal(Supply.Fish, plan[Trout]!.Supply);
        var bait = plan[Lugworm]!;
        Assert.Equal(Supply.Vendor, bait.Supply);
        Assert.Equal(15 + 20, bait.Needed);
        Assert.Equal(4u, bait.VendorUnitPrice);
        Assert.False(bait.IsTarget);
        Assert.Equal(new[] { Trout }, bait.NeededFor);
        Assert.Equal(35 * 4, plan.VendorGil);
        Assert.True(plan.CanStart);
        Assert.Empty(plan.CraftSteps);
    }

    [Fact]
    public void Bait_counts_only_what_the_bags_hold()
    {
        var baits = new Dictionary<uint, (uint, double)[]> { [Trout] = new[] { (Lugworm, 1.5) } };
        // 100 in the saddlebag and with retainers, 10 in the bags: only the 10 count.
        var owned = new Dictionary<uint, int> { [Lugworm] = 100 };
        var bagsOnly = Build(OrderOf((Trout, 10)), owned, Fishing(baits, spare: 20, bags: new() { [Lugworm] = 10 }));
        Assert.Equal(10, bagsOnly[Lugworm]!.FromStock);
        Assert.Equal(25, bagsOnly[Lugworm]!.Remaining);

        // Without a bag count, bait counts like anything owned.
        var anyStock = Build(OrderOf((Trout, 10)), owned, Fishing(baits, spare: 20));
        Assert.Equal(35, anyStock[Lugworm]!.FromStock);
        Assert.Equal(0, anyStock[Lugworm]!.Remaining);
    }

    [Fact]
    public void Bait_is_summed_over_the_fish_rounded_up_once_and_spare_comes_once()
    {
        var plan = Build(OrderOf((Trout, 3), (OldLord, 1)), options: Fishing(new()
        {
            [Trout] = new[] { (Lugworm, 1.5) },
            [OldLord] = new[] { (Lugworm, 3.2) },
        }, spare: 5));
        var bait = plan[Lugworm]!;
        Assert.Equal(8 + 5, bait.Needed); // 4.5 + 3.2 = 7.7 → 8, plus 5 spare
        Assert.Equal(new[] { Trout, OldLord }, bait.NeededFor);
    }

    [Fact]
    public void Bait_is_never_crafted()
    {
        var plan = Build(OrderOf((Trout, 5)), options: Fishing(new() { [Trout] = new[] { (Spinnerbait, 2.0) } }));
        var lure = plan[Spinnerbait]!;
        Assert.Equal(Supply.Manual, lure.Supply);
        Assert.Null(lure.Recipe);
        Assert.Contains("Crafted (GSM)", lure.ManualReason);
        Assert.Null(plan[Ingot]);
        Assert.Empty(plan.CraftSteps);
        Assert.False(plan.CanStart);
        Assert.Equal(new[] { Trout }, plan.TargetsNeeding(Spinnerbait));
    }

    [Fact]
    public void Bait_sold_elsewhere_is_named_and_blocks_the_start()
    {
        const string where = "Sold for 2 White Gatherers' Scrips by the scrip exchange in Solution Nine";
        var plan = Build(OrderOf((Trout, 10)), options: Fishing(new() { [Trout] = new[] { (BruteLeech, 2.0) } }, spare: 5,
            bags: new() { [BruteLeech] = 7 }, source: id => id == BruteLeech ? where : null));
        var leech = plan[BruteLeech]!;
        Assert.Equal(Supply.Manual, leech.Supply);
        Assert.Equal(where, leech.ManualReason);
        Assert.Equal(20, leech.Needed); // the estimate only: spare is for bait the run buys
        Assert.Equal(7, leech.FromStock);
        Assert.Contains(leech, plan.Missing);
        Assert.False(plan.CanStart);

        // Without a known source the reason still says why.
        var unknown = Build(OrderOf((Trout, 10)), options: Fishing(new() { [Trout] = new[] { (BruteLeech, 2.0) } }));
        Assert.Equal("Not sold by any gil vendor a run can reach", unknown[BruteLeech]!.ManualReason);
    }

    [Fact]
    public void Bait_the_run_can_not_buy_needs_no_spare()
    {
        // 20 Brute Leech for 10 trout and 30 in the bags: enough, although 20 spare are set for bought bait.
        var plan = Build(OrderOf((Trout, 10)), options: Fishing(new() { [Trout] = new[] { (BruteLeech, 2.0) } }, spare: 20,
            bags: new() { [BruteLeech] = 30 }));
        Assert.Equal(20, plan[BruteLeech]!.Needed);
        Assert.Equal(0, plan[BruteLeech]!.Remaining);
        Assert.Empty(plan.Missing);
        Assert.True(plan.CanStart);
    }

    [Fact]
    public void An_ordered_crafted_bait_is_cast_from_the_bags_or_the_stand_in_never_from_its_crafts()
    {
        // 3 Spinnerbait ordered (one craft makes 3) and 10 trout cast with it (14 casts). Crafting comes after the
        // fishing, so Versatile Lure is bought for the casts; the line keeps the 3 ordered.
        var baits = new Dictionary<uint, (uint, double)[]> { [Trout] = new[] { (Spinnerbait, 1.4) } };
        var order = OrderOf((Spinnerbait, 3), (Trout, 10));
        var plan = Build(order, options: Fishing(baits, spare: 20, fallback: VersatileLure, bags: new()));
        var spinner = plan[Spinnerbait]!;
        Assert.Equal(Supply.Craft, spinner.Supply);
        Assert.Equal(3, spinner.Needed);
        Assert.Equal(1, spinner.Crafts);
        Assert.Equal(0, spinner.MissingBait);
        Assert.Equal(new[] { Trout }, spinner.NeededFor);
        var lure = plan[VersatileLure]!;
        Assert.Equal(14 + 20, lure.Needed);
        Assert.Equal(new[] { Trout }, lure.NeededFor);
        Assert.Contains(lure.ItemId, Assert.Single(plan.Tree, n => n.ItemId == Trout).Children.Select(c => c.ItemId));
        Assert.True(plan.CanStart);

        // What the bags hold is cast first; the ordered ones are still crafted on top.
        var some = Build(order, options: Fishing(baits, spare: 20, fallback: VersatileLure, bags: new() { [Spinnerbait] = 5 }));
        Assert.Equal(3, some[Spinnerbait]!.Remaining);
        Assert.Equal(9 + 20, some[VersatileLure]!.Needed);

        // No stand-in: the casts the bags don't cover are missing.
        var none = Build(order, options: Fishing(baits, spare: 20, bags: new() { [Spinnerbait] = 5 }));
        Assert.Equal(9, none[Spinnerbait]!.MissingBait);
        Assert.Equal(3, none[Spinnerbait]!.Needed);
        Assert.Contains("only after the fishing", none[Spinnerbait]!.ManualReason);
        Assert.Contains(none[Spinnerbait], none.Missing);
        Assert.False(none.CanStart);
        Assert.Null(none[VersatileLure]);

        // Bags that cover the casts: nothing missing.
        var covered = Build(order, options: Fishing(baits, spare: 20, bags: new() { [Spinnerbait] = 14 }));
        Assert.Equal(0, covered[Spinnerbait]!.MissingBait);
        Assert.True(covered.CanStart);
    }

    [Fact]
    public void A_crafted_bait_a_vendor_also_sells_is_bought_by_the_fisher_not_stood_in_for()
    {
        // 3 Crow Fly ordered (one craft makes 3; a vendor sells it for 240 gil too) and 10 trout cast with it (14 casts).
        // The fisher buys the Crow Fly it casts when it gets there: no Versatile Lure, nothing missing, and the line
        // keeps only the 3 ordered.
        var baits = new Dictionary<uint, (uint, double)[]> { [Trout] = new[] { (CrowFly, 1.4) } };
        var order = OrderOf((CrowFly, 3), (Trout, 10));
        var plan = Build(order, options: Fishing(baits, spare: 20, fallback: VersatileLure, bags: new()));
        var fly = plan[CrowFly]!;
        Assert.Equal(Supply.Craft, fly.Supply);
        Assert.Equal(3, fly.Needed);
        Assert.Equal(1, fly.Crafts);
        Assert.Equal(0, fly.MissingBait);
        Assert.Equal(new[] { Trout }, fly.NeededFor);
        Assert.Null(plan[VersatileLure]);
        Assert.DoesNotContain(VersatileLure, Assert.Single(plan.Tree, n => n.ItemId == Trout).Children.Select(c => c.ItemId));
        Assert.Empty(plan.Missing);
        Assert.True(plan.CanStart);
        Assert.True(Planner.BuysBait(plan, Catalog, CrowFly, 2000));

        // Without the stand-in nothing is missing either.
        var none = Build(order, options: Fishing(baits, spare: 20, bags: new()));
        Assert.Equal(0, none[CrowFly]!.MissingBait);
        Assert.Null(none[VersatileLure]);
        Assert.True(none.CanStart);

        // Another fish's bait the stand-in covers leaves the Crow Fly alone.
        var both = Build(OrderOf((CrowFly, 3), (Trout, 10), (OldLord, 2)), options: Fishing(new()
        {
            [Trout] = new[] { (CrowFly, 1.4) },
            [OldLord] = new[] { (BruteLeech, 3.0) },
        }, spare: 20, fallback: VersatileLure, bags: new()));
        Assert.Equal(6 + 20, both[VersatileLure]!.Needed);
        Assert.Equal(new[] { OldLord }, both[VersatileLure]!.NeededFor);
        Assert.Equal(3, both[CrowFly]!.Needed);
        Assert.True(Planner.BuysBait(both, Catalog, CrowFly, 2000));
        Assert.False(Planner.BuysBait(both, Catalog, BruteLeech, 2000));
        Assert.True(Planner.BuysBait(both, Catalog, VersatileLure, 2000));

        // Over the cap it's crafted bait the run can't buy: what the bags lack is missing, and the reason says why.
        var capped = Build(order, options: Fishing(baits, spare: 20, bags: new(), cap: 200));
        Assert.Equal(14, capped[CrowFly]!.MissingBait);
        Assert.Contains("vendor price 240 gil is above your cap of 200", capped[CrowFly]!.ManualReason);
        Assert.False(capped.CanStart);
        Assert.False(Planner.BuysBait(capped, Catalog, CrowFly, 200));
    }

    [Fact]
    public void The_stand_in_covers_what_the_bags_lack()
    {
        // 20 Brute Leech for 10 trout, 8 in the bags: those are cast first, Versatile Lure takes the other 12 (plus spare).
        var plan = Build(OrderOf((Trout, 10)), options: Fishing(new() { [Trout] = new[] { (BruteLeech, 2.0) } }, spare: 10,
            fallback: VersatileLure, bags: new() { [BruteLeech] = 8, [VersatileLure] = 2 }));
        var leech = plan[BruteLeech]!;
        Assert.Equal(8, leech.Needed);
        Assert.Equal(0, leech.Remaining);
        var lure = plan[VersatileLure]!;
        Assert.Equal(Supply.Vendor, lure.Supply);
        Assert.Equal(12 + 10, lure.Needed);
        Assert.Equal(2, lure.FromStock);
        Assert.Equal(new[] { Trout }, lure.NeededFor);
        Assert.True(plan.CanStart);
        Assert.Empty(plan.Missing);
        Assert.Equal(new[] { Trout }, plan.TargetsNeeding(VersatileLure));
    }

    [Fact]
    public void Bags_that_cover_the_estimate_need_no_stand_in()
    {
        var plan = Build(OrderOf((Trout, 10)), options: Fishing(new() { [Trout] = new[] { (BruteLeech, 2.0) } }, spare: 10,
            fallback: VersatileLure, bags: new() { [BruteLeech] = 25 }));
        Assert.Equal(20, plan[BruteLeech]!.Needed);
        Assert.Equal(0, plan[BruteLeech]!.Remaining);
        Assert.Null(plan[VersatileLure]);
        Assert.True(plan.CanStart);
    }

    [Fact]
    public void Bait_over_the_cap_takes_the_stand_in_or_says_why()
    {
        var baits = new Dictionary<uint, (uint, double)[]> { [Trout] = new[] { (CactuarJig, 1.0) } };
        var withStandIn = Build(OrderOf((Trout, 5)), options: Fishing(baits, fallback: VersatileLure, bags: new()));
        Assert.Equal(5, withStandIn[VersatileLure]!.Needed);
        Assert.Null(withStandIn[CactuarJig]);
        Assert.True(withStandIn.CanStart);

        var without = Build(OrderOf((Trout, 5)), options: Fishing(baits));
        Assert.Equal(Supply.Manual, without[CactuarJig]!.Supply);
        Assert.Contains("above your cap", without[CactuarJig]!.ManualReason);

        var noCap = Build(OrderOf((Trout, 5)), options: Fishing(baits, cap: 0));
        Assert.Equal(Supply.Vendor, noCap[CactuarJig]!.Supply);
    }

    [Fact]
    public void A_stand_in_that_can_not_be_bought_is_no_stand_in()
    {
        var plan = Build(OrderOf((Trout, 10)), options: Fishing(new() { [Trout] = new[] { (BruteLeech, 2.0) } },
            fallback: VersatileLure, cap: 100)); // the lure costs 300
        Assert.Equal(20, plan[BruteLeech]!.Needed);
        Assert.Null(plan[VersatileLure]);
        Assert.False(plan.CanStart);
    }

    [Fact]
    public void Fish_cast_with_the_stand_in_itself_buy_it_like_any_bait()
    {
        var plan = Build(OrderOf((Trout, 10), (OldLord, 2)), options: Fishing(new()
        {
            [Trout] = new[] { (VersatileLure, 1.5) },
            [OldLord] = new[] { (BruteLeech, 3.0) },
        }, spare: 10, fallback: VersatileLure, bags: new()));
        var lure = plan[VersatileLure]!;
        Assert.Equal(15 + 6 + 10, lure.Needed); // its own 15, the 6 Brute Leech it stands in for, spare once
        Assert.Equal(new[] { Trout, OldLord }, lure.NeededFor);
        Assert.Null(plan[BruteLeech]);
        Assert.True(plan.CanStart);
    }

    [Fact]
    public void Predator_bait_comes_with_the_fish()
    {
        var plan = Build(OrderOf((OldLord, 1)), options: Fishing(new() { [OldLord] = new[] { (Lugworm, 3.0), (VersatileLure, 4.2) } }));
        Assert.Equal(3, plan[Lugworm]!.Needed);
        Assert.Equal(5, plan[VersatileLure]!.Needed);
        Assert.Equal(new[] { OldLord }, plan[VersatileLure]!.NeededFor);
    }

    [Fact]
    public void Fish_in_a_recipe_bring_bait_for_what_is_still_to_catch()
    {
        var baits = new Dictionary<uint, (uint, double)[]> { [Trout] = new[] { (Lugworm, 1.5) } };
        var plan = Build(OrderOf((TroutStew, 3)), new Dictionary<uint, int> { [Trout] = 2 }, Fishing(baits, bags: new()));
        Assert.Equal(4, plan[Trout]!.Remaining);           // 6 trout, 2 owned
        Assert.Equal(6, plan[Lugworm]!.Needed);            // 4 × 1.5
        Assert.Equal(new[] { TroutStew }, plan.TargetsNeeding(Lugworm));

        // Trout already owned: no bait at all.
        var covered = Build(OrderOf((TroutStew, 3)), new Dictionary<uint, int> { [Trout] = 6 }, Fishing(baits, spare: 20));
        Assert.Null(covered[Lugworm]);
    }

    [Fact]
    public void Bought_fish_bring_no_bait()
    {
        var plan = Build(OrderOf((Fish, 5)), options: Fishing(new() { [Fish] = new[] { (Lugworm, 1.0) } }, spare: 20, preferVendor: true));
        Assert.Equal(Supply.Vendor, plan[Fish]!.Supply);
        Assert.Null(plan[Lugworm]);
    }

    [Fact]
    public void Several_baits_can_hand_over_to_the_stand_in()
    {
        var plan = Build(OrderOf((Trout, 10), (OldLord, 3)), options: Fishing(new()
        {
            [Trout] = new[] { (BruteLeech, 2.0) },
            [OldLord] = new[] { (Spinnerbait, 1.0) },
        }, spare: 10, fallback: VersatileLure, bags: new() { [BruteLeech] = 5 }));
        var lure = plan[VersatileLure]!;
        Assert.Equal(15 + 3 + 10, lure.Needed); // 20 - 5 Brute Leech, 3 Spinnerbait, spare once
        Assert.Equal(new[] { Trout, OldLord }, lure.NeededFor);
        Assert.Equal(5, plan[BruteLeech]!.Needed);
        Assert.Null(plan[Spinnerbait]);
        Assert.Empty(plan.CraftSteps);
        Assert.Equal(new[] { Trout, OldLord }, plan.TargetsNeeding(VersatileLure));
    }

    [Fact]
    public void Bait_that_is_also_ordered_adds_the_bait_on_top()
    {
        var plan = Build(OrderOf((Lugworm, 5), (Trout, 10)), options: Fishing(new() { [Trout] = new[] { (Lugworm, 1.5) } }, spare: 20,
            bags: new() { [Lugworm] = 50 }));
        var worm = plan[Lugworm]!;
        Assert.True(worm.IsTarget);
        Assert.Equal(Supply.Vendor, worm.Supply);
        Assert.Equal(5 + 15 + 20, worm.Needed);
        Assert.Equal(0, worm.FromStock); // ordered items come on top of what's owned
        Assert.Equal(new[] { Trout }, worm.NeededFor);
    }

    [Fact]
    public void Without_bait_options_fish_lines_stand_alone()
    {
        var plan = Build(OrderOf((Trout, 10)));
        Assert.Equal(Supply.Fish, plan[Trout]!.Supply);
        Assert.Single(plan.Lines);
        Assert.Empty(Assert.Single(plan.Tree).Children);
    }
}
