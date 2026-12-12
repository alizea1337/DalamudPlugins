using System;
using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using Lumina.Excel.Sheets;
using Provenance.Core.Logic.Character;
using GamePlayerState = FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Data;

/// <summary>
/// Reads levels, gearsets, crafting and gathering stats, master books and folklore tomes of the
/// logged-in character. Framework thread only.
/// </summary>
internal static unsafe class CharacterReader
{
    private const int GearsetCount = 100;
    private const int SoulCrystalSlot = 13;
    private const uint WellFed = 48;
    private const uint Medicated = 49;

    public static CharacterProfile? Read(GameCatalog catalog, CharacterProfile? previous)
    {
        var ps = GamePlayerState.Instance();
        var gearsets = RaptureGearsetModule.Instance();
        if (!Services.PlayerState.IsLoaded || ps == null || gearsets == null) return null;

        var profile = new CharacterProfile
        {
            ContentId = Services.PlayerState.ContentId,
            Name = Services.PlayerState.CharacterName,
            World = Services.PlayerState.HomeWorld.ValueNullable?.Name.ExtractText() ?? "",
            CheckedAtUtc = DateTime.UtcNow,
            LevelPlan = previous?.LevelPlan ?? new(),
            MeldTargets = previous?.MeldTargets ?? new(),
            BaseStats = previous?.BaseStats != null ? new Dictionary<string, int[]>(previous.BaseStats) : new(),
        };

        // The player object is the reliable source for the job being played right now.
        var currentJob = Services.Objects.LocalPlayer?.ClassJob.RowId ?? (uint)ps->CurrentClassJobId;
        profile.CheckedClassJob = currentJob;
        var buffed = Services.Objects.LocalPlayer?.StatusList.Any(st => st.StatusId is WellFed or Medicated) ?? false;
        var notes = new List<string>();

        var owned = OwnedGear();
        var equipped = owned.Where(p => p.Slot >= 0).ToArray();
        if ((ClassJobs.IsCrafter(currentJob) || ClassJobs.IsGatherer(currentJob)) && !equipped.Any(p => p.Slot == 0))
            return null;
        // Measure base stats on the current job first, so the other jobs of its kind can use them.
        int[]? live = null;
        if (ClassJobs.IsCrafter(currentJob) || ClassJobs.IsGatherer(currentJob))
        {
            var d = ClassJobs.Of(currentJob);
            var ids = GearStats.Params(d);
            live = new[] { ps->Attributes[(int)ids[0]], ps->Attributes[(int)ids[1]], ps->Attributes[(int)ids[2]] };
            if (buffed)
            {
                live = null;
                notes.Add(L("Food or medicine is active, so this check didn't measure base stats. Check again without them for exact numbers."));
            }
            else
            {
                var gear = GearStats.Sum(d, equipped);
                profile.BaseStats[CharacterProfile.BaseKey(d, Level(currentJob))] = StatMath.BaseFrom(live, gear);
            }
        }
        else
        {
            notes.Add(L("Switch to a crafter or gatherer before checking to measure base stats; until then, other jobs show gear stats only."));
        }

        foreach (var job in ClassJobs.Crafters.Concat(ClassJobs.Gatherers))
            profile.Jobs.Add(ReadJob(job, gearsets, currentJob, live, profile, catalog, owned, equipped));

        foreach (var book in catalog.MasterBooks)
            if (ps->IsSecretRecipeBookUnlocked(book.Id)) profile.MasterBooks.Add(book.Id);
        foreach (var tome in catalog.FolkloreTomes)
            if (ItemUnlocks.IsLearned(tome.ItemId)) profile.FolkloreTomes.Add(tome.ItemId);

        profile.Note = notes.Count > 0 ? string.Join(" ", notes) : null;
        return profile;
    }

    private static JobStats ReadJob(uint job, RaptureGearsetModule* module, uint currentJob, int[]? live, CharacterProfile profile, GameCatalog catalog,
        List<GearCopy> owned, GearCopy[] equipped)
    {
        var d = ClassJobs.Of(job);
        var stats = new JobStats { ClassJobId = job, Level = Level(job) };
        if (ClassJobs.IsCrafter(job) && catalog.ManipulationQuest.TryGetValue(job, out var quest))
            stats.Manipulation = QuestManager.IsQuestComplete(quest);

        // The highest item level gearset for the job is the one a run would equip.
        var best = -1;
        var count = 0;
        for (var i = 0; i < GearsetCount; i++)
        {
            var e = module->Entries[i];
            if ((e.Flags & RaptureGearsetModule.GearsetFlag.Exists) == 0 || e.ClassJob != job) continue;
            count++;
            // Highest item level wins; on a tie the gearset being worn wins, so it can be measured live.
            if (best < 0 || e.ItemLevel > module->Entries[best].ItemLevel
                || (e.ItemLevel == module->Entries[best].ItemLevel && i == module->CurrentGearsetIndex)) best = i;
        }
        stats.WornGear = job == currentJob && (best < 0 || module->CurrentGearsetIndex == best);
        var pieces = equipped;
        if (best >= 0)
        {
            var entry = module->Entries[best];
            stats.GearsetNumber = best + 1;
            stats.GearsetName = entry.NameString;
            stats.ItemLevel = entry.ItemLevel;
            stats.OtherGearsets = count - 1;
            if (!stats.WornGear) pieces = GearMatcher.Match(SavedPieces(entry), owned);
        }
        else if (!stats.WornGear) return stats;
        stats.Specialist = ClassJobs.IsCrafter(job) && pieces.Any(p => p.Slot == SoulCrystalSlot);
        (stats.MeldGear, stats.MeldGearComplete) = GearStats.ReadMelds(d, pieces);
        var (total, source) = stats.WornGear && live != null ? (live, StatSource.Measured) :
            StatMath.Combine(GearStats.Sum(d, pieces), profile.BaseStats.GetValueOrDefault(CharacterProfile.BaseKey(d, stats.Level)));
        if (best < 0) stats.UnsavedMeldBaseline = new(new(total[0], total[1], total[2]), source);
        else (stats.Stats, stats.Source) = (total, source);
        return stats;
    }

    private static int Level(uint classJob)
    {
        var row = Services.Data.GetExcelSheet<ClassJob>().GetRowOrDefault(classJob);
        return row is { } cj ? Services.PlayerState.GetClassJobLevel(cj) : 0;
    }

    private static List<GearCopy> SavedPieces(RaptureGearsetModule.GearsetEntry entry)
    {
        var pieces = new List<GearCopy>();
        for (var i = 0; i < entry.Items.Length; i++)
        {
            var item = entry.Items[i];
            if (item.ItemId != 0)
                pieces.Add(new(item.ItemId % 1_000_000, item.ItemId >= 1_000_000, item.Materia.ToArray(), item.MateriaGrades.ToArray(), Slot: i));
        }
        return pieces;
    }

    private static readonly InventoryType[] GearContainers =
    {
        InventoryType.EquippedItems,
        InventoryType.ArmoryMainHand, InventoryType.ArmoryOffHand, InventoryType.ArmoryHead, InventoryType.ArmoryBody,
        InventoryType.ArmoryHands, InventoryType.ArmoryWaist, InventoryType.ArmoryLegs, InventoryType.ArmoryFeets,
        InventoryType.ArmoryEar, InventoryType.ArmoryNeck, InventoryType.ArmoryWrist, InventoryType.ArmoryRings,
        InventoryType.ArmorySoulCrystal,
    };

    /// <summary>Each physical copy in the equipped slots or armoury, with an identity for this character check.</summary>
    private static List<GearCopy> OwnedGear()
    {
        var result = new List<GearCopy>();
        var manager = InventoryManager.Instance();
        if (manager == null) return result;
        foreach (var type in GearContainers)
        {
            var container = manager->GetInventoryContainer(type);
            if (container == null || !container->IsLoaded) continue;
            for (var i = 0; i < container->Size; i++)
            {
                var slot = container->GetInventorySlot(i);
                if (slot == null || slot->GetBaseItemId() == 0) continue;
                result.Add(new(slot->GetBaseItemId(), slot->GetFlags().HasFlag(InventoryItem.ItemFlags.HighQuality),
                    slot->Materia.ToArray(), slot->MateriaGrades.ToArray(), result.Count, type == InventoryType.EquippedItems ? i : -1));
            }
        }
        var sameItem = result.ToLookup(p => (p.ItemId, p.Hq));
        return result.Select(p => p with { Copies = sameItem[(p.ItemId, p.Hq)].Count(q => GearMatcher.SameMelds(q, p)) }).ToList();
    }
}
