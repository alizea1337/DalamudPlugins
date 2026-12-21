using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Core.Logic.Planning;

/// <summary>Which of the places that have a material the run goes to first.</summary>
public static class StopOrder
{
    /// <summary>
    /// How far a vendor counts as, the lowest first: one in this zone by its distance, then one elsewhere in the same city
    /// (just across the aethernet), then by the distance from the aetheryte teleported to, and last one that only another
    /// city's aethernet leads to.
    /// </summary>
    /// <param name="fromMe">Its distance from the player; null in another zone.</param>
    /// <param name="fromAetheryte">Its distance from the nearest aetheryte of its zone; null when the zone has none to teleport to.</param>
    public static float Vendor(float? fromMe, bool sameCity, float? fromAetheryte)
        => fromMe is { } d ? d - 10000 : sameCity ? -5000 : fromAetheryte ?? 5000;

    /// <summary>The places zone by zone, in the order each zone first comes up, so a search doesn't teleport back and forth. The first stays first.</summary>
    public static List<T> ByZone<T>(IEnumerable<T> places, Func<T, uint> zone) => places.GroupBy(zone).SelectMany(g => g).ToList();
}
