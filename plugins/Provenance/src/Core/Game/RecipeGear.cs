using System;
using System.Collections.Generic;
using ECommons;
using ECommons.Automation;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Crafting;
using Item = Lumina.Excel.Sheets.Item;

namespace Provenance.Core.Game;

/// <summary>RecipeNote can ask for one particular piece of equipment instead of a quantity.
/// We retain values only. The game owns the picker and its list of pieces.</summary>
internal sealed unsafe class RecipeGear
{
    private const int OpenPicker = 11;
    private const ulong PickerResult = 3;
    private readonly GearIngredient choice = new();
    private readonly List<GearCopy> copies = new();
    private readonly bool ordinary;
    private readonly uint recipeId;
    public readonly int Index;
    public readonly uint ItemId;
    public GearStock Stock { get; private set; }
    public bool Manual => choice.Manual;
    public bool TryReopen() => choice.TryReopen();
    public GearNotice Notice => choice.Notice;
    public void IngredientClicked() => choice.ExtendInputDeadline(DateTime.UtcNow);
    public bool PrepareAgain(bool closedLog) => choice.PrepareAgain(closedLog);

    private RecipeGear(uint recipe, int index, Item item)
    {
        recipeId = recipe;
        Index = index;
        ItemId = item.RowId;
        ordinary = item is { Rarity: 1, IsUnique: false, IsUntradable: false, IsIndisposable: false };
    }

    public static RecipeGear? For(RecipeInfo recipe)
    {
        var items = Services.Data.GetExcelSheet<Item>();
        for (var i = 0; i < recipe.Ingredients.Count; i++)
            if (items.GetRowOrDefault(recipe.Ingredients[i].ItemId) is { } item && item.EquipSlotCategory.RowId != 0)
                return new RecipeGear(recipe.RecipeId, i, item);
        return null;
    }

    public GearAction Tick(AtkUnitBase* notebook, RecipeNote.RecipeEntry* entry, (int Nq, int Hq) available, bool requireHq)
    {
        var agent = AgentRecipeNote.Instance();
        var note = (AddonRecipeNote*)notebook;
        if (note == null || !notebook->IsVisible || notebook->Id == 0 || agent == null || agent->GetAddonId() != notebook->Id
            || entry == null || entry->RecipeId != recipeId || Index >= note->Ingredients.Length || Index >= entry->Ingredients.Length)
            return GearAction.Stop;
        ref var ingredient = ref entry->Ingredients[Index];
        ref var row = ref note->Ingredients[Index];
        if (ingredient.ItemId != ItemId || ingredient.Amount != 1 || row.ComponentNode == null ||
            !row.ComponentNode->IsVisible() || row.QuantityUnselectedText == null)
            return GearAction.Stop;

        if (!FindPicker(agent, notebook->Id, out var picker)) return GearAction.Stop;
        var fits = CraftStartCheck.IngredientsFit(1, (ingredient.NQCount, ingredient.HQCount), available,
            CraftStartCheck.PlannedHq(1, available.Hq, requireHq));
        var slot = new GearSlot(recipeId, Index, ItemId, notebook->Id);
        var frame = new GearFrame(slot, copies.ToArray())
        {
            Unselected = row.QuantityUnselectedText->IsVisible(),
            SelectionFits = fits,
            NqAllowed = available.Hq == 0 && available.Nq > 0,
            HighQuality = ingredient.HQCount == 1,
            OtherStorageClear = GameState.EquipmentOnlyInBags(ItemId),
            PickerId = picker == null ? (ushort)0 : picker->Id,
            PickerReady = picker != null && picker->IsVisible && GenericHelpers.IsAddonReady(picker),
            Busy = Scene.Busy,
        };
        var wasManual = choice.Manual;
        var action = choice.Next(frame, DateTime.UtcNow);
        if (action == GearAction.Manual && !wasManual || action == GearAction.Stop)
            DebugLog.Write("crafter", $"equipment row {Index} recipe {recipeId}: picker open {frame.PickerOpen}, ready {frame.PickerReady}, "
                + $"unselected {frame.Unselected}, selected NQ/HQ {ingredient.NQCount}/{ingredient.HQCount}, "
                + $"available {available.Nq}/{available.Hq}, other storage clear {frame.OtherStorageClear}");
        if (action == GearAction.Open)
            Callback.Fire(notebook, false, OpenPicker, Index, (int)ItemId, 0);
        else if (action == GearAction.Select)
            Callback.Fire(picker, true, 0, 0, 0, ItemId);
        return action;
    }

    // Match the exact agent and result event. An unrelated dialogue must never receive this callback.
    private static bool FindPicker(AgentRecipeNote* agent, ushort notebook, out AtkUnitBase* picker)
    {
        picker = null;
        var module = RaptureAtkModule.Instance();
        var manager = RaptureAtkUnitManager.Instance();
        if (module == null || manager == null) return false;
        foreach (var binding in module->AddonCallbackMapping)
        {
            if (binding.Item2.AgentInterface != (AgentInterface*)agent || binding.Item2.EventKind != PickerResult) continue;
            if (binding.Item1 is 0 or > ushort.MaxValue || binding.Item1 == notebook || picker != null) return false;
            picker = manager->GetAddonById((ushort)binding.Item1);
            if (picker == null || picker->Id != binding.Item1) return false;
        }
        return true;
    }

    // Called before checking for missing materials. A readable, empty set is an ordinary shortage.
    public bool Refresh()
    {
        copies.Clear();
        Stock = default;
        var high = 0;
        var inventory = InventoryManager.Instance();
        var sets = RaptureGearsetModule.Instance();
        if (inventory == null || sets == null) return false;
        for (var type = InventoryType.Inventory1; type <= InventoryType.Inventory4; type++)
        {
            var bag = inventory->GetInventoryContainer(type);
            if (bag == null || !bag->IsLoaded || bag->Items == null || bag->Size == 0) return false;
            for (var i = 0; i < bag->Size; i++)
            {
                var piece = bag->GetInventorySlot(i);
                if (piece == null) return false;
                if (piece->ItemId != ItemId) continue;
                if (piece->IsSymbolic || piece->Quantity != 1 || piece->Container != type || piece->Slot != i) return false;
                if (piece->IsHighQuality()) high++;
                var candidate = new GearPiece(ordinary, piece->Flags == InventoryItem.ItemFlags.None, piece->Condition,
                    piece->SpiritbondOrCollectability, piece->Materia.ContainsAnyExcept((ushort)0),
                    piece->Stains.ContainsAnyExcept((byte)0), piece->GlamourId != 0, sets->IsItemRegisteredToGearset(piece));
                var materia = piece->Materia;
                var grades = piece->MateriaGrades;
                copies.Add(new GearCopy((int)type, i, candidate, (byte)piece->Flags, piece->CrafterContentId, piece->GlamourId,
                    (piece->Stains[0], piece->Stains[1]), (materia[0], materia[1], materia[2], materia[3], materia[4]),
                    (grades[0], grades[1], grades[2], grades[3], grades[4])));
            }
        }
        Stock = new(copies.Count - high, high);
        return true;
    }
}
