using System;
using System.Collections.Generic;
using System.Numerics;
using DotRecast.Core;
using DotRecast.Core.Numerics;
using DotRecast.Detour;
using DotRecast.Recast;

namespace Provenance.Core.Logic.Nav.Ground;

/// <summary>
/// Builds tiles of the ground map from a zone's collision, one at a time, with Recast. Each builder is meant for one
/// thread: give every worker its own and they build different tiles at once without touching each other. A builder
/// keeps its triangle buffers from tile to tile and hands back only the finished tile; everything else of a build
/// (Recast's height fields, contours and polygon meshes) is dropped when the build ends, so memory at its peak is the
/// number of workers times one tile, never the whole zone.
/// </summary>
/// <remarks>
/// What each triangle is for comes from <see cref="Surfaces"/>:
/// <list type="bullet">
/// <item>the zone's outer wall, surfaces never walked on (holes in arena floors) and walls that only stop walkers are
/// solid but never walkable;</item>
/// <item>the top of water (diveable or not) is walkable ground of its own kind (<see cref="GroundFlags.Swim"/>),
/// priced higher by the search; where water lies within a step of the bottom, the bottom wins (wading), and ground
/// further under water than that is dropped, since a character there swims at the top;</item>
/// <item>the unseen roofs and exits of diving zones are left out (flying and diving pass through them);</item>
/// <item>a surface one can fish into that is not water (a harbour one can't swim in, the clouds of sky fishing) is
/// solid but never walkable;</item>
/// <item>everything else is solid, walkable where it faces up and is no steeper than the settings allow;
/// "no landing" is kept on the polygons as <see cref="GroundFlags.NoLanding"/>.</item>
/// </list>
/// Whether a collider is in the scene at all (switched colliders, stages of a zone) is the scene's business: what
/// is in it is taken as there.
/// </remarks>
public sealed class GroundTileBuilder
{
    // Recast's area numbers for a span. On a merge of two spans whose tops lie within a step the higher number wins,
    // so ground beats water (wading through a shallow stream is walking) and "no landing" beats landing.
    private const int AreaObstacle = RcRecast.RC_NULL_AREA;
    private const int AreaWater = 10;
    private const int AreaWaterNoLanding = 11;
    private const int AreaGround = 20;
    private const int AreaGroundNoLanding = 21;
    /// <summary>The triangle is not part of the ground map at all.</summary>
    private const int Skip = -1;

    /// <summary>Detour's area numbers, which the search prices by.</summary>
    internal const int DetourGround = 1;
    internal const int DetourWater = 2;

    private readonly RcContext context = new();
    private readonly List<int> placements = new();
    private readonly TriangleSink collect;
    private float[] verts = new float[3 * 3 * 4096];
    private int[] areas = new int[4096];
    private int triangles;
    private float boxMinX, boxMinZ, boxMaxX, boxMaxZ, lowest, highest;
    private ColliderOrigin origin;

    public GroundTileBuilder(GroundSettings settings)
    {
        Settings = settings;
        collect = Collect;
    }

    public GroundSettings Settings { get; }

    /// <summary>
    /// The space whose collision shapes a tile: the tile's square with the border built round it, from the bottom to
    /// the top of the zone.
    /// </summary>
    internal static Box3 SourceBox(ZoneScene scene, TileCoord tile, GroundSettings settings)
    {
        var (minX, minZ, maxX, maxZ) = settings.TileArea(tile);
        var border = settings.BorderCells * settings.CellSize;
        var low = scene.Bounds.IsEmpty ? 0 : scene.Bounds.Min.Y - 1;
        var high = scene.Bounds.IsEmpty ? 0 : scene.Bounds.Max.Y + 1;
        return new Box3(new Vector3(minX - border, low, minZ - border), new Vector3(maxX + border, high, maxZ + border));
    }

    /// <summary>
    /// The tiles that can hold walkable ground: those under at least one triangle that faces up gently enough or is
    /// the top of water, in rising order (Z, then X). A zone's bounds are often far larger than where anyone walks
    /// (a few rocks a long way out); only these tiles are worth building.
    /// </summary>
    public static List<TileCoord> TilesToBuild(ZoneScene scene, GroundSettings settings)
    {
        var found = new HashSet<TileCoord>();
        var slope = settings.WalkableSlopeCos;
        var size = settings.TileSize;
        for (var i = 0; i < scene.Instances.Count; i++)
        {
            var at = scene.Instances[i].Origin;
            scene.Triangles(i, (in Vector3 a, in Vector3 b, in Vector3 c, ulong material) =>
            {
                var area = AreaOf(a, b, c, material, at, slope);
                if (area == Skip || area == AreaObstacle) return;
                // A triangle that ends right on a tile's edge covers nothing of the tile beyond it.
                int x0 = (int)MathF.Floor(MathF.Min(a.X, MathF.Min(b.X, c.X)) / size), x1 = Math.Max(x0, (int)MathF.Ceiling(MathF.Max(a.X, MathF.Max(b.X, c.X)) / size) - 1);
                int z0 = (int)MathF.Floor(MathF.Min(a.Z, MathF.Min(b.Z, c.Z)) / size), z1 = Math.Max(z0, (int)MathF.Ceiling(MathF.Max(a.Z, MathF.Max(b.Z, c.Z)) / size) - 1);
                for (var z = z0; z <= z1; z++)
                    for (var x = x0; x <= x1; x++)
                        found.Add(new TileCoord(x, z));
            });
        }
        var list = new List<TileCoord>(found);
        list.Sort((p, q) => p.Z != q.Z ? p.Z.CompareTo(q.Z) : p.X.CompareTo(q.X));
        return list;
    }

    /// <summary>
    /// What a triangle is for: Recast's area for its spans, or <see cref="Skip"/>. Its corners run counter-clockwise
    /// seen from the side it faces (as <see cref="ZoneScene.Triangles(int, TriangleSink)"/> gives them).
    /// </summary>
    private static int AreaOf(in Vector3 a, in Vector3 b, in Vector3 c, ulong material, ColliderOrigin origin, float slopeCos)
    {
        if ((material & (Surfaces.DiveRoof | Surfaces.DiveExit)) != 0) return Skip;
        var surface = Surfaces.Of(material, origin);
        if ((surface & (Surface.ZoneWall | Surface.NoWalking)) != 0) return AreaObstacle;
        var normal = Vector3.Cross(b - a, c - a);
        var length = normal.Length();
        var up = length > 0 && normal.Y / length >= slopeCos;
        var noLanding = (surface & Surface.NoLanding) != 0;
        if ((surface & (Surface.DiveWater | Surface.SolidWater)) != 0)
            return up ? (noLanding ? AreaWaterNoLanding : AreaWater) : Skip;
        if ((material & Surfaces.WalkersOnly) != 0) return AreaObstacle;
        // A surface one casts a line into without its being water: the harbour of a town one can't swim in, the
        // clouds of sky fishing. Not walked on.
        if ((surface & Surface.Fishable) != 0) return AreaObstacle;
        if (!up) return AreaObstacle;
        return noLanding ? AreaGroundNoLanding : AreaGround;
    }

    private void Collect(in Vector3 a, in Vector3 b, in Vector3 c, ulong material)
    {
        if (MathF.Max(a.X, MathF.Max(b.X, c.X)) < boxMinX || MathF.Min(a.X, MathF.Min(b.X, c.X)) > boxMaxX
            || MathF.Max(a.Z, MathF.Max(b.Z, c.Z)) < boxMinZ || MathF.Min(a.Z, MathF.Min(b.Z, c.Z)) > boxMaxZ) return;
        var area = AreaOf(a, b, c, material, origin, Settings.WalkableSlopeCos);
        if (area == Skip) return;
        if (triangles == areas.Length)
        {
            Array.Resize(ref areas, areas.Length * 2);
            Array.Resize(ref verts, verts.Length * 2);
        }
        var at = triangles * 9;
        verts[at] = a.X; verts[at + 1] = a.Y; verts[at + 2] = a.Z;
        verts[at + 3] = b.X; verts[at + 4] = b.Y; verts[at + 5] = b.Z;
        verts[at + 6] = c.X; verts[at + 7] = c.Y; verts[at + 8] = c.Z;
        areas[triangles++] = area;
        lowest = MathF.Min(lowest, MathF.Min(a.Y, MathF.Min(b.Y, c.Y)));
        highest = MathF.Max(highest, MathF.Max(a.Y, MathF.Max(b.Y, c.Y)));
    }

    /// <summary>Builds one tile of the zone. The same scene, tile and settings always give the same tile, byte for byte.</summary>
    public GroundTile Build(ZoneScene scene, TileCoord tile)
    {
        var s = Settings;
        var box = SourceBox(scene, tile, s);
        scene.InstancesTouching(box, placements);
        var fingerprint = TileFingerprint.Of(scene, placements, tile, s);

        (boxMinX, boxMinZ, boxMaxX, boxMaxZ) = (box.Min.X, box.Min.Z, box.Max.X, box.Max.Z);
        lowest = float.PositiveInfinity;
        highest = float.NegativeInfinity;
        triangles = 0;
        foreach (var i in placements)
        {
            origin = scene.Instances[i].Origin;
            scene.Triangles(i, collect);
        }
        var found = triangles;
        if (found == 0) return new GroundTile(tile, fingerprint, null, 0);

        // 1. The height field: every triangle as solid columns of cells, the walkable ones marked by their area.
        var border = s.BorderCells;
        var cells = s.TileCells + border * 2;
        // The bottom of the height field sits on a whole number of cell heights, the same grid for every tile, so that
        // two tiles round a surface to the same cell where they meet.
        var bottom = MathF.Floor((lowest - 1) / s.CellHeight) * s.CellHeight;
        var bmin = new RcVec3f(box.Min.X, bottom, box.Min.Z);
        var bmax = new RcVec3f(box.Max.X, highest + 1, box.Max.Z);
        var solid = new RcHeightfield(cells, cells, bmin, bmax, s.CellSize, s.CellHeight, border);
        RcRasterizations.RasterizeTriangles(context, verts, areas, found, solid, s.WalkableClimbCells);
        FillSolids(scene, solid);
        DropGroundUnderWater(solid);

        // 2. What a character can't stand on: under low overhangs, on narrow ledges, too close under a roof.
        RcFilters.FilterLowHangingWalkableObstacles(context, s.WalkableClimbCells, solid);
        RcFilters.FilterLedgeSpans(context, s.WalkableHeightCells, s.WalkableClimbCells, solid);
        RcFilters.FilterWalkableLowHeightSpans(context, s.WalkableHeightCells, solid);

        // 3. The open space above each walkable cell, kept clear of walls by the character's width, cut into regions.
        var compact = RcCompacts.BuildCompactHeightfield(context, s.WalkableHeightCells, s.WalkableClimbCells, solid);
        RcAreas.ErodeWalkableArea(context, s.WalkableRadiusCells, compact);
        // 4. Outlines, polygons, and the detail mesh that gives the true height on each polygon. DotRecast throws where
        // Recast itself only warns and drops the outline (a region whose outline folds over itself, a polygon it
        // can't cut into triangles); the tile is then cut into regions the next way (watershed, layers, monotone),
        // so a rare odd spot costs a slower build of one tile, never the tile.
        RcPolyMesh? mesh = null;
        RcPolyMeshDetail? detail = null;
        var partition = s.Partition;
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                (mesh, detail) = Polygons(compact, partition);
                break;
            }
            catch (Exception) when (attempt < 2)
            {
                partition = partition switch
                {
                    GroundPartition.Watershed => GroundPartition.Layers,
                    GroundPartition.Layers => s.Partition == GroundPartition.Monotone ? GroundPartition.Watershed : GroundPartition.Monotone,
                    _ => s.Partition == GroundPartition.Watershed ? GroundPartition.Layers : GroundPartition.Watershed,
                };
            }
        }
        if (mesh == null || mesh.npolys == 0) return new GroundTile(tile, fingerprint, null, found, partition);

        for (var p = 0; p < mesh.npolys; p++)
        {
            var area = mesh.areas[p];
            var flags = area is AreaWater or AreaWaterNoLanding ? GroundFlags.Swim : GroundFlags.Walk;
            if (area is AreaWaterNoLanding or AreaGroundNoLanding) flags |= GroundFlags.NoLanding;
            mesh.flags[p] = (int)flags;
            mesh.areas[p] = (flags & GroundFlags.Swim) != 0 ? DetourWater : DetourGround;
        }

        var create = new DtNavMeshCreateParams
        {
            verts = mesh.verts, vertCount = mesh.nverts, polys = mesh.polys, polyFlags = mesh.flags, polyAreas = mesh.areas,
            polyCount = mesh.npolys, nvp = mesh.nvp,
            detailMeshes = detail?.meshes, detailVerts = detail?.verts, detailVertsCount = detail?.nverts ?? 0,
            detailTris = detail?.tris, detailTriCount = detail?.ntris ?? 0,
            tileX = tile.X, tileZ = tile.Z, tileLayer = 0, bmin = mesh.bmin, bmax = mesh.bmax,
            walkableHeight = s.AgentHeight, walkableRadius = s.AgentRadius, walkableClimb = s.AgentClimb,
            cs = s.CellSize, ch = s.CellHeight, buildBvTree = true,
        };
        var data = DtNavMeshBuilder.CreateNavMeshData(create)
                   ?? throw new InvalidOperationException($"Tile {tile} has too many corners for one Detour tile ({mesh.nverts}); use smaller tiles.");
        return new GroundTile(tile, fingerprint, data, found, partition);
    }

    /// <summary>Cuts the open space into regions one way, and makes the polygons and their detail meshes from them.</summary>
    private (RcPolyMesh Mesh, RcPolyMeshDetail? Detail) Polygons(RcCompactHeightfield compact, GroundPartition partition)
    {
        var s = Settings;
        switch (partition)
        {
            case GroundPartition.Monotone:
                RcRegions.BuildRegionsMonotone(context, compact, s.RegionMinSize * s.RegionMinSize, s.RegionMergeSize * s.RegionMergeSize);
                break;
            case GroundPartition.Layers:
                RcRegions.BuildLayerRegions(context, compact, s.RegionMinSize * s.RegionMinSize);
                break;
            default:
                RcRegions.BuildDistanceField(context, compact);
                RcRegions.BuildRegions(context, compact, s.RegionMinSize * s.RegionMinSize, s.RegionMergeSize * s.RegionMergeSize);
                break;
        }
        var contours = RcContours.BuildContours(context, compact, s.MaxEdgeError, s.MaxEdgeCells, RcBuildContoursFlags.RC_CONTOUR_TESS_WALL_EDGES);
        var mesh = RcMeshs.BuildPolyMesh(context, contours, s.VertsPerPoly);
        if (mesh.npolys == 0) return (mesh, null);
        var sampleDistance = s.DetailSampleDistance * s.CellSize;
        try
        {
            return (mesh, RcMeshDetails.BuildPolyMeshDetail(context, mesh, compact, sampleDistance < 0.9f ? 0 : sampleDistance, s.CellHeight * s.DetailMaxError));
        }
        catch (Exception)
        {
            // DotRecast's detail mesh can fail on an odd polygon (an index out of range in its hull triangulation).
            // Detour then cuts each polygon into triangles by its corners: heights inside the polygon are less true,
            // but the tile and its paths stay.
            DetailDropped++;
            return (mesh, null);
        }
    }

    /// <summary>How many tiles this builder has made without a detail mesh because DotRecast failed on it.</summary>
    public int DetailDropped { get; private set; }

    /// <summary>
    /// Fills the simple shapes (boxes, cylinders, balls) through and through. Recast sees only surfaces, so a closed
    /// shape is a hollow shell to it, and any floor running through the inside becomes a little walkable island no
    /// one can get to (the plaza floor inside the tall box round an aetheryte's crystal, say). These shapes are
    /// convex, so each column through one is solid from its bottom to its top; their top stays walkable where it
    /// faces up gently enough, since the top's own span merges with the fill. Meshes of other shapes are left
    /// hollow: whether a mesh is closed can't be told cheaply, and an open one filled would swallow the floor under it.
    /// </summary>
    private void FillSolids(ZoneScene scene, RcHeightfield solid)
    {
        foreach (var i in placements)
        {
            var at = scene.Instances[i];
            var mesh = scene.Meshes[at.Mesh];
            if (mesh.Hash != UnitShapes.Box.Hash && mesh.Hash != UnitShapes.Cylinder.Hash && mesh.Hash != UnitShapes.Sphere.Hash) continue;
            var material = at.Material(mesh.Materials.Length > 0 ? mesh.Materials[0] : 0);
            var area = AreaOf(Vector3.Zero, Vector3.UnitZ, Vector3.UnitX, material, at.Origin, Settings.WalkableSlopeCos);
            if (area is Skip or AreaWater or AreaWaterNoLanding) continue;
            var corners = new float[mesh.Vertices.Length * 3];
            for (var v = 0; v < mesh.Vertices.Length; v++)
            {
                var p = Vector3.Transform(mesh.Vertices[v], at.World);
                corners[v * 3] = p.X;
                corners[v * 3 + 1] = p.Y;
                corners[v * 3 + 2] = p.Z;
            }
            RcFilledVolumeRasterization.RasterizeConvex(solid, corners, mesh.Indices, AreaObstacle, Settings.WalkableClimbCells, context);
        }
    }

    /// <summary>
    /// Ground further under a water surface than a step is not walked: a character there swims at the top. Water
    /// within a step of the bottom has already merged into the bottom's span (and ground won the merge: wading).
    /// </summary>
    private static void DropGroundUnderWater(RcHeightfield solid)
    {
        var columns = solid.spans;
        for (var i = 0; i < columns.Length; i++)
        {
            RcSpan? topWater = null;
            for (var span = columns[i]; span != null; span = span.next)
                if (span.area is AreaWater or AreaWaterNoLanding) topWater = span;
            if (topWater == null) continue;
            for (var span = columns[i]; span != topWater; span = span!.next) span!.area = AreaObstacle;
        }
    }
}
