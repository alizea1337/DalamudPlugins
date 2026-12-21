using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Planning;
using Xunit;

namespace Provenance.Tests;

public class SourceOptionsTests
{
    private static IReadOnlyList<SourceOption> Of(FakeCatalog c, uint item, Supply chosen, PlannerOptions? o = null)
        => SourceOptions.For(item, c, chosen, o ?? new PlannerOptions());

    [Fact]
    public void Chosen_way_is_marked_and_the_others_give_reasons()
    {
        var c = new FakeCatalog();
        c.SetSources(FakeCatalog.Fish, new ItemSources(Obtain.Gather | Obtain.Vendor, 50));
        var list = Of(c, FakeCatalog.Fish, Supply.Vendor);
        Assert.Single(list, o => o.Chosen);
        Assert.Equal(SourceKind.Vendor, list.Single(o => o.Chosen).Kind);
        Assert.All(list.Where(o => !o.Chosen), o => Assert.False(string.IsNullOrWhiteSpace(o.Reason)));
        Assert.Contains(list, o => o.Kind == SourceKind.Gather && !o.Chosen);
    }

    [Fact]
    public void Vendors_that_do_not_sell_it_to_this_character_yet_say_why()
    {
        var list = Of(new FakeCatalog(), FakeCatalog.Fish, Supply.Fish, new PlannerOptions { VendorBlocker = _ => "Sold by the moogle, who wants a quest first" });
        Assert.Equal("Sold by the moogle, who wants a quest first", list.Single(o => o.Kind == SourceKind.Vendor).Reason);
    }

    [Fact]
    public void Single_source_is_one_chosen_line()
    {
        var list = Of(new FakeCatalog(), FakeCatalog.Fang, Supply.Drop);
        var only = Assert.Single(list);
        Assert.True(only.Chosen);
        Assert.Equal(SourceKind.Drop, only.Kind);
    }

    [Fact]
    public void Item_no_way_gets_has_every_line_dropped()
    {
        var c = new FakeCatalog();
        c.SetSources(FakeCatalog.Mystery, new ItemSources(Obtain.GatherElsewhere, 0, Places: Place.Diadem));
        c.SetOthers(FakeCatalog.Mystery, new OtherSource(OtherWay.Venture), new OtherSource(OtherWay.MarketBoard));
        var list = Of(c, FakeCatalog.Mystery, Supply.Manual);
        Assert.Equal(3, list.Count);
        Assert.DoesNotContain(list, o => o.Chosen);
        Assert.All(list, o => Assert.False(string.IsNullOrWhiteSpace(o.Reason)));
    }

    [Fact]
    public void Vendor_over_the_cap_is_dropped_with_the_price_reason()
    {
        var c = new FakeCatalog();
        var opts = new PlannerOptions { VendorMaxPrice = 100 };
        var list = Of(c, FakeCatalog.FancyDye, Supply.Manual, opts);
        var v = Assert.Single(list);
        Assert.False(v.Chosen);
        Assert.Equal(Reasons.VendorCap(5000, 100), v.Reason);
    }

    [Fact]
    public void Recipe_too_high_a_level_is_dropped_with_the_blockers_words()
    {
        var c = new FakeCatalog();
        c.SetSources(FakeCatalog.Lumber, new ItemSources(Obtain.Vendor, 10));
        var opts = new PlannerOptions { RecipeBlocker = r => "Needs level 50" };
        var list = Of(c, FakeCatalog.Lumber, Supply.Vendor, opts);
        var craft = list.Single(o => o.Kind == SourceKind.Craft);
        Assert.False(craft.Chosen);
        Assert.Equal("Needs level 50", craft.Reason);
        Assert.True(list.Single(o => o.Kind == SourceKind.Vendor).Chosen);
    }

    [Fact]
    public void The_craft_line_shows_the_recipe_the_planner_picked()
    {
        var c = new FakeCatalog();
        var other = c.AddRecipe(FakeCatalog.Lumber, Job.Weaver, 40, yield: 1, (FakeCatalog.Log, 1));
        var line = Assert.Single(SourceOptions.For(FakeCatalog.Lumber, c, Supply.Craft, new PlannerOptions(), other), o => o.Kind == SourceKind.Craft);
        Assert.Contains("level 40", line.Reason);
        var fallback = Assert.Single(Of(c, FakeCatalog.Lumber, Supply.Craft), o => o.Kind == SourceKind.Craft);
        Assert.Contains("level 1", fallback.Reason);
    }

    [Fact]
    public void Craft_chosen_when_a_recipe_is_usable()
    {
        var list = Of(new FakeCatalog(), FakeCatalog.Lumber, Supply.Craft);
        Assert.True(list.Single(o => o.Kind == SourceKind.Craft).Chosen);
    }
}
