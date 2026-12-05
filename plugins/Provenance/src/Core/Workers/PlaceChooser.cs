using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.SavedPlaces;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Workers;

/// <summary>
/// Which place a run goes to (the rules are <see cref="PlaceChoice"/>'s), and what the plan says about it. The choices
/// read the game, so they're made on the framework thread; the plan's notes read <see cref="PlaceWatch"/>.
/// </summary>
internal static class PlaceChooser
{
    /// <summary>The places that want this, reachable now, as options for the rules.</summary>
    private static List<PlaceOption> Options(IReadOnlyDictionary<int, PlaceState> states, IEnumerable<SavedPlace> wanted)
        => wanted.Where(p => states.TryGetValue(p.Id, out var st) && st.Reachable)
            .Select(p => new PlaceOption(p.Id, states[p.Id].Seconds, states[p.Id].InThisZone || states[p.Id].There))
            .ToList();

    /// <summary>
    /// Where the run crafts (<see cref="PlaceChoice.ForCrafting"/>): a place ticked "Craft here", right here, or the zone's
    /// nearest aetheryte (then the place is a spot by it, id 0). Cosmic Exploration never leaves the planet.
    /// </summary>
    /// <param name="keep">The place this stretch of crafting already picked, so it doesn't change mid-stretch; null for a fresh pick.</param>
    /// <param name="skip">Places this run already failed to get to.</param>
    public static (CraftAt At, SavedPlace? Place) ForCrafting(CoreContext core, bool cosmic, int? keep = null, IReadOnlySet<int>? skip = null, bool randomise = false)
    {
        // The gathering loop asks every frame while it waits: the answer holds for a second, in the same zone, for the same stretch.
        var territory = Services.ClientState.TerritoryType;
        var skipped = skip?.Count ?? 0;
        var rule = core.Config.Places.WhenNoPlace;
        if (core.PlaceWatch.CraftCache is { } cached && cached.ForCosmic == cosmic && cached.Randomise == randomise && cached.Rule == rule
            && cached.Territory == territory && cached.Keep == keep && cached.Skipped == skipped && ReferenceEquals(cached.SkipSet, skip) && DateTime.UtcNow < cached.Until
            && (cached.Place == null || cached.Place.Id == 0 || (cached.Place.CraftHere && skip?.Contains(cached.Place.Id) != true && core.Config.Places.List.Contains(cached.Place))))
            return (cached.At, cached.Place);
        var states = PlaceReach.States(core);
        var list = core.Config.Places.List;
        var options = Options(states, list.Where(p => p.CraftHere && skip?.Contains(p.Id) != true));
        var me = Services.Objects.LocalPlayer;
        var near = me != null ? new Vector2(me.Position.X, me.Position.Z) : Vector2.Zero;
        var aetheryte = PlaceReach.AetheryteSpot(territory, near);
        var d = PlaceChoice.ForCrafting(options, rule, cosmic, PlaceReach.SafeHere(), aetheryte != null, core.PlaceWatch.Chance, keep, randomise);
        (CraftAt, SavedPlace?) answer = d.At switch
        {
            CraftAt.Place => (CraftAt.Place, list.FirstOrDefault(p => p.Id == d.Place)),
            CraftAt.Aetheryte => (CraftAt.Aetheryte, aetheryte),
            _ => (CraftAt.Here, null),
        };
        core.PlaceWatch.CraftCache = (cosmic, randomise, rule, territory, keep, skipped, skip, DateTime.UtcNow.AddSeconds(1), answer.Item1, answer.Item2);
        return answer;
    }

    /// <summary>
    /// A reachable saved crafting place for a long gathering gap when there is no local crystal.
    /// </summary>
    public static SavedPlace? SavedWaitPlace(CoreContext core, IReadOnlySet<int> skip)
    {
        var saved = core.Config.Places.List.Where(p => p.CraftHere && !skip.Contains(p.Id)).ToList();
        if (saved.Count > 0 && PlaceChoice.Pick(Options(PlaceReach.States(core), saved), core.PlaceWatch.Chance) is { } id)
            return saved.First(p => p.Id == id);
        return null;
    }

    /// <summary>
    /// Where a run goes when it ends: the nearest place ticked "Go here when a run ends", this zone's first, picked afresh
    /// each time. Already at one of them: stay (<c>AlreadyThere</c>).
    /// </summary>
    public static (SavedPlace? Place, bool AlreadyThere) ForAfterRun(CoreContext core)
    {
        var states = PlaceReach.States(core);
        var wanted = core.Config.Places.List.Where(p => p.AfterRun).ToList();
        if (wanted.Any(p => states.TryGetValue(p.Id, out var st) && st.There)) return (null, true);
        var pick = PlaceChoice.Pick(Options(states, wanted), core.PlaceWatch.Chance);
        return (wanted.FirstOrDefault(p => p.Id == pick), false);
    }

    /// <summary>The place a trip is going to still wants it: still in the list and still ticked for that (a spot by an aetheryte always does).</summary>
    public static bool StillWanted(CoreContext core, SavedPlace p, Func<SavedPlace, bool> ticked)
        => p.Id == 0 || (core.Config.Places.List.Contains(p) && ticked(p));

    /// <summary>
    /// For the plan: a short note when the run will craft in a zone with no crafting place it can reach (null when it
    /// has one, or there's nothing worth saying). Reads <see cref="PlaceWatch.Last"/>, so it's safe while drawing.
    /// </summary>
    /// <param name="territory">The zone (or planet) the crafting happens in; null when that isn't known yet (gathering first).</param>
    public static string? CraftNote(CoreContext core, uint? territory, bool cosmic)
    {
        var places = core.Config.Places;
        var last = core.PlaceWatch.Last;
        var reachable = places.List.Where(p => p.CraftHere && last.TryGetValue(p.Id, out var st) && st.Reachable).ToList();
        if (territory is not { } t)
            return reachable.Count == 0 ? L("No crafting place set: the run will craft where it's safe from monsters, at an aetheryte when it's out in the field.") : null;
        var covered = cosmic
            // On the planet the run will be there: a spot saved on it counts, whatever it says from here.
            ? places.List.Any(p => p.CraftHere && p.Kind == PlaceKind.Spot && p.Territory == t)
            : reachable.Any(p => last[p.Id].Zones.Contains(t));
        if (covered) return null;
        var zone = PlaceWords.ZoneName(t);
        if (cosmic) return L($"No crafting place on {zone}: missions are crafted where the character stands.");
        if (places.WhenNoPlace == NoPlaceRule.TravelToNearest && reachable.Count > 0)
            return places.RandomOrderCraftingPlace ? L($"No crafting place in {zone}: the run will travel to a random crafting place in another zone.")
                : L($"No crafting place in {zone}: the run will travel to the nearest crafting place in another zone.");
        return PlaceReach.SafeZone(t)
            ? L($"No crafting place in {zone}: the run will craft right there.")
            : L($"No crafting place in {zone}: the run will craft at the aetheryte.");
    }

    /// <summary>"After the order" still holds an inn, home or crafting spot from before the Places page: the run stays where it ends.</summary>
    public static bool OldAfterOrder(Configuration c) => c.AfterOrder.Place is AfterOrderPlace.Inn or AfterOrderPlace.Home or AfterOrderPlace.CraftingSpot;
}
