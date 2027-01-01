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

/// <summary>
/// Tracks the bag and Armoury Chest slots filled by this character's active Logbook worker. What it made stays known after a stop, as
/// long as every change of the bags since was seen: until it is sold, moved out of them, or the character logs out.
/// </summary>
internal sealed unsafe class LogbookOutputs
{
    /// <summary>The containers behind the ledger's bags, in its order. New gear lands in the Armoury Chest unless the player changed the game's setting.</summary>
    internal static readonly InventoryType[] Containers =
    [
        InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4,
        InventoryType.ArmoryMainHand, InventoryType.ArmoryOffHand, InventoryType.ArmoryHead, InventoryType.ArmoryBody, InventoryType.ArmoryHands,
        InventoryType.ArmoryLegs, InventoryType.ArmoryFeets, InventoryType.ArmoryEar, InventoryType.ArmoryNeck, InventoryType.ArmoryWrist, InventoryType.ArmoryRings,
    ];

    private readonly LogOutputLedger ledger = new();
    private readonly LogBagItem[] scratch = new LogBagItem[LogOutputLedger.Slots];
    private readonly Func<uint, LogOutputAction?> workingOn;
    private Func<LogOutputAction, uint, bool>? ownsOutput;
    private ulong character;
    private uint territory;
    /// <summary>The run works. Otherwise (paused, stopped) the bags are only watched: nothing new counts as the run's.</summary>
    private bool working;
    /// <inheritdoc cref="LogOutputLedger.GearGoesToArmoury"/>
    public bool GearGoesToArmoury => ledger.GearGoesToArmoury;
    /// <inheritdoc cref="LogOutputLedger.OwnedStacks"/>
    public (int Bags, int Armoury) OwnedStacks => ledger.OwnedStacks;
    /// <inheritdoc cref="LogOutputLedger.InBags"/>
    public int InBags(uint item, bool hq) => ledger.InBags(item, hq);
    public bool HasOutputs => ledger.HasOutputs;
    public bool HasPendingOutputs => ledger.HasPendingOutputs;
    public bool InventoryReady => Ready && territory == Services.ClientState.TerritoryType && ledger.InventoryReady;

    public LogbookOutputs() => workingOn = WorkingOn;

    private LogOutputAction? WorkingOn(uint item)
    {
        if (!working || ownsOutput is not { } owns) return null;
        if (owns(LogOutputAction.Craft, item)) return LogOutputAction.Craft;
        if (owns(LogOutputAction.Buy, item)) return LogOutputAction.Buy;
        if (owns(LogOutputAction.Gather, item)) return LogOutputAction.Gather;
        if (owns(LogOutputAction.Rod, item)) return LogOutputAction.Rod;
        return owns(LogOutputAction.Spear, item) ? LogOutputAction.Spear : null;
    }

    public void Start(ILogDiscipline discipline) => Start(discipline.OwnsOutput);

    public void Start(Func<LogOutputAction, uint, bool> owns)
    {
        // Still watched since the last run: what that one made is known. Else a fresh start.
        if (ownsOutput == null || character != Services.PlayerState.ContentId)
        {
            Clear();
            territory = Services.ClientState.TerritoryType;
            Services.Chat.LogMessage += OnResult;
            Services.GameInventory.InventoryChangedRaw += OnInventory;
        }
        character = Services.PlayerState.ContentId;
        ownsOutput = owns;
        Tick();
    }

    public void Tick()
    {
        working = true;
        Refresh(DateTimeOffset.UtcNow);
    }

    public LogSaleSelection Next(Func<uint, int> reserve, Func<uint, int>? hqReserve = null, Func<uint, int>? nqReserve = null)
        => LogSaleSelection.Read(Refresh(DateTimeOffset.UtcNow), () => ledger.Next(reserve, hqReserve, CanSell, nqReserve));

    public void Forget(LogSaleSlot sale) => ledger.Forget(sale);
    public void GiveUp(LogSaleSlot sale) => ledger.GiveUp(sale);

    /// <summary>After a stop: the bags stay watched while something the run made is in them, until the character logs out.</summary>
    public void WindDown()
    {
        if (ownsOutput == null) return;
        if (!Services.ClientState.IsLoggedIn || Services.PlayerState.IsLoaded && Services.PlayerState.ContentId != character || !ledger.Remembers) Clear();
        else Hold();
    }

    /// <summary>
    /// While paused or stopped: what was just made is still waited for, then the bags are only watched, so a stack the player takes out
    /// is given up at once and an equal one that comes in is never taken for the run's.
    /// </summary>
    public void Hold()
    {
        working &= ledger.HasPendingOutputs;
        Refresh(DateTimeOffset.UtcNow);
    }

    public void Clear()
    {
        Unsubscribe();
        character = 0;
        ledger.Clear();
    }

    private void Unsubscribe()
    {
        if (ownsOutput != null)
        {
            Services.Chat.LogMessage -= OnResult;
            Services.GameInventory.InventoryChangedRaw -= OnInventory;
        }
        ownsOutput = null;
    }

    private bool Ready => ownsOutput != null && LogbookCharacter.Ready && Services.PlayerState.ContentId == character;

    private void OnResult(ILogMessage message)
    {
        if (!Ready || !working || message.Address == 0) return;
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

    /// <summary>A vendor purchase of the run's that the shop has confirmed (no message names it).</summary>
    public void Bought(uint item, int amount)
    {
        var now = DateTimeOffset.UtcNow;
        if (Ready && working && Refresh(now)) ledger.Produced(item, false, amount, now, action: LogOutputAction.Buy);
    }

    private void OnInventory(IReadOnlyCollection<InventoryEventArgs> changes)
    {
        if (!Ready) return;
        var now = DateTimeOffset.UtcNow;
        // The bags first: a stack that only moved is known in its new slot before its old one is reported empty.
        if (!Refresh(now)) return; // A missed observation already discarded the pending evidence.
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
                    InventoryDelta(item, item.Quantity - previous.Quantity, now, item.Quantity < previous.Quantity ? item.Quantity : 0);
                else
                {
                    InventoryDelta(previous, -previous.Quantity, now);
                    InventoryDelta(item, item.Quantity, now);
                }
            }
        }
    }

    private void InventoryDelta(GameInventoryItem item, int delta, DateTimeOffset now, int left = 0)
    {
        if (item.BaseItemId == 0) return;
        var bag = Array.IndexOf(Containers, (InventoryType)(uint)item.ContainerType);
        if (bag < 0) { ledger.ExternalChange(item.BaseItemId, item.IsHq, now); return; }
        var slot = LogOutputLedger.Index(bag, (int)item.InventorySlot);
        if (slot < 0) return;
        if (delta <= 0) ledger.BagDebit(slot, item.BaseItemId, item.IsHq, now, left);
        else ledger.BagIncrease(slot, item.BaseItemId, item.IsHq, delta, now, WorkingOn(item.BaseItemId));
    }

    private bool Refresh(DateTimeOffset now)
    {
        if (!Ready) return InventoryUnavailable();
        var here = Services.ClientState.TerritoryType;
        if (territory != here) { ledger.MissedObservation(); territory = here; }
        var inventory = InventoryManager.Instance();
        if (inventory == null) return InventoryUnavailable();
        for (var bag = 0; bag < Containers.Length; bag++)
        {
            var container = inventory->GetInventoryContainer(Containers[bag]);
            if (container == null || !container->IsLoaded || container->Items == null
                || bag < LogOutputLedger.MainBags && container->Size != LogOutputLedger.SlotsPerBag)
                return InventoryUnavailable();
            for (var i = 0; i < container->Size && LogOutputLedger.Index(bag, i) is >= 0 and var index; i++)
            {
                var slot = container->Items + i;
                scratch[index] = Ordinary(slot)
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
        var slot = LogbookShop.PhysicalSlot(sale);
        if (slot == null || !Ordinary(slot) || slot->ItemId != sale.ItemId || slot->Quantity != sale.Quantity || slot->CrafterContentId != sale.Crafter ||
            (slot->Flags == InventoryItem.ItemFlags.HighQuality) != sale.HighQuality) return false;
        if (item.EquipSlotCategory.RowId == 0) return true;
        var gearsets = RaptureGearsetModule.Instance();
        return sale.Crafter == character && slot->Condition == 30000 && gearsets != null && !gearsets->IsItemRegisteredToGearset(slot);
    }
}
