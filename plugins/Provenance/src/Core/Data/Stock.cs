using System;
using System.Collections.Generic;
using FFXIVClientStructs.FFXIV.Client.Game;
using Provenance.Core.Game;
using Provenance.Core.Logic.Inventory;
using Provenance.Core.Logic.Planning;

namespace Provenance.Core.Data;

/// <summary>Counts owned items (NQ and HQ together, and the HQ ones apart) in the bags the user allows. Main thread only.</summary>
internal static unsafe class Stock
{
    private static readonly InventoryType[] Bags =
    {
        InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4,
        InventoryType.Crystals,
    };

    private static readonly InventoryType[] GearBags =
    {
        InventoryType.EquippedItems, InventoryType.ArmoryMainHand, InventoryType.ArmoryOffHand, InventoryType.ArmoryHead, InventoryType.ArmoryBody,
        InventoryType.ArmoryHands, InventoryType.ArmoryLegs, InventoryType.ArmoryFeets, InventoryType.ArmoryEar, InventoryType.ArmoryNeck,
        InventoryType.ArmoryWrist, InventoryType.ArmoryRings,
    };

    private static readonly InventoryType[] Saddlebags =
    {
        InventoryType.SaddleBag1, InventoryType.SaddleBag2,
        InventoryType.PremiumSaddleBag1, InventoryType.PremiumSaddleBag2,
    };

    /// <param name="hq">When given, filled with the high-quality ones in the bags and saddlebag (retainers aren't told apart).</param>
    /// <param name="lessReserved">Leave out the items reserved for an activity (the planner's view; <see cref="Game.Reservations"/>).</param>
    /// <param name="collectable">When given, a collectable copy counts only for the items it says yes to (an order that wants
    /// collectables); a synthesis can't use one as a material. Null: every copy counts.</param>
    /// <param name="stashed">The saddlebag share of these same counts. Books there cannot be read in place.</param>
    public static Dictionary<uint, int>? Snapshot(Configuration config, Dictionary<uint, int>? hq = null, bool lessReserved = false,
        Func<uint, bool>? collectable = null, Dictionary<uint, int>? stashed = null)
    {
        var settings = config.Stock;
        var counts = new Dictionary<uint, int>();
        hq?.Clear();
        stashed?.Clear();
        var manager = BagReader.Manager;
        if (manager == null) return null;
        if (settings.Inventory)
        {
            if (!Add(manager, Bags, counts, hq, collectable: collectable)) return null;
            // Reserved items are in the bags: taken off the bags' part only.
            if (lessReserved) Game.Reservations.For(config).Subtract(counts, hq);
        }
        if (settings.Saddlebag && !AddSaddlebag(manager, stashed ?? counts, hq, collectable))
        {
            stashed?.Clear();
            return null;
        }
        if (stashed != null)
            foreach (var (id, n) in stashed) counts[id] = counts.GetValueOrDefault(id) + n;
        if (settings.Retainers)
            foreach (var (id, n) in RetainerCache.Totals(config))
                counts[id] = counts.GetValueOrDefault(id) + n;
        return counts;
    }

    /// <summary>
    /// Everything owned as far as can be seen, as <see cref="Snapshot"/> counts it but whatever the stock settings: the
    /// bags and crystals, the first <paramref name="pages"/> saddlebag pages and the retainers as last seen. A run
    /// counts what it gained from these, so moving items between them is no gain. Null when the inventory can't be read.
    /// </summary>
    /// <param name="hq">Filled with the high-quality ones in the bags and saddlebag.</param>
    /// <param name="retainers">Filled with the retainers' part (quality isn't known there).</param>
    public static Dictionary<uint, int>? Everywhere(Configuration config, Dictionary<uint, int> hq, Dictionary<uint, int> retainers, int pages,
        IReadOnlyCollection<ulong>? knownRetainers = null)
    {
        hq.Clear();
        retainers.Clear();
        var counts = new Dictionary<uint, int>();
        var manager = BagReader.Manager;
        if (manager == null || !Add(manager, Bags, counts, hq)) return null;
        if (pages != 0 && !Add(manager, Saddlebags.AsSpan(0, pages), counts, hq)) return null;
        foreach (var (id, n) in RetainerCache.Totals(config, knownRetainers, skippedToo: true))
        {
            counts[id] = counts.GetValueOrDefault(id) + n;
            retainers[id] = n;
        }
        return counts;
    }

    /// <summary>
    /// Gear in the Armoury Chest and worn, by item: all copies under false, the high-quality ones also under true. Both together, so a
    /// change of job is no gain.
    /// </summary>
    public static Dictionary<(uint Item, bool Hq), int> Gear()
    {
        var counts = new Dictionary<(uint, bool), int>();
        var manager = InventoryManager.Instance();
        if (manager == null) return counts;
        foreach (var type in GearBags)
        {
            var bag = manager->GetInventoryContainer(type);
            if (bag == null || !bag->IsLoaded || bag->Items == null) continue;
            for (var i = 0; i < bag->Size; i++)
            {
                var slot = bag->Items + i;
                if (slot->ItemId == 0) continue;
                counts[(slot->ItemId, false)] = counts.GetValueOrDefault((slot->ItemId, false)) + 1;
                if ((slot->Flags & InventoryItem.ItemFlags.HighQuality) != 0)
                    counts[(slot->ItemId, true)] = counts.GetValueOrDefault((slot->ItemId, true)) + 1;
            }
        }
        return counts;
    }

    public static bool CurrencyReady()
    {
        var manager = InventoryManager.Instance();
        if (manager == null) return false;
        var currency = manager->GetInventoryContainer(InventoryType.Currency);
        return currency != null && currency->IsLoaded && currency->Items != null && currency->Size > 0;
    }

    /// <summary>Missing containers during a login or transfer must not look like empty bags.</summary>
    public static bool BagsReady() => BagsReady(verifyCollectables: false);

    public static bool BagsReady(bool verifyCollectables)
    {
        var manager = BagReader.Manager;
        if (manager == null) return false;
        foreach (var type in Bags)
        {
            var bag = manager->GetInventoryContainer(type);
            if (!BagReader.Ready(bag, type)) return false;
            if (verifyCollectables && type != InventoryType.Crystals &&
                !Logic.Scrips.ScripStock.CompleteBag(bag->Items != null, bag->Size, slot => BagReader.Slot(bag, type, slot) != null))
                return false;
        }
        return true;
    }

    /// <summary>Check again on the dispatch frame. A drag can start after the planner's last poll.</summary>
    public static bool ReadyForDispatch(bool countSaddlebag, int? requiredPages)
    {
        if (!BagsReady(verifyCollectables: true)) return false;
        if (!countSaddlebag && !requiredPages.HasValue) return true;
        var manager = BagReader.Manager;
        if (manager == null || SaddlebagPages(manager) is not { } loaded) return false;
        if (requiredPages.HasValue && requiredPages != loaded) return false;
        for (var i = 0; i < loaded; i++)
        {
            var type = Saddlebags[i];
            var page = manager->GetInventoryContainer(type);
            if (!BagReader.Page(page, type).Complete(slot => BagReader.Slot(page, type, slot) != null)) return false;
        }
        return true;
    }

    /// <summary>Of everything <see cref="ReadyForDispatch"/> needs, the saddlebag is what is missing.</summary>
    public static bool MissesSaddlebag(bool countSaddlebag, int? requiredPages)
    {
        var manager = BagReader.Manager;
        return manager != null && BagPage.MissesSaddlebag(BagsReady(verifyCollectables: true), countSaddlebag, requiredPages, SaddlebagPages(manager));
    }

    /// <summary>Zero before loading, null while the pages disagree. An unreadable baseline cannot measure gains.</summary>
    public static int? PagesForRun(bool? included, bool? premium)
    {
        var manager = BagReader.Manager;
        if (manager == null || SaddlebagPages(manager) is not { } loaded) return null;
        // Wait for newly loaded pairs to enter the baseline before crediting any gain.
        return BagPage.Compare(loaded, included, premium).Comparable;
    }

    public static SaddlebagAddition? AdditionalPages(bool included, bool? premium)
    {
        if (included && premium != false) return null; // Already complete, or a legacy checkpoint awaiting resume.
        var manager = BagReader.Manager;
        if (manager == null || SaddlebagPages(manager) is not { } loaded ||
            BagPage.Compare(loaded, included, premium).AdditionalFrom is not { } previous) return null;
        var all = new Dictionary<uint, int>();
        var hq = new Dictionary<uint, int>();
        return Add(manager, Saddlebags.AsSpan(previous, loaded - previous), all, hq)
            ? new SaddlebagAddition(loaded, all, hq) : null;
    }

    /// <summary>Known copies outside the main bags and gear. For identifying new equipment,
    /// even a retainer left out of planning is evidence that the player may own another piece.</summary>
    public static int? StoredCopies(Configuration config, uint item, int expectedPages)
    {
        var manager = BagReader.Manager;
        // A whole pair can disappear at once during a reload, and the player can open the saddlebag meanwhile.
        if (manager == null || !BagPage.KnownStorage(SaddlebagPages(manager), expectedPages)) return null;
        var count = 0;
        for (var i = 0; i < expectedPages; i++)
        {
            var type = Saddlebags[i];
            var page = manager->GetInventoryContainer(type);
            if (!BagReader.Ready(page, type)) return null;
            for (var j = 0; j < page->Size; j++)
            {
                var slot = BagReader.Slot(page, type, j);
                if (slot == null) return null;
                if (slot->ItemId == item) count += slot->Quantity;
            }
        }
        if (RetainerCache.For(config, Services.PlayerState.ContentId) is { } known)
            foreach (var stock in known.Values) count += stock.Items.GetValueOrDefault(item);
        return count;
    }

    private static int? SaddlebagPages(InventoryManager* manager)
    {
        BagPage Page(InventoryType type) => BagReader.Page(manager->GetInventoryContainer(type), type);
        return BagPage.SaddlebagPages(Page(Saddlebags[0]), Page(Saddlebags[1]), Page(Saddlebags[2]), Page(Saddlebags[3]));
    }

    private static bool AddSaddlebag(InventoryManager* manager, Dictionary<uint, int> counts, Dictionary<uint, int>? hq,
        Func<uint, bool>? collectable = null)
    {
        if (SaddlebagPages(manager) is { } pages)
            return Add(manager, Saddlebags.AsSpan(0, pages), counts, hq, collectable: collectable);
        hq?.Clear();
        return false;
    }

    /// <summary>HQ stock outside the main bags that can satisfy a restock line.</summary>
    public static Dictionary<uint, int> SaddlebagHq()
    {
        var hq = new Dictionary<uint, int>();
        var manager = BagReader.Manager;
        // With no complete reading, keep ordered HQ copies in the main bags.
        if (manager != null) AddSaddlebag(manager, new(), hq);
        return hq;
    }

    public static int StackLimit(uint id)
        => Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(id) is { IsCollectable: false } row ? (int)row.StackSize : 0;

    public static BagSpace Space(int free, int reserve) => new(free, reserve, StackLimit, GameState.EquipmentOnlyInBags);

    /// <summary>A Crafting Log batch can fetch from retainers, but has no saddlebag withdrawal step. Reserved items are left out.</summary>
    /// <param name="starting">The expedition's starting bags, for its batches; null: with inventory counting off, nothing in the bags counts.</param>
    public static RecipeStock? ForRecipes(Configuration config, StartingBags? starting = null)
    {
        var hq = new Dictionary<uint, int>();
        // Each quality is held only from the copies of that quality in the bags.
        var collectables = starting == null ? null : new Dictionary<uint, int>();
        if (InBags(hq, collectables) is not { } bags) return null;
        var own = starting?.In(bags, hq, collectables);
        return new RecipeStock(bags, config.Stock.Inventory, config.Stock.Retainers ? RetainerCache.Totals(config) : null,
            Game.Reservations.For(config).HeldCounts(bags, hq), own, own == null ? hq : starting!.Hq, bagsHq: hq);
    }

    /// <summary>Bags and saddlebag counted by the order's stock settings, without the bags' reserved items (as the planner counts them).</summary>
    /// <param name="collectable">As for <see cref="Snapshot"/>: the items whose collectable copies count.</param>
    public static Dictionary<uint, int>? OnHand(Configuration config, Func<uint, bool>? collectable = null)
    {
        var counts = new Dictionary<uint, int>();
        var manager = BagReader.Manager;
        var hq = new Dictionary<uint, int>();
        if (manager == null || !Add(manager, Bags, counts, hq, collectable: collectable)) return null;
        Game.Reservations.For(config).Subtract(counts, hq);
        if (config.Stock.Saddlebag && !AddSaddlebag(manager, counts, null, collectable)) return null;
        return counts;
    }

    /// <summary>Materials available for a recipe or ordinary delivery right now, including crystals.</summary>
    public static Dictionary<uint, int>? InBags(Dictionary<uint, int>? hq = null, Dictionary<uint, int>? collectables = null)
    {
        hq?.Clear();
        collectables?.Clear();
        var counts = new Dictionary<uint, int>();
        var manager = BagReader.Manager;
        return manager != null && Add(manager, Bags, counts, hq, ordinaryOnly: true, collectables: collectables) ? counts : null;
    }

    /// <summary>
    /// <see cref="InBags"/> without the items reserved for an activity (<see cref="Game.Reservations"/>): what a craft or
    /// a hand-in may plan with. Null while the bags are loading.
    /// </summary>
    public static Dictionary<uint, int>? InBagsLessReserved(Configuration config, Dictionary<uint, int>? hq = null, string? except = null)
    {
        if (InBags(hq) is not { } bags) return null;
        Game.Reservations.For(config).Subtract(bags, hq, except);
        return bags;
    }

    /// <summary>The part of the Armoury Chest this piece of gear goes to and the free places there; null for anything else, or while it can't be read.</summary>
    public static (int Part, int Free)? ArmouryRoom(uint itemId)
        => ArmourySlots(itemId) is { } section ? ((int)section.Part, System.Numerics.BitOperations.PopCount(section.Empty)) : null;

    /// <summary>One bit per empty slot, to identify new gear after a purchase without retaining pointers.</summary>
    public static (InventoryType Part, ulong Empty)? ArmourySlots(uint itemId)
    {
        var manager = BagReader.Manager;
        if (manager == null || Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(itemId)?.EquipSlotCategory.ValueNullable is not { } gear) return null;
        InventoryType? part = gear.MainHand > 0 ? InventoryType.ArmoryMainHand : gear.OffHand > 0 ? InventoryType.ArmoryOffHand
            : gear.Head > 0 ? InventoryType.ArmoryHead : gear.Body > 0 ? InventoryType.ArmoryBody : gear.Gloves > 0 ? InventoryType.ArmoryHands
            : gear.Legs > 0 ? InventoryType.ArmoryLegs : gear.Feet > 0 ? InventoryType.ArmoryFeets : gear.Ears > 0 ? InventoryType.ArmoryEar
            : gear.Neck > 0 ? InventoryType.ArmoryNeck : gear.Wrists > 0 ? InventoryType.ArmoryWrist
            : gear.FingerR > 0 || gear.FingerL > 0 ? InventoryType.ArmoryRings : null;
        if (part is not { } type) return null;
        var container = manager->GetInventoryContainer(type);
        if (!BagReader.Ready(container, type)) return null;
        ulong empty = 0;
        for (var i = 0; i < container->Size; i++)
        {
            var slot = BagReader.ArmourySlot(container, type, i);
            if (slot == null) return null;
            if (slot->ItemId == 0) empty |= 1UL << i;
        }
        return (type, empty);
    }

    /// <summary>Empty slots across the four main bags (for the 2-slot safety stop).</summary>
    public static int FreeSlots()
    {
        var manager = InventoryManager.Instance();
        return manager == null ? 0 : (int)manager->GetEmptySlotsInBag();
    }

    private static bool Add(InventoryManager* manager, ReadOnlySpan<InventoryType> types, Dictionary<uint, int> counts, Dictionary<uint, int>? hq = null,
        bool ordinaryOnly = false, Func<uint, bool>? collectable = null, Dictionary<uint, int>? collectables = null)
    {
        foreach (var type in types)
        {
            var container = manager->GetInventoryContainer(type);
            if (!BagReader.Ready(container, type)) return Incomplete();
            for (var i = 0; i < container->Size; i++)
            {
                var slot = BagReader.Slot(container, type, i);
                if (slot == null) return Incomplete();
                var id = slot->ItemId;
                if (id == 0 || slot->Quantity == 0) continue;
                if ((slot->Flags & InventoryItem.ItemFlags.Collectable) != 0)
                {
                    if (collectables != null) collectables[id] = collectables.GetValueOrDefault(id) + 1;
                    if (ordinaryOnly || collectable?.Invoke(id) == false) continue;
                }
                counts[id] = counts.GetValueOrDefault(id) + slot->Quantity;
                if (hq != null && (slot->Flags & InventoryItem.ItemFlags.HighQuality) != 0)
                    hq[id] = hq.GetValueOrDefault(id) + slot->Quantity;
            }
        }
        return true;

        bool Incomplete()
        {
            hq?.Clear();
            collectables?.Clear();
            return false;
        }
    }
}
