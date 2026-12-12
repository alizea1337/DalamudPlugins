using System;
using System.Numerics;

namespace Provenance.Core.Logic.Nav.Ground;

/// <summary>Which tile of the ground map, counted in tiles from the zone's origin along X and Z (may be negative).</summary>
public readonly record struct TileCoord(int X, int Z)
{
    public override string ToString() => $"({X}, {Z})";
}

/// <summary>How the walkable surface of a tile is cut into regions before it becomes polygons (Recast's three ways).</summary>
public enum GroundPartition : byte
{
    /// <summary>The classic way: the nicest polygons, the slowest, and it can trip over narrow spiral stairs.</summary>
    Watershed,
    /// <summary>The fastest; long thin polygons that make paths wander.</summary>
    Monotone,
    /// <summary>Between the two; never overlaps, made for small tiles.</summary>
    Layers,
}

/// <summary>
/// The numbers a ground map is built with. The game's RecastNavimesh defaults with two cells of wall clearance
/// instead of rounding its half-yalm radius up to three. A character two yalms tall steps up 0.6 yalms
/// and walks slopes up to 56 degrees, on cells a fifth of a
/// yalm wide and high. Everything but <see cref="SwimCost"/> goes into each tile's fingerprint, so changing a number
/// rebuilds every tile.
/// </summary>
public sealed record GroundSettings
{
    /// <summary>Provenance's ground settings, with tiles of <see cref="TileCells"/> cells (32 yalms).</summary>
    public static GroundSettings Game { get; } = new();

    /// <summary>Width of a cell along X and Z, in yalms.</summary>
    public float CellSize { get; init; } = 0.2f;
    /// <summary>Height of a cell, in yalms.</summary>
    public float CellHeight { get; init; } = 0.2f;
    /// <summary>The room a character needs above the floor.</summary>
    public float AgentHeight { get; init; } = 2.0f;
    /// <summary>How far walkable ground keeps from walls and edges.</summary>
    public float AgentRadius { get; init; } = 0.4f;
    /// <summary>The highest step a character walks up (or down) without a jump.</summary>
    public float AgentClimb { get; init; } = 0.6f;
    /// <summary>
    /// The highest step up onto (or down from) the top of a small placed object (<see cref="SmallFootprint"/>): a planter,
    /// a crate, a barrel. Lower than <see cref="AgentClimb"/>, which the ground and the town's own floors (streets, decks,
    /// stairs) keep: the game's 0.6 took the planters by New Gridania's inn (0.54 high) as a step, and the player stuck on
    /// them (2026-11-30). A step belongs to the higher of its two floors. Heights are whole cells: 0.4 is two cells, so a
    /// rise up to 0.4 is always a step, one of 0.6 or more never, and one between depends on where it lies on the grid.
    /// </summary>
    public float PlacedClimb { get; init; } = 0.4f;
    /// <summary>
    /// A placed object whose footprint (its box across) is at most this many square yalms is small: an object standing on
    /// the ground rather than ground itself. The planters by New Gridania's inn are 3.3.
    /// </summary>
    public float SmallFootprint { get; init; } = 8f;
    /// <summary>The steepest slope a character walks, in degrees.</summary>
    public float MaxSlope { get; init; } = 56f;
    /// <summary>Side of a tile in cells (the game uses 160: 32 yalms).</summary>
    public int TileCells { get; init; } = 160;
    /// <summary>Patches of walkable ground smaller than this many cells on a side are dropped (lone tops of rocks).</summary>
    public int RegionMinSize { get; init; } = 8;
    /// <summary>Regions smaller than this many cells on a side are merged into a neighbour.</summary>
    public int RegionMergeSize { get; init; } = 20;
    /// <summary>The longest edge of a polygon along a wall, in yalms (0: no limit).</summary>
    public float MaxEdgeLength { get; init; } = 12f;
    /// <summary>Limit contour simplification to 0.16 yalms on the standard grid. Larger cuts can lose a corner's
    /// clearance on the two-cell map, leaving no validated turn at riding speed.</summary>
    public float MaxEdgeError { get; init; } = 0.8f;
    /// <summary>The most corners a polygon has (Detour's limit is 6).</summary>
    public int VertsPerPoly { get; init; } = 6;
    /// <summary>How far apart, in cells, the height of a polygon is sampled for its detail mesh.</summary>
    public float DetailSampleDistance { get; init; } = 6f;
    /// <summary>How far, in cell heights, the detail mesh may stray from the true surface.</summary>
    public float DetailMaxError { get; init; } = 1f;
    public GroundPartition Partition { get; init; } = GroundPartition.Watershed;
    public JumpSettings Jumps { get; init; } = new();

    /// <summary>
    /// What a yalm of swimming costs against a yalm of walking. Only searches use it (it is not part of a tile), so it
    /// can change without a rebuild. Never below 1, or the search stops heading for the goal. The 1.5 is a guess, to
    /// check in game against how fast a character swims.
    /// </summary>
    public float SwimCost { get; init; } = 1.5f;

    /// <summary>Side of a tile in yalms.</summary>
    public float TileSize => TileCells * CellSize;

    /// <summary>The same with tiles of about <paramref name="yalms"/> on a side (rounded to whole cells).</summary>
    public GroundSettings WithTileSize(float yalms) => this with { TileCells = Math.Max(16, (int)MathF.Round(yalms / CellSize)) };

    internal int WalkableHeightCells => (int)MathF.Ceiling(AgentHeight / CellHeight);
    internal int WalkableClimbCells => (int)MathF.Floor(AgentClimb / CellHeight);
    internal int PlacedClimbCells => Math.Min(WalkableClimbCells, (int)MathF.Round(PlacedClimb / CellHeight));
    internal int WalkableRadiusCells => (int)MathF.Ceiling(AgentRadius / CellSize);
    /// <summary>Cells built round a tile so that its edges come out as if the neighbours were built with it.</summary>
    internal int BorderCells => WalkableRadiusCells + 3;
    internal int MaxEdgeCells => (int)(MaxEdgeLength / CellSize);
    internal float WalkableSlopeCos => MathF.Cos(MaxSlope / 180f * MathF.PI);

    /// <summary>The tile a point lies in.</summary>
    public TileCoord TileOf(float x, float z) => new((int)MathF.Floor(x / TileSize), (int)MathF.Floor(z / TileSize));

    public TileCoord TileOf(Vector3 point) => TileOf(point.X, point.Z);

    /// <summary>The ground a tile covers along X and Z (its height is unbounded), without the border built round it.</summary>
    public (float MinX, float MinZ, float MaxX, float MaxZ) TileArea(TileCoord tile)
        => (tile.X * TileSize, tile.Z * TileSize, (tile.X + 1) * TileSize, (tile.Z + 1) * TileSize);

    /// <summary>Feeds every number that shapes a tile into a fingerprint.</summary>
    internal void AddTo(ref Fnv hash)
    {
        hash.Add(CellSize);
        hash.Add(CellHeight);
        hash.Add(AgentHeight);
        hash.Add(AgentRadius);
        hash.Add(AgentClimb);
        hash.Add(PlacedClimb);
        hash.Add(SmallFootprint);
        hash.Add(MaxSlope);
        hash.Add(TileCells);
        hash.Add(RegionMinSize);
        hash.Add(RegionMergeSize);
        hash.Add(MaxEdgeLength);
        hash.Add(MaxEdgeError);
        hash.Add(VertsPerPoly);
        hash.Add(DetailSampleDistance);
        hash.Add(DetailMaxError);
        hash.Add((int)Partition);
        Jumps.AddTo(ref hash);
    }
}
