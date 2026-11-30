using System;
using Dalamud.Game.Chat;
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
    private readonly Func<uint, bool> workingOn;
    private ILogDiscipline? worker;
    private ulong character;
    private uint territory;
    public bool HasOutputs => ledger.HasOutputs;

    public LogbookOutputs() => workingOn = WorkingOn;

    private bool WorkingOn(uint item) => worker is { } w && (w.OwnsOutput(LogOutputAction.Craft, item) ||
        w.OwnsOutput(LogOutputAction.Gather, item) || w.OwnsOutput(LogOutputAction.Rod, item) || w.OwnsOutput(LogOutputAction.Spear, item));

    public void Start(ILogDiscipline discipline)
    {
        Clear();
        character = Services.PlayerState.ContentId;
        territory = Services.ClientState.TerritoryType;
        worker = discipline;
        Tick();
        Services.Chat.LogMessage += OnResult;
    }

    public void Tick() => Refresh(DateTimeOffset.UtcNow);

    public LogSaleSlot? Next(Func<uint, int> reserve, Func<uint, int>? hqReserve = null)
        => Refresh(DateTimeOffset.UtcNow) ? ledger.Next(reserve, hqReserve, CanSell) : null;

    public void Sold(LogSaleSlot sale) => ledger.Sold(sale);

    public void Clear()
    {
        if (worker != null) Services.Chat.LogMessage -= OnResult;
        worker = null;
        character = 0;
        ledger.Clear();
    }

    private bool Ready => worker != null && LogbookCharacter.Ready && Services.PlayerState.ContentId == character;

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
        if (item == 0 || kind is not (ItemKind.Normal or ItemKind.Hq) || !worker!.OwnsOutput(row.Action, item)) return;
        var count = 1;
        if (row.CountIndex >= 0 && (!message.TryGetIntParameter(row.CountIndex, out count) || count < 1)) return;
        var now = DateTimeOffset.UtcNow;
        if (Refresh(now)) ledger.Produced(item, kind == ItemKind.Hq, count, now);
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

    private static bool CanSell(LogSaleSlot sale)
    {
        if (Services.Data.GetExcelSheet<Item>().GetRowOrDefault(sale.ItemId) is not { PriceLow: > 0, IsIndisposable: false, AlwaysCollectable: false } item)
            return false;
        var inventory = InventoryManager.Instance();
        var container = inventory == null ? null : inventory->GetInventoryContainer((InventoryType)sale.Bag);
        var slot = container == null || !container->IsLoaded ? null : container->GetInventorySlot(sale.Slot);
        if (slot == null || !Ordinary(slot) || slot->ItemId != sale.ItemId || slot->Quantity != sale.Quantity ||
            (slot->Flags == InventoryItem.ItemFlags.HighQuality) != sale.HighQuality) return false;
        if (item.EquipSlotCategory.RowId == 0) return true;
        var gearsets = RaptureGearsetModule.Instance();
        return slot->Condition == 30000 && gearsets != null && !gearsets->IsItemRegisteredToGearset(slot);
    }
}
