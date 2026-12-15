using System;
using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;
using Provenance.Core.Game;
using Provenance.Core.Logic.Character;
using Provenance.Modules.Levequests.Data;
using Provenance.Modules.Levequests.Logic;

namespace Provenance.Modules.Levequests.Game;

/// <summary>A leve in the journal with its name, as the page lists it.</summary>
internal sealed record JournalEntry(JournalLeve Leve, string Name);

/// <summary>
/// What the game showed about leves at one reading: the allowances and their next refresh, the journal's leves, where
/// each counter's unlock stands, the levels of the crafting classes and Fisher, and the band list of the page's class.
/// Immutable: the page draws it on its own thread.
/// </summary>
internal sealed record LeveSnapshot(ulong Character, int Allowances, DateTimeOffset NextRefresh, IReadOnlyList<JournalEntry> Journal,
    IReadOnlyDictionary<uint, CounterStatus> Counters, IReadOnlyDictionary<uint, int> Levels, uint Job, IReadOnlyList<BandRow> Bands)
{
    public bool CounterOpen(uint counter) => Counters.TryGetValue(counter, out var status) && status.State == UnlockState.Open;
}

/// <summary>Reads the leve state from the game. Framework thread only; read-only.</summary>
internal static unsafe class LeveReader
{
    /// <summary>The classes that take delivery leves: the eight crafting classes and Fisher.</summary>
    public static readonly uint[] Jobs = [.. ClassJobs.Crafters, 18];

    public static LeveSnapshot? Read(ulong character, LeveCatalogue catalogue, uint job)
    {
        var quests = QuestManager.Instance();
        var player = PlayerState.Instance();
        if (quests == null || player == null) return null;

        var journal = new List<JournalEntry>();
        var leveSheet = Services.Data.GetExcelSheet<Leve>();
        foreach (ref var work in quests->LeveQuests)
        {
            if (work.LeveId == 0) continue;
            var id = (uint)work.LeveId;
            var entry = catalogue.Leve(id);
            var name = entry?.Name ?? leveSheet.GetRowOrDefault(id)?.Name.ExtractText() ?? "";
            journal.Add(new JournalEntry(new JournalLeve(id, entry?.Info.Job ?? 0), name));
        }

        var classJobs = Services.Data.GetExcelSheet<ClassJob>();
        var battle = classJobs.Where(j => j.ClassJobCategory.RowId is 30 or 31).Select(j => GameState.JobLevel(j.RowId)).DefaultIfEmpty(0).Max();
        var any = classJobs.Select(j => GameState.JobLevel(j.RowId)).DefaultIfEmpty(0).Max();
        var handOrLand = ClassJobs.Crafters.Concat(ClassJobs.Gatherers).Select(GameState.JobLevel).DefaultIfEmpty(0).Max();
        var counters = new Dictionary<uint, CounterStatus>();
        foreach (var counter in catalogue.Counters.Values)
            counters[counter.Place] = LeveUnlocks.Status(counter.Unlock, Complete, Accepted, classes => classes switch
            {
                UnlockClasses.WarOrMagic => battle,
                UnlockClasses.HandOrLand => handOrLand,
                _ => any,
            });

        var levels = Jobs.ToDictionary(j => j, GameState.JobLevel);
        var level = levels.GetValueOrDefault(job);
        var books = new Dictionary<uint, bool>();
        var bands = LeveBandSummary.For(job, level, catalogue.Listings,
            c => counters.TryGetValue(c, out var s) && s.State == UnlockState.Open,
            leve => Recipe(catalogue.Leve(leve.Id), books, player),
            leve => leve.Slots.GroupBy(s => s.ItemId).All(g => GameState.BagCount(g.Key) >= g.Sum(s => s.Count)));

        var refresh = DateTimeOffset.FromUnixTimeSeconds(QuestManager.GetNextLeveAllowancesUnixTimestamp());
        return new LeveSnapshot(character, quests->NumLeveAllowances, refresh, journal, counters, levels, job, bands);
    }

    private static RecipeState Recipe(LeveEntry? entry, Dictionary<uint, bool> books, PlayerState* player)
    {
        if (entry is not { Craftable: true }) return RecipeState.NoRecipe;
        if (entry.Book == 0) return RecipeState.Ready;
        if (!books.TryGetValue(entry.Book, out var known)) books[entry.Book] = known = player->IsSecretRecipeBookUnlocked(entry.Book);
        return known ? RecipeState.Ready : RecipeState.NeedsBook;
    }

    private static bool Complete(uint quest) => quest > 65536 && QuestManager.IsQuestComplete((ushort)(quest - 65536));

    private static bool Accepted(uint quest)
    {
        var quests = QuestManager.Instance();
        return quest > 65536 && quests != null && quests->IsQuestAccepted((ushort)(quest - 65536));
    }
}
