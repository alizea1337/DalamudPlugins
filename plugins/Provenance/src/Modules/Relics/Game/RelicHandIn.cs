using System.Collections.Generic;
using ECommons.Automation;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Provenance.Core.Game;
using Provenance.Modules.Relics.Logic;

namespace Provenance.Modules.Relics.Game;

internal enum OfferStep { Wait, Opened, Picked, Ready, Refuse }

/// <summary>One Request window. Remember source coordinates only, never inventory pointers or menu indices.</summary>
internal sealed unsafe class RelicHandIn
{
    private readonly List<RelicSlot> chosen = [];
    private ushort window;
    private bool picker;

    public string Action => (picker ? "choose" : "slot") + chosen.Count;

    public bool StillStaged(RelicStage stage, RelicStock stock) =>
        window != 0 && chosen.Count == stage.Components.Count + 1 && Fill(stage, stock, verifyOnly: true) == OfferStep.Ready;

    public OfferStep Fill(RelicStage stage, RelicStock stock, bool verifyOnly = false)
    {
        if (Scene.Busy) return OfferStep.Wait;
        var request = Interact.Ready("Request");
        var trade = AgentNpcTrade.Instance();
        var ui = UIState.Instance();
        if (request == null || trade == null || !trade->IsAgentActive() || ui == null) return OfferStep.Wait;
        if (window == 0) window = request->Id;
        var count = stage.Components.Count + 1;
        if (window == 0 || request->Id != window || ((AddonRequest*)request)->EntryCount != count
            || ui->NpcTrade.Requests.Count != count) return OfferStep.Refuse;

        var costs = new Dictionary<uint, int> { [stage.Previous] = 1 };
        foreach (var component in stage.Components) costs.Add(component.Item, component.Quantity);
        RelicSlot? next = null;
        for (var i = 0; i < count; i++)
        {
            ref readonly var asked = ref ui->NpcTrade.Requests.Items[i];
            if (asked.WantCollectible || !costs.Remove(asked.ItemId, out var quantity) || asked.RequiredQuantity != quantity
                || stock.Source(asked.ItemId, quantity) is not { } slot) return OfferStep.Refuse;
            if (i < chosen.Count && (slot != chosen[i] || !Staged(i, slot, quantity))) return OfferStep.Refuse;
            if (i == chosen.Count) next = slot;
        }

        if (next == null)
            return !Interact.IsOpen("ContextIconMenu") && (verifyOnly || ItemRequest.CanHandOver) ? OfferStep.Ready : OfferStep.Wait;
        if (verifyOnly) return OfferStep.Refuse;
        if (!picker)
        {
            if (Interact.IsOpen("ContextIconMenu")) return OfferStep.Refuse;
            Callback.Fire(request, false, 2, chosen.Count, 0, 0);
            picker = true;
            return OfferStep.Opened;
        }

        var menu = Interact.Ready("ContextIconMenu");
        if (menu == null) return OfferStep.Wait;
        if (trade->SelectedTurnInSlot != chosen.Count || trade->SelectedTurnInSlotItemOptions != 1
            || !SameSource(trade->SelectedTurnInSlotItemOptionValues[0].Value, next)) return OfferStep.Refuse;
        Callback.Fire(menu, true, 0, 0, 1021003, 0, 0);
        chosen.Add(next);
        picker = false;
        return OfferStep.Picked;
    }

    private static bool SameSource(InventoryItem* slot, RelicSlot expected)
        => slot != null && !slot->IsSymbolic && (int)slot->Container == expected.Container && slot->Slot == expected.Slot
            && slot->ItemId == expected.Item && slot->Quantity == expected.Count && !slot->IsHighQuality()
            && !slot->IsCollectable() && !RelicReader.Protected(slot);

    private static bool Staged(int index, RelicSlot source, int quantity)
    {
        var inv = InventoryManager.Instance();
        var sourceBag = inv == null ? null : inv->GetInventoryContainer((InventoryType)source.Container);
        if (sourceBag == null || !sourceBag->IsLoaded || source.Slot < 0 || source.Slot >= sourceBag->Size
            || !SameSource(sourceBag->GetInventorySlot(source.Slot), source)) return false;
        var staging = inv->GetInventoryContainer(InventoryType.HandIn);
        var offered = staging != null && staging->IsLoaded && index < staging->Size ? staging->GetInventorySlot(index) : null;
        if (offered == null) return false;
        if (offered->IsSymbolic)
            return offered->LinkedInventoryType == source.Container && offered->LinkedItemSlot == source.Slot
                && SameSource(offered->GetLinkedItem(), source);
        // A copy is safe only because both the live stock and the picker had exactly one possible source.
        return offered->ItemId == source.Item && (offered->Quantity == quantity || offered->Quantity == source.Count)
            && !offered->IsHighQuality() && !offered->IsCollectable() && !RelicReader.Protected(offered);
    }
}
