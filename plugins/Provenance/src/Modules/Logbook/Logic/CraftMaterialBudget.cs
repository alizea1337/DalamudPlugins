using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Orders;
using Provenance.Core.Logic.Planning;

namespace Provenance.Modules.Logbook.Logic;

internal sealed class CraftMaterialBudget
{
    internal readonly record struct OrderUse(int Held, bool Hq, bool IsTarget, int Surplus);

    private readonly Dictionary<uint, int> held = new(), heldHq = new();
    private readonly Dictionary<uint, RecipeInfo> choices = new();

    public int Needed(uint id) => held.GetValueOrDefault(id);
    public int NeededHq(uint id) => heldHq.GetValueOrDefault(id);
    public int NeededForSale(uint item, uint craftFood, uint craftMedicine) =>
        item == craftFood || item == craftMedicine ? int.MaxValue : Needed(item);

    // Only items with competing recipes can change when a job levels up or the player learns a master book.
    public bool ChoicesMatch(IGameCatalog catalog, PlannerOptions options) =>
        choices.All(pair => Choose(catalog, options, pair.Key).RecipeId == pair.Value.RecipeId);

    private static RecipeInfo Choose(IGameCatalog catalog, PlannerOptions options, uint id) =>
        Planner.PickRecipe(catalog, options, id).Recipe ??
        catalog.RecipesFor(id).OrderBy(r => r.Level).ThenBy(r => r.RecipeId).First();

    internal static Dictionary<uint, OrderUse>? OrderUses(IGameCatalog catalog, Order order, Dictionary<uint, int> bags,
        Dictionary<uint, int> hq, PlannerOptions options)
    {
        var uses = new Dictionary<uint, OrderUse>();
        if (order.IsEmpty) return uses;
        // An imported order can exceed the planner's integer quantities. Such a plan cannot authorise a sale.
        var demand = new Dictionary<uint, int>();
        foreach (var target in order.Lines)
            if (target.Open && !AddDemand(target.ItemId, target.Quantity)) return null;
        var physical = options with
        {
            HqOwned = id => hq.GetValueOrDefault(id),
            BaitOnHand = id => bags.GetValueOrDefault(id),
            BuyBook = null, BuyExchange = null, BaitSource = null, // purchase explanations don't change material quantities
        };
        IReadOnlyCollection<PlanLine> lines;
        try { lines = Planner.StockRequirements(order, catalog, bags, physical); }
        catch (OverflowException) { return null; }
        foreach (var line in lines)
        {
            if (line.FromStock < 0 || line.Needed < line.FromStock) return null;
            int surplus = 0;
            if (line.Supply == Supply.Craft && line.Recipe != null)
            {
                long produced = (long)line.Crafts * line.Recipe.Yield;
                if (produced > int.MaxValue || produced < line.Remaining || produced - line.Remaining >= line.Recipe.Yield) return null;
                surplus = (int)produced - line.Remaining;
                foreach (var ingredient in line.Recipe.Ingredients)
                    if (!AddDemand(ingredient.ItemId, (long)ingredient.Amount * line.Crafts)) return null;
            }
            if (line.FromStock > 0 || line.Hq || line.IsTarget || surplus > 0)
                uses[line.ItemId] = new(line.FromStock, line.Hq, line.IsTarget, surplus);
        }
        return uses;

        bool AddDemand(uint item, long count)
        {
            long total = demand.GetValueOrDefault(item) + count;
            if (total < 0 || total > int.MaxValue) return false;
            demand[item] = (int)total;
            return true;
        }
    }

    /// <summary>
    /// With inventory counting off a run never crafts with what the player had, so that replaces no material and covers no need:
    /// taken out of the counts, and returned (it stays in the bags on top of what the budget keeps).
    /// </summary>
    /// <param name="runs">How many of an item in this quality the run itself brought in.</param>
    /// <param name="planned">
    /// How many of an item in this quality the next batch plans with; null for all the run brought in. What an earlier expedition made is
    /// known as the run's, and may be sold, but the batches of this one leave it alone.
    /// </param>
    public static (Dictionary<uint, int> All, Dictionary<uint, int> Hq) LeaveOutPlayersOwn(Dictionary<uint, int> bags, Dictionary<uint, int> hq,
        Func<uint, bool, int> runs, Func<uint, bool, int>? planned = null)
    {
        var (own, ownHq) = (new Dictionary<uint, int>(), new Dictionary<uint, int>());
        foreach (var (id, count) in bags.ToList())
        {
            var (highs, normals) = (hq.GetValueOrDefault(id), count - hq.GetValueOrDefault(id));
            var high = Math.Max(0, highs - runs(id, true));
            var normal = Math.Max(0, normals - runs(id, false));
            if (high + normal > 0) own[id] = high + normal;
            if (high > 0) ownHq[id] = high;
            var usableHq = Math.Min(highs, planned?.Invoke(id, true) ?? highs - high);
            bags[id] = usableHq + Math.Min(normals, planned?.Invoke(id, false) ?? normals - normal);
            if (highs > 0) hq[id] = usableHq;
        }
        return (own, ownHq);
    }

    public static CraftMaterialBudget? Build(IGameCatalog catalog, LogRecipeNeeds book, Order order, Dictionary<uint, int> bags,
        Dictionary<uint, int> hq, PlannerOptions options, Func<uint, RecipeInfo?>? exactRecipe = null, Dictionary<uint, OrderUse>? planned = null)
    {
        if (!book.Ready) return null;
        planned ??= OrderUses(catalog, order, bags, hq, options);
        if (planned == null) return null;
        var result = new CraftMaterialBudget();
        var availableHq = new Dictionary<uint, int>(hq);
        var produced = new Dictionary<uint, int>();
        var producedHq = new Dictionary<uint, int>();
        var path = new HashSet<uint>();
        var creditedFirstCrafts = new HashSet<uint>();
        bool valid = true;
        bool notebook = false;
        var restocked = order.Lines.Where(l => l.Mode == OrderMode.RestockTo).Select(l => l.ItemId).ToHashSet();

        // The player can start the queued order before the next first craft. Reserve its materials first.
        // HQ demands have first claim on HQ stock; ordinary demands may use either quality.
        foreach (var line in order.Lines.OrderByDescending(l => l.Hq))
        {
            if (line.ItemId == 0 || !line.Open) continue;
            var recipe = line.RecipeId == 0 ? RecipeFor(line.ItemId) : (exactRecipe ?? catalog.Recipe)(line.RecipeId);
            if (line.RecipeId != 0 && recipe?.ItemId != line.ItemId) return null;
            Request(line.ItemId, line.Quantity, recipe, line.Hq, options.CountOwnedTargets || line.Mode == OrderMode.RestockTo, useSurplus: line.RecipeId == 0);
        }

        // The ordinary order combines equal item IDs, while explicit or blocked recipes can have other
        // ingredients. Keep the larger commitment on each path before any notebook recipe draws stock.
        var exactSurplus = produced;
        var exactHqSurplus = producedHq;
        produced = new();
        producedHq = new();
        foreach (var (id, use) in planned)
        {
            int held = Math.Max(result.Needed(id), use.Held);
            int heldHq = Math.Max(result.NeededHq(id), use.Hq ? use.Held : 0);
            if (held > 0)
            {
                result.held[id] = held;
                result.heldHq[id] = heldHq;
                availableHq[id] = Math.Min(hq.GetValueOrDefault(id) - heldHq, bags.GetValueOrDefault(id) - held);
            }
            // Credit only surplus both ways of carrying out the order would actually produce.
            int spare = (int)Math.Min(use.Surplus, (long)exactSurplus.GetValueOrDefault(id) + exactHqSurplus.GetValueOrDefault(id));
            int high = use.Hq ? Math.Min(spare, exactHqSurplus.GetValueOrDefault(id)) : 0;
            Credit(produced, id, spare - high);
            Credit(producedHq, id, high);
        }

        // Every missing recipe gets one synthesis irrespective of what's in the bags.
        notebook = true;
        foreach (var (id, count) in book.Ingredients)
            Request(id, count, RecipeFor(id), false, true);
        return valid ? result : null;

        RecipeInfo? RecipeFor(uint id)
        {
            var recipes = catalog.RecipesFor(id);
            if (recipes.Count <= 1) return recipes.Count == 0 ? null : recipes[0];
            if (!result.choices.TryGetValue(id, out var chosen)) result.choices[id] = chosen = Choose(catalog, options, id);
            return chosen;
        }

        void Request(uint id, int quantity, RecipeInfo? recipe, bool wantHq, bool useStock, bool useSurplus = true)
        {
            var orderUse = notebook ? default : planned.GetValueOrDefault(id);
            bool requireHq = (wantHq || orderUse.Hq) && recipe?.CanHq == true;
            if (useStock && (!orderUse.IsTarget || options.CountOwnedTargets || restocked.Contains(id)))
            {
                int all = bags.GetValueOrDefault(id) - result.Needed(id);
                int high = availableHq.GetValueOrDefault(id);
                int taken = Math.Min(quantity, requireHq ? high : all);
                if (taken > 0)
                {
                    Credit(result.held, id, taken);
                    if (requireHq) Credit(result.heldHq, id, taken);
                    // Spend normal stock first on normal demands.
                    availableHq[id] = high - (requireHq ? taken : Math.Max(0, taken - (all - high)));
                    quantity -= taken;
                }
            }
            if (quantity == 0) return;
            if (useSurplus)
            {
                // This exact synthesis is already funded in the notebook's ingredient totals. A locked
                // alternative for the same item cannot displace materials needed for a usable recipe.
                if (notebook && recipe != null && book.IsMissing(recipe.RecipeId) && creditedFirstCrafts.Add(recipe.RecipeId))
                    Credit(produced, id, recipe.Yield);
                if (!requireHq) quantity -= Take(produced, id, quantity);
                quantity -= Take(producedHq, id, quantity);
            }
            if (quantity == 0 || recipe == null) return;
            if (recipe.Yield <= 0 || !path.Add(id)) { valid = false; return; }
            long crafts = (quantity + (long)recipe.Yield - 1) / recipe.Yield;
            foreach (var ingredient in recipe.Ingredients)
            {
                int count = (int)Math.Min(int.MaxValue, crafts * ingredient.Amount);
                Request(ingredient.ItemId, count, RecipeFor(ingredient.ItemId), requireHq, true);
            }
            path.Remove(id);
            Credit(requireHq ? producedHq : produced, id, (int)(crafts * recipe.Yield - quantity));
        }
    }

    private static int Take(Dictionary<uint, int> counts, uint id, int wanted)
    {
        int have = counts.GetValueOrDefault(id);
        int taken = Math.Min(wanted, have);
        if (taken > 0) counts[id] = have - taken;
        return taken;
    }

    private static void Credit(Dictionary<uint, int> counts, uint id, int amount)
    {
        if (amount > 0) counts[id] = (int)Math.Min(int.MaxValue, (long)counts.GetValueOrDefault(id) + amount);
    }
}
