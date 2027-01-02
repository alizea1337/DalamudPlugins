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
    public static Dictionary<uint, int> Snapshot(Configuration config, Dictionary<uint, int>? hq = null, bool lessReserved = false,
        Func<uint, bool>? collectable = null)
    {
        var settings = config.Stock;
        var counts = new Dictionary<uint, int>();
        var manager = InventoryManager.Instance();
        if (manager == null) return counts;
        if (settings.Inventory)
        {
            Add(manager, Bags, counts, hq, collectable: collectable);
            // Reserved items are in the bags: taken off the bags' part only.
            if (lessReserved) Game.Reservations.For(config).Subtract(counts, hq);
        }
        if (settings.Saddlebag) Add(manager, Saddlebags, counts, hq, collectable: collectable);
        if (settings.Retainers)
            foreach (var (id, n) in RetainerCache.Totals(config))
                counts[id] = counts.GetValueOrDefault(id) + n;
        return counts;
    }

    /// <summary>
    /// Everything owned as far as can be seen, as <see cref="Snapshot"/> counts it but whatever the stock settings: the
    /// bags and crystals, the saddlebag (with <paramref name="withSaddlebag"/>) and the retainers as last seen. A run
    /// counts what it gained from these, so moving items between them is no gain. Null when the inventory can't be read.
    /// </summary>
    /// <param name="hq">Filled with the high-quality ones in the bags and saddlebag.</param>
    /// <param name="retainers">Filled with the retainers' part (quality isn't known there).</param>
    public static Dictionary<uint, int>? Everywhere(Configuration config, Dictionary<uint, int> hq, Dictionary<uint, int> retainers, bool withSaddlebag,
        IReadOnlyCollection<ulong>? knownRetainers = null)
    {
        hq.Clear();
        retainers.Clear();
        var counts = new Dictionary<uint, int>();
        var manager = InventoryManager.Instance();
        if (manager == null) return null;
        Add(manager, Bags, counts, hq);
        if (withSaddlebag) Add(manager, Saddlebags, counts, hq);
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
        var manager = InventoryManager.Instance();
        if (manager == null) return false;
        foreach (var type in Bags)
        {
            var bag = manager->GetInventoryContainer(type);
            if (bag == null || !bag->IsLoaded) return false;
            if (verifyCollectables && type != InventoryType.Crystals &&
                !Logic.Scrips.ScripStock.CompleteBag(bag->Items != null, bag->Size, slot => bag->GetInventorySlot(slot) != null))
                return false;
        }
        return true;
    }

    /// <summary>The game has the saddlebag's contents (it can't be counted before that).</summary>
    public static bool SaddlebagLoaded()
    {
        var manager = InventoryManager.Instance();
        if (manager == null) return false;
        var container = manager->GetInventoryContainer(InventoryType.SaddleBag1);
        return container != null && container->IsLoaded;
    }

    /// <summary>What the saddlebag holds, by item (normal and high quality together).</summary>
    public static Dictionary<uint, int> InSaddlebag()
    {
        var counts = new Dictionary<uint, int>();
        var manager = InventoryManager.Instance();
        if (manager != null) Add(manager, Saddlebags, counts);
        return counts;
    }

    /// <summary>HQ stock outside the main bags that can satisfy a restock line.</summary>
    public static Dictionary<uint, int> SaddlebagHq()
    {
        var hq = new Dictionary<uint, int>();
        var manager = InventoryManager.Instance();
        if (manager != null) Add(manager, Saddlebags, new(), hq);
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
        if (InBags(hq) is not { } bags) return null;
        var own = starting?.In(bags, hq, Collectables());
        return new RecipeStock(bags, config.Stock.Inventory, config.Stock.Retainers ? RetainerCache.Totals(config) : null,
            Game.Reservations.For(config).HeldCounts(bags, hq), own, own == null ? hq : starting!.Hq, bagHq: hq);
    }

    /// <summary>Bags and saddlebag counted by the order's stock settings, without the bags' reserved items (as the planner counts them).</summary>
    /// <param name="collectable">As for <see cref="Snapshot"/>: the items whose collectable copies count.</param>
    public static Dictionary<uint, int> OnHand(Configuration config, Func<uint, bool>? collectable = null)
    {
        var counts = new Dictionary<uint, int>();
        var manager = InventoryManager.Instance();
        if (manager == null) return counts;
        var hq = new Dictionary<uint, int>();
        Add(manager, Bags, counts, hq, collectable: collectable);
        Game.Reservations.For(config).Subtract(counts, hq);
        if (config.Stock.Saddlebag) Add(manager, Saddlebags, counts, collectable: collectable);
        return counts;
    }

    /// <summary>The collectables in the bags, by item.</summary>
    private static Dictionary<uint, int> Collectables()
    {
        var counts = new Dictionary<uint, int>();
        var manager = InventoryManager.Instance();
        if (manager == null) return counts;
        foreach (var type in new[] { InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4 })
        {
            var bag = manager->GetInventoryContainer(type);
            if (bag == null || bag->Items == null) continue;
            for (var i = 0; i < bag->Size; i++)
                if (bag->GetInventorySlot(i) is var slot && slot != null && slot->ItemId != 0 && slot->IsCollectable())
                    counts[slot->GetBaseItemId()] = counts.GetValueOrDefault(slot->GetBaseItemId()) + 1;
        }
        return counts;
    }

    /// <summary>Materials available for a recipe or ordinary delivery right now, including crystals.</summary>
    public static Dictionary<uint, int>? InBags(Dictionary<uint, int>? hq = null)
    {
        hq?.Clear();
        var counts = new Dictionary<uint, int>();
        var manager = InventoryManager.Instance();
        if (manager == null) return null;
        if (Add(manager, Bags, counts, hq, ordinaryOnly: true)) return counts;
        hq?.Clear();
        return null;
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
    {
        var manager = InventoryManager.Instance();
        if (manager == null || Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(itemId)?.EquipSlotCategory.ValueNullable is not { } gear) return null;
        InventoryType? part = gear.MainHand > 0 ? InventoryType.ArmoryMainHand : gear.OffHand > 0 ? InventoryType.ArmoryOffHand
            : gear.Head > 0 ? InventoryType.ArmoryHead : gear.Body > 0 ? InventoryType.ArmoryBody : gear.Gloves > 0 ? InventoryType.ArmoryHands
            : gear.Legs > 0 ? InventoryType.ArmoryLegs : gear.Feet > 0 ? InventoryType.ArmoryFeets : gear.Ears > 0 ? InventoryType.ArmoryEar
            : gear.Neck > 0 ? InventoryType.ArmoryNeck : gear.Wrists > 0 ? InventoryType.ArmoryWrist
            : gear.FingerR > 0 || gear.FingerL > 0 ? InventoryType.ArmoryRings : null;
        if (part is not { } type) return null;
        var container = manager->GetInventoryContainer(type);
        if (container == null || !container->IsLoaded) return null;
        var free = 0;
        for (var i = 0; i < container->Size; i++)
            if (container->GetInventorySlot(i) is var slot && slot != null && slot->ItemId == 0) free++;
        return ((int)type, free);
    }

    /// <summary>Empty slots across the four main bags (for the 2-slot safety stop).</summary>
    public static int FreeSlots()
    {
        var manager = InventoryManager.Instance();
        return manager == null ? 0 : (int)manager->GetEmptySlotsInBag();
    }

    private static bool Add(InventoryManager* manager, InventoryType[] types, Dictionary<uint, int> counts, Dictionary<uint, int>? hq = null,
        bool ordinaryOnly = false, Func<uint, bool>? collectable = null)
    {
        foreach (var type in types)
        {
            var container = manager->GetInventoryContainer(type);
            if (container == null || !container->IsLoaded || container->Size <= 0)
            {
                if (ordinaryOnly) return false;
                continue;
            }
            for (var i = 0; i < container->Size; i++)
            {
                var slot = container->GetInventorySlot(i);
                if (slot == null)
                {
                    if (ordinaryOnly) return false;
                    continue;
                }
                if (ordinaryOnly && (slot->IsSymbolic || slot->IsCollectable())) continue;
                var id = slot->GetBaseItemId();
                if (id == 0) continue;
                if (collectable != null && slot->IsCollectable() && !collectable(id)) continue;
                counts[id] = counts.GetValueOrDefault(id) + (int)slot->GetQuantity();
                if (hq != null && slot->GetFlags().HasFlag(InventoryItem.ItemFlags.HighQuality))
                    hq[id] = hq.GetValueOrDefault(id) + (int)slot->GetQuantity();
            }
        }
        return true;
    }
}
