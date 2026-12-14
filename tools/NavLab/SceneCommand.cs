using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Provenance.Core.Logic.Nav;

namespace NavLab;

/// <summary>Loads a zone (or all of them) and reports what is in it.</summary>
public sealed class SceneCommand : ICommand
{
    public string Name => "scene";

    public string Help => "scene <territory|all> [--festivals] [--conditional] [--all-variants] [--eobjs] [--stage KEY]\n"
        + "Loads the zone from the game's files and prints what it holds: placements by origin, meshes, triangles,\n"
        + "bounds, load time, memory, and how many triangles carry each kind of surface and each raw material.\n"
        + "--festivals adds seasonal layers. --conditional includes colliders the game switches on and off.\n"
        + "--all-variants loads every variant at once. --stage selects a territory variant or adds a stage\n"
        + "to the territory's base layout. Run navlab layout to list the keys. --eobjs adds the collision of\n"
        + "event objects' prefabs (in 98 zones only 3 colliders, all switched off: their props have none).";

    public int Run(string[] args, Bench bench)
    {
        if (args.Length == 0) throw new BenchException("scene <territory|all> [--festivals] [--conditional] [--all-variants] [--eobjs] [--stage KEY]");
        var options = Options(args);
        return args[0] == "all" ? All(bench, options) : One(bench, bench.Need(args[0]), options);
    }

    /// <summary>The loader's switches as the commands spell them.</summary>
    public static ZoneOptions Options(string[] args)
    {
        uint? variant = null;
        var at = Array.IndexOf(args, "--stage");
        if (at >= 0)
        {
            if (at + 1 >= args.Length || !uint.TryParse(args[at + 1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var key))
                throw new BenchException("--stage takes a key as navlab layout prints it (hexadecimal).");
            variant = key;
        }
        return new ZoneOptions
        {
            Festivals = args.Contains("--festivals"),
            Conditional = args.Contains("--conditional"),
            AllVariants = args.Contains("--all-variants"),
            EventObjects = args.Contains("--eobjs"),
            Stage = variant,
        };
    }

    private static int One(Bench bench, ZoneInfo info, ZoneOptions options)
    {
        var before = GC.GetTotalMemory(true);
        var allocated = GC.GetTotalAllocatedBytes(true);
        var zone = bench.LoadZone(info.Territory, options);
        allocated = GC.GetTotalAllocatedBytes(true) - allocated;
        var held = GC.GetTotalMemory(true) - before;
        var scene = zone.Scene;
        var c = zone.Counts;

        Console.WriteLine($"{info.Territory} {info.Name} ({Bench.WalkableUses.GetValueOrDefault(info.Use, "use " + info.Use)}; {info.Bg}; variant {zone.Variant:X}{(options.Stage is { } stage && stage != zone.Variant ? $" with stage {stage:X}" : "")})");
        var stages = zone.Files.Variants.Where(v => v.Territory == 0).Select(v => v.Key.ToString("X")).ToList();
        if (stages.Count > 0 && options.Stage == null && !options.AllVariants)
            Console.WriteLine($"  the background has {stages.Count} stages the game picks as it runs (--stage {stages[0]} … {stages[^1]}); none is loaded, so only what all stages share is here");
        Console.WriteLine($"  loaded in {zone.LoadTime.TotalMilliseconds:N0} ms; the scene holds {Text.Mb(held)} of managed memory ({Text.Mb(allocated)} allocated on the way); files read: {Text.Mb(c.CollisionBytes)} collision, {Text.Mb(c.LayoutBytes)} layout");
        Console.WriteLine($"  layout: {c.LayoutFiles} files, {c.Layers:N0} layers, {c.LayoutInstances:N0} instances of every kind; prefabs {c.Prefabs:N0} (+{c.PrefabsNested:N0} inside prefabs) from {c.PrefabFiles:N0} files");

        Console.WriteLine($"  placements: {scene.Instances.Count:N0}");
        foreach (var origin in scene.Instances.GroupBy(i => i.Origin).OrderBy(g => g.Key))
            Console.WriteLine($"    {origin.Key,-9} {origin.Count(),7:N0} placements, {origin.Sum(i => (long)scene.Meshes[i.Mesh].TriangleCount),11:N0} triangles");
        Console.WriteLine($"    visible parts: {c.PartMeshes:N0} with a mesh (+{c.PartMeshesNested:N0} in prefabs), {c.PartShapes:N0} with a simple shape (+{c.PartShapesNested:N0} in prefabs){Shapes(c.PartsByShape, skipMesh: true)}");
        Console.WriteLine($"    invisible colliders: {c.Invisible:N0} (+{c.InvisibleNested:N0} in prefabs){Shapes(c.InvisibleByShape, skipMesh: false)}");
        Console.WriteLine($"    left out: {c.FestivalColliders:N0} in {c.FestivalLayers} seasonal layers{(options.Festivals ? " (kept)" : "")}, {c.VariantColliders:N0} in {c.VariantLayers} layers of other variants{(options.AllVariants ? " (kept)" : "")}, "
            + $"{c.SwitchedOff:N0} invisible colliders that start switched off and {c.Switched:N0} marked as switched{(options.Conditional ? " (kept)" : "")}"
            + (c.SwitchedMaterials.Count > 0 ? " [" + string.Join(", ", c.SwitchedMaterials.OrderByDescending(kv => kv.Value).Take(8).Select(kv => $"{kv.Key:X} ×{kv.Value}")) + "]" : ""));
        Console.WriteLine($"    mirrored placements (triangles turned back to face outwards): {c.Mirrored:N0}; invisible colliders on the other collision layer: {c.OtherLayer:N0}");
        if (options.EventObjects) Console.WriteLine($"    event objects: {c.EventObjects:N0}, {c.EventObjectPrefabs:N0} with a prefab placed");

        Console.WriteLine($"  meshes: {scene.Meshes.Count:N0} distinct ({scene.Meshes.Sum(m => (long)m.TriangleCount):N0} triangles, {scene.Meshes.Sum(m => (long)m.Vertices.Length):N0} corners stored once)");
        Console.WriteLine($"  triangles as placed: {scene.TriangleCount:N0} (ground {c.TerrainTriangles:N0} in {c.TerrainPieces:N0} pieces)");
        Console.WriteLine($"  bounds: {Text.Show(scene.Bounds.Min)} to {Text.Show(scene.Bounds.Max)}");
        Console.WriteLine($"  fairly flat ground triangles that face up: {FacingUp(scene):P1}");

        var tally = new MaterialTally();
        tally.Add(scene);
        tally.Print("  ");
        foreach (var note in zone.Notes.Take(12)) Console.WriteLine("  note: " + note);
        if (zone.Notes.Count > 12) Console.WriteLine($"  … and {zone.Notes.Count - 12} more notes");
        return 0;
    }

    private static int All(Bench bench, ZoneOptions options)
    {
        var zones = bench.Zones();
        var total = Stopwatch.StartNew();
        var rows = new List<(ZoneInfo Zone, double Ms, long Triangles, int Placements, int Meshes, long Held, int Notes)>();
        var failed = new List<string>();
        var tally = new MaterialTally();
        var counts = new ZoneCounts();
        Console.WriteLine($"{"id",5}  {"zone",-34} {"placements",10} {"meshes",7} {"triangles",11} {"ms",6} {"memory",9}  notes");
        foreach (var info in zones)
        {
            try
            {
                var before = GC.GetTotalMemory(true);
                var zone = bench.LoadZone(info.Territory, options);
                var held = GC.GetTotalMemory(true) - before;
                var scene = zone.Scene;
                rows.Add((info, zone.LoadTime.TotalMilliseconds, scene.TriangleCount, scene.Instances.Count, scene.Meshes.Count, held, zone.Notes.Count));
                tally.Add(scene);
                var c = zone.Counts;
                counts.FestivalColliders += c.FestivalColliders;
                counts.VariantColliders += c.VariantColliders;
                counts.SwitchedOff += c.SwitchedOff;
                counts.Switched += c.Switched;
                counts.Mirrored += c.Mirrored;
                counts.OtherLayer += c.OtherLayer;
                counts.EventObjects += c.EventObjects;
                counts.EventObjectPrefabs += c.EventObjectPrefabs;
                foreach (var (material, count) in c.SwitchedMaterials) counts.SwitchedMaterials[material] = counts.SwitchedMaterials.GetValueOrDefault(material) + count;
                Console.WriteLine($"{info.Territory,5}  {info.Name,-34} {scene.Instances.Count,10:N0} {scene.Meshes.Count,7:N0} {scene.TriangleCount,11:N0} {zone.LoadTime.TotalMilliseconds,6:N0} {Text.Mb(held),9}  {(zone.Notes.Count > 0 ? zone.Notes.Count + ": " + zone.Notes[0] : "")}");
            }
            catch (Exception e) when (e is not BenchException)
            {
                failed.Add($"{info.Territory} {info.Name}: {e.GetType().Name}: {e.Message}");
                Console.WriteLine($"{info.Territory,5}  {info.Name,-34} FAILED {e.GetType().Name}: {e.Message}");
            }
        }

        Console.WriteLine();
        Console.WriteLine($"{rows.Count} of {zones.Count} zones loaded, {failed.Count} failed; {total.Elapsed.TotalSeconds:N1} s in all, {rows.Sum(r => r.Ms) / 1000:N1} s of it loading");
        Console.WriteLine($"  placements {rows.Sum(r => (long)r.Placements):N0}; triangles {rows.Sum(r => r.Triangles):N0}; scene memory {Text.Mb(rows.Sum(r => r.Held))} in total, {Text.Mb(rows.Max(r => r.Held))} at most; process peak {Text.Mb(Process.GetCurrentProcess().PeakWorkingSet64)}");
        Console.WriteLine($"  left out: {counts.FestivalColliders:N0} colliders in seasonal layers, {counts.VariantColliders:N0} in layers of other variants, {counts.SwitchedOff:N0} switched off, {counts.Switched:N0} marked as switched; mirrored placements {counts.Mirrored:N0}; on the other layer {counts.OtherLayer:N0}");
        if (counts.EventObjects > 0) Console.WriteLine($"  event objects: {counts.EventObjects:N0}, {counts.EventObjectPrefabs:N0} with a prefab placed (--eobjs)");
        Console.WriteLine("  materials of the colliders marked as switched: " + string.Join(", ", counts.SwitchedMaterials.OrderByDescending(kv => kv.Value).Take(16).Select(kv => $"{kv.Key:X} ×{kv.Value}")));
        Console.WriteLine("  slowest: " + string.Join(", ", rows.OrderByDescending(r => r.Ms).Take(5).Select(r => $"{r.Zone.Name} ({r.Zone.Territory}) {r.Ms:N0} ms")));
        Console.WriteLine("  most triangles: " + string.Join(", ", rows.OrderByDescending(r => r.Triangles).Take(5).Select(r => $"{r.Zone.Name} ({r.Zone.Territory}) {r.Triangles:N0}")));
        Console.WriteLine("  most memory: " + string.Join(", ", rows.OrderByDescending(r => r.Held).Take(5).Select(r => $"{r.Zone.Name} ({r.Zone.Territory}) {Text.Mb(r.Held)}")));
        Console.WriteLine($"  zones with notes: {rows.Count(r => r.Notes > 0)}");
        tally.Print("  ");
        foreach (var f in failed) Console.WriteLine("  FAILED " + f);
        return failed.Count == 0 ? 0 : 1;
    }

    /// <summary>
    /// Of the ground's triangles that lie fairly flat, the share whose corners run counter-clockwise seen from
    /// above: close to all of them when the files wind their triangles the way the scene expects.
    /// </summary>
    private static double FacingUp(ZoneScene scene)
    {
        long up = 0, all = 0;
        for (var i = 0; i < scene.Instances.Count; i++)
        {
            if (scene.Instances[i].Origin != ColliderOrigin.Terrain) continue;
            scene.Triangles(i, (in Vector3 a, in Vector3 b, in Vector3 c, ulong _) =>
            {
                var normal = Vector3.Cross(b - a, c - a);
                var length = normal.Length();
                if (length <= 0 || MathF.Abs(normal.Y) < 0.7f * length) return;
                all++;
                if (normal.Y > 0) up++;
            });
        }
        return all == 0 ? 0 : (double)up / all;
    }

    private static string Shapes(SortedDictionary<LayoutShape, int> by, bool skipMesh)
    {
        var parts = by.Where(kv => !(skipMesh && kv.Key == LayoutShape.Mesh)).Select(kv => $"{kv.Value:N0} {kv.Key.ToString().ToLowerInvariant()}").ToList();
        return parts.Count == 0 ? "" : ": " + string.Join(", ", parts);
    }

}

/// <summary>Counts triangles by the material they have where they are placed, over one zone or many.</summary>
public sealed class MaterialTally
{
    private readonly Dictionary<ulong, long> raw = new();
    private readonly Dictionary<(ColliderOrigin, ulong, ulong), long> overrides = new();
    private long triangles, spilling, spillChanged, spillMatters;

    public void Add(ZoneScene scene)
    {
        // A mesh has few different materials however many triangles: count them once per mesh, not per placement.
        var perMesh = new Dictionary<ulong, int>?[scene.Meshes.Count];
        foreach (var at in scene.Instances)
        {
            var mesh = scene.Meshes[at.Mesh];
            var counts = perMesh[at.Mesh];
            if (counts == null)
            {
                perMesh[at.Mesh] = counts = new Dictionary<ulong, int>();
                foreach (var m in mesh.Materials) counts[m] = counts.GetValueOrDefault(m) + 1;
            }
            // Where a placement's material has bits outside its mask, the two readings of the game's rule part ways
            // (lay the whole material over, or only its masked bits): count how often, and how often it matters.
            var spills = at.MaterialMask != 0 && (at.MaterialId & ~at.MaterialMask) != 0;
            if (spills) spilling++;
            foreach (var (material, count) in counts)
            {
                var placed = at.Material(material);
                raw[placed] = raw.GetValueOrDefault(placed) + count;
                if (!spills) continue;
                var narrow = material & ~at.MaterialMask | at.MaterialId & at.MaterialMask;
                if (narrow != placed) spillChanged += count;
                if (Surfaces.Of(narrow) != Surfaces.Of(placed)) spillMatters += count;
            }
            triangles += mesh.TriangleCount;
            if (at.MaterialMask != 0 && at.Origin != ColliderOrigin.Terrain)
            {
                // Simple shapes are placed with a full mask (the game ignores theirs); show them as one group.
                var key = (at.Origin, at.MaterialId, at.MaterialMask);
                overrides[key] = overrides.GetValueOrDefault(key) + 1;
            }
        }
    }

    public void Print(string indent)
    {
        Console.WriteLine($"{indent}surfaces ({triangles:N0} triangles; one triangle can count for several):");
        Console.WriteLine($"{indent}  {"plain",-12} {raw.Where(kv => Surfaces.Of(kv.Key) == Surface.None).Sum(kv => kv.Value),13:N0}");
        foreach (var flag in Enum.GetValues<Surface>())
        {
            if (flag is Surface.None or Surface.Conditional) continue; // switched colliders are counted under "left out"
            var with = raw.Where(kv => (Surfaces.Of(kv.Key) & flag) != 0).ToList();
            Console.WriteLine($"{indent}  {flag,-12} {with.Sum(kv => kv.Value),13:N0}   {string.Join(" ", with.OrderByDescending(kv => kv.Value).Take(6).Select(kv => $"{kv.Key:X}"))}");
        }
        // Bits 0x1000, 0x2000 and 0x4000 look like "who is stopped by this" (the game's own default question asks for
        // 0x4000); which is which is not known, so the split is shown for study.
        Console.WriteLine($"{indent}by the bits 0x7000: " + string.Join(", ", raw.GroupBy(kv => kv.Key & 0x7000).OrderByDescending(g => g.Sum(kv => kv.Value)).Select(g => $"{g.Key:X} {g.Sum(kv => kv.Value):N0}")));
        Console.WriteLine($"{indent}materials as placed, most triangles first ({raw.Count:N0} different):");
        foreach (var (material, count) in raw.OrderByDescending(kv => kv.Value).Take(24))
            Console.WriteLine($"{indent}  0x{material,-10:X} {count,13:N0}   {(Surfaces.Of(material) is var s && s != Surface.None ? s.ToString() : "")}");
        Console.WriteLine($"{indent}placements whose material has bits outside its mask: {spilling:N0}; triangles that get another material if only the masked bits were laid over: {spillChanged:N0}, another surface: {spillMatters:N0}");
        Console.WriteLine($"{indent}materials the placements lay over their triangles (id/mask, number of placements):");
        foreach (var origin in overrides.GroupBy(kv => kv.Key.Item1).OrderBy(g => g.Key))
            Console.WriteLine($"{indent}  {origin.Key}: " + string.Join(", ", origin.OrderByDescending(kv => kv.Value).Take(10).Select(kv => $"{kv.Key.Item2:X}/{(kv.Key.Item3 == ulong.MaxValue ? "all" : kv.Key.Item3.ToString("X"))} ×{kv.Value:N0}")));
    }
}
