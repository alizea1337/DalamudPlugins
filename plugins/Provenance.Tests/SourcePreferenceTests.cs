using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Orders;
using Provenance.Core.Logic.Planning;
using Provenance.Modules.Orders.Logic;
using Xunit;
using static Provenance.Tests.FakeCatalog;

namespace Provenance.Tests;

public class SourcePreferenceTests
{
    [Fact]
    public void ALaterLineAskingForAnotherWayThanTheFirstThatAsksIsOverridden()
    {
        const SourcePreference A = SourcePreference.Auto, G = SourcePreference.Gather, B = SourcePreference.Buy;
        Assert.False(SourceChoice.Overridden([G, B], 0));
        Assert.True(SourceChoice.Overridden([G, B], 1));
        Assert.False(SourceChoice.Overridden([G, G], 1));
        // Auto asks for nothing: neither overridden nor deciding.
        Assert.False(SourceChoice.Overridden([A, B], 1));
        Assert.False(SourceChoice.Overridden([G, A], 1));
        Assert.True(SourceChoice.Overridden([A, G, B], 2));
        Assert.False(SourceChoice.Overridden([B], 0));
    }

    private static readonly Dictionary<uint, int> Nothing = new();

    // Copper Ingot: crafted, and (set per test) sold or gathered too.
    private static FakeCatalog Catalog(Obtain extra = Obtain.None, uint price = 0)
    {
        var c = new FakeCatalog();
        if (extra != Obtain.None) c.SetSources(Ingot, new ItemSources(extra, price));
        return c;
    }

    private static PlanLine Plan(FakeCatalog c, SourcePreference pref, PlannerOptions? o = null, uint item = Ingot)
    {
        var order = new Order();
        order.Add(item, 2, source: pref);
        return Planner.Build(order, c, Nothing, o ?? new PlannerOptions())[item]!;
    }

    [Fact]
    public void Auto_changes_nothing()
    {
        var line = Plan(Catalog(Obtain.Vendor, 100), SourcePreference.Auto);
        Assert.Equal(Supply.Craft, line.Supply);
        Assert.Null(line.PreferenceNote);
    }

    [Fact]
    public void Buy_falls_back_with_the_reason_when_no_vendor_sells_it_to_this_character_yet()
    {
        var line = Plan(Catalog(Obtain.Vendor, 100), SourcePreference.Buy, new PlannerOptions { VendorBlocker = _ => "Sold by the moogle, who wants a quest first" });
        Assert.Equal(Supply.Craft, line.Supply);
        Assert.Equal("Sold by the moogle, who wants a quest first", line.PreferenceWhyNot);
    }

    [Fact]
    public void Buy_is_used_when_a_vendor_sells_it_though_a_recipe_exists()
    {
        var line = Plan(Catalog(Obtain.Vendor, 100), SourcePreference.Buy);
        Assert.Equal(Supply.Vendor, line.Supply);
        Assert.Null(line.Recipe);
        Assert.Equal(0, line.Crafts);
        Assert.Null(line.PreferenceNote);
    }

    [Fact]
    public void Buy_is_used_even_with_the_buy_instead_of_gathering_setting_off()
    {
        var line = Plan(Catalog(Obtain.Vendor | Obtain.Gather, 100), SourcePreference.Buy, new PlannerOptions { PreferVendor = false });
        Assert.Equal(Supply.Vendor, line.Supply);
    }

    [Fact]
    public void Buy_over_the_price_cap_falls_back_and_says_why()
    {
        var line = Plan(Catalog(Obtain.Vendor, 100), SourcePreference.Buy, new PlannerOptions { VendorMaxPrice = 50 });
        Assert.Equal(Supply.Craft, line.Supply);
        Assert.Contains("above your cap", line.PreferenceNote);
        Assert.Contains("Prefers buying", line.PreferenceNote);
    }

    [Fact]
    public void Buy_with_no_vendor_falls_back_and_says_why()
    {
        var line = Plan(Catalog(), SourcePreference.Buy);
        Assert.Equal(Supply.Craft, line.Supply);
        Assert.Contains("no gil vendor sells it", line.PreferenceNote);
    }

    [Fact]
    public void Gather_is_used_when_a_node_gives_it()
    {
        Assert.Equal(Supply.Gather, Plan(Catalog(Obtain.Gather), SourcePreference.Gather).Supply);
        Assert.Equal(Supply.GatherTimed, Plan(Catalog(Obtain.GatherTimed), SourcePreference.Gather).Supply);
    }

    [Fact]
    public void Gather_with_no_node_falls_back_and_says_why()
    {
        var line = Plan(Catalog(Obtain.Vendor, 10), SourcePreference.Gather);
        Assert.Equal(Supply.Craft, line.Supply);
        Assert.Contains("no gathering node gives it", line.PreferenceNote);
    }

    [Fact]
    public void Craft_beats_buying_and_gathering()
    {
        var c = Catalog(Obtain.Vendor | Obtain.Gather, 10);
        Assert.Equal(Supply.Craft, Plan(c, SourcePreference.Craft, new PlannerOptions { PreferVendor = true }).Supply);
        Assert.Null(Plan(c, SourcePreference.Craft).PreferenceNote);
    }

    [Fact]
    public void Craft_with_no_recipe_falls_back_to_the_automatic_way()
    {
        var line = Plan(new FakeCatalog(), SourcePreference.Craft, item: Log);
        Assert.Equal(Supply.Gather, line.Supply);
        Assert.Contains("it has no recipe", line.PreferenceNote);
    }

    [Fact]
    public void Craft_with_a_recipe_the_character_cannot_use_says_why_and_buys()
    {
        var o = new PlannerOptions { RecipeBlocker = _ => "Needs level 9" };
        var line = Plan(Catalog(Obtain.Vendor, 10), SourcePreference.Craft, o);
        Assert.Equal(Supply.Vendor, line.Supply);
        Assert.Contains("Needs level 9", line.PreferenceNote);
    }

    [Fact]
    public void The_preference_covers_the_items_own_sourcing_not_its_materials()
    {
        var c = Catalog(Obtain.Vendor, 10);
        var order = new Order();
        order.Add(Bow, 1, source: SourcePreference.Buy); // the bow has no vendor: falls back
        var plan = Planner.Build(order, c, Nothing, new PlannerOptions());
        Assert.Equal(Supply.Craft, plan[Bow]!.Supply);
        Assert.Equal(Supply.Craft, plan[Ingot]!.Supply);   // a material of the bow: its own way, though sold
        Assert.Equal(SourcePreference.Auto, plan[Ingot]!.Preference);
    }

    [Fact]
    public void An_item_that_is_also_ordered_follows_its_own_lines_preference_as_a_material()
    {
        var c = Catalog(Obtain.Vendor, 10);
        var order = new Order();
        order.Add(Rivets, 3);
        order.Add(Ingot, 1, source: SourcePreference.Buy);
        var plan = Planner.Build(order, c, Nothing, new PlannerOptions());
        Assert.Equal(Supply.Vendor, plan[Ingot]!.Supply);
    }

    [Fact]
    public void Lines_of_one_item_with_different_preferences_use_the_first_that_asks()
    {
        var c = Catalog(Obtain.Vendor | Obtain.Gather, 10);
        var order = new Order();
        order.Add(Ingot, 1);
        order.Add(Ingot, 1, source: SourcePreference.Gather);
        order.Add(Ingot, 1, source: SourcePreference.Buy);
        Assert.Equal(3, order.Lines.Count);
        Assert.Equal(Supply.Gather, Planner.Build(order, c, Nothing, new PlannerOptions())[Ingot]!.Supply);
    }

    [Fact]
    public void Hunt_farms_an_item_monsters_drop_though_it_could_be_crafted_bought_or_gathered()
    {
        // Copper Ingot here: crafted, sold, gathered and dropped. Automatic never hunts it.
        var c = Catalog(Obtain.Vendor | Obtain.Gather | Obtain.Drop, 10);
        Assert.Equal(Supply.Craft, Plan(c, SourcePreference.Auto).Supply);
        var line = Plan(c, SourcePreference.Hunt, new PlannerOptions { PreferVendor = true });
        Assert.Equal(Supply.Drop, line.Supply);
        Assert.Null(line.Recipe);
        Assert.Equal(0, line.Crafts);
        Assert.Equal(2, line.Remaining);
        Assert.Null(line.PreferenceNote);
    }

    [Fact]
    public void Hunt_with_no_monster_dropping_it_falls_back_and_says_why()
    {
        var line = Plan(Catalog(Obtain.Vendor, 10), SourcePreference.Hunt);
        Assert.Equal(Supply.Craft, line.Supply);
        Assert.Contains("Prefers hunting", line.PreferenceNote);
        Assert.Contains("no monster drops it", line.PreferenceNote);
        var ways = SourceOptions.For(Ingot, Catalog(Obtain.Vendor, 10), line.Supply, new PlannerOptions(), line.Recipe, line.Preference, line.PreferenceWhyNot);
        Assert.Contains(ways, w => w.Kind == SourceKind.Drop && w.Reason == "not possible: no monster drops it");
    }

    [Fact]
    public void Hunt_on_an_item_no_known_monster_spawn_drops_falls_back_and_says_why()
    {
        // Retainer ventures also make an item a drop, with nowhere for a run to hunt it.
        var c = Catalog(Obtain.Vendor | Obtain.Drop, 10);
        var line = Plan(c, SourcePreference.Hunt, new PlannerOptions { KnownSpawn = _ => false });
        Assert.Equal(Supply.Craft, line.Supply);
        Assert.Contains("Prefers hunting, not possible: no known spawn of a monster that drops it", line.PreferenceNote);
        Assert.Equal(Supply.Drop, Plan(c, SourcePreference.Hunt, new PlannerOptions { KnownSpawn = id => id == Ingot }).Supply);
    }

    [Fact]
    public void A_drop_only_item_ordered_as_itself_is_farmed_with_or_without_the_preference()
    {
        Assert.Equal(Supply.Drop, Plan(new FakeCatalog(), SourcePreference.Auto, item: Fang).Supply);
        var hunted = Plan(new FakeCatalog(), SourcePreference.Hunt, item: Fang);
        Assert.Equal(Supply.Drop, hunted.Supply);
        Assert.True(hunted.IsTarget);
        Assert.Equal(2, hunted.Remaining);
    }

    [Fact]
    public void A_bug_report_keeps_the_hunt_preference_and_the_chip_cycles_through_it()
    {
        Assert.Equal(", prefer hunt", new OrderLine(Fang, 1, source: SourcePreference.Hunt).SourceNote());
        var seen = new List<SourcePreference> { SourcePreference.Auto };
        for (var p = SourceChoice.Next(SourcePreference.Auto); p != SourcePreference.Auto; p = SourceChoice.Next(p)) seen.Add(p);
        Assert.Equal(new[] { SourcePreference.Auto, SourcePreference.Gather, SourcePreference.Buy, SourcePreference.Craft, SourcePreference.Hunt }, seen);
        Assert.Equal("Hunt", SourceChoice.Label(SourcePreference.Hunt));
    }

    [Fact]
    public void The_ways_list_marks_the_preferred_way_as_not_possible()
    {
        var c = Catalog(Obtain.Vendor, 100);
        var options = new PlannerOptions { VendorMaxPrice = 50 };
        var line = Plan(c, SourcePreference.Buy, options);
        var ways = SourceOptions.For(Ingot, c, line.Supply, options, line.Recipe, line.Preference, line.PreferenceWhyNot);
        var buy = ways.Single(w => w.Kind == SourceKind.Vendor);
        Assert.False(buy.Chosen);
        Assert.StartsWith("not possible: Vendor price", buy.Reason);
        var gather = SourceOptions.For(Ingot, c, Supply.Craft, options, null, SourcePreference.Gather, "no gathering node gives it");
        Assert.Contains(gather, w => w.Kind == SourceKind.Gather && w.Reason == "not possible: no gathering node gives it");
    }

    [Fact]
    public void A_new_line_is_automatic_and_an_old_order_loads_as_automatic()
    {
        Assert.Equal(SourcePreference.Auto, new OrderLine(1, 1).Source);
        var order = DalamudConfigJson.Read<Order>("""
            {"Name":"Old","Lines":[{"ItemId":1,"Quantity":7,"RecipeId":0,"Hq":true,"Mode":1}]}
            """);
        Assert.Equal(SourcePreference.Auto, Assert.Single(order.Lines).Source);
    }

    [Fact]
    public void The_preference_survives_save_and_load_and_is_written_only_when_set()
    {
        var order = new Order();
        order.Add(1, 4, source: SourcePreference.Buy);
        order.Add(2, 6);
        var loaded = DalamudConfigJson.Reload(order);
        Assert.Equal(SourcePreference.Buy, loaded.Lines[0].Source);
        Assert.Equal(SourcePreference.Auto, loaded.Lines[1].Source);
        Assert.DoesNotContain("Source", Newtonsoft.Json.JsonConvert.SerializeObject(new OrderLine(1, 4)));
    }

    [Fact]
    public void Lines_of_different_preference_stay_apart_and_favourites_and_merging_keep_it()
    {
        var order = new Order();
        order.Add(1, 2);
        order.Add(1, 3, source: SourcePreference.Craft);
        Assert.Equal(2, order.Lines.Count);
        var merged = new Order();
        merged.Merge(order.Lines);
        Assert.Equal(new[] { SourcePreference.Auto, SourcePreference.Craft }, merged.Lines.Select(l => l.Source));
        Assert.Equal(SourcePreference.Craft, Favourites.CopyLines(order.Lines)[1].Source);
        Assert.False(Favourites.SameLines(new[] { new OrderLine(1, 2) }, new[] { new OrderLine(1, 2, source: SourcePreference.Buy) }));
    }

    [Fact]
    public void The_report_note_names_a_preference_and_is_empty_for_automatic()
    {
        Assert.Equal("", new OrderLine(1, 1).SourceNote());
        Assert.Equal(", prefer buy", new OrderLine(1, 1, source: SourcePreference.Buy).SourceNote());
    }

    [Fact]
    public void Teamcraft_export_ignores_the_preference()
    {
        var lines = new[] { new OrderLine(Bow, 2, source: SourcePreference.Buy), new OrderLine(Bow, 3) };
        Assert.Equal("5x Maple Shortbow", Favourites.ToTeamcraftText(lines, new FakeCatalog().ItemName));
    }
}
