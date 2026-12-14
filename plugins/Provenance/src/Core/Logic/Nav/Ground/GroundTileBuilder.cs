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
/// priced higher by the search (to check in game: that every water top can be swum, and that water one can't dive
/// into holds a character the same way); where water lies within a step of the bottom, the bottom wins (wading, to
/// check in game: how deep a character wades before it swims), and the bottom right under water further down than
/// that is dropped, since a character there swims at the top (to check in game);</item>
/// <item>the unseen roofs and exits of diving zones are left out (flying and diving pass through them);</item>
/// <item>a surface one can fish into that is not water (a harbour one can't swim in, the clouds of sky fishing) is
/// solid but never walkable (to check in game);</item>
/// <item>everything else is solid, walkable where it faces up and is no steeper than the settings allow;
/// "no landing" is kept on the polygons as <see cref="GroundFlags.NoLanding"/>.</item>
/// </list>
/// Whether a collider is in the scene at all (switched colliders, stages of a zone) is the scene's business: what
/// is in it is taken as there.
/// </remarks>
public sealed partial class GroundTileBuilder
{
    // Only the offline NavLab supplies these methods. Plugin builds omit the calls entirely.
    static partial void StartSample();
    static partial void EndSample(int stage);

    // Recast's area numbers for a span. On a merge of two spans whose tops lie within a step the higher number wins,
    // so ground beats water (wading through a shallow stream is walking) and "no landing" beats landing.
    private const int AreaObstacle = RcRecast.RC_NULL_AREA;
    private const int AreaWater = 10;
    private const int AreaWaterNoLanding = 11;
    internal const int AreaGround = 20;
    private const int AreaGroundNoLanding = 21;
    internal static bool IsDryGround(int area) => area is AreaGround or AreaGroundNoLanding;
    /// <summary>The triangle is not part of the ground map at all.</summary>
    private const int Skip = -1;

    /// <summary>Detour's area numbers, which the search prices by.</summary>
    internal const int DetourGround = 1;
    internal const int DetourWater = 2;
    /// <summary>The first link area: a link's area is this plus its <see cref="LinkKind"/>, so the search can price it by kind.</summary>
    internal const int DetourLink = 3;

    /// <summary>The Detour area a link of this kind is given.</summary>
    internal static int LinkArea(LinkKind kind) => DetourLink + (int)kind;

    /// <summary>The kind of link an area stands for, or null for ground and water.</summary>
    internal static LinkKind? KindOfArea(int area)
        => area >= DetourLink && area - DetourLink <= (int)LinkKind.WalkOver ? (LinkKind)(area - DetourLink) : null;

    private readonly RcContext context = new();
    private readonly List<int> placements = new();
    private readonly TriangleSink collect;
    private readonly SpanGrid grid = new();
    private readonly SpanGrid jumpGrid = new();
    private readonly ColumnExtent extent = new();
    private float[] verts = new float[3 * 3 * 4096];
    private int[] areas = new int[4096];
    private byte[] tops = new byte[4096];
    private int triangles;
    private float boxMinX, boxMinZ, boxMaxX, boxMaxZ, lowest, highest;
    private ColliderOrigin origin;
    /// <summary>Whose the triangles being collected are (<see cref="SpanGrid.TopOfGround"/> and so on).</summary>
    private byte top;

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
        var border = SourceBorder(settings) * settings.CellSize;
        var low = scene.Bounds.IsEmpty ? 0 : scene.Bounds.Min.Y - 1;
        // A fix can block the character's head in mid-air even if it stands above every triangle in the zone.
        var above = settings.Jumps.Enabled ? MathF.Max(1, settings.AgentHeight + JumpSettings.UpSpeed * JumpSettings.UpSpeed
            / (2 * JumpSettings.Gravity) + settings.CellHeight) : 1;
        var high = scene.Bounds.IsEmpty ? 0 : scene.Bounds.Max.Y + above;
        return new Box3(new Vector3(minX - border, low, minZ - border), new Vector3(maxX + border, high, maxZ + border));
    }

    private static int SourceBorder(GroundSettings settings) => settings.Jumps.Enabled
        ? Math.Max(settings.BorderCells, (int)MathF.Ceiling((settings.Jumps.Reach(settings.AgentClimb) + settings.AgentRadius + 2 * settings.CellSize) / settings.CellSize))
        : settings.BorderCells;

    /// <summary>
    /// The tiles that can hold walkable ground: those under at least one triangle that faces up gently enough or is
    /// the top of water, in rising order (Z, then X). A zone's bounds are often far larger than where anyone walks
    /// (a few rocks a long way out); only these tiles are worth building. Triangles with a coordinate that is not a
    /// number or lies beyond <see cref="ZoneScene.WorldLimit"/> are left out (see <see cref="ZoneScene.Sane"/>).
    /// </summary>
    public static List<TileCoord> TilesToBuild(ZoneScene scene, GroundSettings settings, ZoneFixes? fixes = null)
    {
        var found = new HashSet<TileCoord>();
        var slope = settings.WalkableSlopeCos;
        var size = settings.TileSize;
        for (var i = 0; i < scene.Instances.Count; i++)
        {
            var at = scene.Instances[i].Origin;
            scene.Triangles(i, (in Vector3 a, in Vector3 b, in Vector3 c, ulong material) =>
            {
                if (!ZoneScene.Sane(a, b, c)) return;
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
        if (fixes != null)
            foreach (var entry in fixes.Entries)
            {
                if (entry.Kind != FixKind.Floor || !entry.Bounds.Touches(scene.Bounds.Grown(1))) continue;
                var low = settings.TileOf(Vector3.Max(entry.Bounds.Min, scene.Bounds.Min));
                var high = settings.TileOf(Vector3.Min(entry.Bounds.Max, scene.Bounds.Max));
                for (var z = low.Z; z <= high.Z; z++)
                    for (var x = low.X; x <= high.X; x++) found.Add(new(x, z));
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
        if (!ZoneScene.Sane(a, b, c)) return;
        if (MathF.Max(a.X, MathF.Max(b.X, c.X)) < boxMinX || MathF.Min(a.X, MathF.Min(b.X, c.X)) > boxMaxX
            || MathF.Max(a.Z, MathF.Max(b.Z, c.Z)) < boxMinZ || MathF.Min(a.Z, MathF.Min(b.Z, c.Z)) > boxMaxZ) return;
        var area = AreaOf(a, b, c, material, origin, Settings.WalkableSlopeCos);
        if (area == Skip) return;
        if (triangles == areas.Length)
        {
            Array.Resize(ref areas, areas.Length * 2);
            Array.Resize(ref tops, tops.Length * 2);
            Array.Resize(ref verts, verts.Length * 2);
        }
        var at = triangles * 9;
        verts[at] = a.X; verts[at + 1] = a.Y; verts[at + 2] = a.Z;
        verts[at + 3] = b.X; verts[at + 4] = b.Y; verts[at + 5] = b.Z;
        verts[at + 6] = c.X; verts[at + 7] = c.Y; verts[at + 8] = c.Z;
        tops[triangles] = top;
        areas[triangles++] = area;
        lowest = MathF.Min(lowest, MathF.Min(a.Y, MathF.Min(b.Y, c.Y)));
        highest = MathF.Max(highest, MathF.Max(a.Y, MathF.Max(b.Y, c.Y)));
    }

    /// <summary>
    /// Collects the triangles that shape a tile (those of the placements touching it and its border, inside its
    /// square with the border) with their areas into <see cref="Verts"/> and <see cref="Areas"/>; returns how many.
    /// </summary>
    internal int Gather(ZoneScene scene, TileCoord tile)
    {
        var box = SourceBox(scene, tile, Settings);
        scene.InstancesTouching(box, placements);
        (boxMinX, boxMinZ, boxMaxX, boxMaxZ) = (box.Min.X, box.Min.Z, box.Max.X, box.Max.Z);
        lowest = float.PositiveInfinity;
        highest = float.NegativeInfinity;
        triangles = 0;
        foreach (var i in placements)
        {
            origin = scene.Instances[i].Origin;
            top = TopOf(scene.Instances[i]);
            scene.Triangles(i, collect);
        }
        return triangles;
    }

    /// <summary>The corners of the triangles <see cref="Gather"/> collected, nine numbers each.</summary>
    internal float[] Verts => verts;
    /// <summary>Recover actual feet from the triangles at a prospective landing. Raster tops round upwards;
    /// in particular, subtracting two of them can make a drop just beyond its limit look safe.</summary>
    internal bool FitFeet(ref Vector3 point)
    {
        var best = float.PositiveInfinity;
        var height = point.Y;
        for (var i = 0; i < triangles; i++)
        {
            if (!IsDryGround(areas[i])) continue;
            var v = i * 9;
            float ax = verts[v], az = verts[v + 2], bx = verts[v + 3], bz = verts[v + 5], cx = verts[v + 6], cz = verts[v + 8];
            if (point.X < MathF.Min(ax, MathF.Min(bx, cx)) || point.X > MathF.Max(ax, MathF.Max(bx, cx))
                || point.Z < MathF.Min(az, MathF.Min(bz, cz)) || point.Z > MathF.Max(az, MathF.Max(bz, cz))) continue;
            var cross = (bz - az) * (cx - ax) - (bx - ax) * (cz - az);
            if (cross <= 0) continue;
            var u = ((point.Z - az) * (cx - ax) - (point.X - ax) * (cz - az)) / cross;
            var w = ((bz - az) * (point.X - ax) - (bx - ax) * (point.Z - az)) / cross;
            if (u < 0 || w < 0 || u + w > 1) continue;
            var y = verts[v + 1] + u * (verts[v + 4] - verts[v + 1]) + w * (verts[v + 7] - verts[v + 1]);
            var error = MathF.Abs(point.Y - y);
            if (error < best || error == best && y > height) { best = error; height = y; }
        }
        if (best > Settings.CellHeight + 2 * Settings.CellSize) return false;
        point.Y = height;
        return true;
    }
    /// <summary>Recast's area for each triangle <see cref="Gather"/> collected.</summary>
    internal int[] Areas => areas;
    /// <summary>The grid this builder cuts triangles into (for the bench's comparison with Recast's own).</summary>
    internal SpanGrid Grid => grid;

    /// <summary>
    /// Sets the grid over a tile and its border, for the triangles last gathered. Its cells and heights are whole
    /// cells from the world's origin (see <see cref="SpanGrid"/>), so two tiles agree on every cell they share; its
    /// bottom lies a yalm under the lowest triangle.
    /// </summary>
    internal void ResetGrid(TileCoord tile)
    {
        var s = Settings;
        var border = s.BorderCells;
        var cells = s.TileCells + border * 2;
        var baseY = (int)Math.Floor((lowest - 1.0) * (1f / s.CellHeight));
        grid.Reset(cells, cells, tile.X * s.TileCells - border, tile.Z * s.TileCells - border, baseY, s.CellSize, s.CellHeight);
    }

    /// <summary>The top of the triangles last gathered.</summary>
    internal float Highest => highest;

    /// <summary>
    /// Builds one tile of the zone, carrying those of <paramref name="links"/> that start in it and end no further than
    /// its neighbours (<see cref="GroundLink.CarriedBy"/>). The same scene, tile, links and settings always give the
    /// same tile, byte for byte.
    /// </summary>
    public GroundTile Build(ZoneScene scene, TileCoord tile, IReadOnlyList<GroundLink>? links = null, ZoneFixes? fixes = null)
    {
        var s = Settings;
        Gather(scene, tile);
        fixes ??= ZoneFixes.Empty;
        var geometry = fixes.Touching(SourceBox(scene, tile, s));
        var carried = fixes.Carried(links, tile, s);
        var landing = fixes.Landing(links, tile, s);
        var fingerprint = TileFingerprint.Of(scene, placements, tile, s, carried, geometry, landing);
        origin = ColliderOrigin.Terrain;
        top = SpanGrid.TopOfGround;
        foreach (var fix in geometry)
        {
            if (fix.Kind != FixKind.Floor) continue;
            var volume = fix.Volume!;
            Vector3 At(int i) => new(volume.Corners[i].X, fix.Bounds.Max.Y, volume.Corners[i].Y);
            // The footprint is counter-clockwise in XZ. Reverse each triangle so its normal faces up.
            for (var i = 1; i < volume.Corners.Length - 1; i++) Collect(At(0), At(i + 1), At(i), 0);
        }
        var found = triangles;
        if (found == 0) return new GroundTile(tile, fingerprint, null, 0);

        // 1. The height field: every triangle as solid columns of cells, the walkable ones marked by their area.
        var border = s.BorderCells;
        ResetGrid(tile);
        grid.Rasterize(verts, areas, found, s.WalkableClimbCells, tops);
        FillSolids(scene);
        DropGroundUnderWater();
        // Never lose solid without a word: a piece cut off at the grid's top or bottom makes the tile untrustworthy.
        // (The grid holds over 200,000 yalms of height and the scene keeps everything within 16,384 of the origin,
        // so this does not happen with real zones.)
        if (grid.Clipped > 0) return new GroundTile(tile, fingerprint, null, found, null, $"{grid.Clipped} pieces of solid lay beyond the height a tile can hold");

        // 2. What a character can't stand on: under low overhangs, on narrow ledges, too close under a roof.
        grid.FilterLowHangingObstacles(s.WalkableClimbCells, AreaObstacle);
        grid.FilterLedges(s.WalkableHeightCells, s.WalkableClimbCells, AreaObstacle);
        grid.FilterLowHeight(s.WalkableHeightCells, AreaObstacle);
        foreach (var fix in geometry)
            if (fix.Kind == FixKind.Block) Block(fix.Volume!);

        // 3. The open space above each walkable cell, kept clear of walls by the character's width, cut into regions.
        RcCompactHeightfield compact;
        // A step belongs to the higher floor: onto a placed object's top only within the placed climb (a planter is no step).
        try { compact = grid.ToCompact(s.WalkableHeightCells, s.WalkableClimbCells, border, highest + 1, AreaObstacle, s.PlacedClimbCells); }
        catch (InvalidOperationException e) { return new GroundTile(tile, fingerprint, null, found, null, e.Message); }
        StartSample();
        RcAreas.ErodeWalkableArea(context, s.WalkableRadiusCells, compact);
        EndSample(0);
        // 4. Outlines, polygons, and the detail mesh that gives the true height on each polygon. DotRecast throws where
        // Recast itself only warns and drops the outline (a region whose outline folds over itself, a polygon it
        // can't cut into triangles); the tile is then cut into regions the next way (watershed, layers, monotone),
        // so a rare odd spot costs a slower build of one tile. Should all three fail, the tile comes back empty with
        // the reason (the caller logs it): one tile is lost, never the zone's build.
        RcPolyMesh? mesh = null;
        RcPolyMeshDetail? detail = null;
        var partition = s.Partition;
        detailDropped = false;
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                (mesh, detail) = Polygons(compact, partition);
                break;
            }
            catch (Exception e)
            {
                if (attempt == 2) return new GroundTile(tile, fingerprint, null, found, partition, $"no way of cutting it into regions worked ({e.GetType().Name}: {e.Message})");
                partition = partition switch
                {
                    GroundPartition.Watershed => GroundPartition.Layers,
                    GroundPartition.Layers => s.Partition == GroundPartition.Monotone ? GroundPartition.Watershed : GroundPartition.Monotone,
                    _ => s.Partition == GroundPartition.Watershed ? GroundPartition.Layers : GroundPartition.Watershed,
                };
            }
        }
        if (mesh == null || mesh.npolys == 0) return new GroundTile(tile, fingerprint, null, found, partition);

        if (s.Jumps.Enabled && JumpFinder.HasBorder(mesh))
        {
            // Keep the surface heights before Recast erodes the ledges. The wider field sees the far bank of a
            // gap even when it is in the next tile. Its solids and materials are the same ones that built the map.
            var halo = SourceBorder(s);
            var width = s.TileCells + 2 * halo;
            jumpGrid.Reset(width, width, tile.X * s.TileCells - halo, tile.Z * s.TileCells - halo,
                grid.BaseY, s.CellSize, s.CellHeight);
            jumpGrid.Rasterize(verts, areas, found, s.WalkableClimbCells, tops);
            FillSolids(scene, jumpGrid);
            DropGroundUnderWater(jumpGrid);
            foreach (var fix in geometry)
                if (fix.Kind == FixKind.Block) Block(fix.Volume!, jumpGrid);
            var blocks = Array.FindAll(geometry, f => f.Kind == FixKind.Block);
            var jumps = new JumpFinder(this, s, tile, jumpGrid, Array.ConvertAll(blocks, f => f.Volume!));
            foreach (var link in jumps.Find(mesh))
                if (!fixes.Suppresses(link)) carried.Add(link);
        }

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
        if (carried.Count > 0)
        {
            create.offMeshConCount = carried.Count;
            create.offMeshConVerts = new float[carried.Count * 6];
            create.offMeshConRad = new float[carried.Count];
            create.offMeshConDir = new int[carried.Count];
            create.offMeshConAreas = new int[carried.Count];
            create.offMeshConFlags = new int[carried.Count];
            create.offMeshConUserID = new int[carried.Count];
            for (var i = 0; i < carried.Count; i++)
            {
                var link = carried[i];
                create.offMeshConVerts[i * 6] = link.From.X; create.offMeshConVerts[i * 6 + 1] = link.From.Y; create.offMeshConVerts[i * 6 + 2] = link.From.Z;
                create.offMeshConVerts[i * 6 + 3] = link.To.X; create.offMeshConVerts[i * 6 + 4] = link.To.Y; create.offMeshConVerts[i * 6 + 5] = link.To.Z;
                create.offMeshConRad[i] = GroundLink.Reach;
                create.offMeshConDir[i] = link.BothWays ? DtDetour.DT_OFFMESH_CON_BIDIR : 0;
                create.offMeshConAreas[i] = LinkArea(link.Kind);
                create.offMeshConFlags[i] = (int)GroundFlags.Link;
                create.offMeshConUserID[i] = (int)link.Id;
            }
        }
        StartSample();
        var data = DtNavMeshBuilder.CreateNavMeshData(create);
        EndSample(5);
        if (data == null) return new GroundTile(tile, fingerprint, null, found, partition, $"too many corners for one Detour tile ({mesh.nverts})");
        GroundTile.MakeRoomForLinks(data, landing.Count);
        return new GroundTile(tile, fingerprint, data, found, partition, detailDropped: detailDropped);
    }

    /// <summary>
    /// The solid columns cut straight from the triangles round a tile, with no map made from them: what a climb plans on.
    /// The field covers the tile and a border wide enough for the longest jump, and it
    /// is the same field <see cref="JumpFinder"/> proves jumps in. Null when no triangle touches the tile or a piece of
    /// solid lay beyond the height a grid holds.
    /// </summary>
    internal JumpField? Field(ZoneScene scene, TileCoord tile, ZoneFixes? fixes = null)
    {
        var s = Settings;
        fixes ??= ZoneFixes.Empty;
        var found = Gather(scene, tile);
        if (found == 0) return null;
        var geometry = fixes.Touching(SourceBox(scene, tile, s));
        var halo = SourceBorder(s);
        var width = s.TileCells + 2 * halo;
        var baseY = (int)Math.Floor((lowest - 1.0) * (1f / s.CellHeight));
        var field = new SpanGrid();
        field.Reset(width, width, tile.X * s.TileCells - halo, tile.Z * s.TileCells - halo, baseY, s.CellSize, s.CellHeight);
        field.Rasterize(verts, areas, found, s.WalkableClimbCells, tops);
        FillSolids(scene, field);
        DropGroundUnderWater(field);
        if (field.Clipped > 0) return null;
        var blocks = Array.FindAll(geometry, f => f.Kind == FixKind.Block);
        foreach (var fix in blocks) Block(fix.Volume!, field);
        return new JumpField(field, s, Array.ConvertAll(blocks, f => f.Volume!));
    }

    /// <summary>Cuts the open space into regions one way, and makes the polygons and their detail meshes from them.</summary>
    private (RcPolyMesh Mesh, RcPolyMeshDetail? Detail) Polygons(RcCompactHeightfield compact, GroundPartition partition)
    {
        var s = Settings;
        if (FailPartition?.Invoke(partition) == true) throw new InvalidOperationException($"made to fail on {partition}");
        StartSample();
        switch (partition)
        {
            case GroundPartition.Monotone:
                RcRegions.BuildRegionsMonotone(context, compact, s.RegionMinSize * s.RegionMinSize, s.RegionMergeSize * s.RegionMergeSize);
                break;
            case GroundPartition.Layers:
                RcRegions.BuildLayerRegions(context, compact, s.RegionMinSize * s.RegionMinSize);
                break;
            default:
                distances.Build(compact);
                RcRegions.BuildRegions(context, compact, s.RegionMinSize * s.RegionMinSize, s.RegionMergeSize * s.RegionMergeSize);
                break;
        }
        EndSample(1);
        StartSample();
        var contours = RcContours.BuildContours(context, compact, s.MaxEdgeError, s.MaxEdgeCells, RcBuildContoursFlags.RC_CONTOUR_TESS_WALL_EDGES);
        EndSample(2);
        StartSample();
        var mesh = RcMeshs.BuildPolyMesh(context, contours, s.VertsPerPoly);
        EndSample(3);
        if (mesh.npolys == 0) return (mesh, null);
        var sampleDistance = s.DetailSampleDistance * s.CellSize;
        try
        {
            if (FailDetail) throw new InvalidOperationException("made to fail");
            StartSample();
            var detail = RcMeshDetails.BuildPolyMeshDetail(context, mesh, compact, sampleDistance < 0.9f ? 0 : sampleDistance, s.CellHeight * s.DetailMaxError);
            EndSample(4);
            return (mesh, detail);
        }
        catch (Exception)
        {
            // DotRecast's detail mesh can fail on an odd polygon (an index out of range in its hull triangulation).
            // Detour then cuts each polygon into triangles by its corners: heights inside the polygon are less true,
            // but the tile and its paths stay.
            detailDropped = true;
            return (mesh, null);
        }
    }

    private readonly WatershedDistances distances = new();
    private bool detailDropped;

    /// <summary>For tests: makes cutting into regions fail for the partitions it says yes to, as DotRecast sometimes does.</summary>
    internal Func<GroundPartition, bool>? FailPartition { get; set; }
    /// <summary>For tests: makes the detail mesh fail, as DotRecast sometimes does.</summary>
    internal bool FailDetail { get; set; }

    /// <summary>
    /// Fills the simple shapes (boxes, cylinders, balls) through and through. Recast sees only surfaces, so a closed
    /// shape is a hollow shell to it, and any floor running through the inside becomes a little walkable island no
    /// one can get to (the plaza floor inside the tall box round an aetheryte's crystal, say). These shapes are
    /// convex, so each column through one is solid from the lowest to the highest cell its own surface reaches there;
    /// their top stays walkable where it faces up gently enough, since the top's own span merges with the fill. Meshes
    /// of other shapes are left hollow: whether a mesh is closed can't be told cheaply, and an open one filled would
    /// swallow the floor under it.
    /// </summary>
    /// <summary>
    /// Whose a placement's surfaces are: the terrain's, a placed object's, or a small placed object's (small enough
    /// across, <see cref="GroundSettings.SmallFootprint"/>, to be something standing on the ground: a planter, a crate).
    /// </summary>
    private byte TopOf(in ColliderInstance at)
        => at.Origin == ColliderOrigin.Terrain ? SpanGrid.TopOfGround
            : (at.Bounds.Max.X - at.Bounds.Min.X) * (at.Bounds.Max.Z - at.Bounds.Min.Z) <= Settings.SmallFootprint ? SpanGrid.TopOfSmall
            : SpanGrid.TopOfPlaced;

    internal void FillSolids(ZoneScene scene) => FillSolids(scene, grid);

    private void FillSolids(ZoneScene scene, SpanGrid grid)
    {
        foreach (var i in placements)
        {
            var at = scene.Instances[i];
            var mesh = scene.Meshes[at.Mesh];
            if (mesh.Hash != UnitShapes.Box.Hash && mesh.Hash != UnitShapes.Cylinder.Hash && mesh.Hash != UnitShapes.Sphere.Hash) continue;
            var material = at.Material(mesh.Materials.Length > 0 ? mesh.Materials[0] : 0);
            // A shape the game has loaded with collision bits but no kind of surface is no block: a house's inside has two such
            // boxes (material 7000), each round the whole room with the character standing in it (0.36.1 report). Filled, they
            // buried the floor; only their faces count. Every box of the yard furniture table names a kind, so stays solid.
            if (at.Origin == ColliderOrigin.Live && (material & Surfaces.KindMask) == 0 && (material & Surfaces.CollisionKinds) != 0) continue;
            var area = AreaOf(Vector3.Zero, Vector3.UnitZ, Vector3.UnitX, material, at.Origin, Settings.WalkableSlopeCos);
            if (area is Skip or AreaWater or AreaWaterNoLanding) continue;
            extent.Reset(grid.Width, grid.Height);
            var indices = mesh.Indices;
            for (var t = 0; t + 2 < indices.Length; t += 3)
            {
                var a = Vector3.Transform(mesh.Vertices[indices[t]], at.World);
                var b = Vector3.Transform(mesh.Vertices[indices[t + 1]], at.World);
                var c = Vector3.Transform(mesh.Vertices[indices[t + 2]], at.World);
                grid.Widen(new SpanGrid.Corners(a, b, c), extent);
            }
            foreach (var (x, z, low, high) in extent.Columns()) grid.Add(x, z, low, high, AreaObstacle, Settings.WalkableClimbCells, TopOf(at));
        }
    }

    /// <summary>
    /// The bottom right under a water surface, more than a step below it, is not walked: a character there swims at
    /// the top. Only the span directly under the water is dropped; anything below that bottom is shut off from the
    /// water by it (a cellar or a tunnel under a lake) and stays. Water within a step of the bottom has already merged
    /// into the bottom's span (and ground won the merge: wading). That the bottom of water deeper than a step is out
    /// of reach on foot is an assumption, to check in game (could a character wade in water up to the chest?).
    /// </summary>
    internal void DropGroundUnderWater() => DropGroundUnderWater(grid);

    private void DropGroundUnderWater(SpanGrid grid)
    {
        var step = Settings.WalkableClimbCells;
        for (var z = 0; z < grid.Height; z++)
            for (var x = 0; x < grid.Width; x++)
            {
                var below = -1;
                for (var span = grid.First(x, z); span != -1; span = grid.Next(span))
                {
                    if (below != -1 && grid.Area(span) is AreaWater or AreaWaterNoLanding
                        && grid.Area(below) is not (AreaWater or AreaWaterNoLanding) && grid.Max(span) - grid.Max(below) > step)
                        grid.SetArea(below, AreaObstacle);
                    below = span;
                }
            }
    }

    private void Block(FixVolume volume) => Block(volume, grid);

    private void Block(FixVolume volume, SpanGrid grid)
    {
        var box = volume.Bounds;
        int Cell(float at, int originCell) => (int)MathF.Floor(at / grid.CellSize) - originCell;
        var x0 = Math.Max(0, Cell(box.Min.X, grid.OriginX));
        var x1 = Math.Min(grid.Width - 1, Cell(box.Max.X, grid.OriginX));
        var z0 = Math.Max(0, Cell(box.Min.Z, grid.OriginZ));
        var z1 = Math.Min(grid.Height - 1, Cell(box.Max.Z, grid.OriginZ));
        for (var z = z0; z <= z1; z++)
            for (var x = x0; x <= x1; x++)
                for (var span = grid.First(x, z); span != -1; span = grid.Next(span))
                {
                    var p = new Vector3((grid.OriginX + x + 0.5f) * grid.CellSize, (grid.BaseY + grid.Max(span)) * grid.CellHeight,
                        (grid.OriginZ + z + 0.5f) * grid.CellSize);
                    if (volume.Contains(p)) grid.SetArea(span, AreaObstacle);
                }
    }
}
