using System;
using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using Lumina.Excel.Sheets;
using Provenance.Core.Game;
using Provenance.Core.Game.Quests;
using Provenance.Core.Logic.Inventory;
using Provenance.Modules.Relics.Data;
using Provenance.Modules.Relics.Logic;

namespace Provenance.Modules.Relics.Game;

/// <summary>One read on the framework thread. Only the resulting class progress reaches the page.</summary>
internal static unsafe class RelicReader
{
    private static readonly InventoryType[] Containers =
    [
        InventoryType.EquippedItems, InventoryType.ArmoryMainHand,
        InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4,
        InventoryType.Crystals,
    ];

    private static readonly InventoryType[] Storage =
    [
        InventoryType.SaddleBag1, InventoryType.SaddleBag2, InventoryType.PremiumSaddleBag1, InventoryType.PremiumSaddleBag2,
        InventoryType.RetainerPage1, InventoryType.RetainerPage2, InventoryType.RetainerPage3, InventoryType.RetainerPage4,
        InventoryType.RetainerPage5, InventoryType.RetainerPage6, InventoryType.RetainerPage7, InventoryType.RetainerEquippedItems,
    ];

    public static RelicSnapshot? Read(RelicCatalogue catalogue, IReadOnlyList<uint> ticked, ItemReservations reservations,
        out RelicStock stock, RelicRunState? run = null, bool produce = false,
        Func<RelicStatus, long, RelicStatus>? checkProduction = null, int scripLimit = 0,
        IReadOnlyDictionary<uint, int>? completedStages = null)
    {
        stock = new(false, [], reservations);
        var journal = QuestManager.Instance();
        if (journal == null) return null;

        var completed = new HashSet<uint>();
        var accepted = new Dictionary<uint, uint>();
        foreach (var id in catalogue.Quests.Keys)
        {
            if (!RelicProgress.SplendorousQuests.Contains(id) && QuestManager.IsQuestComplete(id)) completed.Add(id);
            if (QuestSteps.Accepted(id)) accepted[id] = QuestSteps.AcceptJob(id);
        }

        var held = new Dictionary<uint, int>();
        var collectables = new List<RatedItem>();
        var balances = new Dictionary<uint, int>();
        var inventory = InventoryManager.Instance();
        var slots = new List<RelicSlot>();
        var sets = RaptureGearsetModule.Instance();
        var gearsets = new List<RelicGearset>();
        if (sets != null)
            for (var i = 0; i < sets->Entries.Length; ++i)
            {
                ref var set = ref sets->Entries[i];
                if ((set.Flags & RaptureGearsetModule.GearsetFlag.Exists) != 0)
                    gearsets.Add(new(i, set.ClassJob, set.Items[0].ItemId));
            }
        var loaded = inventory != null && sets != null && sets->CharacterContentId == Services.PlayerState.ContentId
            && ReadStock(inventory, sets, slots, held, collectables, produce || run?.Materials.Count > 0);
        stock = new(loaded, slots, reservations) { Gearsets = gearsets, GearsetUpdatesAvailable = RelicWindows.CanUpdateGearsets };
        if (loaded && Loaded(inventory->GetInventoryContainer(InventoryType.Currency)))
            foreach (var currency in catalogue.Lines.Values.Select(l => l.Base.Currency).Distinct())
                balances[currency] = GameState.CurrencyCount(currency);

        // A stored base rules out the coffer and purchases but cannot be used for a hand-in or a receipt.
        var lines = catalogue.CurrentLines(ticked, scripLimit > 0 && loaded
            && ticked.Any(job => catalogue.Lines.TryGetValue(job, out var line) && !held.ContainsKey(line.Base.Item)
                && (completedStages?.GetValueOrDefault(job) ?? 0) == 0)).ToArray();
        var bases = RelicProgress.BasesToCheck(lines, run);
        var storedBases = new HashSet<uint>();
        if (loaded)
            foreach (var item in bases)
                if (!held.ContainsKey(item) && InStorage(inventory, item)) storedBases.Add(item);

        // Reservations limit what can be spent, but mustn't make an existing coffer or base look absent.
        foreach (var item in reservations.HeldItems(RelicExchange.Owner))
            if (item != catalogue.Coffer && held.ContainsKey(item) && !bases.Contains(item))
                held[item] = stock.FreeInBags(item);
        collectables.RemoveAll(s => reservations.HeldCollectables(s.Item, RelicExchange.Owner) > 0);
        var reading = new RelicReading(completed, accepted, held, collectables, loaded, balances, storedBases, completedStages);
        var onHand = stock;
        return RelicProgress.Snapshot(lines, catalogue.Coffer, reading, Prepare, run);

        RelicStatus Prepare(uint job, RelicStatus status)
        {
            var saved = run?.Job == job && status.Next?.Stage.Quest == run.Quest ? run : null;
            var planned = status.WithClass(GameState.JobLevel(job), GameState.CurrentJob == job || GameState.BestGearset(job) >= 0)
                .WithPlan(job, onHand, catalogue.Coffer, saved, produce, scripLimit, run?.ScripSpent ?? 0);
            return checkProduction?.Invoke(planned, run?.GilSpent ?? 0) ?? planned;
        }
    }

    private static bool Loaded(InventoryContainer* container)
        => container != null && container->IsLoaded && container->Items != null && container->Size > 0;

    private static bool InStorage(InventoryManager* inventory, uint item)
    {
        foreach (var type in Storage)
            if (Loaded(inventory->GetInventoryContainer(type)) && inventory->GetItemCountInContainer(item, type) > 0)
                return true;
        return false;
    }

    internal static bool Protected(InventoryItem* slot) => Gearsets.Protected(slot);

    private static bool ReadStock(InventoryManager* inventory, RaptureGearsetModule* sets, List<RelicSlot> slots,
        Dictionary<uint, int> held, List<RatedItem> collectables, bool includeCrystals)
    {
        var items = Services.Data.GetExcelSheet<Item>();
        foreach (var type in Containers)
        {
            if (type == InventoryType.Crystals && !includeCrystals) continue;
            var place = type switch
            {
                InventoryType.ArmoryMainHand => RelicPlace.Chest,
                InventoryType.EquippedItems => RelicPlace.Equipped,
                _ => RelicPlace.Bag,
            };
            var container = inventory->GetInventoryContainer(type);
            if (!Loaded(container)) return false;
            for (var i = 0; i < container->Size; i++)
            {
                var slot = container->GetInventorySlot(i);
                if (slot == null || slot->IsSymbolic) return false;
                if (place == RelicPlace.Equipped && i != 0) continue;
                var item = slot->GetBaseItemId();
                if (item == 0) continue;
                var count = (int)slot->GetQuantity();
                if (type == InventoryType.Crystals && count == 0) continue;
                if (count < 1 || slot->Container != type || slot->Slot != i) return false;
                if (type == InventoryType.Crystals)
                {
                    slots.Add(new(item, count, place, (int)type, i));
                    continue;
                }
                var row = items.GetRowOrDefault(item);
                var job = row is { } gear && gear.EquipSlotCategory.ValueNullable is { MainHand: > 0 }
                    && gear.ClassJobCategory.RowId is >= 9 and <= 19 ? gear.ClassJobCategory.RowId - 1 : 0;
                var usable = job != 0 && slot->Condition > 0 && row!.Value.LevelEquip <= GameState.JobLevel(job);
                int? rating = slot->IsCollectable() ? slot->GetCollectability() : null;
                var hq = slot->IsHighQuality();
                slots.Add(new(item, count, place, (int)type, i, job, usable, Protected(slot), hq, rating,
                    sets->IsItemRegisteredToGearset(slot)));
                if (rating != null && place == RelicPlace.Bag) collectables.Add(new(item, rating.Value, count));
                else if (rating == null && !hq) held[item] = held.GetValueOrDefault(item) + count;
            }
        }
        return true;
    }
}
