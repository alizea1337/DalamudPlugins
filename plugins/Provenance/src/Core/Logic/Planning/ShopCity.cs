using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Core.Logic.Planning;

/// <summary>Where runs shop when several vendors sell an item. The cities' values are their rows in the game's Town sheet.</summary>
public enum ShopCity { Nearest = 0, LimsaLominsa = 1, Gridania = 2, Uldah = 3 }

/// <summary>"Preferred city for shopping" (Navigation page).</summary>
public static class ShopCities
{
    private static ShopCity? Of(uint territory) => territory switch
    {
        128 or 129 => ShopCity.LimsaLominsa,
        132 or 133 => ShopCity.Gridania,
        130 or 131 => ShopCity.Uldah,
        _ => null,
    };

    /// <summary>
    /// The vendors of one item to choose from. With a preferred city that sells it: those there, and those right where the
    /// character is, unless that is another of the three cities. Every vendor otherwise.
    /// </summary>
    /// <param name="nearby">The zone is the one the character is in, or of the same city.</param>
    public static List<T> Prefer<T>(IReadOnlyCollection<T> vendors, ShopCity preferred, Func<T, uint> zone, Func<uint, bool> nearby)
    {
        if (preferred == ShopCity.Nearest || !vendors.Any(v => Of(zone(v)) == preferred)) return vendors.ToList();
        return vendors.Where(v => Of(zone(v)) is { } city ? city == preferred : nearby(zone(v))).ToList();
    }
}
