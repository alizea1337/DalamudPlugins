using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Layer;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Terrain;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Maps;
using BgCollider = FFXIVClientStructs.FFXIV.Common.Component.BGCollision.ColliderType;
using LayoutCollider = FFXIVClientStructs.FFXIV.Client.LayoutEngine.Layer.ColliderType;
using AnalyticKind = FFXIVClientStructs.FFXIV.Client.LayoutEngine.FileLayerGroupAnalyticCollider.Type;
using LayoutTransform = FFXIVClientStructs.FFXIV.Client.LayoutEngine.Transform;
using GameMesh = FFXIVClientStructs.FFXIV.Common.Component.BGCollision.ColliderMesh;

namespace Provenance.Core.Game.Nav;

/// <summary>
/// Reads the zone the character is in from the game's memory into plain data (<see cref="ZoneLayout"/>): the folders of
/// its ground, every placed collider with its transform and material (the visible parts with a collision file or a
/// simple shape, the invisible colliders), and its aetherytes; in a house, also the collision the game has loaded
/// (the furniture). No <c>.lgb</c> is parsed. Framework thread only: every pointer is looked up afresh and none is
/// kept; the collision files themselves are read later on a background thread.
/// </summary>
/// <remarks>
/// Assumptions to check in game (none could be tested without it): instances inside prefabs are listed in
/// <c>InstancesByType</c> with world transforms; <see cref="TerrainManager"/>'s path is the folder that holds
/// <c>collision/list.pcb</c>; an analytic shape's own transform and box in memory are the file's (the bench's rule);
/// furniture colliders are in the loaded collision scene.
/// </remarks>
internal static unsafe class ZoneReader
{
    /// <summary>No more than this many colliders are taken from one zone (a damaged list can't make the read endless).</summary>
    private const int MaxPieces = 400_000;
    private const int MaxLive = 20_000;
    private const int MaxNodes = 8_192;
    private const int MaxLiveTriangles = 200_000;

    /// <summary>
    /// A number for the zone as the game has it laid out right now (zone, content, layer filter, festivals and their
    /// phases), or null while it is loading or changing: when it changes, the zone is read again. Cheap: a few reads,
    /// no allocation.
    /// </summary>
    public static ulong? LayoutKey()
    {
        var world = LayoutWorld.Instance();
        if (world == null) return null;
        var layout = world->ActiveLayout;
        if (layout == null || layout->InitState != 7) return null;
        // 1-4: festivals being switched (layers come and go over about a second).
        if (layout->FestivalStatus is >= 1 and <= 4 || layout->InsideFestivalTransitionLayerUpdate) return null;
        var hash = 14695981039346656037UL;
        void Mix(ulong value)
        {
            for (var shift = 0; shift < 64; shift += 8)
            {
                hash ^= (byte)(value >> shift);
                hash *= 1099511628211UL;
            }
        }
        Mix(layout->TerritoryTypeId);
        Mix(layout->CfcId);
        Mix(layout->LayerFilterKey);
        foreach (var festival in layout->ActiveFestivals) Mix((ulong)festival.Id << 16 | festival.Phase);
        return hash;
    }

    /// <summary>
    /// The zone as laid out now; null with the reason when it can't be read. <paramref name="bg"/> is the territory's
    /// background path (<c>TerritoryType.Bg</c>), the fallback for the ground's folder.
    /// </summary>
    public static ZoneLayout? Read(uint territory, string bg, bool flight, bool saved, out string? why)
    {
        why = null;
        var world = LayoutWorld.Instance();
        if (world == null || world->ActiveLayout == null || world->ActiveLayout->InitState != 7)
        {
            why = "the zone's layout isn't loaded";
            return null;
        }
        var folders = new List<string>();
        var pieces = new List<LayoutPiece>();
        var aetherytes = new List<Vector3>();
        var seen = new HashSet<nint>();
        foreach (var layout in new[] { world->ActiveLayout, world->GlobalLayout })
        {
            if (layout == null || layout->InitState != 7) continue;
            Terrains(layout, folders);
            Parts(layout, pieces, seen);
            Boxes(layout, pieces, seen);
            Aetherytes(layout, aetherytes);
        }
        // The background's own folder, the way the bench finds it, when the game named none that exists.
        if (folders.Count == 0 && bg.IndexOf("/level/", StringComparison.Ordinal) is var level and > 0)
        {
            var folder = "bg/" + bg[..level];
            if (Services.Data.FileExists(folder + "/collision/list.pcb")) folders.Add(folder);
        }
        return new ZoneLayout
        {
            Territory = territory,
            TerrainFolders = folders,
            Pieces = pieces,
            Aetherytes = aetherytes,
            Flight = flight,
            Saved = saved,
        };
    }

    /// <summary>The ground's folders: the terrain managers' paths, kept where their list file exists.</summary>
    private static void Terrains(LayoutManager* layout, List<string> folders)
    {
        foreach (ref var entry in layout->Terrains)
        {
            TerrainManager* terrain = entry.Item2.Value;
            if (terrain == null) continue;
            var path = terrain->PathString.Trim().TrimEnd('/');
            if (path.Length == 0) continue;
            foreach (var candidate in new[] { path, path.StartsWith("bg/", StringComparison.Ordinal) ? "" : "bg/" + path })
                if (candidate.Length > 0 && !folders.Contains(candidate) && Services.Data.FileExists(candidate + "/collision/list.pcb"))
                {
                    folders.Add(candidate);
                    break;
                }
        }
    }

    private static Matrix4x4 Compose(in LayoutTransform t)
        => Matrix4x4.CreateScale(t.Scale) * Matrix4x4.CreateFromQuaternion(t.Rotation) * Matrix4x4.CreateTranslation(t.Translation);

    private static ulong Key(ILayoutInstance* instance) => (ulong)instance->SubId << 32 | instance->Id.InstanceKey;

    private static ulong Wide(uint low, uint high) => (ulong)high << 32 | low;

    private static string? PathOf(LayoutManager* layout, uint crc)
    {
        if (crc == 0) return null;
        var key = crc;
        if (!layout->CrcToPath.TryGetValuePointer(in key, out var entry) || entry == null || entry->Value == null) return null;
        var path = entry->Value->DataString;
        return path.Length > 0 ? path : null;
    }

    /// <summary>The instances of one kind, each once (the active and the global layout may share some).</summary>
    private static IEnumerable<nint> Instances(LayoutManager* layout, InstanceType type)
    {
        var found = new List<nint>();
        var key = type;
        if (!layout->InstancesByType.TryGetValuePointer(in key, out var inner) || inner == null || inner->Value == null) return found;
        foreach (ref var entry in *inner->Value)
        {
            var instance = entry.Item2.Value;
            if (instance != null) found.Add((nint)instance);
            if (found.Count >= MaxPieces) break;
        }
        return found;
    }

    /// <summary>The visible parts with collision: a collision file, or a simple shape fitted to the part.</summary>
    private static void Parts(LayoutManager* layout, List<LayoutPiece> pieces, HashSet<nint> seen)
    {
        foreach (var address in Instances(layout, InstanceType.BgPart))
        {
            if (!seen.Add(address) || pieces.Count >= MaxPieces) continue;
            var instance = (ILayoutInstance*)address;
            var part = (BgPartsLayoutInstance*)address;
            if (!instance->IsActive) continue;
            var transform = instance->GetTransformImpl();
            if (transform == null) continue;
            var world = Compose(*transform);
            if (PathOf(layout, part->CollisionMeshPathCrc) is { } path)
            {
                pieces.Add(new LayoutPiece(PieceShape.Mesh, path, world,
                    Wide(part->CollisionMaterialIdLow, part->CollisionMaterialIdHigh), Wide(part->CollisionMaterialMaskLow, part->CollisionMaterialMaskHigh),
                    ColliderOrigin.Part, Key(instance)));
                continue;
            }
            if (part->AnalyticShapeDataCrc == 0) continue;
            var key = new LayoutManager.AnalyticShapeDataKey { Key = part->AnalyticShapeDataCrc };
            if (!layout->CrcToAnalyticShapeData.TryGetValuePointer(in key, out var shape) || shape == null) continue;
            var kind = shape->Type switch
            {
                AnalyticKind.Box => PieceShape.Box,
                AnalyticKind.Sphere => PieceShape.Sphere,
                AnalyticKind.Cylinder => PieceShape.Cylinder,
                AnalyticKind.Plane => PieceShape.Plane,
                _ => PieceShape.Mesh,
            };
            if (kind == PieceShape.Mesh) continue;
            var own = shape->Transform;
            var onPart = LayoutShapes.OnPart(kind, new Box3(shape->BoundsMin, shape->BoundsMax), own.Scale,
                Matrix4x4.CreateFromQuaternion(own.Rotation) * Matrix4x4.CreateTranslation(own.Translation));
            pieces.Add(new LayoutPiece(kind, "", onPart * world, shape->MaterialId, shape->MaterialMask, ColliderOrigin.Part, Key(instance)));
        }
    }

    /// <summary>
    /// The invisible colliders that are on: walls round areas, blockers. Those whose material marks them as switched
    /// by the game as it runs are left out, as on the bench (gates, scripted walls; stage 4 handles them).
    /// </summary>
    private static void Boxes(LayoutManager* layout, List<LayoutPiece> pieces, HashSet<nint> seen)
    {
        foreach (var address in Instances(layout, InstanceType.CollisionBox))
        {
            if (!seen.Add(address) || pieces.Count >= MaxPieces) continue;
            var instance = (ILayoutInstance*)address;
            var box = (CollisionBoxLayoutInstance*)address;
            if (!instance->IsActive) continue;
            var material = Wide(box->MaterialIdLow, box->MaterialIdHigh);
            if (Surfaces.IsSwitched(material)) continue;
            var mask = Wide(box->MaterialMaskLow, box->MaterialMaskHigh);
            var t = box->Transform;
            var kind = box->Type switch
            {
                LayoutCollider.Box => PieceShape.Box,
                LayoutCollider.Sphere => PieceShape.Sphere,
                LayoutCollider.Cylinder => PieceShape.Cylinder,
                LayoutCollider.Plane => PieceShape.Plane,
                LayoutCollider.PlaneTwoSided => PieceShape.PlaneTwoSided,
                LayoutCollider.Mesh => PieceShape.Mesh,
                _ => (PieceShape)255,
            };
            if (kind == PieceShape.Mesh)
            {
                if (PathOf(layout, box->PcbPathCrc) is { } path)
                    pieces.Add(new LayoutPiece(PieceShape.Mesh, path, Compose(t), material, mask, ColliderOrigin.Invisible, Key(instance)));
            }
            else if (kind != (PieceShape)255)
            {
                var rounded = t with { Scale = LayoutShapes.Round(kind, t.Scale) };
                pieces.Add(new LayoutPiece(kind, "", Compose(rounded), material, mask, ColliderOrigin.Invisible, Key(instance)));
            }
        }
    }

    private static void Aetherytes(LayoutManager* layout, List<Vector3> into)
    {
        foreach (var address in Instances(layout, InstanceType.Aetheryte))
        {
            var at = ((AetheryteLayoutInstance*)address)->Transform.Translation;
            if (float.IsFinite(at.X + at.Y + at.Z) && !into.Contains(at)) into.Add(at);
        }
    }

    // ---- The collision the game has loaded (a house's furniture) ----

    [DllImport("kernel32.dll")]
    private static extern byte TryAcquireSRWLockShared(nint* srwLock);

    [DllImport("kernel32.dll")]
    private static extern void ReleaseSRWLockShared(nint* srwLock);

    /// <summary>Whether the game is still loading collision round the camera (then the loaded scene is incomplete).</summary>
    public static bool CollisionLoading()
    {
        var framework = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.Instance();
        if (framework == null) return true;
        var module = framework->BGCollisionModule;
        if (module == null || module->SceneManager == null) return true;
        if (module->LoadInProgressCounter > 0) return true;
        foreach (var wrapper in module->SceneManager->Scenes)
            if (wrapper->Scene != null && wrapper->Scene->NumLoading > 0) return true;
        return false;
    }

    /// <summary>
    /// Adds to <paramref name="layout"/> the collision the game has loaded right now: every collider that is on for
    /// ray tests (meshes copied triangle by triangle, simple shapes by their world matrix). The ground and layout
    /// colliders come in twice that way, which changes nothing in the map; what the layout lacks (placed furniture)
    /// comes in once. Null with the reason when the collision scene can't be read this frame (try again).
    /// </summary>
    public static ZoneLayout? WithLive(ZoneLayout layout, out string? why)
    {
        why = null;
        var framework = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.Instance();
        var module = framework == null ? null : framework->BGCollisionModule;
        if (module == null || module->ShuttingDown || module->SceneManager == null)
        {
            why = "no collision scene";
            return null;
        }
        // The game's own collision update holds this lock while it changes the scene; ray tests hold it shared.
        var gate = &module->UpdateTaskLock;
        if (TryAcquireSRWLockShared(gate) == 0)
        {
            why = "the collision scene is being updated";
            return null;
        }
        var meshes = new List<LiveMesh>();
        var shapes = new List<LayoutPiece>(layout.Pieces);
        try
        {
            var count = 0;
            foreach (var wrapper in module->SceneManager->Scenes)
            {
                var scene = wrapper->Scene;
                if (scene == null) continue;
                foreach (var collider in scene->Colliders)
                {
                    if (++count > MaxLive) break;
                    if (collider->NumRefs == 0 || (collider->VisibilityFlags & 1) == 0) continue;
                    Matrix4x4 world;
                    collider->GetWorldTransform(&world);
                    var kind = collider->GetColliderType() switch
                    {
                        BgCollider.Mesh => PieceShape.Mesh,
                        BgCollider.Box => PieceShape.Box,
                        BgCollider.Cylinder => PieceShape.Cylinder,
                        BgCollider.Sphere => PieceShape.Sphere,
                        BgCollider.Plane => PieceShape.Plane,
                        BgCollider.PlaneTwoSided => PieceShape.PlaneTwoSided,
                        _ => (PieceShape)255, // the streamed ground has no triangles of its own
                    };
                    if (kind == (PieceShape)255) continue;
                    if (kind == PieceShape.Mesh)
                    {
                        if (Copy((GameMesh*)collider, world) is { } mesh) meshes.Add(mesh);
                    }
                    else shapes.Add(new LayoutPiece(kind, "", world, collider->ObjectMaterialValue, ulong.MaxValue, ColliderOrigin.Live, collider->LayoutObjectId));
                }
            }
        }
        finally
        {
            ReleaseSRWLockShared(gate);
        }
        return new ZoneLayout
        {
            Territory = layout.Territory,
            TerrainFolders = layout.TerrainFolders,
            Pieces = shapes,
            LiveMeshes = meshes,
            Aetherytes = layout.Aetherytes,
            Flight = layout.Flight,
            Saved = false,
        };
    }

    /// <summary>A loaded mesh collider's triangles in its own space, from the collision file's tree the game holds; null when it isn't loaded or doesn't add up.</summary>
    private static LiveMesh? Copy(GameMesh* collider, in Matrix4x4 world)
    {
        if (!collider->Loaded || collider->MeshIsSimple || collider->Mesh == null || ((Collider*)collider)->LoadInProgress()) return null;
        var root = ((MeshPCB*)collider->Mesh)->RootNode;
        if (root == null) return null;
        var vertices = new List<Vector3>();
        var indices = new List<int>();
        var materials = new List<ulong>();
        var stack = new Stack<nint>();
        stack.Push((nint)root);
        var nodes = 0;
        while (stack.Count > 0)
        {
            if (++nodes > MaxNodes || materials.Count > MaxLiveTriangles) return null;
            var node = (MeshPCB.FileNode*)stack.Pop();
            var points = node->NumVertsRaw + node->NumVertsCompressed;
            var first = vertices.Count;
            for (var i = 0; i < points; i++) vertices.Add(node->Vertex(i));
            var primitives = node->PrimitivesPtr;
            for (var p = 0; p < node->NumPrims; p++)
            {
                var prim = primitives[p];
                if (prim.V1 >= points || prim.V2 >= points || prim.V3 >= points) continue;
                indices.Add(first + prim.V1);
                indices.Add(first + prim.V2);
                indices.Add(first + prim.V3);
                materials.Add(prim.Material);
            }
            if (node->Child1 != null) stack.Push((nint)node->Child1);
            if (node->Child2 != null) stack.Push((nint)node->Child2);
        }
        // A mesh made in memory rather than from a file is only trusted when its count agrees with the collider's.
        if (collider->MemoryData != null && materials.Count != collider->TotalPrimitives) return null;
        if (materials.Count == 0) return null;
        var c = (Collider*)collider;
        return new LiveMesh(vertices.ToArray(), indices.ToArray(), materials.ToArray(), world, c->ObjectMaterialValue, c->ObjectMaterialMask, c->LayoutObjectId);
    }
}
