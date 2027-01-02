using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using Provenance.Core.Logic.Nav.Air;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// The humanising pass over a finished way (the one chosen, or each still in question): each walk and each flight shaped the way a person moves, one step after another,
/// every changed piece checked against the map (a step that doesn't fit leaves that piece as it was), the corners that must
/// stay exact (<see cref="TripLeg.Pinned"/>) never moved. The steps, in this order, each working on what the one before made:
/// <list type="number">
/// <item>Corners off the walls (<see cref="WallOffsets"/>; walks only, not in exact mode): the corners move, nothing is added.</item>
/// <item>Corner arcs that fit the speed (<see cref="WaypointTurns"/>; behaviour, also in exact mode), on the corners as they
/// now are, so an arc is built where the walk really turns; wherever a corner keeps 0.8 off the real wall (moved or as found) its arc does too.</item>
/// <item>Shortcut joins get their own arcs with the sides checked. Their temporary pins come off before steering.</item>
/// <item>The room to turn in at the sharp corners left on a ridden walk, and to swing out where there is too little inside
/// (<see cref="RiddenTurn.Room"/>; behaviour, also in exact mode): nothing moves, the trip cuts those corners on its eased curve no
/// deeper (or swings out no further) than the map shows room for. Last, because it measures the corners as they finally are.</item>
/// <item>A flight close under something let down a little where there is room (<see cref="AirLine.UnderCeilings"/>; behaviour, also in exact mode).</item>
/// <item>The corners of a flight left only nearer to them than elsewhere, and those the mount is turned at standing
/// (<see cref="AirSwing"/>; behaviour, also in exact mode): nothing moves.</item>
/// </list>
/// The way's time is estimated again when anything changed (the candidates keep the seconds they were scored with). Nothing
/// here is searched for.
/// </summary>
internal static class HumanisingPass
{
    /// <param name="cancel">The plan's own cancelling: looked at before each leg, so a cancelled plan stops asking the map.</param>
    public static TripPlan Run(ITripMaps maps, TripPlan plan, TripVariation variation, CancellationToken cancel = default)
    {
        var offsets = variation.Exact ? null : new WallOffsets(maps);
        TripLeg[]? changed = null;
        var ridden = plan.EstimatedFor is { } asked ? TripTimeModel.MountedOn(plan, asked) : new bool[plan.Legs.Count];
        var corners = RiddenTurn.MostCorners;
        var rideSpeed = (plan.Times ?? TripTimeModel.Starting).RideSpeed;
        for (var i = 0; i < plan.Legs.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var leg = plan.Legs[i];
            if (leg.Kind is not (LegKind.Walk or LegKind.Fly)) continue;
            var flying = leg.Kind == LegKind.Fly;
            var points = leg.Points;
            var pinned = leg.Pinned;

            // 1. Corners off the walls (the same corners, moved).
            if (offsets != null && !flying) points = WalkShortcuts.Offset(maps, leg, offsets, cancel);

            // Rounding can replace both ends of a join.
            // Keep the checked lines so a snag on a straight shortcut is recognised too.
            var lines = leg.ShortcutStarts is { } starts ? WalkShortcuts.FollowFloor(maps, points, starts, cancel) : null;

            // 2. Corner arcs that fit the speed (the planner's are for on foot where the trip mounts only after a link).
            var turn = leg.Turn;
            if (turn > 0)
            {
                if (!flying && ridden[i] && AfterLink(plan.Legs, i)) turn = MathF.Max(turn, WaypointTurns.Radius(rideSpeed, flying: false));
                var given = points;
                var joined = leg.ShortcutStarts != null && ridden[i] ? WalkShortcuts.RiddenBends(given, pinned) : TripLeg.NoPins;
                var where = new int[given.Count];
                var rounded = flying
                    ? WaypointTurns.Round(given, flying: true, turn, maps.AirTurnClear, c => !pinned.Contains(c), where: where)
                    : WaypointTurns.Round(given, flying: false, turn, maps.GroundTurnClear,
                        c => !pinned.Contains(c) && !WalkShortcuts.AtBend(joined, c),
                        Exempt(maps, given, leg.Points), where);
                pinned = Kept(where, pinned);
                points = rounded;
            }

            // 3. Only ordinary walks without fixed approaches can have shortcuts. Release their temporary
            // pins so two nearby turns at a wall are measured and ridden as one, even when no arc fits.
            var bends = TripLeg.NoPins;
            if (lines != null)
            {
                var where = ridden[i] ? new int[points.Count] : null;
                points = WalkShortcuts.RoundJoins(maps, points, pinned, turn, cancel, where, lines);
                if (where != null) bends = WalkShortcuts.RiddenBends(points, Kept(where, pinned));
                pinned = TripLeg.NoPins;
            }

            // 4. Room to turn in (or swing out) at the sharp corners left, on a ridden walk.
            var (room, swing) = !flying && ridden[i] ? RiddenTurn.Room(maps, points, pinned, rideSpeed, ref corners, cancel) : (null, null);

            // 5. A flight close under something keeps a little lower.
            if (flying && leg.Mode == AirMode.Fly) points = AirLine.UnderCeilings(points, pinned, maps.FreeHeight, maps.AirTurnClear);

            // 6. The corners of a flight without room to cut them, and those without room to swing wide.
            var close = flying && leg.Mode == AirMode.Fly ? AirSwing.Close(points, maps.AirTurnClear) : TripLeg.NoneClose;
            var stands = flying && leg.Mode == AirMode.Fly ? AirSwing.Stands(points, maps.AirTurnClear, close) : TripLeg.NoPins;

            if (ReferenceEquals(points, leg.Points) && room == null && swing == null && leg.ShortcutStarts == null && stands.Count == 0 && close.Count == 0) continue;
            changed ??= [.. plan.Legs];
            // The arcs are made: no later pass may round again; the pinned corners are where they now are.
            changed[i] = leg with
            {
                Points = points, Pinned = pinned, Turn = 0, TurnRoom = room ?? leg.TurnRoom, TurnOut = swing ?? leg.TurnOut, Stands = stands, Close = close,
                Drop = DropAt(leg, points, pinned), ShortcutStarts = null, ShortcutLines = lines, ShortcutBends = bends,
            };
        }
        if (changed == null) return plan;
        // The legs' lengths changed: their times and the estimate with them. The candidate keeps the seconds it was scored with,
        // so the log shows a choice made by score as it was made (the shaped way's time is logged beside it); a choice among
        // finished ways gives each candidate its finished seconds itself.
        return plan.Reestimated(changed, candidateFollows: false);
    }

    /// <summary>The way as it was found, its bends flown and walked as corners; where a mount in the air is turned standing is still worked out.</summary>
    public static TripPlan Unshaped(ITripMaps maps, TripPlan plan)
        => plan with
        {
            Legs = [.. plan.Legs.Select(leg =>
            {
                var flight = leg is { Kind: LegKind.Fly, Mode: AirMode.Fly };
                var close = flight ? AirSwing.Close(leg.Points, maps.AirTurnClear) : TripLeg.NoneClose;
                return leg with
                {
                    Turn = 0, ShortcutStarts = null, Close = close,
                    Stands = flight ? AirSwing.Stands(leg.Points, maps.AirTurnClear, close) : TripLeg.NoPins,
                };
            })],
        };

    /// <summary>A leg on the ground after a link, with no flight between.</summary>
    private static bool AfterLink(IReadOnlyList<TripLeg> legs, int i)
    {
        while (--i >= 0 && legs[i].Kind is LegKind.Walk or LegKind.Crossing) { }
        return i >= 0 && legs[i].Kind == LegKind.Link;
    }

    /// <summary>
    /// A walk off a ledge's edge corner (<see cref="TripLeg.Drop"/>) at its index in the shaped points: the edge is pinned, so it is the
    /// same point, only moved along by the points added before it (Sprint and the walk-off read it against the points walked). -1 for none.
    /// </summary>
    private static int DropAt(TripLeg leg, IReadOnlyList<Vector3> points, IReadOnlySet<int> pinned)
    {
        if (leg.Drop < 0 || leg.Drop >= leg.Points.Count) return leg.Drop;
        var edge = leg.Points[leg.Drop];
        foreach (var c in pinned)
            if (c >= 0 && c < points.Count && points[c] == edge) return c;
        // Never expected (a pinned corner never moves and keeps its place in the order): as it was.
        return leg.Drop;
    }

    /// <summary>A point of an arc keeps the least distance off the map's edge that a moved corner keeps (0.8 off the real wall).</summary>
    private static bool KeepsOff(ITripMaps maps, Vector3 p)
    {
        var least = WallOffsets.LeastOffEdge(maps);
        return maps.WallDistance(p, least) is { } room && room.Distance >= least - 0.01f;
    }

    /// <summary>
    /// The arcs' wall check for a walk's corners: every point of an arc keeps 0.8 off the real wall (<see cref="KeepsOff"/>),
    /// except at a corner the map gave nearer than that and nothing moved (a corner hugging a wall, in exact mode or where the
    /// offset didn't fit): its arc is held only to being walkable, as the walk itself is there. Whether a corner is exempt is asked once.
    /// </summary>
    private static Func<int, Vector3, bool> Exempt(ITripMaps maps, IReadOnlyList<Vector3> corners, IReadOnlyList<Vector3> given)
    {
        var exempt = new bool?[corners.Count];
        return (c, p) => (exempt[c] ??= corners[c] == given[c] && !KeepsOff(maps, corners[c])) || KeepsOff(maps, p);
    }

    /// <summary>
    /// The pinned corners at their indices after the arcs, as the arc step reported them: an arc replaces only the corner it
    /// rounds (never a pinned one), so every pinned corner has a new index.
    /// </summary>
    private static IReadOnlySet<int> Kept(int[] where, IReadOnlySet<int> pinned)
    {
        if (pinned.Count == 0) return pinned;
        var kept = new HashSet<int>();
        foreach (var c in pinned)
            if (c >= 0 && c < where.Length && where[c] >= 0) kept.Add(where[c]);
        return kept;
    }
}
