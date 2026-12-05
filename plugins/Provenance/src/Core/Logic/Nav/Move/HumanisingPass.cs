using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using Provenance.Core.Logic.Nav.Air;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// The humanising pass over the chosen way: each walk and each flight shaped the way a person moves, one step after another,
/// every changed piece checked against the map (a step that doesn't fit leaves that piece as it was), the corners that must
/// stay exact (<see cref="TripLeg.Pinned"/>) never moved. The steps, in this order, each working on what the one before made:
/// <list type="number">
/// <item>Corners off the walls (<see cref="WallOffsets"/>; walks only, variation): the corners move, nothing is added.</item>
/// <item>Corner arcs that fit the speed (<see cref="WaypointTurns"/>; behaviour, also in exact mode), on the corners as they
/// now are, so an arc is built where the walk really turns; at a corner moved off a wall the arc keeps that distance.</item>
/// <item>Bows on the long straight stretches left between the arcs (<see cref="Bows"/>; variation): a bow starts and ends where
/// an arc ends and begins, along the same line, so it never cuts an arc and joins it without a kink.</item>
/// <item>A higher cruise on long flights (<see cref="CruiseHeight"/>; variation): straight up only, so it lifts every point the
/// arcs and bows made without changing their shape from above. It comes last because it needs those points (its ramps and
/// dips bend along them), while the bows need the stretches unsplit and at the heights the flight map found (their sideways
/// room and steepness are judged there).</item>
/// </list>
/// The way's time is estimated again when anything changed (the candidates keep the seconds they were scored with). Nothing
/// here is searched for: only the chosen way is shaped, so the candidates were scored on their plain corners. The side the
/// bows went to is handed back on the plan (<see cref="TripPlan.BowSide"/>) for the trip to keep.
/// </summary>
internal static class HumanisingPass
{
    /// <param name="cancel">The plan's own cancelling: looked at before each leg, so a cancelled plan stops asking the map.</param>
    public static TripPlan Run(ITripMaps maps, TripPlan plan, TripVariation variation, CancellationToken cancel = default)
    {
        var offsets = variation.Exact ? null : new WallOffsets(maps, variation);
        var bows = variation.Exact ? null : new Bows(maps, variation);
        float? raise = null;
        TripLeg[]? changed = null;
        for (var i = 0; i < plan.Legs.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var leg = plan.Legs[i];
            if (leg.Kind is not (LegKind.Walk or LegKind.Fly)) continue;
            var flying = leg.Kind == LegKind.Fly;
            var points = leg.Points;
            var pinned = leg.Pinned;

            // 1. Corners off the walls (the same corners, moved).
            if (offsets != null && !flying) points = offsets.Move(points, pinned);

            // 2. Corner arcs that fit the speed.
            if (leg.Turn > 0)
            {
                var corners = points;
                var rounded = flying
                    ? WaypointTurns.Round(corners, flying: true, leg.Turn, maps.AirTurnClear, c => !pinned.Contains(c))
                    : WaypointTurns.Round(corners, flying: false, leg.Turn, maps.GroundTurnClear, c => !pinned.Contains(c),
                        (c, p) => corners[c] == leg.Points[c] || KeepsOff(maps, p));
                pinned = Kept(corners, rounded, pinned);
                points = rounded;
            }

            // 3. Bows on the long stretches between the arcs. A walk's first and last stretch stay straight where they meet a
            // crossing or a link (their ends are exact); a flight's first corners, its landing and its water crossings are pinned.
            if (bows != null)
            {
                var before = i > 0 ? plan.Legs[i - 1].Kind : LegKind.Walk;
                var after = i + 1 < plan.Legs.Count ? plan.Legs[i + 1].Kind : LegKind.Walk;
                (points, pinned) = bows.Bend(points, pinned, flying,
                    firstFree: flying || before is LegKind.Walk or LegKind.Fly, lastFree: flying || after is LegKind.Walk or LegKind.Fly);
            }

            // 4. A long flight cruises higher (a dive is not raised).
            if (!variation.Exact && flying && leg.Mode == AirMode.Fly && leg.Length > CruiseHeight.From)
            {
                raise = CruiseHeight.Draw(variation);
                (points, pinned) = CruiseHeight.Lift(maps, points, pinned, raise.Value);
            }

            if (ReferenceEquals(points, leg.Points)) continue;
            changed ??= [.. plan.Legs];
            // The arcs are made: no later pass may round again; the pinned corners are where they now are.
            changed[i] = leg with { Points = points, Pinned = pinned, Turn = 0 };
        }
        var side = bows?.Side ?? 0;
        if (changed == null) return side == plan.BowSide && raise == plan.Raise ? plan : plan with { BowSide = side, Raise = raise };
        // The legs' lengths changed: their times and the estimate with them. The candidate keeps the seconds it was scored with,
        // so the log shows the choice as it was made (the shaped way's time is logged beside it).
        return plan.Reestimated(changed, candidateFollows: false) with { BowSide = side, Raise = raise };
    }

    /// <summary>A point of an arc keeps the least distance off the map's edge that a moved corner keeps (0.8 off the real wall).</summary>
    private static bool KeepsOff(ITripMaps maps, Vector3 p)
    {
        var least = WallOffsets.LeastOffEdge(maps);
        return maps.WallDistance(p, least) is { } room && room.Distance >= least - 0.01f;
    }

    /// <summary>
    /// The pinned corners at their indices after the arcs: an arc replaces only the corner it rounds (never a pinned one) and
    /// adds points of its own, so each kept corner is found again, in order, as the same point.
    /// </summary>
    private static IReadOnlySet<int> Kept(IReadOnlyList<Vector3> corners, IReadOnlyList<Vector3> rounded, IReadOnlySet<int> pinned)
    {
        if (ReferenceEquals(corners, rounded) || pinned.Count == 0) return pinned;
        var kept = new HashSet<int>();
        var at = 0;
        for (var c = 0; c < corners.Count; c++)
        {
            if (!pinned.Contains(c)) continue;
            // An arc replaces one corner by two points or more, so a corner is never found before its own index: a flight that
            // starts where its first corner is (the same point twice) keeps its pin on the second.
            at = Math.Max(at, c);
            while (at < rounded.Count && rounded[at] != corners[c]) at++;
            if (at < rounded.Count) kept.Add(at++);
        }
        return kept;
    }
}
