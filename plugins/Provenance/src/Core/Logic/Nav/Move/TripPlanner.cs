using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Logic.Nav.Air;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Nav.Maps;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>What a trip is planned from: the maps' answers, as <see cref="NavMaps"/> gives them (see <see cref="NavTripMaps"/>).</summary>
public interface ITripMaps
{
    /// <summary>A path on the ground (waits a bounded time for its tiles).</summary>
    Task<NavAnswer<GroundPath?>> Walk(Vector3 from, Vector3 to, CancellationToken cancel);

    /// <summary>Waits a bounded time for the flight map: Ready, or why there is none (NotReady when the wait ran out).</summary>
    Task<NavStatus> FlightReady(CancellationToken cancel);

    /// <summary>The free space nearest a point (the flight map must be ready).</summary>
    Vector3? Lift(Vector3 point, AirMode mode);

    /// <summary>The free space nearest a point that a flight from <paramref name="from"/> can reach.</summary>
    Vector3? AirNear(Vector3 point, AirMode mode, Vector3 from);

    /// <summary>A flight between two free points.</summary>
    AirPath Fly(Vector3 from, Vector3 to, AirMode mode);

    /// <summary>
    /// The height of walkable ground straight below a free point, when the free space reaches down to it (nothing
    /// solid between) within <paramref name="depth"/>; null otherwise.
    /// </summary>
    float? GroundUnder(Vector3 point, float depth);
}

/// <summary>Where a trip starts and what the character may do.</summary>
/// <param name="Range">The trip is done this near the goal.</param>
/// <param name="MayFly">The caller lets it fly.</param>
/// <param name="MayMount">Mounting up is allowed (not carrying something a mount would drop, the zone allows mounts).</param>
public sealed record TripRequest(Vector3 From, Vector3 To, float Range, bool MayFly, bool MayMount, bool Mounted, bool Flying, bool Diving)
{
    /// <summary>Flying or under water now.</summary>
    public bool InAir => Flying || Diving;
}

public enum LegKind : byte { Walk, Fly, Link }

/// <summary>
/// One leg of a trip: walked (or ridden) on the ground, or flown (a flown leg that lands ends just over the ground), or a
/// link taken (<see cref="Link"/>: from its holder to its far end, its two points).
/// </summary>
public sealed record TripLeg(LegKind Kind, IReadOnlyList<Vector3> Points, AirMode Mode = AirMode.Fly, bool Land = false, NavLink? Link = null)
{
    /// <summary>A link taken, from its holder's spot to where it puts the character.</summary>
    public static TripLeg Taking(NavLink link) => new(LegKind.Link, new[] { link.From, link.To }, Link: link);

    /// <summary>Along its corners, in yalms (a link: none, nothing is moved along).</summary>
    public float Length
    {
        get
        {
            if (Kind == LegKind.Link) return 0;
            var sum = 0f;
            for (var i = 1; i < Points.Count; i++) sum += Vector3.Distance(Points[i - 1], Points[i]);
            return sum;
        }
    }
}

/// <summary>A planned trip, or why there can't be one.</summary>
/// <param name="Note">A plain word on a choice made (the ground for a failed flight map), or empty.</param>
/// <param name="Retryable">The failure passes (the map round there is still being built): asking again shortly may work.</param>
public sealed record TripPlan(IReadOnlyList<TripLeg> Legs, bool MountFirst, string Note, string? Failure, bool Retryable = false)
{
    public static TripPlan Fail(string why, bool retryable = false) => new(Array.Empty<TripLeg>(), false, "", why, retryable);
}

/// <summary>
/// Plans a trip. On the ground the map's path is taken (its goal is the nearest floor joined to the start, so a closed
/// pocket such as the hollow inside a rock is never chosen); one that ends right beside the goal counts as getting there.
/// Where flying is allowed and the trip is long (or can't be walked) it is flown: up into the free space over the
/// character, along the flight map to the free space nearest the goal that the flight can reach, down onto the ground
/// straight below, and the rest walked. A goal with no open air near it (in a tunnel, under an overhang) is flown to the
/// nearest point of the ground joined on foot to it that has open air over it (the tunnel's mouth), from the ground or
/// from the air alike. A zone whose flight map couldn't be made goes on the ground with a plain word, never quietly.
/// On the ground the zone's links (lifts, ferries, shards, cosmoliners, a ward's other half) are taken where they make
/// the way quicker or are the only way (<see cref="LinkPlanner"/>). Runs on the thread pool.
/// </summary>
/// <remarks>
/// Stage 4 adds the shipped fix table and the stuck spots learned on this PC here, before the searches: blocked spots
/// and replacement goals. They are left for stage 4 because they are mostly about the special places that stage maps
/// (doors, gates, Cosmic stages, houses), and the learned spots need the stuck reports stage 3 starts to collect.
/// </remarks>
public static class TripPlanner
{
    /// <summary>Further than this on the ground, ride.</summary>
    public const float RideFrom = 40f;
    /// <summary>A way at least this long is flown where flying is allowed.</summary>
    public const float FlyFrom = 60f;
    /// <summary>A flight that lands ends this high over the ground (then the mount is brought down).</summary>
    public const float Hover = 1f;
    /// <summary>The free space under a flight's end must reach the ground within this.</summary>
    private const float LandDepth = 12f;
    /// <summary>Looking for a tunnel's mouth: every this many yalms out along the walking path from the goal.</summary>
    private const float MouthStep = 6f;
    /// <summary>A tunnel's mouth is looked for this far out along the walking path at most.</summary>
    private const float MouthReach = 300f;
    /// <summary>A way ending this near the goal (or within the trip's range) and this little above or below counts as there.</summary>
    internal const float Beside = 1.5f, BesideRise = 3f;

    /// <param name="links">
    /// The zone's links usable now (lifts, ferries, shards, cosmoliners …; see <see cref="LinkPlanner"/>), taken on the
    /// ground when they make the way quicker or are the only way. Null or empty: walking and flying only.
    /// </param>
    public static async Task<TripPlan> Plan(ITripMaps maps, TripRequest r, CancellationToken cancel, IReadOnlyList<NavLink>? links = null)
    {
        if (r.InAir) return await FromTheAir(maps, r, cancel).ConfigureAwait(false);

        var walk = await maps.Walk(r.From, r.To, cancel).ConfigureAwait(false);
        if (walk.Status != NavStatus.Ready || walk.Value is not { } ground) return NotAnswered(walk.Status, "the ground");
        var (onFoot, why, passing) = Judge(ground, r.To, r.Range);
        var length = ground.Corners.Count > 0 ? ground.Length : Vector3.Distance(r.From, r.To);
        var wantsAir = r.MayFly && (r.Mounted || r.MayMount) && (!onFoot || length >= FlyFrom);
        var note = "";
        string? failure = null;
        if (wantsAir)
        {
            var flight = await maps.FlightReady(cancel).ConfigureAwait(false);
            if (flight == NavStatus.Ready)
            {
                var (flown, flightWhy) = await Flown(maps, r, r.From, cancel).ConfigureAwait(false);
                if (flown != null) return await Finish(maps, r, flown, cancel).ConfigureAwait(false);
                if (!onFoot) failure = $"No way there: {why}, and {flightWhy}.";
                else note = $"No way through the air was found ({flightWhy}); going on the ground.";
            }
            else if (!onFoot)
            {
                failure = $"No way there: {why}, and {NoFlight(flight)}.";
                passing |= flight == NavStatus.NotReady;
            }
            else note = flight == NavStatus.NoFlightMap ? "This zone's flight map couldn't be made; going on the ground." : "";
        }

        // On the ground: a link may be the only way, or quicker than the walk (a link costs at least its ride's time).
        if (links is { Count: > 0 } && (!onFoot || length > Cheapest(links)))
        {
            var direct = new LinkWalkAnswer(onFoot ? new LinkWalk(ground.Corners, length) : null, passing);
            var routed = await LinkPlanner.Plan(new MapWalks(maps), r.From, r.To, r.Range, links, cancel, direct).ConfigureAwait(false);
            if (routed.Route is { Links.Count: > 0 } route) return ViaLinks(r, route, note);
            passing |= routed.Passing;
        }

        if (failure != null) return TripPlan.Fail(failure, passing);
        if (!onFoot) return TripPlan.Fail($"No way there: {why}.", passing);
        return new TripPlan(new[] { new TripLeg(LegKind.Walk, ground.Corners) }, r.MayMount && !r.Mounted && length >= RideFrom, note, null);
    }

    /// <summary>A walk shorter than this before or after a link is left out (a leg ends within 0.8 of its end anyway).</summary>
    private const float NothingToWalk = 1f;

    /// <summary>The least a link costs: a walk no longer than this is never beaten by one.</summary>
    private static float Cheapest(IReadOnlyList<NavLink> links)
    {
        var least = float.MaxValue;
        foreach (var l in links) least = MathF.Min(least, l.Cost);
        return least;
    }

    /// <summary>A way over links as legs: each walk (left out when there's nothing to walk), each link; ridden when the first walk is far.</summary>
    private static TripPlan ViaLinks(TripRequest r, LinkRoute route, string note)
    {
        var legs = new List<TripLeg>();
        for (var i = 0; i < route.Walks.Count; i++)
        {
            var w = route.Walks[i];
            if (w.Points.Count >= 2 && w.Length >= NothingToWalk) legs.Add(new TripLeg(LegKind.Walk, w.Points));
            if (i < route.Links.Count) legs.Add(TripLeg.Taking(route.Links[i]));
        }
        var ride = r.MayMount && !r.Mounted && legs[0].Kind == LegKind.Walk && legs[0].Length >= RideFrom;
        return new TripPlan(legs, ride, note, null);
    }

    /// <summary>The ground map's walks for the search over links, judged as the trip judges its own.</summary>
    private sealed class MapWalks(ITripMaps maps) : ILinkWalks
    {
        public async Task<LinkWalkAnswer> Walk(Vector3 from, Vector3 to, float range, CancellationToken cancel)
        {
            var walk = await maps.Walk(from, to, cancel).ConfigureAwait(false);
            if (walk.Status != NavStatus.Ready || walk.Value is not { } ground) return new LinkWalkAnswer(null, walk.Status == NavStatus.NotReady);
            var (onFoot, _, passing) = Judge(ground, to, range);
            if (!onFoot) return new LinkWalkAnswer(null, passing);
            var points = ground.Corners.Count >= 2 ? ground.Corners : new[] { from, from };
            return new LinkWalkAnswer(new LinkWalk(points, ground.Length), false);
        }
    }

    /// <summary>Flying or diving already: fly on, or come down where the character is and walk.</summary>
    private static async Task<TripPlan> FromTheAir(ITripMaps maps, TripRequest r, CancellationToken cancel)
    {
        var flight = await maps.FlightReady(cancel).ConfigureAwait(false);
        var below = maps.GroundUnder(r.From, 200f);
        string note;
        if (flight == NavStatus.Ready)
        {
            var ground = below is { } y ? new Vector3(r.From.X, y, r.From.Z) : r.From;
            var (flown, flightWhy) = await Flown(maps, r, ground, cancel).ConfigureAwait(false);
            if (flown != null) return await Finish(maps, r, flown, cancel).ConfigureAwait(false);
            note = $"No way through the air was found ({flightWhy}); landing here and going on the ground.";
        }
        else note = flight == NavStatus.NoFlightMap ? "This zone's flight map couldn't be made; landing here and going on the ground." : $"Landing here: {NoFlight(flight)}.";
        if (below is not { } floor || r.Diving) return TripPlan.Fail($"Can't fly on and no ground below to land on ({NoFlight(flight)}).", flight == NavStatus.NotReady);
        var landing = new Vector3(r.From.X, floor, r.From.Z);
        var down = new TripLeg(LegKind.Fly, new[] { r.From, landing + new Vector3(0, Hover, 0) }, AirMode.Fly, Land: true);
        var walk = await maps.Walk(landing, r.To, cancel).ConfigureAwait(false);
        if (walk.Status != NavStatus.Ready || walk.Value is not { } path) return NotAnswered(walk.Status, "the ground");
        var (onFoot, why, passing) = Judge(path, r.To, r.Range);
        if (!onFoot) return TripPlan.Fail($"No way there: {why}, and it can't be flown ({NoFlight(flight)}).", passing);
        return new TripPlan(new[] { down, new TripLeg(LegKind.Walk, path.Corners) }, false, note, null);
    }

    /// <summary>The flight: its leg, and where it lands (null: it ends in the air at the goal).</summary>
    private sealed record Flight(TripLeg Leg, Vector3? Landing);

    /// <param name="ground">The character's ground (under it, when it is in the air): where a way on foot from the goal heads for.</param>
    private static async Task<(Flight? Flight, string Why)> Flown(ITripMaps maps, TripRequest r, Vector3 ground, CancellationToken cancel)
    {
        var mode = r.Diving ? AirMode.Either : AirMode.Fly;
        var lifted = r.InAir ? r.From : r.From + new Vector3(0, 1, 0);
        if (maps.Lift(lifted, mode) is not { } start) return (null, "there's no open air to take off into here");
        var goal = maps.AirNear(r.To + new Vector3(0, 1, 0), mode, start);
        if (goal == null && !r.Diving)
        {
            // Under water: a dive may reach it.
            mode = AirMode.Either;
            goal = maps.AirNear(r.To + new Vector3(0, 1, 0), mode, start);
        }
        if (goal == null)
        {
            // In a tunnel or a cave: the ground joined on foot to the goal, out from it towards the character, until
            // there is open air over it (the way from the goal ends on the goal's own ground, joined or not).
            var fromGoal = await maps.Walk(r.To, ground, cancel).ConfigureAwait(false);
            if (fromGoal.IsReady && fromGoal.Value is { Corners.Count: > 1 } outward) goal = Mouth(maps, outward.Corners, mode, start);
        }
        if (goal is not { } end) return (null, "there's no open air near it that a flight reaches");
        var path = maps.Fly(start, end, mode);
        if (!path.Complete)
            return (null, path.Reason switch
            {
                AirReason.DifferentRegions => "the air round it doesn't join the air here",
                AirReason.SearchLimit => "the flight search gave up",
                _ => "the flight map found no route",
            });
        var points = new List<Vector3>(path.Points.Count + 2) { r.From };
        foreach (var p in path.Points) points.Add(p.Position);
        // Under water (a dive), or the goal is open air with no ground below (it is flown to as it is).
        if (maps.GroundUnder(end, LandDepth) is not { } floor || mode == AirMode.Either && path.Points[^1].Medium == AirMedium.Water)
            return (new Flight(new TripLeg(LegKind.Fly, points, mode), null), "");
        var landing = new Vector3(end.X, floor, end.Z);
        points.Add(landing + new Vector3(0, Hover, 0));
        return (new Flight(new TripLeg(LegKind.Fly, points, mode, Land: true), landing), "");
    }

    /// <summary>A flight ending away from the goal (a tunnel's mouth) is followed by the walk from where it lands.</summary>
    private static async Task<TripPlan> Finish(ITripMaps maps, TripRequest r, Flight flight, CancellationToken cancel)
    {
        var mount = !r.Mounted;
        if (flight.Landing is not { } landing || Near(landing, r.To, r.Range))
            return new TripPlan(new[] { flight.Leg }, mount, "", null);
        var walk = await maps.Walk(landing, r.To, cancel).ConfigureAwait(false);
        if (walk.Status != NavStatus.Ready || walk.Value is not { } ground) return NotAnswered(walk.Status, "the ground where the flight lands");
        var (onFoot, why, passing) = Judge(ground, r.To, r.Range);
        if (!onFoot) return TripPlan.Fail($"No way there: the flight lands {Vector3.Distance(landing, r.To):0} yalms from it, and from there {why}.", passing);
        return new TripPlan(new[] { flight.Leg, new TripLeg(LegKind.Walk, ground.Corners) }, mount, "", null);
    }

    /// <summary>Out along a walking path from the goal: the first point with open air over it that the flight reaches.</summary>
    private static Vector3? Mouth(ITripMaps maps, IReadOnlyList<Vector3> fromGoal, AirMode mode, Vector3 start)
    {
        var gone = 0f;
        for (var i = 1; i < fromGoal.Count && gone < MouthReach; i++)
        {
            var leg = fromGoal[i] - fromGoal[i - 1];
            var length = leg.Length();
            if (length < 1e-4f) continue;
            for (var d = MouthStep - gone % MouthStep; d <= length && gone + d < MouthReach; d += MouthStep)
            {
                var at = fromGoal[i - 1] + leg / length * d;
                if (maps.AirNear(at + new Vector3(0, 1, 0), mode, start) is { } free && Vector2.Distance(new(free.X, free.Z), new(at.X, at.Z)) <= 4f)
                    return free;
            }
            gone += length;
        }
        return null;
    }

    /// <summary>Whether a ground path gets there, and if not, the plain reason and whether it passes.</summary>
    private static (bool OnFoot, string Why, bool Passing) Judge(GroundPath ground, Vector3 goal, float range)
    {
        if (ground.Links.Count > 0) return (false, "the map's way there takes a drop or a jump off a ledge, which Provenance's movement doesn't do yet", false);
        switch (ground.End)
        {
            case PathEnd.StartOffMesh: return (false, "the map has no ground where you stand (step a few yalms and try again)", false);
            case PathEnd.GoalOffMesh: return (false, "the map has no ground near it", false);
            case PathEnd.NeedsTiles: return (false, "the map round there is still being built (try again in a moment)", true);
        }
        if (ground.Corners.Count == 0) return (false, "the map found no way on foot", false);
        var end = ground.Corners[^1];
        if (ground.End == PathEnd.Complete || Near(end, goal, range)) return (true, "", false);
        var flat = Vector2.Distance(new Vector2(end.X, end.Z), new Vector2(goal.X, goal.Z));
        return (false, $"on foot the map's way ends {flat:0} yalms short of it", false);
    }

    /// <summary>
    /// Whether a ground path gets to <paramref name="goal"/> as a trip judges it: complete, or ending right beside it,
    /// and over no drop or jump of the map (the mover doesn't take them yet). The bench uses the same rule.
    /// </summary>
    public static bool WalkGetsThere(GroundPath ground, Vector3 goal, float range) => Judge(ground, goal, range).OnFoot;

    /// <summary>A way on the ground ending at <paramref name="a"/> gets to the goal (within its range, or right beside it, across; little above or below).</summary>
    internal static bool GetsThere(Vector3 a, Vector3 goal, float range) => Near(a, goal, range);

    private static bool Near(Vector3 a, Vector3 goal, float range)
        => Vector2.Distance(new Vector2(a.X, a.Z), new Vector2(goal.X, goal.Z)) <= MathF.Max(range, Beside) && MathF.Abs(a.Y - goal.Y) <= BesideRise;

    private static string NoFlight(NavStatus flight) => flight switch
    {
        NavStatus.NoFlightHere => "nobody flies here",
        NavStatus.NoFlightMap => "this zone's flight map couldn't be made",
        NavStatus.NotReady => "the flight map is still being built",
        _ => "there's no flight map",
    };

    private static TripPlan NotAnswered(NavStatus status, string what) => status switch
    {
        NavStatus.Off => TripPlan.Fail("Provenance's own navigation is switched off."),
        NavStatus.NotMapped => TripPlan.Fail("This zone has no map (Provenance's navigation doesn't cover it)."),
        _ => TripPlan.Fail($"The map of {what} is still being built; try again in a moment.", retryable: true),
    };
}
