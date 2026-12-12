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
    /// <summary>At the limit, but turning in the round's collectables that pay gets above it: those go to the appraiser first.</summary>
    TurnInFirst,
    /// <summary>At the limit, and too few collectables pay to get above it: the run can't start.</summary>
    Full,
    /// <summary>Enough would pay, but the scrips are too near their cap for the appraiser to take enough of them.</summary>
    AtCap,
}

/// <summary>Whether the crafter has released its log and stance for travel to the appraiser.</summary>
internal enum CraftRoomStep { Yield, Wait, TurnIn }

/// <summary>
/// Bags at the free-slot limit when an order run starts. Collectables don't stack, so bags full of ones the scrip round
/// turns in free their slots at the appraiser: the run may start when that gets the bags above the limit, turns those
/// in before anything else that takes a slot, and its free-slot stop holds back until then. Pure, so it is tested
/// without the game.
/// </summary>
public static class FullBags
{
    /// <param name="minFree">The run's "stop at free slots" setting.</param>
    /// <param name="rounds">The scrip rounds the run would earn with (none when it needs no scrips).</param>
    /// <param name="inBags">The collectability of each one of an item in the main bags the rounds count (never the order's own).</param>
    /// <param name="scripsHeld">How many of a scrip the character holds.</param>
    /// <param name="scripCap">The most of a scrip a character can hold.</param>
    public static FullBagsStart AtStart(int freeSlots, int minFree, IReadOnlyList<ScripPool> rounds, Func<uint, IReadOnlyList<int>> inBags,
        Func<uint, int> scripsHeld, Func<uint, int> scripCap)
    {
        if (freeSlots > minFree) return FullBagsStart.Room;
        // Each one turned in frees its slot: start only when that gets the bags above the limit.
        if (freeSlots + Paying(rounds, inBags, null, null).Sum(c => c.Count) <= minFree) return FullBagsStart.Full;
        return freeSlots + Paying(rounds, inBags, scripsHeld, scripCap).Sum(c => c.Count) > minFree ? FullBagsStart.TurnInFirst : FullBagsStart.AtCap;
    }

    /// <summary>Why the run can't start with the bags as they are, or null.</summary>
    /// <param name="scripsName">A scrip's name in the plural, for the cap's reason.</param>
    public static string? Blocker(int freeSlots, int minFree, IReadOnlyList<ScripPool> rounds, Func<uint, IReadOnlyList<int>> inBags,
        Func<uint, int> scripsHeld, Func<uint, int> scripCap, Func<uint, string> scripsName)
        => AtStart(freeSlots, minFree, rounds, inBags, scripsHeld, scripCap) switch
        {
            FullBagsStart.Full => Reason(minFree),
            FullBagsStart.AtCap => L($"Your bags have {minFree} or fewer free slots, and your {scripsName(CappedCurrency(rounds, inBags, scripsHeld, scripCap))} are too near their cap to turn in the collectables in them. Spend some, then start again."),
            _ => null,
        };

    /// <summary>
    /// Per currency, the collectables of the rounds' kinds in the bags that the appraiser takes (each frees a slot); with
    /// a cap, only as many as fit under it. The appraiser stops at the first that would go over, and the order it hands
    /// them over in isn't known, so the best-paying count first: the fewest that surely fit.
    /// </summary>
    private static IEnumerable<(uint Currency, int Count)> Paying(IReadOnlyList<ScripPool> rounds, Func<uint, IReadOnlyList<int>> inBags,
        Func<uint, int>? scripsHeld, Func<uint, int>? scripCap)
    {
        foreach (var currency in rounds.GroupBy(p => p.Currency))
        {
            var rewards = currency.SelectMany(p => p.Kinds).GroupBy(k => k.Option.ItemId)
                .SelectMany(g => inBags(g.Key).Select(c => ScripPlanner.Reward(g.First().Option, c)))
                .Where(r => r > 0).ToList();
            if (scripsHeld == null || scripCap == null) { yield return (currency.Key, rewards.Count); continue; }
            var room = Math.Max(0L, (long)scripCap(currency.Key) - scripsHeld(currency.Key));
            var count = 0;
            foreach (var reward in rewards.OrderByDescending(r => r))
            {
                if (reward > room) break;
                room -= reward;
                count++;
            }
            yield return (currency.Key, count);
        }
    }

    /// <summary>The first currency whose cap keeps the appraiser from taking all that pay.</summary>
    private static uint CappedCurrency(IReadOnlyList<ScripPool> rounds, Func<uint, IReadOnlyList<int>> inBags, Func<uint, int> scripsHeld, Func<uint, int> scripCap)
    {
        var all = Paying(rounds, inBags, null, null).ToDictionary(c => c.Currency, c => c.Count);
        return Paying(rounds, inBags, scripsHeld, scripCap).FirstOrDefault(c => c.Count < all[c.Currency]).Currency;
    }

    /// <summary>Why the run can't start with the bags full.</summary>
    public static string Reason(int minFree) => L($"Your inventory has {minFree} or fewer free slots.");

    internal static CraftRoomStep BeforeCraftTurnIn(bool finished, bool paused, bool yieldRequested)
    {
        if (finished) return CraftRoomStep.TurnIn;
        if (!yieldRequested) return CraftRoomStep.Yield;
        return paused ? CraftRoomStep.TurnIn : CraftRoomStep.Wait;
    }

    /// <summary>The run's free-slot stop applies now: not on the way to the appraiser and at it, when the run started full to turn in first.</summary>
    public static bool SlotStop(int freeSlots, int minFree, bool turningInFirst) => freeSlots <= minFree && !turningInFirst;

    /// <summary>After that first turn-in: why the run stops when the bags are still at the limit, or null to go on.</summary>
    /// <param name="capped">The appraiser refused a turn-in because of a scrip cap or weekly limit.</param>
    public static string? AfterTurnIn(int freeSlots, int minFree, bool capped)
    {
        if (freeSlots > minFree) return null;
        if (capped)
            return L($"A scrip cap or weekly limit blocked a turn-in, and your bags still have {minFree} or fewer free slots. Free up some slots or spend scrips if at the cap, then start again.");
        return L($"Turned in the collectables, but your bags still have {minFree} or fewer free slots. Free up some slots, then start again.");
    }
}
