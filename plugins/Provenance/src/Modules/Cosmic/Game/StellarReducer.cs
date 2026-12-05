using System;
using Dalamud.Game.ClientState.Conditions;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Provenance.Core.Game;
using Provenance.Modules.Cosmic.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Cosmic.Game;

/// <summary>Reduces one confirmed mission collectable at a time through the mission's Stellar Reduction selector.</summary>
internal sealed unsafe class StellarReducer
{
    private uint source, result;
    private int beforeGathering;
    private uint selectorId;
    private bool collected, requested, sent;
    private DateTime deadline, next;
    private StellarReduction.Receipt? receipt;
    public string? Failure { get; private set; }

    /// <summary>The gathering window showed exactly one reducible collectable at this mission's node.</summary>
    public void ObserveSource(uint item, uint product)
    {
        if (source == 0) { source = item; result = product; beforeGathering = GameState.PouchCount(item); }
        else if (item != source || product != result) Failure = L("The mission's reduction material changed.");
    }

    /// <summary>True while the gathering worker must stay between nodes. The caller already checked the mission, planet and job.</summary>
    public bool Tick()
    {
        if (Failure != null || source == 0) return false;
        var now = DateTime.UtcNow;
        var remaining = GameState.PouchCount(source);
        collected |= remaining > beforeGathering;
        if (!collected && !requested) return false;
        if (deadline == default) deadline = now.AddSeconds(15);
        if (deadline != default && now >= deadline)
        {
            Failure = receipt != null ? L("The Cosmopouch did not confirm the reduced item. Check it before continuing.")
                : L("Stellar Reduction did not open or finish in time.");
            return true;
        }
        if (Scene.Busy || Cosmic.GatheringWindowOpen || Services.Condition[ConditionFlag.Gathering]
            || Services.Condition[ConditionFlag.Occupied39] || now < next) return true;
        var agent = AgentPurify.Instance();
        if (receipt != null && receipt.Confirmed(GameState.PouchCount))
        {
            receipt = null;
            deadline = now.AddSeconds(12);
        }
        var resultWindow = Interact.Ready("PurifyResult");
        if (resultWindow != null)
        {
            if (!sent || agent == null || agent->ResultAddonId != resultWindow->Id || agent->ResultItemId != source && agent->ResultItemId != result)
            { Failure = L("Another reduction result is open. Close it before continuing."); return true; }
            if (receipt != null) return true;
            var window = new AddonMaster.PurifyResult((nint)resultWindow);
            if (Interact.ButtonReady(window.CloseButton)) window.Close();
            next = now.AddMilliseconds(450);
            return true;
        }
        if (receipt != null) return true;
        var selector = Interact.Ready("PurifyItemSelector");
        if (remaining == 0)
        {
            if (requested && selector != null && (selectorId == 0 || selector->Id == selectorId))
            {
                Interact.Close("PurifyItemSelector");
                next = now.AddMilliseconds(400);
                return true;
            }
            requested = sent = false;
            collected = false;
            beforeGathering = 0;
            selectorId = 0;
            deadline = default;
            return false;
        }
        next = now.AddMilliseconds(450);
        if (selector != null)
        {
            if (!requested || selectorId != 0 && selectorId != selector->Id)
            { Failure = L("A different reduction window is open. Close it before continuing."); return true; }
            selectorId = selector->Id;
            var inventory = InventoryManager.Instance();
            if (agent == null || inventory == null || agent->ReducibleItemsCount is <= 0 or > 400
                || agent->ReducibleItems.LongCount != agent->ReducibleItemsCount) return true;
            foreach (var offered in agent->ReducibleItems)
            {
                if (offered.ItemId != source || offered.Inventory is not (InventoryType.Cosmopouch1 or InventoryType.Cosmopouch2)) continue;
                var pouch = inventory->GetInventoryContainer(offered.Inventory);
                if (pouch == null || !pouch->IsLoaded || offered.Slot < 0 || offered.Slot >= pouch->Size) continue;
                var slot = pouch->GetInventorySlot(offered.Slot);
                if (slot == null || slot->ItemId != source || slot->Quantity == 0 || !slot->IsCollectable()
                    || offered.Collectability != slot->SpiritbondOrCollectability) continue;
                receipt = new(source, remaining, result, GameState.PouchCount(result));
                agent->ReduceItem(slot);
                sent = true;
                deadline = now.AddSeconds(12);
                break;
            }
        }
        else if (!requested)
        {
            var info = Interact.Ready("WKSMissionInfomation");
            if (info == null) { Cosmic.OpenBoard(); next = now.AddSeconds(1); return true; }
            var mission = new AddonMaster.WKSMissionInfomation((nint)info);
            if (Interact.ButtonReady(mission.StellerReductionButton)) { mission.StellerReduction(); requested = true; }
        }
        else if (sent && selectorId != 0)
        {
            // Some client states close the selector after each single reduction. Reopen only through the mission button.
            requested = false;
            selectorId = 0;
        }
        return true;
    }

    public void Close()
    {
        if (Scene.Busy) return;
        var selector = Interact.Ready("PurifyItemSelector");
        if (selectorId != 0 && selector != null && selector->Id == selectorId) Interact.Close("PurifyItemSelector");
        var r = Interact.Ready("PurifyResult");
        var agent = AgentPurify.Instance();
        if (sent && r != null && agent != null && agent->ResultAddonId == r->Id && (agent->ResultItemId == source || agent->ResultItemId == result))
            Interact.Close("PurifyResult");
    }

    public void Resume()
    {
        // A submitted reduction must be matched to the pouch before another can be sent, even after a pause.
        if (Interact.Ready("PurifyItemSelector") == null)
        {
            requested = false;
            selectorId = 0;
        }
        deadline = default;
        next = default;
    }
}
