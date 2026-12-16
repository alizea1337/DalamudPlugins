using System;
using System.Collections.Generic;
using System.Linq;
using ECommons.Automation;
using ECommons.Automation.UIInput;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Quest = Lumina.Excel.Sheets.Quest;
using Provenance.Core.Game;
using Provenance.Core.Game.Quests;
using Provenance.Core.Logic.Scrips;
using Provenance.Core.Workers;
using Provenance.Modules.Relics.Logic;

namespace Provenance.Modules.Relics.Game;

internal static unsafe class RelicWindows
{
    public const string Shop = "CollectablesShop";
    private static readonly HashSet<string> Decisions =
    [
        "Talk", "SelectYesno", "SelectString", "SelectIconString", "SelectOk", "SelectYesnoCountDown",
        "SelectIconString2", "SelectStringCutScene", "CutSceneSelectString", "InputNumeric", "InputString",
        "Request", "ContextIconMenu", "ContextMenu", "JournalAccept", "JournalResult", "Trade",
        "Shop", "InclusionShop", "ShopExchangeItem", "ShopExchangeCurrency", "ShopExchangeItemDialog",
        "ShopExchangeCurrencyDialog", "SatisfactionSupply", "GrandCompanySupplyList", "GuildLeve", Shop,
    ];

    public static bool WithActor(ulong actor)
    {
        var events = EventFramework.Instance();
        if (actor == 0 || events == null) return false;
        var scene = events->SceneGameObjectId.Id;
        return (scene is 0 or 0xE0000000 ? Services.Targets.Target?.GameObjectId : scene) == actor;
    }

    // Focus also catches new modal window types. Check the known prompts even underneath another window.
    public static string? Unexpected(params string[] allowed)
    {
        var manager = RaptureAtkUnitManager.Instance();
        if (manager == null) return "AtkUnitManager";
        ref var units = ref manager->AtkUnitManager.AllLoadedUnitsList;
        ref var focus = ref manager->AtkUnitManager.FocusedUnitsList;
        var seen = new HashSet<string>();
        for (var i = 0; i < units.Count && i < units.Entries.Length; ++i)
        {
            var addon = units.Entries[i].Value;
            if (addon == null || !addon->IsVisible) continue;
            var name = addon->NameString;
            if (name.Length == 0 || name[0] == '_' || name.StartsWith("ChatLog", StringComparison.Ordinal)) continue;
            if (!Decisions.Contains(name))
            {
                var focused = false;
                for (var j = 0; j < focus.Count && j < focus.Entries.Length; ++j)
                    if (focus.Entries[j].Value == addon) { focused = true; break; }
                if (!focused) continue;
            }
            if (!allowed.Contains(name) || !seen.Add(name)) return name;
        }
        if (seen.Contains("SelectString") && seen.Contains("SelectIconString")) return "SelectString";
        return null;
    }

    public static RelicClassChoice? ClassChoice(uint quest)
    {
        var key = Services.Data.GetExcelSheet<Quest>().GetRow(quest).Id.ExtractText();
        var index = key.LastIndexOf('_');
        if (index < 0 || index + 4 > key.Length) return null;
        var shapes = Questions.Raw($"quest/{key.Substring(index + 1, 3)}/{key}", 1, 49, 50, 51);
        return shapes.Count == 3 ? new(shapes[0], shapes[1], shapes[2]) : null;
    }

    public static bool OwnReward(uint quest) => QuestSteps.Script(quest) is { } script
        && QuestSteps.ResultFor(script, out _) == QuestSteps.ResultOwner.This;

    public static uint GearsetTool(int index, uint job)
    {
        var sets = RaptureGearsetModule.Instance();
        return sets == null || GameState.GearsetJob(index) != job ? 0 : sets->Entries[index].Items[0].ItemId;
    }

    public static bool CanUpdateGearsets => RaptureGearsetModule.MemberFunctionPointers.UpdateGearset != null;

    public static bool GearsetUiOpen()
    {
        var manager = RaptureAtkUnitManager.Instance();
        if (manager == null) return true;
        ref var units = ref manager->AtkUnitManager.AllLoadedUnitsList;
        if (units.Count > units.Entries.Length) return true;
        for (var i = 0; i < units.Count; ++i)
        {
            var addon = units.Entries[i].Value;
            if (addon != null && addon->IsVisible && RelicExchange.GearsetWindow(addon->NameString)) return true;
        }
        return false;
    }

    // UpdateGearset writes all 14 slots. Never save changes to the rest of the player's gear.
    // https://github.com/aers/FFXIVClientStructs/blob/main/FFXIVClientStructs/FFXIV/Client/UI/Misc/RaptureGearsetModule.cs#L261-L302
    private static bool CanUpdateSet(RelicRunState state, int index)
    {
        var sets = RaptureGearsetModule.Instance();
        var inventory = InventoryManager.Instance();
        var gear = inventory == null ? null : inventory->GetInventoryContainer(InventoryType.EquippedItems);
        if (sets == null || GameState.GearsetJob(index) != state.Job || gear == null || !gear->IsLoaded
            || gear->Items == null || gear->Size < 14) return false;
        var player = Control.GetLocalPlayer();
        if (player == null) return false;
        ref var entry = ref sets->Entries[index];
        ref var draw = ref player->DrawData;
        if (!entry.GlassesIds.SequenceEqual(draw.GlassesIds)
            || entry.Flags.HasFlag(RaptureGearsetModule.GearsetFlag.HeadgearVisible) != !draw.IsHatHidden
            || entry.Flags.HasFlag(RaptureGearsetModule.GearsetFlag.WeaponsVisible) != !draw.IsWeaponHidden
            || entry.Flags.HasFlag(RaptureGearsetModule.GearsetFlag.VisorEnabled) != draw.IsVisorToggled) return false;
        var items = entry.Items;
        Span<uint> worn = stackalloc uint[14];
        Span<uint> saved = stackalloc uint[14];
        for (var i = 0; i < worn.Length; i++)
        {
            var slot = gear->GetInventorySlot(i);
            if (slot == null || slot->IsSymbolic) return false;
            if (i == 0 && (slot->ItemId != state.Tool || slot->IsHighQuality() || slot->IsCollectable()
                || RelicReader.Protected(slot))) return false;
            saved[i] = items[i].ItemId;
            worn[i] = slot->GetBaseItemId() + (slot->IsHighQuality() ? 1_000_000u : 0);
            if (i != 0 && worn[i] != 0 && (items[i].GlamourId != slot->GlamourId
                || items[i].Stain0Id != slot->Stains[0] || items[i].Stain1Id != slot->Stains[1]
                || !items[i].Materia.SequenceEqual(slot->Materia) || !items[i].MateriaGrades.SequenceEqual(slot->MateriaGrades)))
                return false;
        }
        return RelicExchange.CanUpdate(index, GameState.CurrentGearset, state.Previous, state.Tool, saved, worn);
    }

    public static bool GearsetsSettled(ulong character)
    {
        var sets = RaptureGearsetModule.Instance();
        return sets != null && character != 0 && sets->CharacterContentId == character
            && !sets->GetHasChanges() && !sets->GetIsSavePending();
    }

    // https://ffxiv.wildwolf.dev/api/FFXIVClientStructs.FFXIV.Client.UI.Misc.RaptureGearsetModule.html#FFXIVClientStructs_FFXIV_Client_UI_Misc_RaptureGearsetModule_UpdateGearset_System_Int32_
    public static bool UpdateSet(RelicRunState run, ulong character, int index)
    {
        var sets = RaptureGearsetModule.Instance();
        if (!CanUpdateGearsets || sets == null || !GearsetsSettled(character) || !run.Delivered || run.ManualGearsetUpdate
            || run.GearsetHands?.GetValueOrDefault(index) != run.Previous || GameState.CurrentJob != run.Job
            || !CanUpdateSet(run, index) || GearsetUiOpen() || Scene.Busy) return false;
        // The next frames verify the entry, even if the native return value suggests failure.
        sets->UpdateGearset(index);
        return true;
    }

    public static bool SelectTab(ushort shop, int tab)
    {
        var window = Interact.Ready(Shop);
        if (window == null || window->Id != shop || Scene.Busy) return false;
        Callback.Fire(window, false, 14, (uint)tab);
        return true;
    }

    public static bool SelectRow(ushort shop, uint item)
    {
        var window = Interact.Ready(Shop);
        if (window == null || window->Id != shop || Scene.Busy) return false;
        var tree = Appraiser.ItemTree(window);
        if (Appraiser.RowOf(tree, item) is not { } row) return false;
        tree->SelectItem(row.TreeIndex, dispatchEvent: false);
        if (Scene.Busy) return false;
        Callback.Fire(window, false, 12, row.CallbackIndex);
        return true;
    }

    public static RelicOffer? Trade(ushort shop, RelicTrade trade, bool canSelect, Action record)
    {
        var window = Interact.Ready(Shop);
        if (window == null || window->Id != shop || Scene.Busy) return null;
        var tree = Appraiser.ItemTree(window);
        var item = trade.Source.Item;
        var offered = Appraiser.OfferedItems(window, out var ratings);
        if (tree == null || !AppraisalSelection.CanTrade(item, Appraiser.RowOf(tree, item),
            tree->SelectedItemIndex, offered)) return null;
        // CollectablesShop layout: 28 is the item tree, 31 the list of offered copies, 51 the trade button.
        var list = window->GetComponentListById(31);
        if (list == null || list->ListLength != offered.Count || list->IsUpdatePending || Scene.Busy) return null;
        Span<bool> disabled = stackalloc bool[ratings.Length];
        for (var i = 0; i < ratings.Length; ++i) disabled[i] = list->GetItemDisabledState(i);
        var rendered = ratings.All(trade.Pays) ? null : RowRatings(list);
        var offer = trade.Choose(ratings, list->SelectedItemIndex, disabled, rendered);
        if (offer.Index < 0) return offer;
        if (!offer.CanTrade)
        {
            if (!canSelect || Scene.Busy) return null;
            list->DispatchItemEvent(offer.Index, AtkEventType.ListItemClick);
            return offer;
        }
        var button = new AddonMaster.CollectablesShop(window).TradeButton;
        if (!Interact.ButtonReady(button)) return null;
        record();
        button->ClickAddonButton(window);
        return offer;
    }

    // CollectablesShop. List 31 uses renderer 1016, with the narrow numeric column at text node 3.
    // Off-screen rows can be recycled. An incomplete reading cannot prove which copy will be selected.
    private static int[]? RowRatings(AtkComponentList* list)
    {
        if (list->VirtualTable == null || list->VirtualTable->GetItemRenderer == null) return null;
        var rows = new int[list->ListLength];
        for (var i = 0; i < rows.Length; ++i)
        {
            if (!list->IsItemVisible(i)) return null;
            var renderer = list->GetItemRenderer(i);
            if (renderer == null || renderer->ListItemIndex != i) return null;
            var rating = renderer->GetTextNodeById(3);
            if (rating == null || !int.TryParse(rating->NodeText.ToString(), out rows[i])) return null;
        }
        return rows;
    }
}
