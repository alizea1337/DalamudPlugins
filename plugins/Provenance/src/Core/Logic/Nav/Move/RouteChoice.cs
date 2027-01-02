using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Threading;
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
    /// <summary>
    /// A second way on the ground, really another than <see cref="Ground"/> (the other side of an obstacle): searched keeping away
    /// from the first way's line, or through a point to one side of it (<see cref="TripPlanner"/>).
    /// </summary>
    SecondGround,
    /// <summary>A second flight, really another than <see cref="Flight"/>: through a waypoint to one side of the first (<see cref="TripPlanner"/>).</summary>
    SecondFlight,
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
    /// <summary>A flight from the ground with no room to take off forward (<see cref="ForwardTakeOff"/>: it goes straight up first).</summary>
    public const float TakeOffSeconds = 1f;
    /// <summary>Taken off a way that stays mounted to its end, against one that gets off on the way.</summary>
    public const float StaysMountedSeconds = 2f;

    /// <summary>All of it: what the score adds to the way's time.</summary>
    public float Seconds => Jumps + Drops + Narrow + Stuck + Unbuilt + TakeOff + Mounted;

    /// <summary>
    /// What a planned way risks: its jumps and drops, its narrow passages (<see cref="NarrowYalms"/>) as the
    /// map tells them (each unknown answer costs nothing), a take-off straight up where no forward one fits, the shipped and learned stuck spots along it (their routing cost in yalms at running
    /// speed, as the ground search counts it), and whether it runs on into ground not built yet or stays mounted.
    /// </summary>
    internal static RouteRisk Of(TripPlan plan, TripRequest request, ITripMaps maps, CancellationToken cancel = default)
    {
        float jumps = 0, drops = 0, narrow = 0;
        // The narrow probes are spread over all the way's walks together, so a long walk is priced all along.
        var walked = 0f;
        foreach (var leg in plan.Legs)
            if (leg.Kind == LegKind.Walk) walked += leg.Length;
        var spacing = MathF.Max(SideRoom.ProbeStep, walked / MostNarrowProbes);
        foreach (var leg in plan.Legs)
        {
            cancel.ThrowIfCancellationRequested();
            if (leg.Crossing is { Kind: LinkKind.Jump }) jumps += JumpSeconds;
            else if (leg.Crossing is { Kind: LinkKind.Drop } || leg.Kind == LegKind.Walk && leg.Drop >= 0) drops += DropSeconds;
            if (leg.Kind == LegKind.Walk) narrow += NarrowYalms(leg.Points, maps, spacing) / NarrowStretch * NarrowSeconds;
        }
        var takeOff = !request.InAir && plan.Legs.Count > 0 && plan.Legs[0] is { Kind: LegKind.Fly, Points.Count: > 1 } flight
            && flight.Ramp == null ? TakeOffSeconds : 0f;
        return new RouteRisk(jumps, drops, narrow, MathF.Max(0, plan.StuckYalms) / NavFilter.RunSpeed, plan.Unbuilt ? UnbuiltSeconds : 0f, takeOff,
            StaysMounted(plan, request) ? -StaysMountedSeconds : 0f);
    }

    /// <summary>
    /// A plan's walks are probed about this many times in all (each probe two short sideways rays): every
    /// <see cref="SideRoom.ProbeStep"/> yalms up to about 600 yalms of walking, further apart on longer ways, so a long walk is
    /// priced all along at the same cost.
    /// </summary>
    internal const int MostNarrowProbes = 150;

    /// <summary>
    /// How many yalms of a walk run through passages narrower than <see cref="NarrowWidth"/> between the real walls (the map's
    /// edges plus its margin, <see cref="ITripMaps.WallMargin"/>, on each side): one probe across the walk every
    /// <paramref name="spacing"/> yalms along it (in the middle of each such piece; <see cref="ITripMaps.FreeWidth"/> over a
    /// short stretch of the walk there), each standing for its piece. A piece the map can't measure counts as wide.
    /// </summary>
    internal static float NarrowYalms(IReadOnlyList<Vector3> walk, ITripMaps maps, float spacing)
    {
        var length = 0f;
        for (var i = 1; i < walk.Count; i++) length += Vector3.Distance(walk[i - 1], walk[i]);
        if (length < 0.01f) return 0;
        var pieces = Math.Max(1, (int)MathF.Ceiling(length / spacing - 1e-4f));
        var piece = length / pieces;
        var margin = maps.WallMargin;
        var narrow = 0f;
        var segment = 1;
        var before = 0f;
        for (var k = 0; k < pieces; k++)
        {
            var at = (k + 0.5f) * piece;
            while (segment < walk.Count - 1 && before + Vector3.Distance(walk[segment - 1], walk[segment]) < at)
            {
                before += Vector3.Distance(walk[segment - 1], walk[segment]);
                segment++;
            }
            var (a, b) = (walk[segment - 1], walk[segment]);
            var size = Vector3.Distance(a, b);
            if (size < 0.01f) continue;
            var along = (b - a) / size;
            var t = Math.Clamp(at - before, 0, size);
            // Up to a probe step's worth of the walk round that point, inside its own segment (one probe, never round a corner).
            var half = MathF.Min(SideRoom.ProbeStep, piece) / 2;
            var (from, to) = (a + along * MathF.Max(0, t - half), a + along * MathF.Min(size, t + half));
            if (Vector3.Distance(from, to) < 0.01f) continue;
            if (maps.FreeWidth(from, to, NarrowWidth) is { } room && room.Across + 2 * margin < NarrowWidth)
                narrow += piece;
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
                case LegKind.Fly when leg.RequiresMount:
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
    /// <summary>How it looks finished (null: never finished, since something about it had already settled the choice). Its seconds are then the finished way's.</summary>
    public WayShape? Shape { get; init; }

    /// <summary>A link on the way costs gil. The fare is no part of the score, so such a way is taken only where it is the quickest, never for being calmer or by a draw.</summary>
    public bool Paid { get; init; }

    /// <summary>Its time plus its risk: the lower the better.</summary>
    public float Score => Dropped ? float.PositiveInfinity : Seconds + Risk.Seconds;
}

/// <summary>
/// Chooses among a trip's candidate ways. On the ground a first plan finishes them and takes the calmest of those about as quick as the
/// quickest (<see cref="ChooseFinished"/>). Where a flight is among them, and on every re-plan, it goes by score (<see cref="Choose"/>).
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
    /// The candidate taken (its index). Fallbacks and dropped searches are never taken while another is there. A re-plan after
    /// getting stuck (<see cref="TripVariation.TakeBest"/>) takes the best; otherwise a kind the trip chose before
    /// (<see cref="TripVariation.Keep"/>) is kept while it is within the leeway, in exact mode too. Without one, exact mode takes
    /// the best and a trip draws from its <see cref="TripStream.Draw"/> stream. Ties go to the earlier candidate.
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

        if (variation.TakeBest || variation.Exact && variation.Keep == null) return best;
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
            if (!Inside(candidates[i]) || candidates[i].Paid && i != best) continue;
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

    /// <summary>A finished way may be this much slower than the quickest: the share or the seconds, whichever is less.</summary>
    public const float CalmShare = 0.10f, CalmSeconds = 3f;
    /// <summary>The way that is no second way may pass the share (never the seconds) where that saves a stop or this much weighted turning, in degrees.</summary>
    public const float CalmTurning = 20f;
    /// <summary>Ways as calm as the calmest are drawn from: no stop and no corner more, and at most this much more weighted turning, in degrees.</summary>
    public const float AlikeTurning = 10f;

    /// <summary>The highest score a finished way may have beside a quickest of <paramref name="quickest"/>.</summary>
    public static float CalmLimit(float quickest) => quickest + MathF.Min(CalmShare * MathF.Max(0, quickest), CalmSeconds);

    /// <summary>
    /// The way taken (its index) among those with a <see cref="RouteCandidate.Shape"/>: of the ones within <see cref="CalmLimit"/> of the quickest the one
    /// with the fewest stops, then the least weighted turning, then the best score. A way that is no second way may be slower than that, up
    /// to <see cref="CalmSeconds"/>, where it saves a stop or <see cref="CalmTurning"/>. A way over more ground that failed before, or that isn't
    /// built yet, than the quickest's is left out, and so is one that costs gil where another is quicker. Among those just as calm one is
    /// drawn, each as likely (<see cref="TripStream.Draw"/>; exact mode takes the calmest).
    /// </summary>
    public static int ChooseFinished(IReadOnlyList<RouteCandidate> candidates, TripVariation variation)
    {
        var open = Enumerable.Range(0, candidates.Count).Where(i => Drawable(candidates[i]) && candidates[i].Shape != null).ToList();
        if (open.Count == 0) throw new ArgumentException("No way is finished.", nameof(candidates));
        // Never calmer at the price of ground that failed before or isn't built yet.
        float Doubt(int i) => candidates[i].Risk.Stuck + candidates[i].Risk.Unbuilt;
        var doubt = Doubt(open.MinBy(i => candidates[i].Score));
        open.RemoveAll(i => Doubt(i) > doubt);
        var first = open.MinBy(i => candidates[i].Score);
        open.RemoveAll(i => candidates[i].Paid && i != first);
        WayShape Shape(int i) => candidates[i].Shape!.Value;
        int Calmest(IEnumerable<int> among) => among.OrderBy(i => Shape(i).Stops).ThenBy(i => Shape(i).Weighted).ThenBy(i => candidates[i].Score).First();
        var quickest = candidates[first].Score;
        var near = open.Where(i => candidates[i].Score <= CalmLimit(quickest)).ToList();
        var best = Calmest(near);
        var slower = open.Where(i => !near.Contains(i) && !IsSecond(candidates[i].Kind) && candidates[i].Score <= quickest + CalmSeconds).ToList();
        if (slower.Count > 0 && Calmest(slower) is var main && (Shape(main).Stops < Shape(best).Stops
                || Shape(main).Stops == Shape(best).Stops && Shape(main).Weighted <= Shape(best).Weighted - CalmTurning))
            return main;
        if (variation.Exact) return best;
        var alike = near.Where(i => Shape(i).Stops == Shape(best).Stops && Shape(i).Corners <= Shape(best).Corners
            && Shape(i).Weighted <= Shape(best).Weighted + AlikeTurning).ToList();
        return alike[variation.Stream(TripStream.Draw).Next(alike.Count)];
    }

    private static bool Drawable(RouteCandidate c) => !c.Fallback && !c.Dropped && float.IsFinite(c.Score);

    /// <summary>
    /// One line for the debug log (and the lab tool): every candidate with its time, its risk and its score as it was scored,
    /// and the one taken; then, when shaping the way taken (<see cref="HumanisingPass"/>) changed its time, that time on its
    /// own, so the choice never looks as if it had been made outside the leeway. Empty for a plan with no candidates (a failure).
    /// </summary>
    public static string Line(TripPlan plan)
    {
        if (plan.Candidates.Count == 0) return "";
        var parts = plan.Candidates.Select((c, i) => c.Dropped
            ? $"{Name(c.Kind)}: dropped, the plan's time ran out"
            : string.Create(CultureInfo.InvariantCulture, $"{Name(c.Kind)} {c.Seconds:0.0} s, risk {c.Risk}, score {c.Score:0.0}{(c.Shape is { } s ? $", {s}" : "")}")
              + (c.Fallback ? " (fallback only)" : "") + (c.Paid ? " (costs a fare: only as the quickest)" : "") + (i == plan.Chosen ? " <- taken" : ""));
        var shaped = plan.Chosen >= 0 && plan.Chosen < plan.Candidates.Count && MathF.Abs(plan.Seconds - plan.Candidates[plan.Chosen].Seconds) >= 0.05f
            ? string.Create(CultureInfo.InvariantCulture, $"; taken as shaped: {plan.Seconds:0.0} s") : "";
        var spot = plan.EndSpot is { } at ? string.Create(CultureInfo.InvariantCulture, $"; ends at a varied spot {at.X:0.00} {at.Y:0.00} {at.Z:0.00}") : "";
        var passed = plan.Passed.Count > 0 ? "; passed over: " + string.Join("; ", plan.Passed) : "";
        var standIn = plan.StandIn is { } ground
            ? string.Create(CultureInfo.InvariantCulture, $"; the goal stands on no ground: aimed at the ground {ground.X:0.00} {ground.Y:0.00} {ground.Z:0.00} inside the range") : "";
        return $"candidates: {string.Join("; ", parts)}{shaped}{spot}{standIn}{passed}";
    }

    /// <summary>A kind's name for the log ("second ground"); the replay writes the enum's own name.</summary>
    internal static string Name(RouteKind kind) => kind switch
    {
        RouteKind.SecondGround => "second ground",
        RouteKind.SecondFlight => "second flight",
        _ => kind.ToString().ToLowerInvariant(),
    };

    /// <summary>A second way (<see cref="RouteKind.SecondGround"/>, <see cref="RouteKind.SecondFlight"/>).</summary>
    internal static bool IsSecond(RouteKind kind) => kind is RouteKind.SecondGround or RouteKind.SecondFlight;
}
