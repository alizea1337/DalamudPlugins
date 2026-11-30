using System.Globalization;
using System.Numerics;
using Provenance.Core.Logic.Nav;

namespace NavLab;

/// <summary>Names what stands at a spot: each placement there with its layout file, layer and mesh or model.</summary>
public sealed class WhoCommand : ICommand
{
    public string Name => "who";

    public string Help => "who <territory> <x> <z> [--radius R] [stage options]\n"
        + "Every placement whose box covers the spot (R yalms round it, 0.5 unless given), from the top down: where\n"
        + "it comes from (terrain, a part, an invisible collider), its box, the layout file and layer that place it\n"
        + "(for one inside a prefab, the prefab's own placement), the layer's festival and variant filter, and the\n"
        + "mesh or prefab file. To find out what a wall, a rail or a gate on the map is.";

    public int Run(string[] args, Bench bench)
    {
        var sgb = Array.IndexOf(args, "--sgb");
        if (sgb >= 0 && sgb + 1 < args.Length)
        {
            // A prefab's own layers: what it places, by type, and the parts with collision.
            var data = bench.Game.GetFile(args[sgb + 1])?.Data ?? throw new BenchException($"No file {args[sgb + 1]}.");
            foreach (var layer in LayoutReader.Sgb(data, args[sgb + 1]))
            {
                Console.WriteLine($"layer {layer.Key} \"{layer.Name}\": {layer.Instances} instances ({string.Join(", ", layer.ByType.Select(kv => $"{kv.Value} of type {kv.Key}"))})");
                foreach (var item in layer.Items)
                    Console.WriteLine($"  type {item.Type} key {item.Key:X} {item.Shape} at {Text.Show(item.Transform.Translation)} {(item.Path.Length > 0 ? item.Path : item.Model)}{(item.ActiveByDefault ? "" : " (off at first)")}");
            }
            return 0;
        }
        if (args.Length < 3) throw new BenchException(Help.Split('\n')[0]);
        var zone = bench.Need(args[0]);
        float x = float.Parse(args[1], CultureInfo.InvariantCulture), z = float.Parse(args[2], CultureInfo.InvariantCulture);
        var radius = GroundBench.Number(args, "--radius") ?? 0.5f;
        var options = SceneCommand.Options(args);
        if (options.Stage == null && !args.Contains("--no-stage") && zone.Use == 60)
        {
            var first = bench.LoadZone(zone.Territory, options).Files.Variants.Where(v => v.Territory == 0).Select(v => (uint?)v.Key).FirstOrDefault();
            if (first != null) options = options with { Stage = first };
        }
        var loaded = bench.LoadZone(zone.Territory, options);
        var scene = loaded.Scene;
        // Every top-level item by key, with the file and layer that hold it.
        var owners = new Dictionary<uint, (string File, LayoutLayer Layer, LayoutItem Item)>();
        foreach (var (file, layer) in loaded.Layers)
            foreach (var item in layer.Items)
                owners.TryAdd(item.Key, (file, layer, item));
        var found = new List<int>();
        scene.InstancesTouching(new Box3(new Vector3(x - radius, float.NegativeInfinity, z - radius), new Vector3(x + radius, float.PositiveInfinity, z + radius)), found);
        Console.WriteLine($"{zone.Territory} {zone.Name} at ({x:0.0}, {z:0.0}), {radius:0.##} yalms round: {found.Count} placements");
        foreach (var index in found.OrderByDescending(i => scene.Instances[i].Bounds.Max.Y))
        {
            var at = scene.Instances[index];
            var mesh = scene.Meshes[at.Mesh];
            var line = $"  {at.Origin,-9} key {at.Key:X} box {Text.Show(at.Bounds.Min)} to {Text.Show(at.Bounds.Max)}, {mesh.TriangleCount} triangles, material {at.MaterialId:X}";
            var top = (uint)(at.Key & 0xFFFFFFFF);
            if (at.Origin != ColliderOrigin.Terrain && owners.TryGetValue(top, out var owner))
            {
                var layer = owner.Layer;
                var filter = layer.FilterRule is 1 or 2 ? $", {(layer.FilterRule == 1 ? "only for" : "not for")} {string.Join(",", layer.FilterKeys.Select(k => k.ToString("X", CultureInfo.InvariantCulture)))}" : "";
                var festival = layer.Festival != 0 ? $", festival {layer.Festival}.{layer.FestivalPhase}" : "";
                var what = owner.Item.Path.Length > 0 ? owner.Item.Path : owner.Item.Model;
                line += $"\n      {owner.File} layer {layer.Key} \"{layer.Name}\"{festival}{filter}; {(at.Key >> 32 != 0 ? "inside prefab " : "")}{what}";
            }
            Console.WriteLine(line);
        }
        return 0;
    }
}
