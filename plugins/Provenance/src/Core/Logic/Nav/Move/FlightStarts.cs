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
/// <param name="Strays">Ways a mount may take instead of the line, climbing less or more than expected: its outline has to be clear along them too.</param>
internal sealed record FlightStart(TripLeg Leg, IReadOnlyList<Vector3> Unproven, IReadOnlyList<(Vector3 From, Vector3 To)> Strays)
{
    /// <summary>The ground map has open ground under all of it: no narrow tip stands up into it that thin rays may pass.</summary>
    public bool Open { get; init; }

    /// <param name="crossesSolid">Whether the straight line between two points goes through anything solid in the game.</param>
    public bool Clear(Func<Vector3, Vector3, bool> crossesSolid)
        => Strays.All(s => BodyRoom.Outline(s.From, s.To, crossesSolid))
            && (Leg.Ramp != null || BodyRoom.RoomToComeRound(Unproven[1], Unproven[2], crossesSolid))
            && (Open || Enumerable.Range(2, Unproven.Count - 2).All(i => BodyRoom.NothingUnder(Unproven[i - 1], Unproven[i], crossesSolid)))
            && BodyRoom.Clear(Unproven, crossesSolid);
}

/// <summary>
/// The free point nearest a character beside a rock or a wall lies to one side (the flight map's columns are two yalms wide and keep a whole
/// column off anything solid), so the mount hopped aside to it and often came back over where it stood. Worked out here, after the flight
/// itself: on the move (<see cref="ForwardTakeOff"/>, whose own check needs the lowest free air of the flight map all the way), else straight
/// up over the character, and on from there into the line found. The planned start stays for where none of these is clear.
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
    /// <summary>At most this many starts of a kind are offered: each asks the game for some hundred rays in one frame.</summary>
    private const int Most = 4;
    /// <summary>The way up is asked for from this high over the ground: lower, the ground the character stands on would be in it.</summary>
    private const float OffTheGround = 1f;

    /// <summary>A take-off on the move is expected to be off the ground by this much where its way along the ground ends (1.7 to 2.2 yalms measured).</summary>
    private const float HopHeight = 1.8f;
    /// <summary>A take-off on the move climbs at most this far over the line it joins, not up only to come down again.</summary>
    private const float OverTheLine = 1f;

    public static IReadOnlyList<FlightStart> Of(ITripMaps maps, TripLeg flight, TripTimeModel times)
        => flight is { Kind: LegKind.Fly, Mode: AirMode.Fly, Ramp: null, Points.Count: > 2 }
            ? [.. OnTheMove(maps, flight, times).Take(Most), .. StraightUp(maps, flight)]
            : [];

    /// <summary>
    /// Riding on from the jump, up a ramp towards the line's corner and on to it: over the ground's own height, not the flight map's lowest
    /// free air. The ground map says there is ground all along the hop, the game's collision whether there is room.
    /// </summary>
    private static IEnumerable<FlightStart> OnTheMove(ITripMaps maps, TripLeg flight, TripTimeModel times)
    {
        var p = flight.Points;
        var hop = MathF.Max(0, times.TakeOffYalms);
        var climb = Math.Clamp(times.ClimbDegrees, TripTimeModel.LeastClimbDegrees, TripTimeModel.MostClimbDegrees) * MathF.PI / 180f;
        var told = MathF.Min(climb + ForwardTakeOff.ClimbExtraDegrees * MathF.PI / 180f, 80f * MathF.PI / 180f);
        uint? creep = null;
        foreach (var join in Joins(flight))
        {
            var d = p[join] - p[0] with { Y = p[join].Y };
            var room = d.Length();
            if (room < hop + ForwardTakeOff.Lengths[^1]) continue;
            d /= room;
            if (ForwardTakeOff.GroundUnderHop(maps, p[0], d, hop) is not { } ground || !maps.GroundPathClear([p[0], (p[0] + d * hop) with { Y = ground }])) continue;
            var lift = (p[0] + d * hop) with { Y = ground + HopHeight };
            foreach (var length in ForwardTakeOff.Lengths)
            {
                if (hop + length > room) continue;
                Vector3 Up(float angle) => lift + d * length + Vector3.UnitY * (length * MathF.Tan(angle));
                var end = Up(climb);
                if (end.Y > p[join].Y + OverTheLine || Onto(maps, p, end, join) is not { } proven) continue;
                IReadOnlyList<Vector3> head = [p[0], lift, end];
                if (Length([.. head, p[join]]) > Length(p.Take(join + 1)) + ForwardTakeOff.MostAdded) continue;
                var (low, high) = (lift + d * length + Vector3.UnitY * (length * MathF.Tan(climb) / 2), Up(told));
                yield return new(flight.Starting(head, join) with
                    { Ramp = new TakeOffRamp(0, 2, 0, length, null, creep ??= ForwardTakeOff.CreepGround(maps, p[0])) },
                    [p[0] + OffTheGround * Vector3.UnitY, lift, end, proven], [(lift, low), (low, end), (lift, high), (high, end)]) { Open = maps.WalkHeight(p[0], proven) != null };
            }
        }
    }

    private static List<FlightStart> StraightUp(ITripMaps maps, TripLeg flight)
    {
        var p = flight.Points;
        var starts = new List<FlightStart>();
        if (Across(p[0], p[1]) < AsideFrom) return starts;
        foreach (var join in Joins(flight))
            foreach (var rise in Rises)
            {
                if (starts.Count >= Most) return starts;
                var over = p[0] + rise * Vector3.UnitY;
                if (Onto(maps, p, over, join) is not { } proven || !Better(p, [p[0], over], join)) continue;
                starts.Add(new(flight.Starting([p[0], over], join), [p[0] + OffTheGround * Vector3.UnitY, over, proven], []) { Open = maps.WalkHeight(p[0], proven) != null });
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

    private static float Length(IEnumerable<Vector3> line) => line.Zip(line.Skip(1), Vector3.Distance).Sum();

    private static float Across(Vector3 a, Vector3 b) => Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));
}
