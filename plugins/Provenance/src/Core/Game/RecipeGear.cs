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
    private const uint UnselectedLabel = 1440;
    private readonly string unselectedText;
    private GearReading? lastReading;
    private GearAction? lastAction;
    private readonly GearIngredient choice = new();
    private readonly List<GearCopy> copies = new();
    private readonly bool ordinary;
    private readonly uint recipeId;
    public readonly int Index;
    public readonly uint ItemId;
    public GearStock Stock { get; private set; }
    public bool Manual => choice.Manual;
    public bool Choosing => lastAction is GearAction.Open or GearAction.Select or GearAction.Wait or GearAction.Manual;
    public bool TryReopen() => choice.TryReopen();
    public GearNotice Notice => choice.Notice;
    public void IngredientClicked() => choice.ExtendInputDeadline(DateTime.UtcNow);
    public bool PrepareAgain(bool closedLog) => choice.PrepareAgain(closedLog);
    /// <summary>The row held an HQ piece when the choice was last confirmed (the Ready that lets synthesis start).</summary>
    public bool SelectedHq { get; private set; }

    private RecipeGear(uint recipe, int index, Item item)
    {
        recipeId = recipe;
        Index = index;
        ItemId = item.RowId;
        unselectedText = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Addon>().GetRowOrDefault(UnselectedLabel)?.Text.ExtractText().Trim() ?? "";
        ordinary = item is { Rarity: 1, IsUnique: false, IsUntradable: false, IsIndisposable: false };
    }

    public static RecipeGear? For(RecipeInfo recipe)
        => Slot(recipe) is var (index, item) ? new RecipeGear(recipe.RecipeId, index, item) : null;

    /// <summary>The piece of equipment the recipe takes as an ingredient; 0 when it takes none.</summary>
    public static uint ItemOf(RecipeInfo recipe) => Slot(recipe)?.Item.RowId ?? 0;

    private static (int Index, Item Item)? Slot(RecipeInfo recipe)
    {
        var items = Services.Data.GetExcelSheet<Item>();
        for (var i = 0; i < recipe.Ingredients.Count; i++)
            if (items.GetRowOrDefault(recipe.Ingredients[i].ItemId) is { } item && item.EquipSlotCategory.RowId != 0)
                return (i, item);
        return null;
    }

    private GearReading Read(AtkUnitBase* notebook, RecipeNote.RecipeEntry* entry, bool busy, out AtkUnitBase* picker)
    {
        picker = null;
        if (notebook == null || !notebook->IsVisible || !GenericHelpers.IsAddonReady(notebook))
            return new(busy, GearNotice.NotebookNotReady);
        var agent = AgentRecipeNote.Instance();
        var note = (AddonRecipeNote*)notebook;
        if (notebook->Id == 0 || agent == null || agent->GetAddonId() != notebook->Id
            || entry == null || entry->RecipeId != recipeId || Index >= note->Ingredients.Length || Index >= entry->Ingredients.Length)
            return new(busy, GearNotice.NotebookChanged);
        ref var ingredient = ref entry->Ingredients[Index];
        ref var row = ref note->Ingredients[Index];
        if (ingredient.ItemId != ItemId || ingredient.Amount != 1 || row.ComponentNode == null ||
            !row.ComponentNode->IsVisible() || row.QuantityUnselectedText == null)
            return new(busy, GearNotice.RowChanged);

        if (!FindPicker(agent, notebook->Id, out picker)) return new(busy, GearNotice.PickerChanged);
        var visible = picker != null && picker->IsVisible;
        // The label still reading the localised "Unselected" vetoes the counts (GearReading.RowEmpty); without the Addon
        // text the counts decide alone. Never log the node's text.
        var matches = unselectedText.Length > 0 && row.QuantityUnselectedText->NodeText.ToString().Trim() == unselectedText;
        return new(busy, GearNotice.None, picker == null ? (ushort)0 : picker->Id, visible,
            visible && GenericHelpers.IsAddonReady(picker), row.QuantityUnselectedText->IsVisible(), matches,
            ingredient.NQCount, ingredient.HQCount, ingredient.ItemId);
    }

    public void Observe(AtkUnitBase* notebook, RecipeNote.RecipeEntry* entry, bool busy)
        => Trace(Read(notebook, entry, busy, out _));

    private void Trace(GearReading reading)
    {
        if (reading.ChangeFrom(lastReading) is { } change)
            DebugLog.Write("crafter", $"equipment row {Index} recipe {recipeId}: {change}");
        lastReading = reading;
    }

    /// <param name="runHqUnused">HQ copies of the piece this run crafted and hasn't used (<see cref="RunCraftedHq"/>).</param>
    /// <param name="playersAmong">One of the NQ copies is the player's own and has to stay.</param>
    public GearAction Tick(AtkUnitBase* notebook, RecipeNote.RecipeEntry* entry, (int Nq, int Hq) available, bool requireHq, int runHqUnused = 0,
        bool playersAmong = false)
    {
        var reading = Read(notebook, entry, Scene.Busy, out var picker);
        Trace(reading);
        if (reading.Problem == GearNotice.NotebookNotReady)
        {
            lastAction = choice.NotebookNotReady(DateTime.UtcNow);
            return lastAction.Value;
        }
        if (reading.Problem != GearNotice.None) return Invalid(reading.Problem);
        var slot = new GearSlot(recipeId, Index, reading.Item, notebook->Id);
        var frame = GearFrame.From(slot, copies.ToArray(), reading, available, requireHq, GameState.EquipmentOnlyInBags(ItemId), runHqUnused,
            Services.PlayerState.ContentId, playersAmong);
        var fits = frame.SelectionFits;
        var action = choice.Next(frame, DateTime.UtcNow);
        if (action != lastAction && action != GearAction.Wait)
        {
            var source = action != GearAction.Ready ? "" : choice.AutomaticSelection(reading) ? " (row matches Provenance's selection)" : " (row differs from Provenance's selection or none was sent)";
            DebugLog.Write("crafter", $"equipment ingredient {ItemId}, recipe {recipeId}, slot {Index}: {action}{source} ({Notice}), "
                + $"fits {fits}, available {available.Nq}/{available.Hq}, other storage clear {frame.OtherStorageClear}, plain {frame.Plain}, "
                + $"{frame.Copies.Length} in the bags, {runHqUnused} HQ made by the run and unused");
        }
        lastAction = action;
        if (action == GearAction.Ready) SelectedHq = reading.Hq == 1;
        if (action == GearAction.Open)
            Callback.Fire(notebook, false, OpenPicker, Index, (int)ItemId, 0);
        else if (action == GearAction.Select)
        {
            // Every copy is the same untouched quality (GearFrame.Plain), so the first row is one of them, HQ or not.
            if (frame.RunHq)
                DebugLog.Write("crafter", $"equipment ingredient {ItemId}, recipe {recipeId}, slot {Index}: picking an HQ piece this run crafted "
                                          + $"({frame.Copies.Length} in the bags, {runHqUnused} made by the run and unused)");
            Callback.Fire(picker, true, 0, 0, 0, ItemId);
            // Select is only offered when every candidate has the same safe quality.
            choice.SelectionSent(ItemId, highQuality: !frame.Copies[0].Piece.NormalQuality);
        }
        return action;
    }

    private GearAction Invalid(GearNotice notice)
    {
        DebugLog.Write("crafter", $"equipment ingredient {ItemId}, recipe {recipeId}, slot {Index}: stopped ({notice})");
        lastAction = GearAction.Stop;
        return choice.Stop(notice);
    }

    public void Interrupted(string reason)
    {
        if (!Choosing) return;
        DebugLog.Write("crafter", $"equipment ingredient {ItemId}, recipe {recipeId}, slot {Index}: interrupted during {lastAction} ({reason})");
        lastAction = null;
    }

    // Match the exact agent and result event. An unrelated dialogue must never receive this callback.
    private bool FindPicker(AgentRecipeNote* agent, ushort notebook, out AtkUnitBase* picker)
    {
        picker = null;
        var module = RaptureAtkModule.Instance();
        var manager = RaptureAtkUnitManager.Instance();
        if (module == null || manager == null) return false;
        foreach (var binding in module->AddonCallbackMapping)
        {
            if (binding.Item2.AgentInterface != (AgentInterface*)agent || binding.Item2.EventKind != PickerResult) continue;
            if (binding.Item1 is 0 or > ushort.MaxValue || binding.Item1 == notebook) return false;
            var candidate = manager->GetAddonById((ushort)binding.Item1);
            if (candidate == null && choice.Ignores((ushort)binding.Item1)) continue;
            if (candidate == null || candidate->Id != binding.Item1) return false;
            if (picker != null)
            {
                if (HiddenStale(candidate)) continue;
                if (!HiddenStale(picker)) return false;
            }
            picker = candidate;
        }
        return true;
    }

    private bool HiddenStale(AtkUnitBase* picker)
        => choice.Ignores(picker->Id) && (!picker->IsVisible || !GenericHelpers.IsAddonReady(picker));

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
                    piece->Stains.ContainsAnyExcept((byte)0), piece->GlamourId != 0, sets->IsItemRegisteredToGearset(piece),
                    piece->Flags == InventoryItem.ItemFlags.HighQuality);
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
