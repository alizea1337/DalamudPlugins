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
using static Provenance.Core.Logic.Text.Loc;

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

    public static RelicSnapshot? Read(RelicCatalogue catalogue, IReadOnlyList<uint> ticked, ItemReservations reservations,
        out RelicStock stock, RelicRunState? run = null, bool produce = false)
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

        // The progress line and start check use the same free stock. Receipts still see the unadjusted slots.
        foreach (var item in reservations.HeldItems(RelicExchange.Owner))
            if (held.ContainsKey(item)) held[item] = stock.FreeInBags(item);
        collectables.RemoveAll(s => reservations.HeldCollectables(s.Item, RelicExchange.Owner) > 0);
        var reading = new RelicReading(completed, accepted, held, collectables, loaded, balances);
        var lines = ticked.Where(catalogue.Lines.ContainsKey).Select(job => catalogue.Lines[job]);
        var snapshot = RelicProgress.Snapshot(lines, catalogue.Coffer, reading);
        var classes = new Dictionary<uint, RelicStatus>();
        foreach (var (job, status) in snapshot.Classes)
        {
            if (status.Next == null) { classes.Add(job, status); continue; }
            var problem = GameState.JobLevel(job) < 90 ? L("Reach level 90 on this class first.")
                : GameState.CurrentJob != job && GameState.BestGearset(job) < 0 ? L("Save a gearset for this class or switch to it first.") : null;
            classes.Add(job, status with { Plan = RelicPlan.From(job, status.Next.Stage, stock, run, produce), ClassProblem = problem });
        }
        return snapshot with { Classes = classes };
    }

    private static bool Loaded(InventoryContainer* container)
        => container != null && container->IsLoaded && container->Items != null && container->Size > 0;

    internal static bool Protected(InventoryItem* slot) => slot->GlamourId != 0 || slot->Materia.ContainsAnyExcept((ushort)0)
        || slot->Stains.ContainsAnyExcept((byte)0);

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
