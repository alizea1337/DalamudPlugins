using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Logic.Nav.Air;
using Provenance.Core.Logic.Nav.Maps;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Nav.Move;

// A trip that lands anywhere inside an area (TripRequest.LandIn): its landing is chosen here, before the flight is searched.
public static partial class TripPlanner
{
    /// <summary>Places to land in an area are looked for this far apart, in yalms, and at most so many a side (further apart in a wider one).</summary>
    private const float AreaStep = 0.5f;
    private const int AreaSteps = 40;
    /// <summary>The free air over such a place lies at most this far across from it: straight over it, as far as the map's columns tell.</summary>
    private const float AreaAcross = 0.75f;
    /// <summary>A landing keeps this far inside the area (less in a narrow one): the mount may come down a little off its spot.</summary>
    private const float AreaMargin = 0.3f;

    private static string NoLandingInArea => L("No open air inside the spot to land from.");

    /// <summary>The way of a trip that lands in an area, from the ground: the flight into it or a failure. The ground is not asked: no walk is any use.</summary>
    private static async Task<TripPlan?> IntoTheArea(ITripMaps maps, TripRequest r, Ways ways, CancellationToken cancel, Turns turns, TripVariation variation, TripTimeModel model)
    {
        if (!r.MayFly || !(r.Mounted || r.MayMount)) return MapFailure(NoLandingInArea, needsTiles: false, goalSide: false);
        var flight = await maps.FlightReady(cancel).ConfigureAwait(false);
        if (flight != NavStatus.Ready) return MapFailure(L($"No way there: {NoFlight(flight)}."), flight == NavStatus.NotReady, goalSide: false);
        var (flown, why, made) = await Flown(maps, r, r.From, cancel, turns, variation, model, ways.Exits).ConfigureAwait(false);
        if (ways.Add(RouteKind.Flight, flown ?? MapFailure(L($"No way there: {why}."), needsTiles: false, goalSide: false)) is { } failed) return failed;
        if (made != null && flown != null) await AddSecondFlight(maps, r, ways, made, flown, cancel, turns, variation, model).ConfigureAwait(false);
        return null;
    }

    /// <summary>The flight map's floor may lie this far to the side of a place, and differ this much from the ground map's height for it, in yalms.</summary>
    private const float FlightMapAside = 2.5f, AsHigh = 1f;
    /// <summary>This many more places are flown to where only the flight map has a floor, after those the ground map knows.</summary>
    private const int UnsureChecks = 2;

    /// <summary>
    /// The flight to the best landing in the area: good ones first, then those better left, then tight ones (the rules of
    /// <see cref="FinishRoomy"/>), each time on ground the ground map knows, with someone on it too, before a floor only the flight map has, and
    /// the nearest to the goal first. The flight map's floor may really lie a little to the side, so there nobody standing at the goal moves the landing away from it:
    /// the goal is the one place sure to have a floor. At most <see cref="LandingChecks"/> of them are flown to (<see cref="UnsureChecks"/> more
    /// for those). A landing the last trip was refused stays barred, even where that leaves none: the caller has other ways to come to the
    /// spot. The ones saved on earlier days are a preference only, as in <see cref="Finish"/>.
    /// </summary>
    private static (TripPlan Plan, FlightMade? Made) FlownInto(ITripMaps maps, TripRequest r, LandingArea area, Vector3 start, AirMode mode, Vector3 ground,
        CancellationToken cancel, Turns turns, TripVariation variation, TripTimeModel model)
    {
        var found = FlownIntoBest(maps, r, area, start, mode, ground, cancel, turns, variation, model);
        if (found.Plan is { Failure: null } or { Retryable: true } || variation.RefusedKnown is not { Count: > 0 }) return found;
        var without = FlownIntoBest(maps, r, area, start, mode, ground, cancel, turns, variation with { RefusedKnown = null }, model);
        return without.Plan.Failure == null ? without : found;
    }

    private static (TripPlan Plan, FlightMade? Made) FlownIntoBest(ITripMaps maps, TripRequest r, LandingArea area, Vector3 start, AirMode mode, Vector3 ground,
        CancellationToken cancel, Turns turns, TripVariation variation, TripTimeModel model)
    {
        var places = new AreaPlaces(maps, r, area, start, mode);
        var flown = new List<Vector3>();
        static LandingRule[] Rules(TripRequest? leave) => [new(tight: false, leave, clearBeside: true), new(tight: false, leave), new(tight: false), new(tight: true)];
        var alone = variation.Exact ? null : r with { Occupied = [] };
        var (sure, crowded, unsure) = (Rules(variation.Exact ? null : r), Rules(alone)[1], Rules(alone));
        (LandingRule Rule, bool Known)[] order = [(sure[0], true), (sure[1], true), (crowded, true), (unsure[0], false), (unsure[1], false), (sure[2], true), (unsure[2], false), (sure[3], true), (unsure[3], false)];
        foreach (var (rule, known) in order)
            foreach (var (free, landing, mapped) in places.All())
            {
                cancel.ThrowIfCancellationRequested();
                if (flown.Count >= (known ? LandingChecks : LandingChecks + UnsureChecks)) break;
                if (mapped != known || flown.Exists(f => SameLanding(f, landing)) || !rule.Allows(maps, free, landing, variation)) continue;
                // The air beside a ledge the ground map knows has the ledge's height too: no good floor, whatever keeps the ledge from being one.
                if ((rule == unsure[0] || rule == unsure[1]) && places.BesideMapped(landing)) continue;
                flown.Add(landing);
                var (path, takeOff) = mode == AirMode.Fly ? TakeOffTowards(maps, r, start, free, model, variation, cancel) : (null, new Departure([r.From], null));
                path = Straighter(maps, r, path ?? maps.Fly(start, free, mode, cancel), takeOff);
                if (path.Complete && InArea(maps, r, area, path, mode, turns, takeOff) is { } plan) return (plan, new FlightMade(start, free, mode, ground, path));
            }
        return (places.Unbuilt ? NotAnswered(NavStatus.NotReady, L("the ground where the flight lands")) : MapFailure(NoLandingInArea, needsTiles: false, goalSide: false), null);
    }

    /// <summary>The flight comes down under its own end, which was chosen for it; null where no floor well inside the area lies there.</summary>
    private static TripPlan? InArea(ITripMaps maps, TripRequest r, LandingArea area, AirPath air, AirMode mode, Turns turns, Departure takeOff)
        => air.Points[^1] is { Medium: AirMedium.Air } end && FloorIn(maps, area, end.Position).Value is { At: var landing }
            ? new TripPlan(new[] { Along(air, mode, landing, turns, takeOff) }, !r.Mounted, "", null) : null;

    /// <summary>
    /// The floor straight under a free point, where it lies well inside the area, and whether the ground map knows it; else it is one only the
    /// flight map has.
    /// </summary>
    private static NavAnswer<(Vector3 At, bool Mapped)?> FloorIn(ITripMaps maps, LandingArea area, Vector3 free)
    {
        var below = maps.GroundUnder(free, LandDepth);
        if (!below.IsReady) return new(below.Status, null);
        // The top of water is no floor: neither where one can dive in, nor where one only swims (SolidUnder leaves that out).
        var floor = below.Value ?? (maps.DiveSurface(free) == null ? maps.SolidUnder(free) : null);
        if (floor is not { } y || free.Y - y > LandDepth) return new(NavStatus.Ready, null);
        var landing = new Vector3(free.X, y, free.Z);
        var margin = MathF.Min(AreaMargin, area.Narrowest / 3);
        return new(NavStatus.Ready, area.HorizontalMargin(landing) >= margin && area.VerticalMargin(landing) >= margin ? (landing, below.Value != null) : null);
    }

    /// <summary>The places in an area a flight can come down on, the nearest to the goal first, each looked at once however often they are gone through.</summary>
    private sealed class AreaPlaces(ITripMaps maps, TripRequest r, LandingArea area, Vector3 start, AirMode mode)
    {
        private readonly List<(Vector3 Free, Vector3 Landing, bool Mapped)> found = [];
        private readonly HashSet<Vector3> seen = [];
        private IEnumerator<Vector3>? grid;

        /// <summary>The ground under one of them isn't built yet.</summary>
        public bool Unbuilt { get; private set; }

        /// <summary>Each with whether the ground map knows its floor.</summary>
        public IEnumerable<(Vector3 Free, Vector3 Landing, bool Mapped)> All()
        {
            for (var i = 0; ; i++)
            {
                while (i >= found.Count)
                    if (!LookFurther()) yield break;
                yield return found[i];
            }
        }

        /// <summary>A floor the ground map knows, as high as this one, was found so near that the flight map's floor here may be that one's.</summary>
        public bool BesideMapped(Vector3 landing)
            => found.Exists(f => f.Mapped && MathF.Abs(f.Landing.Y - landing.Y) <= AsHigh && Flat(f.Landing, landing) <= FlightMapAside);

        /// <summary>Looks at the next point of the grid; false when there is none left.</summary>
        private bool LookFurther()
        {
            grid ??= Grid().GetEnumerator();
            if (!grid.MoveNext()) return false;
            var at = grid.Current;
            if (maps.AirNear(at, mode, start) is not { } free || Flat(free, at) > AreaAcross || !seen.Add(free)) return true;
            var floor = FloorIn(maps, area, free);
            if (!floor.IsReady) Unbuilt = true;
            else if (floor.Value is var (landing, mapped)) found.Add((free, landing, mapped));
            return true;
        }

        /// <summary>A yalm over the area's top; in a tall one no higher over the goal than a landing may come down from.</summary>
        private IEnumerable<Vector3> Grid()
        {
            var over = MathF.Min(area.Centre.Y + area.Half.Y, r.To.Y + LandDepth - 2) + 1 - area.Centre.Y;
            return from x in Steps(area.Half.X)
                   from z in Steps(area.Half.Z)
                   let at = area.ToWorld(new Vector3(x, over, z))
                   orderby Flat(at, r.To)
                   select at;

            static IEnumerable<float> Steps(float half)
            {
                var step = MathF.Max(AreaStep, 2 * half / AreaSteps);
                var most = (int)(half / step);
                for (var i = -most; i <= most; i++) yield return i * step;
            }
        }
    }
}
