using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Logic.Nav.Links;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// How long the trip from each of several places (the aetherytes of a zone, the character) to a goal takes on a zone's map: a real plan
/// by the trip planner (<see cref="TripPlanner"/>, exact mode: the best way, no draw) and its time model, so a mountain in the way or a
/// cliff the goal sits on counts as it does on the trip itself. The teleport choice's best source (<see cref="TravelSource.Map"/>).
/// </summary>
public static class MapTravelTimes
{
    /// <summary>
    /// The planned seconds from each of <paramref name="froms"/> (in order): +infinity where the map knows there is no way (the plan fails for
    /// good, or ends short of the goal); null where it can't tell (the place, or the goal, has no ground on the map near it, or the map round
    /// there isn't built yet, or either was put on a small island of its own: the top of a crystal's base, which says nothing about the
    /// ground round it). Each place and the goal are put on the map's ground first (<paramref name="onGround"/>: the height of an
    /// aetheryte from its map marker isn't known).
    /// </summary>
    /// <param name="mayFly">The character may fly in the zone (its flight is unlocked there): the plan flies where that is quicker.</param>
    /// <param name="mayMount">The zone allows riding: the plan rides where that is quicker (a town's streets are walked).</param>
    /// <param name="exits">The zone's exits as the trip itself is kept out of them (null: not known): a place whose only way leads through one has no way.</param>
    public static async Task<IReadOnlyList<float?>> Estimate(ITripMaps maps, Func<Vector3, Vector3?> onGround, IReadOnlyList<Vector3> froms, Vector3 goal,
        float range, bool mayFly, TripTimeModel times, CancellationToken cancel, bool mayMount = true, IReadOnlyList<NavLink>? links = null,
        IReadOnlyList<ZoneExit>? exits = null)
    {
        // This estimate prices the legs before and after aethernet hops. Let the planner account for
        // changes of floor, not another hop that the caller won't take on those legs. Every ferry is left out with
        // them, and so every link that charges gil today.
        var lifts = links?.Where(link => link.Kind is LinkTableKind.Lift or LinkTableKind.Elevator).ToArray();
        var seconds = new float?[froms.Count];
        if (onGround(goal) is not { } to) return seconds;
        for (var i = 0; i < froms.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            if (onGround(froms[i]) is not { } from) continue;
            var request = new TripRequest(from, to, MathF.Max(range, 1f), MayFly: mayFly && mayMount, MayMount: mayMount, Mounted: false, Flying: false, Diving: false)
            {
                ExactLanding = true,
            };
            var plan = await TripPlanner.Plan(maps, request, cancel, links: lifts, variation: TripVariation.ExactMode, times: times, exits: exits).ConfigureAwait(false);
            if (plan.Failure != null)
            {
                if (plan.MapAnswer && OnMainGround(maps, from, to)) seconds[i] = float.PositiveInfinity;
                continue;
            }
            if (plan.Unbuilt || plan.Legs.Count == 0 || plan.Legs[^1].Points.Count == 0) continue;
            if (!TripPlanner.GetsThere(plan.Legs[^1].Points[^1], to, request.Range))
            {
                if (OnMainGround(maps, from, to)) seconds[i] = float.PositiveInfinity;
                continue;
            }
            seconds[i] = plan.Seconds;
        }
        return seconds;
    }

    /// <summary>Neither end was put on a small island (or one the map can't tell about yet): only then is a failed plan "no way".</summary>
    private static bool OnMainGround(ITripMaps maps, Vector3 from, Vector3 to) => maps.SmallIsland(from) == false && maps.SmallIsland(to) == false;
}
