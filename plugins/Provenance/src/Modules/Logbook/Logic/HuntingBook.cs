using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Combat;

namespace Provenance.Modules.Logbook.Logic;

/// <summary>MonsterNote rows are grouped by *class* or Grand Company. The manager indexes them by slot.</summary>
internal sealed record HuntingBook(int Slot, string Name)
{
    public bool Company => Slot is >= 8 and <= 10;
    public int Ranks => Company ? 3 : 5;
    public uint Class => Slot switch { >= 0 and <= 6 => (uint)Slot + 1, 7 => 26, 11 => 29, _ => 0 };
    public uint First(int rank) => (Company ? (uint)(Slot - 7) * 1000000 : Class * 10000) + (uint)rank * 10 + 1;

    /// <summary>Use the worn job when it belongs to the class, otherwise its job gearset or the starting class.</summary>
    public uint Job(uint equipped, uint preferred, Func<uint, bool> available)
    {
        if (Company) return available(equipped) ? equipped : available(preferred) ? preferred : 0;
        var job = Class switch { 26 => 27u, 29 => 30u, _ => Class + 18 };
        if ((equipped == Class || equipped == job || Class == 26 && equipped == 28) && available(equipped)) return equipped;
        if (available(job)) return job;
        if (Class == 26 && available(28)) return 28;
        return available(Class) ? Class : 0;
    }

    public static bool Ready(ReadOnlySpan<(int Index, int Rank, bool Any)> slots)
    {
        if (slots.Length != 12) return false;
        var initialised = false;
        for (var i = 0; i < slots.Length; i++)
        {
            var (index, rank, any) = slots[i];
            if (index == 0 && rank == 0 && !any) continue;
            if (index != i || rank < 0 || rank > (i is >= 8 and <= 10 ? 3 : 5)) return false;
            if (i != 0) initialised = true;
        }
        return initialised;
    }

    // Before the game fills the log the entire array can be zero, including the Gladiator slot's (valid) index.
    public HuntingSlot? Snapshot(bool initialised, int index, int rank, ReadOnlySpan<byte> counts)
        => initialised && Slot is >= 0 and < 12 && index == Slot && rank >= 0 && rank <= Ranks && counts.Length == 40
            ? new(this, rank, counts.ToArray()) : null;
}

internal enum HuntControl { Ready, Wait, KnockedOut }

internal static class HuntHealth
{
    // Stun rows from the Status sheet. Other debuffs can leave the character free to fight.
    public static bool IsStun(uint id) => id is 2 or 142 or 149 or 201 or 1343 or 1513 or 1521 or 1522 or 2656 or
        2953 or 3408 or 3465 or 4163 or 4374 or 4378 or 4433 or 5043 or 5411 or 5803;

    public static HuntControl Check(uint hp, bool dead, bool stunned)
        => hp == 0 ? HuntControl.KnockedOut : stunned ? HuntControl.Wait
            : dead ? HuntControl.KnockedOut : HuntControl.Ready;
}

internal enum HuntingPlace { Unknown, Duty, Fate, Flag, Field }

/// <summary>One of the areas a monster spawns in, as the shipped table has them (level 0: not known).</summary>
internal readonly record struct HuntingSpawn(uint Territory, Vector2 Position, float Radius, int Level);

internal sealed record HuntingArea(string Name, HuntingPlace Place, uint Territory = 0, Vector2 Position = default,
    int Level = 0, float? Height = null)
{
    public bool CanVisit => Place is HuntingPlace.Flag or HuntingPlace.Field && Territory > 0 &&
        Math.Abs(Position.X) < 1024 && Math.Abs(Position.Y) < 1024;
    public int Minimum(int rank) => Math.Max(rank * 10, Level + 2);
    public bool CanHunt(int rank, int jobLevel)
        => CanVisit && Place == HuntingPlace.Field && Level > 0 && jobLevel >= Minimum(rank);
    // The table's level chooses the area. The monster itself only has to stand two levels below the character.
    public bool CanEngage(int rank, int currentLevel, uint territory, int actualLevel, bool inFate)
        => !inFate && Territory == territory && actualLevel > 0 && actualLevel <= currentLevel - 2 && CanHunt(rank, currentLevel);

    // A FATE's monster is never a mark, but one that attacks is fought off like any other.
    public HuntEnemy Enemy(bool matches, int rank, int level, uint territory, int actualLevel, bool inFate)
        => matches && CanEngage(rank, level, territory, actualLevel, inFate) ? HuntEnemy.Mark : HuntEnemy.Other;
}

internal sealed record HuntingTarget(uint Row, int Index, uint Npc, string Entry, string Name, int Needed,
    IReadOnlyList<HuntingArea> Areas);

internal sealed record HuntingMark(HuntingTarget Target, int Kills)
{
    public int Remaining => Target.Needed - Kills;
}

/// <summary>Only the current rank has counters. A new rank confirms the old rank even if its counters have reset.</summary>
internal sealed record HuntingSlot(HuntingBook Book, int Rank, byte[] Counts)
{
    public int? Credit(HuntingTarget target)
    {
        if (target.Row < Book.First(0) || target.Row >= Book.First(Book.Ranks) ||
            target.Index is < 0 or >= 4 || target.Needed <= 0) return null;
        if (target.Row < Book.First(Rank)) return target.Needed;
        if (target.Row >= Book.First(Rank + 1)) return null;
        int count = Counts[(int)(target.Row - Book.First(Rank)) * 4 + target.Index];
        return count <= target.Needed ? count : null;
    }

    public IReadOnlyList<HuntingMark> Open(IEnumerable<HuntingTarget> targets)
        => targets.Select(t => (Target: t, Kills: Credit(t)))
            .Where(x => x.Kills < x.Target.Needed).Select(x => new HuntingMark(x.Target, x.Kills!.Value)).ToArray();
}

internal enum HuntingState { Working, Credited, Unread, Unavailable, Stalled }

/// <summary>Count only progress in the selected slot. Two fights without credit or six minutes without progress end it.</summary>
/// <param name="further">
/// Spawn areas searched besides the first: each lengthens a search that finds nothing, so every limit is a minute longer for it, and
/// what a credited kill leaves the trip one more, for the way back to the area that gave it.
/// </param>
internal sealed class HuntingCredit(int initial, int needed, int further = 0)
{
    public int Count { get; private set; } = initial;
    private int? atLastCredit = 0;
    private DateTimeOffset? unreadSince;
    private DateTimeOffset? changed;

    /// <summary>A credited kill leaves the trip at least this long for the next one.</summary>
    private readonly TimeSpan afterCredit = TimeSpan.FromMinutes(further > 0 ? 6 + further : 5);
    private readonly TimeSpan withoutCredit = TimeSpan.FromMinutes(6 + further);

    /// <summary>When a trip that starts now has to be over.</summary>
    public DateTimeOffset Deadline(DateTimeOffset start) => start.AddMinutes(10 + further);

    /// <summary>
    /// When the trip has to be over: later than <paramref name="deadline"/> only when the count has risen from
    /// <paramref name="before"/>. The target needs a set number of kills, so this ends.
    /// </summary>
    public DateTimeOffset Deadline(DateTimeOffset deadline, int before, DateTimeOffset now)
        => Count > before && now + afterCredit > deadline ? now + afterCredit : deadline;

    public void ResumeAfterStun(TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero) return;
        changed += duration;
        unreadSince += duration;
    }

    public HuntingState Check(int? kills, int? fights, DateTimeOffset now, bool engaged = false)
    {
        // Gear, travel and unrelated attackers use only the overall trip deadline.
        if (engaged || fights > 0) changed ??= now;
        if (kills == null || kills < Count || kills > needed)
        {
            unreadSince ??= now;
            return now - unreadSince >= TimeSpan.FromSeconds(5) ? HuntingState.Unavailable : HuntingState.Unread;
        }
        unreadSince = null;
        if (kills > Count)
        {
            Count = kills.Value;
            // The log can credit the kill before the hunter sees the corpse. Take the baseline after loot.
            atLastCredit = engaged ? null : fights;
            if (changed.HasValue) changed = now;
        }
        if (Count == needed) return HuntingState.Credited;
        if (fights == null) return HuntingState.Working; // Travel only, or waiting for the last fight to settle.
        if (!engaged) atLastCredit ??= fights;
        // The hunter bounds the fight under way: the time without credit doesn't end it halfway.
        return fights - atLastCredit >= 2 || !engaged && now - changed >= withoutCredit
            ? HuntingState.Stalled : HuntingState.Working;
    }
}

/// <summary>What a whole-book hunt works through: each open target with the area to hunt it in at this job's level.</summary>
internal static class HuntingPlan
{
    public static bool CanDefendBetweenEntries(bool whole, uint job, uint equipped)
        => whole && job != 0 && job == equipped;

    // A new entry must not grant an attacker another full defence deadline.
    public static bool HoldAfterFailure(bool whole, bool unsafeToContinue, bool stillInCombat)
        => whole && (unsafeToContinue || stillInCombat);

    /// <summary>
    /// The area to hunt the target in at this rank, or null when none (a dungeon, a FATE, too low, unknown). Of several: the one
    /// in the zone the character is in (<paramref name="here"/>), else the first in the log's order. One whose zone
    /// <paramref name="canReach"/> rules out is taken only when there is no other, so the trip says what is in the way.
    /// </summary>
    public static HuntingArea? Area(HuntingTarget target, int rank, int level, Func<uint, bool>? canReach = null, uint here = 0,
        Vector2? from = null)
    {
        HuntingArea? first = null, reachable = null, local = null;
        foreach (var area in target.Areas)
        {
            if (!area.CanHunt(rank, level)) continue;
            first ??= area;
            if (canReach?.Invoke(area.Territory) == false) continue;
            if (area.Territory == here && (local == null || from is { } p &&
                Vector2.DistanceSquared(p, area.Position) < Vector2.DistanceSquared(p, local.Position))) local = area;
            reachable ??= area;
        }
        return local ?? reachable ?? first;
    }

    /// <summary>The open targets that can be hunted now, in the log's order; none without a combat job.</summary>
    public static IReadOnlyList<(HuntingMark Mark, HuntingArea Area)> Huntable(IReadOnlyList<HuntingMark> open, int? rank, uint job, int level,
        Func<uint, bool>? canReach = null, uint here = 0)
    {
        if (rank is not { } r || job == 0) return [];
        var list = new List<(HuntingMark, HuntingArea)>();
        foreach (var mark in open)
            if (mark.Remaining > 0 && Area(mark.Target, r, level, canReach, here) is { } area) list.Add((mark, area));
        return list;
    }

    /// <summary>How a target ranks for its trip: the zone the character is in is worked through before a teleport elsewhere.</summary>
    public static double TripCost(HuntingArea area, uint here) => area.Territory == here ? 0 : 1;

    /// <summary>How far around the log's pin its marks are looked for.</summary>
    public const float PinRadius = 24;

    /// <summary>
    /// The monster's other spawn areas to search when none stands at the pin, nearest to it first: in the pin's zone, no higher
    /// in level than the pin's, and not one the search at the pin already covers.
    /// </summary>
    public static IReadOnlyList<HuntingSpawn> Further(HuntingArea pin, IEnumerable<HuntingSpawn> areas)
        => areas.Where(a => a.Territory == pin.Territory && a.Level > 0 && a.Level <= pin.Level &&
                Vector2.Distance(a.Position, pin.Position) > a.Radius + PinRadius)
            .OrderBy(a => Vector2.Distance(a.Position, pin.Position)).ToArray();

    /// <summary>
    /// How often each area is searched: further ones once (and after a credited kill the area that gave it once more, last), or a
    /// search that finds nothing takes many minutes per target.
    /// </summary>
    public static int Rounds(int areas) => areas > 1 ? 1 : HuntSpots.Rounds;

    /// <summary>The log entry id the run uses for a target.</summary>
    public static uint EntryId(HuntingTarget target) => target.Row * 4 + (uint)target.Index;
}
