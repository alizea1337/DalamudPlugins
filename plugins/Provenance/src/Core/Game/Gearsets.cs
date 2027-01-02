using System;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Crafting;

namespace Provenance.Core.Game;

/// <summary>Whether a gearset is on, and saving a new tool into one without touching the rest of it. Framework thread only.</summary>
internal static unsafe class Gearsets
{
    public static bool CanSave => RaptureGearsetModule.MemberFunctionPointers.UpdateGearset != null;

    /// <summary>An item with glamour, materia or dye.</summary>
    public static bool Protected(InventoryItem* slot) => slot->GlamourId != 0 || slot->Materia.ContainsAnyExcept((ushort)0)
        || slot->Stains.ContainsAnyExcept((byte)0);

    /// <summary>Hand-ins must use a physical, unmodified item and the current character's gearsets.</summary>
    public static bool CanHandIn(InventoryItem* slot, RaptureGearsetModule* sets)
        => sets != null && sets->CharacterContentId != 0 && sets->CharacterContentId == Services.PlayerState.ContentId
            && slot != null && !slot->IsSymbolic && !slot->IsCollectable() && !Protected(slot)
            && !sets->IsItemRegisteredToGearset(slot);

    /// <summary>A gearset holds the item in this quality without materia, dye or glamour, just as it comes from a shop or the crafting log.</summary>
    public static bool Hold(RaptureGearsetModule* sets, uint item, bool high)
    {
        var saved = item + (high ? 1_000_000u : 0);
        for (var i = 0; i < sets->Entries.Length; i++)
        {
            ref var entry = ref sets->Entries[i];
            if (!entry.Flags.HasFlag(RaptureGearsetModule.GearsetFlag.Exists)) continue;
            foreach (ref var piece in entry.Items)
                if (piece.ItemId == saved && piece.GlamourId == 0 && piece.Stain0Id == 0 && piece.Stain1Id == 0
                    && !piece.Materia.ContainsAnyExcept((ushort)0)) return true;
        }
        return false;
    }

    /// <summary>A window that can change gearsets or what is worn is visible (or the list can't be read).</summary>
    public static bool WindowOpen()
    {
        var manager = RaptureAtkUnitManager.Instance();
        if (manager == null) return true;
        ref var units = ref manager->AtkUnitManager.AllLoadedUnitsList;
        if (units.Count > units.Entries.Length) return true;
        for (var i = 0; i < units.Count; ++i)
        {
            var addon = units.Entries[i].Value;
            if (addon != null && addon->IsVisible && GearsetSave.GearsetWindow(addon->NameString)) return true;
        }
        return false;
    }

    // UpdateGearset writes all 14 slots. Never save changes to the rest of the player's gear.
    // https://github.com/aers/FFXIVClientStructs/blob/main/FFXIVClientStructs/FFXIV/Client/UI/Misc/RaptureGearsetModule.cs#L261-L302
    /// <summary>
    /// The set belongs to <paramref name="job"/> and is worn, its saved main hand is still <paramref name="original"/>, the
    /// plain new tool <paramref name="incoming"/> is in the main hand, and every other slot, the glasses and the
    /// hat, weapon and visor settings match the set.
    /// </summary>
    public static bool OnlyMainHandChanged(int index, uint job, uint original, uint incoming)
    {
        var sets = RaptureGearsetModule.Instance();
        var inventory = InventoryManager.Instance();
        var gear = inventory == null ? null : inventory->GetInventoryContainer(InventoryType.EquippedItems);
        if (sets == null || index < 0 || GameState.GearsetJob(index) != job || gear == null || !gear->IsLoaded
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
            if (i == 0 && (slot->ItemId != incoming || slot->IsHighQuality() || slot->IsCollectable() || Protected(slot)))
                return false;
            saved[i] = items[i].ItemId;
            worn[i] = slot->GetBaseItemId() + (slot->IsHighQuality() ? 1_000_000u : 0);
            if (i != 0 && worn[i] != 0 && (items[i].GlamourId != slot->GlamourId
                || items[i].Stain0Id != slot->Stains[0] || items[i].Stain1Id != slot->Stains[1]
                || !items[i].Materia.SequenceEqual(slot->Materia) || !items[i].MateriaGrades.SequenceEqual(slot->MateriaGrades)))
                return false;
        }
        return GearsetSave.OnlyMainHandChanged(index, GameState.CurrentGearset, original, incoming, saved, worn);
    }

    /// <summary>
    /// Saves the set when <see cref="OnlyMainHandChanged"/> holds, the character is on <paramref name="job"/>, no gearset
    /// window is open and no scene plays. Callers check the saved entry on later frames: the native return value isn't
    /// reliable.
    /// </summary>
    // https://ffxiv.wildwolf.dev/api/FFXIVClientStructs.FFXIV.Client.UI.Misc.RaptureGearsetModule.html#FFXIVClientStructs_FFXIV_Client_UI_Misc_RaptureGearsetModule_UpdateGearset_System_Int32_
    public static bool SaveMainHand(int index, uint job, uint original, uint incoming)
    {
        var sets = RaptureGearsetModule.Instance();
        if (!CanSave || sets == null || GameState.CurrentJob != job || !OnlyMainHandChanged(index, job, original, incoming)
            || WindowOpen() || Scene.Busy) return false;
        sets->UpdateGearset(index);
        return true;
    }

    /// <summary>The gearset now chosen is on, or was given long enough to be (<see cref="GearChange.Settled"/>).</summary>
    public static bool Settled(TimeSpan sinceClassChange, out bool allOn)
    {
        var sets = RaptureGearsetModule.Instance();
        var inventory = InventoryManager.Instance();
        var gear = inventory == null ? null : inventory->GetInventoryContainer(InventoryType.EquippedItems);
        var index = GameState.CurrentGearset;
        if (sets == null || index < 0 || gear == null || !gear->IsLoaded || gear->Items == null || gear->Size < 14)
            return GearChange.Settled([], [], sinceClassChange, out allOn);
        var items = sets->Entries[index].Items;
        Span<uint> saved = stackalloc uint[14];
        Span<uint> worn = stackalloc uint[14];
        for (var i = 0; i < worn.Length; i++)
        {
            saved[i] = items[i].ItemId;
            var slot = gear->GetInventorySlot(i);
            worn[i] = slot == null ? 0 : slot->GetBaseItemId() + (slot->IsHighQuality() ? 1_000_000u : 0);
        }
        return GearChange.Settled(saved, worn, sinceClassChange, out allOn);
    }

    /// <summary>The main hand saved in the set (an HQ item as its id plus 1,000,000), or 0.</summary>
    public static uint SavedMainHand(int index)
    {
        var sets = RaptureGearsetModule.Instance();
        return sets == null || index < 0 || index >= 100 ? 0 : sets->Entries[index].Items[0].ItemId;
    }
}
