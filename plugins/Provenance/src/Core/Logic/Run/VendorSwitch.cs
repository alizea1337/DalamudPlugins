using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Core.Logic.Run;

/// <summary>Why a vendor stop failed, as far as buying elsewhere goes.</summary>
public enum VendorStopFailure
{
    /// <summary>The game refused the talk, the vendor wasn't there, or didn't answer.</summary>
    Refused,
    /// <summary>The vendor's spot can't be reached (no way there, stuck on the way, no ground near enough, no aetheryte to its zone).</summary>
    OutOfReach,
    /// <summary>Anything any trip could meet (stopped by the player, a teleport that failed, a timeout): not the vendor's.</summary>
    Other,
}

/// <summary>
/// What the shopper does when a vendor stop fails (0.36.1 report: the game kept refusing the talk to Pasdevillet across his stall's
/// counter): the items still to buy there go to another vendor each when every one has one; the failure belongs only to the items
/// no other vendor sells. A failure that isn't the vendor's switches nothing, blames no item and doesn't turn the vendor away.
/// </summary>
public static class VendorSwitch
{
    /// <param name="Moved">Each item still to buy with the other vendor for it (all of them, when <see cref="Switch"/>).</param>
    /// <param name="Stranded">The items no other vendor sells: the failure belongs to them (empty: to none, or to the whole run).</param>
    /// <param name="Switch">Buy the moved items elsewhere and go on; otherwise the shopper fails.</param>
    /// <param name="TurnAway">The vendor turned the shopper away: later plans prefer others.</param>
    public sealed record Result<T>(IReadOnlyList<(uint Item, T Offer)> Moved, IReadOnlyList<uint> Stranded, bool Switch, bool TurnAway);

    /// <param name="left">The items still to buy at the stop, in its order.</param>
    /// <param name="other">Another vendor for an item, or null when none sells it.</param>
    public static Result<T> Plan<T>(IReadOnlyList<uint> left, Func<uint, T?> other, VendorStopFailure why) where T : class
    {
        if (why == VendorStopFailure.Other) return new Result<T>([], [], false, false);
        var moved = new List<(uint, T)>();
        var stranded = new List<uint>();
        foreach (var item in left.Distinct())
            if (other(item) is { } offer) moved.Add((item, offer));
            else stranded.Add(item);
        return new Result<T>(moved, stranded, left.Count > 0 && stranded.Count == 0, true);
    }

    /// <summary>Exchanges one shopping list tries in all.</summary>
    private const int MaxExchanges = 3;

    /// <summary>
    /// The same for a scrip or token exchange: another one is tried only while its window hasn't opened (after that something may be
    /// bought), and <see cref="MaxExchanges"/> at most.
    /// </summary>
    /// <param name="turnedAway">The exchanges that turned the buyer away on this list so far, this one included.</param>
    public static Result<T> Exchange<T>(IReadOnlyList<uint> left, Func<uint, T?> other, VendorStopFailure why, int turnedAway, bool windowOpened) where T : class
        => Plan(left, other, windowOpened || turnedAway >= MaxExchanges ? VendorStopFailure.Other : why);

    /// <summary>
    /// For a later shopping list of the same run: what it would buy at an exchange that turned the run away already goes to others from the
    /// start, everything planned there or nothing (as in <see cref="Exchange"/>). What isn't in the answer is bought where it was planned.
    /// </summary>
    public static IReadOnlyDictionary<uint, T> Avoid<T>(IEnumerable<(uint Item, uint Npc)> list, IReadOnlySet<uint> turnedAway, Func<uint, T?> other) where T : class
        => list.Where(o => turnedAway.Contains(o.Npc)).GroupBy(o => o.Npc, o => o.Item)
            .Select(here => Plan(here.ToList(), other, VendorStopFailure.Refused)).Where(plan => plan.Switch)
            .SelectMany(plan => plan.Moved).ToDictionary(m => m.Item, m => m.Offer);
}

/// <summary>What one trade at an exchange costs and hands over.</summary>
public readonly record struct ExchangePrice(uint Currency, int Cost, uint Units)
{
    /// <summary>Only the same currency, cost and units: the plan's scrip budget was made with them.</summary>
    public bool Same(ExchangePrice other) => this == other;
}
