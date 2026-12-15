using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Nav.Maps;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Nav;

/// <summary>Finds a place to stand on the furnished ground, keeping the saved point untouched.</summary>
internal static class YardSpot
{
    internal static readonly TimeSpan SearchLimit = TimeSpan.FromSeconds(10);
    internal const float Step = 0.5f;
    private const float RingTolerance = 0.3f;
    internal static string Blocked => L("Couldn't reach the spot: a placed object is in the way.");
    internal static string NotBuilt => L("The map of that spot is not built yet.");
    internal static string CouldNotCheck => L("Couldn't check the spot at the house. Check the spot before resuming.");

    // A restart may shorten the wait but cannot buy another ten seconds.
    internal static DateTime CheckDeadline(DateTime now, DateTime? pending, DateTime? searchDeadline)
    {
        var limit = pending ?? now + SearchLimit;
        return searchDeadline is { } earlier && earlier < limit ? earlier : limit;
    }

    internal static (bool MissedFloor, string Reason) WalkFailure(bool positionKnown, string? failure)
        => (positionKnown && failure == null, failure ?? L("The walk ended before the saved spot was reached."));

    internal static bool? InWard(int? expected, YardVisit? here)
        => here is { Ward: >= 0 } visit ? visit.Ward == expected : null;

    internal static float Radius(float saved, float fallback)
        => float.IsFinite(saved) && saved > 0 ? MathF.Min(saved, 10f) : fallback;

    internal static async Task<NavAnswer<Vector3?>> Find(Vector3 saved, float radius, Func<Vector3, NavAnswer<Vector3?>> nearestJoined,
        Func<Vector3, Task<NavAnswer<bool>>> reachable, CancellationToken cancel = default,
        Func<Vector3, NavAnswer<Vector3?>>? floorAcrossCrossing = null)
    {
        radius = Radius(radius, 0);
        var seen = new HashSet<Vector3>();
        // A gate or a one-way drop can join a small floor excluded by the normal floor-only island check.
        // Its plain snap is accepted only after the forward route proves the exact floor is reachable.
        Func<Vector3, NavAnswer<Vector3?>>[] floors = floorAcrossCrossing == null ? [nearestJoined] : [nearestJoined, floorAcrossCrossing];
        foreach (var probe in Samples(saved, radius))
        {
            foreach (var snap in floors)
            {
                if (cancel.IsCancellationRequested) return new(NavStatus.NotReady, null);
                var answer = snap(probe);
                if (!answer.IsReady) return new(answer.Status, null);
                if (answer.Value is not { } floor || !Fits(floor, probe, probe == saved ? Step : RingTolerance)
                    || FlatSquared(floor, saved) > radius * radius + 0.0001f || !seen.Add(floor)) continue;
                var route = await reachable(floor).ConfigureAwait(false);
                if (!route.IsReady) return new(route.Status, null);
                if (route.Value) return new(NavStatus.Ready, floor);
            }
        }
        return new(NavStatus.Ready, null);
    }

    private static IEnumerable<Vector3> Samples(Vector3 saved, float radius)
    {
        yield return saved;
        for (var ring = Step; radius > 0; ring += Step)
        {
            var distance = MathF.Min(ring, radius);
            var count = (int)MathF.Ceiling(MathF.Tau * distance / Step);
            for (var i = 0; i < count; i++)
            {
                var angle = MathF.Tau * i / count;
                yield return saved + new Vector3(MathF.Cos(angle) * distance, 0, MathF.Sin(angle) * distance);
            }
            if (ring >= radius) yield break;
        }
    }

    internal static float FlatSquared(Vector3 a, Vector3 b)
        => Vector2.DistanceSquared(new(a.X, a.Z), new(b.X, b.Z));

    internal static bool At(Vector3 floor, Vector3 position) => Fits(position, floor, Step + 0.1f);

    // Only a completed search can establish that the point is blocked.
    internal static bool? At(NavAnswer<Vector3?> answer, Vector3 position)
        => answer.IsReady ? answer.Value is { } floor && At(floor, position) : null;

    /// <summary>A complete Detour path may have snapped to a different surface on the near side of a fence.</summary>
    internal static NavAnswer<bool> Reaches(NavAnswer<GroundPath?> walk, Vector3 from, Vector3 floor)
    {
        if (!walk.IsReady) return new(walk.Status, false);
        if (walk.Value is not { } path || path.End is PathEnd.NeedsTiles or PathEnd.StartOffMesh)
            return new(NavStatus.NotReady, false);
        if (path.End != PathEnd.Complete || path.Corners.Count == 0) return new(NavStatus.Ready, false);
        var start = path.Corners[0];
        if (FlatSquared(start, from) > 1f || MathF.Abs(start.Y - from.Y) > GroundSettings.Game.AgentClimb)
            return new(NavStatus.NotReady, false);
        return new(NavStatus.Ready, Fits(path.Corners[^1], floor, 0.1f));
    }

    /// <summary>The closest shard distinguishes the two widely separated halves, including for older saved Places.</summary>
    internal static Vector3? OtherDivision(IReadOnlyList<NetworkStop> stops, int currentDivision, Vector3 saved)
    {
        if (currentDivision is not (1 or 2)) return null;
        var here = float.PositiveInfinity;
        var other = float.PositiveInfinity;
        Vector3? landing = null;
        foreach (var stop in stops)
        {
            var distance = FlatSquared(saved, stop.At);
            if (stop.Half == currentDivision - 1) here = MathF.Min(here, distance);
            else if (stop.Half is 0 or 1 && distance < other)
            {
                other = distance;
                landing = stop.Arrival;
            }
        }
        return float.IsFinite(here) && MathF.Sqrt(other) + Step < MathF.Sqrt(here) ? landing : null;
    }

    private static bool Fits(Vector3 floor, Vector3 sample, float tolerance)
        => FlatSquared(floor, sample) <= tolerance * tolerance
            && MathF.Abs(floor.Y - sample.Y) <= GroundSettings.Game.PlacedClimb;
}
