using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Modules.Levequests.Logic;

/// <summary>
/// Which leves a run (a band run, or a single leve with "take more along" on) accepts along with its own in one visit to the
/// counter (the owner's batching): the candidates in the order given (the band run's order), each taken only while the run's allowances cover it, the journal has room,
/// a free bag slot is there for each item new to the bags, the whole batch is ready (the bags hold it or the run can make
/// what's short, judged on every leve of the batch together so shared stock never counts twice), and the batch's
/// experience (high quality counted double) hasn't reached what the class still needs for its target. At most <see cref="MaxPerVisit"/> leves a visit.
/// </summary>
internal static class LeveBatch
{
    /// <summary>The most leves one visit accepts, the run's own included: what can't be made later stays few.</summary>
    public const int MaxPerVisit = 6;

    /// <param name="first">The run's own leve, accepted in this visit.</param>
    /// <param name="candidates">Leves of the same counter and class the band run could do next, in its order; none in the journal.</param>
    /// <param name="spendable">Allowances the run may still spend after its own leve.</param>
    /// <param name="journalRoom">Leves the journal still takes after the run's own.</param>
    /// <param name="expLeft">Experience the class still needs for its target (null: no target).</param>
    /// <param name="bagRoom">Free bag slots the run may fill.</param>
    /// <param name="roomInStacks">Copies the unprotected stacks in the bags still take, by item and quality.</param>
    /// <param name="ready">Whether the bags hold this batch's items or the run can make what's short.</param>
    /// <param name="stackSize">How many copies of an item one bag slot holds (999 when not given).</param>
    public static List<LeveInfo> Extras(LeveInfo first, IEnumerable<LeveInfo> candidates, int spendable, int journalRoom, long? expLeft,
        int bagRoom, IReadOnlyDictionary<(uint Item, bool Hq), int> roomInStacks, Func<IReadOnlyList<LeveInfo>, bool> ready, Func<uint, int>? stackSize = null)
    {
        // What's made for a batch needs room too (materials included): no free slot, no batch.
        if (bagRoom <= 0) return new();
        var batch = new List<LeveInfo> { first };
        var extras = new List<LeveInfo>();
        var room = new Dictionary<(uint Item, bool Hq), int>(roomInStacks);
        long exp = Exp(first);
        foreach (var leve in candidates)
        {
            if (batch.Count >= MaxPerVisit || extras.Count >= journalRoom) break;
            if (expLeft is { } left && exp >= left) break;
            if (leve.Id == first.Id || extras.Any(e => e.Id == leve.Id) || leve.AllowanceCost > spendable) continue;
            // Copies fill the room left in the stacks of their item and quality first, then take free slots (an item that
            // doesn't stack: one per copy). Made items are counted as asked: normal for normal slots.
            var roomAfter = new Dictionary<(uint Item, bool Hq), int>(room);
            var newItems = 0;
            foreach (var need in leve.Slots.GroupBy(s => (s.ItemId, s.HighQuality)))
            {
                var copies = need.Sum(s => s.Count) * Math.Max(1, leve.Sets);
                var size = Math.Max(1, stackSize?.Invoke(need.Key.ItemId) ?? 999);
                var fits = Math.Min(copies, roomAfter.GetValueOrDefault(need.Key));
                var rest = copies - fits;
                var slots = (rest + size - 1) / size;
                newItems += slots;
                roomAfter[need.Key] = roomAfter.GetValueOrDefault(need.Key) - fits + slots * size - rest;
            }
            if (newItems > bagRoom) continue;
            batch.Add(leve);
            if (!ready(batch)) { batch.RemoveAt(batch.Count - 1); continue; }
            extras.Add(leve);
            spendable -= leve.AllowanceCost;
            bagRoom -= newItems;
            room = roomAfter;
            exp += Exp(leve);
        }
        return extras;
    }

    /// <summary>Every set of every leve as one leve of one set (for the start gate and the production plan's reading).</summary>
    public static LeveInfo Combined(IReadOnlyList<LeveInfo> leves)
    {
        var slots = leves.SelectMany(l => Enumerable.Repeat(l.Slots, Math.Max(0, l.Sets)).SelectMany(s => s)).ToList();
        return new LeveInfo(0, leves.Count > 0 ? leves[0].Job : 0, leves.Count > 0 ? leves.Max(l => l.Level) : 0, slots, 1, 0, 0, 0);
    }

    /// <summary>
    /// Experience the class needs from <paramref name="level"/> to <paramref name="target"/>, without the level under way
    /// (its progress isn't read): never more than it truly needs, so a batch never takes leves past the target. Null when
    /// there is no target (0).
    /// </summary>
    public static long? ExpLeft(int level, int target, Func<int, long> expToNext)
    {
        if (target <= 0) return null;
        long sum = 0;
        for (var l = level + 1; l < target; l++) sum += expToNext(l);
        return sum;
    }

    /// <summary>
    /// The band the leves taken along come from: a band run's own, a single leve's the band of its level (leves near the one
    /// picked, never ones far below or above it).
    /// </summary>
    public static int BandFor(int runBand, int leveLevel) => runBand > 0 ? runBand : LeveBands.BandOf(leveLevel);

    /// <summary>
    /// The leve a single-leve run works on next of those it took along (<see cref="LeveRunState.BatchAccepted"/>): the first,
    /// in the order accepted, the journal still lists and the bags hold or the run can make. Null: none is left (the run ends;
    /// the rest stay in the journal).
    /// </summary>
    public static uint? NextAccepted(IReadOnlyList<uint> accepted, Func<uint, bool> inJournal, Func<uint, bool> ready)
    {
        foreach (var id in accepted)
            if (inJournal(id) && ready(id)) return id;
        return null;
    }

    /// <summary>The most a leve can pay: high quality hands in for double.</summary>
    private static long Exp(LeveInfo leve) => 2L * leve.Exp * Math.Max(1, leve.Sets);

}
