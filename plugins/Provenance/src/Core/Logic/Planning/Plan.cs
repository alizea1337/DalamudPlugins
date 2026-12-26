using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Catalog;

namespace Provenance.Core.Logic.Planning;

/// <summary>How the plan gets an item.</summary>
public enum Supply
{
    Craft,
    Gather,
    GatherTimed,
    Fish,
    Vendor,
    Drop,
    /// <summary>No automated source: the user has to provide it before the order can start.</summary>
    Manual,
    /// <summary>A master book or folklore tome to read before anything else (needed by a recipe or a node).</summary>
    Learn,
    /// <summary>Aetherial reduction: gathered as a collectable (see <see cref="Catalog.IGameCatalog.ReducedFrom"/>), then reduced.</summary>
    Reduce,
    /// <summary>Bought at a scrip exchange with scrips (earned with collectables first when short).</summary>
    Exchange,
}

public sealed record PlannerOptions
{
    /// <summary>
    /// Count order items already in the bags against the order. Off: the order always crafts or gathers
    /// its full amount on top of what is owned. Materials always count what's owned.
    /// </summary>
    public bool CountOwnedTargets { get; init; }

    /// <summary>
    /// With <see cref="CountOwnedTargets"/> off, during a run that planned again mid-way (a setting changed while it
    /// was paused): how many of an order item this run gained in the bags, all of them or (true) only the high-quality
    /// ones (<see cref="StockGains.Of"/>). That many count against the order, at most what the stock settings count as
    /// owned, so planning again doesn't start the order over. Null: none counts, the order is made in full.
    /// </summary>
    public System.Func<uint, bool, int>? TargetGained { get; init; }

    /// <summary>Character resuming their saved timed-node order; zero for a separate activity.</summary>
    public ulong TimedGatheringCharacter { get; init; }

    /// <summary>How much stock qualifies towards a finished target. Other stock can still go into a recipe.</summary>
    public System.Func<uint, int>? OwnedForTarget { get; init; }

    /// <summary>
    /// Items from aetherial reduction may come from fished collectables too (and those fish bring their bait). Off:
    /// only gathered ones count, and an item only reduced from fish is got by hand.
    /// </summary>
    public bool FishForReduction { get; init; } = false;

    /// <summary>
    /// Bait a run can buy at a scrip exchange: the scrips are at hand, or it can earn them. Such bait is planned as an
    /// exchange purchase (the scrip budget then counts it). Null: bait is only bought for gil.
    /// </summary>
    public System.Func<uint, bool>? ScripBait { get; init; }

    /// <summary>
    /// How many of an item are owned in high quality. Lines made in high quality (<see cref="PlanLine.Hq"/>)
    /// count only these; null counts every one owned, whatever its quality.
    /// </summary>
    public System.Func<uint, int>? HqOwned { get; init; }

    /// <summary>Buy from a gil vendor even when the item can be gathered or fished.</summary>
    public bool PreferVendor { get; init; } = true;

    /// <summary>Highest gil per unit the run may pay a vendor. 0 means no limit.</summary>
    public uint VendorMaxPrice { get; init; }

    /// <summary>
    /// Why no gil vendor sells an item to this character yet (by item id: a quest or an achievement they all ask for), or
    /// null when one does. Such an item is got another way; without one, this is the reason shown. Null: assume one does.
    /// </summary>
    public System.Func<uint, string?>? VendorBlocker { get; init; }

    /// <summary>
    /// The character's level on a crafter job, so an HQ recipe far below it takes NQ materials
    /// (<see cref="HqMaterials.NqSuffice"/>). Null: every crafted part under an HQ item is made HQ.
    /// </summary>
    public System.Func<Job, int>? CrafterLevel { get; init; }

    /// <summary>Picks among several usable recipes for the same item. Defaults to the lowest-level one.</summary>
    public System.Func<IReadOnlyList<RecipeInfo>, RecipeInfo?>? ChooseRecipe { get; init; }

    /// <summary>Why the character can't use a recipe (level, job), or null when it can.</summary>
    public System.Func<RecipeInfo, string?>? RecipeBlocker { get; init; }

    /// <summary>Item id of the master book a recipe needs that the character hasn't learned, or 0.</summary>
    public System.Func<RecipeInfo, uint>? MissingBook { get; init; }

    /// <summary>Whether the character has read a folklore tome (by the tome's item id). Null: assume yes.</summary>
    public System.Func<uint, bool>? HasTome { get; init; }

    /// <summary>
    /// Whether a monster that drops the item has a known spawn a run can hunt at (by item id); retainer ventures make
    /// items drops too, with nowhere to hunt. Only an order line's "prefer hunting" asks. Null: assume yes.
    /// </summary>
    public System.Func<uint, bool>? KnownSpawn { get; init; }

    /// <summary>How a run could buy a book or tome (by item id) at an exchange; null when no exchange sells it.</summary>
    public System.Func<uint, BookPurchase?>? BuyBook { get; init; }

    /// <summary>
    /// How a run could buy an item sold at a scrip exchange (by item id and how many are still missing); null when
    /// no exchange sells it. Asked for <see cref="Supply.Exchange"/> lines only.
    /// </summary>
    public System.Func<uint, int, BookPurchase?>? BuyExchange { get; init; }

    /// <summary>
    /// For a run with a scrip budget of its own: what it can pay for or earn it buys, whatever this plan's scrips go to
    /// (<paramref name="can"/>: by item id and how many). Anything else keeps its reason.
    /// </summary>
    /// <param name="spokenFor">The reason for what this plan would buy and the run can't.</param>
    public PlannerOptions WithOwnScrips(System.Func<uint, int, bool> can, string spokenFor = "")
    {
        BookPurchase? Own(BookPurchase? purchase, uint itemId, int amount)
            => purchase == null || purchase.CanBuy == can(itemId, amount) ? purchase
                : purchase.CanBuy ? new(false, spokenFor) : purchase with { CanBuy = true };
        var (book, exchange) = (BuyBook, BuyExchange);
        return this with
        {
            BuyBook = book == null ? null : id => Own(book(id), id, 1),
            BuyExchange = exchange == null ? null : (id, amount) => Own(exchange(id, amount), id, amount),
        };
    }

    /// <summary>
    /// For an item put on the order: null when it isn't a master book or folklore tome, otherwise whether the
    /// character has learned it. An ordered book is learned (bought first when needed), never made or gathered;
    /// one already learned needs nothing. Null: books on the order are planned like any other item.
    /// </summary>
    public System.Func<uint, bool?>? BookLearned { get; init; }

    /// <summary>
    /// The bait a fish uses up per catch, by fish item id: its own bait (for a mooched fish, the tackle the
    /// chain starts with) and the bait of the fish caught first for Fisher's Intuition. Null or empty: no
    /// bait (spearfishing, or nothing known). Bait becomes plan lines under the fish (never crafted).
    /// </summary>
    public System.Func<uint, IReadOnlyList<(uint Bait, double PerCatch)>>? FishBaits { get; init; }

    /// <summary>
    /// Bait bought on top of the estimate, per kind of bait the run buys from a vendor. Bait it can't buy only
    /// needs the estimate in the bags.
    /// </summary>
    public int SpareBait { get; init; }

    /// <summary>
    /// Bait planned instead when a fish's own bait can't be bought from a gil vendor under the price cap and
    /// the bags don't hold enough (Versatile Lure). 0: no stand-in, the missing bait is for the player to get.
    /// </summary>
    public uint FallbackBait { get; init; }

    /// <summary>
    /// How many of a bait the run can cast with (the main bags; bait in the saddlebag can't be used).
    /// Null: bait counts like any owned item.
    /// </summary>
    public System.Func<uint, int>? BaitOnHand { get; init; }

    /// <summary>
    /// How many of a master book or folklore tome the run can read: the main bags and what a retainer visit brings, not
    /// the saddlebag (nothing takes it out of there). Null: books count like any owned item.
    /// </summary>
    public System.Func<uint, int>? BookOnHand { get; init; }

    /// <summary>
    /// Where the player can get a bait that no gil vendor sells ("Sold for 2 White Gatherers' Scrips by the
    /// scrip exchange in Solution Nine"), for the plan's reason. Null or null result: the plan says it
    /// in general terms (crafted, or not sold for gil).
    /// </summary>
    public System.Func<uint, string?>? BaitSource { get; init; }
}

/// <summary>A book, tome or material sold at a scrip or token exchange.</summary>
/// <param name="CanBuy">The run can buy it: the scrips are at hand or it earns them, and it can reach the exchange.</param>
/// <param name="Text">"300 Purple Crafters' Scrips at the scrip exchange in Solution Nine", or why it can't be bought.</param>
public sealed record BookPurchase(bool CanBuy, string Text);

/// <summary>Everything the plan knows about one item, summed over the whole order.</summary>
public sealed class PlanLine
{
    public uint ItemId { get; init; }
    public Supply Supply { get; internal set; }
    public RecipeInfo? Recipe { get; internal set; }
    public bool IsTarget { get; internal set; }

    /// <summary>The way the order asked this item to be got (see <see cref="Orders.SourcePreference"/>); automatic for most.</summary>
    public Orders.SourcePreference Preference { get; internal set; }
    /// <summary>A short note when <see cref="Preference"/> could not be followed and the plan chose by itself; else null.</summary>
    public string? PreferenceNote { get; internal set; }
    /// <summary>Why <see cref="Preference"/> was not possible (the part after "not possible: "), for the ways-to-get-it list.</summary>
    public string? PreferenceWhyNot { get; internal set; }

    /// <summary>
    /// Made in high quality: an order item marked HQ, or a crafted material below one (HQ ingredients start a
    /// craft with quality, which a hard recipe often needs to reach HQ at all), unless the recipe above it takes NQ
    /// materials (<see cref="HqFromNqMaterials"/>). Counts only HQ stock when the planner is told it
    /// (<see cref="PlannerOptions.HqOwned"/>).
    /// </summary>
    public bool Hq { get; internal set; }

    /// <summary>Made HQ from NQ crafted materials: its crafter is far enough above the recipe (<see cref="HqMaterials.NqSuffice"/>).</summary>
    public bool HqFromNqMaterials { get; internal set; }

    /// <summary>HQ items to keep for the order itself, excluding demand as a material.</summary>
    public int HqTarget { get; internal set; }
    /// <summary>How many syntheses must come out HQ after eligible stock and recipe yield.</summary>
    public int RequiredHqCrafts { get; internal set; }
    internal int? ExtraHq { get; set; }

    /// <summary>Freeze this count when the queue starts. A Make More line must leave a net gain.</summary>
    /// <param name="elsewhere">In the saddlebag, worn or in the Armoury Chest: they are the ordered ones, and leave the bags' for recipes.</param>
    public int HqToKeepInBags(int inBags, int elsewhere)
        => ExtraHq is { } extra ? inBags + extra : Math.Max(0, HqTarget - elsewhere);

    /// <summary>Total amount the order consumes or delivers.</summary>
    public int Needed { get; internal set; }
    /// <summary>Taken from items already owned.</summary>
    public int FromStock { get; internal set; }
    /// <summary>The bait count came directly from the bags. No part of it is a retainer withdrawal.</summary>
    internal bool FromBagsOnly { get; set; }
    /// <summary>Amount already gathered for this timed order, including any of it reserved for recipes.</summary>
    public int TimedProgress { get; internal set; }
    public int Covered => Math.Max(FromStock, TimedProgress);
    /// <summary>Still to craft or acquire.</summary>
    public int Remaining => Needed - Covered;

    /// <summary>Synthesis count (craft lines only).</summary>
    public int Crafts { get; internal set; }
    /// <summary>Items those crafts yield (can exceed what is needed when a recipe makes several).</summary>
    public int Produced => Recipe == null ? 0 : Crafts * Recipe.Yield;

    public uint VendorUnitPrice { get; internal set; }
    /// <summary>Why the run can't get it (Manual and Learn lines), or the bait part of it (<see cref="MissingBait"/>).</summary>
    public string? ManualReason { get; internal set; }

    /// <summary>For books and tomes to learn: the items that need it. For bait: the fish it is cast for.</summary>
    public IReadOnlyList<uint> NeededFor { get; internal set; } = System.Array.Empty<uint>();

    /// <summary>
    /// For a bait the run only crafts after the fishing (it's on the order or in a recipe) and no gil vendor sells
    /// under the price cap: casts that neither the bags nor a stand-in bait cover. Above 0 the bait is missing
    /// (<see cref="Plan.Missing"/>); the crafted amount stays in <see cref="Needed"/>.
    /// </summary>
    public int MissingBait { get; internal set; }

    /// <summary>For books and tomes not in the bags, and items from a scrip exchange: where the run can buy it, if anywhere.</summary>
    public BookPurchase? Purchase { get; internal set; }

    /// <summary>A book the run buys before reading it, or an item it buys at a scrip exchange.</summary>
    public bool WillBuy => Supply is Supply.Learn or Supply.Exchange && Remaining > 0 && Purchase is { CanBuy: true };
}

/// <summary>A node of the display tree: one target and the materials under it.</summary>
public sealed class PlanTreeNode
{
    public uint ItemId { get; init; }
    /// <summary>Amount this branch alone uses, before anything owned is subtracted.</summary>
    public int Quantity { get; init; }
    public Supply Supply { get; init; }
    public List<PlanTreeNode> Children { get; } = new();
}

public sealed class Plan
{
    public static readonly Plan Empty = new(new Dictionary<uint, PlanLine>(), new List<PlanLine>(), new List<PlanTreeNode>());

    private readonly Dictionary<uint, PlanLine> lines;

    internal Plan(Dictionary<uint, PlanLine> lines, List<PlanLine> craftSteps, List<PlanTreeNode> tree)
    {
        this.lines = lines;
        CraftSteps = craftSteps;
        Tree = tree;
        Missing = lines.Values.Where(l => (l.Supply is Supply.Manual or Supply.Learn or Supply.Exchange && l.Remaining > 0 && !l.WillBuy) || l.MissingBait > 0).ToList();
        Learn = lines.Values.Where(l => l.Supply == Supply.Learn).ToList();
        VendorGil = lines.Values.Where(l => l.Supply == Supply.Vendor).Sum(l => (long)l.Remaining * l.VendorUnitPrice);
    }

    public IReadOnlyCollection<PlanLine> Lines => lines.Values;

    /// <summary>Recipes in the order they must run: every ingredient's recipe comes before the recipes that use it.</summary>
    public IReadOnlyList<PlanLine> CraftSteps { get; }

    public IReadOnlyList<PlanTreeNode> Tree { get; }

    /// <summary>
    /// Items the run cannot get by itself (including books not in the bags, and bait it only crafts after the
    /// fishing). Non-empty blocks the start.
    /// </summary>
    public IReadOnlyList<PlanLine> Missing { get; }

    /// <summary>Master books and folklore tomes to read before anything else.</summary>
    public IReadOnlyList<PlanLine> Learn { get; }

    public long VendorGil { get; }

    public bool CanStart => lines.Count > 0 && Missing.Count == 0;

    /// <summary>Ordered items whose recipe tree uses this item (or that are the item), in order.</summary>
    public IReadOnlyList<uint> TargetsNeeding(uint itemId)
    {
        var result = new List<uint>();
        foreach (var root in Tree)
            if (Uses(root) && !result.Contains(root.ItemId)) result.Add(root.ItemId);
        return result;

        bool Uses(PlanTreeNode node) => node.ItemId == itemId || node.Children.Any(Uses);
    }

    public PlanLine? this[uint itemId] => lines.GetValueOrDefault(itemId);

    /// <summary>The plan wants the item for a recipe or the order itself: not bait, and nothing it no longer knows.</summary>
    public bool BuysAsMaterial(uint itemId) => this[itemId] is { NeededFor.Count: 0 };

    public int Count(Supply supply) => lines.Values.Count(l => l.Supply == supply && l.Remaining > 0);
}
