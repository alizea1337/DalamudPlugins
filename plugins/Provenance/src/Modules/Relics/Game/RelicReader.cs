using System;
using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using Lumina.Excel.Sheets;
using Provenance.Core.Data;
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

    private static readonly InventoryType[] Saddlebags =
    [
        InventoryType.SaddleBag1, InventoryType.SaddleBag2, InventoryType.PremiumSaddleBag1, InventoryType.PremiumSaddleBag2,
    ];
    private static readonly InventoryType[] RetainerPages =
    [
        InventoryType.RetainerPage1, InventoryType.RetainerPage2, InventoryType.RetainerPage3, InventoryType.RetainerPage4,
        InventoryType.RetainerPage5, InventoryType.RetainerPage6, InventoryType.RetainerPage7, InventoryType.RetainerEquippedItems,
    ];

    public static RelicSnapshot? Read(RelicCatalogue catalogue, IReadOnlyList<uint> ticked, ItemReservations reservations, RelicStorage storage,
        out RelicStock stock, RelicRunState? run = null, bool produce = false,
        Func<RelicStatus, long, RelicStatus>? checkProduction = null, int scripLimit = 0, RelicGilLimits gilLimit = default,
        IReadOnlyDictionary<uint, int>? completedStages = null, IReadOnlyDictionary<ulong, RetainerStock>? cached = null, bool buyBack = false, int sealLimit = 0)
    {
        stock = new(false, [], reservations);
        var journal = QuestManager.Instance();
        if (journal == null) return null;

        var (completed, upgrades) = RelicProgress.CompletedQuests(catalogue.Quests.Keys.Where(id => QuestManager.IsQuestComplete(id)));
        var accepted = new Dictionary<uint, uint>();
        foreach (var id in catalogue.Quests.Keys)
            if (QuestSteps.Accepted(id)) accepted[id] = QuestSteps.AcceptJob(id);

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
        if (loaded && Stock.CurrencyReady())
            foreach (var currency in catalogue.Currencies)
                balances[currency] = currency == 1 ? GameState.BagCount(1) : GameState.CurrencyCount(currency);

        // Check the whole series so reading a page for one class doesn't erase another class's stored tools.
        var lines = catalogue.CurrentLines(ticked).ToArray();
        var tools = RelicProgress.BasesToCheck(catalogue.Lines.Values, run);
        // Reservations limit what can be spent, but mustn't make an existing coffer or tool look absent.
        foreach (var item in reservations.HeldItems(RelicExchange.Owner))
            if (item != catalogue.Coffer && held.ContainsKey(item) && !tools.Contains(item))
                held[item] = stock.FreeInBags(item);
        if (catalogue.Track.Series == RelicSeries.Lucis)
            foreach (var line in lines)
                foreach (var part in line.Stages[0].Components.Where(c => c.EitherQuality))
                    held[part.Item] = stock.FreeInBags(part.Item, stock.Payment(part).Hq);
        foreach (var item in catalogue.HighQuality)
            held[item] = stock.FreeInBags(item, hq: true);
        collectables.RemoveAll(s => reservations.HeldCollectables(s.Item, RelicExchange.Owner) > 0);
        var reading = new RelicReading(completed, accepted, held, collectables, loaded, balances, CompletedStages: completedStages,
            StorageUnknown: true, CompletedUpgrades: upgrades) { Inspected = catalogue.Inspected };
        if (catalogue.Track.Series is RelicSeries.Lucis or RelicSeries.Resplendent)
        {
            var player = FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState.Instance();
            if (player == null) return null;
            var books = new HashSet<uint>();
            foreach (var book in lines.SelectMany(l => l.Stages).Select(s => s.Book).Where(b => b != 0).Distinct())
                if (player->IsSecretRecipeBookUnlocked(book)) books.Add(book);
            HashSet<uint>? done = [];
            if (catalogue.Track.Series == RelicSeries.Lucis)
            {
                foreach (var group in new uint[] { 1078, 1079 })
                {
                    if (AchievementWatch.Done(group) is not bool achieved)
                    {
                        AchievementWatch.Need();
                        done = null;
                        break;
                    }
                    if (achieved) done.Add(group);
                }
                if (loaded && Stock.CurrencyReady() && player->GrandCompany is >= 1 and <= 3)
                    balances[19u + player->GrandCompany] = checked((int)inventory->GetCompanySeals(player->GrandCompany));
            }
            reading = reading with
            {
                Legacy = new(buyBack, player->GrandCompany, player->GrandCompany == 0 ? 0 : player->GetGrandCompanyRank(),
                    sealLimit, done, books),
            };
        }
        if (lines.Any(line => RelicProgress.NeedsStorage(line, catalogue.Coffer, reading, line.Base.Gil ? gilLimit.Effective : scripLimit)))
        {
            var complete = ReadStorage(inventory, tools, storage);
            if (cached != null)
                foreach (var (owner, seen) in cached)
                    storage.ObserveCache(owner, seen.SeenUtc, tools.Where(id => seen.Items.GetValueOrDefault(id) > 0));
            reading = reading with { StoredBases = storage.Stored, StorageUnknown = !complete };
        }
        var onHand = stock;
        return RelicProgress.Snapshot(lines, catalogue.Coffer, reading, Prepare, run) with { Series = catalogue.Track.Series };

        RelicStatus Prepare(uint job, RelicStatus status)
        {
            var saved = run?.Job == job && status.Next?.Stage.Tool == run.Tool && status.Next.Stage.Quest == run.Quest ? run : null;
            var planned = status.WithClass(GameState.JobLevel(job), GameState.CurrentJob == job || GameState.BestGearset(job) >= 0)
                .WithPlan(job, onHand, catalogue.Coffer, saved, produce, scripLimit,
                    scripSpent: run?.ScripSpent ?? 0, gilLimit: gilLimit, gilSpent: run?.GilSpent ?? 0, sealSpent: run?.SealsSpent ?? 0);
            return checkProduction?.Invoke(planned, run?.GilSpent ?? 0) ?? planned;
        }
    }

    private static bool Loaded(InventoryContainer* container)
        => container != null && container->IsLoaded && container->Items != null && container->Size > 0;

    private static bool ReadStorage(InventoryManager* inventory, HashSet<uint> tools, RelicStorage storage)
    {
        ReadPages(0, Saddlebags);
        var manager = RetainerManager.Instance();
        if (manager == null) return false;
        var active = manager->GetActiveRetainer();
        if (active != null && active->RetainerId != 0 && ReadPages(active->RetainerId, RetainerPages))
            storage.ReadRetainer(active->RetainerId, DateTime.UtcNow);
        if (!manager->IsReady) return false;
        var retainers = new List<ulong>();
        var count = manager->GetRetainerCount();
        for (uint i = 0; i < count; i++)
        {
            var retainer = manager->GetRetainerBySortedIndex(i);
            if (retainer == null || retainer->RetainerId == 0) return false;
            retainers.Add(retainer->RetainerId);
        }
        return storage.Complete(Saddlebags.Length, retainers, RetainerPages.Length);

        bool ReadPages(ulong owner, InventoryType[] pages)
        {
            var complete = true;
            for (var i = 0; i < pages.Length; ++i)
            {
                var type = pages[i];
                var page = inventory->GetInventoryContainer(type);
                if (!Loaded(page)) { complete = false; continue; }
                var stored = new HashSet<uint>();
                if (owner == 0)
                {
                    // A saddlebag page being moved must not erase the last complete observation.
                    if (!BagReader.Ready(page, type)) { complete = false; continue; }
                    var slot = 0;
                    for (; slot < page->Size; slot++)
                    {
                        var item = BagReader.Slot(page, type, slot);
                        if (item == null) break;
                        if (tools.Contains(item->ItemId)) stored.Add(item->ItemId);
                    }
                    if (slot != page->Size) { complete = false; continue; }
                }
                else
                {
                    foreach (var item in tools)
                        if (inventory->GetItemCountInContainer(item, type) > 0) stored.Add(item);
                }
                storage.Observe(owner, i, stored);
            }
            return complete;
        }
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
                    ? RelicRows.Job(gear.ClassJobCategory.RowId) : 0;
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
