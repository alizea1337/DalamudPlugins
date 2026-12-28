using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Orders;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Planning;

/// <summary>
/// Expands an order into every material it needs, decides how each one is obtained and in which
/// order the recipes run. Fish lines bring the bait they are cast with (<see cref="PlannerOptions.FishBaits"/>):
/// bought from a gil vendor before fishing, or a stand-in for bait no vendor sells under the cap, never crafted.
/// A bait the order crafts anyway is cast from the bags, then bought by the fisher when a vendor sells it, or
/// stood in for when none does.
/// Pure: game data comes through <see cref="IGameCatalog"/>, stock as a dictionary.
/// </summary>
public static class Planner
{
    private const int MaxTreeDepth = 12;

    public static Plan Build(Order order, IGameCatalog catalog, IReadOnlyDictionary<uint, int> owned, PlannerOptions options)
        => Build(order, catalog, owned, options, null);

    /// <summary>The order's quantities and stock commitments without constructing its display tree.</summary>
    internal static IReadOnlyCollection<PlanLine> StockRequirements(Order order, IGameCatalog catalog, IReadOnlyDictionary<uint, int> owned, PlannerOptions options)
        => Build(order, catalog, owned, options, null, includeTree: false).Lines;

    /// <summary>Make one synthesis of this particular recipe, using the usual supply choices for its ingredients.</summary>
    public static Plan CraftOnce(RecipeInfo recipe, IGameCatalog catalog, IReadOnlyDictionary<uint, int> owned, PlannerOptions options)
        => CraftEachOnce(new[] { recipe }, catalog, owned, options);

    /// <summary>
    /// Make one synthesis of each of these particular recipes (crafting-log entries), in one plan: shared materials are
    /// gathered in one amount, and an entry another entry uses is crafted once and goes into it. Each recipe is crafted
    /// at least once even when its item is in the bags (the log needs the synthesis, not the item).
    /// </summary>
    /// <exception cref="ArgumentException">Two recipes make the same item.</exception>
    public static Plan CraftEachOnce(IReadOnlyList<RecipeInfo> recipes, IGameCatalog catalog, IReadOnlyDictionary<uint, int> owned,
        PlannerOptions options, IReadOnlySet<uint>? completed = null)
    {
        var order = new Order();
        var exact = new Dictionary<uint, RecipeInfo>();
        foreach (var recipe in recipes)
        {
            if (!exact.TryAdd(recipe.ItemId, recipe))
                throw new ArgumentException($"Two recipes make item {recipe.ItemId}; one plan crafts each item from one recipe.", nameof(recipes));
            // A replan may still need this part, but the log only needs one confirmed synthesis.
            if (completed?.Contains(recipe.RecipeId) != true) order.Add(recipe.ItemId, 1, recipe.RecipeId, hq: false);
        }
        return Build(order, catalog, owned, options, exact);
    }

    /// <summary>
    /// The crafts with those of one job together as far as their parts allow: ingredients still come before what needs them, and the recipes
    /// asked for keep their order within a job.
    /// </summary>
    /// <param name="steps">Ingredients before what needs them.</param>
    /// <param name="asked">The recipes asked for, in order.</param>
    private static List<PlanLine> ByJob(List<PlanLine> steps, IReadOnlyList<uint> asked)
    {
        // What each craft is made from, directly or through its parts.
        var parts = new Dictionary<uint, HashSet<uint>>();
        foreach (var s in steps)
            parts[s.ItemId] = s.Recipe!.Ingredients.Where(i => i.ItemId != s.ItemId && parts.ContainsKey(i.ItemId))
                .SelectMany(i => parts[i.ItemId].Append(i.ItemId)).ToHashSet();
        var rank = asked.Distinct().Select((id, at) => (id, at)).ToDictionary(r => r.id, r => r.at);
        var open = steps.ToList();
        var result = new List<PlanLine>(steps.Count);
        while (open.Count > 0)
        {
            var items = open.Select(s => s.ItemId).ToHashSet();
            var nextOfJob = open.Where(s => s.IsTarget
                    && !open.Any(o => o.IsTarget && o.Recipe!.Job == s.Recipe!.Job && parts[s.ItemId].Contains(o.ItemId)))
                .OrderBy(s => rank[s.ItemId]).DistinctBy(s => s.Recipe!.Job).ToHashSet();
            var ready = open.Where(s => (!s.IsTarget || nextOfJob.Contains(s))
                && !s.Recipe!.Ingredients.Any(i => i.ItemId != s.ItemId && items.Contains(i.ItemId))).ToList();
            var job = result.Count > 0 ? result[^1].Recipe!.Job : (Job?)null;
            var next = ready.FirstOrDefault(s => s.Recipe!.Job == job) ?? ready.FirstOrDefault() ?? open[0];
            result.Add(next);
            open.Remove(next);
        }
        return result;
    }

    private static Plan Build(Order order, IGameCatalog catalog, IReadOnlyDictionary<uint, int> owned, PlannerOptions options,
        IReadOnlyDictionary<uint, RecipeInfo>? exact, bool includeTree = true)
    {
        var ordered = order.Lines.Where(l => l.Open).ToList();
        // Master books and folklore tomes on the order are read, not made: they become book lines below (one
        // copy each, nothing when already learned) and stay out of the material tree.
        var orderedBooks = ordered.Where(l => options.BookLearned?.Invoke(l.ItemId) is not null).ToList();
        var targets = ordered.Except(orderedBooks).ToList();
        var booksToLearn = orderedBooks.Where(l => options.BookLearned!(l.ItemId) == false).Select(l => l.ItemId).Distinct().ToList();
        if (targets.Count == 0 && booksToLearn.Count == 0) return Plan.Empty;

        // Items with a "restock to" line count what is held like the "count finished items" setting does, for that
        // item only: the line asks for the total, so the stock is taken off. An item with both kinds of line makes what its
        // make-more lines ask plus what its restock lines still miss: the stock only covers the restock share (see Settle).
        var restockTotal = targets.Where(t => t.Mode == OrderMode.RestockTo).GroupBy(t => t.ItemId).ToDictionary(g => g.Key, g => g.Sum(t => t.Quantity));
        var restock = restockTotal.Keys.ToHashSet();

        // A line's "prefer to gather / buy / craft" decides how that item itself is got, wherever the item appears
        // (also as a material of another line). Lines of one item that disagree: the first one that asks for something wins.
        var preferences = new Dictionary<uint, SourcePreference>();
        if (exact == null)
            foreach (var t in targets.Where(t => t.Source != SourcePreference.Auto))
                preferences.TryAdd(t.ItemId, t.Source);

        var lines = new Dictionary<uint, PlanLine>();
        var postOrder = new List<uint>();
        var learn = new Dictionary<uint, List<uint>>(); // book or tome item -> items that need it
        foreach (var book in booksToLearn) learn[book] = new List<uint>();
        var state = new Dictionary<uint, VisitState>();

        // Bait: what each fish is cast with, the fish each bait is for (in the order they were met), and the
        // stand-in for bait no vendor sells under the cap (only when the stand-in itself can be bought).
        var fishBaits = new Dictionary<uint, IReadOnlyList<(uint Bait, double PerCatch)>>();
        var fishMet = new List<uint>();
        var baitUsers = new Dictionary<uint, List<uint>>();
        var baitLines = new HashSet<uint>();
        // Fish caught as collectables for a reduction (fish → the item it's reduced into), and the other way round.
        var reduceFish = new Dictionary<uint, uint>();
        var reduceFishOf = new Dictionary<uint, List<uint>>();
        var fallback = options.FallbackBait != 0 && VendorOk(Sources(options.FallbackBait)) && catalog.RecipesFor(options.FallbackBait).Count == 0
            ? options.FallbackBait
            : 0u;

        // 1. Decide how every reachable item is supplied, and record a post-order (ingredients first).
        foreach (var t in targets)
        {
            var line = GetOrAddLine(t.ItemId, isTarget: true, t.RecipeId);
            line.IsTarget = true;
        }
        foreach (var t in targets) Visit(t.ItemId);

        // 1b. High quality: an order item marked HQ and every crafted material below it (HQ ingredients start a
        // craft with quality; without them a hard recipe often can't reach HQ at all). A recipe whose crafter is far
        // above it takes NQ materials (HqMaterials.NqSuffice), judged per recipe on the way down.
        foreach (var t in targets.Where(t => t.Hq)) MarkHq(t.ItemId);

        // 2. Push demand from products down to ingredients and from fish to their bait (reverse post-order is
        // a topological order). The stand-in bait goes last, once every bait it may stand in for is settled.
        var demand = new Dictionary<uint, int>();
        // Exact recipes (crafting-log entries) need the synthesis, not an item kept: their own quantity isn't demand,
        // Settle crafts each one at least once on top of what other entries use.
        if (exact == null)
            foreach (var t in targets) demand[t.ItemId] = demand.GetValueOrDefault(t.ItemId) + t.Quantity;
        var baitDemand = new Dictionary<uint, double>(); // bait the fish still to catch use up, by bait
        var spilled = new List<uint>();                  // fish whose bait the stand-in takes over (in part)
        var handedOver = 0;                              // bait the stand-in takes over

        for (var i = postOrder.Count - 1; i >= 0; i--)
        {
            if (postOrder[i] == fallback) continue;
            Settle(lines[postOrder[i]]);
        }
        if (fallback != 0 && lines.TryGetValue(fallback, out var standIn)) Settle(standIn);

        var craftSteps = postOrder.Select(id => lines[id]).Where(l => l.Supply == Supply.Craft && l.Crafts > 0).ToList();
        // An order keeps the player's order; for crafts made once each (log entries, Skyward) only the changes of job count.
        if (exact != null) craftSteps = ByJob(craftSteps, targets.Select(t => t.ItemId).ToList());
        var tree = new List<PlanTreeNode>();
        if (includeTree)
        {
            tree.AddRange(targets.Select(t => BuildTree(t.ItemId, t.Quantity, 0)));
            // Ordered books show up in the tree as themselves, so the plan lists them with the rest of the order.
            tree.AddRange(booksToLearn.Select(b => new PlanTreeNode { ItemId = b, Quantity = 1, Supply = Supply.Learn }));
        }

        // Materials below an intermediate that stock fully covers are not needed at all (bait still missing is).
        foreach (var id in lines.Where(kv => kv.Value.Needed == 0 && !kv.Value.IsTarget && kv.Value.MissingBait == 0).Select(kv => kv.Key).ToList())
            lines.Remove(id);

        // Bait says which fish it is for (only fish still to catch), in the order the fish were met.
        foreach (var (bait, users) in baitUsers)
            if (lines.TryGetValue(bait, out var baitLine)) baitLine.NeededFor = users.Where(StillFished).ToList();
        if (fallback != 0 && lines.TryGetValue(fallback, out var stand))
        {
            var direct = baitUsers.GetValueOrDefault(fallback);
            stand.NeededFor = fishMet.Where(f => (direct?.Contains(f) == true || spilled.Contains(f)) && StillFished(f)).ToList();
        }

        // Books and tomes to read first, but only for what is still made or gathered (or the book is on the order).
        foreach (var (book, users) in learn)
        {
            var still = users.Where(u => lines.TryGetValue(u, out var l) && l.Remaining > 0).Distinct().ToList();
            if (still.Count == 0 && !booksToLearn.Contains(book)) continue;
            var held = Math.Max(0, owned.GetValueOrDefault(book));
            var have = Math.Min(1, Math.Max(0, options.BookOnHand?.Invoke(book) ?? held));
            // Owned, but only where the run can't read it from (the saddlebag): moved by the player, never bought again.
            var stashed = have == 0 && held > 0;
            var purchase = have > 0 || stashed ? null : options.BuyBook?.Invoke(book);
            lines[book] = new PlanLine
            {
                ItemId = book, Supply = Supply.Learn, Needed = 1, FromStock = have, NeededFor = still, Purchase = purchase,
                IsTarget = booksToLearn.Contains(book),
                ManualReason = have > 0 ? null
                    : stashed ? L("In your saddlebag: move it into your bags so the run can read it")
                    : purchase?.Text ?? L("Not learned yet and not in your bags"),
            };
        }
        // Items from a scrip exchange: bought by the run (with the scrips at hand, or earned first), or why not.
        foreach (var line in lines.Values.Where(l => l.Supply == Supply.Exchange))
        {
            line.Purchase = line.Remaining > 0 ? options.BuyExchange?.Invoke(line.ItemId, line.Remaining) : null;
            line.ManualReason = line.Remaining > 0 && line.Purchase is not { CanBuy: true }
                ? line.Purchase?.Text ?? L("Sold at a scrip exchange, which a run doesn't buy from here")
                : null;
        }
        return new Plan(lines, craftSteps, tree);

        void Visit(uint itemId)
        {
            if (state.TryGetValue(itemId, out var s))
            {
                // Already done, or a cycle (an item that is its own ingredient) — never follow it twice.
                if (s == VisitState.Open)
                {
                    var cyc = lines[itemId];
                    if (!cyc.IsTarget) DecideAcquire(cyc);
                }
                return;
            }
            state[itemId] = VisitState.Open;
            var line = lines[itemId];
            if (line.Supply == Supply.Craft && line.Recipe != null)
            {
                foreach (var ing in line.Recipe.Ingredients)
                {
                    GetOrAddLine(ing.ItemId, isTarget: false, 0);
                    Visit(ing.ItemId);
                }
            }
            else if (line.Supply == Supply.Reduce && options.FishBaits != null)
            {
                // The fish a reduction may be caught from bring their bait, like fish on the order (a fish on the order
                // itself isn't caught for reduction, and already brings its own).
                foreach (var fish in Reduction.Sources(catalog, itemId, options.FishForReduction).Where(s => Reduction.IsFished(catalog, s)))
                {
                    if (lines.ContainsKey(fish) || reduceFish.ContainsKey(fish) || options.FishBaits(fish) is not { Count: > 0 } fishBaitList) continue;
                    var used = fishBaitList.Where(b => b.Bait != 0 && b.Bait != fish && b.PerCatch > 0 && !double.IsNaN(b.PerCatch)
                                                       && !(lines.TryGetValue(b.Bait, out var known) && known.Supply == Supply.Fish)).ToList();
                    if (used.Count == 0) continue;
                    fishBaits[fish] = used;
                    fishMet.Add(fish);
                    reduceFish[fish] = itemId;
                    if (!reduceFishOf.TryGetValue(itemId, out var fishes)) reduceFishOf[itemId] = fishes = new List<uint>();
                    fishes.Add(fish);
                    foreach (var (bait, _) in used)
                    {
                        AddBait(bait, fish);
                        Visit(bait);
                    }
                }
            }
            else if (line.Supply == Supply.Fish && options.FishBaits?.Invoke(itemId) is { Count: > 0 } baits)
            {
                // A fish brings the bait it is cast with: its tackle and its predators' bait (never another fish
                // the order catches, which has its own line).
                var used = baits.Where(b => b.Bait != 0 && b.Bait != itemId && b.PerCatch > 0 && !double.IsNaN(b.PerCatch)
                                            && !(lines.TryGetValue(b.Bait, out var known) && known.Supply == Supply.Fish)).ToList();
                if (used.Count > 0)
                {
                    fishBaits[itemId] = used;
                    fishMet.Add(itemId);
                }
                foreach (var (bait, _) in used)
                {
                    AddBait(bait, itemId);
                    Visit(bait);
                }
            }
            state[itemId] = VisitState.Done;
            postOrder.Add(itemId);
        }

        // How much of an item the order needs, what the stock covers, and (for recipes) the demand on the
        // ingredients; fish add the bait their catches use up.
        void Settle(PlanLine line)
        {
            var id = line.ItemId;
            var other = demand.GetValueOrDefault(id); // as an order item or an ingredient
            var isBait = baitLines.Contains(id);
            // Order items are made or gathered on top of what's already owned ("2000 more"), unless the
            // user asks to count them. Materials always use what's owned first. Bait only counts what the
            // run can cast with.
            var countTarget = options.CountOwnedTargets || restock.Contains(id);
            var ignoreStock = line.IsTarget && (exact != null || !countTarget);
            // Made in high quality: only the HQ ones owned count (NQ ones would pull the quality down).
            var hqOnly = line.Hq && options.HqOwned != null;
            line.FromBagsOnly = isBait && options.BaitOnHand != null;
            var held = Math.Max(0, line.FromBagsOnly ? options.BaitOnHand!(id)
                : hqOnly ? options.HqOwned!(id)
                : owned.GetValueOrDefault(id));
            // A run planning again mid-way counts what it made or gathered since it began, never what was there before.
            var stock = !ignoreStock ? held
                : exact == null && options.TargetGained is { } gained ? Math.Clamp(gained(id, hqOnly), 0, held)
                : 0;
            // On a mixed target, existing stock covers only the restock share. Gains since starting
            // also cover make-more, still capped at what is actually held so no unit counts twice.
            if (line.IsTarget && exact == null && !options.CountOwnedTargets && restockTotal.TryGetValue(id, out var restockShare)
                && targets.Any(t => t.ItemId == id && t.Mode == OrderMode.MakeMore))
            {
                var sinceStart = Math.Clamp(options.TargetGained?.Invoke(id, hqOnly) ?? 0, 0, held);
                stock = (int)Math.Min(stock, (long)restockShare + sinceStart);
            }
            var needed = other;
            if (isBait)
            {
                var casts = (int)Math.Ceiling(baitDemand.GetValueOrDefault(id) - 1e-9);
                var takenOver = id == fallback ? handedOver : 0;
                if (casts > 0 && id != fallback && CantBuyBait(line))
                {
                    // Bait the run can't get before fishing: no vendor sells it under the cap, and crafting it (for the
                    // order or a recipe) comes after the fishing. What the bags hold is cast first (an ordered one is
                    // crafted on top of it), the stand-in does the rest; without one the player brings it.
                    var spareInBags = line.Supply == Supply.Craft && ignoreStock
                        ? Math.Max(0, options.BaitOnHand?.Invoke(id) ?? owned.GetValueOrDefault(id))
                        : Math.Max(0, stock - other);
                    var covered = Math.Min(spareInBags, casts);
                    if (covered < casts && fallback != 0)
                    {
                        handedOver += casts - covered;
                        foreach (var fish in baitUsers[id].Where(StillFished))
                            if (!spilled.Contains(fish)) spilled.Add(fish);
                        casts = covered;
                    }
                    if (line.Supply == Supply.Craft)
                    {
                        // The crafted ones come too late to cast: the line keeps only what's crafted.
                        line.MissingBait = casts - covered;
                        if (line.MissingBait > 0)
                        {
                            var src = Sources(id);
                            line.ManualReason = src.Has(Obtain.Vendor)
                                ? L($"Crafted ({line.Recipe?.Job.Abbreviation()}) only after the fishing, so the run can't cast the ones it makes, and its vendor price {src.VendorPrice:N0} gil is above your cap of {options.VendorMaxPrice:N0}")
                                : L($"Crafted ({line.Recipe?.Job.Abbreviation()}) only after the fishing, so the run can't cast the ones it makes");
                        }
                        casts = 0;
                    }
                }
                // Crafted for the order, and a gil vendor sells it too: the fisher buys what it casts when it gets there
                // (crafting comes after the fishing), so the line keeps only what's crafted.
                else if (line.Supply == Supply.Craft) casts = 0;
                // Spare only for bait the run buys (from a vendor or at an exchange); bait it can't buy only needs the estimate.
                else if (casts + takenOver > 0 && line.Supply is Supply.Vendor or Supply.Exchange) casts += Math.Max(0, options.SpareBait);
                needed += casts + takenOver;
            }
            if (line.IsTarget && exact != null)
            {
                // One craft at least: what the bags hold covers all but one of what other entries use.
                needed = Math.Max(needed, 1);
                stock = Math.Min(held, needed - 1);
            }
            line.Needed = needed;
            line.FromStock = Math.Min(stock, line.Needed);
            if (ignoreStock && line.Supply == Supply.GatherTimed && options.TimedGatheringCharacter != 0 && exact == null)
            {
                var matching = targets.Where(t => t.ItemId == id);
                var gathered = matching.Sum(t => (long)(t.TimedGathered?.GetValueOrDefault(options.TimedGatheringCharacter) ?? 0));
                // A delivered quantity can have left the bags. Materials for a recipe still have to be available.
                var ordered = matching.Sum(t => t.Quantity);
                var missingMaterials = Math.Max(0, needed - ordered - Math.Max(0, owned.GetValueOrDefault(id)));
                line.TimedProgress = (int)Math.Clamp(gathered, 0, needed - missingMaterials);
                line.FromStock = Math.Max(0, line.TimedProgress - ordered);
            }
            if (line.IsTarget && countTarget && options.OwnedForTarget != null)
            {
                var orderedQuantity = targets.Where(t => t.ItemId == id).Sum(t => t.Quantity);
                var targetShortage = Math.Max(0, orderedQuantity - options.OwnedForTarget(id));
                line.FromStock = Math.Min(line.FromStock, line.Needed - targetShortage);
            }

            if (line.Supply == Supply.Fish && line.Remaining > 0 && fishBaits.TryGetValue(id, out var baits))
                foreach (var (bait, perCatch) in baits)
                    baitDemand[bait] = baitDemand.GetValueOrDefault(bait) + line.Remaining * perCatch;
            // A reduction may come wholly from its fish (each collectable gives at least one): their bait for all of it,
            // shared out when several fish give it. Gathered collectables of it only leave bait over.
            if (line.Supply == Supply.Reduce && line.Remaining > 0 && reduceFishOf.TryGetValue(id, out var reductionFish))
                foreach (var fish in reductionFish)
                    foreach (var (bait, perCatch) in fishBaits[fish])
                        baitDemand[bait] = baitDemand.GetValueOrDefault(bait) + (double)line.Remaining / reductionFish.Count * perCatch;

            if (line.Supply != Supply.Craft || line.Recipe == null) return;
            line.Crafts = (line.Remaining + line.Recipe.Yield - 1) / line.Recipe.Yield;
            // A log synthesis can supply several parts. Only the balance needs fetching from stock.
            if (exact != null && line.Recipe.Yield > 1)
                line.FromStock = Math.Max(0, line.Needed - line.Produced);
            if (line.IsTarget && line.Hq && exact == null)
            {
                var hq = targets.Where(t => t.ItemId == id && t.Hq);
                line.HqTarget = hq.Sum(t => t.Quantity);
                var covered = line.FromStock;
                if (!options.CountOwnedTargets && restock.Contains(id))
                    covered = Math.Min(covered, hq.Where(t => t.Mode == OrderMode.RestockTo).Sum(t => t.Quantity));
                var outstanding = Math.Max(0, line.HqTarget - covered);
                if (!options.CountOwnedTargets && hq.Any(t => t.Mode == OrderMode.MakeMore))
                    line.ExtraHq = outstanding;
                line.RequiredHqCrafts = Math.Min(line.Crafts, (outstanding + line.Recipe.Yield - 1) / line.Recipe.Yield);
            }
            foreach (var ing in line.Recipe.Ingredients)
                demand[ing.ItemId] = demand.GetValueOrDefault(ing.ItemId) + line.Crafts * ing.Amount;
        }

        bool StillFished(uint fish) => lines.TryGetValue(fish, out var l)
            ? l.Supply == Supply.Fish && l.Remaining > 0
            : reduceFish.TryGetValue(fish, out var reduced) && lines.TryGetValue(reduced, out var r) && r.Remaining > 0;

        void MarkHq(uint itemId)
        {
            if (!lines.TryGetValue(itemId, out var line) || line.Hq || line.Supply != Supply.Craft || line.Recipe is not { CanHq: true }) return;
            line.Hq = true;
            line.HqFromNqMaterials = options.CrafterLevel is { } level && HqMaterials.NqSuffice(line.Recipe, level(line.Recipe.Job));
            if (line.HqFromNqMaterials) return;
            foreach (var ing in line.Recipe.Ingredients) MarkHq(ing.ItemId);
        }

        PlanLine GetOrAddLine(uint itemId, bool isTarget, uint recipeId)
        {
            if (lines.TryGetValue(itemId, out var existing)) return existing;
            var line = new PlanLine { ItemId = itemId, IsTarget = isTarget };
            lines[itemId] = line;

            var required = exact?.GetValueOrDefault(itemId);
            if (required != null && options.RecipeBlocker?.Invoke(required) is { } why)
            {
                line.Supply = Supply.Manual;
                line.ManualReason = why;
                return line;
            }
            var (recipe, blocked) = required != null ? (required, (string?)null) : PickRecipe(catalog, options, itemId, recipeId);
            Supply? preferred = null;
            if (preferences.TryGetValue(itemId, out var preference))
            {
                line.Preference = preference;
                var pick = SourceChoice.Pick(preference, catalog.Sources(itemId), catalog.RecipesFor(itemId).Count > 0, recipe != null, blocked, options.VendorMaxPrice,
                    preference != SourcePreference.Hunt || options.KnownSpawn?.Invoke(itemId) != false, VendorBlocker(itemId));
                preferred = pick.Way;
                if (pick.WhyNot != null) { line.PreferenceWhyNot = pick.WhyNot; line.PreferenceNote = SourceChoice.Note(preference, pick.WhyNot); }
            }
            if (preferred is { } way && way != Supply.Craft)
            {
                // Gathered or bought although a recipe could make it.
                DecideAcquire(line, way);
            }
            else if (recipe != null)
            {
                line.Supply = Supply.Craft;
                line.Recipe = recipe;
                if (options.MissingBook?.Invoke(recipe) is > 0 and var book) NeedToLearn(book, itemId);
            }
            else
            {
                // No recipe, or none the character can use yet: buy or gather it instead if possible.
                DecideAcquire(line);
                if (blocked != null && line.Supply == Supply.Manual) line.ManualReason = blocked;
            }
            return line;
        }

        // A bait line for a fish. Bait is bought before fishing (crafting comes after it), so a new bait line
        // never picks a recipe; an item the order already has (ordered, or a recipe's ingredient) keeps its way,
        // and when that's crafting, its casts come from the bags, then the fisher's purchase when a gil vendor sells
        // it, else the stand-in.
        void AddBait(uint bait, uint fish)
        {
            baitLines.Add(bait);
            if (!baitUsers.TryGetValue(bait, out var users)) baitUsers[bait] = users = new List<uint>();
            if (!users.Contains(fish)) users.Add(fish);
            if (!lines.ContainsKey(bait))
            {
                var line = new PlanLine { ItemId = bait };
                lines[bait] = line;
                DecideBait(line);
            }
            // Bait no vendor sells under the cap (crafted after the fishing or not): the stand-in may have to cover it.
            if (fallback == 0 || bait == fallback || !CantBuyBait(lines[bait])) return;
            baitLines.Add(fallback);
            if (lines.ContainsKey(fallback)) return;
            var stand = new PlanLine { ItemId = fallback };
            lines[fallback] = stand;
            DecideBait(stand);
        }

        void DecideBait(PlanLine line)
        {
            line.Recipe = null;
            var src = Sources(line.ItemId);
            line.VendorUnitPrice = src.VendorPrice;
            if (VendorOk(src))
            {
                line.Supply = Supply.Vendor;
                line.ManualReason = null;
                return;
            }
            // Sold for scrips the run can pay or earn: bought at the exchange before fishing, like a material.
            if (src.Has(Obtain.Exchange) && options.ScripBait?.Invoke(line.ItemId) == true)
            {
                line.Supply = Supply.Exchange;
                line.ManualReason = null;
                return;
            }
            line.Supply = Supply.Manual;
            line.ManualReason = BaitReason(line.ItemId, src);
        }

        // Why the run can't get a bait itself: the price cap, where it is sold instead, or that it is crafted.
        string BaitReason(uint bait, ItemSources src)
        {
            if (src.Has(Obtain.Vendor)) return Reasons.VendorCap(src.VendorPrice, options.VendorMaxPrice);
            if (VendorBlocker(bait) is { } blocker) return blocker;
            if (options.BaitSource?.Invoke(bait) is { Length: > 0 } where) return where;
            var recipes = catalog.RecipesFor(bait);
            if (recipes.Count > 0) return L($"Crafted ({recipes[0].Job.Abbreviation()}) and not sold for gil; a run buys bait but doesn't craft it");
            var others = catalog.OtherSources(bait);
            return others.Count > 0 ? Reasons.NoWay(src, others, options.VendorMaxPrice) : L("Not sold by any gil vendor a run can reach");
        }

        bool VendorOk(ItemSources src) => VendorSells(src, options.VendorMaxPrice);

        // What the catalog knows of an item, without its gil vendors while none of them sells it to this character yet.
        ItemSources Sources(uint id)
        {
            var src = catalog.Sources(id);
            return VendorBlocker(id) == null ? src : src with { Flags = src.Flags & ~Obtain.Vendor };
        }

        string? VendorBlocker(uint id) => catalog.Sources(id).Has(Obtain.Vendor) ? options.VendorBlocker?.Invoke(id) : null;

        // Bait the run can't buy for gil: none of its own sold under the cap, whether crafted for the order or not.
        // A crafted one a vendor sells is bought by the fisher when it fishes (see BuysBait).
        bool CantBuyBait(PlanLine line)
            => line.Supply == Supply.Manual || line.Supply == Supply.Craft && !VendorOk(Sources(line.ItemId));

        void NeedToLearn(uint book, uint forItem)
        {
            if (!learn.TryGetValue(book, out var users)) learn[book] = users = new List<uint>();
            users.Add(forItem);
        }

        void DecideAcquire(PlanLine line, Supply? preferred = null)
        {
            line.Recipe = null;
            var src = Sources(line.ItemId);
            var vendorOk = VendorOk(src);
            line.VendorUnitPrice = src.VendorPrice;
            line.ManualReason = null;
            var tomeOk = src.Tome == 0 || options.HasTome == null || options.HasTome(src.Tome);

            if (preferred is { } way) line.Supply = way;
            else if (vendorOk && options.PreferVendor) line.Supply = Supply.Vendor;
            else if (src.Has(Obtain.Gather)) line.Supply = Supply.Gather;
            else if (src.Has(Obtain.GatherTimed)) line.Supply = Supply.GatherTimed;
            else if (src.Has(Obtain.Fish)) line.Supply = Supply.Fish;
            else if (vendorOk) line.Supply = Supply.Vendor;
            else if (src.Has(Obtain.Drop)) line.Supply = Supply.Drop;
            else if (src.Has(Obtain.Reduce) && Reduction.Sources(catalog, line.ItemId, options.FishForReduction).Count > 0) line.Supply = Supply.Reduce;
            // Last of all: bought with scrips at an exchange (earned with collectables first when short).
            else if (src.Has(Obtain.Exchange)) line.Supply = Supply.Exchange;
            else
            {
                line.Supply = Supply.Manual;
                line.ManualReason = Reasons.NoWay(src, catalog.OtherSources(line.ItemId), options.VendorMaxPrice, VendorBlocker(line.ItemId));
            }
            // Legendary nodes and some fishing holes only show up once their folklore tome is read.
            if (!tomeOk && line.Supply is Supply.GatherTimed or Supply.Fish) NeedToLearn(src.Tome, line.ItemId);
        }

        PlanTreeNode BuildTree(uint itemId, int quantity, int depth)
        {
            var line = lines[itemId];
            var node = new PlanTreeNode { ItemId = itemId, Quantity = quantity, Supply = line.Supply };
            if (line.Supply == Supply.Fish && depth < MaxTreeDepth && fishBaits.TryGetValue(itemId, out var baits))
            {
                // The bait this branch's catches use up (before anything owned is subtracted), and the stand-in
                // where it takes over.
                foreach (var (bait, perCatch) in baits)
                {
                    var amount = (int)Math.Ceiling(quantity * perCatch - 1e-9);
                    node.Children.Add(new PlanTreeNode { ItemId = bait, Quantity = amount, Supply = lines[bait].Supply });
                    if (fallback != 0 && bait != fallback && spilled.Contains(itemId) && CantBuyBait(lines[bait])
                        && node.Children.All(c => c.ItemId != fallback))
                        node.Children.Add(new PlanTreeNode { ItemId = fallback, Quantity = amount, Supply = lines[fallback].Supply });
                }
                return node;
            }
            if (line.Supply != Supply.Craft || line.Recipe == null || line.Crafts == 0 || depth >= MaxTreeDepth) return node;
            var crafts = (quantity + line.Recipe.Yield - 1) / line.Recipe.Yield;
            foreach (var ing in line.Recipe.Ingredients)
                node.Children.Add(BuildTree(ing.ItemId, crafts * ing.Amount, depth + 1));
            return node;
        }
    }

    /// <summary>A gil vendor sells the item at or under <paramref name="vendorMaxPrice"/> (0: no limit).</summary>
    public static bool VendorSells(ItemSources src, uint vendorMaxPrice)
        => src.Has(Obtain.Vendor) && (vendorMaxPrice == 0 || src.VendorPrice <= vendorMaxPrice);

    /// <summary>
    /// The run buys a bait itself, so it casts its own rather than a stand-in: the plan buys it from a gil vendor before
    /// the fishing, or it's crafted for the order and a gil vendor sells it under the cap, so the fisher buys what it
    /// casts when it gets there (crafting comes after the fishing).
    /// </summary>
    public static bool BuysBait(Plan plan, IGameCatalog catalog, uint bait, uint vendorMaxPrice)
        => plan[bait] switch
        {
            { Supply: Supply.Vendor } => true,
            { Supply: Supply.Craft } => VendorSells(catalog.Sources(bait), vendorMaxPrice),
            _ => false,
        };

    internal static (RecipeInfo? Recipe, string? Blocked) PickRecipe(IGameCatalog catalog, PlannerOptions options, uint itemId, uint recipeId = 0)
    {
        var all = catalog.RecipesFor(itemId);
        if (all.Count == 0) return (null, null);
        var usable = options.RecipeBlocker == null ? all : all.Where(r => options.RecipeBlocker(r) == null).ToList();
        if (usable.Count == 0)
        {
            var easiest = all.OrderBy(r => r.Level).ThenBy(r => r.RecipeId).First();
            return (null, options.RecipeBlocker!(easiest));
        }
        if (recipeId != 0)
        {
            var exact = usable.FirstOrDefault(r => r.RecipeId == recipeId);
            if (exact != null) return (exact, null);
        }
        // Prefer recipes that need no book the character still has to learn.
        var ready = options.MissingBook == null ? usable : usable.Where(r => options.MissingBook(r) == 0).ToList();
        var pool = ready.Count > 0 ? ready : usable;
        if (pool.Count == 1) return (pool[0], null);
        return (options.ChooseRecipe?.Invoke(pool) ?? pool.OrderBy(r => r.Level).ThenBy(r => r.RecipeId).First(), null);
    }

    private enum VisitState { Open, Done }
}
