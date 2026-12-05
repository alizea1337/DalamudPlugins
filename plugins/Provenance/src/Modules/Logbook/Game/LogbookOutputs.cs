using System;
using System.Collections.Generic;
using Dalamud.Game.Chat;
using Dalamud.Game.Inventory;
using Dalamud.Game.Inventory.InventoryEventArgTypes;
using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using Lumina.Excel.Sheets;
using Provenance.Modules.Logbook.Logic;
using Provenance.Modules.Logbook.Run;

namespace Provenance.Modules.Logbook.Game;

/// <summary>Tracks the ordinary bag slots filled by this character's active Logbook worker.</summary>
internal sealed unsafe class LogbookOutputs
{
    private readonly LogOutputLedger ledger = new();
    private readonly LogBagItem[] scratch = new LogBagItem[LogOutputLedger.Slots];
    private readonly Func<uint, LogOutputAction?> workingOn;
    private Func<LogOutputAction, uint, bool>? ownsOutput;
    private ulong character;
    private uint territory;
    public bool HasOutputs => ledger.HasOutputs;
    public bool HasPendingOutputs => ledger.HasPendingOutputs;
    public bool InventoryReady => Ready && territory == Services.ClientState.TerritoryType && ledger.InventoryReady;

    public LogbookOutputs() => workingOn = WorkingOn;

    private LogOutputAction? WorkingOn(uint item)
    {
        if (ownsOutput is not { } owns) return null;
        if (owns(LogOutputAction.Craft, item)) return LogOutputAction.Craft;
        if (owns(LogOutputAction.Gather, item)) return LogOutputAction.Gather;
        if (owns(LogOutputAction.Rod, item)) return LogOutputAction.Rod;
        return owns(LogOutputAction.Spear, item) ? LogOutputAction.Spear : null;
    }

    public void Start(ILogDiscipline discipline) => Start(discipline.OwnsOutput);

    public void Start(Func<LogOutputAction, uint, bool> owns)
    {
        Clear();
        character = Services.PlayerState.ContentId;
        territory = Services.ClientState.TerritoryType;
        ownsOutput = owns;
        Tick();
        Services.Chat.LogMessage += OnResult;
        Services.GameInventory.InventoryChangedRaw += OnInventory;
    }

    public void Tick() => Refresh(DateTimeOffset.UtcNow);

    public LogSaleSelection Next(Func<uint, int> reserve, Func<uint, int>? hqReserve = null)
        => LogSaleSelection.Read(Refresh(DateTimeOffset.UtcNow), () => ledger.Next(reserve, hqReserve, CanSell));

    public void Forget(LogSaleSlot sale) => ledger.Forget(sale);

    public void Clear()
    {
        if (ownsOutput != null)
        {
            Services.Chat.LogMessage -= OnResult;
            Services.GameInventory.InventoryChangedRaw -= OnInventory;
        }
        ownsOutput = null;
        character = 0;
        ledger.Clear();
    }

    private bool Ready => ownsOutput != null && LogbookCharacter.Ready && Services.PlayerState.ContentId == character;

    private void OnResult(ILogMessage message)
    {
        if (!Ready || message.Address == 0) return;
        bool? localSource = ((LogMessageQueueItem*)message.Address)->SourceKind switch
        {
            EntityRelationKind.LocalPlayer => true,
            EntityRelationKind.None => null,
            _ => false,
        };
        if (LogOutputMessages.Read(message.LogMessageId, localSource) is not { } row ||
            !message.TryGetIntParameter(0, out var raw) || raw <= 0) return;
        var (item, kind) = ItemUtil.GetBaseId((uint)raw);
        if (item == 0 || kind is not (ItemKind.Normal or ItemKind.Hq)) return;
        var owns = ownsOutput!(row.Action, item);
        if (!owns && !ledger.HasPendingOutputs) return;
        var count = 1;
        if (row.CountIndex >= 0 && (!message.TryGetIntParameter(row.CountIndex, out count) || count < 1)) return;
        if (Services.Data.GetExcelSheet<Item>().GetRowOrDefault(item) is not { } definition) return;
        var crafter = row.Action == LogOutputAction.Craft && definition.EquipSlotCategory.RowId != 0 ? character : 0;
        var now = DateTimeOffset.UtcNow;
        if (Refresh(now)) ledger.Produced(item, kind == ItemKind.Hq, count, now, crafter, row.Action, owns);
    }

    private void OnInventory(IReadOnlyCollection<InventoryEventArgs> changes)
    {
        if (!Ready) return;
        var now = DateTimeOffset.UtcNow;
        foreach (var entry in changes)
        {
            var item = entry.Item;
            if (entry is InventoryItemAddedArgs) InventoryDelta(item, item.Quantity, now);
            else if (entry is InventoryItemRemovedArgs) InventoryDelta(item, -item.Quantity, now);
            else if (entry is InventoryItemChangedArgs update)
            {
                var previous = update.OldItemState;
                if (previous.BaseItemId == item.BaseItemId && previous.IsHq == item.IsHq)
                    // A change with the same count can be a replacement with an identically sized
                    // stack or a modified piece of gear. Treat it as lost evidence for that slot.
                    InventoryDelta(item, item.Quantity - previous.Quantity, now);
                else
                {
                    InventoryDelta(previous, -previous.Quantity, now);
                    InventoryDelta(item, item.Quantity, now);
                }
            }
        }
    }

    private void InventoryDelta(GameInventoryItem item, int delta, DateTimeOffset now)
    {
        if (item.BaseItemId == 0) return;
        var bag = (uint)item.ContainerType;
        if (bag >= 4) { ledger.ExternalChange(item.BaseItemId, item.IsHq, now); return; }
        var index = item.InventorySlot;
        if (index >= LogOutputLedger.SlotsPerBag) return;
        var slot = (int)(bag * LogOutputLedger.SlotsPerBag + index);
        if (delta <= 0) ledger.BagDebit(slot, item.BaseItemId, item.IsHq, now);
        else ledger.BagIncrease(slot, item.BaseItemId, item.IsHq, delta, now, WorkingOn(item.BaseItemId));
    }

    private bool Refresh(DateTimeOffset now)
    {
        if (!Ready) return InventoryUnavailable();
        var here = Services.ClientState.TerritoryType;
        if (territory != here) { ledger.MissedObservation(); territory = here; }
        var inventory = InventoryManager.Instance();
        if (inventory == null) return InventoryUnavailable();
        for (var bag = 0; bag < 4; bag++)
        {
            var container = inventory->GetInventoryContainer((InventoryType)bag);
            if (container == null || !container->IsLoaded || container->Items == null || container->Size != LogOutputLedger.SlotsPerBag)
                return InventoryUnavailable();
            for (var i = 0; i < LogOutputLedger.SlotsPerBag; i++)
            {
                var slot = container->Items + i;
                scratch[bag * LogOutputLedger.SlotsPerBag + i] = Ordinary(slot)
                    ? new(slot->ItemId, slot->Flags == InventoryItem.ItemFlags.HighQuality, slot->Quantity, slot->CrafterContentId)
                    : default;
            }
        }
        ledger.Observe(scratch, now, workingOn);
        return true;
    }

    private bool InventoryUnavailable()
    {
        ledger.MissedObservation();
        return false;
    }

    private static bool Ordinary(InventoryItem* slot)
        => !slot->IsSymbolic && slot->ItemId != 0 && slot->Quantity > 0 &&
           slot->Flags is InventoryItem.ItemFlags.None or InventoryItem.ItemFlags.HighQuality &&
           slot->SpiritbondOrCollectability == 0 && slot->GlamourId == 0 &&
           !slot->Materia.ContainsAnyExcept((ushort)0) && !slot->Stains.ContainsAnyExcept((byte)0);

    private bool CanSell(LogSaleSlot sale)
    {
        if (Services.Data.GetExcelSheet<Item>().GetRowOrDefault(sale.ItemId) is not { PriceLow: > 0, IsIndisposable: false, AlwaysCollectable: false } item)
            return false;
        var inventory = InventoryManager.Instance();
        var container = inventory == null ? null : inventory->GetInventoryContainer((InventoryType)sale.Bag);
        var slot = container == null || !container->IsLoaded ? null : container->GetInventorySlot(sale.Slot);
        if (slot == null || !Ordinary(slot) || slot->ItemId != sale.ItemId || slot->Quantity != sale.Quantity || slot->CrafterContentId != sale.Crafter ||
            (slot->Flags == InventoryItem.ItemFlags.HighQuality) != sale.HighQuality) return false;
        if (item.EquipSlotCategory.RowId == 0) return true;
        var gearsets = RaptureGearsetModule.Instance();
        return sale.Crafter == character && slot->Condition == 30000 && gearsets != null && !gearsets->IsItemRegisteredToGearset(slot);
    }
}
