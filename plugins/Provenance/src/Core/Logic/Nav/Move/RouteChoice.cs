using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Links;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// The kinds of way a trip can take, one candidate each. A trip remembers the kind it chose and its re-plans keep it
/// (<see cref="TripVariation.Keep"/>). Written into the lab tool's replay by name, so never rename one.
/// </summary>
public enum RouteKind : byte
{
    /// <summary>Walked, or ridden when it is far, on the ground (jumps, drops and gates on the way included).</summary>
    Ground,
    /// <summary>Flown, with its landing and the walk from there (or, already in the air, coming down and walking).</summary>
    Flight,
    /// <summary>On the ground over the zone's links: lifts, ferries, aethernet shards, transporters.</summary>
    Links,
}

/// <summary>
/// What a way risks, in seconds added to its time for its score: a safe way wins when the times are close. Each value is
/// a starting value, to be tuned from the debug log's candidate lines. The jump's and the drop's own time in the air is
/// in the time model (<see cref="TripTimeModel.JumpSeconds"/>); what they risk is only here, so nothing counts twice.
/// </summary>
/// <param name="Mounted">Negative: the bonus of a way that stays mounted to its end.</param>
public readonly record struct RouteRisk(float Jumps = 0, float Drops = 0, float Narrow = 0, float Stuck = 0, float Unbuilt = 0, float TakeOff = 0,
    float Mounted = 0)
{
    /// <summary>Each jump across or down a ledge: a missed one costs a climb back.</summary>
    public const float JumpSeconds = 2.5f;
    /// <summary>Each drop off a ledge (a walked-off roof included).</summary>
    public const float DropSeconds = 0.8f;
    /// <summary>A passage narrower than this between its real walls is narrow (a free width the map measures, <see cref="NarrowYalms"/>).</summary>
    public const float NarrowWidth = 1.5f;
    /// <summary>A narrow passage costs this much for every <see cref="NarrowStretch"/> yalms of it.</summary>
    public const float NarrowSeconds = 1f, NarrowStretch = 20f;
    /// <summary>A way that runs on into ground whose map isn't built yet (it may not go on there).</summary>
    public const float UnbuiltSeconds = 5f;
    /// <summary>A flight from a spot with no room to take off forward (it must go straight up first).</summary>
    public const float TakeOffSeconds = 1f;
    /// <summary>Taken off a way that stays mounted to its end, against one that gets off on the way.</summary>
    public const float StaysMountedSeconds = 2f;

    /// <summary>All of it: what the score adds to the way's time.</summary>
    public float Seconds => Jumps + Drops + Narrow + Stuck + Unbuilt + TakeOff + Mounted;

    /// <summary>
    /// What a planned way risks: its jumps and drops, its narrow passages (<see cref="NarrowYalms"/>) and its take-off as the
    /// map tells them (each unknown answer costs nothing), the shipped and learned stuck spots along it (their routing cost in yalms at running
    /// speed, as the ground search counts it), and whether it runs on into ground not built yet or stays mounted.
    /// </summary>
    internal static RouteRisk Of(TripPlan plan, TripRequest request, ITripMaps maps)
    {
        float jumps = 0, drops = 0, narrow = 0;
        foreach (var leg in plan.Legs)
        {
            if (leg.Crossing is { Kind: LinkKind.Jump }) jumps += JumpSeconds;
            else if (leg.Crossing is { Kind: LinkKind.Drop } || leg.Kind == LegKind.Walk && leg.Drop >= 0) drops += DropSeconds;
            if (leg.Kind == LegKind.Walk) narrow += NarrowYalms(leg.Points, maps) / NarrowStretch * NarrowSeconds;
        }
        var takeOff = !request.InAir && plan.Legs.Count > 0 && plan.Legs[0] is { Kind: LegKind.Fly, Points.Count: > 1 } flight
            && maps.ForwardTakeOffRoom(flight.Points[0], flight.Points[1]) == false ? TakeOffSeconds : 0f;
        return new RouteRisk(jumps, drops, narrow, MathF.Max(0, plan.StuckYalms) / NavFilter.RunSpeed, plan.Unbuilt ? UnbuiltSeconds : 0f, takeOff,
            StaysMounted(plan, request) ? -StaysMountedSeconds : 0f);
    }

    /// <summary>
    /// A walk's passages are probed at most this many times (each probe two short sideways rays): about 600 yalms; the rest
    /// of a longer walk counts as wide.
    /// </summary>
    internal const int MostNarrowProbes = 150;

    /// <summary>
    /// How many yalms of a walk run through passages narrower than <see cref="NarrowWidth"/> between the real walls (the map's
    /// edges plus <see cref="WallOffsets.Margin"/> on each side): one probe across the middle of each piece of at most
    /// <see cref="SideRoom.ProbeStep"/> yalms (<see cref="ITripMaps.FreeWidth"/>). A piece the map can't measure counts as wide.
    /// </summary>
    internal static float NarrowYalms(IReadOnlyList<Vector3> walk, ITripMaps maps)
    {
        var narrow = 0f;
        var probes = 0;
        for (var i = 1; i < walk.Count; i++)
        {
            var (a, b) = (walk[i - 1], walk[i]);
            var length = Vector3.Distance(a, b);
            if (length < 0.01f) continue;
            var pieces = SideRoom.Probes(length);
            for (var k = 0; k < pieces; k++)
            {
                if (++probes > MostNarrowProbes) return narrow;
                if (maps.FreeWidth(Vector3.Lerp(a, b, (float)k / pieces), Vector3.Lerp(a, b, (float)(k + 1) / pieces), NarrowWidth) is { } room
                    && room.Across + 2 * WallOffsets.Margin < NarrowWidth)
                    narrow += length / pieces;
            }
        }
        return narrow;
    }

    /// <summary>On the mount (at the start, mounting first or for a flight) and not off it again before the end.</summary>
    private static bool StaysMounted(TripPlan plan, TripRequest request)
    {
        var mounted = request.Mounted || plan.MountFirst;
        foreach (var leg in plan.Legs)
            switch (leg.Kind)
            {
                case LegKind.Fly:
                    mounted = true;
                    break;
                case LegKind.Link when mounted:
                    return false;
                case LegKind.Crossing when mounted && leg.Crossing is { MountedSafe: false, Kind: LinkKind.Jump or LinkKind.Drop }:
                    return false;
            }
        return mounted;
    }

    public override string ToString()
    {
        var parts = new List<string>();
        void Add(string name, float seconds)
        {
            if (seconds != 0) parts.Add(string.Create(CultureInfo.InvariantCulture, $"{name} {seconds:0.0}"));
        }
        Add("jumps", Jumps);
        Add("drops", Drops);
        Add("narrow", Narrow);
        Add("stuck spots", Stuck);
        Add("map not built", Unbuilt);
        Add("no forward take-off", TakeOff);
        Add("stays mounted", Mounted);
        return parts.Count == 0 ? "none" : string.Join(", ", parts);
    }
}

/// <summary>One candidate way as it was scored: its kind, its time and its risk.</summary>
/// <param name="Fallback">Kept only in case the others fail (the ground where a flight is taken); never drawn.</param>
/// <param name="Dropped">Its search was dropped because the plan's time ran out; it has no time.</param>
public sealed record RouteCandidate(RouteKind Kind, float Seconds, RouteRisk Risk, bool Fallback = false, bool Dropped = false)
{
    /// <summary>Its time plus its risk: the lower the better.</summary>
    public float Score => Dropped ? float.PositiveInfinity : Seconds + Risk.Seconds;
}

/// <summary>
/// Chooses among a trip's candidate ways by score: the best, or a weighted draw among those nearly as good, so the same
/// trip doesn't always take the same way while a clearly slower one is never taken.
/// </summary>
public static class RouteChoice
{
    /// <summary>A way is nearly as good within this share of the best score, or within <see cref="LeewaySeconds"/>, whichever is more.</summary>
    public const float LeewayShare = 0.10f, LeewaySeconds = 5f;
    /// <summary>The best is drawn with weight 1, falling in a straight line to this at the edge of the leeway.</summary>
    public const float EdgeWeight = 0.25f;

    /// <summary>How much worse than <paramref name="best"/> a score may be and still be drawn.</summary>
    public static float Leeway(float best) => MathF.Max(best * LeewayShare, LeewaySeconds);

    /// <summary>
    /// The candidate taken (its index). Fallbacks and dropped searches are never taken while another is there. Exact mode
    /// and a re-plan after getting stuck (<see cref="TripVariation.TakeBest"/>) take the best; otherwise a kind the trip
    /// chose before (<see cref="TripVariation.Keep"/>) is kept while it is within the leeway, and a trip draws from its
    /// <see cref="TripStream.Draw"/> stream. Ties go to the earlier candidate.
    /// </summary>
    public static int Choose(IReadOnlyList<RouteCandidate> candidates, TripVariation variation)
    {
        if (candidates.Count == 0) throw new ArgumentException("There is nothing to choose from.", nameof(candidates));
        var best = -1;
        for (var i = 0; i < candidates.Count; i++)
            if (Drawable(candidates[i]) && (best < 0 || candidates[i].Score < candidates[best].Score)) best = i;
        if (best < 0) return 0;
        var top = candidates[best].Score;
        var leeway = Leeway(top);
        bool Inside(RouteCandidate c) => Drawable(c) && c.Score <= top + leeway;

        if (variation.Exact || variation.TakeBest) return best;
        if (variation.Keep is { } keep)
        {
            for (var i = 0; i < candidates.Count; i++)
                if (candidates[i].Kind == keep && Inside(candidates[i])) return i;
            return best;
        }

        var weights = new double[candidates.Count];
        var total = 0.0;
        for (var i = 0; i < candidates.Count; i++)
        {
            if (!Inside(candidates[i])) continue;
            weights[i] = 1 - (1 - EdgeWeight) * Math.Clamp((candidates[i].Score - top) / leeway, 0, 1);
            total += weights[i];
        }
        var pick = variation.Stream(TripStream.Draw).NextDouble() * total;
        for (var i = 0; i < candidates.Count; i++)
        {
            if (weights[i] <= 0) continue;
            if (pick < weights[i]) return i;
            pick -= weights[i];
        }
        return best;
    }

    private static bool Drawable(RouteCandidate c) => !c.Fallback && !c.Dropped && float.IsFinite(c.Score);

    /// <summary>
    /// One line for the debug log (and the lab tool): every candidate with its time, its risk and its score, and the one
    /// taken; empty for a plan with no candidates (a failure).
    /// </summary>
    public static string Line(TripPlan plan)
    {
        if (plan.Candidates.Count == 0) return "";
        var parts = plan.Candidates.Select((c, i) => c.Dropped
            ? $"{Name(c.Kind)}: dropped, the plan's time ran out"
            : string.Create(CultureInfo.InvariantCulture, $"{Name(c.Kind)} {c.Seconds:0.0} s, risk {c.Risk}, score {c.Score:0.0}")
              + (c.Fallback ? " (fallback only)" : "") + (i == plan.Chosen ? " <- taken" : ""));
        return $"candidates: {string.Join("; ", parts)}";
    }

    private static string Name(RouteKind kind) => kind.ToString().ToLowerInvariant();
}
