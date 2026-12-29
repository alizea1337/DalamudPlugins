using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Nav.Air;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// Another start for a flight found (<paramref name="Leg"/>: the flight with it), better than the planned one but through air the flight map
/// doesn't call free: taken only where the game's own collision shows a mount's body room along <paramref name="Unproven"/>.
/// </summary>
internal sealed record FlightStart(TripLeg Leg, IReadOnlyList<Vector3> Unproven)
{
    /// <summary>The ground map has open ground under all of it: no narrow tip stands up into it that thin rays may pass.</summary>
    public bool Open { get; init; }

    /// <param name="crossesSolid">Whether the straight line between two points goes through anything solid in the game.</param>
    public bool Clear(Func<Vector3, Vector3, bool> crossesSolid)
        => BodyRoom.RoomToComeRound(Unproven[1], Unproven[2], crossesSolid)
            && (Open || Enumerable.Range(2, Unproven.Count - 2).All(i => BodyRoom.NothingUnder(Unproven[i - 1], Unproven[i], crossesSolid)))
            && BodyRoom.Clear(Unproven, crossesSolid);
}

/// <summary>
/// The free point nearest a character beside a rock or a wall lies to one side (the flight map's columns are two yalms wide and keep a whole
/// column off anything solid), so the mount hopped aside to it and often came back over where it stood. Worked out here, after the flight
/// itself: straight up over the character and on from there into the line found. The planned start stays for where none of these is clear.
/// </summary>
internal static class FlightStarts
{
    /// <summary>The planned start lies less than this aside: it is straight up already.</summary>
    private const float AsideFrom = 0.6f;
    /// <summary>Heights over the character a flight goes on from, lowest first: the take-off itself lifts a mount 1.7 to 2.2 yalms.</summary>
    private static readonly float[] Rises = [2.2f, 3f, 4f, 5f];
    /// <summary>The line found is joined at a corner within this far along it.</summary>
    private const float JoinWithin = 30f;
    /// <summary>From one of these distances on, the way to that corner has to be free on the flight map again; up to it the game is asked.</summary>
    private static readonly float[] ProvenFrom = [3f, 6f, 9f, 12f, 16f];
    /// <summary>At most this many starts are offered: each asks the game for some hundred rays in one frame.</summary>
    private const int Most = 4;
    /// <summary>The way up is asked for from this high over the ground: lower, the ground the character stands on would be in it.</summary>
    private const float OffTheGround = 1f;

    public static IReadOnlyList<FlightStart> Of(ITripMaps maps, TripLeg flight, TripTimeModel times)
    {
        var p = flight.Points;
        if (flight is not { Kind: LegKind.Fly, Mode: AirMode.Fly, Ramp: null } || p.Count < 3 || Across(p[0], p[1]) < AsideFrom) return [];
        var starts = new List<FlightStart>();
        foreach (var join in Joins(flight))
            foreach (var rise in Rises)
            {
                if (starts.Count >= Most) return starts;
                var over = p[0] + rise * Vector3.UnitY;
                if (Onto(maps, p, over, join) is not { } proven || !Better(p, [p[0], over], join)) continue;
                starts.Add(new(flight.Starting([p[0], over], join), [p[0] + OffTheGround * Vector3.UnitY, over, proven]) { Open = maps.WalkHeight(p[0], proven) != null });
            }
        return starts;
    }

    /// <summary>The corners a new start may lead to, farthest first; the corner over the landing is the last of them.</summary>
    private static IEnumerable<int> Joins(TripLeg flight)
    {
        var p = flight.Points;
        var last = p.Count - (flight.Land ? 2 : 1);
        var gone = 0f;
        var to = 2;
        while (to < last && (gone += Vector3.Distance(p[to - 1], p[to])) < JoinWithin) to++;
        for (var i = Math.Min(to, last); i >= 2; i--) yield return i;
    }

    /// <summary>
    /// How far along the straight line from <paramref name="from"/> to the corner <paramref name="join"/> the game has to be asked, the rest
    /// being free on the map; null where the map never calls it free, or it climbs or falls more steeply than what it replaces.
    /// </summary>
    private static Vector3? Onto(ITripMaps maps, IReadOnlyList<Vector3> p, Vector3 from, int join)
    {
        var steepest = AirLine.Steepest;
        for (var i = 2; i <= join; i++) steepest = MathF.Max(steepest, AirLine.Steepness(p[i - 1], p[i]));
        if (AirLine.Steepness(from, p[join]) > steepest + 1e-3f) return null;
        var length = Vector3.Distance(from, p[join]);
        foreach (var on in ProvenFrom)
        {
            if (on >= length) return p[join];
            var at = Vector3.Lerp(from, p[join], on / length);
            if (maps.AirTurnClear(at, p[join])) return at;
        }
        return null;
    }

    /// <summary>The new start with the piece after it is shorter, or turns less, than the one planned.</summary>
    private static bool Better(IReadOnlyList<Vector3> p, IReadOnlyList<Vector3> head, int join)
        => AirLine.Cost([.. head, .. p.Skip(join).Take(2)]) < AirLine.Cost([.. p.Take(join + 2)]);

    private static float Across(Vector3 a, Vector3 b) => Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));
}
