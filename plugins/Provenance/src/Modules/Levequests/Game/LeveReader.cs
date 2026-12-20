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
/// each counter's unlock stands, the open counters this character can't travel to (<paramref name="OutOfReach"/>), the
/// levels of the crafting classes and Fisher, and the band list of the page's class (only while the page is shown; empty
/// otherwise). Immutable: the page draws it on its own thread.
/// </summary>
internal sealed record LeveSnapshot(ulong Character, int Allowances, DateTimeOffset NextRefresh, IReadOnlyList<JournalEntry> Journal,
    IReadOnlyDictionary<uint, CounterStatus> Counters, IReadOnlyDictionary<uint, int> Levels, uint Job, IReadOnlyList<BandRow> Bands,
    IReadOnlySet<uint> OutOfReach)
{
    /// <summary>A counter not in the list (its place isn't a known levemete's) can't be told.</summary>
    public CounterAccess Access(uint counter) => Counters.TryGetValue(counter, out var status)
        ? LeveUnlocks.WithTrip(LeveUnlocks.Access(status.State), !OutOfReach.Contains(counter)) : CounterAccess.Unknown;
}

/// <summary>Reads the leve state from the game. Framework thread only; read-only.</summary>
internal static unsafe class LeveReader
{
    /// <summary>The classes that take delivery leves: the eight crafting classes and Fisher.</summary>
    public static readonly uint[] Jobs = [.. ClassJobs.Crafters, 18];

    /// <param name="bands">Build the band list of <paramref name="job"/> (the page is shown).</param>
    public static LeveSnapshot? Read(ulong character, LeveCatalogue catalogue, uint job, bool bands, bool largeScale = true)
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
        var handOrLand = ClassJobs.Crafters.Concat(ClassJobs.Gatherers).Select(GameState.JobLevel).DefaultIfEmpty(0).Max();
        var any = Math.Max(battle, handOrLand);
        var counters = new Dictionary<uint, CounterStatus>();
        foreach (var counter in catalogue.Counters.Values)
            counters[counter.Place] = LeveUnlocks.Status(counter.Unlock, Complete, Accepted, classes => classes switch
            {
                UnlockClasses.WarOrMagic => battle,
                UnlockClasses.HandOrLand => handOrLand,
                _ => any,
            });

        var outOfReach = OutOfReach(catalogue, counters);
        var levels = Jobs.ToDictionary(j => j, GameState.JobLevel);
        var level = levels.GetValueOrDefault(job);
        var rows = new List<BandRow>();
        if (bands)
        {
            var books = new Dictionary<uint, bool>();
            var held = new Dictionary<uint, int>();
            rows = LeveBandSummary.For(job, level, catalogue.Listings,
                c => counters.TryGetValue(c, out var s) ? LeveUnlocks.WithTrip(LeveUnlocks.Access(s.State), !outOfReach.Contains(c)) : CounterAccess.Unknown,
                leve => Recipe(catalogue.Leve(leve.Id), books),
                leve => leve.Slots.GroupBy(s => s.ItemId).All(g => Held(held, g.Key) >= g.Sum(s => s.Count)), largeScale);
        }

        var refresh = DateTimeOffset.FromUnixTimeSeconds(QuestManager.GetNextLeveAllowancesUnixTimestamp());
        return new LeveSnapshot(character, quests->NumLeveAllowances, refresh, journal, counters, levels, job, rows, outOfReach);
    }

    /// <summary>
    /// The open counters whose area this character's trip can't reach, by the reach rule (<see cref="Teleporter.WayInto"/>):
    /// not the area it stands in, no unlocked aetheryte or estate there, no attuned aethernet shard leading to it, and no zone
    /// line into it from an area the trip can get to. Every character has its own aetherytes, so a leve
    /// another character can travel to may be out of reach for this one. Nothing is left out while the teleport list hasn't
    /// been read for this character yet.
    /// </summary>
    private static HashSet<uint> OutOfReach(LeveCatalogue catalogue, IReadOnlyDictionary<uint, CounterStatus> counters)
    {
        var far = new HashSet<uint>();
        var unlocked = Teleporter.Unlocked();
        if (unlocked.Count == 0) return far;
        var here = (uint)Services.ClientState.TerritoryType;
        // The border walk's starts once for the whole list (a check on a later trip: never from where the character stands).
        List<Provenance.Core.Logic.Nav.Links.BorderStart>? starts = null;
        foreach (var counter in catalogue.Counters.Values)
        {
            if (counter.Territory == 0 || counter.Territory == here || !counters.TryGetValue(counter.Place, out var status)
                || LeveUnlocks.Access(status.State) is not (CounterAccess.Open or CounterAccess.ProbablyOpen)) continue;
            starts ??= Borders.Starts(unlocked: unlocked);
            if (Teleporter.WayInto(counter.Territory, unlocked: unlocked, starts: starts).Way == Provenance.Core.Logic.Nav.Links.ReachWay.None) far.Add(counter.Place);
        }
        return far;
    }

    /// <summary>Whether the class has the leve's recipes and their book; <paramref name="books"/> keeps what one reading learned.</summary>
    public static RecipeState Recipe(LeveEntry? entry, Dictionary<uint, bool> books)
    {
        if (entry is not { Craftable: true }) return RecipeState.NoRecipe;
        if (entry.Book == 0) return RecipeState.Ready;
        if (!books.TryGetValue(entry.Book, out var known))
        {
            var player = PlayerState.Instance();
            books[entry.Book] = known = player != null && player->IsSecretRecipeBookUnlocked(entry.Book);
        }
        return known ? RecipeState.Ready : RecipeState.NeedsBook;
    }

    private static int Held(Dictionary<uint, int> held, uint item)
    {
        if (!held.TryGetValue(item, out var count)) held[item] = count = GameState.BagCount(item);
        return count;
    }

    private static bool Complete(uint quest) => quest > 65536 && QuestManager.IsQuestComplete((ushort)(quest - 65536));

    private static bool Accepted(uint quest)
    {
        var quests = QuestManager.Instance();
        return quest > 65536 && quests != null && quests->IsQuestAccepted((ushort)(quest - 65536));
    }
}
