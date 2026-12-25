using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using Lumina.Excel.Sheets;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Run;
using GamePlayerState = FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState;

namespace Provenance.Core.Game;

/// <summary>Small reads and actions on the game the crafter and later stages share.</summary>
internal static unsafe class GameState
{
    private const uint WellFed = 48;
    private const uint Medicated = 49;

    public static AreaLoads AreaLoads { get; } = new();

    public static uint CurrentJob => Services.Objects.LocalPlayer?.ClassJob.RowId ?? 0;

    public static bool InDuty => Services.Condition[ConditionFlag.BoundByDuty] ||
        Services.Condition[ConditionFlag.BoundByDuty56] || Services.Condition[ConditionFlag.BoundByDuty95];

    // Take one snapshot on the framework thread. Forecasts and planners only read the published value.
    private static readonly Logic.Timing.ScheduleClock Schedule = new();
    public static void SampleSchedule(bool loggedIn) => Schedule.Sample(loggedIn,
        loggedIn ? FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.GetServerTime() : 0, DateTimeOffset.UtcNow);
    public static DateTimeOffset ScheduleNow => Schedule.At(DateTimeOffset.UtcNow);

    /// <summary>The same frame's schedule in Unix seconds, with a local fallback until the first reading.</summary>
    public static long ServerTime() => ScheduleNow.ToUnixTimeSeconds();

    /// <summary>In the crafting stance (recipe log open or crafting).</summary>
    public static bool InCraftingStance
        => Services.Condition[ConditionFlag.Crafting] || Services.Condition[ConditionFlag.PreparingToCraft] || Services.Condition[ConditionFlag.ExecutingCraftingAction];

    /// <summary>Highest item level gearset saved for a job, or -1.</summary>
    public static int BestGearset(uint classJob)
    {
        var module = RaptureGearsetModule.Instance();
        if (module == null) return -1;
        var best = -1;
        for (var i = 0; i < 100; i++)
        {
            var e = module->Entries[i];
            if ((e.Flags & RaptureGearsetModule.GearsetFlag.Exists) == 0 || e.ClassJob != classJob) continue;
            if (best < 0 || e.ItemLevel > module->Entries[best].ItemLevel) best = i;
        }
        return best;
    }

    /// <summary>The gearset worn now (its index in the list), or -1 when what's worn isn't a saved gearset.</summary>
    public static int CurrentGearset
    {
        get
        {
            var module = RaptureGearsetModule.Instance();
            if (module == null) return -1;
            var i = module->CurrentGearsetIndex;
            return i >= 0 && i < 100 && GearsetJob(i) == CurrentJob && CurrentJob != 0 ? i : -1;
        }
    }

    /// <summary>The class (job) a saved gearset is for, or 0 when there's no gearset at that index.</summary>
    public static uint GearsetJob(int index)
    {
        var module = RaptureGearsetModule.Instance();
        if (module == null || index is < 0 or >= 100) return 0;
        var e = module->Entries[index];
        return (e.Flags & RaptureGearsetModule.GearsetFlag.Exists) == 0 ? 0u : e.ClassJob;
    }

    /// <summary>
    /// The game refuses commands ("Unable to execute command while occupied"): an event, a window's talk or a shop still winding
    /// down (the conditions stay a moment after the window closes), a cutscene, or a scene task.
    /// </summary>
    public static bool Occupied
    {
        get
        {
            var c = Services.Condition;
            return Scene.Busy || c[ConditionFlag.OccupiedInEvent] || c[ConditionFlag.OccupiedInQuestEvent] || c[ConditionFlag.OccupiedInCutSceneEvent]
                || c[ConditionFlag.Occupied] || c[ConditionFlag.Occupied30] || c[ConditionFlag.Occupied33] || c[ConditionFlag.Occupied38]
                || c[ConditionFlag.Occupied39] || c[ConditionFlag.OccupiedSummoningBell];
        }
    }

    public static bool EquipGearset(int index)
    {
        var module = RaptureGearsetModule.Instance();
        return module != null && module->EquipGearset(index, 0) >= 0;
    }

    /// <summary>A piece of gear is on the character now.</summary>
    public static bool Wearing(uint itemId)
    {
        var c = InventoryManager.Instance()->GetInventoryContainer(InventoryType.EquippedItems);
        if (c == null || itemId == 0) return false;
        for (var i = 0; i < c->Size; i++)
            if (c->GetInventorySlot(i) is var slot && slot != null && slot->GetBaseItemId() == itemId) return true;
        return false;
    }

    private static readonly InventoryType[] GearPlaces =
    {
        InventoryType.ArmoryHands, InventoryType.ArmoryBody, InventoryType.ArmoryHead, InventoryType.ArmoryLegs, InventoryType.ArmoryFeets,
        InventoryType.ArmoryWaist, InventoryType.ArmoryEar, InventoryType.ArmoryNeck, InventoryType.ArmoryWrist, InventoryType.ArmoryRings,
        InventoryType.ArmoryMainHand, InventoryType.ArmoryOffHand,
        InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4,
    };

    /// <summary>A duplicate outside the bags makes a recipe picker index ambiguous.
    /// The retired belt slot and soul crystals cannot be inputs to these recipes.</summary>
    public static bool EquipmentOnlyInBags(uint itemId)
    {
        var inventory = InventoryManager.Instance();
        if (inventory == null || !Clear(InventoryType.EquippedItems)) return false;
        foreach (var type in GearPlaces)
        {
            if (type == InventoryType.ArmoryWaist || type is >= InventoryType.Inventory1 and <= InventoryType.Inventory4) continue;
            if (!Clear(type)) return false;
        }
        return true;

        bool Clear(InventoryType type)
        {
            var container = inventory->GetInventoryContainer(type);
            if (container == null || !container->IsLoaded || container->Items == null || container->Size == 0) return false;
            for (var i = 0; i < container->Size; i++)
            {
                var piece = container->GetInventorySlot(i);
                if (piece == null || piece->GetBaseItemId() == itemId) return false;
            }
            return true;
        }
    }

    /// <summary>
    /// Puts on a piece of gear from the armoury chest or the bags, as dragging it onto its slot does (the piece it
    /// replaces goes to the armoury chest). False when it isn't found or has no slot.
    /// </summary>
    public static bool Equip(uint itemId)
    {
        var inv = InventoryManager.Instance();
        var row = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(itemId);
        if (inv == null || row?.EquipSlotCategory.ValueNullable is not { } category) return false;
        // The equipped items' slots, in the game's order.
        var slot = category.MainHand > 0 ? 0 : category.OffHand > 0 ? 1 : category.Head > 0 ? 2 : category.Body > 0 ? 3 : category.Gloves > 0 ? 4
            : category.Waist > 0 ? 5 : category.Legs > 0 ? 6 : category.Feet > 0 ? 7 : category.Ears > 0 ? 8 : category.Neck > 0 ? 9
            : category.Wrists > 0 ? 10 : category.FingerR > 0 ? 11 : category.FingerL > 0 ? 12 : -1;
        if (slot < 0) return false;
        foreach (var place in GearPlaces)
        {
            var c = inv->GetInventoryContainer(place);
            if (c == null || !c->IsLoaded) continue;
            for (var i = 0; i < c->Size; i++)
            {
                var s = c->GetInventorySlot(i);
                if (s == null || s->GetBaseItemId() != itemId) continue;
                inv->MoveItemSlot(place, (ushort)i, InventoryType.EquippedItems, (ushort)slot, true);
                return true;
            }
        }
        return false;
    }

    /// <summary>[primary, secondary, points] as the game shows them now, food and medicine included.</summary>
    public static int[] LiveStats(Discipline d)
    {
        var ps = GamePlayerState.Instance();
        var ids = d == Discipline.Hand ? new[] { 70, 71, 11 } : new[] { 72, 73, 10 };
        return ps == null ? new int[3] : ids.Select(i => ps->Attributes[i]).ToArray();
    }

    // MaxExpansion is the highest licensed ExVersion row. ARR caps at 50, each expansion adds ten levels.
    public static int CraftingAndGatheringLevelCap
    {
        get
        {
            var player = GamePlayerState.Instance();
            return player == null ? Logic.Character.ClassLevelPlan.LevelCap
                : Math.Min(Logic.Character.ClassLevelPlan.LevelCap, 50 + 10 * (int)player->MaxExpansion);
        }
    }

    public static int JobLevel(uint classJob) => Data.PlanService.JobLevel(classJob);

    /// <summary>The soul crystal slot holds a specialist soul.</summary>
    /// <summary>
    /// Crafter's Delineation: each specialist action (Careful Observation, Heart and Soul, Quick Innovation) uses one;
    /// without any the game refuses them ("Cannot execute at this time"), soul crystal or not. Fact from Artisan (BSD-3),
    /// seen in a live log: both refused with the crystal equipped.
    /// </summary>
    public const uint Delineation = 28724;

    /// <summary>Crafter's Delineations in the bags.</summary>
    public static int Delineations => BagCount(Delineation);

    public static bool SpecialistEquipped()
    {
        var c = InventoryManager.Instance()->GetInventoryContainer(InventoryType.EquippedItems);
        if (c == null || c->Size <= 13) return false;
        var slot = c->GetInventorySlot(13);
        return slot != null && slot->GetBaseItemId() != 0;
    }

    /// <summary>Lowest condition of any equipped piece, in percent (0–100+).</summary>
    public static float LowestGearCondition()
    {
        var c = InventoryManager.Instance()->GetInventoryContainer(InventoryType.EquippedItems);
        if (c == null) return 100;
        var lowest = float.MaxValue;
        for (var i = 0; i < c->Size; i++)
        {
            var slot = c->GetInventorySlot(i);
            if (slot == null || slot->GetBaseItemId() == 0 || i == 13) continue;
            lowest = Math.Min(lowest, slot->Condition / 300f);
        }
        return lowest == float.MaxValue ? 100 : lowest;
    }

    /// <summary>Seconds left on the selected food or medicine at the requested quality or better.</summary>
    public static float BuffSecondsLeft(ConsumableInfo item, bool requireHq)
    {
        var id = item.Kind == ConsumableKind.Medicine ? Medicated : WellFed;
        var status = Services.Objects.LocalPlayer?.StatusList.FirstOrDefault(s => s.StatusId == id && item.MatchesEffect(s.Param, requireHq));
        return status?.RemainingTime ?? 0;
    }

    /// <summary>NQ + HQ count in the main bags (including crystals).</summary>
    /// <summary>
    /// The item can be high quality. Raphael counts HQ ingredients only over the ones that can (its recipe data drops the
    /// others), so the amounts it's given must skip them.
    /// </summary>
    public static bool CanBeHq(uint itemId)
        => Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(itemId)?.CanBeHq == true;

    public static int BagCount(uint itemId)
    {
        var inv = InventoryManager.Instance();
        // The Cosmopouch too: a Cosmic Exploration mission's supplies and catches (its bait, the fish) live there.
        return inv == null ? 0 : inv->GetInventoryItemCount(itemId, false, false, false, 0) + inv->GetInventoryItemCount(itemId, true, false, false, 0) + PouchCount(itemId);
    }

    /// <summary>How many of an item fit in one bag slot; 1 for gear and for an item that can't be read.</summary>
    public static int StackSize(uint itemId)
        => (int)Math.Max(1, Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(itemId)?.StackSize ?? 1);

    /// <summary>As <see cref="BagCount(uint)"/> with the Armoury Chest: where the game puts newly bought gear unless the player changed its setting.</summary>
    public static int ReceivedCount(uint itemId)
    {
        var inv = InventoryManager.Instance();
        return inv == null ? 0 : inv->GetInventoryItemCount(itemId, false, false, true, 0) + inv->GetInventoryItemCount(itemId, true, false, true, 0) + PouchCount(itemId);
    }

    /// <summary>How many of an item lie in the Armoury Chest, where crafting and hand-ins don't take them from.</summary>
    public static int ArmouryCount(uint itemId) => ReceivedCount(itemId) - BagCount(itemId);

    /// <summary>How many of an item the Cosmopouch holds (Cosmic Exploration missions keep their items there; empty otherwise).</summary>
    public static int PouchCount(uint itemId)
    {
        var inv = InventoryManager.Instance();
        if (inv == null) return 0;
        var total = 0;
        foreach (var type in new[] { InventoryType.Cosmopouch1, InventoryType.Cosmopouch2 })
        {
            var container = inv->GetInventoryContainer(type);
            if (container == null || !container->IsLoaded) continue;
            for (var i = 0; i < container->Size; i++)
            {
                var slot = container->GetInventorySlot(i);
                if (slot != null && slot->ItemId == itemId) total += slot->Quantity;
            }
        }
        return total;
    }

    private static readonly Lazy<HashSet<uint>> GatheredCollectables = new(() =>
    {
        var items = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Item>();
        var set = new HashSet<uint>();
        foreach (var gi in Services.Data.GetExcelSheet<Lumina.Excel.Sheets.GatheringItem>())
            if (gi.Item.RowId is > 0 and < 1_000_000 && items.GetRowOrDefault(gi.Item.RowId) is { IsCollectable: true })
                set.Add(gi.Item.RowId);
        return set;
    });

    /// <summary>
    /// Items a gathering node hands out as collectables: every gathered item that is a collectable
    /// (the Rarefied ones, custom delivery and quest items, aethersand sources such as Fire Moraine).
    /// No item is gathered both ways, whatever its stack size. Fish aren't included.
    /// </summary>
    public static bool GatheredAsCollectable(uint itemId) => GatheredCollectables.Value.Contains(itemId);

    /// <summary>
    /// What a run counts as gathered: normal-quality items in the main bags, and for items nodes hand
    /// out as collectables, the collectables (any collectability).
    /// </summary>
    public static int GatheredInBags(uint itemId)
        => BagCount(itemId, false) + (GatheredAsCollectable(itemId) ? Collectables(itemId).Count : 0);

    /// <summary>Collectability of each collectable of an item in the main bags (collectables don't count as normal items).</summary>
    public static List<int> Collectables(uint itemId)
    {
        var result = new List<int>();
        var inv = InventoryManager.Instance();
        if (inv == null) return result;
        foreach (var bag in new[] { InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4 })
        {
            var c = inv->GetInventoryContainer(bag);
            if (c == null) continue;
            for (var i = 0; i < c->Size; i++)
            {
                var slot = c->GetInventorySlot(i);
                if (slot == null || slot->GetBaseItemId() != itemId || !slot->IsCollectable()) continue;
                for (var n = 0; n < Math.Max(1, (int)slot->GetQuantity()); n++) result.Add(slot->GetCollectability());
            }
        }
        return result;
    }

    /// <summary>Scrips, tokens and other exchange currencies: the currency tab or the bags, whichever holds them.</summary>
    public static int CurrencyCount(uint itemId)
    {
        var inv = InventoryManager.Instance();
        if (inv == null) return 0;
        return Math.Max(inv->GetItemCountInContainer(itemId, InventoryType.Currency, false, 0), inv->GetInventoryItemCount(itemId, false, false, false, 0));
    }

    public static int BagCount(uint itemId, bool hq)
    {
        var inv = InventoryManager.Instance();
        return inv == null ? 0 : inv->GetInventoryItemCount(itemId, hq, false, false, 0);
    }

    /// <summary>Uses an item from the bags (food, medicine). HQ items are addressed as id + 1,000,000.</summary>
    public static bool UseItem(uint itemId, bool hq)
        => ActionManager.Instance()->UseAction(ActionType.Item, ItemActionId(itemId, hq), 0xE000_0000, 65535);

    public static uint ItemActionId(uint itemId, bool hq) => hq ? itemId + 1_000_000 : itemId;

    /// <summary>
    /// What keeps the character from using an item now (a cast or the lock after one, an event, a scene, a loading
    /// screen, crafting or gathering); <see cref="ItemBusy.None"/> when nothing does. The game drops a use sent
    /// meanwhile without a word.
    /// </summary>
    public static ItemBusy ItemUseBlocker()
    {
        var c = Services.Condition;
        if (Services.Objects.LocalPlayer is not { } me) return ItemBusy.Loading;
        // The condition and the character's own cast bar: either one alone has lagged a frame behind the other.
        if (c[ConditionFlag.Casting] || c[ConditionFlag.Casting87] || me.IsCasting) return ItemBusy.Casting;
        var am = ActionManager.Instance();
        if (am != null && am->AnimationLock > 0) return ItemBusy.ActionLock;
        if (Scene.Busy) return ItemBusy.Scene;
        if (c[ConditionFlag.BetweenAreas] || c[ConditionFlag.BetweenAreas51]) return ItemBusy.Loading;
        if (c[ConditionFlag.OccupiedInEvent] || c[ConditionFlag.OccupiedInQuestEvent] || c[ConditionFlag.OccupiedInCutSceneEvent]) return ItemBusy.Event;
        if (c[ConditionFlag.Occupied] || c[ConditionFlag.Occupied39]) return ItemBusy.Occupied;
        if (InCraftingStance) return ItemBusy.Crafting;
        if (c[ConditionFlag.Gathering] || c[ConditionFlag.ExecutingGatheringAction]) return ItemBusy.Gathering;
        return ItemBusy.None;
    }

    /// <summary>The game's own text for a LogMessage id (an action's refusal), in the game's language; null when there's none.</summary>
    public static string? LogMessageText(uint id)
    {
        if (id == 0) return null;
        try
        {
            var text = Services.Data.GetExcelSheet<LogMessage>().GetRowOrDefault(id)?.Text.ExtractText();
            return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static bool CanUse(ActionType type, uint id) => ActionManager.Instance()->GetActionStatus(type, id) == 0;

    /// <summary>Why the game won't take an action right now (0: it would), for the log.</summary>
    public static uint ActionStatus(ActionType type, uint id) => ActionManager.Instance()->GetActionStatus(type, id);

    public static bool Use(ActionType type, uint id) => ActionManager.Instance()->UseAction(type, id);
}

/// <summary>What keeps the character from using an item (<see cref="GameState.ItemUseBlocker"/>).</summary>
internal enum ItemBusy
{
    None,
    Casting,
    ActionLock,
    Scene,
    Loading,
    Event,
    Occupied,
    Crafting,
    Gathering,
}
