using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Memory;
using ECommons.Automation;
using ECommons.Automation.UIInput;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.System.Framework;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using Provenance.Core.Game;
using Provenance.Core.Logic.Inventory;
using Provenance.Core.Logic.Text;
using Provenance.Core.Logic.Run;
using Provenance.Modules.GrandCompany.Data;
using Provenance.Modules.GrandCompany.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.GrandCompany.Game;

internal sealed unsafe partial class CompanyOfficer
{
    private static readonly Lazy<IReadOnlyList<QuestionShape>> HighQualityQuestion = new(() => Questions.Addon(CompanyOfficers.QualityQuestion));
    private static readonly Lazy<IReadOnlyList<QuestionShape>> SealQuestion = new(() => Questions.Addon(CompanyOfficers.SealLimitQuestion));
    private static readonly InventoryType[] Bags = [InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4];

    private CompanyRequest? request;
    private HandOverWindow handOver = new(0);
    private DateTimeOffset allowance;
    private string itemName = "";
    private InventoryType bag;
    private short slot;
    private int before;
    private CompanyHandIn? submitted;
    public CompanyReceipt? Receipt { get; private set; }
    private bool hq, answeredQuality, safeCopies;
    /// <summary>What the confirmation check last waited for (debug log only, written when it times out).</summary>
    private string verifyWait = "";
    /// <summary>What filling the request last waited for (debug log only, written when it times out).</summary>
    private string fillWait = "";

    public static int HandInQuantity(uint itemId) => Stock(itemId).LargestStack;

    public static bool IsEquipment(uint itemId) => Services.Data.GetExcelSheet<Item>().GetRowOrDefault(itemId)?.EquipSlotCategory.RowId > 0;

    public static CompanyStock Stock(uint itemId) => ReadStock(itemId) ?? default;

    private static CompanyStock? ReadStock(uint itemId)
    {
        var inventory = BagReader.Manager;
        if (itemId == 0 || inventory == null) return null;
        var stock = new CompanyStock();
        foreach (var type in Bags)
        {
            var container = inventory->GetInventoryContainer(type);
            if (!BagReader.Ready(container, type)) return null;
            for (var i = 0; i < container->Size; i++)
            {
                var item = BagReader.Slot(container, type, i);
                if (item == null) return null;
                if (item->ItemId != itemId) continue;
                var quality = item->IsHighQuality();
                stock = Unprotected(item) ? stock.Add(item->Quantity, quality) : stock.Protect(quality);
            }
        }
        return stock;
    }

    private static bool CanOffer(InventoryItem* item, uint itemId)
    {
        return item != null && !item->IsSymbolic && item->ItemId == itemId && item->Quantity > 0
            && item->Container is >= InventoryType.Inventory1 and <= InventoryType.Inventory4 && Unprotected(item);
    }

    private static bool Unprotected(InventoryItem* item)
        => Gearsets.CanHandIn(item, RaptureGearsetModule.Instance());

    public void BeginDelivery(CompanyRequest expected, bool highQuality)
    {
        if (!Ready || ReadBoard() is not { } day || day.Company != company)
        {
            Fail(L("The officer's delivery list is no longer open."));
            return;
        }
        request = day.Requests.FirstOrDefault(r => r.JobId == expected.JobId);
        if (request == null || request != expected
            || request.JobId is < 8 or > 18 || request.Seals <= 0)
        {
            Fail(L("The officer's request changed before the hand-in."));
            return;
        }
        allowance = day.Reset;
        itemName = Services.Data.GetExcelSheet<Item>().GetRowOrDefault(request.ItemId)?.Name.ExtractText() ?? "";
        if (itemName.Length == 0) { Fail(L("Couldn't read the requested item's name from the game.")); return; }
        submitted = null;
        Receipt = null;
        hq = highQuality;
        slot = -1;
        handOver = new(0);
        answeredQuality = false;
        dismissal.Reset();
        OtherPlugins.HoldForHandIn(true);
        holding = true;
        Enter(Step.Tab, L($"Finding {itemName} on the officer's list"));
    }

    public void TickDelivery()
    {
        if (step == Step.Leave) { TickLeave(); return; }
        if (step is < Step.Tab or > Step.Verify || request == null || !CanTick()) return;
        if (!WithOfficer()) { Fail(L("The conversation with your personnel officer changed.")); return; }
        var serverTime = Framework.GetServerTime();
        if (serverTime <= 0 || serverTime >= allowance.ToUnixTimeSeconds()) { Fail(L("The company allowance changed. Start again to read today's requests.")); return; }
        if (Scene.Busy) return;

        if (Interact.Ready("SelectYesno") is var question && question != null)
        {
            if (step is Step.Reward or Step.Verify && slot >= 0 && QuestionShape.AnyFits(Questions.Prompt(), SealQuestion.Value))
            {
                SealsToSpend = null;
                cap = true;
                Leave();
                if (!DismissQuestion(question)) Fail(L("Couldn't decline the company's seal-limit warning."));
                return;
            }
            if (step == Step.Reward && hq && slot >= 0 && QuestionShape.AnyFits(Questions.Prompt(), HighQualityQuestion.Value))
            {
                if (!answeredQuality && Interact.ButtonReady(((AddonSelectYesno*)question)->YesButton)
                    && Questions.Answer(HighQualityQuestion.Value) == QuestionAnswer.Answered) answeredQuality = true;
                return;
            }
            Fail(Questions.NotOursReason);
            return;
        }
        if (Interact.IsOpen("SelectYesno")) return;
        if (Interact.IsOpen("SelectString") || Interact.IsOpen("SelectIconString") || Interact.IsOpen("Talk"))
        {
            Fail(L("A different conversation opened during the hand-in."));
            return;
        }
        switch (step)
        {
            case Step.Tab:
            case Step.Row:
                SelectRow(request);
                break;
            case Step.Request:
            case Step.Options:
            case Step.Filled:
                FillRequest(request);
                break;
            case Step.Reward:
                ConfirmReward(request);
                break;
            case Step.Verify:
                if (Interact.IsOpen(RewardWindow) || Interact.IsOpen("Request") || Interact.IsOpen("ContextIconMenu"))
                {
                    verifyWait = "a hand-in window is still open";
                    return;
                }
                // The officer can show the list again in a new window after a hand-in; with the same officer it's still ours.
                if (Interact.Ready(BoardWindow) is var shown && shown != null && shown->Id != boardId && WithOfficer())
                {
                    DebugLog.Write("gc-supply", $"the delivery list came back as window {shown->Id} (was {boardId}); reading that one");
                    boardId = shown->Id;
                }
                var day = ReadBoard();
                if (day == null)
                {
                    var board = Interact.Ready(BoardWindow);
                    verifyWait = board == null ? "the delivery list isn't open" : board->Id != boardId
                        ? $"the delivery list was reopened (window {board->Id}, was {boardId})" : "the delivery list isn't readable yet";
                    return;
                }
                if (day.Company != company || day.Reset != allowance) { Fail(L("The officer's delivery list changed.")); return; }
                if (submitted == null || InventoryManager.Instance() == null) return;
                var waiting = submitted.WaitingForSeals;
                var inBags = GameState.BagCount(request.ItemId, hq);
                var held = CompanyMissions.SealBalance()?.Held;
                verifyWait = $"job {request.JobId} still listed {day.Requests.Any(r => r.JobId == request.JobId)}, "
                    + $"item {request.ItemId} in bags {inBags} (was {submitted.Before}, needs {request.Quantity} fewer), seals {held} (were {submitted.HeldBefore})";
                Receipt = submitted.Verify(day, inBags, held, Environment.TickCount64);
                // Even a list arriving just before the officer timeout gets its one balance wait.
                if (!waiting && submitted.WaitingForSeals) deadline = deadline.AddSeconds(2);
                if (Receipt == null) return;
                review.Confirm(this);
                ReleaseHold();
                Enter(Step.Delivered, L($"Delivered {itemName}"));
                break;
        }
    }

    private void SelectRow(CompanyRequest expected)
    {
        if (OtherWindow()) { Fail(L("Another window opened over the officer's delivery list.")); return; }
        var list = (AddonGrandCompanySupplyList*)Interact.Ready(BoardWindow);
        if (list == null || list->Id != boardId || CompanyMissions.Read() is not { } day) return;
        if (day.Company != company || day.Reset != allowance || !day.Requests.Contains(expected))
        {
            Fail(L("The officer's request changed before the item was selected."));
            return;
        }
        var tab = expected.JobId < 16 ? 0 : 1;
        if (list->SelectedTab != tab)
        {
            if (step != Step.Tab) return;
            var button = tab == 0 ? list->SupplyRadioButton : list->ProvisioningRadioButton;
            if (button == null || !Interact.ButtonReady(&button->AtkComponentButton)) return;
            button->ClickRadioButton(&list->AtkUnitBase);
            Enter(Step.Row, L($"Waiting for the officer's list for {itemName}"));
            return;
        }
        var agent = AgentGrandCompanySupply.Instance();
        if (agent == null || agent->SelectedTab != tab || agent->GetAddonId() != boardId || list->SupplyProvisioningList == null
            || list->SupplyProvisioningList->OwnerNode == null || !list->SupplyProvisioningList->OwnerNode->IsVisible()
            || list->SupplyProvisioningList->ListLength is not (> 0 and <= 8)) return;
        var count = list->SupplyProvisioningList->ListLength;
        if (tab == 1 && count > 3) return;
        Span<(uint, int)> choices = stackalloc (uint, int)[count];
        for (var i = 0; i < count; i++)
        {
            if (Number(&list->AtkUnitBase, 425 + i) is not { } item || Number(&list->AtkUnitBase, 385 + i) is not { } quantity) return;
            choices[i] = ((uint)item, quantity);
        }
        var row = CompanyHandover.DisplayedRow(choices, expected.ItemId, expected.Quantity);
        if (row < 0) { Status = L($"Waiting for a unique matching row for {itemName}"); return; }
        Callback.Fire(&list->AtkUnitBase, true, 1, row, Callback.ZeroAtkValue);
        Enter(Step.Request, L($"Waiting for the officer to request {itemName}"));
    }

    // Null while either side of the request is loading. A different, fully populated request is a hard stop.
    private bool? RequestMatches(AtkUnitBase* window)
    {
        var ui = UIState.Instance();
        if (window == null || request == null || ui == null) return null;
        ref var requests = ref ui->NpcTrade.Requests;
        if (!HandOverWindow.RequestReady(((AddonRequest*)window)->EntryCount, requests.Count, requests.Items.Length)) return null;
        ref readonly var asked = ref requests.Items[0];
        if (asked.ItemId == 0 || asked.RequiredQuantity <= 0) return null;
        return requests.Count == 1 && asked.ItemId == request.ItemId && asked.RequiredQuantity == request.Quantity
            && !asked.WantCollectible && (!asked.WantHQ || hq);
    }

    private void FillRequest(CompanyRequest expected)
    {
        var window = Interact.Ready("Request");
        fillWait = window == null ? "the request isn't open" : "the request isn't complete";
        if (RequestMatches(window) is not { } matches) return;
        if (!matches)
        {
            Fail(L("The hand-over window asks for a different item or quantity."));
            return;
        }
        var trade = AgentNpcTrade.Instance();
        fillWait = "the hand-over isn't active";
        if (trade == null || !trade->IsAgentActive()) return;
        if (step == Step.Request)
        {
            fillWait = "another item list is open";
            if (window->Id == 0 || Interact.IsOpen("ContextIconMenu") || Scene.Busy) return;
            handOver = new(window->Id);
            Callback.Fire(window, false, 2, 0, 0, 0);
            handOver.Opened(0);
            Enter(Step.Options, L($"Choosing {itemName} from your bags"));
            return;
        }
        if (!handOver.Owns(window->Id)) { Fail(L("The officer's request changed before the hand-in.")); return; }
        if (step == Step.Options)
        {
            var menu = Interact.Ready("ContextIconMenu");
            fillWait = menu == null ? "the item list isn't open"
                : $"the item list isn't the request's or isn't filled yet: request in window {window->Id}, list from windows {menu->ParentId}, "
                    + $"{menu->BlockedParentId} and {menu->HostId}, {trade->SelectedTurnInSlotItemOptions} entries for slot {trade->SelectedTurnInSlot}";
            if (menu == null || !handOver.MayUseMenu(menu->ParentId, menu->BlockedParentId, menu->HostId)
                || handOver.Next(0, true, trade->SelectedTurnInSlot, trade->SelectedTurnInSlotItemOptions,
                    trade->SelectedTurnInSlotItemOptionValues.Length) != FillAction.Pick) return;
            ChooseStack(menu, trade, expected);
            return;
        }
        fillWait = Interact.IsOpen("ContextIconMenu") ? "the item list is still open" : "the request doesn't take the item yet";
        if (Interact.IsOpen("ContextIconMenu") || !ItemRequest.CanHandOver) return;
        fillWait = "the bags can't be read";
        var inventory = BagReader.Manager;
        if (inventory == null) return;
        var chosen = BagReader.MainSlot(bag, slot);
        if (!CanOffer(chosen, expected.ItemId) || chosen->IsHighQuality() != hq || chosen->Quantity < expected.Quantity)
        {
            Fail(L("The selected stack changed before it could be handed over."));
            return;
        }
        if (!LeavesReserved(expected)) return;
        var staging = inventory->GetInventoryContainer(InventoryType.HandIn);
        var offered = staging != null && staging->Type == InventoryType.HandIn && staging->IsLoaded && staging->Items != null && staging->Size > 0
            ? staging->GetInventorySlot(0) : null;
        fillWait = "the offered item can't be read";
        if (offered == null) return;
        if (!StagedOffer(offered, chosen).Matches(expected, hq))
        {
            Fail(L("Couldn't verify that the offered item is the unprotected stack chosen from your bags."));
            return;
        }
        fillWait = "the hand-over button isn't ready";
        if (ItemRequest.HandOver()) Enter(Step.Reward, L($"Checking the reward for {itemName}"));
    }

    private void ChooseStack(AtkUnitBase* menu, AgentNpcTrade* trade, CompanyRequest expected)
    {
        // The plan chose a specific quality. Never substitute another one if the picker has changed.
        var pick = -1;
        safeCopies = true;
        fillWait = "an entry of the item list can't be read";
        for (var i = 0; i < trade->SelectedTurnInSlotItemOptions; i++)
        {
            var option = trade->SelectedTurnInSlotItemOptionValues[i].Value;
            if (option == null) return;
            if (option->IsSymbolic) { safeCopies = false; continue; }
            if (option->ItemId == 0) return;
            if (option->ItemId != expected.ItemId || ((option->Flags & InventoryItem.ItemFlags.HighQuality) != 0) != hq) continue;
            if (option->Container is < InventoryType.Inventory1 or > InventoryType.Inventory4) { safeCopies = false; continue; }
            var item = BagReader.MainSlot(option->Container, option->Slot);
            if (item == null || item->ItemId != option->ItemId || item->IsHighQuality() != hq) return;
            if (item->Quantity < expected.Quantity) continue;
            if (!CanOffer(item, expected.ItemId)) { safeCopies = false; continue; }
            if (pick >= 0) continue;
            pick = i;
            bag = item->Container;
            slot = item->Slot;
        }
        if (pick < 0) { Fail(L($"There is no eligible stack of {expected.Quantity} {itemName} in your main bags.")); return; }
        fillWait = "the bags can't be read";
        if (!LeavesReserved(expected)) return;
        before = GameState.BagCount(expected.ItemId, hq);
        fillWait = "the request was opened again";
        if (Scene.Busy || !handOver.Owns(Interact.VisibleWindow("Request"))) return;
        Callback.Fire(menu, true, 0, pick, 1021003, 0, 0);
        handOver.Picked();
        Enter(Step.Filled, L($"Offering {itemName}"));
    }

    /// <summary>Handing the request in leaves every copy reserved for another activity in the bags; otherwise the visit stops.</summary>
    private bool LeavesReserved(CompanyRequest expected)
    {
        if (ReadStock(expected.ItemId) is not { } stock) return false; // The delivery's existing deadline bounds the wait.
        var held = Reservations.For(config).Held(expected.ItemId, hq);
        if (stock.CanHandIn(hq, expected.Quantity, held)) return true;
        Fail(L($"{itemName} in your bags is held for another activity. Nothing was handed in."));
        return false;
    }

    private CompanyOffer StagedOffer(InventoryItem* offered, InventoryItem* chosen)
    {
        // A copied offer can stand for any matching picker entry. A linked offer identifies the bag slot.
        if (offered->IsSymbolic)
        {
            if (offered->LinkedInventoryType != (ushort)bag || offered->LinkedItemSlot != slot) return default;
            return new CompanyOffer(chosen->ItemId, chosen->Quantity, chosen->IsHighQuality(), true);
        }
        // A protected copy of the same quality may have appeared since the picker closed.
        var unambiguous = safeCopies && Stock(chosen->ItemId).Ingredients(hq) > 0;
        return new CompanyOffer(offered->ItemId, offered->Quantity, offered->IsHighQuality(), unambiguous && Unprotected(offered));
    }

    private void ConfirmReward(CompanyRequest expected)
    {
        if (Interact.IsOpen("Request") || Interact.IsOpen("ContextIconMenu")) return;
        var reward = Interact.Ready(RewardWindow);
        if (reward == null) return;
        if (!RewardMatches(reward)) { Fail(L("The reward window names a different item.")); return; }
        var balance = CompanyMissions.SealBalance();
        var bonus = SealBonus();
        var (result, spend) = CompanyHandover.CheckSeals(expected, hq, Number(reward, 9) ?? 0, bonus, balance?.Room);
        if (result == SealCheck.Unknown || balance == null) { Fail(L("Couldn't verify the officer's seal reward and your available space.")); return; }
        if (result == SealCheck.Full) { SealsToSpend = spend; cap = true; Leave(); return; }
        var button = ((AddonGrandCompanySupplyReward*)reward)->DeliverButton;
        if (!Interact.ButtonReady(button)) return;
        if (!review.Record(this, ActionKind.Company, expected.ItemId, expected.Quantity, before,
                highQuality: hq, client: company, job: expected.JobId, reset: allowance.ToUnixTimeSeconds()))
        {
            Fail(ActionReview.CouldNotRecord);
            return;
        }
        submitted = new(expected, hq, before, balance.Value.Held, bonus);
        verifyWait = "nothing read yet";
        button->ClickAddonButton(reward);
        Enter(Step.Verify, L($"Waiting for the officer to confirm {itemName}"));
    }

    public static int SealBonus()
    {
        var player = Services.Objects.LocalPlayer;
        if (player == null) return -1;
        var bonus = 0;
        foreach (var status in player.StatusList)
        {
            if (status.StatusId == 1078) bonus = Math.Max(bonus, 15); // Priority Seal Allowance
            if (status.StatusId == 414) // Seal Sweetener (I, II or III)
            {
                if (status.Param is not (5 or 10 or 15)) return -1;
                bonus = Math.Max(bonus, status.Param);
            }
        }
        return bonus;
    }

    private bool RewardMatches(AtkUnitBase* addon)
    {
        if (request == null || itemName.Length == 0 || addon->AtkValues == null || addon->AtkValuesCount <= 4) return false;
        var value = addon->AtkValues[4];
        if ((value.Type & AtkValueType.TypeMask) is not (AtkValueType.String or AtkValueType.ConstString) || value.String.Value == null) return false;
        var name = MemoryHelper.ReadSeStringNullTerminated((nint)value.String.Value).TextValue;
        return name.Trim().TrimEnd('\uE03C').TrimEnd().Replace("\u00ad", "") == itemName.Replace("\u00ad", "");
    }

    private static int? Number(AtkUnitBase* addon, int index)
    {
        if (addon->AtkValues == null || index >= addon->AtkValuesCount) return null;
        var value = addon->AtkValues[index];
        return value.Type switch
        {
            AtkValueType.UInt when value.UInt <= int.MaxValue => (int)value.UInt,
            AtkValueType.Int when value.Int >= 0 => value.Int,
            _ => null,
        };
    }

    private bool DismissQuestion(AtkUnitBase* question)
    {
        if (!QuestionShape.AnyFits(Questions.Prompt(), SealQuestion.Value)) return false;
        if (!Interact.ButtonReady(((AddonSelectYesno*)question)->NoButton) || !Dismiss(question)) return true;
        return Questions.Answer(SealQuestion.Value, false) == QuestionAnswer.Answered;
    }
}
