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
    public void Protected_gear_does_not_cover_a_request_and_split_stacks_do_not_trigger_more_production()
    {
        var requests = new[] { Request(8, Bow, 1), Request(16, Ore, 10), Request(18, Trout, 3) };
        var bags = new Dictionary<uint, int> { [Bow] = 1, [Ore] = 12, [Trout] = 2 };
        var result = CompanyMaterials.Build(requests, new FakeCatalog(), bags, new PlannerOptions(), item => item switch
        {
            Bow => (0, 0, 0),
            Ore => (7, 5, 7),
            _ => (2, 0, 2),
        });

        Assert.Equal(1, result.Plan[Bow]!.Crafts);
        Assert.Equal(1, result.Plan[Trout]!.Remaining);
        Assert.Equal(0, result.Plan[Ore]!.Remaining); // Two spare ores may go into the bow.
        Assert.Contains("stack", Assert.Single(result.Skipped).Value);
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

    private static CompanyRequest Request(uint job, uint item, int quantity) => new(job, item, quantity, false, 0, 0);
}
