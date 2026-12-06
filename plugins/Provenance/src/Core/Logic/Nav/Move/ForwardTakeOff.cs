using System;
using System.Collections.Generic;
using System.Numerics;
using Provenance.Core.Logic.Nav.Air;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// The forward take-off of a flight leg from the ground (<see cref="ForwardTakeOff"/>), by index into the leg's points: the take-off spot
/// <paramref name="Spot"/> (0: where the character stands; 1: the end of a ground run of <paramref name="Run"/> yalms ridden first), the
/// lift-off point after it (where the mount is expected to fly) and the ramp's end <paramref name="End"/>, where the flight map's way
/// starts, <paramref name="Length"/> yalms across from the lift-off at the climb angle.
/// </summary>
/// <param name="Upward">
/// Today's straight-up start to the same ramp's end, for when the game's own collision ray finds the ramp blocked
/// (<see cref="TripPlan.CheckFlightStart"/>): the character's spot, the free point over it, the ramp's end. Null where that isn't
/// clear on the flight map either.
/// </param>
internal sealed record TakeOffRamp(int Spot, int End, float Run, float Length, IReadOnlyList<Vector3>? Upward)
{
    /// <summary>The lift-off point's index: the corner before the ramp's end.</summary>
    public int Lift => End - 1;

    /// <summary>For the debug log: how the flight starts.</summary>
    public string Line => FormattableString.Invariant($"takes off forward: a {Length:0}-yalm ramp{(Run > 0 ? $" after riding {Run:0.0} yalms" : "")}");
}

/// <summary>
/// A flight from the ground starts with a forward take-off (the owner's design): facing the way it flies, the mount moves on from the
/// first jump and climbs as it goes, instead of rising on the spot, turning and then leaving. From the take-off spot towards the flight's
/// goal: the distance a moving take-off covers before the mount flies (<see cref="TripTimeModel.TakeOffYalms"/>), then a ramp of
/// <see cref="Lengths"/> yalms across (the longest that fits) at the mount's climb angle (<see cref="TripTimeModel.ClimbDegrees"/>), both
/// measured by Provenance itself and so adjusting themselves. A ramp fits where the flight map shows it free all the way, and also the
/// lines a mount climbing half as steeply, or as steeply as it is told (<see cref="ClimbExtraDegrees"/> more), would fly: a mount that
/// climbs less than expected still reaches the ramp's end from below it. The game's own collision ray checks it again before steering
/// (<see cref="TripPlan.CheckFlightStart"/>). With a draw from the trip's <see cref="TripStream.GroundRun"/> stream (never in exact
/// mode) the character first rides a few yalms along the ground (walkable and joined on the ground map), then takes off moving. Where no
/// ramp fits (a roof over the spot, a wall ahead) the flight takes off straight up as before. A flight planned in the air never gets one.
/// </summary>
/// <remarks>
/// The idea of a forward ramp tried long to short is the route-choice research's (techniques, take-off trajectories); the code and the
/// numbers here are Provenance's own, the numbers starting values.
/// </remarks>
internal static class ForwardTakeOff
{
    /// <summary>The ramp's lengths across tried, longest first (the owner's 12, 8, 5 and 3 yalms).</summary>
    public static readonly float[] Lengths = [12f, 8f, 5f, 3f];

    /// <summary>
    /// The mount is told to climb this much steeper than the ramp (degrees): a mount that climbs only as steeply as the ramp then shows
    /// that it can't climb steeper (<see cref="Trip.ClimbWatch"/> learns a climb only when it is clearly shallower than told).
    /// </summary>
    public const float ClimbExtraDegrees = 5f;

    /// <summary>A ground run is ridden on this share of take-offs (a starting value: "sometimes").</summary>
    public const float RunShare = 0.4f;

    /// <summary>A ground run is this long at least and at most (the owner's "up to 6 yalms").</summary>
    public const float RunLeast = 2f, RunMost = 6f;

    /// <summary>The ground run's end keeps at least this far off the edge of walkable ground (the mount is wide).</summary>
    public const float RunClearance = 0.3f;

    /// <summary>The ground run's end lies at most this far above or below where the character stands (a step, not another floor).</summary>
    public const float RunRise = 1.5f;

    /// <summary>The free point the lift-off is put in lies at most this far across from where the take-off's distance ends.</summary>
    private const float LiftAcross = 1f;

    /// <summary>
    /// The forward take-off from where the character stands towards <paramref name="toward"/> (the flight's goal in the free air), or
    /// null where none fits: the corners before the flight map's way (the character's spot, the ground run's end, the lift-off point),
    /// the ramp's end (where the flight search starts) and the ramp as the leg keeps it.
    /// </summary>
    /// <param name="lifted">The free point over the character (today's straight-up start).</param>
    public static (IReadOnlyList<Vector3> Corners, Vector3 End, TakeOffRamp Ramp)? Plan(ITripMaps maps, TripRequest r, Vector3 lifted, Vector3 toward,
        TripTimeModel times, TripVariation variation)
    {
        if (r.InAir) return null;
        var flat = Flat(toward - r.From);
        if (flat.Length() < 1f) return null;
        var d = Vector3.Normalize(flat);
        var (spot, run) = GroundRun(maps, r.From, d, variation);
        if (maps.Lift(spot + Vector3.UnitY, AirMode.Fly) is not { } over) return null;
        var hop = MathF.Max(0, times.TakeOffYalms);
        var climb = Math.Clamp(times.ClimbDegrees, TripTimeModel.LeastClimbDegrees, TripTimeModel.MostClimbDegrees) * MathF.PI / 180f;
        var told = MathF.Min(climb + ClimbExtraDegrees * MathF.PI / 180f, 80f * MathF.PI / 180f);
        var room = Flat(toward - spot).Length();
        // Where the take-off's distance ends: in the free air there (over ground that rises, higher).
        var lift = over;
        if (hop > 0.1f)
        {
            var reached = spot + d * hop;
            if (maps.Lift(reached + Vector3.UnitY, AirMode.Fly) is not { } free || Flat(free - reached).Length() > LiftAcross
                || free.Y - over.Y > hop * MathF.Tan(told) || !maps.AirTurnClear(over, free)) return null;
            lift = free;
        }
        foreach (var length in Lengths)
        {
            // Not past the goal's own air.
            if (hop + length > room) continue;
            var across = lift + d * length;
            var end = across + Vector3.UnitY * (length * MathF.Tan(climb));
            var low = across + Vector3.UnitY * (length * MathF.Tan(climb) / 2);
            var high = across + Vector3.UnitY * (length * MathF.Tan(told));
            if (!maps.AirTurnClear(lift, end) || !maps.AirTurnClear(lift, low) || !maps.AirTurnClear(low, end)
                || !maps.AirTurnClear(lift, high) || !maps.AirTurnClear(high, end)) continue;
            IReadOnlyList<Vector3> corners = run > 0 ? [r.From, spot, lift] : [r.From, lift];
            IReadOnlyList<Vector3>? upward = maps.AirTurnClear(lifted, end) ? [r.From, lifted, end] : null;
            return (corners, end, new TakeOffRamp(run > 0 ? 1 : 0, corners.Count, run, length, upward));
        }
        return null;
    }

    /// <summary>
    /// The ground run before the take-off, drawn at the character's place from the trip's <see cref="TripStream.GroundRun"/> stream (none
    /// in exact mode): on <see cref="RunShare"/> of them, <see cref="RunLeast"/> to <see cref="RunMost"/> yalms along the flight's direction,
    /// its end on walkable ground off the edge, joined on foot to where the character stands. The take-off spot and the run's length
    /// (the character's own spot and 0 where there is none).
    /// </summary>
    private static (Vector3 Spot, float Run) GroundRun(ITripMaps maps, Vector3 from, Vector3 d, TripVariation variation)
    {
        if (variation.Exact) return (from, 0);
        var draws = variation.At(TripStream.GroundRun, from);
        if (draws.NextDouble() >= RunShare) return (from, 0);
        var want = draws.Between(RunLeast, RunMost);
        if (maps.WallDistance(from + d * want, RunClearance) is not { } room || room.Distance < RunClearance - 0.01f
            || MathF.Abs(room.At.Y - from.Y) > RunRise || !maps.GroundPathClear([from, room.At])) return (from, 0);
        return (room.At, Flat(room.At - from).Length());
    }

    /// <summary>
    /// Whether a flight's way from the ramp's end turns back on the take-off (its first stretch of any length heading more than about
    /// 120 degrees from the ramp): the straight-up take-off is taken instead, so the mount never sets off one way to come back.
    /// </summary>
    public static bool DoublesBack(TakeOffRamp ramp, IReadOnlyList<Vector3> corners, AirPath path)
    {
        var d = Flat(path.Points[0].Position - corners[ramp.Spot]);
        if (d.LengthSquared() < 1e-6f) return false;
        d = Vector3.Normalize(d);
        foreach (var p in path.Points)
        {
            var on = Flat(p.Position - path.Points[0].Position);
            if (on.Length() < 3f) continue;
            return Vector3.Dot(Vector3.Normalize(on), d) < -0.5f;
        }
        return false;
    }

    private static Vector3 Flat(Vector3 v) => new(v.X, 0, v.Z);
}
