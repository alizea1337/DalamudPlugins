using System;
using System.Collections.Generic;
using System.Numerics;
using Provenance.Core.Logic.Nav.Ground;

namespace Provenance.Core.Logic.Nav.Maps;

/// <summary>
/// One collider the zone places, as read from the game's memory: a collision file by its path or a simple shape,
/// where it stands, and its material override. For a simple shape <see cref="World"/> already holds the shape's place
/// inside its part (<see cref="LayoutShapes.OnPart"/>) and the game's rounding (<see cref="LayoutShapes.Round"/>).
/// </summary>
/// <param name="Path">The collision file (<c>.pcb</c>) of a <see cref="PieceShape.Mesh"/>; empty for a simple shape.</param>
/// <param name="Key">The game's id of the placement (instance key in the low half, the prefab sub-id in the high half), for fix tables.</param>
public readonly record struct LayoutPiece(PieceShape Shape, string Path, Matrix4x4 World, ulong MaterialId, ulong MaterialMask, ColliderOrigin Origin, ulong Key)
{
    public Vector3? GardenGateForward { get; init; }
}

/// <summary>
/// A collider copied from what the game has loaded right now (a house's furniture): its triangles in its own space,
/// copied out of game memory, and where it stands.
/// </summary>
public sealed record LiveMesh(Vector3[] Vertices, int[] Indices, ulong[] Materials, Matrix4x4 World, ulong MaterialId, ulong MaterialMask, ulong Key);

/// <summary>
/// Everything a zone's map is built from, as plain data: read from the game's memory on the framework thread in one
/// go, then put together into a <see cref="ZoneScene"/> on a background thread (<see cref="SceneAssembler"/>), which
/// loads the collision files. Holds no pointer into the game.
/// </summary>
public sealed record ZoneLayout
{
    public uint Territory { get; init; }

    /// <summary>The folders whose <c>collision/list.pcb</c> names the zone's ground pieces.</summary>
    public IReadOnlyList<string> TerrainFolders { get; init; } = Array.Empty<string>();

    public IReadOnlyList<LayoutPiece> Pieces { get; init; } = Array.Empty<LayoutPiece>();

    /// <summary>In an outdoor housing district the fixed ground is saved, and the ward's objects are placed only for this visit.</summary>
    public bool OutdoorWard { get; init; }
    public YardSnapshot? Yard { get; init; }

    public IReadOnlyList<GroundLink> Doors { get; init; } = Array.Empty<GroundLink>();

    internal IReadOnlySet<ulong> LiveDoorObjects { get; init; } = new HashSet<ulong>();

    /// <summary>The layout keys of collision belonging to a quest-controlled barrier.</summary>
    public IReadOnlySet<ulong> QuestGatePieces { get; init; } = new HashSet<ulong>();

    public IReadOnlyList<Box3> ClosedGates(ZoneScene scene)
    {
        if (QuestGatePieces.Count == 0) return Array.Empty<Box3>();
        var bounds = new List<Box3>();
        foreach (var piece in scene.Instances)
            if (piece.Origin is ColliderOrigin.Part or ColliderOrigin.Invisible && QuestGatePieces.Contains(piece.Key))
                bounds.Add(piece.Bounds);
        return bounds;
    }

    public IReadOnlyList<LiveMesh> LiveMeshes { get; init; } = Array.Empty<LiveMesh>();

    /// <summary>Where the zone's aetherytes stand: the flight map keeps the free space that can be reached from them.</summary>
    public IReadOnlyList<Vector3> Aetherytes { get; init; } = Array.Empty<Vector3>();

    /// <summary>The map is saved (false for a house's inside: its furniture is read live and changes).</summary>
    public bool Saved { get; init; } = true;

    /// <summary>A flight map is made (people can fly here).</summary>
    public bool Flight { get; init; }

    /// <summary>For the log: what was read, by count only.</summary>
    public override string ToString()
        => $"zone {Territory}: {TerrainFolders.Count} ground folder(s), {Pieces.Count} placed colliders, {LiveMeshes.Count} live, {Aetherytes.Count} aetheryte(s)"
           + (Flight ? ", flight map" : "") + (Saved ? "" : ", not saved");
}
