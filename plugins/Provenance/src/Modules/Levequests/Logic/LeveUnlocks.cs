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
/// A leve counter (by the place that issues its leves) and the quests that open it, its own quest first. The first opens
/// it for certain; any other only probably: the three starter routes of A Realm Reborn standing in for each other is
/// unconfirmed (the sheets tie each counter to its own city's route; the research says any one route does) until a
/// report confirms it. The quests of A Realm Reborn ask for a battle class (read from the quest's class category); the
/// battle part stays the player's. No quest known: whether it is open can't be told.
/// </summary>
internal sealed record CounterUnlock(uint Counter, IReadOnlyList<QuestGate> Quests, bool BattleTrial)
{
    /// <summary>The level its first quest asks for: counters are ordered by it.</summary>
    public int Level => Quests.Count == 0 ? 0 : Quests.Min(q => q.Level);
}

public enum UnlockState { Open, ProbablyOpen, Unknown, Accepted, Available, NeedsQuest, NeedsLevel, NeedsBattleTrial }

/// <summary>
/// What the band list and the offer make of a counter: open, probably open, locked, can't tell, or open but out of the
/// character's reach (no unlocked aetheryte or aethernet shard leads to its area, so a run can't travel there).
/// </summary>
public enum CounterAccess { Open, ProbablyOpen, Locked, Unknown, Unreachable }

/// <summary>Where a counter stands: open, or the quest to do next and what blocks it (a quest missing before it, a level).</summary>
internal readonly record struct CounterStatus(CounterUnlock Counter, UnlockState State, uint Quest, uint Missing, int Level);

internal static class LeveUnlocks
{
    /// <param name="levels">The character's highest level among the classes an unlock quest counts.</param>
    public static CounterStatus Status(CounterUnlock counter, Func<uint, bool> complete, Func<uint, bool> accepted, Func<UnlockClasses, int> levels)
    {
        if (counter.Quests.Count == 0) return new(counter, UnlockState.Unknown, 0, 0, 0);
        var own = counter.Quests[0];
        if (complete(own.Quest)) return new(counter, UnlockState.Open, own.Quest, 0, own.Level);
        if (counter.Quests.FirstOrDefault(q => complete(q.Quest)) is { } done) return new(counter, UnlockState.ProbablyOpen, done.Quest, 0, done.Level);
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

    public static CounterAccess Access(UnlockState state) => state switch
    {
        UnlockState.Open => CounterAccess.Open,
        UnlockState.ProbablyOpen => CounterAccess.ProbablyOpen,
        UnlockState.Unknown => CounterAccess.Unknown,
        _ => CounterAccess.Locked,
    };

    /// <summary>
    /// An open (or probably open) counter whose area the trip can't reach becomes <see cref="CounterAccess.Unreachable"/>;
    /// every other state stays, so a locked counter still reads as locked. Each character has its own aetherytes.
    /// </summary>
    public static CounterAccess WithTrip(CounterAccess access, bool reachable)
        => !reachable && access is CounterAccess.Open or CounterAccess.ProbablyOpen ? CounterAccess.Unreachable : access;

    /// <summary>The counter to unlock next: the lowest one that is locked, or null when none is.</summary>
    public static CounterStatus? Next(IEnumerable<CounterStatus> statuses)
    {
        foreach (var status in statuses.OrderBy(s => s.Counter.Level).ThenBy(s => s.Counter.Counter))
            if (Access(status.State) == CounterAccess.Locked) return status;
        return null;
    }

    private static bool Before(QuestGate quest, Func<uint, bool> complete)
    {
        var previous = quest.Previous.Where(p => p != 0).ToList();
        if (previous.Count == 0) return true;
        return quest.PreviousAny ? previous.Any(complete) : previous.All(complete);
    }
}
