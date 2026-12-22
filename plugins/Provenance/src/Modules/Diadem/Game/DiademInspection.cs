using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ECommons.Automation.UIInput;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using Provenance.Core.Game;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Modules.Diadem.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Diadem.Game;

/// <summary>Selected resources presented to Flotpassant in the Firmament. ULD: HWDGathererInspection.</summary>
internal sealed unsafe class DiademInspection(Func<int> freeApproved)
{
    private const uint Flotpassant = 1031693, Scrip = 28063;
    private const string Window = "HWDGathereInspect";
    private sealed record Material(uint Raw, uint Approved, int Tab, int Batch, int Scrips, int Points, uint Icon, string RawName, string ApprovedName);
    private static readonly Lazy<Dictionary<uint, Material>> Materials = new(ReadMaterials);
    private static readonly InventoryType[] Bags = [InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4];
    private enum Step { Idle, Travel, Talk, Prepare, Stage, Confirm, Receipt, Closing, Done, Failed }
    private readonly Travel travel = new();
    private uint selected;
    private int allowance;
    private Step step;
    private DateTime deadline, next;
    private bool spoke, viaContext;
    /// <summary>The inspection is complete and only its window is left to close: that never fails it.</summary>
    private bool closingComplete;
    private ApprovedProgress? supply;
    private uint scoringJob;
    private uint windowId;
    private Material? item;
    private InspectionReceipt? receipt;
    private int tabAttempt;
    private InventoryType sourceBag;
    private int sourceSlot;

    public bool Done => step is Step.Done or Step.Failed;
    public string Status { get; private set; } = "";
    public string? Failure { get; private set; }
    public bool SafetyStop { get; private set; }
    public int Approved { get; private set; }
    public int Submitted { get; private set; }
    public static uint ApprovedFor(uint raw) => Materials.Value.GetValueOrDefault(raw)?.Approved ?? 0;
    public static int BatchFor(uint itemId) => Materials.Value.GetValueOrDefault(itemId)?.Batch ?? 0;
    public static int ScripsFor(uint itemId) => Materials.Value.GetValueOrDefault(itemId)?.Scrips ?? 0;
    public static int PointsFor(uint itemId) => Materials.Value.GetValueOrDefault(itemId)?.Points ?? 0;
    public static uint RawFor(uint approved) => Materials.Value.Values.FirstOrDefault(m => m.Approved == approved)?.Raw ?? 0;
    public static bool HasBatch(uint itemId) => BatchFor(itemId) is > 0 and var batch && GameState.BagCount(itemId, false) >= batch;

    private static Dictionary<uint, Material> ReadMaterials()
    {
        var result = new Dictionary<uint, Material>();
        var items = Services.Data.GetExcelSheet<Item>();
        foreach (var category in Services.Data.GetExcelSheet<HWDGathererInspection>())
        {
            if (category.RowId is < 1 or > 3) continue;
            foreach (var entry in category.HWDGathererInspectionData)
            {
                var input = category.RowId == 3 ? entry.FishParameter.ValueNullable?.Item.RowId : entry.RequiredItem.ValueNullable?.Item.RowId;
                if (input is not (> 0 and var id) || entry.AmountRequired == 0 || entry.ItemReceived.RowId == 0 ||
                    items.GetRowOrDefault(id) is not { } raw || entry.ItemReceived.ValueNullable is not { } approved) continue;
                // Reward[1] is the post-restoration reward for a complete set. The former seasonal tier was Reward[0].
                result[id] = new(id, approved.RowId, (int)category.RowId - 1, entry.AmountRequired, entry.Reward[1].ValueNullable?.Scrips ?? 0,
                    entry.Reward[1].ValueNullable?.Points ?? 0, raw.Icon, raw.Name.ExtractText(), approved.Name.ExtractText());
            }
        }
        return result;
    }

    public void Start(uint rawItem, int maximum, uint scoringJob = 0, ApprovedProgress? supply = null)
    {
        Stop();
        Failure = null;
        SafetyStop = false;
        Approved = Submitted = 0;
        this.supply = supply;
        spoke = false;
        windowId = 0;
        selected = rawItem;
        this.scoringJob = scoringJob;
        allowance = InspectionReceipt.Quantity(GameState.BagCount(rawItem, false), maximum, BatchFor(rawItem));
        if (allowance == 0) { Finish(); return; }
        if (!DiademWindows.Ready || DiademWindows.InDuty || Interact.IsOpen(Window))
        { Fail(L("Return to the Firmament and close any open inspection before starting.")); return; }
        deadline = DateTime.UtcNow.AddMinutes(7);
        step = Step.Travel;
        // ENpcBase 1031693 in the Firmament planevent, beside Aurvael.
        travel.GoTo("Flotpassant", Travel.Firmament, new Vector2(-21.2258f, 138.9632f), 3f,
            () => DiademWindows.Npc(Flotpassant)?.Position, -16f, variedEnd: true);
        Status = L("Travelling to Flotpassant");
    }

    public void Tick()
    {
        if (step is Step.Idle or Step.Done or Step.Failed) return;
        var now = DateTime.UtcNow;
        if (closingComplete && (now >= deadline || Services.ClientState.TerritoryType != Travel.Firmament)) { Finish(); return; }
        if (now >= deadline) { Fail(L($"Timed out while {Status.TrimEnd('.').ToLowerInvariant()}.")); return; }
        if (!DiademWindows.Ready) return;
        if (step == Step.Travel)
        {
            travel.Tick();
            Status = travel.Status;
            if (travel.Current == Travel.State.Failed) Fail(travel.Failure ?? L("Could not reach Flotpassant."));
            else if (travel.Current == Travel.State.Arrived) Move(Step.Talk, L("Opening resource control"), 45);
            return;
        }
        if (Services.ClientState.TerritoryType != Travel.Firmament) { Fail(L("The character left the Firmament.")); return; }
        if (now < next) return;
        next = now.AddMilliseconds(450);
        var window = Interact.Ready(Window);
        if (step == Step.Closing)
        {
            if (!Interact.IsOpen(Window)) { Finish(); return; }
            if (window != null && window->Id == windowId && !Scene.Busy && !DiademWindows.AnyDialogue &&
                !Interact.IsOpen("InputNumeric") && !Interact.IsOpen("ContextMenu")) Interact.Close(Window);
            return;
        }
        if (step == Step.Talk) { Talk(window); return; }
        if (step == Step.Receipt && item != null && receipt != null)
        {
            var raw = GameState.BagCount(item.Raw, false);
            var output = GameState.BagCount(item.Approved, false);
            var measureOutput = supply != null;
            var result = measureOutput ? receipt.Measured(raw, output, now) : receipt.Received(raw, output, now);
            if (result is not { } received || !measureOutput && received == 0) return;
            if (received < 0)
            {
                Fail(measureOutput ? L("The inspection did not confirm a gain of approved items. Check your bags.")
                    : L("The bags did not confirm the inspection. Check your resources before restarting."));
                return;
            }
            Approved += received;
            Submitted += receipt.Submitted;
            receipt = null;
            supply?.Record(received, freeApproved());
            if (supply != null ? !supply.AnotherBatch(raw, allowance - Submitted, item.Batch) : scoringJob != 0)
            { Move(Step.Closing, L("Closing the inspection window"), 15); return; }
            if (Submitted >= allowance || !HasBatch(selected)) { CloseComplete(); return; }
            Move(Step.Prepare, L("Selecting the next resource"), 25);
        }
        if (window == null || window->Id != windowId) return;
        if (Interact.IsOpen("SelectYesno")) { Fail(L("Flotpassant is asking for confirmation. Review the inspection and your scrip balance.")); return; }
        if (Scene.Busy) return;
        if (step == Step.Prepare) { Prepare(window); return; }
        if (item == null || ActiveTab(window) != item.Tab) { Fail(L("The selected inspection category changed.")); return; }
        if (step == Step.Stage) Stage(window, item);
        else if (step == Step.Confirm) Confirm(window, item, now);
    }

    private void Talk(AtkUnitBase* window)
    {
        if (!spoke)
        {
            if (window != null || DiademWindows.AnyDialogue || Scene.Busy || DiademWindows.Npc(Flotpassant) is not { } npc) return;
            if (Interact.RefusalOnFoot(npc) is { } reason) { Fail(reason); return; }
            spoke = Interact.With(npc);
            return;
        }
        if (Services.Targets.Target?.BaseId != Flotpassant) return;
        if (window != null)
        {
            windowId = window->Id;
            Move(Step.Prepare, L("Selecting a resource for inspection"), 25);
        }
        else if (!DiademWindows.Choose(DiademWindows.AddonText(13460), DiademWindows.AddonText(13463)) && !Interact.IsOpen("SelectYesno")) Interact.SkipTalk();
    }

    private static int ActiveTab(AtkUnitBase* window)
        => window->AtkValues != null && window->AtkValuesCount >= 2 && window->AtkValues[1].Type is AtkValueType.Int or AtkValueType.UInt
            ? window->AtkValues[1].Int : -1;

    private void Prepare(AtkUnitBase* window)
    {
        var id = selected;
        if (!HasBatch(id) || Submitted >= allowance) { CloseComplete(); return; }
        item = Materials.Value[id];
        if (ActiveTab(window) != item.Tab)
        {
            // Three radio buttons share the same group. Verify the resulting category in AtkValues on the next frame.
            if (tabAttempt > 5) { Fail(L("Flotpassant did not open the selected gathering category.")); return; }
            DiademWindows.Click(window, 3u + (uint)((item.Tab + tabAttempt++) % 3), radio: true);
            return;
        }
        tabAttempt = 0;
        if (ReadRows(window, item, out var staged) != 0)
        {
            DebugLog.Write("diadem", $"[!] inspection found staged rows before staging: {staged ?? "some"}");
            Fail(L("Clear the staged resources before starting this inspection."));
            return;
        }
        viaContext = InspectionReceipt.Quantity(GameState.BagCount(id, false), int.MaxValue, item.Batch) > allowance - Submitted ||
            Materials.Value.Values.Any(m => m.Tab == item.Tab && m.Raw != id && HasBatch(m.Raw));
        if (!viaContext)
        {
            if (DiademWindows.Click(window, 8, 13462)) Move(Step.Confirm, L($"Checking {item.RawName}"), 20);
            return;
        }
        if (Interact.IsOpen("ContextMenu") || Interact.IsOpen("InputNumeric") || !FindStack(item, out sourceBag, out sourceSlot)) return;
        var agent = AgentInventoryContext.Instance();
        if (agent == null) return;
        // Open the normal item menu for this physical stack, scoped to this inspection window.
        agent->OpenForItemSlot(sourceBag, sourceSlot, 0, window->Id);
        Move(Step.Stage, L($"Presenting {item.RawName}"), 18);
    }

    private static bool FindStack(Material item, out InventoryType bag, out int index)
    {
        var inventory = InventoryManager.Instance();
        if (inventory != null)
            foreach (var place in Bags)
            {
                var container = inventory->GetInventoryContainer(place);
                if (container == null || !container->IsLoaded) continue;
                for (var i = 0; i < container->Size; i++)
                {
                    var slot = container->GetInventorySlot(i);
                    if (slot == null || slot->ItemId != item.Raw || slot->IsHighQuality() || slot->IsCollectable() || slot->Quantity < item.Batch) continue;
                    bag = place;
                    index = i;
                    return true;
                }
            }
        bag = InventoryType.Invalid;
        index = -1;
        return false;
    }

    private void Stage(AtkUnitBase* window, Material material)
    {
        var menu = Interact.Ready("ContextMenu");
        if (menu == null)
        {
            if (ReadRows(window, material, out _) > 0) Move(Step.Confirm, L($"Checking {material.RawName}"), 18);
            return;
        }
        var agent = AgentInventoryContext.Instance();
        if (agent == null || agent->OwnerAddonId != window->Id || agent->TargetInventoryId != sourceBag || agent->TargetInventorySlotId != sourceSlot ||
            agent->TargetInventorySlot == null || agent->TargetInventorySlot->ItemId != material.Raw || agent->TargetInventorySlot->IsHighQuality() ||
            agent->TargetInventorySlot->IsCollectable() || menu->AtkValues == null || menu->AtkValuesCount < 9 ||
            menu->AtkValues[0].Type != AtkValueType.UInt || menu->AtkValues[0].UInt is 0 or > 32 || menu->AtkValuesCount < 8 + menu->AtkValues[0].UInt) return;
        var context = new AddonMaster.ContextMenu((nint)menu);
        if (context.ListComponent == null || context.ListItems.Count != context.EntriesCount) return;
        foreach (var entry in context.Entries)
        {
            if (!entry.IsNativeEntry || !entry.Enabled || !MenuText.Same(entry.Text, DiademWindows.AddonText(88))) continue;
            if (entry.Select()) Move(Step.Confirm, L($"Checking {material.RawName}"), 18);
            return;
        }
        Fail(L($"The inventory menu did not offer to hand over {material.RawName}. The other resources are still in your bags."));
    }

    private void Confirm(AtkUnitBase* window, Material material, DateTime now)
    {
        var numeric = (AddonInputNumeric*)Interact.Ready("InputNumeric");
        if (numeric != null)
        {
            if (!viaContext || (numeric->ParentId != windowId && numeric->BlockedParentId != windowId) || numeric->AtkValues == null ||
                numeric->AtkValuesCount < 5 || numeric->AtkValues[3].Type != AtkValueType.UInt ||
                numeric->NumericInput == null || !Interact.ButtonReady(numeric->OkButton)) return;
            var maximum = numeric->AtkValues[3].UInt;
            if (maximum == 0 || maximum > GameState.BagCount(material.Raw, false)) return;
            var amount = InspectionReceipt.Quantity((int)maximum, allowance - Submitted, material.Batch);
            if (amount == 0) { Fail(L("This stack cannot supply another complete inspection set.")); return; }
            numeric->NumericInput->SetValue(amount);
            numeric->OkButton->ClickAddonButton((AtkUnitBase*)numeric);
            return;
        }
        var qty = ReadRows(window, material, out var mismatch);
        if (qty < 0)
        {
            DebugLog.Write("diadem", $"[!] inspection row check failed: {mismatch}; via menu {viaContext}, allowance {allowance - Submitted}, "
                + $"held {GameState.BagCount(material.Raw, false)}");
            Fail(L("The staged items differ from the selected resource. Review the inspection."));
            return;
        }
        if (qty == 0 || qty % material.Batch != 0) return;
        var raw = GameState.BagCount(material.Raw, false);
        if (qty > raw || qty > allowance - Submitted) { Fail(L("The staged quantity exceeds the selected inspection amount.")); return; }
        // Without positive stack selection, repeat the eligibility check immediately before the exchange.
        if (!viaContext && Materials.Value.Values.Any(m => m.Tab == material.Tab && m.Raw != material.Raw && HasBatch(m.Raw)))
        { Fail(L("The contents of your bags changed before inspection.")); return; }
        if (GameState.CurrencyCount(Scrip) + (long)(qty / material.Batch) * material.Scrips > SkybuilderScrips.Cap)
        { Fail(L("Spend some skybuilders’ scrips before inspecting this batch.")); return; }
        if (scoringJob != 0 && GameState.CurrentJob != scoringJob)
        { Fail(L("The selected class changed before the hand-in. Check your items and restart.")); return; }
        var before = new InspectionReceipt(raw, GameState.BagCount(material.Approved, false), qty, now);
        if (!DiademWindows.Click(window, 10, 13463)) return;
        receipt = before;
        Move(Step.Receipt, L("Checking the approved resources in your bags"), 20);
    }

    // The five physical staging slots in HWDGathererInspection.uld share one component. The text group holds
    // the raw name (4), set size (5), quantity (6) and approved name (7). The official restoration guide shows
    // both labels ellipsised. Also check the raw icon and set size, then check the resulting item IDs in the bags.
    // A label the node's width cuts with no ellipsis counts only beside the item's own icon, and only when no other
    // inspection material starts with the same text.
    private static int ReadRows(AtkUnitBase* window, Material material, out string? mismatch)
    {
        mismatch = null;
        var quantity = 0;
        var others = Materials.Value.Values.Where(m => m.Raw != material.Raw).ToArray();
        var rawRivals = others.Select(m => m.RawName).ToArray();
        var approvedRivals = others.Select(m => m.ApprovedName).ToArray();
        for (uint id = 21; id <= 25; id++)
        {
            var row = window->GetComponentByNodeId(id);
            if (row == null) { mismatch = $"row {id} missing"; return -1; }
            var group = row->GetNodeById(3);
            if (group == null) { mismatch = $"row {id} has no text group"; return -1; }
            if (!group->IsVisible()) continue;
            var raw = Label(row, 4);
            var approved = Label(row, 7);
            if (raw.Length == 0 && approved.Length == 0) continue;
            var iconNode = row->GetNodeById(2);
            var drag = iconNode == null ? null : iconNode->GetAsAtkComponentDragDrop();
            var iconMatches = drag != null && drag->GetIconId() == material.Icon;
            if (!iconMatches || !InspectionReceipt.Displayed(raw, material.RawName, iconMatches, rawRivals) ||
                !InspectionReceipt.Displayed(approved, material.ApprovedName, iconMatches, approvedRivals) ||
                InspectionReceipt.SetSize(Label(row, 5)) != material.Batch ||
                Number(row, 6) is not (> 0 and var amount) || amount > 9999)
            {
                // Names here are item names from the game, never player names.
                mismatch = $"row {id}: icon {(drag == null ? "none" : drag->GetIconId().ToString())} vs {material.Icon}, "
                    + $"raw '{raw}' vs '{material.RawName}', approved '{approved}' vs '{material.ApprovedName}', "
                    + $"label 5 '{Label(row, 5)}' vs set {material.Batch}, label 6 '{Label(row, 6)}'";
                return -1;
            }
            quantity += amount;
        }
        return quantity;
    }

    private static string Label(AtkComponentBase* row, uint id)
    {
        var text = row->GetTextNodeById(id);
        return text == null ? "" : text->NodeText.ToString();
    }

    private static int Number(AtkComponentBase* row, uint id)
        => int.TryParse(new string(Label(row, id).Where(char.IsDigit).ToArray()), out var value) ? value : 0;

    private void Move(Step to, string status, int seconds) { step = to; Status = status; deadline = DateTime.UtcNow.AddSeconds(seconds); }

    public void Stop()
    {
        if (step == Step.Travel) travel.Cancel();
        if (step == Step.Talk) Interact.StopApproach();
        if (windowId != 0 && DiademWindows.Ready && !Scene.Busy && !DiademWindows.AnyDialogue &&
            !Interact.IsOpen("InputNumeric") && !Interact.IsOpen("ContextMenu") && Interact.Ready(Window) is var window && window != null && window->Id == windowId)
            Interact.Close(Window);
        step = Step.Idle;
        closingComplete = false;
        windowId = 0;
        item = null;
        receipt = null;
        tabAttempt = 0;
        next = default;
    }

    private void CloseComplete()
    {
        Move(Step.Closing, L("Closing the inspection window"), 15);
        closingComplete = true;
    }

    private void Finish() { Stop(); step = Step.Done; Status = L($"Inspection complete · {Approved} approved"); }
    private void Fail(string reason)
    {
        // After opening or staging, the contents of the window or the receipt may be uncertain.
        SafetyStop = step is not (Step.Travel or Step.Talk) || Interact.IsOpen(Window) || DiademWindows.AnyDialogue;
        Stop();
        step = Step.Failed;
        Status = Failure = reason;
    }
}
