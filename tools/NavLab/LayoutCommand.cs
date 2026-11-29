using System.Numerics;
using Provenance.Core.Logic.Nav;

namespace NavLab;

/// <summary>Shows how a zone's layout files are put together, for studying what the loader takes and leaves.</summary>
public sealed class LayoutCommand : ICommand
{
    public string Name => "layout";

    public string Help => "layout <territory|all> [--check]\n"
        + "The zone's files, its variants, and its layers that belong to a seasonal event or to a variant.\n"
        + "--check tries the six orders the three turns of a placement can be applied in: the right one makes the\n"
        + "corners of turned pieces meet the corners of their neighbours (walls, rails and bridges built from parts).";

    public int Run(string[] args, Bench bench)
    {
        if (args.Length == 0) throw new BenchException("layout <territory|all> [--check]");
        var check = args.Contains("--check");
        var zones = args[0] == "all" ? bench.Zones() : [bench.Need(args[0])];
        var met = new long[LayoutTransform.Orders.Length];
        long telling = 0;

        foreach (var info in zones)
        {
            if (zones.Count == 1) Describe(bench.LoadZone(info.Territory, new ZoneOptions { Festivals = true, Conditional = true, AllVariants = true }));
            if (!check) continue;
            var here = new long[met.Length];
            var turned = Meet(bench, info, here);
            telling += turned;
            for (var o = 0; o < met.Length; o++) met[o] += here[o];
            Console.WriteLine($"{info.Territory,5} {info.Name,-34} {turned,6:N0} placements depend on the order; corners that meet a neighbour: {string.Join("  ", here.Select((h, o) => $"{LayoutTransform.Orders[o]} {h:N0}"))}");
        }

        if (check)
        {
            Console.WriteLine($"In all, {telling:N0} placements are turned round two or three axes. Their corners that meet a corner of something whose place doesn't depend on the order:");
            for (var o = 0; o < met.Length; o++)
                Console.WriteLine($"  turns applied in the order {LayoutTransform.Orders[o]}: {met[o]:N0}{(LayoutTransform.Orders[o] == LayoutTransform.Order ? "   <- in use" : "")}");
        }
        return 0;
    }

    /// <summary>
    /// Loads the zone once per order and counts, for the placements whose place depends on the order, how many of
    /// their corners land within two centimetres of a corner of something that stays put whatever the order.
    /// </summary>
    private static long Meet(Bench bench, ZoneInfo info, long[] met)
    {
        var scenes = LayoutTransform.Orders.Select(o => bench.Load(info.Territory, new ZoneOptions { TurnOrder = o })).ToArray();
        var first = scenes[0];
        var steady = new bool[first.Instances.Count];
        var fixedCorners = new HashSet<long>();
        for (var i = 0; i < steady.Length; i++)
        {
            steady[i] = scenes.All(s => Same(s.Instances[i].World, first.Instances[i].World));
            if (!steady[i]) continue;
            var at = first.Instances[i];
            foreach (var v in first.Meshes[at.Mesh].Vertices) fixedCorners.Add(Cell(Vector3.Transform(v, at.World), 0, 0, 0));
        }

        for (var o = 0; o < scenes.Length; o++)
            for (var i = 0; i < steady.Length; i++)
            {
                if (steady[i]) continue;
                var at = scenes[o].Instances[i];
                foreach (var v in scenes[o].Meshes[at.Mesh].Vertices)
                    if (Near(fixedCorners, Vector3.Transform(v, at.World))) met[o]++;
            }
        return steady.Count(s => !s);
    }

    private static bool Same(in Matrix4x4 a, in Matrix4x4 b)
    {
        var d = a - b;
        return MathF.Abs(d.M11) + MathF.Abs(d.M12) + MathF.Abs(d.M13) + MathF.Abs(d.M21) + MathF.Abs(d.M22) + MathF.Abs(d.M23)
             + MathF.Abs(d.M31) + MathF.Abs(d.M32) + MathF.Abs(d.M33) + MathF.Abs(d.M41) + MathF.Abs(d.M42) + MathF.Abs(d.M43) < 1e-4f;
    }

    /// <summary>The centimetre cube a point is in, shifted by whole cubes, as one number.</summary>
    private static long Cell(Vector3 p, int dx, int dy, int dz)
    {
        long x = (long)MathF.Floor(p.X * 100) + dx, y = (long)MathF.Floor(p.Y * 100) + dy, z = (long)MathF.Floor(p.Z * 100) + dz;
        return (x & 0x1FFFFF) << 42 | (y & 0x1FFFFF) << 21 | (z & 0x1FFFFF);
    }

    private static bool Near(HashSet<long> corners, Vector3 p)
    {
        for (var dx = -1; dx <= 1; dx++)
            for (var dy = -1; dy <= 1; dy++)
                for (var dz = -1; dz <= 1; dz++)
                    if (corners.Contains(Cell(p, dx, dy, dz))) return true;
        return false;
    }

    private static void Describe(OfflineZone zone)
    {
        Console.WriteLine($"{zone.Zone.Territory} {zone.Zone.Name} ({zone.Zone.Bg})");
        Console.WriteLine($"  terrain: {zone.Files.TerrainFolder}");
        Console.WriteLine($"  variants: {(zone.Files.Variants.Count == 0 ? "none" : string.Join(", ", zone.Files.Variants.Select(v => $"{v.Key:X} = {(v.Territory == 0 ? "no territory" : "territory " + v.Territory)}{(v.Duty != 0 ? $" duty {v.Duty}" : "")}")))}; this territory shows {zone.Variant:X}");
        foreach (var file in zone.Layers.GroupBy(l => l.File))
        {
            var layers = file.Select(l => l.Layer).ToList();
            var apart = layers.Where(l => l.Festival != 0 || l.FilterRule != 0).ToList();
            Console.WriteLine($"  {file.Key}: {layers.Count} layers ({apart.Count} seasonal or for some variants only), {layers.Sum(l => l.Instances):N0} instances, {layers.Sum(Colliders):N0} with collision, {layers.Sum(Prefabs):N0} prefabs");
            // Only the layers that matter for collision: the others (monsters, sounds, quest markers) would fill pages.
            foreach (var layer in apart.Where(l => Colliders(l) + Prefabs(l) > 0))
            {
                // A seasonal layer is shown by its event alone; its filter is an empty "only for" list.
                var why = layer.Festival != 0
                    ? $"event {layer.Festival} phase {layer.FestivalPhase}"
                    : $"{(layer.FilterRule == 1 ? "only for" : "not for")} {(layer.FilterKeys.Length == 0 ? "nothing" : string.Join(" ", layer.FilterKeys.Select(k => k.ToString("X"))))}{(zone.Shown(layer) ? "" : " (hidden here)")}";
                Console.WriteLine($"    layer {layer.Key} \"{layer.Name}\": {layer.Instances} instances, {Colliders(layer)} with collision, {Prefabs(layer)} prefabs; {why}");
            }
        }
        foreach (var note in zone.Notes.Take(20)) Console.WriteLine("  note: " + note);
    }

    private static int Colliders(LayoutLayer layer) => layer.Items.Count(i => i.Shape != LayoutShape.None);
    private static int Prefabs(LayoutLayer layer) => layer.Items.Count(i => i.Type == LayoutReader.SharedGroup);
}
