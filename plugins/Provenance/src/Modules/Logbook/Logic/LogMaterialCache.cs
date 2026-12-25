using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Orders;
using Provenance.Core.Logic.Planning;

namespace Provenance.Modules.Logbook.Logic;

/// <summary>Reuse an allocation only after checking the actual bags, order, notebook and recipe choices.</summary>
internal sealed class LogMaterialCache
{
    private CraftMaterialBudget? last;
    private int revision = -1;
    private bool countFinished;
    private Dictionary<uint, int> previousBags = new(), previousHq = new();
    private Dictionary<uint, CraftMaterialBudget.OrderUse> previousUses = new();
    private (uint Item, int Count, uint Recipe, bool Hq, OrderMode Mode, SourcePreference Source)[] previousOrder = [];

    public CraftMaterialBudget? Refresh(IGameCatalog catalog, LogRecipeNeeds book, Order order, Dictionary<uint, int> bags,
        Dictionary<uint, int> hq, PlannerOptions options, Func<uint, RecipeInfo?>? exactRecipe = null)
    {
        if (!book.Ready) return null;
        var uses = CraftMaterialBudget.OrderUses(catalog, order, bags, hq, options);
        if (uses == null) return null;
        if (last != null && revision == book.Revision && countFinished == options.CountOwnedTargets &&
            SameOrder(order) && SameCounts(previousBags, bags) && SameCounts(previousHq, hq) && SameCounts(previousUses, uses) &&
            last.ChoicesMatch(catalog, options))
            return last;
        last = CraftMaterialBudget.Build(catalog, book, order, bags, hq, options, exactRecipe, uses);
        if (last == null) return null;
        revision = book.Revision;
        countFinished = options.CountOwnedTargets;
        previousBags = new(bags);
        previousHq = new(hq);
        previousUses = uses;
        previousOrder = order.Lines.Select(l => (l.ItemId, l.Open ? l.Quantity : 0, l.RecipeId, l.Hq, l.Mode, l.Source)).ToArray();
        return last;
    }

    private bool SameOrder(Order order)
    {
        if (order.Lines.Count != previousOrder.Length) return false;
        for (int i = 0; i < order.Lines.Count; i++)
        {
            var line = order.Lines[i];
            if (previousOrder[i] != (line.ItemId, line.Open ? line.Quantity : 0, line.RecipeId, line.Hq, line.Mode, line.Source)) return false;
        }
        return true;
    }

    private static bool SameCounts<T>(Dictionary<uint, T> previous, Dictionary<uint, T> current) where T : IEquatable<T> =>
        previous.Count == current.Count && previous.All(p => current.TryGetValue(p.Key, out var value) && p.Value.Equals(value));
}
