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
using Provenance.Core.Logic.Text;
using Provenance.Modules.GrandCompany.Logic;

namespace Provenance.Modules.GrandCompany.Game;

internal sealed unsafe partial class CompanyOfficer
{
    private static readonly Lazy<IReadOnlyList<QuestionShape>> HighQualityQuestion = new(() => Questions.Addon(102434));
    private static readonly Lazy<IReadOnlyList<QuestionShape>> SealQuestion = new(() => Questions.Addon(4605));
    private static readonly InventoryType[] Bags = [InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4];

    private CompanyRequest? request;
    private DateTimeOffset allowance;
    private string itemName = "";
    private InventoryType bag;
    private short slot;
    private int before;
    private bool hq, answeredQuality;

    public static int HandInQuantity(uint itemId) => Stock(itemId).LargestStack;

    public static CompanyStock Stock(uint itemId)
    {
        if (itemId == 0 || !Services.Framework.IsInFrameworkUpdateThread || !Services.ClientState.IsLoggedIn) return default;
        var inventory = InventoryManager.Instance();
        if (inventory == null) return default;
        var stock = new CompanyStock();
        foreach (var type in Bags)
        {
            var container = inventory->GetInventoryContainer(type);
            if (container == null || !container->IsLoaded) return default;
            for (var i = 0; i < container->Size; i++)
            {
                var item = container->GetInventorySlot(i);
                if (CanOffer(item, itemId)) stock = stock.Add(item->Quantity, item->IsHighQuality());
            }
        }
        return stock;
    }

    private static bool CanOffer(InventoryItem* item, uint itemId)
    {
        if (item == null || item->IsSymbolic || item->ItemId != itemId || item->Quantity <= 0
            || item->Container is < InventoryType.Inventory1 or > InventoryType.Inventory4
            || (item->Flags & InventoryItem.ItemFlags.Collectable) != 0 || item->Materia.ContainsAnyExcept((ushort)0)) return false;
        var gearsets = RaptureGearsetModule.Instance();
        return gearsets != null && !gearsets->IsItemRegisteredToGearset(item);
    }

    public void BeginDelivery(CompanyRequest expected)
    {
        if (!Ready || !WithOfficer() || CompanyMissions.Read() is not { } day || day.Company != company)
        {
            Fail("The officer's delivery list is no longer open.");
            return;
        }
        request = day.Requests.FirstOrDefault(r => r.JobId == expected.JobId);
        if (request == null || request.ItemId != expected.ItemId || request.Quantity != expected.Quantity
            || request.JobId is < 8 or > 18 || request.Seals <= 0)
        {
            Fail("The officer's request changed before the hand-in.");
            return;
        }
        allowance = day.Reset;
        itemName = Services.Data.GetExcelSheet<Item>().GetRowOrDefault(request.ItemId)?.Name.ExtractText() ?? "";
        if (itemName.Length == 0) { Fail("Couldn't read the requested item's name from the game."); return; }
        slot = -1;
        answeredQuality = false;
        lastDismissed = 0;
        OtherPlugins.HoldForHandIn(true);
        holding = true;
        Enter(Step.Tab, $"Finding {itemName} on the officer's list");
    }

    public void TickDelivery()
    {
        if (step == Step.Leave) { TickLeave(); return; }
        if (step is < Step.Tab or > Step.Verify || request == null || !CanTick()) return;
        if (!WithOfficer()) { Fail("The conversation with your personnel officer changed."); return; }
        var serverTime = Framework.GetServerTime();
        if (serverTime <= 0 || serverTime >= allowance.ToUnixTimeSeconds()) { Fail("The company allowance changed. Start again to read today's requests."); return; }
        if (Scene.Busy) return;

        if (Interact.Ready("SelectYesno") is var question && question != null)
        {
            if (step == Step.Verify && QuestionShape.AnyFits(Questions.Prompt(), SealQuestion.Value))
            {
                cap = true;
                Leave();
                if (!DismissQuestion(question)) Fail("Couldn't decline the company's seal-limit warning.");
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
            Fail("A different conversation opened during the hand-in.");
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
                if (Interact.IsOpen(RewardWindow) || Interact.IsOpen("Request") || Interact.IsOpen("ContextIconMenu")) return;
                var day = CompanyMissions.Read();
                if (day == null) return;
                if (day.Company != company || day.Reset != allowance) { Fail("The officer's delivery list changed."); return; }
                if (day.Requests.Any(r => r.JobId == request.JobId) || GameState.BagCount(request.ItemId, hq) > before - request.Quantity) return;
                ReleaseHold();
                Enter(Step.Delivered, $"Delivered {itemName}");
                break;
        }
    }

    private void SelectRow(CompanyRequest expected)
    {
        if (OtherWindow()) { Fail("Another window opened over the officer's delivery list."); return; }
        var list = (AddonGrandCompanySupplyList*)Interact.Ready(BoardWindow);
        if (list == null || list->Id != boardId || CompanyMissions.Read() is not { } day) return;
        if (day.Company != company || day.Reset != allowance || !day.Requests.Contains(expected))
        {
            Fail("The officer's request changed before the item was selected.");
            return;
        }
        var tab = expected.JobId < 16 ? 0 : 1;
        if (list->SelectedTab != tab)
        {
            if (step != Step.Tab) return;
            var button = tab == 0 ? list->SupplyRadioButton : list->ProvisioningRadioButton;
            if (button == null || !Interact.ButtonReady(&button->AtkComponentButton)) return;
            button->ClickRadioButton(&list->AtkUnitBase);
            Enter(Step.Row, $"Waiting for the officer's list for {itemName}");
            return;
        }
        if (list->SupplyProvisioningList == null || list->SupplyProvisioningList->ListLength is not (> 0 and <= 8)) return;
        var count = list->SupplyProvisioningList->ListLength;
        if (tab == 1 && count > 3) return;
        Span<(uint, int)> choices = stackalloc (uint, int)[count];
        for (var i = 0; i < count; i++)
        {
            if (Number(&list->AtkUnitBase, 425 + i) is not { } item || Number(&list->AtkUnitBase, 385 + i) is not { } quantity) return;
            choices[i] = ((uint)item, quantity);
        }
        var row = CompanyHandover.DisplayedRow(choices, expected.ItemId, expected.Quantity);
        if (row < 0) { Fail("Couldn't identify a unique matching row in the officer's list."); return; }
        Callback.Fire(&list->AtkUnitBase, true, 1, row);
        Enter(Step.Request, $"Waiting for the officer to request {itemName}");
    }

    private void FillRequest(CompanyRequest expected)
    {
        var window = Interact.Ready("Request");
        if (window == null) return;
        if (!RequestMatches()) { Fail("The hand-over window asks for a different item or quantity."); return; }
        var trade = AgentNpcTrade.Instance();
        if (trade == null) return;
        if (step == Step.Request)
        {
            if (Interact.IsOpen("ContextIconMenu") || trade->SelectedTurnInSlot >= 0) return;
            Callback.Fire(window, false, 2, 0, 0, 0);
            Enter(Step.Options, $"Choosing {itemName} from your bags");
            return;
        }
        if (step == Step.Options)
        {
            var menu = Interact.Ready("ContextIconMenu");
            if (menu == null || trade->SelectedTurnInSlot != 0 || trade->SelectedTurnInSlotItemOptions is not (> 0 and <= 140)) return;
            var pick = -1;
            for (var i = 0; i < trade->SelectedTurnInSlotItemOptions; i++)
            {
                var item = trade->SelectedTurnInSlotItemOptionValues[i].Value;
                if (!CanOffer(item, expected.ItemId) || item->Quantity < expected.Quantity) continue;
                // HQ raises crafting rewards. Gathered HQ items from older patches have normal rewards.
                var quality = item->IsHighQuality();
                if (pick >= 0 && (expected.JobId < 16 ? !quality || hq : quality || !hq)) continue;
                pick = i;
                bag = item->Container;
                slot = item->Slot;
                hq = quality;
            }
            if (pick < 0) { Fail($"There is no eligible stack of {expected.Quantity} {itemName} in your main bags."); return; }
            before = GameState.BagCount(expected.ItemId, hq);
            Callback.Fire(menu, true, 0, pick, 1021003, 0, 0);
            Enter(Step.Filled, $"Offering {itemName}");
            return;
        }
        if (Interact.IsOpen("ContextIconMenu") || !ItemRequest.CanHandOver) return;
        var inventory = InventoryManager.Instance();
        var container = inventory != null ? inventory->GetInventoryContainer(bag) : null;
        var chosen = container != null && container->IsLoaded && slot >= 0 && slot < container->Size ? container->GetInventorySlot(slot) : null;
        if (!CanOffer(chosen, expected.ItemId) || chosen->IsHighQuality() != hq || chosen->Quantity < expected.Quantity)
        {
            Fail("The selected stack changed before it could be handed over.");
            return;
        }
        if (ItemRequest.HandOver()) Enter(Step.Reward, $"Checking the reward for {itemName}");
    }

    private bool RequestMatches()
    {
        var ui = UIState.Instance();
        if (ui == null || request == null || ui->NpcTrade.Requests.Count != 1) return false;
        ref readonly var asked = ref ui->NpcTrade.Requests.Items[0];
        return asked.ItemId == request.ItemId && asked.RequiredQuantity == request.Quantity && !asked.WantCollectible;
    }

    private void ConfirmReward(CompanyRequest expected)
    {
        if (Interact.IsOpen("Request") || Interact.IsOpen("ContextIconMenu")) return;
        var reward = Interact.Ready(RewardWindow);
        if (reward == null) return;
        if (!RewardMatches(reward)) { Fail("The reward window names a different item."); return; }
        var result = CompanyHandover.CheckSeals(expected.Seals, expected.JobId, hq, Number(reward, 9) ?? 0, SealBonus(), CompanyMissions.SealRoom());
        if (result == SealCheck.Unknown) { Fail("Couldn't verify the officer's seal reward and your available space."); return; }
        if (result == SealCheck.Full) { cap = true; Leave(); return; }
        var button = ((AddonGrandCompanySupplyReward*)reward)->DeliverButton;
        if (!Interact.ButtonReady(button)) return;
        button->ClickAddonButton(reward);
        Enter(Step.Verify, $"Waiting for the officer to confirm {itemName}");
    }

    private static int SealBonus()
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
        if (!Interact.ButtonReady(((AddonSelectYesno*)question)->NoButton) || !DismissOnce(question)) return true;
        return Questions.Answer(SealQuestion.Value, false) == QuestionAnswer.Answered;
    }
}
