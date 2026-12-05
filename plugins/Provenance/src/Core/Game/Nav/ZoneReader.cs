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

    /// <summary>
    /// The zone and stage the loaded layout identifies, once it agrees with the client. A layout still in
    /// transition is tried on a later frame.
    /// </summary>
    public static MapLayoutKey? LayoutKey()
    {
        var world = LayoutWorld.Instance();
        return world == null ? null : LayoutKey(world->ActiveLayout);
    }

    /// <summary>Samples the reason for a long wait once, on the framework thread.</summary>
    public static string DescribeWait()
    {
        var world = LayoutWorld.Instance();
        return world == null ? "no layout world" : DescribeLayout(world->ActiveLayout);
    }

    internal static string DescribeLayout(LayoutManager* layout)
    {
        if (layout == null) return "no active layout";
        if (layout->InitState != 7) return $"layout loading state {layout->InitState} (ready is 7)";
        if (!Settled(layout)) return $"festival state {layout->FestivalStatus}, updating layers {layout->InsideFestivalTransitionLayerUpdate}";
        return layout->TerritoryTypeId != 0
            ? $"layout territory {layout->TerritoryTypeId}, layer filter {layout->LayerFilterKey:X}"
            : $"layout territory 0, layer filter {layout->LayerFilterKey:X} (territory {FilterTerritory(layout)})";
    }

    // 1-4: festival layers come and go over about a second.
    internal static bool Settled(LayoutManager* layout) => layout != null && layout->InitState == 7
        && layout->FestivalStatus is not (>= 1 and <= 4) && !layout->InsideFestivalTransitionLayerUpdate;

    internal static MapLayoutKey? LayoutKey(LayoutManager* layout)
    {
        if (!Settled(layout) || !Services.ClientState.IsLoggedIn) return null;
        var hash = 14695981039346656037UL;
        foreach (var festival in layout->ActiveFestivals)
        {
            hash ^= (uint)festival.Id << 16 | festival.Phase;
            hash *= 1099511628211UL;
        }
        return MapLayoutKey.For(Services.ClientState.TerritoryType, layout->TerritoryTypeId, FilterTerritory(layout),
            layout->CfcId, layout->LayerFilterKey, hash);
    }

    private static uint FilterTerritory(LayoutManager* layout)
    {
        var key = layout->LayerFilterKey;
        if (layout->TerritoryTypeId != 0 || key == 0) return 0;
        return layout->Filters.TryGetValuePointer(in key, out var filter) && filter != null && filter->Value != null
            ? filter->Value->TerritoryTypeId : 0;
    }

    /// <summary>
    /// The zone as laid out now; null with the reason when it can't be read. <paramref name="bg"/> is the territory's
    /// background path (<c>TerritoryType.Bg</c>), the fallback for the ground's folder.
    /// </summary>
    internal const string UnknownGate = "a solid plot gate's fixed placement is still loading";

    public static ZoneLayout? Read(MapLayoutKey expected, string bg, bool flight, bool saved, out string? why,
        LoadingPlotGates? tracking = null, TimeSpan now = default, WardGateReads? ward = null)
    {
        why = null;
        var world = LayoutWorld.Instance();
        if (world == null || !Settled(world->ActiveLayout))
        {
            why = "the zone's layout isn't loaded";
            return null;
        }
        if (LayoutKey(world->ActiveLayout) != expected)
        {
            why = "the zone's layout has changed";
            return null;
        }
        var gates = new GateReader(expected);
        if (ward != null && !gates.SourcesReadable(world, ward.Unresolved))
        {
            why = "the ward's plot gate table is still loading";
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
            // Parts share collision files (New Gridania: 1,141 parts, 389 files): each crc is looked up once a read.
            var paths = new Dictionary<uint, string?>();
            gates.Read(layout, layout != world->ActiveLayout, paths);
            Parts(layout, pieces, seen, paths, gates);
            Boxes(layout, pieces, seen, paths, gates);
            Aetherytes(layout, aetherytes);
        }
        if (gates.Unresolved.Count != 0)
        {
            ward?.Missing(now, gates.Unresolved.ToArray());
            why = UnknownGate;
            return null;
        }
        pieces.AddRange(gates.ClosedPlots);
        // The background's own folder, the way the bench finds it, when the game named none that exists.
        if (folders.Count == 0 && bg.IndexOf("/level/", StringComparison.Ordinal) is var level and > 0)
        {
            var folder = "bg/" + bg[..level];
            if (Services.Data.FileExists(folder + "/collision/list.pcb")) folders.Add(folder);
        }
        return new ZoneLayout
        {
            Territory = expected.Territory,
            TerrainFolders = folders,
            Pieces = pieces,
            Doors = gates.Publish(tracking, now),
            QuestGatePieces = gates.QuestPieces,
            LiveDoorObjects = gates.LiveDoorObjects,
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

    internal static ulong Key(ILayoutInstance* instance) => (ulong)instance->SubId << 32 | instance->Id.InstanceKey;

    private static ulong Wide(uint low, uint high) => (ulong)high << 32 | low;

    internal static string? PathOf(LayoutManager* layout, uint crc, Dictionary<uint, string?> known)
    {
        if (crc == 0) return null;
        if (known.TryGetValue(crc, out var have)) return have;
        var key = crc;
        string? path = null;
        if (layout->CrcToPath.TryGetValuePointer(in key, out var entry) && entry != null && entry->Value != null && entry->Value->DataString is { Length: > 0 } text)
            path = text;
        known[crc] = path;
        return path;
    }

    /// <summary>The instances of one kind, each once (the active and the global layout may share some).</summary>
    internal static IEnumerable<nint> Instances(LayoutManager* layout, InstanceType type)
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
    private static void Parts(LayoutManager* layout, List<LayoutPiece> pieces, HashSet<nint> seen, Dictionary<uint, string?> paths, GateReader gates)
    {
        Dictionary<uint, nint>? shapes = null;
        foreach (var address in Instances(layout, InstanceType.BgPart))
        {
            if (!seen.Add(address) || pieces.Count >= MaxPieces) continue;
            var instance = (ILayoutInstance*)address;
            var part = (BgPartsLayoutInstance*)address;
            Matrix4x4 world;
            if (gates.TryLeaf(address, out var rest))
            {
                if (rest is not { } pose) continue;
                world = pose;
            }
            else
            {
                if (!instance->IsActive) continue;
                var transform = instance->GetTransformImpl();
                if (transform == null) continue;
                world = Compose(*transform);
            }
            if (PathOf(layout, part->CollisionMeshPathCrc, paths) is { } path)
            {
                pieces.Add(new LayoutPiece(PieceShape.Mesh, path, world,
                    Wide(part->CollisionMaterialIdLow, part->CollisionMaterialIdHigh), Wide(part->CollisionMaterialMaskLow, part->CollisionMaterialMaskHigh),
                    ColliderOrigin.Part, Key(instance)));
                continue;
            }
            if (part->AnalyticShapeDataCrc == 0) continue;
            shapes ??= ShapesByCrc(layout);
            if (!shapes.TryGetValue(part->AnalyticShapeDataCrc, out var found) || found == 0) continue;
            var shape = (AnalyticShapeData*)found;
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
    /// The zone's analytic shapes by their crc. ClientStructs' <c>AnalyticShapeDataKey</c> implements no
    /// <c>IComparable</c>, so <c>StdMap.TryGetValuePointer</c> on it throws ("At least one object must implement
    /// IComparable"); the tree is walked once per read instead, which needs no comparer.
    /// </summary>
    private static Dictionary<uint, nint> ShapesByCrc(LayoutManager* layout)
    {
        var shapes = new Dictionary<uint, nint>();
        foreach (ref var entry in layout->CrcToAnalyticShapeData)
            shapes[entry.Item1.Key] = (nint)System.Runtime.CompilerServices.Unsafe.AsPointer(ref entry.Item2);
        return shapes;
    }

    /// <summary>
    /// The invisible colliders that are on. Switched blockers follow the collider itself; automatic doors open on approach.
    /// </summary>
    private static void Boxes(LayoutManager* layout, List<LayoutPiece> pieces, HashSet<nint> seen, Dictionary<uint, string?> paths, GateReader gates)
    {
        foreach (var address in Instances(layout, InstanceType.CollisionBox))
        {
            if (!seen.Add(address) || pieces.Count >= MaxPieces) continue;
            var instance = (ILayoutInstance*)address;
            var box = (CollisionBoxLayoutInstance*)address;
            var material = Wide(box->MaterialIdLow, box->MaterialIdHigh);
            if (!BoxPresent(instance, material, gates.IsDoorBox(address))) continue;
            var mask = Wide(box->MaterialMaskLow, box->MaterialMaskHigh);
            var t = box->Transform;
            PieceShape? shape = box->Type switch
            {
                LayoutCollider.Box => PieceShape.Box,
                LayoutCollider.Sphere => PieceShape.Sphere,
                LayoutCollider.Cylinder => PieceShape.Cylinder,
                LayoutCollider.Plane => PieceShape.Plane,
                LayoutCollider.PlaneTwoSided => PieceShape.PlaneTwoSided,
                LayoutCollider.Mesh => PieceShape.Mesh,
                _ => null,
            };
            if (shape is not { } kind) continue;
            if (kind == PieceShape.Mesh)
            {
                if (PathOf(layout, box->PcbPathCrc, paths) is { } path)
                    pieces.Add(new LayoutPiece(PieceShape.Mesh, path, Compose(t), material, mask, ColliderOrigin.Invisible, Key(instance)));
            }
            else
            {
                var rounded = t with { Scale = LayoutShapes.Round(kind, t.Scale) };
                pieces.Add(new LayoutPiece(kind, "", Compose(rounded), material, mask, ColliderOrigin.Invisible, Key(instance)));
            }
        }
    }

    internal static bool BoxPresent(ILayoutInstance* instance, ulong material, bool doorBox)
        => LayoutGates.BoxPresent(instance->IsActive, material,
            !doorBox && instance->IsActive && Surfaces.IsSwitched(material) && instance->IsColliderActive(), doorBox);

    private static void Aetherytes(LayoutManager* layout, List<Vector3> into)
    {
        foreach (var address in Instances(layout, InstanceType.Aetheryte))
        {
            var at = ((AetheryteLayoutInstance*)address)->Transform.Translation;
            if (float.IsFinite(at.X + at.Y + at.Z) && !into.Contains(at)) into.Add(at);
        }
    }

    // ---- The collision the game has loaded (a house's furniture) ----

    // ClientStructs documents BGCollisionModule.UpdateTaskLock as a Windows SRWLOCK: the game holds it exclusively while
    // its collision update changes the scene, and shared during its own raycasts (which Provenance already calls from
    // the framework thread). The scene is only read holding it shared, tried without waiting.
    [DllImport("kernel32.dll")]
    private static extern byte TryAcquireSRWLockShared(nint* srwLock);

    [DllImport("kernel32.dll")]
    private static extern void ReleaseSRWLockShared(nint* srwLock);

    private static BGCollisionModule* Module()
    {
        var framework = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.Instance();
        var module = framework == null ? null : framework->BGCollisionModule;
        return module == null || module->ShuttingDown || module->SceneManager == null ? null : module;
    }

    /// <summary>
    /// Whether the game is still loading collision round the camera, or its scene can't be looked at right now (then the
    /// loaded scene is incomplete or changing: try again later).
    /// </summary>
    public static bool CollisionLoading()
    {
        var module = Module();
        if (module == null || module->LoadInProgressCounter > 0) return true;
        var gate = &module->UpdateTaskLock;
        if (TryAcquireSRWLockShared(gate) == 0) return true;
        try
        {
            foreach (var wrapper in module->SceneManager->Scenes)
                if (wrapper->Scene != null && wrapper->Scene->NumLoading > 0) return true;
            return false;
        }
        finally
        {
            ReleaseSRWLockShared(gate);
        }
    }

    /// <summary>
    /// Adds to <paramref name="layout"/> the collision the game has loaded right now: every collider that is on for ray
    /// tests, a mesh by the collision file it was loaded from (read with the rest on the background thread) and a simple
    /// shape by its world matrix. The ground and the layout's colliders come in twice that way, which changes nothing in
    /// the map; what the layout lacks (placed furniture) comes in once. Only plain values are read (type, transform,
    /// material, the file's name): no pointer is followed beyond the collider. Null with the reason when the scene can't
    /// be read this frame (loading, being updated, or it changed while it was read): try again.
    /// </summary>
    public static ZoneLayout? WithLive(ZoneLayout layout, out string? why)
    {
        why = null;
        var module = Module();
        if (module == null)
        {
            why = "no collision scene";
            return null;
        }
        if (module->LoadInProgressCounter > 0)
        {
            why = "the collision round you is still loading";
            return null;
        }
        var gate = &module->UpdateTaskLock;
        if (TryAcquireSRWLockShared(gate) == 0)
        {
            why = "the collision scene is being updated";
            return null;
        }
        var pieces = new List<LayoutPiece>(layout.Pieces);
        try
        {
            var before = Count(module);
            var count = 0;
            foreach (var wrapper in module->SceneManager->Scenes)
            {
                var scene = wrapper->Scene;
                if (scene == null) continue;
                if (scene->NumLoading > 0)
                {
                    why = "the collision round you is still loading";
                    return null;
                }
                foreach (var collider in scene->Colliders)
                {
                    if (++count > MaxLive) break;
                    if (collider->NumRefs == 0 || (collider->VisibilityFlags & 1) == 0 || layout.LiveDoorObjects.Contains(collider->LayoutObjectId)) continue;
                    var kind = collider->GetColliderType() switch
                    {
                        BgCollider.Mesh => PieceShape.Mesh,
                        BgCollider.Box => PieceShape.Box,
                        BgCollider.Cylinder => PieceShape.Cylinder,
                        BgCollider.Sphere => PieceShape.Sphere,
                        BgCollider.Plane => PieceShape.Plane,
                        BgCollider.PlaneTwoSided => PieceShape.PlaneTwoSided,
                        _ => (PieceShape?)null, // the streamed ground has no triangles of its own
                    };
                    if (kind is not { } shape) continue;
                    Matrix4x4 world;
                    collider->GetWorldTransform(&world);
                    if (shape != PieceShape.Mesh)
                    {
                        pieces.Add(new LayoutPiece(shape, "", world, collider->ObjectMaterialValue, ulong.MaxValue, ColliderOrigin.Live, collider->LayoutObjectId));
                        continue;
                    }
                    var mesh = (GameMesh*)collider;
                    // A mesh made in memory (no file) or not loaded is left out: the layout has the ones that matter.
                    if (!mesh->Loaded || mesh->MemoryData != null || mesh->Resource == null) continue;
                    var path = mesh->Resource->PathString;
                    if (path.Length == 0 || path.Length >= 79 || !path.EndsWith(".pcb", StringComparison.Ordinal)) continue;
                    pieces.Add(new LayoutPiece(PieceShape.Mesh, path, world, collider->ObjectMaterialValue, collider->ObjectMaterialMask, ColliderOrigin.Live, collider->LayoutObjectId));
                }
            }
            // The scene must be as it was when the read began.
            if (Count(module) != before)
            {
                why = "the collision scene changed while it was read";
                return null;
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
            Pieces = pieces,
            Doors = layout.Doors,
            QuestGatePieces = layout.QuestGatePieces,
            LiveDoorObjects = layout.LiveDoorObjects,
            Aetherytes = layout.Aetherytes,
            Flight = layout.Flight,
            Saved = false,
        };
    }

    /// <summary>One collider of the loaded collision scene, as plain values (the debug probe's view of it).</summary>
    /// <param name="Path">A mesh's collision file; empty for a simple shape or a mesh with no file.</param>
    internal readonly record struct LiveCollider(BgCollider Type, string Path, Matrix4x4 World, byte Visibility, uint Refs, ulong Material, ulong LayoutObjectId);

    /// <summary>
    /// Every collider of the loaded collision scene, switched off ones too, read the way <see cref="WithLive"/> reads
    /// it (the update lock held shared, tried without waiting; nothing loading; the count the same before and after).
    /// For the debug probe only. Null with the reason when the scene can't be read this frame.
    /// </summary>
    public static List<LiveCollider>? Live(out string? why)
    {
        why = null;
        var module = Module();
        if (module == null)
        {
            why = "no collision scene";
            return null;
        }
        if (module->LoadInProgressCounter > 0)
        {
            why = "the collision round you is still loading";
            return null;
        }
        var gate = &module->UpdateTaskLock;
        if (TryAcquireSRWLockShared(gate) == 0)
        {
            why = "the collision scene is being updated";
            return null;
        }
        var found = new List<LiveCollider>();
        try
        {
            var before = Count(module);
            foreach (var wrapper in module->SceneManager->Scenes)
            {
                var scene = wrapper->Scene;
                if (scene == null) continue;
                foreach (var collider in scene->Colliders)
                {
                    if (found.Count >= MaxLive) break;
                    var type = collider->GetColliderType();
                    Matrix4x4 world;
                    collider->GetWorldTransform(&world);
                    var path = "";
                    if (type == BgCollider.Mesh)
                    {
                        var mesh = (GameMesh*)collider;
                        if (mesh->Loaded && mesh->MemoryData == null && mesh->Resource != null && mesh->Resource->PathString is { Length: > 0 and < 120 } text) path = text;
                    }
                    found.Add(new LiveCollider(type, path, world, collider->VisibilityFlags, collider->NumRefs, collider->ObjectMaterialValue, collider->LayoutObjectId));
                }
            }
            if (Count(module) != before)
            {
                why = "the collision scene changed while it was read";
                return null;
            }
        }
        finally
        {
            ReleaseSRWLockShared(gate);
        }
        return found;
    }

    /// <summary>Whether the game is loading collision, and how many colliders its scenes hold (the probe's series).</summary>
    public static (int Loading, int Colliders, int SceneLoading)? SceneCounts()
    {
        var module = Module();
        if (module == null) return null;
        var gate = &module->UpdateTaskLock;
        if (TryAcquireSRWLockShared(gate) == 0) return null;
        try
        {
            var loading = 0;
            foreach (var wrapper in module->SceneManager->Scenes)
                if (wrapper->Scene != null) loading += wrapper->Scene->NumLoading;
            return (module->LoadInProgressCounter, Count(module), loading);
        }
        finally
        {
            ReleaseSRWLockShared(gate);
        }
    }

    private static int Count(BGCollisionModule* module)
    {
        var count = 0;
        foreach (var wrapper in module->SceneManager->Scenes)
            if (wrapper->Scene != null) count += wrapper->Scene->NumColliders;
        return count;
    }
}
