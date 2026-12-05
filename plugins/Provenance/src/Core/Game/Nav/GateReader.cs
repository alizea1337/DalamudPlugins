using System;
using System.Collections.Generic;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Group;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Layer;
using Lumina.Excel.Sheets;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Maps;
using LayoutCollider = FFXIVClientStructs.FFXIV.Client.LayoutEngine.Layer.ColliderType;

namespace Provenance.Core.Game.Nav;

/// <summary>Reads the ownership of quest barriers and automatic doors during a layout read, on the framework thread.</summary>
internal sealed unsafe class GateReader
{
    private readonly record struct DoorEntry(PlotGateSource Group, GroundLink Link);
    private sealed record Visit(MapLayoutKey Key, HashSet<ulong> DoorBoxes, HashSet<ulong> DoorLeaves, Dictionary<uint, DoorEntry> Doors, LoadingPlotGates Loading);

    // Only native keys and plain values live between framework ticks.
    private static Visit? visit;
    private readonly MapLayoutKey key;
    private readonly bool ward;
    private readonly HashSet<uint> quests = new();
    private readonly HashSet<ulong> activeDoorBoxes = new(), activeDoorLeaves = new();
    private readonly Dictionary<uint, DoorEntry> doors = new();
    private readonly HashSet<uint> ambiguous = new();
    private readonly LoadingPlotGates loading = new();
    // Addresses below belong to this single synchronous read; none is published.
    private readonly HashSet<nint> boxes = new();
    private readonly Dictionary<nint, Matrix4x4?> leaves = new();
    private readonly HashSet<nint> listedGroups = new();
    public HashSet<ulong> QuestPieces { get; } = new();
    public HashSet<ulong> LiveDoorObjects { get; } = new();
    public List<LayoutPiece> ClosedPlots { get; } = new();
    public List<PlotGateSource> Unresolved { get; } = new();

    public GateReader(MapLayoutKey key)
    {
        this.key = key;
        var row = Services.Data.GetExcelSheet<TerritoryType>().GetRowOrDefault(key.Territory);
        if (row is not { } zone) return;
        ward = zone.TerritoryIntendedUse.RowId == 13;
        if (zone.ZoneSharedGroup.RowId == 0
            || Services.Data.GetSubrowExcelSheet<ZoneSharedGroup>().GetRowOrDefault(zone.ZoneSharedGroup.RowId) is not { } subrows) return;
        foreach (var sub in subrows)
            for (var i = 0; i < sub.RequirementRow.Count && i < sub.RequirementType.Count; i++)
                if (sub.RequirementRow[i].RowId is > 65536 and < 131071 && sub.RequirementType[i] is 1 or 2 or 3)
                {
                    quests.Add(sub.LGBSharedGroup);
                    break;
                }
    }

    public bool IsDoorBox(nint address) => boxes.Contains(address);
    public bool TryLeaf(nint address, out Matrix4x4? rest) => leaves.TryGetValue(address, out rest);
    public static bool IsWatchedDoorBox(MapLayoutKey key, ulong mapKey)
        => visit is { } seen && seen.Key == key && seen.DoorBoxes.Contains(mapKey);
    public static bool IsWatchedDoorLeaf(MapLayoutKey key, ulong mapKey)
        => visit is { } seen && seen.Key == key && seen.DoorLeaves.Contains(mapKey);

    public IReadOnlyList<GroundLink> Publish(LoadingPlotGates? tracking, TimeSpan now)
    {
        if (tracking != null)
        {
            tracking.Refresh(loading, now);
            visit = new Visit(key, activeDoorBoxes, activeDoorLeaves, doors, tracking);
        }
        var links = new List<GroundLink>(doors.Count);
        foreach (var entry in doors.Values) links.Add(entry.Link);
        links.Sort((a, b) => a.Id.CompareTo(b.Id));
        return links;
    }

    /// <summary>Returns null while this exact placement or its controller is unavailable.</summary>
    public static bool? IsOpen(uint id)
    {
        var world = LayoutWorld.Instance();
        if (visit is not { } seen || !seen.Doors.TryGetValue(id, out var entry) || world == null
            || ZoneReader.LayoutKey(world->ActiveLayout) != seen.Key) return null;
        var layout = entry.Group.Global ? world->GlobalLayout : world->ActiveLayout;
        var group = FindGroup(layout, entry.Group.MapKey);
        if (group == null) return null;
        var door = Controller(group);
        return door == null || (uint)door->State > 3 ? null : door->State == SGDoorActionController.DoorState.Open;
    }

    public static void Leave() => visit = null;

    /// <summary>After a collider-watch pass, recheck a bounded number of partially loaded plots by their fixed group keys.</summary>
    public static bool PlotBecameReady(MapLayoutKey key, TimeSpan now, Vector3 position)
    {
        if (visit is not { } seen || seen.Key != key || seen.Loading.Empty) return false;
        var world = LayoutWorld.Instance();
        if (world == null || ZoneReader.LayoutKey(world->ActiveLayout) != key) return false;
        var active = new DoorMembers();
        var global = new DoorMembers();
        return seen.Loading.AnyReady(source =>
        {
            var layout = source.Global ? world->GlobalLayout : world->ActiveLayout;
            var group = FindGroup(layout, source.MapKey);
            if (group == null) return false;
            var door = Controller(group);
            return door != null && DescribeDoor(layout, group, door, source, source.Global ? global : active, new(), null).Crossing.HasValue;
        }, now, position, source => DebugLog.Write("map", $"zone {key.Territory}: plot gate {source.MapKey} stayed closed; checking again on approach"));
    }

    // A settled table can prove removal or replacement. Missing tables and half-loaded rows cannot.
    private static GateLookup Identify(LayoutManager* layout, PlotGateSource source, out SharedGroupLayoutInstance* group, out string? path)
    {
        group = null;
        path = null;
        var type = InstanceType.SharedGroup;
        if (!ZoneReader.Settled(layout) || !layout->InstancesByType.TryGetValuePointer(in type, out var groups)
            || groups == null || groups->Value == null || groups->Value->WithOps.Tree.Head == null)
            return source.Identify(false, null, null);
        var key = source.MapKey;
        if (!groups->Value->TryGetValuePointer(in key, out var entry)) return source.Identify(true, null, null);
        if (entry == null || entry->Value == null) return GateLookup.Unreadable;
        var instance = entry->Value;
        if (!instance->IsActive) return source.Identify(true, false, null);
        var asset = instance->GetPrimaryPath();
        path = asset.HasValue ? asset.ToString() : null;
        group = (SharedGroupLayoutInstance*)instance;
        return source.Identify(true, true, path);
    }

    public bool SourcesReadable(LayoutWorld* world, IReadOnlyList<PlotGateSource> sources)
    {
        foreach (var source in sources)
        {
            var layout = source.Global ? world->GlobalLayout : world->ActiveLayout;
            if (Identify(layout, source, out var group, out var path) == GateLookup.Unreadable) return false;
            // A replacement can have its own path before its door controller arrives. Keep its identity
            // in the validation result even though the full door walk cannot describe it yet.
            if (group != null && path != null && LayoutGates.IsPlot(path) && Controller(group) == null)
                Unresolved.Add(source with { Path = path });
        }
        return true;
    }

    public static GateLookup ProbePlacement(MapLayoutKey key, PlotGateSource source, Dictionary<PlotGateSource, ulong> boxCursors)
    {
        var world = LayoutWorld.Instance();
        if (world == null || ZoneReader.LayoutKey(world->ActiveLayout) != key) return GateLookup.Unreadable;
        var layout = source.Global ? world->GlobalLayout : world->ActiveLayout;
        var identity = Identify(layout, source, out var group, out _);
        if (identity != GateLookup.Unplaced) return identity;
        var controller = Controller(group);
        if (controller == null) return GateLookup.Unreadable;
        var transform = ((ILayoutInstance*)group)->GetTransformImpl();
        Matrix4x4? groupWorld = transform != null ? transform->Compose() : null;
        var id = LayoutGates.DoorId(source.MapKey);
        if (LayoutGates.PlanPlotDoor(source.Path, id, 1, 0, default, groupWorld).Block.HasValue) return GateLookup.Placed;
        var box = controller->Collision;
        if (box == null) return GateLookup.Unplaced;
        boxCursors.TryGetValue(source, out var cursor);
        var member = ProbeBoxMember(layout, group, (ILayoutInstance*)box, ref cursor);
        boxCursors[source] = cursor;
        if (!member) return GateLookup.Unplaced;
        var threshold = box->Type == LayoutCollider.Box ? box->Transform.Compose() : default;
        return LayoutGates.PlanPlotDoor(source.Path, id, 1, 0, threshold, groupWorld).Block.HasValue
            ? GateLookup.Placed : GateLookup.Unplaced;
    }

    // Most thresholds are group children. For layout-owned boxes, resume a small key-ordered scan each probe.
    // Only the integer key survives the tick. Dereference the controller's pointer only after proving membership.
    private static bool ProbeBoxMember(LayoutManager* layout, SharedGroupLayoutInstance* group, ILayoutInstance* expected, ref ulong cursor)
    {
        if (InGroup(group, expected, InstanceType.CollisionBox)) return true;
        var type = InstanceType.CollisionBox;
        if (!layout->InstancesByType.TryGetValuePointer(in type, out var boxes) || boxes == null || boxes->Value == null)
            return false;
        ref var tree = ref boxes->Value->WithOps.Tree;
        if (tree.Head == null) return false;
        var node = tree.FindLowerBound(in cursor).Bound;
        for (int i = 0; i < 128 && node != null && !node->_Isnil; i++, node = node->Next())
        {
            if (node->_Myval.Item2.Value != expected) continue;
            cursor = node->_Myval.Item1;
            return true;
        }
        cursor = node == null || node->_Isnil ? 0 : node->_Myval.Item1;
        return false;
    }

    private static SharedGroupLayoutInstance* FindGroup(LayoutManager* layout, ulong key)
    {
        var type = InstanceType.SharedGroup;
        if (layout == null || layout->InitState != 7 || !layout->InstancesByType.TryGetValuePointer(in type, out var groups)
            || groups == null || groups->Value == null || !groups->Value->TryGetValuePointer(in key, out var value)
            || value == null || value->Value == null || !value->Value->IsActive) return null;
        return (SharedGroupLayoutInstance*)value->Value;
    }

    public void Read(LayoutManager* layout, bool global, Dictionary<uint, string?> paths)
    {
        var type = InstanceType.SharedGroup;
        if (!layout->InstancesByType.TryGetValuePointer(in type, out var groups) || groups == null || groups->Value == null) return;
        var count = 0;
        var members = new DoorMembers();
        foreach (ref var raw in *groups->Value)
        {
            if (++count > 400_000) break;
            var instance = raw.Item2.Value;
            if (instance == null || !listedGroups.Add((nint)instance)) continue;
            var group = (SharedGroupLayoutInstance*)instance;
            var controller = Controller(group);
            var quest = quests.Contains(instance->Id.InstanceKey);
            if (controller == null && !quest) continue;
            var asset = quest || ward ? instance->GetPrimaryPath() : default;
            var path = asset.HasValue ? asset.ToString() ?? "" : "";
            var filename = path.AsSpan(path.LastIndexOf('/') + 1);
            var barrier = quest && (filename.Contains("_gat", StringComparison.OrdinalIgnoreCase)
                || filename.Contains("_dor", StringComparison.OrdinalIgnoreCase) || filename.Contains("_door", StringComparison.OrdinalIgnoreCase)
                || filename.Contains("_rub", StringComparison.OrdinalIgnoreCase));
            if (barrier) QuestChildren(group);
            if (controller == null) continue;
            var source = new PlotGateSource(global, raw.Item1, ward ? path : "");
            var result = DescribeDoor(layout, group, controller, source, members, paths, this);
            loading.Watch(source, result);
            if (result.Unresolved) Unresolved.Add(source);
            if (result.Block is { } block)
                ClosedPlots.Add(new(PieceShape.Box, "", block, 0, ulong.MaxValue, ColliderOrigin.Part, ZoneReader.Key(instance)));
            if (result.Crossing is { } crossing) AddCrossing(source, crossing);
        }
    }

    private void QuestChildren(SharedGroupLayoutInstance* group)
    {
        var count = 0;
        foreach (var node in group->Instances.Instances)
        {
            if (++count > 4096) break;
            if (node.Value == null) continue;
            var child = node.Value->Instance;
            if (child != null && child->Id.Type is InstanceType.CollisionBox or InstanceType.BgPart)
                QuestPieces.Add(ZoneReader.Key(child));
        }
    }

    // Only follow controller references that the game's child list confirms are objects of the expected kind.
    private sealed class DoorMembers
    {
        public HashSet<nint>? Boxes;
        public HashSet<nint>? Parts;
    }

    private static LayoutGates.PlotPlacement DescribeDoor(LayoutManager* layout, SharedGroupLayoutInstance* group, SGDoorActionController* door,
        PlotGateSource source, DoorMembers members, Dictionary<uint, string?> paths, GateReader? capture)
    {
        var rawBox = (ILayoutInstance*)door->Collision;
        var isBox = Listed(layout, group, rawBox, InstanceType.CollisionBox, ref members.Boxes);
        var threshold = default(Matrix4x4);
        if (isBox)
        {
            if (capture != null)
            {
                capture.boxes.Add((nint)rawBox);
                if (!source.Global) capture.activeDoorBoxes.Add((ulong)rawBox->Id.InstanceKey << 32 | rawBox->SubId);
                capture.RememberLive(rawBox);
            }
            if (door->Collision->Type == LayoutCollider.Box) threshold = door->Collision->Transform.Compose();
        }
        var groupInstance = (ILayoutInstance*)group;
        var id = LayoutGates.DoorId(source.MapKey);
        var plot = groupInstance->IsActive && LayoutGates.IsPlot(source.Path);
        var placement = plot ? groupInstance->GetTransformImpl() : null;
        Matrix4x4? groupWorld = placement != null ? placement->Compose() : null;
        Span<nint> distinct = stackalloc nint[4];
        int total = 0, declared = 0, placed = 0;
        for (var i = 0; i < door->DoorObjects.Length; i++)
        {
            var leaf = door->DoorObjects[i].Value;
            var part = (ILayoutInstance*)leaf;
            if (!Listed(layout, group, part, InstanceType.BgPart, ref members.Parts) || distinct[..total].Contains((nint)leaf)) continue;
            distinct[total++] = (nint)leaf;
            Matrix4x4? rest = null;
            if (plot && (leaf->CollisionMeshPathCrc != 0 || leaf->AnalyticShapeDataCrc != 0 || part->GetCollider() != null))
            {
                declared++;
                var realMesh = ZoneReader.PathOf(layout, leaf->CollisionMeshPathCrc, paths) is { } file && Services.Data.FileExists(file);
                if (groupWorld is { } fixedPlacement && (realMesh || leaf->AnalyticShapeDataCrc != 0 && part->IsColliderLoaded()))
                {
                    rest = LayoutGates.LeafAtThreshold(door->BaseTransforms[i].Compose(), fixedPlacement, threshold);
                    if (rest.HasValue) placed++;
                }
            }
            if (capture != null)
            {
                if (!source.Global) capture.activeDoorLeaves.Add((ulong)part->Id.InstanceKey << 32 | part->SubId);
                capture.RememberLive(part);
                capture.leaves[(nint)leaf] = rest;
            }
        }
        return plot ? LayoutGates.PlanPlotDoor(source.Path, id, declared, placed, threshold, groupWorld) : default;
    }

    private void AddCrossing(PlotGateSource location, GroundLink crossing)
    {
        var id = crossing.Id;
        if (ambiguous.Contains(id)) return;
        if (!doors.TryGetValue(id, out var other)) doors.Add(id, new DoorEntry(location, crossing));
        else if (other.Group != location)
        {
            // Ambiguous paths must never observe a neighbouring gate's controller.
            doors.Remove(id);
            ambiguous.Add(id);
        }
    }

    private void RememberLive(ILayoutInstance* instance)
    {
        var collider = instance->GetCollider();
        if (collider != null && collider->LayoutObjectId != 0) LiveDoorObjects.Add(collider->LayoutObjectId);
    }

    private static bool Listed(LayoutManager* layout, SharedGroupLayoutInstance* group, ILayoutInstance* expected, InstanceType type, ref HashSet<nint>? listed)
    {
        if (expected == null) return false;
        if (InGroup(group, expected, type)) return true;
        listed ??= new HashSet<nint>(ZoneReader.Instances(layout, type));
        return listed.Contains((nint)expected);
    }

    private static bool InGroup(SharedGroupLayoutInstance* group, ILayoutInstance* expected, InstanceType type)
    {
        var count = 0;
        foreach (var node in group->Instances.Instances)
        {
            if (++count > 4096) break;
            if (node.Value != null && node.Value->Instance == expected) return expected->Id.Type == type;
        }
        return false;
    }

    private static SGDoorActionController* Controller(SharedGroupLayoutInstance* group)
    {
        var control = group->ActionController1;
        if (control != null && control->Owner == group && control->AnimationType is >= 1 and <= 3) return (SGDoorActionController*)control;
        control = group->ActionController2;
        return control != null && control->Owner == group && control->AnimationType is >= 1 and <= 3 ? (SGDoorActionController*)control : null;
    }
}
