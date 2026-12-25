using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Planning;
using Provenance.Modules.Logbook.Logic;
using Xunit;
using static Provenance.Tests.FakeCatalog;

namespace Provenance.Tests;

public sealed class LogNeedsTests
{
    private const uint Hide = 70, Dye = 71;

    private static LogEntry Entry(uint id) => new(id, 1000 + id, 9, 1, "Entry " + id);

    [Fact]
    public void TheListAddsUpWhatEveryEntryNeedsAndPutsWhatHoldsBackTheMostFirst()
    {
        var scan = new LogNeedScan([Entry(1), Entry(2), Entry(3), Entry(4)], e => e.Id switch
        {
            1 => [new(Dye, 1, 0, "Bought with tomestones")],
            2 => [new(Hide, 2, 0, "Only dropped in a duty")],
            3 => [new(Hide, 3, 0, "Only dropped in a duty")],
            _ => null, // above the character's level: nothing to get for it yet
        });
        IReadOnlyList<LogNeed>? list = null;
        for (var i = 0; i < 4; i++) Assert.Null(scan.Step());
        list = scan.Step();
        Assert.Equal([new LogNeed(Hide, 5, 2, "Only dropped in a duty"), new LogNeed(Dye, 1, 1, "Bought with tomestones")], list!);
    }

    [Fact]
    public void ABookIsReadOnceHoweverManyEntriesNeedIt()
    {
        var scan = new LogNeedScan([Entry(1), Entry(2)], _ => [new(Dye, 1, 0, "Not learned", Once: true)]);
        Assert.Null(scan.Step());
        Assert.Null(scan.Step());
        Assert.Equal([new LogNeed(Dye, 1, 2, "Not learned", Once: true)], scan.Step()!);
    }

    [Fact]
    public void WhatGoesIntoAPartAlreadyMadeIsNotAskedFor()
    {
        // A robe from one cloth, and the cloth from two hides.
        const uint cloth = 81;
        static Plan With(IReadOnlyDictionary<uint, int> held) => held.GetValueOrDefault(cloth) > 0 ? Plan.Empty
            : new Plan(new() { [Hide] = new PlanLine { ItemId = Hide, Supply = Supply.Manual, Needed = 2 } }, [], []);
        Assert.Equal(Hide, Assert.Single(Of([])).ItemId);
        Assert.Empty(Of(new() { [cloth] = 1 }));
        // Copies of the item itself don't drop it here: they are shared by all entries and taken off once, later.
        Assert.Equal(2, Assert.Single(Of(new() { [Hide] = 5 })).Amount);

        static IReadOnlyList<LogNeed> Of(Dictionary<uint, int> held) => new LogNeedStock(held).Of(1, With, "");
    }

    [Fact]
    public void AFinishedPartCoversOneEntryNotEveryOne()
    {
        // Three robes, each from one cloth of two hides, and a single cloth made so far.
        const uint cloth = 81;
        static Plan With(IReadOnlyDictionary<uint, int> held)
        {
            var part = new PlanLine { ItemId = cloth, Supply = Supply.Craft, Needed = 1, FromStock = held.GetValueOrDefault(cloth) > 0 ? 1 : 0 };
            return new Plan(part.FromStock > 0 ? new() { [cloth] = part }
                : new() { [cloth] = part, [Hide] = new PlanLine { ItemId = Hide, Supply = Supply.Manual, Needed = 2 } }, [], []);
        }
        var stock = new LogNeedStock(new Dictionary<uint, int> { [cloth] = 1 });
        var scan = new LogNeedScan([Entry(1), Entry(2), Entry(3)], e => stock.Of(e.Id, With, "drop"));
        for (var i = 0; i < 3; i++) Assert.Null(scan.Step());
        Assert.Equal([new LogNeed(Hide, 4, 2, "drop")], scan.Step()!);
    }

    [Theory]
    [InlineData(0, 5)]
    [InlineData(3, 2)]
    [InlineData(5, 0)]
    [InlineData(9, 0)]
    public void WhatIsAtHandIsTakenOff(int held, int left) => Assert.Equal(left, new LogNeed(Hide, 5, 2, "").Short(held));

    /// <summary>The list for these recipes one after the other, as the page asks for it.</summary>
    private static IReadOnlyList<LogNeed> List(FakeCatalog catalog, PlannerOptions options, Dictionary<uint, int> held, params uint[] items)
    {
        var stock = new LogNeedStock(held);
        var recipes = items.Select(i => catalog.RecipesFor(i)[0]).ToDictionary(r => r.RecipeId);
        var scan = new LogNeedScan(recipes.Keys.Select(Entry).ToList(),
            e => stock.Of(e.Id, bags => Planner.CraftOnce(recipes[e.Id], catalog, bags, options), "drop"), stock.Taken);
        for (var i = 0; i < items.Length; i++) Assert.Null(scan.Step());
        return scan.Step()!.Select(n => n with { Reason = "" }).ToList(); // the planner words it itself
    }

    [Theory]
    [InlineData(Ingot, Rivets)]
    [InlineData(Rivets, Ingot)]
    public void AnEntryThatGoesIntoAnotherIsMadeOnce(uint first, uint second)
    {
        // The ingot's own synthesis earns its entry, and the ingot goes into the rivets: two ore, not four.
        var catalog = new FakeCatalog();
        catalog.SetSources(Ore, default);
        Assert.Equal([new LogNeed(Ore, 2, 2, "")], List(catalog, new(), [], first, second));
        // With one ingot in the bags the rivets need no ore, only the ingot's entry does.
        Assert.Equal([new LogNeed(Ore, 2, 1, "")], List(catalog, new(), new() { [Ingot] = 1 }, first, second));
    }

    [Fact]
    public void WhatAPartsSynthesisYieldsTooMuchGoesIntoTheNextEntries()
    {
        // Three bows, each with one of the three rivets a single ingot makes.
        var catalog = new FakeCatalog();
        catalog.SetSources(Ore, default);
        var bows = new uint[] { 701, 702, 703 };
        foreach (var bow in bows) catalog.AddRecipe(bow, Core.Logic.Catalog.Job.Carpenter, 5, 1, (Rivets, 1));
        Assert.Equal([new LogNeed(Ore, 2, 3, "")], List(catalog, new(), [], bows));
    }

    [Fact]
    public void MaterialsAtHandCoverOneEntryNotEveryOne()
    {
        // Three hides at hand and two entries of three each; what the hides replace has to be got for the second.
        const uint leather = 711, belt = 712, boots = 713;
        var catalog = new FakeCatalog();
        catalog.SetSources(Ore, default);
        catalog.AddRecipe(leather, Core.Logic.Catalog.Job.Leatherworker, 5, 1, (Ore, 1));
        catalog.AddRecipe(belt, Core.Logic.Catalog.Job.Leatherworker, 5, 1, (leather, 3));
        catalog.AddRecipe(boots, Core.Logic.Catalog.Job.Leatherworker, 5, 1, (leather, 3));
        Assert.Equal([new LogNeed(Ore, 3, 1, "")], List(catalog, new(), new() { [leather] = 3 }, belt, boots));
    }

    [Fact]
    public void ATomeIsPaidForOnce()
    {
        // 200 scrips, a tome at 125, and two entries whose logs need it: read once, it serves both.
        const uint tome = 900;
        var catalog = new FakeCatalog();
        catalog.SetSources(TimedLog, new ItemSources(Obtain.GatherTimed, 0, Tome: tome));
        var shields = new uint[] { 741, 742 };
        foreach (var shield in shields) catalog.AddRecipe(shield, Core.Logic.Catalog.Job.Carpenter, 5, 1, (TimedLog, 3));
        var scrips = 200;
        var options = new PlannerOptions { HasTome = _ => false, BuyBook = _ => new BookPurchase(scrips >= 125, "short of scrips") };
        var recipes = shields.Select(d => catalog.RecipesFor(d)[0]).ToList();
        var stock = new LogNeedStock(new Dictionary<uint, int>(), (_, _) => scrips -= 125);
        foreach (var recipe in recipes) Assert.Empty(stock.Of(recipe.RecipeId, bags => Planner.CraftOnce(recipe, catalog, bags, options), "drop"));
        Assert.Equal(75, scrips);
    }

    [Fact]
    public void ScripsPayForOneEntryNotForEveryOne()
    {
        // 500 scrips, and three entries that each need ten at 40: the first is paid for, the others are short.
        const uint corn = 721;
        var catalog = new FakeCatalog();
        catalog.SetSources(corn, new ItemSources(Obtain.Exchange, 0, Places: Place.OpenWorld));
        var dishes = new uint[] { 731, 732, 733 };
        foreach (var dish in dishes) catalog.AddRecipe(dish, Core.Logic.Catalog.Job.Culinarian, 5, 1, (corn, 10));
        var scrips = 500;
        var options = new PlannerOptions { BuyExchange = (_, amount) => new BookPurchase(amount * 40 <= scrips, "short of scrips") };
        var recipes = dishes.Select(d => catalog.RecipesFor(d)[0]).ToDictionary(r => r.RecipeId);
        IReadOnlyList<LogNeed> Ask(Dictionary<uint, int> held)
        {
            scrips = 500;
            var stock = new LogNeedStock(held, (_, amount) => scrips -= amount * 40);
            var scan = new LogNeedScan(recipes.Keys.Select(Entry).ToList(),
                e => stock.Of(e.Id, bags => Planner.CraftOnce(recipes[e.Id], catalog, bags, options), "drop"), stock.Taken);
            for (var i = 0; i < dishes.Length; i++) Assert.Null(scan.Step());
            return scan.Step()!;
        }
        Assert.Equal([new LogNeed(corn, 20, 2, "short of scrips")], Ask([]));
        // Ten at hand go into the first entry and aren't taken off the others' twenty again: the second is paid for, ten are short.
        Assert.Equal(10, Assert.Single(Ask(new() { [corn] = 10 })).Short(10));
    }
}
