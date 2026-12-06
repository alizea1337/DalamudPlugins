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

internal sealed class GatheringSpotSearch
{
    private readonly HashSet<(uint Point, uint AreaBase, int X, int Z)> visited = new();

    public bool Visited(GatheringSpot spot) => visited.Contains(spot.Key);

    public List<GatheringSpot> Remaining(IEnumerable<GatheringSpot> spots, Vector3? from) =>
        spots.Where(s => !Visited(s))
            .OrderBy(s => s.Point == 0)
            .ThenBy(s => from is { } origin ? Vector3.DistanceSquared(origin, s.At) : 0f)
            .ToList();

    public void Mark(GatheringSpot spot) => visited.Add(spot.Key);

    public void Restart(IEnumerable<GatheringSpot> spots)
    {
        foreach (var spot in spots) visited.Remove(spot.Key);
    }

    public void Clear()
    {
        visited.Clear();
        emptyRounds.Clear();
    }

    /// <summary>
    /// Rounds over every known spawn spot of a node group without finding the node, before the group is given up for a while. A node
    /// whose item the game data ties to fewer spots than its group has (0.36.2 report: Birch Log, one of six) can be away from all of them;
    /// starting over without a bound sent the gatherer back to the spot it stood on, again and again.
    /// </summary>
    public const int RoundsWithoutNode = 2;

    private readonly Dictionary<uint, int> emptyRounds = new();

    /// <summary>
    /// Every known spot of the group was looked at and none had the node: true and a new round over the spots, or false once
    /// <see cref="RoundsWithoutNode"/> rounds found nothing (the caller gives the group up; a later try starts afresh).
    /// </summary>
    public bool StartAnotherRound(uint group, IEnumerable<GatheringSpot> spots)
    {
        Restart(spots);
        var rounds = emptyRounds[group] = emptyRounds.GetValueOrDefault(group) + 1;
        if (rounds < RoundsWithoutNode) return true;
        emptyRounds.Remove(group);
        return false;
    }

    /// <summary>A node of the group was found (and opened): its empty rounds weren't in a row.</summary>
    public void NodeFound(uint group) => emptyRounds.Remove(group);
}
