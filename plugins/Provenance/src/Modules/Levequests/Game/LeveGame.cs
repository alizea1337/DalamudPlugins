using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Memory;
using ECommons.Automation;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Provenance.Core.Game;
using Provenance.Modules.Levequests.Logic;
using Provenance.Core.Logic.Text;

namespace Provenance.Modules.Levequests.Game;

/// <summary>A bag stack the hand-in picked: where it is, what it is, and how many it gives.</summary>
internal readonly record struct PickedStack(int Slot, InventoryType Bag, short BagSlot, uint ItemId, bool Hq, int Count);

/// <summary>
/// What the levequest run reads from and does in the game: the journal, the allowances, the bags as the hand-in sees them,
/// the counter window (<c>GuildLeve</c>) and the hand-over window (<c>Request</c>). Framework thread only; every pointer is
/// looked up afresh on each call.
/// </summary>
/// <remarks>
/// Not yet seen in the game (owner, D12: built before the probe was played, every run logs the probe's fields at each
/// step): the counter window's values are read only as the texts that equal a delivery leve's name (self-checking: a
/// text that isn't one is ignored, and the expected leve must be among them exactly once); the accept is the counter
/// window's callback with the leve id (<see cref="AcceptValue"/>, after the Lisbeth reference, which the owner may use
/// for ideas; its resending loop is not followed: one press per decision). The hand-over window follows the Grand
/// Company's and the quests' pattern (slot picker callback 2, picker entry 0 with 1021003).
/// </remarks>
internal static unsafe class LeveGame
{
    /// <summary>The counter window's accept callback: first value 3, then the leve id (Lisbeth reference; unconfirmed in our logs).</summary>
    public const int AcceptValue = 3;
    public const string CounterWindow = "GuildLeve";

    /// <summary>
    /// The hand-over window's (<c>Request</c>) callback that opens a slot's item picker: this value, then the slot and two
    /// zeros. As the Grand Company and quest hand-ins send it, after PandorasBox's AutoSelectTurnin (BSD-3).
    /// </summary>
    private const int OpenPickerValue = 2;

    /// <summary>The item picker's (<c>ContextIconMenu</c>) callback: this value, then the entry and <see cref="PickerMenuId"/>.</summary>
    private const int PickEntryValue = 0;

    /// <summary>
    /// The id the item picker's callback needs after the entry (the custom-delivery research and PandorasBox's
    /// AutoSelectTurnin; the quest hand-in sends the same).
    /// </summary>
    private const int PickerMenuId = 1021003;

    private static readonly InventoryType[] Bags = [InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4];

    public static bool InJournal(uint leve)
    {
        var quests = QuestManager.Instance();
        if (quests == null) return false;
        foreach (ref var work in quests->LeveQuests)
            if (work.LeveId == leve) return true;
        return false;
    }

    /// <summary>The quest manager is there (the journal can be read at all).</summary>
    public static bool QuestManagerPresent => QuestManager.Instance() != null;

    /// <summary>The journal's count of accepted leves and the entries it lists (-1, -1 when it can't be read), for the debug log.</summary>
    public static (int Count, int Listed) JournalCounts
    {
        get
        {
            var quests = QuestManager.Instance();
            if (quests == null) return (-1, -1);
            var listed = 0;
            foreach (ref var work in quests->LeveQuests)
                if (work.LeveId != 0) listed++;
            return (quests->NumAcceptedLeveQuests, listed);
        }
    }

    /// <summary>The four main bags are loaded (otherwise their counts are unknown, never "gone").</summary>
    public static bool BagsLoaded
    {
        get
        {
            var inventory = BagReader.Manager;
            if (inventory == null) return false;
            foreach (var type in Bags)
            {
                var container = inventory->GetInventoryContainer(type);
                if (!BagReader.Ready(container, type)) return false;
            }
            return true;
        }
    }

    public static int Allowances => QuestManager.Instance() is var q && q != null ? q->NumLeveAllowances : -1;

    public static long Gil()
    {
        var inventory = InventoryManager.Instance();
        return inventory == null ? -1 : inventory->GetInventoryItemCount(1);
    }

    /// <summary>Copies of each item in the main bags, both qualities; null while a bag isn't loaded.</summary>
    public static Dictionary<uint, int>? Counts(IEnumerable<uint> items)
    {
        var counts = items.Distinct().ToDictionary(i => i, _ => 0);
        if (Stacks(counts.Keys) is not { } stacks) return null;
        foreach (var stack in stacks) counts[stack.ItemId] += stack.Count;
        return counts;
    }

    /// <summary>
    /// The main bags' stacks of these items, keyed so they can be found again (bag × 1000 + slot), each marked protected
    /// when it must never be handed in: registered to a gearset, melded, collectable, or a symbolic copy. Null while a bag
    /// isn't loaded (unknown, not empty).
    /// </summary>
    public static List<BagStack>? Stacks(IReadOnlyCollection<uint> items)
    {
        var inventory = BagReader.Manager;
        var gearsets = RaptureGearsetModule.Instance();
        if (inventory == null || gearsets == null) return null;
        var stacks = new List<BagStack>();
        foreach (var type in Bags)
        {
            var container = inventory->GetInventoryContainer(type);
            if (!BagReader.Ready(container, type)) return null;
            for (var i = 0; i < container->Size; i++)
            {
                var item = BagReader.Slot(container, type, i);
                if (item == null) return null;
                if (item->ItemId == 0 || !items.Contains(item->ItemId)) continue;
                stacks.Add(new BagStack(Key(type, (short)i), item->ItemId, item->IsHighQuality(), item->Quantity, !Unprotected(item, gearsets)));
            }
        }
        return stacks;
    }

    public static int Key(InventoryType bag, short slot) => (int)bag * 1000 + slot;
    public static (InventoryType Bag, short Slot) FromKey(int key) => ((InventoryType)(key / 1000), (short)(key % 1000));

    private static bool Unprotected(InventoryItem* item, RaptureGearsetModule* gearsets)
        => !item->IsSymbolic && !item->IsCollectable() && !item->Materia.ContainsAnyExcept((ushort)0) && !gearsets->IsItemRegisteredToGearset(item);

    private static InventoryItem* BagSlot(InventoryType bag, int slot)
    {
        if (bag is < InventoryType.Inventory1 or > InventoryType.Inventory4) return null;
        var inventory = BagReader.Manager;
        return inventory == null ? null : BagReader.Slot(inventory->GetInventoryContainer(bag), bag, slot);
    }

    /// <summary>The stack still holds at least <paramref name="count"/> unprotected copies of the item in that quality.</summary>
    public static bool StackStill(PickedStack pick, int count)
    {
        var gearsets = RaptureGearsetModule.Instance();
        if (gearsets == null) return false;
        var item = BagSlot(pick.Bag, pick.BagSlot);
        return item != null && item->ItemId == pick.ItemId && item->IsHighQuality() == pick.Hq && item->Quantity >= count && Unprotected(item, gearsets);
    }

    // ------------------------------------------------------------------ counter window

    /// <summary>
    /// The leve names the counter window shows now: its texts that equal one of <paramref name="names"/> (the delivery
    /// leves' names in the client's language). Null while it isn't open and ready.
    /// </summary>
    public static List<string>? Offers(IReadOnlySet<string> names)
    {
        var addon = Interact.Ready(CounterWindow);
        if (addon == null || addon->AtkValues == null || addon->AtkValuesCount == 0) return null;
        var found = new List<string>();
        for (var i = 0; i < addon->AtkValuesCount; i++)
        {
            var value = addon->AtkValues[i];
            if ((value.Type & AtkValueType.TypeMask) is not (AtkValueType.String or AtkValueType.ConstString or AtkValueType.ManagedString) || value.String.Value == null) continue;
            var text = GameText.Plain(MemoryHelper.ReadSeStringNullTerminated((nint)value.String.Value).TextValue);
            if (names.Contains(text)) found.Add(text);
        }
        return found;
    }

    /// <summary>Presses accept on the counter window for this leve, once. False when the window isn't ready or the game is busy.</summary>
    public static bool Accept(uint leve)
    {
        if (Scene.Busy) return false;
        var addon = Interact.Ready(CounterWindow);
        if (addon == null) return false;
        Callback.Fire(addon, true, AcceptValue, leve);
        return true;
    }

    // ------------------------------------------------------------------ hand-over window

    /// <summary>What the hand-over window asks for, slot by slot (item, count, high quality only), or null when it isn't open.</summary>
    public static List<LeveSlot>? Requested(out string waiting)
    {
        waiting = "request or trade agent not ready";
        var request = (AddonRequest*)Interact.Ready("Request");
        if (request == null) return null;
        var ui = UIState.Instance();
        var trade = AgentNpcTrade.Instance();
        if (ui == null || trade == null || !trade->IsAgentActive()) return null;
        ref var requests = ref ui->NpcTrade.Requests;
        if (!HandOverWindow.RequestReady(request->EntryCount, requests.Count, requests.Items.Length))
        {
            waiting = $"request entries {request->EntryCount}, trade entries {requests.Count}";
            return null;
        }
        var slots = new List<LeveSlot>(requests.Count);
        for (var i = 0; i < requests.Count; i++)
        {
            ref readonly var asked = ref requests.Items[i];
            if (asked.WantCollectible || asked.ItemId == 0 || asked.RequiredQuantity <= 0)
            {
                waiting = $"request slot {i}: {asked.ItemId}x{asked.RequiredQuantity}, collectable {asked.WantCollectible}";
                return null;
            }
            slots.Add(new LeveSlot(asked.ItemId, asked.RequiredQuantity, asked.WantHQ));
        }
        return slots;
    }

    /// <summary>The item staged in a hand-over slot: id, quantity (a linked copy's source stack's), quality and, for a linked copy, the bag slot it stands for.</summary>
    public readonly record struct Staged(uint ItemId, int Count, bool Hq, bool Linked, InventoryType Bag, short BagSlot);

    public static Staged? StagedAt(int slot)
    {
        var inventory = BagReader.Manager;
        var staging = inventory != null ? inventory->GetInventoryContainer(InventoryType.HandIn) : null;
        if (staging == null || staging->Type != InventoryType.HandIn || !staging->IsLoaded || staging->Items == null || slot < 0 || slot >= staging->Size) return null;
        var item = staging->GetInventorySlot(slot);
        if (item == null) return null;
        // A symbolic copy's item id shares its memory with the linked bag and slot (the first bag's slot 0 reads as 0):
        // only an ordinary copy is empty at item id 0.
        if (!item->IsSymbolic) return item->ItemId == 0 ? null : new Staged(item->ItemId, item->Quantity, HighQuality(item), false, default, -1);
        var bag = (InventoryType)item->LinkedInventoryType;
        var source = BagSlot(bag, item->LinkedItemSlot);
        if (source == null || source->ItemId == 0) return null;
        // A linked copy stands for its source stack: the source's quantity is what counts (as the Grand Company hand-in reads it).
        return new Staged(source->ItemId, source->Quantity, source->IsHighQuality(), true, bag, (short)item->LinkedItemSlot);
    }

    public static FillAction NextAction(HandOverWindow window, int slot, out string waiting)
    {
        var trade = AgentNpcTrade.Instance();
        if (trade == null || !trade->IsAgentActive())
        {
            waiting = "trade agent unavailable";
            return FillAction.WaitForList;
        }
        var menu = Interact.Ready("ContextIconMenu");
        if (menu != null && !window.MayUseMenu(menu->ParentId, menu->BlockedParentId, menu->HostId))
        {
            waiting = "item list belongs to another window";
            return FillAction.WaitForClose;
        }
        var action = window.Next(slot, Interact.IsOpen("ContextIconMenu"), trade->SelectedTurnInSlot,
            trade->SelectedTurnInSlotItemOptions, trade->SelectedTurnInSlotItemOptionValues.Length);
        waiting = $"{action}: slot {slot}, selected {trade->SelectedTurnInSlot}, options {trade->SelectedTurnInSlotItemOptions}";
        return action;
    }

    /// <summary>Opens a slot's item picker. Only while the game isn't busy.</summary>
    public static bool OpenPicker(HandOverWindow window, int slot)
    {
        var request = Interact.Ready("Request");
        if (Scene.Busy || request == null || !window.Owns(request->Id) || Interact.IsOpen("ContextIconMenu")) return false;
        Callback.Fire(request, false, OpenPickerValue, slot, 0, 0);
        window.Opened(slot);
        return true;
    }

    /// <summary>
    /// Picks the entry of the open picker that is exactly this bag stack. False (and nothing pressed) when no entry is.
    /// <paramref name="choice"/> says whether an unlinked copy staged for it can only stand for an eligible stack
    /// (<see cref="PickerScan.Find"/>) and what else the picker listed, for the debug log.
    /// </summary>
    public static bool PickStack(HandOverWindow window, PickedStack pick, out PickerChoice choice, out string why)
    {
        why = "";
        choice = default;
        if (Scene.Busy || !window.Owns(Interact.VisibleWindow("Request"))) return false;
        var menu = Interact.Ready("ContextIconMenu");
        var trade = AgentNpcTrade.Instance();
        var gearsets = RaptureGearsetModule.Instance();
        if (menu == null || trade == null || gearsets == null || !trade->IsAgentActive()) return false;
        if (!window.MayUseMenu(menu->ParentId, menu->BlockedParentId, menu->HostId)) return false;
        var options = trade->SelectedTurnInSlotItemOptions;
        if (window.Next(pick.Slot, true, trade->SelectedTurnInSlot, options, trade->SelectedTurnInSlotItemOptionValues.Length) != FillAction.Pick) return false;
        var entries = new List<PickerEntry?>(options);
        for (var i = 0; i < options; i++)
            entries.Add(ReadOption(trade->SelectedTurnInSlotItemOptionValues[i].Value, gearsets));
        choice = PickerScan.Find(entries, new StagedPick(pick.ItemId, pick.Count, pick.Hq, (int)pick.Bag, pick.BagSlot));
        if (choice.At < 0 && choice.Tally.Unreadable != 0) return false;
        if (choice.At < 0) { why = "the picked stack isn't in the picker"; return false; }
        if (!StackStill(pick, pick.Count)) { why = "the stack changed while the picker was open"; return false; }
        Callback.Fire(menu, true, PickEntryValue, choice.At, PickerMenuId, 0, 0);
        window.Picked();
        return true;
    }

    // Never invoke an item method on a borrowed picker pointer. Re-read the physical bag slot instead.
    private static PickerEntry? ReadOption(InventoryItem* option, RaptureGearsetModule* gearsets)
    {
        if (option == null) return null;
        if (option->IsSymbolic)
        {
            var linked = BagSlot((InventoryType)option->LinkedInventoryType, option->LinkedItemSlot);
            return linked == null || linked->ItemId == 0 ? null :
                new PickerEntry(linked->ItemId, HighQuality(linked), true, false, true, (int)option->Container, option->Slot);
        }
        if (option->ItemId == 0) return null;
        var bag = option->Container;
        var slot = option->Slot;
        if (bag is < InventoryType.Inventory1 or > InventoryType.Inventory4)
            return new PickerEntry(option->ItemId, HighQuality(option), false, false, true, (int)bag, slot);
        var source = BagSlot(bag, slot);
        if (source == null || source->ItemId != option->ItemId || HighQuality(source) != HighQuality(option)) return null;
        return new PickerEntry(source->ItemId, HighQuality(source), false, true, !Unprotected(source, gearsets), (int)bag, slot);
    }

    private static bool HighQuality(InventoryItem* item) => (item->Flags & InventoryItem.ItemFlags.HighQuality) != 0;
}
