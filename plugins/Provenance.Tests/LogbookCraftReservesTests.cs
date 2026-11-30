using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Orders;
using Provenance.Core.Logic.Planning;
using Provenance.Modules.Logbook.Logic;
using Xunit;
using static Provenance.Tests.FakeCatalog;

namespace Provenance.Tests;

public sealed class LogbookCraftReservesTests
{
    [Fact]
    public void MissingAndUnreadRecipesKeepTheirOwnIngredientsUntilRecorded()
    {
        var catalog = new FakeCatalog();
        var stew = catalog.RecipesFor(TroutStew).Single();
        var alt = catalog.AddRecipe(TroutStew, Job.Culinarian, 50, 1, (Ore, 3));
        var done = catalog.RecipesFor(Lumber).Single();
        var pages = new LogRecipeNeeds(new[] { Page(stew), Page(alt), Page(done) });
        bool? Mark(LogEntry page) => page.Id == done.RecipeId ? true : page.Id == alt.RecipeId ? null : false;
        pages.Scan(catalog.Recipe, Mark, 2);
        Assert.False(pages.Ready);
        pages.Scan(catalog.Recipe, Mark, 2);
        Assert.True(pages.Ready);
        var bag = new Dictionary<uint, int> { [Trout] = 9, [Ore] = 7, [Log] = 6, [TroutStew] = 3 };
        var budget = CraftMaterialBudget.Build(catalog, pages, new Order(), bag, new(), new())!;
        Assert.Equal(2, budget.Needed(Trout));
        Assert.Equal(3, budget.Needed(Ore));
        Assert.Equal(0, budget.Needed(Log));
        Assert.Equal(0, budget.Needed(TroutStew));
        pages.Scan(catalog.Recipe, _ => true, 3);
        var after = CraftMaterialBudget.Build(catalog, pages, new Order(), bag, new(), new())!;
        Assert.Equal(0, after.Needed(Trout));
        Assert.Equal(0, after.Needed(Ore));
    }

    [Fact]
    public void NotebookAndOrderShareExistingIntermediatesAndWholeRecipeYields()
    {
        var catalog = new FakeCatalog();
        var pages = new LogRecipeNeeds(new[] { Page(catalog.RecipesFor(Shield).Single()), Page(catalog.RecipesFor(Rivets).Single()) });
        pages.Scan(catalog.Recipe, _ => false, 2);
        var order = new Order();
        order.Add(Bow, 1, hq: false);
        var bags = new Dictionary<uint, int> { [Lumber] = 1, [Log] = 20, [Ore] = 20 };
        var budget = CraftMaterialBudget.Build(catalog, pages, order, bags, new(), new())!;
        // One bow and one shield take three boards. One is in the bags, so keep six logs.
        Assert.Equal(1, budget.Needed(Lumber));
        Assert.Equal(6, budget.Needed(Log));
        // The order can run before the unrecorded rivets recipe. Its two spare rivets cover the shield.
        // The notebook's own rivets synthesis still needs an ingot, even if its output isn't used.
        Assert.Equal(4, budget.Needed(Ore));
    }

    [Fact]
    public void BasketEditsChangeReservesAndOnlyCraftableHqInputsNeedHighQuality()
    {
        var catalog = new FakeCatalog();
        var pages = new LogRecipeNeeds(new[] { Page(catalog.RecipesFor(TroutStew).Single()) });
        pages.Scan(catalog.Recipe, _ => true, 1);
        var order = new Order();
        order.Add(Bow, 1, hq: true);
        var bags = new Dictionary<uint, int> { [Bow] = 1, [Lumber] = 5, [Log] = 20, [Trout] = 10 };
        var hq = new Dictionary<uint, int> { [Lumber] = 1 };
        var budget = CraftMaterialBudget.Build(catalog, pages, order, bags, hq, new() { CountOwnedTargets = true })!;
        Assert.Equal(0, budget.Needed(Bow)); // an NQ bow does not fill the HQ order
        Assert.Equal(1, budget.NeededHq(Lumber));
        Assert.Equal(1, budget.Needed(Lumber));
        Assert.Equal(3, budget.Needed(Log));
        Assert.Equal(0, budget.NeededHq(Log));
        order.Lines.Clear();
        order.Add(TroutStew, 3);
        budget = CraftMaterialBudget.Build(catalog, pages, order, bags, hq, new())!;
        Assert.Equal(6, budget.Needed(Trout));
        Assert.Equal(0, budget.NeededHq(Trout));
        Assert.Equal(0, budget.Needed(Lumber));
    }

    [Fact]
    public void KeepsMaterialsForTheExactBlockedOrderAndTheFutureIntermediate()
    {
        var catalog = new FakeCatalog();
        var exact = catalog.AddRecipe(Bow, Job.Carpenter, 100, 1, (RareLumber, 2), (Trout, 1));
        var pages = new LogRecipeNeeds(new[] { Page(catalog.RecipesFor(TroutStew).Single()) });
        pages.Scan(catalog.Recipe, _ => true, 1);
        var order = new Order();
        order.Add(Bow, 2, exact.RecipeId, false);
        var bags = new Dictionary<uint, int> { [RareLumber] = 1, [TimedLog] = 12, [Trout] = 10, [Lumber] = 10 };
        var budget = CraftMaterialBudget.Build(catalog, pages, order, bags, new(), new() { RecipeBlocker = _ => "Level too low" })!;
        Assert.Equal(1, budget.Needed(RareLumber));
        Assert.Equal(9, budget.Needed(TimedLog));
        Assert.Equal(2, budget.Needed(Trout));
        Assert.Equal(0, budget.Needed(Lumber));
    }

    [Fact]
    public void MissingRecipeDataPreventsSaleUntilDetailsAreAvailable()
    {
        var catalog = new FakeCatalog();
        var pages = new LogRecipeNeeds(new[] { Page(catalog.RecipesFor(TroutStew).Single()) });
        pages.Scan(_ => null, _ => false, 1);
        Assert.False(pages.Ready);
        Assert.Null(CraftMaterialBudget.Build(catalog, pages, new(), new(), new(), new()));
        pages.Scan(catalog.Recipe, _ => null, 1);
        Assert.True(pages.Ready);
    }

    [Fact]
    public void HeldIntermediatesTakePrecedenceOverFutureNotebookOutputs()
    {
        var catalog = new FakeCatalog();
        var pages = new LogRecipeNeeds(new[] { Page(catalog.RecipesFor(Rivets).Single()), Page(catalog.RecipesFor(Shield).Single()) });
        pages.Scan(catalog.Recipe, _ => false, 2);
        var bags = new Dictionary<uint, int> { [Rivets] = 4, [Ore] = 20 };
        var hq = new Dictionary<uint, int> { [Rivets] = 1 };
        var order = new Order();
        order.Add(Bow, 1, hq: true);
        var budget = CraftMaterialBudget.Build(catalog, pages, order, bags, hq, new())!;
        Assert.Equal(3, budget.Needed(Rivets)); // one HQ for the bow, two on hand for the missing shield
        Assert.Equal(1, budget.NeededHq(Rivets));
        Assert.Equal(2, budget.Needed(Ore)); // the missing rivets recipe itself
    }

    [Fact]
    public void LockedFirstCraftCannotSupplyAnEarlierRecipeAtTheExpenseOfItsAvailableMaterials()
    {
        var catalog = new FakeCatalog();
        var locked = catalog.AddRecipe(Ingot, Job.Goldsmith, 100, 1, (Trout, 1));
        var next = catalog.AddRecipe(899, Job.Blacksmith, 5, 1, (Ingot, 1));
        var ordinary = catalog.RecipesFor(Ingot).First();
        var pages = new LogRecipeNeeds(new[] { Page(ordinary), Page(locked), Page(next) });
        pages.Scan(catalog.Recipe, p => p.Id == ordinary.RecipeId, 3);
        var bags = new Dictionary<uint, int> { [Ore] = 2, [Trout] = 1 };
        var budget = CraftMaterialBudget.Build(catalog, pages, new(), bags, new(), new() { RecipeBlocker = r => r.Level > 50 ? "Locked" : null })!;
        Assert.Equal(2, budget.Needed(Ore)); // the ordinary ingot needed before the locked recipe becomes available
        Assert.Equal(1, budget.Needed(Trout)); // eventual first craft of the exact locked recipe
    }

    [Fact]
    public void SurplusFromOneExactOrderRecipeCannotReplaceADifferentExplicitRecipe()
    {
        var catalog = new FakeCatalog();
        var first = catalog.RecipesFor(Rivets).Single();
        var other = catalog.AddRecipe(Rivets, Job.Goldsmith, 100, 1, (Trout, 1));
        var pages = new LogRecipeNeeds(new[] { Page(first) });
        pages.Scan(catalog.Recipe, _ => true, 1);
        var order = new Order();
        order.Add(Rivets, 1, first.RecipeId, false);
        order.Add(Rivets, 1, other.RecipeId, false);
        var budget = CraftMaterialBudget.Build(catalog, pages, order, new() { [Ore] = 2, [Trout] = 1 }, new(), new())!;
        Assert.Equal(2, budget.Needed(Ore));
        Assert.Equal(1, budget.Needed(Trout));
    }

    [Fact]
    public void RefreshRechecksMutableQueueQualityBagsAndCompletionWithoutRebuildingUnchangedPlans()
    {
        var catalog = new FakeCatalog();
        var pages = new LogRecipeNeeds(new[] { Page(catalog.RecipesFor(TroutStew).Single()) });
        pages.Scan(catalog.Recipe, _ => false, 1);
        var cache = new LogMaterialCache();
        var order = new Order();
        order.Add(Bow, 1, hq: true);
        var bags = new Dictionary<uint, int> { [Lumber] = 6, [Trout] = 5 };
        var hq = new Dictionary<uint, int> { [Lumber] = 3 };
        CraftMaterialBudget Refresh() => cache.Refresh(catalog, pages, order, bags, hq, new())!;
        var first = Refresh();
        Assert.Same(first, Refresh());
        Assert.Equal(2, first.NeededHq(Lumber));
        order.Lines[0].Quantity = 2;
        Assert.Equal(3, Refresh().NeededHq(Lumber));
        order.Lines[0].Hq = false;
        Assert.Equal(0, Refresh().NeededHq(Lumber));
        Assert.Equal(4, Refresh().Needed(Lumber));
        bags[Lumber] = 1;
        hq.Clear();
        Assert.Equal(1, Refresh().Needed(Lumber));
        pages.Scan(catalog.Recipe, _ => true, 1);
        Assert.Equal(0, Refresh().Needed(Trout));
    }

    [Fact]
    public void ConfirmedFirstCraftImmediatelyReleasesOnlyTheExactRecipeAndInvalidatesTheBudget()
    {
        var catalog = new FakeCatalog();
        var first = catalog.RecipesFor(TroutStew).Single();
        var second = catalog.AddRecipe(TroutStew, Job.Culinarian, 50, 1, (Ore, 4));
        var pages = new LogRecipeNeeds(new[] { Page(first), Page(second) });
        pages.Scan(catalog.Recipe, _ => false, 2);
        var cache = new LogMaterialCache();
        var bags = new Dictionary<uint, int> { [Trout] = 4, [Ore] = 6 };
        CraftMaterialBudget Budget() => cache.Refresh(catalog, pages, new(), bags, new(), new())!;
        var old = Budget();
        Assert.Equal(2, old.Needed(Trout));
        pages.Completed(first.RecipeId);
        var current = Budget();
        Assert.NotSame(old, current);
        Assert.Equal(0, current.Needed(Trout));
        Assert.Equal(4, current.Needed(Ore));
        pages.Completed(first.RecipeId);
        Assert.Same(current, Budget());
    }

    [Fact]
    public void RecipeChoiceChangesAndUnknownOrderRecipesCannotReuseASaleDecision()
    {
        var catalog = new FakeCatalog();
        var first = catalog.RecipesFor(Ingot).Single();
        var second = catalog.AddRecipe(Ingot, Job.Goldsmith, 50, 1, (Trout, 1));
        var pages = new LogRecipeNeeds(new[] { Page(first) });
        pages.Scan(catalog.Recipe, _ => true, 1);
        var cache = new LogMaterialCache();
        var bags = new Dictionary<uint, int> { [Trout] = 4, [Ore] = 6 };
        var order = new Order(); order.Add(Ingot, 1);
        var preferred = first;
        var options = new PlannerOptions { ChooseRecipe = _ => preferred };
        CraftMaterialBudget? Budget() => cache.Refresh(catalog, pages, order, bags, new(), options);
        Assert.Equal(2, Budget()!.Needed(Ore));
        preferred = second;
        Assert.Equal(1, Budget()!.Needed(Trout));
        Assert.Equal(0, Budget()!.Needed(Ore));
        order.Lines[0].RecipeId = 9999;
        Assert.Null(Budget());
    }

    private static LogEntry Page(RecipeInfo recipe) => new(recipe.RecipeId, recipe.ItemId, 8, recipe.Level, "Recipe");
}
