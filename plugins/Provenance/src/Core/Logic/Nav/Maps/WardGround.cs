using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using Provenance.Core.Logic.Nav.Ground;

namespace Provenance.Core.Logic.Nav.Maps;

/// <summary>The fixed collision of one ward layout stays in memory while its movable objects change.</summary>
internal sealed class WardGround(ZoneScene scene, List<TileCoord> tiles, GroundSettings ground, bool incomplete)
{
    public ZoneScene Scene { get; } = scene;
    /// <summary>A piece of the ward couldn't be read (<see cref="MapSession"/> doesn't save such a map).</summary>
    public bool Incomplete { get; } = incomplete;
    public HashSet<TileCoord> Tiles { get; } = new(tiles);
    private readonly ConcurrentDictionary<TileCoord, ulong> fixedPrints = new();
    private readonly GroundSettings gateGround = ForGardenGates(ground);
    // Fine rasters are large. Build one at a time even when leaving one ward for another.
    private static readonly SemaphoreSlim GateBuildSlot = new(1, 1);
    private static readonly TimeSpan GateBuildWait = TimeSpan.FromSeconds(10);
    private GroundTileBuilder? gateBuilder;

    private static GroundSettings ForGardenGates(GroundSettings settings)
    {
        // Gateposts need the full half-yalm body radius. The fine grid fits a 1.12-yalm opening
        // without letting the character squeeze through a gap narrower than its body.
        // Keep tile edges, region sizes and height sampling at the same world positions as the ordinary map.
        var factor = 1;
        while (factor < 4 && settings.CellSize / factor > 0.05f) factor *= 2;
        return settings with
        {
            AgentRadius = Math.Max(settings.AgentRadius, 0.5f),
            CellSize = settings.CellSize / factor,
            TileCells = settings.TileCells * factor,
            RegionMinSize = settings.RegionMinSize * factor,
            RegionMergeSize = settings.RegionMergeSize * factor,
            DetailSampleDistance = settings.DetailSampleDistance * factor,
            MaxEdgeError = Math.Min(settings.MaxEdgeError, 0.1f),
        };
    }

    public GroundTile? BuildGate(ZoneScene combined, TileCoord tile, IReadOnlyList<GroundLink> doors, ZoneFixes fixes, CancellationToken cancel)
    {
        if (!GateBuildSlot.Wait(GateBuildWait, cancel)) return null;
        try
        {
            gateBuilder ??= new GroundTileBuilder(gateGround);
            return gateBuilder.Build(combined, tile, doors, fixes);
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            var fingerprint = TileFingerprint.Of(combined, tile, gateGround, doors, fixes);
            return new GroundTile(tile, fingerprint, null, 0, problem: e.GetType().Name);
        }
        finally { GateBuildSlot.Release(); }
    }

    public ulong Fingerprint(TileCoord tile, GroundSettings settings, IReadOnlyList<GroundLink> doors, ZoneFixes fixes)
    {
        if (fixedPrints.TryGetValue(tile, out var known)) return known;
        var print = TileFingerprint.Of(Scene, tile, settings, doors, fixes);
        fixedPrints[tile] = print;
        return print;
    }

    public ZoneScene Furnish(YardSnapshot? yard, MapEnvironment env, CancellationToken cancel, List<string> notes,
        out List<TileCoord> liveTiles, out Dictionary<TileCoord, GroundSettings> furnished)
    {
        furnished = [];
        if (yard == null || yard.Pieces.Count == 0)
        {
            liveTiles = tiles;
            return Scene;
        }
        var pieces = new List<LayoutPiece>(yard.Pieces);
        var gateKeys = new HashSet<ulong>();
        foreach (var piece in yard.Pieces)
        {
            if (piece.GardenGateForward is not { } forward) continue;
            gateKeys.Add(piece.Key);
            // Half a radius along the approach keeps diagonal turns clear without closing paths alongside the posts.
            var approach = gateGround.AgentRadius * 0.5f;
            for (var side = -1; side <= 1; side += 2)
            {
                var key = Fnv.Start();
                key.Add("gate approach");
                key.Add(piece.Key);
                key.Add(side);
                pieces.Add(piece with
                {
                    World = piece.World * Matrix4x4.CreateTranslation(forward * (side * approach)),
                    Key = key.Value, MaterialId = Surfaces.WalkersOnly, MaterialMask = ulong.MaxValue,
                });
                gateKeys.Add(key.Value);
            }
        }
        var additions = SceneAssembler.Build(new ZoneLayout { Pieces = pieces }, env.Files, cancel, notes);
        var combined = Scene.WithPlacements(additions);
        liveTiles = tiles.Union(GroundTileBuilder.TilesToBuild(additions, env.Ground)).ToList();
        var gateTiles = new HashSet<TileCoord>();
        foreach (var piece in additions.Instances)
        {
            if (!gateKeys.Contains(piece.Key)) continue;
            // Both sides need the finer grid when the opening lies on a tile edge.
            var bounds = piece.Bounds.Grown(ground.BorderCells * ground.CellSize);
            var low = ground.TileOf(bounds.Min);
            var high = ground.TileOf(bounds.Max);
            for (var z = low.Z; z <= high.Z; z++)
                for (var x = low.X; x <= high.X; x++)
                    gateTiles.Add(new(x, z));
        }
        var hits = new List<int>();
        foreach (var tile in liveTiles)
        {
            cancel.ThrowIfCancellationRequested();
            additions.InstancesTouching(GroundTileBuilder.SourceBox(combined, tile, env.Ground), hits);
            if (hits.Count != 0) furnished.Add(tile, gateTiles.Contains(tile) ? gateGround : ground);
        }
        return combined;
    }
}
