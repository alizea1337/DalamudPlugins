using System;
using System.Collections.Generic;
using ECommons.Automation;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Provenance.Core.Game;
using Provenance.Core.Logic.Text;

namespace Provenance.Modules.Deliveries.Game;

/// <summary>
/// The game's custom-delivery windows, one step at a time: the delivery window (<c>SatisfactionSupply</c>), filling
/// the hand-over (<c>Request</c> and its item picker <c>ContextIconMenu</c>), and the rank-up rewards
/// (<c>SatisfactionSupplyResult</c>). Pressing the hand-over button is <see cref="ItemRequest"/>.
/// </summary>
/// <remarks>
/// Facts from the custom-delivery research: nothing is sent while the game has scene tasks pending
/// (<see cref="Scene.Busy"/>); the hand-over always uses request 0, not the delivery slot; the item picker's callback
/// needs 1021003. The Request and ContextIconMenu callbacks follow PandorasBox's AutoSelectTurnin (BSD-3), the
/// buttons ECommons' AddonMaster (MIT).
/// </remarks>
internal static unsafe class DeliveryWindow
{
    /// <summary>
    /// The delivery window is open, filled in, for this client, and safe to use: nothing on top of it (talk, the
    /// hand-over, a menu, a question, a cutscene), as ffxiv_satisfy found it has to be.
    /// </summary>
    public static bool SupplyReady(uint client) => ReadySupply(client) != null;

    private static AgentSatisfactionSupply* ReadySupply(uint client)
    {
        var agent = AgentSatisfactionSupply.Instance();
        if (agent == null || !agent->IsAgentActive() || agent->NpcInfo.Id != client || !agent->NpcInfo.Valid || !agent->NpcInfo.Initialized) return null;
        if (Interact.Ready("SatisfactionSupply") == null || Scene.Busy) return null;
        if (Interact.IsOpen("Talk") || Interact.IsOpen("Request") || Interact.IsOpen("SelectString") || Interact.IsOpen("SelectYesno")) return null;
        var trade = AgentNpcTrade.Instance();
        if (trade != null && trade->IsAgentActive()) return null;
        return Services.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.OccupiedInCutSceneEvent] ? null : agent;
    }

    /// <summary>Copy the selected request and its actual reward item IDs before the window closes.</summary>
    public static (uint Item, uint FirstReward, uint SecondReward)? RequestDetails(uint client, int slot)
    {
        var agent = ReadySupply(client);
        if (agent == null || slot is < 0 or >= 3) return null;
        ref var item = ref agent->Items[slot];
        return item.Id == 0 ? null : (item.Id, item.Reward1Id, item.Reward2Id);
    }

    /// <summary>Picks a request in the delivery window (0 crafted, 1 gathered, 2 fish).</summary>
    public static bool PickRequest(int slot)
    {
        if (Scene.Busy || Interact.Ready("SatisfactionSupply") is var addon && addon == null) return false;
        Callback.Fire(addon, true, 1, slot);
        return true;
    }

    public static bool RequestOpen => Interact.Ready("Request") != null;

    private static readonly Lazy<IReadOnlyList<QuestionShape>> SkipCutscene = new(() => Questions.Addon(281, 5882));

    public static bool IsCutsceneSkipMenu()
    {
        string? text = null;
        if (Interact.Ready("SelectIconString") is var icon && icon != null)
        {
            if (icon->AtkValuesCount > 0 && icon->AtkValues[0].Type is AtkValueType.String or AtkValueType.ManagedString or AtkValueType.ConstString)
                text = icon->AtkValues[0].GetValueAsString();
        }
        else if (Interact.Ready("SelectString") is var menu && menu != null)
        {
            text = new AddonMaster.SelectString((nint)menu).Text;
        }
        return QuestionShape.AnyFits(text, SkipCutscene.Value);
    }

    /// <summary>
    /// Fills the hand-over with the item: opens the picker, then picks the copy that meets the collectability (the
    /// lowest that does, or the highest with <paramref name="highest"/>). False while waiting, or when none qualifies
    /// (<paramref name="noneFits"/>).
    /// </summary>
    public static bool Fill(uint itemId, int minCollectability, bool highest, out bool noneFits)
    {
        noneFits = false;
        if (Scene.Busy) return false;
        var trade = AgentNpcTrade.Instance();
        if (Interact.Ready("ContextIconMenu") is var menu && menu != null)
        {
            if (trade == null) return false;
            var pick = -1;
            var pickValue = highest ? -1 : int.MaxValue;
            for (var i = 0; i < trade->SelectedTurnInSlotItemOptions && i < 140; i++)
            {
                var item = trade->SelectedTurnInSlotItemOptionValues[i].Value;
                if (item == null || item->ItemId != itemId || !item->Flags.HasFlag(InventoryItem.ItemFlags.Collectable)) continue;
                int value = item->SpiritbondOrCollectability;
                if (value < minCollectability) continue;
                if (highest ? value > pickValue : value < pickValue) { pick = i; pickValue = value; }
            }
            if (pick < 0)
            {
                noneFits = true;
                Interact.Close("ContextIconMenu");
                return false;
            }
            Callback.Fire(menu, true, 0, pick, 1021003, 0, 0);
            return true;
        }
        if (Interact.Ready("Request") is var request && request != null && (trade == null || trade->SelectedTurnInSlot < 0))
            Callback.Fire(request, false, 2, 0, 0, 0);
        return false;
    }

    /// <summary>The rank-up rewards window is up.</summary>
    public static bool RankUpOpen => Interact.Ready("SatisfactionSupplyResult") != null;

    /// <summary>The rewards window's Accept button can be pressed.</summary>
    public static bool RankUpButtonReady
        => Interact.Ready("SatisfactionSupplyResult") is var addon && addon != null
           && Interact.ButtonReady(new AddonMaster.SatisfactionSupplyResult((nint)addon).AcceptButton);

    /// <summary>
    /// Accepts the rank-up rewards: the Accept button when it can be pressed (what a click does, even while the event
    /// script waits on the window); with <paramref name="force"/>, otherwise the window's confirm, as LlamaLibrary
    /// (MIT) sends it. Which one it used comes back in <paramref name="how"/>.
    /// </summary>
    public static bool AcceptRankUp(bool force, out string how)
    {
        how = "";
        var addon = Interact.Ready("SatisfactionSupplyResult");
        if (addon == null) return false;
        var window = new AddonMaster.SatisfactionSupplyResult((nint)addon);
        if (Interact.ButtonReady(window.AcceptButton)) { window.Accept(); how = "button"; return true; }
        if (!force || Scene.Busy) return false;
        Callback.Fire(addon, true, 1);
        how = "confirm";
        return true;
    }

    // ------------------------------------------------------------------ YesAlready

    /// <summary>
    /// Asks YesAlready to stand aside while deliveries are handed in (its own turn-in races ours), through its shared
    /// stop list. <see cref="OtherPlugins"/> keeps the list: a run's pause of YesAlready uses the same entry, which
    /// stays in while either of the two still wants it.
    /// </summary>
    public static void HoldYesAlready(bool hold) => OtherPlugins.HoldForHandIn(hold);
}
