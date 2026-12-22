using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Core.Logic.Run;

/// <summary>Where one exchange purchase happens: the vendor, and the window and page that sell it.</summary>
/// <param name="InclusionShopId">The scrip exchange (inclusion shop) the vendor opens; 0 for a plain exchange window.</param>
/// <param name="SpecialShopId">The shop behind the offer: for a plain exchange window, the window itself.</param>
/// <param name="CategoryId">The scrip exchange page (its InclusionShopCategory row); 0 for a plain exchange window.</param>
/// <param name="SubPage">The scrip exchange subpage (1-based); 0 for a plain exchange window.</param>
internal readonly record struct ExchangeStop(uint NpcId, uint TerritoryId, uint InclusionShopId, uint SpecialShopId, uint CategoryId, int SubPage)
{
    /// <summary>
    /// Whether <paramref name="next"/> is sold in the window this one is bought in, so the visit goes on without closing
    /// it: the same vendor in the same area, and the same scrip exchange (any page) or the same plain exchange window.
    /// </summary>
    public bool SameWindow(ExchangeStop next)
        => NpcId == next.NpcId && TerritoryId == next.TerritoryId && InclusionShopId == next.InclusionShopId
            && (InclusionShopId != 0 || SpecialShopId == next.SpecialShopId);

    internal (uint, uint) Vendor => (NpcId, TerritoryId);
    internal (uint, uint) Window => (InclusionShopId, InclusionShopId == 0 ? SpecialShopId : 0);
    internal (uint, int) Page => (CategoryId, SubPage);
}

/// <summary>
/// Visits to exchanges: everything sold in one window is bought in one visit, and the window closes once at the end.
/// </summary>
internal static class ExchangeVisits
{
    /// <summary>
    /// The order of an exchange shopping list: everything from one vendor together, within it everything from one window,
    /// within that everything from one page and subpage together, so one visit buys all of it and the page changes as
    /// seldom as it can. Groups are not sorted by number: vendors, windows, pages and subpages come in the order they
    /// first appear in, and things on one subpage keep theirs.
    /// </summary>
    public static List<T> Arrange<T>(IEnumerable<T> orders, Func<T, ExchangeStop> stop)
        => orders.GroupBy(o => stop(o).Vendor)
            .SelectMany(vendor => vendor.GroupBy(o => stop(o).Window)
                .SelectMany(window => window.GroupBy(o => stop(o).Page).SelectMany(page => page)))
            .ToList();

    /// <summary>
    /// Whether the window stays open after <paramref name="current"/> is bought: <paramref name="next"/> (null when nothing
    /// is left) is sold in it. An expedition exchange (<paramref name="singleExchange"/>) ends its visit after every trade,
    /// so its owner can settle it first.
    /// </summary>
    public static bool StaysOpen(bool singleExchange, ExchangeStop current, ExchangeStop? next)
        => !singleExchange && next is { } n && current.SameWindow(n);

    /// <summary>
    /// Whether a window that closed in the middle of a visit is opened again by talking to the vendor. Not for an
    /// expedition exchange: there a closed window is the player's call, and the visit stops when its time runs out.
    /// </summary>
    public static bool ReopensClosedWindow(bool singleExchange) => !singleExchange;

    /// <summary>A pause asked for holds here: the way to another exchange can cost a teleport to another city.</summary>
    public static bool HoldsBefore(bool pauseRequested, ExchangeStop current, ExchangeStop next)
        => pauseRequested && current.Vendor != next.Vendor;

    /// <summary>How many of an order are still to buy after such a pause: the player may have bought some, or learned the book, meanwhile.</summary>
    public static int LeftAfterPause(int amount, int heldAtPause, int heldNow, bool learned)
        => learned ? 0 : amount - Math.Clamp(heldNow - heldAtPause, 0, amount);
}
