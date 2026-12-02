using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Group;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Layer;
using Lumina.Excel.Sheets;
using Provenance.Core.Logic.Nav.Maps;
using BgCollider = FFXIVClientStructs.FFXIV.Common.Component.BGCollision.ColliderType;

namespace Provenance.Core.Game.Nav;

/// <summary>
/// A debug probe for the navigation's fourth stage (gates, doors, housing yards): <c>/prov nav probe</c> writes what the
/// game has for the zone to the debug log (the quest-switched groups the <c>ZoneSharedGroup</c> sheet names and their
/// colliders, every door or gate group, and in a housing district the placed yard objects and how they are laid out),
/// and says in the chat what it found. <c>/prov nav probe doors</c> follows the doors near the character for 30 seconds;
/// <c>/prov nav probe yard</c> follows a ward's yard objects as they arrive, for five minutes.
/// </summary>
/// <remarks>
/// Read-only: no state of the game is changed, only fields read and the game's own getters called (on/off, collider,
/// file name). Framework thread; every pointer is looked up afresh each time and none is kept (a series keeps only
/// instance keys). Nothing runs until a command asks. The log holds zone, row and instance numbers and positions,
/// never a name. Background: <c>.scratch/research/nav-stage4/gates.md</c> section 6 and <c>yard-furniture.md</c> section 7.
/// </remarks>
internal sealed unsafe partial class NavProbe : IDisposable
{
    private const string Area = "probe";
    private const int MaxDoors = 60;
    private const int MaxRecords = 10;
    private const string YardPrefix = "bgcommon/hou/outdoor/general/";
    private static readonly TimeSpan DoorWatch = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan DoorEvery = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan YardSeries = TimeSpan.FromMinutes(5);

    private enum Series { None, Doors, Yard }

    private Series series;
    private readonly Stopwatch seriesClock = new();
    private TimeSpan nextSample;
    private readonly List<(uint Key, uint Sub)> watched = new();
    private readonly Dictionary<(uint, uint), string> lastDoor = new();

    /// <summary>The command: <c>probe</c>, <c>probe doors</c>, <c>probe yard</c>, <c>probe stop</c>.</summary>
    public void Command(string what)
    {
        try { Run(what); }
        catch (Exception e)
        {
            Services.Log.Error(e, "Navigation probe failed");
            Services.Chat.PrintError($"[Provenance] The probe failed ({e.GetType().Name}); what it had read is in the debug log.");
            series = Series.None;
        }
    }

    private void Run(string what)
    {
        switch (what)
        {
            case "":
                Services.Chat.Print("[Provenance] " + Snapshot());
                return;
            case "doors":
                StartDoors();
                return;
            case "yard":
                if (HousingManager.Instance() is var hm && (hm == null || hm->OutdoorTerritory == null))
                {
                    Services.Chat.PrintError("[Provenance] Stand in a housing district first (outside, not in a house).");
                    return;
                }
                Begin(Series.Yard);
                Services.Chat.Print("[Provenance] Following the yard objects for five minutes (every second for 90 seconds, then every 5). Walk about 300 yalms through the ward meanwhile. /prov nav probe stop ends it.");
                return;
            case "stop":
                wardCancel?.Cancel();
                Services.Chat.Print(series == Series.None ? "[Provenance] No probe series is running." : "[Provenance] Probe series stopped.");
                End("stopped");
                return;
            default:
                Services.Chat.Print("[Provenance] /prov nav probe — log this zone's gates, doors and yard; /prov nav probe doors — follow the doors near you for 30 s; /prov nav probe yard — follow a ward's yard objects for 5 min; /prov nav probe stop.");
                return;
        }
    }

    /// <summary>Every frame: the series that is running, if any (a bounded time each).</summary>
    public void Tick()
    {
        FinishWardProbe();
        if (series == Series.None) return;
        var now = seriesClock.Elapsed;
        if (series == Series.Doors && now > DoorWatch) { End("done"); return; }
        if (series == Series.Yard && now > YardSeries) { End("done"); return; }
        if (now < nextSample) return;
        if (series == Series.Doors)
        {
            nextSample = now + DoorEvery;
            SampleDoors(now);
        }
        else
        {
            nextSample = now + (now < TimeSpan.FromSeconds(90) ? TimeSpan.FromSeconds(1) : TimeSpan.FromSeconds(5));
            SampleYard(now);
        }
    }

    private void Begin(Series which)
    {
        series = which;
        seriesClock.Restart();
        nextSample = TimeSpan.Zero;
        lastDoor.Clear();
        Log($"series {which} started in zone {Territory()}");
    }

    private void End(string why)
    {
        if (series == Series.None) return;
        Log($"series {series} {why} after {seriesClock.Elapsed.TotalSeconds:0.0} s");
        if (why == "done") Services.Chat.Print($"[Provenance] Probe series ({series}) finished: it is in the debug log.");
        series = Series.None;
        watched.Clear();
    }

    // ---- The snapshot ----

    /// <summary>Logs everything for the zone at once; returns the chat's short summary.</summary>
    private string Snapshot()
    {
        var layout = Active();
        if (layout == null) return "The zone's layout isn't loaded yet; try again in a moment.";
        var territory = ZoneReader.LayoutKey(layout)?.Territory ?? 0;
        var row = Services.Data.GetExcelSheet<TerritoryType>().GetRowOrDefault(territory);
        var me = Services.Objects.LocalPlayer;
        Log($"=== snapshot: zone {territory}, layout territory {layout->TerritoryTypeId}, intended use {row?.TerritoryIntendedUse.RowId ?? 0}, content {layout->CfcId}, filter key {layout->LayerFilterKey:X}, "
            + $"festivals [{string.Join(' ', Festivals(layout))}], housing type {layout->HousingType}, at {(me == null ? "?" : Show(me.Position))}");

        var counts = Counts(layout);
        var groups = Groups(layout);
        var gates = Gates(layout, row, groups);
        var doors = Doors(layout, groups);
        var yard = Yard(layout, row);
        var summary = $"Probe of zone {territory} written to the debug log: {groups.Count} placed groups ({counts}), "
            + $"{gates.Found} of {gates.Listed} quest-switched groups found, {doors} door or gate groups"
            + (yard ?? "") + ".";
        Log("=== end of snapshot");
        return summary;
    }

    private static List<string> Festivals(LayoutManager* layout)
    {
        var list = new List<string>();
        foreach (var f in layout->ActiveFestivals)
            if (f.Id != 0) list.Add($"{f.Id}.{f.Phase}");
        return list;
    }

    /// <summary>A2 and C9: instances by kind, and how many sit inside a prefab (a sub-number).</summary>
    private static string Counts(LayoutManager* layout)
    {
        var parts = new List<string>();
        foreach (var type in new[] { InstanceType.BgPart, InstanceType.CollisionBox, InstanceType.SharedGroup, InstanceType.EventObject, InstanceType.EventNpc, InstanceType.PopRange })
        {
            int all = 0, nested = 0, active = 0;
            foreach (var address in Instances(layout, type))
            {
                var instance = (ILayoutInstance*)address;
                all++;
                if (instance->SubId != 0) nested++;
                if (instance->IsActive) active++;
            }
            Log($"instances {type}: {all}, inside a prefab (sub-number) {nested}, on {active}");
            parts.Add($"{type} {all}");
        }
        return string.Join(", ", parts.Take(2));
    }

    /// <summary>A placed group: its address (valid this frame only), keys and file.</summary>
    private readonly record struct Group(nint Address, ulong MapKey, uint Key, uint Sub, string Path);

    /// <summary>C9 and C10: every placed group, with a histogram of what drives them, and how long reading them takes.</summary>
    private static List<Group> Groups(LayoutManager* layout)
    {
        var list = new List<Group>();
        var kinds = new SortedDictionary<uint, int>();
        int controlled = 0, second = 0;
        var watch = Stopwatch.StartNew();
        var key = InstanceType.SharedGroup;
        if (layout->InstancesByType.TryGetValuePointer(in key, out var inner) && inner != null && inner->Value != null)
        {
            foreach (ref var entry in *inner->Value)
            {
                var group = (SharedGroupLayoutInstance*)entry.Item2.Value;
                if (group == null) continue;
                var instance = (ILayoutInstance*)group;
                list.Add(new Group((nint)group, entry.Item1, instance->Id.InstanceKey, instance->SubId, PrimaryPath(instance)));
                if (group->ActionController1 != null)
                {
                    controlled++;
                    kinds[group->ActionController1->AnimationType] = kinds.GetValueOrDefault(group->ActionController1->AnimationType) + 1;
                }
                if (group->ActionController2 != null) second++;
            }
        }
        var ms = watch.Elapsed.TotalMilliseconds;
        // C10: one pass of the kind a watch list would make (flags of every group), timed apart from the file names.
        watch.Restart();
        ulong mix = 0;
        foreach (var g in list)
        {
            var group = (SharedGroupLayoutInstance*)g.Address;
            mix ^= group->PrefabFlags2 ^ ((ILayoutInstance*)group)->Flags3 ^ group->PlayingTimelineIndex;
        }
        Log($"groups: {list.Count} ({ms:0.00} ms with file names; a flags pass over all {watch.Elapsed.TotalMilliseconds:0.000} ms, mix {mix:X}), "
            + $"with a first controller {controlled}, with a second {second}; controller kinds (AnimationType: count) {string.Join(", ", kinds.Select(k => $"{k.Key}: {k.Value}"))}");
        if (list.Count > 0) Log($"group map key example: map key {list[0].MapKey:X16} = instance key {list[0].Key:X8}, sub-number {list[0].Sub:X8}");
        return list;
    }

    /// <summary>A1, A3, A4: the groups the zone's <c>ZoneSharedGroup</c> row switches, their quests, their colliders.</summary>
    private static (int Listed, int Found) Gates(LayoutManager* layout, TerritoryType? row, List<Group> groups)
    {
        if (row is not { } zone || zone.ZoneSharedGroup.RowId == 0)
        {
            Log("quest-switched groups: the zone has no ZoneSharedGroup row");
            return (0, 0);
        }
        var sheet = Services.Data.GetSubrowExcelSheet<ZoneSharedGroup>();
        if (sheet.GetRowOrDefault(zone.ZoneSharedGroup.RowId) is not { } subrows)
        {
            Log($"quest-switched groups: ZoneSharedGroup row {zone.ZoneSharedGroup.RowId} not found");
            return (0, 0);
        }
        int listed = 0, found = 0;
        foreach (var sub in subrows)
        {
            if (sub.LGBSharedGroup == 0) continue;
            listed++;
            var needs = new List<string>();
            for (var i = 0; i < sub.RequirementRow.Count; i++)
            {
                var quest = sub.RequirementRow[i].RowId;
                if (quest == 0) continue;
                var type = i < sub.RequirementType.Count ? sub.RequirementType[i] : 0;
                var sequence = i < sub.RequirementQuestSequence.Count ? sub.RequirementQuestSequence[i] : 0;
                var state = quest > 65536 && quest < 65536 + 65535
                    ? $"complete {QuestManager.IsQuestComplete(quest)}, accepted {QuestManager.Instance() != null && QuestManager.Instance()->IsQuestAccepted(quest)}, sequence {QuestManager.GetQuestSequence(quest)}"
                    : "not a quest row";
                needs.Add($"[row {quest}, type {type}, sequence {sequence}: {state}]");
            }
            var matches = groups.Where(g => g.Key == sub.LGBSharedGroup).ToList();
            Log($"zsg {zone.ZoneSharedGroup.RowId}.{sub.SubrowId}: group {sub.LGBSharedGroup}, needs {string.Join(' ', needs)}; placed {matches.Count} time(s)");
            if (matches.Count > 0) found++;
            foreach (var g in matches.Take(4)) LogGroup(g, children: true);
        }
        return (listed, found);
    }

    /// <summary>A group in full: its on/off bits, what drives it, and each child's collider state.</summary>
    private static void LogGroup(Group g, bool children)
    {
        var group = (SharedGroupLayoutInstance*)g.Address;
        var instance = (ILayoutInstance*)group;
        var at = instance->GetTransformImpl();
        var controller = group->ActionController1;
        var count = (int)group->Instances.Instances.LongCount;
        Log($"  group {g.Key}.{g.Sub:X} \"{g.Path}\" at {(at == null ? "?" : Show(at->Translation))}: active {instance->IsActive}, wants {instance->WantToBeActive()}, "
            + $"flags3 {instance->Flags3:X2}, prefab flags {group->PrefabFlags1:X}/{group->PrefabFlags2:X} (colliders bit {(group->PrefabFlags2 & 8) != 0}), "
            + $"timeline {group->PlayingTimelineIndex}, controller {(controller == null ? "none" : controller->AnimationType.ToString(CultureInfo.InvariantCulture))}, children {count}");
        if (!children) return;
        var shown = 0;
        foreach (var child in group->Instances.Instances)
        {
            if (child.Value == null || child.Value->Instance == null) continue;
            if (shown++ >= 24) break;
            LogChild(child.Value->Instance, "    ");
        }
    }

    private static void LogChild(ILayoutInstance* child, string indent)
    {
        var type = child->Id.Type;
        var line = $"{indent}child {type} {child->Id.InstanceKey}.{child->SubId:X}: active {child->IsActive}";
        if (type is InstanceType.BgPart or InstanceType.CollisionBox)
        {
            var loaded = child->IsColliderLoaded();
            var on = child->IsColliderActive();
            var collider = child->GetCollider();
            line += $", collider loaded {loaded}, on {on}, present {collider != null}";
            if (collider != null)
                line += $", visibility {collider->VisibilityFlags:X2}, refs {collider->NumRefs}, layer mask {collider->LayerMask:X}, material {collider->ObjectMaterialValue:X}/{collider->ObjectMaterialMask:X}";
            if (type == InstanceType.CollisionBox)
            {
                var box = (CollisionBoxLayoutInstance*)child;
                line += $", box material {(ulong)box->MaterialIdHigh << 32 | box->MaterialIdLow:X}, active by default {(box->FlagsActive & 1) != 0}";
            }
        }
        else if (type == InstanceType.SharedGroup) line += $", nested group \"{PrimaryPath(child)}\"";
        Log(line);
    }

    /// <summary>B6, B7, B8: every group whose file is a door or a gate, with its door state where it has a door's controller.</summary>
    private static int Doors(LayoutManager* layout, List<Group> groups)
    {
        var boxes = new HashSet<nint>(Instances(layout, InstanceType.CollisionBox));
        var parts = new HashSet<nint>(Instances(layout, InstanceType.BgPart));
        var me = Services.Objects.LocalPlayer?.Position;
        var doors = groups.Where(g => IsDoor(g.Path)).ToList();
        if (me is { } here)
            doors.Sort((a, b) => Distance(a, here).CompareTo(Distance(b, here)));
        Log($"door or gate groups: {doors.Count} (nearest {Math.Min(doors.Count, MaxDoors)} below; known boxes {boxes.Count}, parts {parts.Count})");
        foreach (var g in doors.Take(MaxDoors))
        {
            LogGroup(g, children: false);
            Log("    " + DoorState(g, boxes, parts));
        }
        return doors.Count;
    }

    private static float Distance(Group g, Vector3 to)
    {
        var at = ((ILayoutInstance*)g.Address)->GetTransformImpl();
        return at == null ? float.MaxValue : Vector3.Distance(at->Translation, to);
    }

    private static bool IsDoor(string path)
    {
        var file = path[(path.LastIndexOf('/') + 1)..];
        return file.Contains("door", StringComparison.Ordinal) || file.Contains("_dor", StringComparison.Ordinal)
            || file.Contains("gate", StringComparison.Ordinal) || file.Contains("_gat", StringComparison.Ordinal);
    }

    /// <summary>
    /// The door controller's fields. Its type has no marker ClientStructs names, so the state and type are shown raw,
    /// and the pointers it holds are followed only when they are an instance the layout lists (no guessed pointer is read).
    /// </summary>
    private static string DoorState(Group g, HashSet<nint> boxes, HashSet<nint> parts)
    {
        var group = (SharedGroupLayoutInstance*)g.Address;
        if (group->ActionController1 == null) return "no controller";
        var door = (SGDoorActionController*)group->ActionController1;
        var line = $"controller {door->AnimationType}: state {(int)door->State}, door type {door->DoorType}";
        // Not a door's controller (a gate moved by a timeline, a lift): the rest of the fields mean nothing.
        if ((int)door->State is < 0 or > 3 || door->DoorType is < 0 or > 8) return line + " (not a door's controller: nothing more read)";
        var own = new HashSet<nint>();
        foreach (var child in group->Instances.Instances)
            if (child.Value != null && child.Value->Instance != null) own.Add((nint)child.Value->Instance);
        var box = (nint)door->Collision;
        if (box != 0 && (boxes.Contains(box) || own.Contains(box)))
        {
            var instance = (ILayoutInstance*)box;
            line += $", its box: listed {boxes.Contains(box)}, active {instance->IsActive}, collider on {instance->IsColliderActive()}, loaded {instance->IsColliderLoaded()}";
        }
        else line += box == 0 ? ", no box" : ", box not a listed instance (not followed)";
        line += $", range {(door->Range == null ? "none" : "set")}";
        var leaves = new List<string>();
        foreach (var leaf in door->DoorObjects)
        {
            var address = (nint)leaf.Value;
            if (address == 0) continue;
            if (!parts.Contains(address) && !own.Contains(address))
            {
                leaves.Add("not a listed part");
                continue;
            }
            var part = (BgPartsLayoutInstance*)address;
            var at = ((ILayoutInstance*)part)->GetTransformImpl();
            leaves.Add($"{(part->Collider != null ? "with" : "no")} collider, loaded {((ILayoutInstance*)part)->IsColliderLoaded()}, at {(at == null ? "?" : Show(at->Translation))}");
        }
        return line + $", leaves [{string.Join("; ", leaves)}]";
    }

    /// <summary>Yard probes 1, 3, 4, 6, 7, 8 in a housing district; null elsewhere.</summary>
    private string? Yard(LayoutManager* layout, TerritoryType? row)
    {
        var hm = HousingManager.Instance();
        if (hm == null) return null;
        HousingFurnitureManager* furniture = null;
        string where;
        if (hm->OutdoorTerritory != null)
        {
            furniture = &hm->OutdoorTerritory->FurnitureManager;
            where = "outdoors";
        }
        else if (hm->IndoorTerritory != null)
        {
            furniture = &hm->IndoorTerritory->FurnitureManager;
            where = "indoors";
        }
        else return null;
        var territory = hm->CurrentTerritory;
        Log($"housing {where}: outside {hm->IsOutside()}, inside {hm->IsInside()}, territory kind {(territory == null ? "?" : territory->GetTerritoryType().ToString())}, "
            + $"loaded {(territory != null && territory->IsLoaded())}, ward {hm->GetCurrentWard()}, division {hm->GetCurrentDivision()}, "
            + $"layout data pending {layout->HousingLayoutDataUpdatePending}, area updated {layout->OutdoorAreaDataUpdated}");

        // 1 and 7: the list, its first entries raw, and the objects they name.
        if (territory == null || !territory->IsLoaded() || Records(furniture) is not { } records)
        {
            Log("housing list still loading; no precision or tile comparison this time");
            return $"; housing {where}: the furniture list is still loading";
        }
        Log($"objects: list {records.Count}, object count {furniture->ObjectManager.ObjectArray.ObjectCount}, last update {furniture->LastUpdate}");
        var objects = furniture->ObjectManager.ObjectArray.Objects;
        foreach (var r in records.Take(MaxRecords))
        {
            var line = $"  record id {r.Id:X} (sheet {r.Id >> 16}, row {r.Id}), at {Show(r.At)} bits {Bits(r.At.X)} {Bits(r.At.Y)} {Bits(r.At.Z)}, "
                + $"rotation {r.Rotation:0.0000} bits {Bits(r.Rotation)}, index {r.Index}, stain {r.Stain}";
            if (r.Index >= 0 && r.Index < objects.Length && objects[r.Index].Value is var o && o != null)
            {
                var ho = (HousingObject*)o;
                var group = o->SharedGroupLayoutInstance;
                line += $"; object kind {ho->HousingObjectId.Type}, entry {ho->HousingObjectId.EntryId}, furniture index {ho->HousingFurnitureIndex}, layout id {o->LayoutId}, "
                    + $"at {Show(o->Position)}, rotation {o->Rotation:0.0000}, scale {o->Scale:0.###}, group {(group == null ? "none" : "set")}";
                if (group != null)
                    line += $" (active {((ILayoutInstance*)group)->IsActive}, prefab flags {group->PrefabFlags1:X}/{group->PrefabFlags2:X}, \"{PrimaryPath((ILayoutInstance*)group)}\", "
                        + $"children {group->Instances.Instances.LongCount}, key {((ILayoutInstance*)group)->Id.InstanceKey}.{((ILayoutInstance*)group)->SubId:X})";
            }
            else line += "; no object at that index";
            Log(line);
        }

        // 8: the cost of a hash over the list and of a whole zone read.
        var watch = Stopwatch.StartNew();
        var key = ZoneReader.LayoutKey(layout);
        var visit = new YardVisit(key?.Territory ?? 0, hm->GetCurrentWard(), hm->GetCurrentDivision());
        var placed = records.Select(r => new YardRecord(r.Id, r.At, r.Rotation)).ToArray();
        var hash = YardSnapshot.Fingerprint(visit, placed);
        var hashMs = watch.Elapsed.TotalMilliseconds;
        watch.Restart();
        var read = row is { } zone && key is { } current && current.Territory == zone.RowId
            ? ZoneReader.Read(current, zone.Bg.ExtractText(), flight: false, saved: false, out _) : null;
        Log($"cost: hashing the list {hashMs:0.000} ms (hash {hash:X}), a whole zone read {watch.Elapsed.TotalMilliseconds:0.0} ms ({read?.Pieces.Count ?? 0} pieces)");
        if (row?.TerritoryIntendedUse.RowId == 13 && read != null && hm->OutdoorTerritory != null && territory != null && territory->IsLoaded())
            StartWardProbe(visit, Services.Objects.LocalPlayer?.CurrentWorld.RowId ?? 0, placed, read);

        // 3: whether the objects' groups are listed with the layout.
        int groups = 0, yardGroups = 0, yardParts = 0, dynaParts = 0, dynaPartsOn = 0;
        var paths = new Dictionary<uint, string?>();
        foreach (var address in Instances(layout, InstanceType.SharedGroup))
        {
            groups++;
            if (PrimaryPath((ILayoutInstance*)address).StartsWith(YardPrefix, StringComparison.Ordinal)) yardGroups++;
        }
        foreach (var address in Instances(layout, InstanceType.BgPart))
        {
            var part = (BgPartsLayoutInstance*)address;
            var path = PathOf(layout, part->CollisionMeshPathCrc, paths) ?? "";
            if (path.StartsWith(YardPrefix, StringComparison.Ordinal)) yardParts++;
            if (path.Contains("/hou/dyna/", StringComparison.Ordinal))
            {
                dynaParts++;
                if (((ILayoutInstance*)part)->IsActive) dynaPartsOn++;
            }
        }
        Log($"layout lists: {groups} groups, {yardGroups} of them yard objects' ({YardPrefix}); parts with a yard collision file {yardParts}; "
            + $"parts of plot exteriors (/hou/dyna/) {dynaParts}, on {dynaPartsOn}");

        // 4: the loaded scene against the list.
        var live = ZoneReader.Live(out var why);
        int matched = 0;
        if (live == null) Log($"scene: not read ({why})");
        else
        {
            var prefixes = new SortedDictionary<string, int>(StringComparer.Ordinal);
            foreach (var c in live)
            {
                var kind = c.Type != BgCollider.Mesh ? $"shape {c.Type}" : c.Path.Length == 0 ? "mesh without file" : Prefix(c.Path);
                prefixes[kind] = prefixes.GetValueOrDefault(kind) + 1;
            }
            Log($"scene: {live.Count} colliders; by kind or path: {string.Join(", ", prefixes.Select(p => $"{p.Key} {p.Value}"))}");
            foreach (var r in records)
            {
                var hit = live.Where(c => c.Path.StartsWith(YardPrefix, StringComparison.Ordinal) && Vector3.Distance(c.World.Translation, r.At) < 0.05f).ToList();
                if (hit.Count == 0) continue;
                matched++;
                if (matched > MaxRecords) continue;
                var c = hit[0];
                var yaw = MathF.Atan2(c.World.M13, c.World.M11);
                Log($"  record {r.Id:X} at {Show(r.At)}: collider \"{c.Path}\", visibility {c.Visibility:X2}, refs {c.Refs}, material {c.Material:X}, layout id {c.LayoutObjectId:X}, "
                    + $"yaw from its matrix {yaw:0.0000} against the record's {r.Rotation:0.0000}, scale {new Vector3(c.World.M11, c.World.M12, c.World.M13).Length():0.###}");
            }
            Log($"scene: {matched} of {records.Count} records have a yard collider within 0.05 yalm");
        }

        // 6: the plots' fixtures and states.
        if (hm->OutdoorTerritory != null && layout->OutdoorAreaData != null)
        {
            var plots = hm->OutdoorTerritory->Plots;
            var data = layout->OutdoorAreaData->Plots;
            for (var i = 0; i < Math.Min(plots.Length, data.Length); i++)
            {
                var fixtures = new List<string>();
                foreach (var f in data[i].Fixture) fixtures.Add(f.FixtureId.ToString(CultureInfo.InvariantCulture));
                Log($"  plot {i + 1}: state {plots[i].State}, size {plots[i].Size}, fixtures [{string.Join(' ', fixtures)}], entrance {Show(data[i].EntrancePosition)}");
            }
        }
        return $"; housing {where}: {records.Count} placed objects, {yardGroups} of their groups in the layout, {matched} matched in the loaded collision";
    }

    private readonly record struct Record(uint Id, Vector3 At, float Rotation, int Index, byte Stain);

    private static List<Record>? Records(HousingFurnitureManager* furniture)
    {
        var count = furniture->FurnitureVector.LongCount;
        if (count < 0 || count > furniture->FurnitureMemory.Length) return null;
        var list = new List<Record>((int)count);
        for (var i = 0; i < count; i++)
        {
            var f = furniture->FurnitureVector[i].Value;
            if (f == null || f->Id == 0) return null;
            Vector3 position = f->Position;
            if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z) || !float.IsFinite(f->Rotation))
                return null;
            list.Add(new Record(f->Id, position, f->Rotation, f->Index, f->Stain));
        }
        return list;
    }

    // ---- Series ----

    private void StartDoors()
    {
        var layout = Active();
        if (layout == null || Services.Objects.LocalPlayer is not { } me)
        {
            Services.Chat.PrintError("[Provenance] The zone isn't loaded yet.");
            return;
        }
        var near = Groups(layout).Where(g => IsDoor(g.Path) && Distance(g, me.Position) < 15f).OrderBy(g => Distance(g, me.Position)).Take(6).ToList();
        if (near.Count == 0)
        {
            Services.Chat.PrintError("[Provenance] No door or gate group within 15 yalms: stand next to one first.");
            return;
        }
        Begin(Series.Doors);
        foreach (var g in near)
        {
            watched.Add((g.Key, g.Sub));
            LogGroup(g, children: true);
        }
        Services.Chat.Print($"[Provenance] Following {near.Count} door(s) for 30 seconds: walk up to the door, through it, and away again.");
    }

    private void SampleDoors(TimeSpan now)
    {
        var layout = Active();
        if (layout == null) return;
        var boxes = new HashSet<nint>(Instances(layout, InstanceType.CollisionBox));
        var parts = new HashSet<nint>(Instances(layout, InstanceType.BgPart));
        var me = Services.Objects.LocalPlayer?.Position;
        foreach (var g in QuietGroups(layout))
        {
            if (!watched.Contains((g.Key, g.Sub))) continue;
            var state = DoorState(g, boxes, parts);
            if (lastDoor.TryGetValue((g.Key, g.Sub), out var was) && was == state) continue;
            lastDoor[(g.Key, g.Sub)] = state;
            Log($"{now.TotalSeconds:0.0} s door {g.Key}.{g.Sub:X} ({(me is { } here ? Distance(g, here).ToString("0.0", CultureInfo.InvariantCulture) : "?")} yalms away): {state}");
        }
    }

    /// <summary>The groups without the log lines (a series reads them often).</summary>
    private static List<Group> QuietGroups(LayoutManager* layout)
    {
        var list = new List<Group>();
        foreach (var address in Instances(layout, InstanceType.SharedGroup))
        {
            var instance = (ILayoutInstance*)address;
            list.Add(new Group(address, 0, instance->Id.InstanceKey, instance->SubId, PrimaryPath(instance)));
        }
        return list;
    }

    private static void SampleYard(TimeSpan now)
    {
        var hm = HousingManager.Instance();
        if (hm == null || hm->OutdoorTerritory == null)
        {
            Log($"{now.TotalSeconds:0} s yard: not in a housing district");
            return;
        }
        var layout = Active();
        var furniture = &hm->OutdoorTerritory->FurnitureManager;
        if (!hm->OutdoorTerritory->IsLoaded() || Records(furniture) is not { } records)
        {
            Log($"{now.TotalSeconds:0} s yard: furniture list still loading");
            return;
        }
        var objects = furniture->ObjectManager.ObjectArray.Objects;
        var present = 0;
        foreach (var o in objects)
            if (o.Value != null) present++;
        var me = Services.Objects.LocalPlayer?.Position;
        var near = me is { } here && records.Count > 0 ? records.Min(r => Vector3.Distance(r.At, here)) : float.NaN;
        var far = me is { } there && records.Count > 0 ? records.Max(r => Vector3.Distance(r.At, there)) : float.NaN;
        var scene = ZoneReader.SceneCounts();
        Log($"{now.TotalSeconds:0} s yard: list {records.Count}, objects {present}, last update {furniture->LastUpdate}, "
            + $"layout data pending {(layout != null && layout->HousingLayoutDataUpdatePending)}, area updated {(layout != null && layout->OutdoorAreaDataUpdated)}, "
            + $"loaded {hm->CurrentTerritory != null && hm->CurrentTerritory->IsLoaded()}, collision loading {scene?.Loading.ToString(CultureInfo.InvariantCulture) ?? "?"}, "
            + $"scene loading {scene?.SceneLoading.ToString(CultureInfo.InvariantCulture) ?? "?"}, colliders {scene?.Colliders.ToString(CultureInfo.InvariantCulture) ?? "?"}, "
            + $"nearest object {near:0.0} y, farthest {far:0.0} y, at {(me is { } p ? Show(p) : "?")}");
    }

    // ---- Shared ----

    private static LayoutManager* Active()
    {
        var world = LayoutWorld.Instance();
        if (world == null || world->ActiveLayout == null || world->ActiveLayout->InitState != 7) return null;
        return world->ActiveLayout;
    }

    private static uint Territory() => ZoneReader.LayoutKey(Active())?.Territory ?? 0;

    private static List<nint> Instances(LayoutManager* layout, InstanceType type)
    {
        var found = new List<nint>();
        var key = type;
        if (!layout->InstancesByType.TryGetValuePointer(in key, out var inner) || inner == null || inner->Value == null) return found;
        foreach (ref var entry in *inner->Value)
        {
            if (entry.Item2.Value != null) found.Add((nint)entry.Item2.Value);
            if (found.Count >= 400_000) break;
        }
        return found;
    }

    private static string PrimaryPath(ILayoutInstance* instance)
    {
        var path = instance->GetPrimaryPath();
        return path.HasValue ? path.ToString() ?? "" : "";
    }

    private static string? PathOf(LayoutManager* layout, uint crc, Dictionary<uint, string?> known)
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

    /// <summary>A file's kind for the histogram: its first three folders, or the housing kinds by name.</summary>
    private static string Prefix(string path)
    {
        if (path.StartsWith(YardPrefix, StringComparison.Ordinal)) return "yard objects";
        if (path.StartsWith("bgcommon/hou/indoor/", StringComparison.Ordinal)) return "indoor furniture";
        if (path.StartsWith("bgcommon/hou/dyna/", StringComparison.Ordinal)) return "plot doors and windows (bgcommon/hou/dyna)";
        if (path.Contains("/hou/dyna/", StringComparison.Ordinal)) return "plot exteriors (bg/.../hou/dyna)";
        var parts = path.Split('/');
        return string.Join('/', parts.Take(Math.Min(3, parts.Length - 1)));
    }

    private static string Show(Vector3 v) => string.Create(CultureInfo.InvariantCulture, $"({v.X:0.00}, {v.Y:0.00}, {v.Z:0.00})");

    private static string Bits(float f) => BitConverter.SingleToUInt32Bits(f).ToString("X8", CultureInfo.InvariantCulture);

    private static void Log(string text) => DebugLog.Write(Area, text);
}
