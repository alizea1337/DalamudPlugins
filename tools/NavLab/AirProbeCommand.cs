using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using Lumina.Excel.Sheets;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Air;

namespace NavLab;

/// <summary>Lists what the zone has straight above and below a point, to find out why the map is as it is there.</summary>
public sealed class AirProbeCommand : ICommand
{
    public string Name => "airprobe";

    public string Help => "airprobe <territory[@STAGE]> <x y z> [--conditional] [--whole]\n"
        + "Every triangle the upright line through the point meets, from the top down: its height, where it comes\n"
        + "from, its material and what that means, which way it faces and what it is to a flyer; then the map's free\n"
        + "stretches in that column.";

    public int Run(string[] args, Bench bench)
    {
        if (args.Length < 4) throw new BenchException("airprobe <territory> <x y z>");
        var (info, options, label) = AirLab.Zone(bench, args[0], args);
        var point = AirLab.Point(args, 1);
        var scene = bench.Load(info.Territory, options);
        var hits = new List<(float Y, string Text)>();
        var touching = new List<int>();
        scene.InstancesTouching(new Box3(new Vector3(point.X, float.NegativeInfinity, point.Z), new Vector3(point.X, float.PositiveInfinity, point.Z)), touching);
        foreach (var index in touching)
        {
            var at = scene.Instances[index];
            var mesh = scene.Meshes[at.Mesh];
            var sheet = AirMapBuilder.IsSheet(mesh, at.Origin);
            var triangle = 0;
            scene.Triangles(index, (in Vector3 a, in Vector3 b, in Vector3 c, ulong material) =>
            {
                triangle++;
                var d = (b.Z - c.Z) * (a.X - c.X) + (c.X - b.X) * (a.Z - c.Z);
                if (MathF.Abs(d) < 1e-9f) return;
                var u = ((b.Z - c.Z) * (point.X - c.X) + (c.X - b.X) * (point.Z - c.Z)) / d;
                var v = ((c.Z - a.Z) * (point.X - c.X) + (a.X - c.X) * (point.Z - c.Z)) / d;
                if (u < 0 || v < 0 || u + v > 1) return;
                var y = u * a.Y + v * b.Y + (1 - u - v) * c.Y;
                var kind = AirMapBuilder.Kind(material, at.Origin);
                var facing = AirMapBuilder.Facing(a, b, c, material, sheet, out _);
                hits.Add((y, $"{y,9:0.00}  {at.Origin,-9} {kind,-5} faces {facing,-4} material {material:X} ({Surfaces.Of(material, at.Origin)}) placement {index} key {at.Key:X}, mesh of {mesh.TriangleCount:N0} triangles{(sheet ? ", a sheet" : "")}, box {Text.Show(at.Bounds.Min)} to {Text.Show(at.Bounds.Max)}"));
            });
        }
        Console.WriteLine($"{info.Territory} {label} at {Text.Show(point)}:");
        var shown = false;
        foreach (var hit in hits.OrderByDescending(h => h.Y))
        {
            if (!shown && hit.Y < point.Y)
            {
                Console.WriteLine($"{point.Y,9:0.00}  <- the point");
                shown = true;
            }
            Console.WriteLine(hit.Text);
        }
        var map = AirMapBuilder.Build(scene, AirLab.Settings(args), args.Contains("--whole") ? null : AirLab.Seeds(bench, info.Territory), out var stats, new Vector2(point.X, point.Z));
        Console.WriteLine("  the builder's spans there and round it (lowest first; between two spans what became of the gap, before widening):");
        foreach (var line in stats.Watched) Console.WriteLine("    " + line);
        var stretches = new List<AirInterval>();
        map.Column((int)MathF.Floor((point.X - map.Origin.X) / map.Settings.Cell), (int)MathF.Floor((point.Z - map.Origin.Y) / map.Settings.Cell), stretches);
        Console.WriteLine("  free in this column: " + (stretches.Count == 0 ? "nothing" : string.Join(", ", stretches.Select(s => $"{s.Low:0.0} to {s.High:0.0} ({s.Medium.ToString().ToLowerInvariant()}, region {s.Region})"))));
        return 0;
    }
}
