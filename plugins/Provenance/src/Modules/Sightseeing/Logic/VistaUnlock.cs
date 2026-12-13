using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Modules.Sightseeing.Logic;

/// <summary>A quest that unlocks a part of the Sightseeing Log, as its sheet row has it.</summary>
/// <param name="Level">The class level it asks for (the class worn when it's accepted).</param>
/// <param name="Jobs">The classes and jobs that may accept it.</param>
/// <param name="Previous">The quests the game wants done first, in the sheet's order.</param>
/// <param name="AnyPrevious">One of <paramref name="Previous"/> is enough (otherwise all of them).</param>
internal sealed record UnlockQuest(uint QuestId, string Name, int Level, IReadOnlyList<uint> Jobs,
    IReadOnlyList<(uint Id, string Name)> Previous, bool AnyPrevious);

/// <summary>What the character has, read on the framework thread.</summary>
/// <param name="Done">The quests (sheet rows) completed, at least those the unlock quests name.</param>
/// <param name="LevelOf">A class's level (0 when not unlocked).</param>
/// <param name="HasGearset">A gearset is saved for the class (Provenance only changes class by gearset).</param>
/// <param name="WearsGearset">The class worn is a saved gearset, so a change for the quest can be undone afterwards.</param>
/// <param name="PreferredJob">The combat job picked under Settings (0: none): chosen first when a change is needed.</param>
internal sealed record UnlockFacts(bool Completed, bool Accepted, IReadOnlySet<uint> Done, uint CurrentJob,
    Func<uint, int> LevelOf, Func<uint, bool> HasGearset, bool WearsGearset = true, uint PreferredJob = 0);

public enum UnlockCan
{
    Done,
    /// <summary>In the journal: the run carries on from where the quest is.</summary>
    Resume,
    /// <summary>Can be accepted now on the class worn.</summary>
    Go,
    /// <summary>Can be accepted after changing to <see cref="UnlockVerdict.Job"/> (by its gearset).</summary>
    GoAsOther,
    /// <summary>An earlier quest isn't done (<see cref="UnlockVerdict.Quest"/>).</summary>
    NeedsQuest,
    /// <summary>No class with a gearset is at <see cref="UnlockVerdict.Level"/> yet.</summary>
    NeedsLevel,
    /// <summary>
    /// <see cref="UnlockVerdict.Job"/> could take it, but the class worn isn't a saved gearset, so Provenance couldn't change
    /// back afterwards: the player changes class.
    /// </summary>
    ChangeYourself,
}

internal sealed record UnlockVerdict(UnlockCan Can, uint Job = 0, string? Quest = null, uint QuestId = 0, int Level = 0)
{
    public bool CanStart => Can is UnlockCan.Go or UnlockCan.GoAsOther or UnlockCan.Resume;
}

/// <summary>The locked vistas of one unlock quest, in the log's order.</summary>
internal sealed record UnlockGroup(uint QuestId, string QuestName, IReadOnlyList<VistaEntry> Vistas);

/// <summary>An unlock quest with its locked vistas and whether it can be done now.</summary>
internal sealed record UnlockOffer(UnlockGroup Group, UnlockQuest Quest, UnlockVerdict Verdict);

/// <summary>Whether a Sightseeing Log unlock quest can be done now, and the locked vistas grouped by their quest.</summary>
internal static class VistaUnlock
{
    public static UnlockVerdict Judge(UnlockQuest q, UnlockFacts f)
    {
        if (f.Completed) return new(UnlockCan.Done);
        if (f.Accepted) return new(UnlockCan.Resume);
        var previous = q.Previous.Where(p => p.Id != 0).ToList();
        var met = q.AnyPrevious ? previous.Count == 0 || previous.Any(p => f.Done.Contains(p.Id)) : previous.All(p => f.Done.Contains(p.Id));
        if (!met)
        {
            var missing = previous.First(p => !f.Done.Contains(p.Id));
            return new(UnlockCan.NeedsQuest, Quest: missing.Name, QuestId: missing.Id);
        }
        if (q.Jobs.Contains(f.CurrentJob) && f.LevelOf(f.CurrentJob) >= q.Level) return new(UnlockCan.Go, f.CurrentJob);
        // A change is to a combat class only (the step engine fights on the class worn): the combat job picked under
        // Settings when it qualifies, else the highest.
        bool Fits(uint j) => j != f.CurrentJob && Combat(j) && f.LevelOf(j) >= q.Level && f.HasGearset(j);
        var other = q.Jobs.Contains(f.PreferredJob) && Fits(f.PreferredJob) ? f.PreferredJob
            : q.Jobs.Where(Fits).OrderByDescending(f.LevelOf).ThenBy(j => j).FirstOrDefault();
        if (other == 0) return new(UnlockCan.NeedsLevel, Level: q.Level);
        return f.WearsGearset ? new(UnlockCan.GoAsOther, other) : new(UnlockCan.ChangeYourself, other);
    }

    /// <summary>A class that fights: not a crafter or gatherer.</summary>
    public static bool Combat(uint job) => job != 0 && job is not (>= 8 and <= 18);

    public static IReadOnlyList<UnlockGroup> Group(IEnumerable<VistaEntry> entries)
        => entries.Where(e => e.State == VistaState.NeedsQuest).GroupBy(e => e.Spot.QuestId)
            .Select(g => new UnlockGroup(g.Key, g.First().Spot.QuestName, g.ToList())).ToList();
}
