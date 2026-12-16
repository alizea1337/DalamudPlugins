using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.Game;
using Provenance.Core.Game;
using Provenance.Core.Game.Quests;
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
    ];

    public static RelicSnapshot? Read(RelicCatalogue catalogue, IReadOnlyList<uint> ticked)
    {
        var journal = QuestManager.Instance();
        if (journal == null) return null;

        var completed = new HashSet<uint>();
        var accepted = new Dictionary<uint, uint>();
        foreach (var id in catalogue.Quests.Keys)
        {
            if (!RelicProgress.SplendorousQuests.Contains(id) && QuestManager.IsQuestComplete(id)) completed.Add(id);
            if (journal->IsQuestAccepted(id)) accepted[id] = QuestSteps.AcceptJob(id);
        }

        var held = new Dictionary<uint, int>();
        var collectables = new List<RatedItem>();
        var balances = new Dictionary<uint, int>();
        var inventory = InventoryManager.Instance();
        var loaded = inventory != null && ReadStock(inventory, held, collectables);
        if (loaded && Loaded(inventory->GetInventoryContainer(InventoryType.Currency)))
            foreach (var currency in catalogue.Lines.Values.Select(l => l.Base.Currency).Distinct())
                balances[currency] = GameState.CurrencyCount(currency);

        var reading = new RelicReading(completed, accepted, held, collectables, loaded, balances);
        var lines = ticked.Where(catalogue.Lines.ContainsKey).Select(job => catalogue.Lines[job]);
        return RelicProgress.Snapshot(lines, catalogue.Coffer, reading);
    }

    private static bool Loaded(InventoryContainer* container)
        => container != null && container->IsLoaded && container->Items != null && container->Size > 0;

    private static bool ReadStock(InventoryManager* inventory, Dictionary<uint, int> held, List<RatedItem> collectables)
    {
        foreach (var type in Containers)
        {
            var container = inventory->GetInventoryContainer(type);
            if (!Loaded(container)) return false;
            for (var i = 0; i < container->Size; i++)
            {
                var slot = container->GetInventorySlot(i);
                if (slot == null) return false;
                var item = slot->GetBaseItemId();
                if (item == 0) continue;
                var count = (int)slot->GetQuantity();
                if (slot->IsCollectable()) collectables.Add(new(item, slot->GetCollectability(), count));
                else held[item] = held.GetValueOrDefault(item) + count;
            }
        }
        return true;
    }
}
