using FFXIVClientStructs.FFXIV.Client.Game;
using Provenance.Core.Logic.Inventory;

namespace Provenance.Core.Game;

/// <summary>Physical bags, saddlebag pages and crystals. Never resolve a symbolic item during a transfer.
/// All pointers are for the current framework update only.</summary>
internal static unsafe class BagReader
{
    public static InventoryManager* Manager => Services.Framework.IsInFrameworkUpdateThread && Services.ClientState.IsLoggedIn
        && Services.PlayerState.IsLoaded && !GameState.AreaLoads.Loading ? InventoryManager.Instance() : null;

    public static BagPage Page(InventoryContainer* page, InventoryType type)
        => page == null ? default : new(page->IsLoaded, page->Items != null && page->Type == type, page->Size);

    public static bool Ready(InventoryContainer* page, InventoryType type)
    {
        var state = Page(page, type);
        // Retainers and crystals use smaller pages. Crystal slots keep an item ID even at zero.
        return type is InventoryType.Crystals or InventoryType.RetainerCrystals or InventoryType.RetainerEquippedItems
            or >= InventoryType.RetainerPage1 and <= InventoryType.RetainerPage7
            ? state.Loaded && state.Storage && state.Size is > 0 and <= BagPage.Slots
            : state.Ready;
    }

    public static InventoryItem* MainSlot(InventoryType bag, int slot)
    {
        if (bag is < InventoryType.Inventory1 or > InventoryType.Inventory4) return null;
        var inventory = Manager;
        return inventory == null ? null : Slot(inventory->GetInventoryContainer(bag), bag, slot);
    }

    /// <summary>Armoury sections have different capacities. Each slot must fit the 64-bit free-slot mask.</summary>
    public static bool ArmouryReady(InventoryContainer* page, InventoryType type)
        => page != null && page->Type == type && page->IsLoaded && page->Items != null && page->Size is > 0 and <= 64;

    public static InventoryItem* ArmourySlot(InventoryContainer* page, InventoryType type, int index)
    {
        if (!ArmouryReady(page, type) || index < 0 || index >= page->Size) return null;
        var item = page->GetInventorySlot(index);
        if (item == null || item->IsSymbolic) return null;
        if (item->ItemId == 0) return item->Quantity == 0 ? item : null;
        return item->Container == type && item->Slot == index && item->Quantity == 1 ? item : null;
    }

    public static InventoryItem* Slot(InventoryContainer* page, InventoryType type, int index)
    {
        if (!Ready(page, type) || index < 0 || index >= page->Size) return null;
        var item = page->GetInventorySlot(index);
        if (item == null || item->IsSymbolic) return null;
        if (item->ItemId == 0) return item->Quantity == 0 ? item : null;
        if (item->Container != type || item->Slot != index || item->Quantity < 0) return null;
        return item->Quantity > 0 || type is InventoryType.Crystals or InventoryType.RetainerCrystals ? item : null;
    }
}
