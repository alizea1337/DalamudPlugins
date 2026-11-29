using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using Lumina.Excel.Sheets;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Air;

namespace NavLab;

/// <summary>Draws a zone's flight map from above.</summary>
public sealed class AirRenderCommand : ICommand
{
    public string Name => "airrender";

    public string Help => "airrender <territory[@STAGE]> <out.png> [--region N] [--whole] [--targets] [--crop X Z HALF] [--path x y z x y z] [--mode fly|dive|either]\n"
        + "A picture of the flight map from above, one pixel a column, north at the top: the floor of the main region\n"
        + "(the one the aetherytes lie in, or --region) in grey, lighter the higher; blue where its air lies over water\n"
        + "one can dive into; orange where only another region of air is free, dark blue where only water is; nearly\n"
        + "black where nothing is free. --targets marks aetherytes (white) and the nodes and fishing spots Provenance\n"
        + "knows: green when they can be reached by air from an aetheryte, magenta when not. --path draws a path.\n"
        + "--whole draws the map before it is cut down to what belongs to the zone's aetherytes and targets.\n"
        + "--crop X Z HALF draws only the square of that half width round a point of the zone, enlarged.";

    public int Run(string[] args, Bench bench)
    {
        if (args.Length < 2) throw new BenchException("airrender <territory> <out.png>");
        var (info, options, label) = AirLab.Zone(bench, args[0], args);
        var scene = bench.Load(info.Territory, options);
        var map = AirLab.Build(bench, info.Territory, scene, args, out _, out _);
        var aetherytes = AirLab.Aetherytes(bench, info.Territory);
        var region = (int)AirLab.Number(args, "--region", AirLab.MainRegion(map, AirLab.Seeds(bench, info.Territory)));
        var rgb = AirLab.Picture(map, region, out var width, out var height);

        if (args.Contains("--targets"))
        {
            var anchor = aetherytes.Select(a => AirLab.Stand(map, a, region, out var free) ? free : (Vector3?)null).FirstOrDefault(a => a != null && map.RegionAt(a.Value) == region);
            foreach (var target in AirLab.Targets(bench, info.Territory))
            {
                var reached = anchor != null && map.Snap(target.At, AirMode.Fly, anchor.Value, out _);
                AirLab.Dot(rgb, width, height, map, target.At, 1, reached ? ((byte)0, (byte)230, (byte)60) : ((byte)255, (byte)0, (byte)255));
            }
            foreach (var a in aetherytes) AirLab.Dot(rgb, width, height, map, a with { Y = 0 }, 3, (255, 255, 255));
        }

        var pathAt = Array.IndexOf(args, "--path");
        if (pathAt >= 0)
        {
            var mode = AirLab.Mode(args);
            Vector3 from = AirLab.Point(args, pathAt + 1), to = AirLab.Point(args, pathAt + 4);
            if (!map.Snap(from, mode, out var start) || !map.Snap(to, mode, out var goal)) throw new BenchException("An end of the path has no free space near it.");
            var path = map.Find(start, goal, mode);
            Console.WriteLine($"path: {path.End} {path.Reason}, {path.Points.Count} corners, {path.Length:N1} yalms");
            AirLab.Draw(rgb, width, height, map, path);
        }
        var cropAt = Array.IndexOf(args, "--crop");
        if (cropAt >= 0)
        {
            // A stretch of the picture round a point of the zone, each column drawn several pixels wide.
            if (cropAt + 3 >= args.Length) throw new BenchException("--crop takes x z and the half width in yalms.");
            float midX = AirLab.Number(args, "--crop", 0), midZ = float.Parse(args[cropAt + 2], CultureInfo.InvariantCulture), half = float.Parse(args[cropAt + 3], CultureInfo.InvariantCulture);
            var cell = map.Settings.Cell;
            int x0 = (int)((midX - half - map.Origin.X) / cell), z0 = (int)((midZ - half - map.Origin.Y) / cell), side = Math.Max(1, (int)(2 * half / cell));
            var zoom = Math.Max(1, 1000 / side);
            var cut = new byte[side * zoom * side * zoom * 3];
            for (var z = 0; z < side * zoom; z++)
                for (var x = 0; x < side * zoom; x++)
                {
                    int sx = x0 + x / zoom, sz = z0 + z / zoom;
                    if ((uint)sx >= (uint)width || (uint)sz >= (uint)height) continue;
                    Array.Copy(rgb, (sz * width + sx) * 3, cut, (z * side * zoom + x) * 3, 3);
                }
            rgb = cut;
            width = height = side * zoom;
        }
        Png.Write(args[1], width, height, rgb);
        Console.WriteLine($"{info.Territory} {label}: {width} × {height} pixels, region {region} -> {Path.GetFullPath(args[1])}");
        return 0;
    }
}
