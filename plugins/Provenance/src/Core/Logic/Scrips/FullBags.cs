using System;
using System.Collections.Generic;
using System.Linq;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Scrips;

/// <summary>How an order run starts with its bags as they are.</summary>
public enum FullBagsStart
{
    /// <summary>More free slots than the run's "stop at free slots" setting: as ever.</summary>
    Room,
    /// <summary>At the limit, but the scrip round turns in collectables that pay: those go to the appraiser first.</summary>
    TurnInFirst,
    /// <summary>At the limit with nothing to turn in: the run can't start.</summary>
    Full,
}

/// <summary>
/// Bags at the free-slot limit when an order run starts. Collectables don't stack, so bags full of ones the scrip round
/// turns in free their slots at the appraiser: the run may start, turns those in before anything else that takes a
/// slot, and its free-slot stop holds back until then. Pure, so it is tested without the game.
/// </summary>
public static class FullBags
{
    /// <param name="minFree">The run's "stop at free slots" setting.</param>
    /// <param name="rounds">The scrip rounds the run would earn with (none when it needs no scrips).</param>
    /// <param name="inBags">The collectability of each one of an item in the main bags the rounds count (never the order's own).</param>
    public static FullBagsStart AtStart(int freeSlots, int minFree, IReadOnlyList<ScripPool> rounds, Func<uint, IReadOnlyList<int>> inBags)
    {
        if (freeSlots > minFree) return FullBagsStart.Room;
        return Paying(rounds, inBags) > 0 ? FullBagsStart.TurnInFirst : FullBagsStart.Full;
    }

    /// <summary>Collectables of the rounds' kinds in the bags that the appraiser takes: each frees a slot.</summary>
    private static int Paying(IReadOnlyList<ScripPool> rounds, Func<uint, IReadOnlyList<int>> inBags)
        => rounds.SelectMany(p => p.Kinds).GroupBy(k => k.Option.ItemId).Sum(g => inBags(g.Key).Count(c => ScripPlanner.Reward(g.First().Option, c) > 0));

    /// <summary>Why the run can't start with the bags full.</summary>
    public static string Reason(int minFree) => L($"Your inventory has {minFree} or fewer free slots.");

    /// <summary>The run's free-slot stop applies now: not on the way to the appraiser and at it, when the run started full to turn in first.</summary>
    public static bool SlotStop(int freeSlots, int minFree, bool turningInFirst) => freeSlots <= minFree && !turningInFirst;

    /// <summary>After that first turn-in: why the run stops when the bags are still at the limit, or null to go on.</summary>
    public static string? AfterTurnIn(int freeSlots, int minFree)
        => freeSlots <= minFree ? L($"Turned in the collectables, but your bags still have {minFree} or fewer free slots. Free up some slots, then start again.") : null;
}
