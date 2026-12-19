using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Provenance.Core.Logic.Gathering;

/// <summary>A recorded spawn, or an approximate search position from a quest map marker (point zero).</summary>
internal readonly record struct GatheringSpot(uint Point, Vector3 At, uint AreaBase = 0)
{
    public (uint Point, uint AreaBase, int X, int Z) Key => (Point, AreaBase, (int)At.X, (int)At.Z);
    public float? ApproachHeight(Vector3 stand) => Point != 0 ? stand.Y : null;
}

/// <summary>What comes after a round over a node's known spots found no node.</summary>
internal enum SpotRound
{
    /// <summary>Another round over the spots.</summary>
    Again,
    /// <summary>The rounds are used up; at least one spot was reached and had no node.</summary>
    NoNodeFound,
    /// <summary>The rounds are used up and no trip to any spot got there.</summary>
    NoneReached,
}

internal sealed class GatheringSpotSearch
{
    private readonly HashSet<(uint Point, uint AreaBase, int X, int Z)> visited = new();
    /// <summary>Spots arrived at (not just tried) in the round under way (a spot reached before it, the one just gathered, doesn't count).</summary>
    private readonly HashSet<(uint Point, uint AreaBase, int X, int Z)> reached = new();

    public bool Visited(GatheringSpot spot) => visited.Contains(spot.Key);

    public List<GatheringSpot> Remaining(IEnumerable<GatheringSpot> spots, Vector3? from) =>
        spots.Where(s => !Visited(s))
            .OrderBy(s => s.Point == 0)
            .ThenBy(s => from is { } origin ? Vector3.DistanceSquared(origin, s.At) : 0f)
            .ToList();

    /// <summary>The spot was looked at: arrived at with no node there, or (<paramref name="arrived"/> false) the trip to it failed.</summary>
    public void Mark(GatheringSpot spot, bool arrived = true)
    {
        visited.Add(spot.Key);
        if (arrived) reached.Add(spot.Key);
    }

    public void Restart(IEnumerable<GatheringSpot> spots)
    {
        foreach (var spot in spots) visited.Remove(spot.Key);
    }

    public void Clear()
    {
        visited.Clear();
        reached.Clear();
        emptyRounds.Clear();
        failedTrips.Clear();
    }

    /// <summary>
    /// Rounds over every known spawn spot of a node without finding it, before it is given up. A node whose item the game data
    /// ties to fewer spots than its group has (0.36.2 report: Birch Log, one of six) can be away from all of them; starting over
    /// without a bound sent the gatherer back to the spot it stood on, again and again.
    /// </summary>
    public const int RoundsWithoutNode = 2;

    /// <summary>Empty rounds per item and node group (an item's spots are the group's points that give it).</summary>
    private readonly Dictionary<(uint Item, uint Group), int> emptyRounds = new();

    /// <summary>
    /// Every known spot of the item's node was looked at and none had the node: <see cref="SpotRound.Again"/> and a new round
    /// over the spots, or, once <see cref="RoundsWithoutNode"/> rounds found nothing, why it gives up (a later try starts afresh).
    /// </summary>
    public SpotRound StartAnotherRound(uint item, uint group, IReadOnlyCollection<GatheringSpot> spots)
    {
        // Why it gives up rests on the last round alone: earlier arrivals (the spot just gathered) say nothing about now.
        var anyReached = spots.Any(s => reached.Contains(s.Key));
        Restart(spots);
        foreach (var spot in spots) reached.Remove(spot.Key);
        var rounds = emptyRounds[(item, group)] = emptyRounds.GetValueOrDefault((item, group)) + 1;
        if (rounds < RoundsWithoutNode) return SpotRound.Again;
        emptyRounds.Remove((item, group));
        return anyReached ? SpotRound.NoNodeFound : SpotRound.NoneReached;
    }

    /// <summary>
    /// Trips in a row that didn't get there before a node group is given up for the run. Without it a group whose way always
    /// fails took two rounds over every spot, then three 10-minute give-ups: about an hour of trips that could never arrive.
    /// </summary>
    public const int FailedTripsBeforeGivingUp = 3;

    /// <summary>Trips in a row with no arrival per item and node group, and the points they went for.</summary>
    private readonly Dictionary<(uint Item, uint Group), (int Trips, HashSet<uint> Points)> failedTrips = new();

    /// <summary>
    /// A trip to one of the item's spots failed. True once <see cref="FailedTripsBeforeGivingUp"/> trips in a row failed over
    /// two or more of the group's points (or its only point): the way to the group fails, not the way to one point. Quest-marker
    /// searches (point zero) have their own bound and don't count.
    /// </summary>
    public bool TripFailed(uint item, uint group, GatheringSpot spot, IReadOnlyCollection<GatheringSpot> spots)
    {
        if (spot.Point == 0) return false;
        var key = (item, group);
        if (!failedTrips.TryGetValue(key, out var run)) run = (0, new HashSet<uint>());
        run.Points.Add(spot.Point);
        failedTrips[key] = run = (run.Trips + 1, run.Points);
        var points = spots.Where(s => s.Point != 0).Select(s => s.Point).Distinct().Count();
        if (run.Trips < FailedTripsBeforeGivingUp || run.Points.Count < Math.Min(2, Math.Max(1, points))) return false;
        failedTrips.Remove(key);
        return true;
    }

    /// <summary>A trip for the item got there (whether or not the node was up): its failed trips weren't in a row.</summary>
    public void TripArrived(uint item, uint group) => failedTrips.Remove((item, group));

    /// <summary>The item's node was found (and opened): its empty rounds and failed trips weren't in a row.</summary>
    public void NodeFound(uint item, uint group)
    {
        emptyRounds.Remove((item, group));
        failedTrips.Remove((item, group));
    }
}
