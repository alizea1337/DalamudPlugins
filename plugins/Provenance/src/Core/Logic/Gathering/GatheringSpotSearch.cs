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

    public void Clear() => visited.Clear();
}
