using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Logic.Nav.Ground;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// A varied spot to end at, for a trip whose caller lets its end vary (<see cref="TripRequest.VariedEnd"/>: an NPC, a vendor, an
/// ordinary gathering node), so the character doesn't stand on the same spot every time. The spot is a random walkable point
/// strictly inside the caller's own range of the goal (<see cref="TripRequest.SpotRange"/>), on the goal's own floor, on the side the character arrives from: within
/// <see cref="HalfSector"/> either side of the way's last stretch, seen from the goal (a 120-degree sector). The way's last
/// stretch is then walked to the spot instead of to the goal, and the trip ends there (<see cref="Trip"/> stops within half a
/// yalm of it, so the spot keeps <see cref="Inside"/> inside the range and the stop is inside it too). After
/// <see cref="Tries"/> draws that don't fit, the end is as today. Where the map's ground stops short of the goal
/// (<see cref="OffGround"/>) and no varied spot fits (no room, or every draw fails), the spot is the way's end itself: the nearest ground. Exact mode, an exact end (<see cref="TripRequest.PreciseEnd"/>),
/// a range under <see cref="LeastRange"/> (a stand or a spot to be on) or over <see cref="MostRange"/> (an area to get into)
/// keep today's end, and so does a re-plan after getting stuck.
/// </summary>
/// <remarks>
/// Written from scratch; the idea of favouring the side one arrives from came from another plugin, no code did. The draws come
/// from the trip's <see cref="TripStream.EndSpot"/> stream at the goal's place (<see cref="TripVariation.At"/>), so every plan
/// of a trip to the same goal draws the same; the spot a plan took is kept by the trip (<see cref="TripVariation.EndSpot"/>) and
/// a re-plan walks to it again while it still lies inside the range of the goal it is asked for, wherever it starts from. On the
/// planning thread: at most <see cref="Tries"/> map questions and <see cref="MostWalks"/> short ground searches per plan.
/// </remarks>
internal static class EndSpot
{
    /// <summary>The spot lies within this either side of the way's last stretch, seen from the goal: a 120-degree sector.</summary>
    public const float HalfSector = 60f * MathF.PI / 180f;

    /// <summary>
    /// A spot is drawn at most this many times; then the end is as today. The sector is a third of the circle, so in the open a
    /// draw lands in it one time in three and twenty all miss about once in 3,000 trips; where they all miss, the ground on the
    /// side the character comes from is a small part of the circle (a narrow way in), and the goal itself is the natural end.
    /// Each draw is one short map question.
    /// </summary>
    public const int Tries = 20;

    /// <summary>Of the draws inside the sector, at most this many are walked to (a ground search each) before giving up.</summary>
    public const int MostWalks = 3;

    /// <summary>
    /// The spot keeps this far inside the trip's range: the trip ends within half a yalm of its way's end
    /// (<see cref="Trip"/>'s end arrival), and a little more keeps the stop inside the range.
    /// </summary>
    public const float Inside = 0.6f;

    /// <summary>
    /// Only a range from this to <see cref="MostRange"/> gets a varied spot (starting values): under it the trip is to a spot to
    /// stand on (a saved landing or a stand asks 1), over it to an area to get into (missions and hunts ask 10 or more), where
    /// stopping on its edge already varies (<see cref="Trip"/>'s stop distance).
    /// </summary>
    public const float LeastRange = 1.5f, MostRange = 6f;

    /// <summary>
    /// The circle the spot is drawn in has at least this radius, or no spot is drawn (starting value): the summoning bell's 2.5 yalms
    /// with the way's end a little off the goal still leaves room for one.
    /// </summary>
    public const float LeastRadius = 0.5f;

    /// <summary>
    /// A spot the trip got stuck on the way to (<see cref="TripVariation.BlockedEnd"/>) keeps every later spot at least this far
    /// away, in yalms (starting value): what blocked it is likely right there.
    /// </summary>
    public const float AwayFromBlocked = 2f;

    /// <summary>
    /// A spot keeps at least this far from the goal, across, in yalms (starting value): a player stops in front of an NPC or a node,
    /// never inside it.
    /// </summary>
    public const float AwayFromGoal = 1f;

    /// <summary>
    /// A spot keeps at least this far from another player standing near the goal, across, in yalms (starting value): close
    /// enough to share the spot's footing is a stack, one yalm and a half apart is a queue.
    /// </summary>
    public const float AwayFromOthers = 1.5f;

    /// <summary>
    /// A way that ends more than this far across from the goal (starting value) ends where the map's ground stops short of the goal: a node
    /// set in a cliff face or on a rock, an NPC behind a counter. When no varied spot fits inside the range there, that end is the
    /// nearest ground there is, and the trip walks onto it rather than stopping short of it at its usual distance from the goal.
    /// </summary>
    public const float OffGround = 0.5f;

    /// <summary>
    /// A goal a full yalm or more above or below a spot keeps the spot this much further inside the range, straight (starting value;
    /// less for a smaller rise, in proportion): the game's reach left over for a raised goal is less than the range says (0.35.3
    /// report: a node 1.6 yalms up refused from a spot 2.198 yalms away, against a limit of 2.2).
    /// </summary>
    public const float RaisedMargin = 0.4f;

    /// <summary>The way's last stretch is looked for from the first point at least this far from its end, across.</summary>
    private const float ApproachLeast = 1f;

    /// <summary>A walk to the spot may be at most this much longer than the way it replaces, plus the circle's radius.</summary>
    private const float LongerMost = 1f;

    /// <summary>Keep the original last approach available when the trip may draw a different place to stop.</summary>
    public static bool CanVary(TripRequest r, TripPlan plan, TripVariation variation)
        => DrawRadius(r, plan, variation, out _) != null;

    // When the map stops short, keep its nearest ground even if no circle or drawn spot fits.
    private static float? DrawRadius(TripRequest r, TripPlan plan, TripVariation variation, out Vector3? nearest)
    {
        nearest = null;
        // After getting stuck, drawing again at the same goal could give the same blocked spot.
        if (variation.Exact || variation.TakeBest || !r.VariedEnd || r.PreciseEnd || r.SpotRange is not (>= LeastRange and <= MostRange))
            return null;
        if (plan.Failure != null || plan.Legs.Count == 0 || plan.Legs[^1] is not { Kind: LegKind.Walk, Drop: < 0, Crossing: null, Points.Count: >= 2 } last)
            return null;
        var end = last.Points[^1];
        if (!TripPlanner.GetsThere(end, r.To, r.Range, r.Rise)) return null;
        // Use the caller's reach from the original goal, before a floor search moved it onto the ground.
        var distance = Across(end, r.FloorHint ?? r.To);
        if (distance > OffGround) nearest = end;
        var radius = r.SpotRange - Inside - distance;
        return radius >= LeastRadius ? radius : null;
    }

    /// <summary>
    /// Walk to a varied spot when one fits. Otherwise keep the original end and, after unsuccessful draws,
    /// try the reserved shortcut to that end.
    /// </summary>
    public static async Task<TripPlan> Place(ITripMaps maps, TripRequest r, TripPlan plan, TripVariation variation, CancellationToken cancel)
    {
        if (DrawRadius(r, plan, variation, out var nearest) is not { } radius) return Fallback();
        var range = r.SpotRange;
        var last = plan.Legs[^1];
        var points = last.Points;
        var end = points[^1];
        // A spot can lie behind corners inside the circle. Rejoin before them without passing
        // a fixed crossing. If the earlier point is behind a wall, the last bend still determines
        // which side of the goal we approach from.
        var from = points.Count - 2;
        while (from > 0 && !last.Pinned.Contains(from) && Across(points[from], end) < ApproachLeast) from--;
        var approach = from;
        while (from > 0 && !last.Pinned.Contains(from) && Across(points[from], end) < radius) from--;
        if (from != approach && maps.GroundTurnClear(points[from], end)) approach = from;
        var back = Flat(points[approach] - end);
        if (back.LengthSquared() < 1e-6f) return plan;
        back = Vector3.Normalize(back);
        var replaced = 0f;
        for (var i = from + 1; i < points.Count; i++) replaced += Vector3.Distance(points[i - 1], points[i]);

        // A spot an earlier plan of the trip took, still inside the range: walked to again, from wherever this plan comes.
        if (variation.EndSpot is { } kept && Fits(kept, r, range, variation) && MathF.Abs(kept.Y - end.Y) <= TripPlanner.BesideRise)
        {
            var again = await WalkTo(maps, plan, last, from, kept, replaced + Across(end, kept) + LongerMost, cancel).ConfigureAwait(false);
            if (again != null) return again;
        }

        var draws = variation.At(TripStream.EndSpot, r.To);
        var walks = 0;
        for (var k = 0; k < Tries && walks < MostWalks; k++)
        {
            cancel.ThrowIfCancellationRequested();
            if (maps.RandomPointWithin(end, radius, TripPlanner.BesideRise, draws.NextBits()) is not { } spot) continue;
            if (!Fits(spot, r, range, variation) || !InSector(spot, end, back)) continue;
            walks++;
            var placed = await WalkTo(maps, plan, last, from, spot, replaced + radius + LongerMost, cancel).ConfigureAwait(false);
            if (placed != null) return placed;
        }
        // As with a placed spot, keep the scored candidate and its mount decision.
        var finish = WalkShortcuts.Apply(maps, plan, plan.Kind, varyEnd: false, variation, cancel, finishOnly: true,
            rideSpeed: r.Mounted || plan.MountFirst ? (plan.Times ?? TripTimeModel.Starting).RideSpeed : null);
        if (!ReferenceEquals(finish, plan) && (!plan.MountFirst || finish.Legs[0].Length >= TripPlanner.RideFrom))
            plan = plan.Reestimated(finish.Legs, candidateFollows: false);
        return Fallback();

        TripPlan Fallback() => nearest != null ? plan with { EndSpot = nearest } : plan;
    }

    /// <summary>
    /// Whether a spot may be ended at: inside the range with room for the stop, across and also straight to the goal as asked (the
    /// game's own reach is a distance, so a spot below a raised goal may be out of it; a raised goal keeps the spot a further
    /// <see cref="RaisedMargin"/> inside), not on top of the goal (<see cref="AwayFromGoal"/>), on the goal's floor by the planner's
    /// own rule (the way's end may itself lie a little off it), and away from a spot the trip got stuck on the way to.
    /// </summary>
    private static bool Fits(Vector3 spot, TripRequest r, float range, TripVariation variation)
    {
        var target = r.FloorHint ?? r.To;
        var raised = RaisedMargin * MathF.Min(1f, MathF.Abs(target.Y - spot.Y));
        return Across(spot, target) < range - Inside + 1e-3f && Vector3.Distance(spot, target) < range - Inside - raised + 1e-3f
               && Across(spot, target) >= AwayFromGoal
               && MathF.Abs(spot.Y - r.To.Y) <= TripPlanner.BesideRise
               && !(variation.BlockedEnd is { } blocked && Vector3.Distance(spot, blocked) < AwayFromBlocked)
               && !AnyoneNear(spot, r.Occupied);
    }

    private static bool AnyoneNear(Vector3 spot, IReadOnlyList<Vector3> others)
    {
        foreach (var other in others)
            if (Across(spot, other) < AwayFromOthers && MathF.Abs(spot.Y - other.Y) <= TripPlanner.BesideRise) return true;
        return false;
    }

    /// <summary>Whether a spot lies on the side the character arrives from: within <see cref="HalfSector"/> of the way back.</summary>
    internal static bool InSector(Vector3 spot, Vector3 end, Vector3 back)
    {
        var away = Flat(spot - end);
        // The way's end itself is on every side.
        if (away.LengthSquared() < 1e-4f) return true;
        return Vector3.Dot(Vector3.Normalize(away), back) >= MathF.Cos(HalfSector) - 1e-4f;
    }

    /// <summary>
    /// The plan with its last leg walked from its point <paramref name="from"/> to <paramref name="spot"/>, or null when the map's
    /// walk there doesn't get there or runs longer than <paramref name="longest"/> (the spot is behind something).
    /// </summary>
    private static async Task<TripPlan?> WalkTo(ITripMaps maps, TripPlan plan, TripLeg last, int from, Vector3 spot, float longest, CancellationToken cancel)
    {
        var start = last.Points[from];
        var walk = await maps.Walk(start, spot, cancel).ConfigureAwait(false);
        if (!walk.IsReady || walk.Value is not { End: PathEnd.Complete, Corners.Count: >= 2 } path || path.Links.Count > 0
            || Across(path.Corners[^1], spot) > 0.05f || MathF.Abs(path.Corners[^1].Y - spot.Y) > 0.5f || path.Length > longest) return null;
        // The retained prefix ends at start. Reject a first step back along its last segment.
        // If no spot fits, Place keeps the original walk.
        if (from > 0 && Vector3.Dot(Flat(start - last.Points[from - 1]), Flat(path.Corners[1] - start)) < 0) return null;
        var points = new List<Vector3>(from + path.Corners.Count);
        for (var i = 0; i <= from; i++) points.Add(last.Points[i]);
        for (var i = 1; i < path.Corners.Count - 1; i++) points.Add(path.Corners[i]);
        points.Add(spot);
        if (!WalkShortcuts.JoinsFit(maps, last, points, cancel)) return null;
        // The corners kept before the new piece stay kept; a kept end stays the end.
        var pinned = new HashSet<int>();
        foreach (var p in last.Pinned)
            if (p <= from) pinned.Add(p);
            else if (p == last.Points.Count - 1) pinned.Add(points.Count - 1);
        var legs = new List<TripLeg>(plan.Legs) { [plan.Legs.Count - 1] = last with { Points = points, Pinned = pinned } };
        return plan.Reestimated(legs, candidateFollows: false) with { EndSpot = spot };
    }

    private static Vector3 Flat(Vector3 v) => v with { Y = 0 };

    private static float Across(Vector3 a, Vector3 b) => Vector2.Distance(new Vector2(a.X, a.Z), new Vector2(b.X, b.Z));
}
