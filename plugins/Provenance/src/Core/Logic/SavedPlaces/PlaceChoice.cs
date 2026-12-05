using System;
using System.Collections.Generic;
using System.Linq;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.SavedPlaces;

/// <summary>A saved place the run could go to right now: how long the trip there would take, and whether it's in this zone.</summary>
/// <param name="Id">The place (<see cref="SavedPlace.Id"/>).</param>
/// <param name="Seconds">About how long the trip takes from here.</param>
/// <param name="InThisZone">In the zone (or on the Cosmic planet) the character is in now, or the character is in it already.</param>
public readonly record struct PlaceOption(int Id, double Seconds, bool InThisZone);

/// <summary>What a run does when the zone it crafts in has no crafting place (the setting on the Places page).</summary>
public enum NoPlaceRule
{
    /// <summary>Craft where it's safe from monsters: right there when it is, else at the zone's nearest aetheryte.</summary>
    CraftWhereSafe,
    /// <summary>Travel to the nearest crafting place in another zone.</summary>
    TravelToNearest,
}

/// <summary>Where the run crafts.</summary>
public enum CraftAt
{
    /// <summary>At a saved place (<see cref="CraftDecision.Place"/>).</summary>
    Place,
    /// <summary>Right where the character is.</summary>
    Here,
    /// <summary>At the zone's nearest aetheryte, away from monsters.</summary>
    Aetheryte,
}

/// <param name="Place">With <see cref="CraftAt.Place"/>: which one.</param>
public readonly record struct CraftDecision(CraftAt At, int? Place = null);

/// <summary>Which saved place a run goes to: pure, so it's tested without the game.</summary>
public static class PlaceChoice
{
    /// <summary>The Run page describes the rule because the crafting zone may only be known after gathering.</summary>
    public static string OrderCraftRule(NoPlaceRule rule, bool randomise)
    {
        var choice = randomise ? L("one at random") : L("the nearest one");
        return rule == NoPlaceRule.CraftWhereSafe
            ? L($"If this zone has a reachable crafting place, the run picks {choice}.")
            : L($"If the run can reach a crafting place, it picks {choice}, with places in this zone first.");
    }

    /// <summary>
    /// The place to go to: places in this zone first, else every place; of those the nearest by travel time, picked at
    /// random among the ones about as near (so the run doesn't go to the same one every time). Null when there are none.
    /// </summary>
    /// <param name="keep">The place picked last time: it stays while it's still among the ones about as near, so the
    /// choice doesn't flip back and forth from one look to the next.</param>
    public static int? Pick(IReadOnlyList<PlaceOption> options, Random random, int? keep = null)
    {
        if (options.Count == 0) return null;
        var pool = options.Any(o => o.InThisZone) ? options.Where(o => o.InThisZone).ToList() : options.ToList();
        var nearest = pool.Min(o => o.Seconds);
        var near = pool.Where(o => AboutAsNear(nearest, o.Seconds)).OrderBy(o => o.Id).ToList();
        if (keep is { } k && near.Any(o => o.Id == k)) return k;
        return near[random.Next(near.Count)].Id;
    }

    /// <summary>A trip this much longer than the nearest still counts as about as near: a fifth more, at least 15 seconds.</summary>
    public static bool AboutAsNear(double nearest, double other) => other <= nearest + Math.Max(15, nearest * 0.2);

    /// <summary>
    /// Where the run crafts. A crafting place in this zone (or on this Cosmic planet) first. Without one: with
    /// <see cref="NoPlaceRule.TravelToNearest"/> the nearest crafting place elsewhere; otherwise, and always in Cosmic
    /// Exploration (never off the planet to craft), right here when it's safe, else at the zone's aetheryte.
    /// </summary>
    /// <param name="options">The places ticked "Craft here" that can be reached now.</param>
    /// <param name="safeHere">Monsters can't interrupt crafting where the character stands (a city, an inn, a house, by an aetheryte).</param>
    /// <param name="aetheryteInZone">The zone has an aetheryte to go to.</param>
    /// <param name="keep">The place picked last time (see <see cref="Pick"/>).</param>
    public static CraftDecision ForCrafting(IReadOnlyList<PlaceOption> options, NoPlaceRule rule, bool cosmic, bool safeHere, bool aetheryteInZone, Random random,
        int? keep = null, bool randomise = false)
    {
        var travel = rule == NoPlaceRule.TravelToNearest && !cosmic;
        IReadOnlyList<PlaceOption> pool = options.Where(o => o.InThisZone).ToList();
        if (pool.Count == 0 && travel) pool = options;
        if (randomise && keep is { } chosen && pool.Any(o => o.Id == chosen))
            return new CraftDecision(CraftAt.Place, chosen);
        if (pool.Count > 0)
            return new CraftDecision(CraftAt.Place, randomise ? pool[random.Next(pool.Count)].Id : Pick(pool, random, keep));
        return new CraftDecision(safeHere || !aetheryteInZone ? CraftAt.Here : CraftAt.Aetheryte);
    }
}
