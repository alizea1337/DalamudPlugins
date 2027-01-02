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

    /// <summary>
    /// The flight to the best landing in the area: good ones first, then those better left, then tight ones (the rules of
    /// <see cref="FinishRoomy"/>), each time the nearest to the goal first. At most <see cref="LandingChecks"/> of them are flown to. A landing
    /// refused before stays barred, even where that leaves none: the caller has other ways to come to the spot.
    /// </summary>
    private static (TripPlan Plan, FlightMade? Made) FlownInto(ITripMaps maps, TripRequest r, LandingArea area, Vector3 start, AirMode mode, Vector3 ground,
        CancellationToken cancel, Turns turns, TripVariation variation, TripTimeModel model)
    {
        var places = new AreaPlaces(maps, r, area, start, mode);
        var flown = new List<Vector3>();
        var leave = variation.Exact ? null : r;
        LandingRule[] rules = [new(tight: false, leave, clearBeside: true), new(tight: false, leave), new(tight: false), new(tight: true)];
        foreach (var rule in rules)
            foreach (var (free, landing) in places.All())
            {
                cancel.ThrowIfCancellationRequested();
                if (flown.Exists(f => SameLanding(f, landing)) || !rule.Allows(maps, free, landing, variation)) continue;
                flown.Add(landing);
                var (path, takeOff) = mode == AirMode.Fly ? TakeOffTowards(maps, r, start, free, model, variation, cancel) : (null, new Departure([r.From], null));
                path = Straighter(maps, r, path ?? maps.Fly(start, free, mode, cancel), takeOff);
                if (path.Complete && InArea(maps, r, area, path, mode, turns, takeOff) is { } plan) return (plan, new FlightMade(start, free, mode, ground, path));
                if (flown.Count == LandingChecks) return (MapFailure(NoLandingInArea, needsTiles: false, goalSide: false), null);
            }
        return (places.Unbuilt ? NotAnswered(NavStatus.NotReady, L("the ground where the flight lands")) : MapFailure(NoLandingInArea, needsTiles: false, goalSide: false), null);
    }

    /// <summary>The flight comes down under its own end, which was chosen for it; null where no floor well inside the area lies there.</summary>
    private static TripPlan? InArea(ITripMaps maps, TripRequest r, LandingArea area, AirPath air, AirMode mode, Turns turns, Departure takeOff)
        => air.Points[^1] is { Medium: AirMedium.Air } end && FloorIn(maps, area, end.Position).Value is { } landing
            ? new TripPlan(new[] { Along(air, mode, landing, turns, takeOff) }, !r.Mounted, "", null) : null;

    /// <summary>The floor straight under a free point, where it lies well inside the area: the ground map's, else the one only the flight map has.</summary>
    private static NavAnswer<Vector3?> FloorIn(ITripMaps maps, LandingArea area, Vector3 free)
    {
        var below = maps.GroundUnder(free, LandDepth);
        if (!below.IsReady) return new(below.Status, null);
        // Over water the flight map's floor is its surface.
        var floor = below.Value ?? (maps.DiveSurface(free) == null ? maps.SolidUnder(free) : null);
        if (floor is not { } y || free.Y - y > LandDepth) return new(NavStatus.Ready, null);
        var landing = new Vector3(free.X, y, free.Z);
        var margin = MathF.Min(AreaMargin, area.Narrowest / 3);
        return new(NavStatus.Ready, area.HorizontalMargin(landing) >= margin && area.VerticalMargin(landing) >= margin ? landing : null);
    }

    /// <summary>The places in an area a flight can come down on, the nearest to the goal first, each looked at once however often they are gone through.</summary>
    private sealed class AreaPlaces(ITripMaps maps, TripRequest r, LandingArea area, Vector3 start, AirMode mode)
    {
        private readonly List<(Vector3 Free, Vector3 Landing)> found = [];
        private readonly HashSet<Vector3> seen = [];
        private IEnumerator<Vector3>? grid;

        /// <summary>The ground under one of them isn't built yet.</summary>
        public bool Unbuilt { get; private set; }

        public IEnumerable<(Vector3 Free, Vector3 Landing)> All()
        {
            for (var i = 0; ; i++)
            {
                while (i >= found.Count)
                    if (!LookFurther()) yield break;
                yield return found[i];
            }
        }

        /// <summary>Looks at the next point of the grid; false when there is none left.</summary>
        private bool LookFurther()
        {
            grid ??= Grid().GetEnumerator();
            if (!grid.MoveNext()) return false;
            var at = grid.Current;
            if (maps.AirNear(at, mode, start) is not { } free || Flat(free, at) > AreaAcross || !seen.Add(free)) return true;
            var floor = FloorIn(maps, area, free);
            if (!floor.IsReady) Unbuilt = true;
            else if (floor.Value is { } landing) found.Add((free, landing));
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
