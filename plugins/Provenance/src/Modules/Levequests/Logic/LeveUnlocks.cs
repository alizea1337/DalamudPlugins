using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Modules.Levequests.Logic;

/// <summary>Whose level an unlock quest asks for: a battle class, any class, or a crafting or gathering class.</summary>
internal enum UnlockClasses { WarOrMagic, Any, HandOrLand }

/// <summary>
/// One quest that opens a leve counter, as the Quest sheet has it: its level, whose level counts, and the quests before
/// it (all of them, or any one when <paramref name="PreviousAny"/>).
/// </summary>
internal sealed record QuestGate(uint Quest, int Level, UnlockClasses Classes, IReadOnlyList<uint> Previous, bool PreviousAny);

/// <summary>
/// A leve counter (by the place that issues its leves) and the quests that open it: any one of them does (the three
/// starter routes of A Realm Reborn stand in for each other). The quests of A Realm Reborn hold a battle trial, which
/// stays the player's.
/// </summary>
internal sealed record CounterUnlock(uint Counter, IReadOnlyList<QuestGate> Quests, bool BattleTrial)
{
    /// <summary>The level its first quest asks for: counters are ordered by it.</summary>
    public int Level => Quests.Count == 0 ? 0 : Quests.Min(q => q.Level);
}

internal enum UnlockState { Open, Accepted, Available, NeedsQuest, NeedsLevel, NeedsBattleTrial }

/// <summary>Where a counter stands: open, or the quest to do next and what blocks it (a quest missing before it, a level).</summary>
internal readonly record struct CounterStatus(CounterUnlock Counter, UnlockState State, uint Quest, uint Missing, int Level);

internal static class LeveUnlocks
{
    /// <param name="levels">The character's highest level among the classes an unlock quest counts.</param>
    public static CounterStatus Status(CounterUnlock counter, Func<uint, bool> complete, Func<uint, bool> accepted, Func<UnlockClasses, int> levels)
    {
        if (counter.Quests.Count == 0) return new(counter, UnlockState.Open, 0, 0, 0);
        if (counter.Quests.FirstOrDefault(q => complete(q.Quest)) is { } done) return new(counter, UnlockState.Open, done.Quest, 0, done.Level);
        if (counter.Quests.FirstOrDefault(q => accepted(q.Quest)) is { } taken) return new(counter, UnlockState.Accepted, taken.Quest, 0, taken.Level);
        var ready = counter.Quests.FirstOrDefault(q => Before(q, complete));
        if (ready == null)
        {
            var first = counter.Quests[0];
            return new(counter, UnlockState.NeedsQuest, first.Quest, first.Previous.FirstOrDefault(p => p != 0 && !complete(p)), first.Level);
        }
        if (levels(ready.Classes) < ready.Level) return new(counter, UnlockState.NeedsLevel, ready.Quest, 0, ready.Level);
        return new(counter, counter.BattleTrial ? UnlockState.NeedsBattleTrial : UnlockState.Available, ready.Quest, 0, ready.Level);
    }

    /// <summary>The counter to unlock next: the lowest one not yet open, or null when every one is.</summary>
    public static CounterStatus? Next(IEnumerable<CounterStatus> statuses)
    {
        foreach (var status in statuses.OrderBy(s => s.Counter.Level).ThenBy(s => s.Counter.Counter))
            if (status.State != UnlockState.Open) return status;
        return null;
    }

    private static bool Before(QuestGate quest, Func<uint, bool> complete)
    {
        var previous = quest.Previous.Where(p => p != 0).ToList();
        if (previous.Count == 0) return true;
        return quest.PreviousAny ? previous.Any(complete) : previous.All(complete);
    }
}
