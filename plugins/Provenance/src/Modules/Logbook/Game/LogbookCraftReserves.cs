using System;
using System.Collections.Generic;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Logic.Orders;
using Provenance.Modules.Logbook.Logic;

namespace Provenance.Modules.Logbook.Game;

internal sealed class LogbookCraftReserves(CoreContext core, Func<LogEntry, bool?> recorded)
{
    private readonly LogMaterialCache cache = new();
    private LogRecipeNeeds? book;
    private CraftMaterialBudget? current;
    private DateTimeOffset checkAgain;

    public bool Ready => book?.Ready == true;
    public int Needed(uint id)
    {
        var supplies = core.Config.Consumables;
        return current?.NeededForSale(id, supplies.CraftFood.ItemId, supplies.CraftMedicine.ItemId) ?? int.MaxValue;
    }
    public int NeededHq(uint id) => current?.NeededHq(id) ?? int.MaxValue;

    public void Completed(uint recipeId)
    {
        book?.Completed(recipeId);
        current = null;
    }

    public void Scan()
    {
        if (!LogbookCharacter.Ready || core.Plans.Catalog is not { } catalog || DateTimeOffset.UtcNow < checkAgain) return;
        book ??= new(catalog.Part<CraftingBook>().Entries);
        if (book.Scan(id => catalog.Recipe(id) ?? catalog.CosmicRecipe(id), recorded, 96))
            checkAgain = DateTimeOffset.UtcNow.AddSeconds(book.Ready ? 20 : 1);
    }

    public bool Refresh()
    {
        current = null;
        if (!LogbookCharacter.Ready || book is not { Ready: true } || core.Plans.Catalog is not { } catalog) return false;
        var hq = new Dictionary<uint, int>();
        if (Stock.InBags(hq) is not { } bags) return false;
        var order = core.Config.Order;
        // An order may also need to craft collectables to earn its scrips.
        if (!order.IsEmpty && core.Plans.ScripTasks.Count > 0)
        {
            var combined = new Order { Lines = new(order.Lines) };
            foreach (var task in core.Plans.ScripTasks)
                if (task.Option.Crafted && task.Count > 0)
                    combined.Lines.Add(new(task.Option.ItemId, task.Count, core.Plans.ScripPlan[task.Option.ItemId]?.Recipe?.RecipeId ?? 0, false));
            order = combined;
        }
        current = cache.Refresh(catalog, book, order, bags, hq, core.Plans.OptionsFor(catalog), id => catalog.Recipe(id) ?? catalog.CosmicRecipe(id));
        return current != null;
    }
}
