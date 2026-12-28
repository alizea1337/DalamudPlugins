using System;
using System.Collections.Generic;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Orders;
using Provenance.Core.Logic.Planning;
using Provenance.Modules.Logbook.Logic;

namespace Provenance.Modules.Logbook.Game;

/// <param name="runs">How many of an item in this quality in the bags are the run's (<see cref="LogbookOutputs.InBags"/>).</param>
internal sealed class LogbookCraftReserves(CoreContext core, Func<LogEntry, bool?> recorded, Func<uint, bool, int> runs)
{
    private readonly LogMaterialCache cache = new(), gearCache = new();
    private LogRecipeNeeds? book;
    private CraftMaterialBudget? current, withGear;
    private DateTimeOffset checkAgain;
    /// <summary>With inventory counting off: what is the player's own in the bags, in all and in high quality.</summary>
    private (Dictionary<uint, int> All, Dictionary<uint, int> Hq) own = (new(), new());
    /// <summary>The recipes a sale keeps materials for; null keeps those of every unrecorded one.</summary>
    public IReadOnlySet<uint>? KeepFor { get; set; }

    public bool Ready => book?.Ready == true;
    public int Needed(uint id)
    {
        var supplies = core.Config.Consumables;
        if (current == null || withGear == null) return int.MaxValue;
        // A piece in the Armoury Chest is needed too, but can't be crafted with there: what it would replace stays as well.
        return Plus(Math.Max(current.NeededForSale(id, supplies.CraftFood.ItemId, supplies.CraftMedicine.ItemId), withGear.Needed(id)), own.All.GetValueOrDefault(id));
    }
    public int NeededHq(uint id) => current == null || withGear == null ? int.MaxValue
        : Plus(Math.Max(current.NeededHq(id), withGear.NeededHq(id)), own.Hq.GetValueOrDefault(id));

    private static int Plus(int a, int b) => (int)Math.Min(int.MaxValue, (long)a + b);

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

    /// <summary>How many of an item in this quality the next batch plans with (<see cref="StartingBags"/>); null when there is none to ask.</summary>
    private Func<uint, bool, int>? Planned()
    {
        var hq = new Dictionary<uint, int>();
        if (core.RecipeProduction.StartingBags is not { } starting || Stock.InBags(hq) is not { } bags) return null;
        var (own, ownHq) = starting.Of(bags, hq);
        return (id, high) => high ? hq.GetValueOrDefault(id) - ownHq.GetValueOrDefault(id)
            : bags.GetValueOrDefault(id) - hq.GetValueOrDefault(id) - (own.GetValueOrDefault(id) - ownHq.GetValueOrDefault(id));
    }

    public bool Refresh()
    {
        current = null;
        if (!LogbookCharacter.Ready || book is not { Ready: true } || core.Plans.Catalog is not { } catalog) return false;
        book.Limit(KeepFor);
        var hq = new Dictionary<uint, int>();
        // What another activity holds makes nothing here: the raw materials for it are still needed.
        if (Stock.InBagsLessReserved(core.Config, hq) is not { } bags) return false;
        own = core.Config.Stock.Inventory ? (new(), new()) : CraftMaterialBudget.LeaveOutPlayersOwn(bags, hq, runs, Planned());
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
        var options = core.Plans.OptionsFor(catalog);
        RecipeInfo? Exact(uint id) => catalog.Recipe(id) ?? catalog.CosmicRecipe(id);
        var gear = Stock.Gear();
        current = cache.Refresh(catalog, book, order, bags, hq, options, Exact);
        withGear = gearCache.Refresh(catalog, book, order, StockGains.WithGear(bags, gear, false), StockGains.WithGear(hq, gear, true), options, Exact);
        return current != null && withGear != null;
    }
}
