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
/// The order of an exchange shopping list: everything from one vendor together, within it everything from one window,
/// within that page by page and subpage, so one visit buys all of it and the page changes as seldom as it can. Vendors,
/// windows and pages keep the order they first appear in; things on one subpage keep theirs.
/// </summary>
internal static class ExchangeVisits
{
    public static List<T> Arrange<T>(IEnumerable<T> orders, Func<T, ExchangeStop> stop)
        => orders.GroupBy(o => stop(o).Vendor)
            .SelectMany(vendor => vendor.GroupBy(o => stop(o).Window)
                .SelectMany(window => window.GroupBy(o => stop(o).Page).SelectMany(page => page)))
            .ToList();
}
