using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using Lumina.Excel.Sheets;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Air;

namespace NavLab;

/// <summary>Finds one path and shows everything about it.</summary>
public sealed class AirPathCommand : ICommand
{
    public string Name => "airpath";

    public string Help => "airpath <territory[@STAGE]> <x y z> <x y z> [--mode fly|dive|either] [--png out.png]\n"
        + "One path from the first point to the second (each snapped to the nearest free position first): how it ended,\n"
        + "its corners, its length, what the search cost, and the check against the zone's triangles. --png draws it.";

    public int Run(string[] args, Bench bench)
    {
        if (args.Length < 7) throw new BenchException("airpath <territory> <x y z> <x y z> [--mode fly|dive|either] [--png out.png]");
        var (info, options, label) = AirLab.Zone(bench, args[0], args);
        Vector3 from = AirLab.Point(args, 1), to = AirLab.Point(args, 4);
        var mode = AirLab.Mode(args);
        var scene = bench.Load(info.Territory, options);
        var map = AirLab.Build(bench, info.Territory, scene, args, out _, out _);
        Console.WriteLine($"{info.Territory} {label}, {mode.ToString().ToLowerInvariant()}");

        var hasStart = map.Snap(from, mode, out var start);
        var hasGoal = map.Snap(to, mode, out var goal);
        Console.WriteLine($"  start {Text.Show(from)} -> {(hasStart ? $"{Text.Show(start)}, {Vector3.Distance(from, start):0.0} away, region {map.RegionAt(start)}" : "nothing free near it")}");
        Console.WriteLine($"  goal  {Text.Show(to)} -> {(hasGoal ? $"{Text.Show(goal)}, {Vector3.Distance(to, goal):0.0} away, region {map.RegionAt(goal)}" : "nothing free near it")}");
        if (!hasStart || !hasGoal) return 1;

        map.Find(start, goal, mode); // once to warm up
        var clock = Stopwatch.StartNew();
        var path = map.Find(start, goal, mode);
        var ms = clock.Elapsed.TotalMilliseconds;
        Console.WriteLine($"  {path.End}{(path.Complete ? "" : ": " + path.Reason)} in {ms:0.00} ms, {path.Settled:N0} places settled");
        if (path.Complete)
        {
            Console.WriteLine($"  {path.Points.Count} corners, {path.Length:N1} yalms ({Vector3.Distance(start, goal):N1} as the crow flies)");
            foreach (var p in path.Points) Console.WriteLine($"    {Text.Show(p.Position)} {p.Medium.ToString().ToLowerInvariant()}");
            var judge = new AirProof(scene);
            var proof = judge.Check(path.Points.Select(p => p.Position).ToList());
            // Where the path is in the inside of the ground, for a closer look (airprobe).
            var shown = 0;
            for (var i = 1; i < path.Points.Count && shown < 6; i++)
            {
                Vector3 p = path.Points[i - 1].Position, q = path.Points[i].Position;
                var steps = Math.Max(1, (int)MathF.Ceiling(Vector3.Distance(p, q) / 2f));
                for (var s = 0; s <= steps && shown < 6; s++)
                    if (judge.Under(Vector3.Lerp(p, q, (float)s / steps)) == 1 && shown++ < 6) Console.WriteLine($"    in the inside of the ground: {Text.Show(Vector3.Lerp(p, q, (float)s / steps))} on leg {i}");
            }
            Console.WriteLine($"  against the triangles: {proof.Crossings} legs through something solid, nearest solid {proof.Clearance:0.00} yalms{(proof.Clearance >= 3 ? " or more" : "")}, "
                + $"{proof.UnderGround} points in the inside of the ground, {proof.Roofed} on a level under another{(proof.Crossings > 0 || proof.Clearance < 1 ? "; worst at " + Text.Show(proof.Worst) : "")}");
        }

        var pngAt = Array.IndexOf(args, "--png");
        if (pngAt >= 0 && pngAt + 1 < args.Length)
        {
            var rgb = AirLab.Picture(map, map.RegionAt(start), out var width, out var height);
            AirLab.Draw(rgb, width, height, map, path);
            Png.Write(args[pngAt + 1], width, height, rgb);
            Console.WriteLine($"  -> {Path.GetFullPath(args[pngAt + 1])}");
        }
        return path.Complete ? 0 : 1;
    }
}
