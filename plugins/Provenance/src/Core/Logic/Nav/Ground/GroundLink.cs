using System;
using System.Collections.Generic;
using System.Numerics;

namespace Provenance.Core.Logic.Nav.Ground;

/// <summary>What carries a character across a <see cref="GroundLink"/>.</summary>
public enum LinkKind : byte
{
    /// <summary>Dropping off a ledge (one way).</summary>
    Drop,
    /// <summary>Jumping a gap or onto something.</summary>
    Jump,
    /// <summary>A lift, a rope or a ladder one interacts with.</summary>
    Lift,
    /// <summary>An aethernet shard.</summary>
    Shard,
    /// <summary>A transporter or an NPC who carries one elsewhere in the zone.</summary>
    Transporter,
    /// <summary>A cosmoliner between the areas of a Cosmic Exploration zone.</summary>
    Cosmoliner,
    /// <summary>The way between the two halves of a residential ward.</summary>
    WardSubdivision,
    /// <summary>A door that opens on interaction.</summary>
    Door,
    /// <summary>A verified short step or ramp missing from the mesh. Traversed on foot.</summary>
    WalkOver,
}

/// <summary>
/// A way from one point of the ground map to another that is not walking on it: a drop, a jump, a lift, a shard, a
/// transporter, a cosmoliner, a ward's subdivision, a door. The ground map's search can use them; who finds them
/// (stage 4: from the zone's objects, the game's sheets and a shipped table) is not the map's business.
/// </summary>
/// <param name="Id">Names the link to whoever made it (an object or a row of a sheet), and comes back in paths.</param>
/// <remarks>
/// A tile carries the links that start in it and end in it or one of its eight neighbours, as Detour's off-mesh
/// connections, and its fingerprint covers exactly those (moving one rebuilds that tile and no other). Detour joins
/// such a connection only to its own tile and the neighbours, so longer links (a shard across a town, a cosmoliner,
/// a ward's other half) stay out of tiles: they belong to a search above the map that strings ground paths together
/// (stage 4).
/// </remarks>
public readonly record struct GroundLink(Vector3 From, Vector3 To, LinkKind Kind, bool BothWays, uint Id)
{
    /// <summary>How far from each end the map's ground may lie for the link to join it, in yalms.</summary>
    public const float Reach = 1f;

    /// <summary>The builder checked the faster mounted arc and the whole landing strip for this direction.</summary>
    public bool MountedSafe => !BothWays && Kind is LinkKind.Jump or LinkKind.Drop && IsMountedSafe(Id);

    /// <summary>The range reserved for that proof; earlier generated and authored links both fall outside it.</summary>
    public static bool IsMountedSafe(uint id) => (id & 0xe0000000u) == 0x20000000u;

    /// <summary>Whether the link starts in the tile and ends no further than its neighbours: the links a tile carries.</summary>
    public bool CarriedBy(TileCoord tile, GroundSettings settings)
    {
        var from = settings.TileOf(From);
        var to = settings.TileOf(To);
        return from == tile && Math.Abs(to.X - tile.X) <= 1 && Math.Abs(to.Z - tile.Z) <= 1;
    }

    /// <summary>The links of a list that a tile carries, in a fixed order (by their own hashes).</summary>
    internal static List<GroundLink> Carried(IReadOnlyList<GroundLink>? links, TileCoord tile, GroundSettings settings)
    {
        var carried = new List<GroundLink>();
        if (links == null) return carried;
        foreach (var link in links)
            if (link.CarriedBy(tile, settings)) carried.Add(link);
        carried.Sort((a, b) => a.Hash().CompareTo(b.Hash()));
        return carried;
    }

    /// <summary>A number for everything about the link, the same on any PC.</summary>
    internal ulong Hash()
    {
        var hash = Fnv.Start();
        hash.Add(From.X); hash.Add(From.Y); hash.Add(From.Z);
        hash.Add(To.X); hash.Add(To.Y); hash.Add(To.Z);
        hash.Add((int)Kind);
        hash.Add(BothWays ? 1 : 0);
        hash.Add((int)Id);
        return hash.Value;
    }
}
