using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Provenance.Core.Logic.Nav.Ground;

namespace Provenance.Core.Logic.Nav.Maps;

/// <summary>The fixed collision of one ward layout stays in memory while its movable objects change.</summary>
internal sealed class WardGround(ZoneScene scene, List<TileCoord> tiles)
{
    public ZoneScene Scene { get; } = scene;
    public HashSet<TileCoord> Tiles { get; } = new(tiles);
    private readonly ConcurrentDictionary<TileCoord, ulong> fixedPrints = new();

    public ulong Fingerprint(TileCoord tile, GroundSettings settings, IReadOnlyList<GroundLink> doors, ZoneFixes fixes)
    {
        if (fixedPrints.TryGetValue(tile, out var known)) return known;
        var print = TileFingerprint.Of(Scene, tile, settings, doors, fixes);
        fixedPrints[tile] = print;
        return print;
    }

    public ZoneScene Furnish(YardSnapshot? yard, MapEnvironment env, CancellationToken cancel, List<string> notes,
        out List<TileCoord> liveTiles, out HashSet<TileCoord> furnished)
    {
        furnished = [];
        if (yard == null || yard.Pieces.Count == 0)
        {
            liveTiles = tiles;
            return Scene;
        }
        var additions = SceneAssembler.Build(new ZoneLayout { Pieces = yard.Pieces }, env.Files, cancel, notes);
        var combined = Scene.WithPlacements(additions);
        liveTiles = tiles.Union(GroundTileBuilder.TilesToBuild(additions, env.Ground)).ToList();
        var hits = new List<int>();
        foreach (var tile in liveTiles)
        {
            cancel.ThrowIfCancellationRequested();
            additions.InstancesTouching(GroundTileBuilder.SourceBox(combined, tile, env.Ground), hits);
            if (hits.Count != 0) furnished.Add(tile);
        }
        return combined;
    }
}
