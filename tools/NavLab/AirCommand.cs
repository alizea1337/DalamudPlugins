using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using Lumina.Excel.Sheets;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Air;

namespace NavLab;

/// <summary>Builds a zone's flight map and reports what it is made of and what it cost.</summary>
public sealed class AirCommand : ICommand
{
    public string Name => "air";

    public string Help => "air <territory[@STAGE]> [--cell N] [--widen N] [--margin N] [--gap N] [--festivals] [--conditional] [--all-variants] [--stage KEY]\n"
        + "Builds the zone's flight map and prints: build time by step, memory, columns, stretches of free space,\n"
        + "regions with their sizes, how the zone's triangles face (the facing rule rests on it), what the rule made\n"
        + "of the gaps, and the size of the saved map, raw and packed.";

    public int Run(string[] args, Bench bench)
    {
        if (args.Length == 0) throw new BenchException("air <territory>");
        var (info, options, label) = AirLab.Zone(bench, args[0], args);
        var scene = bench.Load(info.Territory, options);
        var settings = AirLab.Settings(args);

        AirMapBuilder.Build(scene, settings); // once to warm up, so that the time below is the builder's and not the compiler's
        GC.Collect();
        var before = GC.GetTotalMemory(true);
        var map = AirMapBuilder.Build(scene, settings, out var stats);
        var held = GC.GetTotalMemory(true) - before;

        Console.WriteLine($"{info.Territory} {label}: {scene.TriangleCount:N0} triangles in {scene.Instances.Count:N0} placements");
        Console.WriteLine($"  built in {stats.TotalMs:N0} ms: cutting triangles into columns {stats.RasterMs:N0}, facing rule {stats.ClassifyMs:N0}, widening {stats.WidenMs:N0}, water and margins {stats.FinishMs:N0}, regions {stats.RegionMs:N0}");
        Console.WriteLine($"  memory: the whole map holds {Text.Mb(map.MemoryBytes)} by its own count, {Text.Mb(held)} measured; the builder's span lists peaked at {Text.Mb(stats.PeakBytes)}");
        var (w, d) = map.Size;
        Console.WriteLine($"  grid: {w} × {d} = {map.ColumnCount:N0} columns of {settings.Cell} yalms, from {Text.Show(map.Bounds.Min)} to {Text.Show(map.Bounds.Max)}; scene bounds {Text.Show(scene.Bounds.Min)} to {Text.Show(scene.Bounds.Max)}");
        Console.WriteLine($"  left off the map as far scenery: {stats.FarPlacements:N0} placements, {stats.FarTriangles:N0} triangles; triangles on the map: {stats.SolidTriangles:N0} solid, {stats.WaterTriangles:N0} water, {stats.PassedTriangles:N0} flown through");
        Console.WriteLine($"  solid triangles with none of the bits 0x7000 (kept solid): {stats.UnmarkedTriangles:N0}");
        Console.WriteLine($"  columns with solid: {stats.SolidColumns:N0}; spans: {stats.Spans:N0}; free stretches before widening {stats.FreeBefore:N0}, on the map {map.PlaceCount:N0}");

        Console.WriteLine("  how solid triangles face (all | within 45° of level):");
        for (var origin = 0; origin < 4; origin++)
        {
            long all = stats.Facing[origin, 0] + stats.Facing[origin, 1] + stats.Facing[origin, 2];
            if (all == 0) continue;
            long flat = stats.FlatFacing[origin, 1] + stats.FlatFacing[origin, 2];
            Console.WriteLine($"    {(ColliderOrigin)origin,-9} {all,10:N0}: up {Share(stats.Facing[origin, 1], all)}, down {Share(stats.Facing[origin, 2], all)}, upright or sheet {Share(stats.Facing[origin, 0], all)}"
                + $" | {flat,10:N0}: up {Share(stats.FlatFacing[origin, 1], flat)}, down {Share(stats.FlatFacing[origin, 2], flat)}");
        }
        long sky = stats.SkyOver.Sum(), under = stats.Under.Sum();
        Console.WriteLine($"  open sky (always free) lies over: a floor {Share(stats.SkyOver[1], sky)}, the back of an underside {Share(stats.SkyOver[2], sky)}, upright only {Share(stats.SkyOver[0], sky)}");
        Console.WriteLine($"  under the lowest solid: the back of a floor (shut) {Share(stats.Under[1], under)}, a real underside {Share(stats.Under[2], under)}, upright only {Share(stats.Under[0], under)}; of the last two shut as a rock sunk into the ground: {stats.UnderSunk:N0} columns");
        long gaps = stats.GapsFree + stats.GapsRoofed + stats.GapsBadFloor;
        Console.WriteLine($"  gaps between solids high enough to fly in: {gaps:N0}: free under a real ceiling {Share(stats.GapsFree, gaps)}, free under the underside of a floor {Share(stats.GapsRoofed, gaps)}, "
            + $"shut because what is below is no floor {Share(stats.GapsBadFloor, gaps)}; too low to fly in: {stats.GapsLow:N0}; triangles that face up but are no floor: {stats.DeadFloorTriangles:N0}");

        var aetherytes = AirLab.Aetherytes(bench, info.Territory);
        var main = AirLab.MainRegion(map, AirLab.Seeds(bench, info.Territory));
        Console.WriteLine($"  regions of the whole map: {map.Regions.Count:N0}; most of the zone's aetherytes and targets lie in region {main}");
        var shown = Math.Min(8, map.Regions.Count);
        var boxes = new Box3[shown];
        Array.Fill(boxes, Box3.Empty);
        var perColumn = new int[8];
        var stretches = new List<AirInterval>();
        for (var z = 0; z < d; z++)
            for (var x = 0; x < w; x++)
            {
                map.Column(x, z, stretches);
                perColumn[Math.Min(7, stretches.Count)]++;
                foreach (var s in stretches)
                {
                    if (s.Region >= shown) continue;
                    var centre = map.Origin + new Vector2(x + 0.5f, z + 0.5f) * settings.Cell;
                    boxes[s.Region] = boxes[s.Region].With(new Vector3(centre.X, s.Low, centre.Y)).With(new Vector3(centre.X, s.High, centre.Y));
                }
            }
        for (var r = 0; r < shown; r++)
            Console.WriteLine($"    {r,4}: {map.Regions[r].Places,9:N0} places of {map.Regions[r].Medium.ToString().ToLowerInvariant()}, {Text.Show(boxes[r].Min)} to {Text.Show(boxes[r].Max)}"
                + $"{(map.Regions[r].Group != r ? $", joined through water to region {map.Regions[r].Group}" : "")}{(r == main ? "  <- the zone" : "")}");
        Console.WriteLine("    columns by how many free stretches they have (0, 1, 2, … 7 or more): " + string.Join(", ", perColumn.Select(n => n.ToString("N0"))));
        Console.WriteLine("    columns by how many solid spans they have (0, 1, 2, … 7 or more): " + string.Join(", ", stats.SpansPerColumn.Select(n => n.ToString("N0"))));
        Console.WriteLine($"    regions of fewer than {settings.SnapRegion} places: {map.Regions.Count(r => r.Places < settings.SnapRegion):N0} with {map.Regions.Where(r => r.Places < settings.SnapRegion).Sum(r => (long)r.Places):N0} places in all");

        var seeds = AirLab.Seeds(bench, info.Territory);
        var clock = Stopwatch.StartNew();
        var whole = map;
        map = whole.Keep(seeds);
        Console.WriteLine($"  kept for the zone's {seeds.Count:N0} aetherytes and targets ({clock.Elapsed.TotalMilliseconds:N0} ms): {map.Regions.Count:N0} regions, {map.PlaceCount:N0} places in {map.Size.X} × {map.Size.Z} = {map.ColumnCount:N0} columns, {Text.Mb(map.MemoryBytes)}"
            + (ReferenceEquals(map, whole) ? " (nothing dropped: no point with free space near it)" : ""));
        for (var r = 0; r < Math.Min(6, map.Regions.Count); r++)
            Console.WriteLine($"    {r,4}: {map.Regions[r].Places,9:N0} places of {map.Regions[r].Medium.ToString().ToLowerInvariant()}{(map.Regions[r].Group != r ? $", joined through water to region {map.Regions[r].Group}" : "")}");
        using var raw = new MemoryStream();
        clock.Restart();
        map.Save(raw);
        var saveMs = clock.Elapsed.TotalMilliseconds;
        using var packed = new MemoryStream();
        clock.Restart();
        using (var brotli = new BrotliStream(packed, CompressionLevel.Optimal, leaveOpen: true)) brotli.Write(raw.GetBuffer(), 0, (int)raw.Length);
        var packMs = clock.Elapsed.TotalMilliseconds;
        raw.Position = 0;
        clock.Restart();
        var back = AirMap.Load(raw);
        Console.WriteLine($"  saved: {Text.Mb(raw.Length)} raw ({saveMs:N0} ms to write, {clock.Elapsed.TotalMilliseconds:N0} ms to read back), {Text.Mb(packed.Length)} after Brotli ({packMs:N0} ms); read back the same: {back.PlaceCount == map.PlaceCount && back.Regions.SequenceEqual(map.Regions)}");
        return 0;
    }

    private static string Share(long part, long whole) => whole == 0 ? "-" : string.Create(CultureInfo.InvariantCulture, $"{100.0 * part / whole:0.00}%");
}
