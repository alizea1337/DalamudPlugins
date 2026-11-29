using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using Lumina.Excel.Sheets;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Air;

namespace NavLab;

/// <summary>A place a player wants to get to: a gathering node, a spot to fish from, a spot to spear fish at.</summary>
public readonly record struct AirTarget(Vector3 At, string Kind, uint Id);

/// <summary>What the flight map commands share: reading their arguments, a zone's aetherytes and targets, drawing a map.</summary>
public static class AirLab
{
    /// <summary>The zones the flight map has to prove itself on.</summary>
    public const string Proving = "1237,1237@47A2B,1191,401,402,400,613,614,961,1192,958,156,398,816,1187,129";

    public static float Number(string[] args, string name, float fallback)
    {
        var at = Array.IndexOf(args, name);
        if (at < 0) return fallback;
        if (at + 1 >= args.Length || !float.TryParse(args[at + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            throw new BenchException($"{name} takes a number.");
        return value;
    }

    public static AirSettings Settings(string[] args)
    {
        var standard = new AirSettings();
        return standard with
        {
            Cell = Number(args, "--cell", standard.Cell),
            Widen = (int)Number(args, "--widen", standard.Widen),
            Margin = Number(args, "--margin", standard.Margin),
            MinGap = Number(args, "--gap", standard.MinGap),
            SearchLimit = (int)Number(args, "--limit", standard.SearchLimit),
        };
    }

    public static AirMode Mode(string[] args)
    {
        var at = Array.IndexOf(args, "--mode");
        if (at < 0) return AirMode.Fly;
        return (at + 1 < args.Length ? args[at + 1] : "") switch
        {
            "fly" => AirMode.Fly,
            "dive" => AirMode.Dive,
            "either" => AirMode.Either,
            _ => throw new BenchException("--mode takes fly, dive or either."),
        };
    }

    /// <summary>A zone named as <c>1237</c> or, with one of its stages, <c>1237@47A2B</c>.</summary>
    public static (ZoneInfo Info, ZoneOptions Options, string Label) Zone(Bench bench, string name, string[] args)
    {
        var parts = name.Split('@');
        var info = bench.Need(parts[0]);
        var options = SceneCommand.Options(args);
        if (parts.Length > 1)
        {
            if (!uint.TryParse(parts[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var stage)) throw new BenchException($"\"{parts[1]}\" is not a stage key.");
            options = options with { Stage = stage };
        }
        return (info, options, options.Stage is { } s ? $"{info.Name} (stage {s:X})" : info.Name);
    }

    public static Vector3 Point(string[] args, int at)
    {
        if (at + 2 >= args.Length
            || !float.TryParse(args[at], NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
            || !float.TryParse(args[at + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y)
            || !float.TryParse(args[at + 2], NumberStyles.Float, CultureInfo.InvariantCulture, out var z))
            throw new BenchException("A point is three numbers: x y z.");
        return new Vector3(x, y, z);
    }

    public static string Show(Vector3 v) => string.Create(CultureInfo.InvariantCulture, $"({v.X:0.0}, {v.Y:0.0}, {v.Z:0.0})");
    public static string Mb(long bytes) => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1048576.0:0.0} MB");

    /// <summary>
    /// Where the aetherytes of a territory stand (the big crystals one teleports to), from the game's own sheets:
    /// the aetheryte's own position where the sheets have it, else its marker on the zone's map, which has no
    /// height (NaN here; <see cref="Stand"/> finds one).
    /// </summary>
    public static List<Vector3> Aetherytes(Bench bench, uint territory)
    {
        var result = new List<Vector3>();
        foreach (var row in bench.Game.GetExcelSheet<Aetheryte>()!)
        {
            if (!row.IsAetheryte || row.Territory.RowId != territory) continue;
            if (row.Level.Count > 0 && row.Level[0].RowId != 0 && row.Level[0].ValueNullable is { } level)
            {
                result.Add(new Vector3(level.X, level.Y, level.Z));
                continue;
            }
            if (row.Territory.ValueNullable?.Map.ValueNullable is not { } map) continue;
            var markers = bench.Game.GetSubrowExcelSheet<MapMarker>()!;
            if (!markers.HasRow(map.MapMarkerRange)) continue;
            foreach (var m in markers.GetRow(map.MapMarkerRange))
            {
                if (m.DataType != 3 || m.DataKey.RowId != row.RowId) continue;
                var c = map.SizeFactor / 100f;
                result.Add(new Vector3((m.X - 1024f) / c - map.OffsetX, float.NaN, (m.Y - 1024f) / c - map.OffsetY));
                break;
            }
        }
        return result;
    }

    /// <summary>
    /// Builds a zone's map as the plugin would: the whole of it first, then only what belongs to the zone's
    /// aetherytes and targets (<see cref="Seeds"/>), unless <c>--whole</c> is given or the zone has none.
    /// </summary>
    /// <param name="planMs">How long making the search's rough plan of the map took, on top of the builder's own time.</param>
    public static AirMap Build(Bench bench, uint territory, ZoneScene scene, string[] args, out AirBuildStats stats, out double planMs)
    {
        var map = AirMapBuilder.Build(scene, Settings(args), args.Contains("--whole") ? null : Seeds(bench, territory), out stats);
        var clock = Stopwatch.StartNew();
        map.Prepare();
        planMs = clock.Elapsed.TotalMilliseconds;
        return map;
    }

    /// <summary>
    /// The points a zone's map is kept for (<see cref="AirMap.Keep"/>): its aetherytes, as far as their height is
    /// known, and the gathering nodes and fishing spots Provenance knows there.
    /// </summary>
    public static List<Vector3> Seeds(Bench bench, uint territory)
    {
        var seeds = Aetherytes(bench, territory).Where(a => !float.IsNaN(a.Y)).ToList();
        seeds.AddRange(Targets(bench, territory).Select(t => t.At));
        return seeds;
    }

    /// <summary>
    /// A free position at an aetheryte, to start paths from. Where the aetheryte's height is not known, the lowest
    /// free space of the zone's main region over its spot (or the columns round it) stands in for it; failing
    /// that, of the largest region there.
    /// </summary>
    public static bool Stand(AirMap map, Vector3 aetheryte, int main, out Vector3 free)
    {
        if (!float.IsNaN(aetheryte.Y)) return map.Snap(aetheryte, AirMode.Fly, out free);
        free = default;
        var stretches = new List<AirInterval>();
        var cx = (int)MathF.Floor((aetheryte.X - map.Origin.X) / map.Settings.Cell);
        var cz = (int)MathF.Floor((aetheryte.Z - map.Origin.Y) / map.Settings.Cell);
        var best = -1;
        for (var ring = 0; ring <= 8; ring++)
            for (var z = cz - ring; z <= cz + ring; z++)
                for (var x = cx - ring; x <= cx + ring; x++)
                {
                    map.Column(x, z, stretches);
                    foreach (var s in stretches)
                    {
                        var weight = s.Region == main ? int.MaxValue : map.Regions[s.Region].Places;
                        if (s.Medium != AirMedium.Air || (best >= 0 && weight <= best)) continue;
                        best = weight;
                        free = new Vector3(map.Origin.X + (x + 0.5f) * map.Settings.Cell, s.Low, map.Origin.Y + (z + 0.5f) * map.Settings.Cell);
                    }
                }
        return best >= 0;
    }

    private static string? resources;

    /// <summary>The plugin's shipped tables (<c>plugins/Provenance/Resources</c>), looked for upwards from where the bench runs.</summary>
    private static string Resources()
    {
        if (resources != null) return resources;
        foreach (var start in new[] { Environment.GetEnvironmentVariable("NAVLAB_REPO") ?? "", Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
            for (var folder = start.Length > 0 ? new DirectoryInfo(start) : null; folder != null; folder = folder.Parent)
            {
                var candidate = Path.Combine(folder.FullName, "plugins", "Provenance", "Resources");
                if (File.Exists(Path.Combine(candidate, "nodes.json"))) return resources = candidate;
            }
        throw new BenchException("plugins/Provenance/Resources was not found: run the bench from inside the repository, or name the repository in NAVLAB_REPO.");
    }

    private static Dictionary<uint, List<AirTarget>>? targets;

    /// <summary>The gathering nodes and fishing spots Provenance knows in a territory (its <c>nodes.json</c> and <c>fishspots.json</c>).</summary>
    public static List<AirTarget> Targets(Bench bench, uint territory)
    {
        if (targets == null)
        {
            targets = new Dictionary<uint, List<AirTarget>>();
            var all = targets;
            void Add(uint zone, AirTarget target)
            {
                if (!all.TryGetValue(zone, out var list)) all[zone] = list = new List<AirTarget>();
                list.Add(target);
            }
            var points = bench.Game.GetExcelSheet<GatheringPoint>()!;
            using (var nodes = JsonDocument.Parse(File.ReadAllText(Path.Combine(Resources(), "nodes.json"))))
                foreach (var entry in nodes.RootElement.GetProperty("points").EnumerateObject())
                {
                    if (!uint.TryParse(entry.Name, out var id) || points.GetRowOrDefault(id) is not { } point || point.TerritoryType.RowId == 0) continue;
                    foreach (var p in entry.Value.EnumerateArray())
                        Add(point.TerritoryType.RowId, new AirTarget(new Vector3(p[0].GetSingle(), p[1].GetSingle(), p[2].GetSingle()), "node", id));
                }
            using (var spots = JsonDocument.Parse(File.ReadAllText(Path.Combine(Resources(), "fishspots.json"))))
                foreach (var entry in spots.RootElement.GetProperty("spots").EnumerateObject())
                {
                    if (!uint.TryParse(entry.Name, out var id)) continue;
                    var zone = entry.Value.GetProperty("territory").GetUInt32();
                    var kind = entry.Value.GetProperty("spear").GetBoolean() ? "spear" : "fish";
                    if (!entry.Value.TryGetProperty("stand", out var stands)) continue;
                    foreach (var p in stands.EnumerateArray())
                        Add(zone, new AirTarget(new Vector3(p[0].GetSingle(), p[1].GetSingle(), p[2].GetSingle()), kind, id));
                }
        }
        return targets.TryGetValue(territory, out var found) ? found : new List<AirTarget>();
    }

    /// <summary>
    /// The map from above, north at the top, one pixel a column. Where the chosen region has free space: its floor,
    /// lighter the higher, shaded by slope; tinted blue where that region's air lies over water one can dive into.
    /// Free space of other regions only: orange (air) or dark blue (water). Nothing free at all: almost black.
    /// </summary>
    public static byte[] Picture(AirMap map, int region, out int width, out int height)
    {
        (width, height) = map.Size;
        var floor = new float[width * height];
        var kind = new byte[width * height]; // 0 nothing, 1 the region, 2 other air, 3 other water, +4 water under the region's air
        var stretches = new List<AirInterval>();
        for (var z = 0; z < height; z++)
            for (var x = 0; x < width; x++)
            {
                map.Column(x, z, stretches);
                var at = z * width + x;
                floor[at] = float.NaN;
                foreach (var s in stretches)
                {
                    if (s.Region == region)
                    {
                        if (kind[at] != 1) floor[at] = s.Low;
                        kind[at] = (byte)(1 | kind[at] & 4);
                    }
                    else if ((kind[at] & 3) != 1)
                    {
                        if (s.Medium == AirMedium.Water) kind[at] |= 4;
                        if ((kind[at] & 3) == 0 || (kind[at] & 3) == 3) kind[at] = (byte)(kind[at] & 4 | (s.Medium == AirMedium.Water ? 3 : 2));
                        if (float.IsNaN(floor[at])) floor[at] = s.Low;
                    }
                }
            }

        var known = floor.Where((f, i) => (kind[i] & 3) == 1).ToArray();
        Array.Sort(known);
        float low = known.Length == 0 ? 0 : known[(int)(known.Length * 0.01)], high = known.Length == 0 ? 1 : known[Math.Min(known.Length - 1, (int)(known.Length * 0.99))];
        var span = MathF.Max(high - low, 0.001f);
        var rgb = new byte[width * height * 3];
        for (var z = 0; z < height; z++)
            for (var x = 0; x < width; x++)
            {
                var at = z * width + x;
                Vector3 colour;
                switch (kind[at] & 3)
                {
                    case 1:
                        var h = floor[at];
                        var west = x > 0 && (kind[at - 1] & 3) == 1 ? floor[at - 1] : h;
                        var north = z > 0 && (kind[at - width] & 3) == 1 ? floor[at - width] : h;
                        var light = Math.Clamp(1 + (h - west + (h - north)) / map.Settings.Cell * 0.2f, 0.6f, 1.3f);
                        colour = new Vector3(0.25f + 0.65f * Math.Clamp((h - low) / span, 0, 1)) * light;
                        if ((kind[at] & 4) != 0) colour = Vector3.Lerp(colour, new Vector3(0.15f, 0.45f, 0.95f), 0.45f);
                        break;
                    case 2: colour = new Vector3(0.85f, 0.45f, 0.10f); break;
                    case 3: colour = new Vector3(0.05f, 0.15f, 0.55f); break;
                    default: colour = new Vector3(0.10f, 0.03f, 0.05f); break;
                }
                rgb[at * 3] = (byte)(Math.Clamp(colour.X, 0, 1) * 255);
                rgb[at * 3 + 1] = (byte)(Math.Clamp(colour.Y, 0, 1) * 255);
                rgb[at * 3 + 2] = (byte)(Math.Clamp(colour.Z, 0, 1) * 255);
            }
        return rgb;
    }

    public static void Dot(byte[] rgb, int width, int height, AirMap map, Vector3 at, int radius, (byte R, byte G, byte B) colour)
    {
        var cx = (int)MathF.Floor((at.X - map.Origin.X) / map.Settings.Cell);
        var cz = (int)MathF.Floor((at.Z - map.Origin.Y) / map.Settings.Cell);
        for (var z = cz - radius; z <= cz + radius; z++)
            for (var x = cx - radius; x <= cx + radius; x++)
            {
                if ((uint)x >= (uint)width || (uint)z >= (uint)height) continue;
                var i = (z * width + x) * 3;
                rgb[i] = colour.R;
                rgb[i + 1] = colour.G;
                rgb[i + 2] = colour.B;
            }
    }

    public static void Line(byte[] rgb, int width, int height, AirMap map, Vector3 from, Vector3 to, (byte R, byte G, byte B) colour)
    {
        var steps = Math.Max(1, (int)(Vector3.Distance(from, to) / map.Settings.Cell * 2));
        for (var s = 0; s <= steps; s++) Dot(rgb, width, height, map, Vector3.Lerp(from, to, (float)s / steps), 0, colour);
    }

    public static void Draw(byte[] rgb, int width, int height, AirMap map, AirPath path)
    {
        for (var i = 1; i < path.Points.Count; i++)
            Line(rgb, width, height, map, path.Points[i - 1].Position, path.Points[i].Position, path.Points[i].Medium == AirMedium.Water ? ((byte)0, (byte)255, (byte)255) : ((byte)255, (byte)235, (byte)0));
        foreach (var p in path.Points) Dot(rgb, width, height, map, p.Position, 1, (255, 140, 0));
        if (path.Points.Count == 0) return;
        Dot(rgb, width, height, map, path.Points[0].Position, 2, (0, 255, 0));
        Dot(rgb, width, height, map, path.Points[^1].Position, 2, (255, 0, 0));
    }

    /// <summary>The region of air most of the points snap into; the largest region of air where none does.</summary>
    public static int MainRegion(AirMap map, List<Vector3> points)
    {
        var votes = new Dictionary<int, int>();
        foreach (var a in points)
            if (map.Snap(a, AirMode.Fly, out var free)) votes[map.RegionAt(free)] = votes.GetValueOrDefault(map.RegionAt(free)) + 1;
        if (votes.Count > 0) return votes.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key).First().Key;
        for (var r = 0; r < map.Regions.Count; r++)
            if (map.Regions[r].Medium == AirMedium.Air) return r;
        return 0;
    }
}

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
        Console.WriteLine($"  memory: the whole map holds {AirLab.Mb(map.MemoryBytes)} by its own count, {AirLab.Mb(held)} measured; the builder's span lists peaked at {AirLab.Mb(stats.PeakBytes)}");
        var (w, d) = map.Size;
        Console.WriteLine($"  grid: {w} × {d} = {map.ColumnCount:N0} columns of {settings.Cell} yalms, from {AirLab.Show(map.Bounds.Min)} to {AirLab.Show(map.Bounds.Max)}; scene bounds {AirLab.Show(scene.Bounds.Min)} to {AirLab.Show(scene.Bounds.Max)}");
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
            Console.WriteLine($"    {r,4}: {map.Regions[r].Places,9:N0} places of {map.Regions[r].Medium.ToString().ToLowerInvariant()}, {AirLab.Show(boxes[r].Min)} to {AirLab.Show(boxes[r].Max)}"
                + $"{(map.Regions[r].Group != r ? $", joined through water to region {map.Regions[r].Group}" : "")}{(r == main ? "  <- the zone" : "")}");
        Console.WriteLine("    columns by how many free stretches they have (0, 1, 2, … 7 or more): " + string.Join(", ", perColumn.Select(n => n.ToString("N0"))));
        Console.WriteLine("    columns by how many solid spans they have (0, 1, 2, … 7 or more): " + string.Join(", ", stats.SpansPerColumn.Select(n => n.ToString("N0"))));
        Console.WriteLine($"    regions of fewer than {settings.SnapRegion} places: {map.Regions.Count(r => r.Places < settings.SnapRegion):N0} with {map.Regions.Where(r => r.Places < settings.SnapRegion).Sum(r => (long)r.Places):N0} places in all");

        var seeds = AirLab.Seeds(bench, info.Territory);
        var clock = Stopwatch.StartNew();
        var whole = map;
        map = whole.Keep(seeds);
        Console.WriteLine($"  kept for the zone's {seeds.Count:N0} aetherytes and targets ({clock.Elapsed.TotalMilliseconds:N0} ms): {map.Regions.Count:N0} regions, {map.PlaceCount:N0} places in {map.Size.X} × {map.Size.Z} = {map.ColumnCount:N0} columns, {AirLab.Mb(map.MemoryBytes)}"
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
        Console.WriteLine($"  saved: {AirLab.Mb(raw.Length)} raw ({saveMs:N0} ms to write, {clock.Elapsed.TotalMilliseconds:N0} ms to read back), {AirLab.Mb(packed.Length)} after Brotli ({packMs:N0} ms); read back the same: {back.PlaceCount == map.PlaceCount && back.Regions.SequenceEqual(map.Regions)}");
        return 0;
    }

    private static string Share(long part, long whole) => whole == 0 ? "-" : string.Create(CultureInfo.InvariantCulture, $"{100.0 * part / whole:0.00}%");
}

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
        Console.WriteLine($"  start {AirLab.Show(from)} -> {(hasStart ? $"{AirLab.Show(start)}, {Vector3.Distance(from, start):0.0} away, region {map.RegionAt(start)}" : "nothing free near it")}");
        Console.WriteLine($"  goal  {AirLab.Show(to)} -> {(hasGoal ? $"{AirLab.Show(goal)}, {Vector3.Distance(to, goal):0.0} away, region {map.RegionAt(goal)}" : "nothing free near it")}");
        if (!hasStart || !hasGoal) return 1;

        map.Find(start, goal, mode); // once to warm up
        var clock = Stopwatch.StartNew();
        var path = map.Find(start, goal, mode);
        var ms = clock.Elapsed.TotalMilliseconds;
        Console.WriteLine($"  {path.End}{(path.Complete ? "" : ": " + path.Reason)} in {ms:0.00} ms, {path.Settled:N0} places settled");
        if (path.Complete)
        {
            Console.WriteLine($"  {path.Points.Count} corners, {path.Length:N1} yalms ({Vector3.Distance(start, goal):N1} as the crow flies)");
            foreach (var p in path.Points) Console.WriteLine($"    {AirLab.Show(p.Position)} {p.Medium.ToString().ToLowerInvariant()}");
            var judge = new AirProof(scene);
            var proof = judge.Check(path.Points.Select(p => p.Position).ToList());
            // Where the path is in the inside of the ground, for a closer look (airprobe).
            var shown = 0;
            for (var i = 1; i < path.Points.Count && shown < 6; i++)
            {
                Vector3 p = path.Points[i - 1].Position, q = path.Points[i].Position;
                var steps = Math.Max(1, (int)MathF.Ceiling(Vector3.Distance(p, q) / 2f));
                for (var s = 0; s <= steps && shown < 6; s++)
                    if (judge.Under(Vector3.Lerp(p, q, (float)s / steps)) == 1 && shown++ < 6) Console.WriteLine($"    in the inside of the ground: {AirLab.Show(Vector3.Lerp(p, q, (float)s / steps))} on leg {i}");
            }
            Console.WriteLine($"  against the triangles: {proof.Crossings} legs through something solid, nearest solid {proof.Clearance:0.00} yalms{(proof.Clearance >= 3 ? " or more" : "")}, "
                + $"{proof.UnderGround} points in the inside of the ground, {proof.Roofed} on a level under another{(proof.Crossings > 0 || proof.Clearance < 1 ? "; worst at " + AirLab.Show(proof.Worst) : "")}");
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

/// <summary>Measures the flight map against its targets on one zone or many.</summary>
public sealed class AirBenchCommand : ICommand
{
    public string Name => "airbench";

    public string Help => "airbench <territory[@STAGE],...|proving> [--pairs N] [--misses N] [--cell N] [--widen N] [--margin N] [--gap N]\n"
        + "For each zone: build time and memory; N requests (1,000 unless given) from the zone's aetherytes to the\n"
        + "gathering nodes and fishing spots Provenance knows, topped up with pairs of random points in the main\n"
        + "region (always the same ones); search times; every path checked against the zone's triangles (legs through\n"
        + "something solid, the nearest it comes to anything solid, points under the ground); and the share of the\n"
        + "targets that can be reached by air from an aetheryte, with the misses listed. \"proving\" is the list of\n"
        + "zones the map has to prove itself on.";

    private sealed record Request(Vector3 From, Vector3 To, AirMode Mode, string Kind);

    public int Run(string[] args, Bench bench)
    {
        if (args.Length == 0) throw new BenchException("airbench <territory,...|proving> [--pairs N]");
        var pairs = (int)AirLab.Number(args, "--pairs", 1000);
        var showMisses = (int)AirLab.Number(args, "--misses", 12);
        var settings = AirLab.Settings(args);
        var names = (args[0] == "proving" ? AirLab.Proving : args[0]).Split(',', StringSplitOptions.RemoveEmptyEntries);
        var summary = new List<string>();
        var failed = false;
        foreach (var name in names)
        {
            var (info, options, label) = AirLab.Zone(bench, name, args);
            var scene = bench.Load(info.Territory, options);
            AirMapBuilder.Build(scene, settings);
            AirLab.Seeds(bench, info.Territory);
            GC.Collect();
            var before = GC.GetTotalMemory(true);
            var map = AirLab.Build(bench, info.Territory, scene, args, out var stats, out var planMs);
            var held = GC.GetTotalMemory(true) - before;
            var buildMs = stats.TotalMs + planMs;
            using var raw = new MemoryStream();
            map.Save(raw);
            using var packed = new MemoryStream();
            using (var brotli = new BrotliStream(packed, CompressionLevel.Optimal, leaveOpen: true)) brotli.Write(raw.GetBuffer(), 0, (int)raw.Length);

            Console.WriteLine($"{info.Territory} {label}: {scene.TriangleCount:N0} triangles");
            Console.WriteLine($"  build {buildMs:N0} ms (triangles into columns {stats.RasterMs:N0}, facing rule {stats.ClassifyMs:N0}, widening {stats.WidenMs:N0}, water and margins {stats.FinishMs:N0}, keeping {stats.Kept:N0} of {stats.Places:N0} places {stats.KeepMs:N0}, regions {stats.RegionMs:N0}, rough plan in {map.PartCount:N0} parts {planMs:N0}); map {AirLab.Mb(Math.Max(held, map.MemoryBytes))} in memory, {AirLab.Mb(raw.Length)} saved, {AirLab.Mb(packed.Length)} after Brotli; {map.ColumnCount:N0} columns, {map.PlaceCount:N0} places, {map.Regions.Count:N0} regions; builder's peak {AirLab.Mb(stats.PeakBytes)}");

            var aetherytes = AirLab.Aetherytes(bench, info.Territory);
            var targets = AirLab.Targets(bench, info.Territory);
            var main = AirLab.MainRegion(map, AirLab.Seeds(bench, info.Territory));
            var starts = new List<Vector3>();
            foreach (var a in aetherytes)
                if (AirLab.Stand(map, a, main, out var free)) starts.Add(free);
                else Console.WriteLine($"  aetheryte at {AirLab.Show(a)}: nothing free within {settings.SnapReach} yalms");
            if (starts.Count == 0 && targets.Count > 0)
            {
                // A zone without an aetheryte (one arrives there another way): the target nearest the middle of all targets stands in.
                var middle = targets.Aggregate(Vector3.Zero, (sum, t) => sum + t.At) / targets.Count;
                foreach (var t in targets.OrderBy(t => Vector3.DistanceSquared(t.At, middle)))
                    if (map.Snap(t.At, AirMode.Fly, out var free) && map.RegionAt(free) == main)
                    {
                        starts.Add(free);
                        Console.WriteLine($"  no aetheryte: paths start at the target nearest the middle of all targets, {AirLab.Show(free)}");
                        break;
                    }
            }

            // Reach: can each target be got to by air from an aetheryte?
            var misses = new List<string>();
            var divedKinds = new SortedDictionary<string, int>();
            int reached = 0, reachedDiving = 0, counted = 0, divedIntoWater = 0;
            var lifts = new List<float>();
            var requests = new List<Request>();
            foreach (var target in targets)
            {
                counted++;
                var hit = false;
                foreach (var start in starts)
                {
                    if (!map.Snap(target.At, AirMode.Fly, start, out var free)) continue;
                    if (!hit) lifts.Add(Vector3.Distance(target.At, free));
                    hit = true;
                    requests.Add(new Request(start, free, AirMode.Fly, target.Kind));
                }
                if (hit)
                {
                    reached++;
                    continue;
                }
                var dived = false;
                foreach (var start in starts)
                {
                    if (!map.Snap(target.At, AirMode.Either, start, out var free)) continue;
                    dived = true;
                    requests.Add(new Request(start, free, AirMode.Either, target.Kind));
                }
                if (dived)
                {
                    reachedDiving++;
                    divedKinds[target.Kind] = divedKinds.GetValueOrDefault(target.Kind) + 1;
                    if (map.Snap(target.At, AirMode.Either, out var wet) && map.Regions[map.RegionAt(wet)].Medium == AirMedium.Water) divedIntoWater++;
                    continue;
                }
                var why = !map.Snap(target.At, AirMode.Either, out var other) ? $"nothing free within {settings.SnapReach} yalms"
                    : $"nearest free space is {Vector3.Distance(target.At, other):0.0} away at {AirLab.Show(other)} in region {map.RegionAt(other)} ({map.Regions[map.RegionAt(other)].Places:N0} places of {map.Regions[map.RegionAt(other)].Medium.ToString().ToLowerInvariant()})";
                misses.Add($"{target.Kind} {target.Id} at {AirLab.Show(target.At)}: {why}");
            }
            if (counted > 0)
            {
                lifts.Sort();
                Console.WriteLine($"  reach: {reached} of {counted} targets by air from an aetheryte ({100.0 * reached / counted:0.0}%), {reachedDiving} more by diving too, {misses.Count} missed"
                    + (lifts.Count > 0 ? $"; a reached target is {lifts[lifts.Count / 2]:0.0} yalms from its free position in the middle case, {lifts[^1]:0.0} at most" : ""));
                if (reachedDiving > 0)
                    Console.WriteLine($"    by diving only: {string.Join(", ", divedKinds.Select(kv => $"{kv.Value} {kv.Key}"))}; {divedIntoWater} of them have water as their nearest free space, the others air that only a dive leads to");
                foreach (var miss in misses.Take(showMisses)) Console.WriteLine("    miss: " + miss);
                if (misses.Count > showMisses) Console.WriteLine($"    … and {misses.Count - showMisses} more");
            }
            else Console.WriteLine("  reach: Provenance knows no targets here");

            // The requests: aetheryte to target, evenly thinned to at most three quarters of the lot, then random pairs.
            var real = Math.Min(requests.Count, pairs * 3 / 4);
            var chosen = new List<Request>();
            for (var i = 0; i < real; i++) chosen.Add(requests[(int)((long)i * requests.Count / real)]);
            var random = new Random(20261129);
            var stretches = new List<AirInterval>();
            var (columnsX, columnsZ) = map.Size;
            Vector3? Anywhere()
            {
                for (var tries = 0; tries < 100_000; tries++)
                {
                    int x = random.Next(columnsX), z = random.Next(columnsZ);
                    map.Column(x, z, stretches);
                    foreach (var s in stretches)
                    {
                        if (s.Region != main) continue;
                        // Mostly near the floor, where one flies; now and then high up.
                        var room = MathF.Min(s.High - s.Low, random.Next(4) == 0 ? 120 : 25);
                        return new Vector3(map.Origin.X + (x + 0.1f + 0.8f * random.NextSingle()) * settings.Cell, s.Low + room * random.NextSingle(), map.Origin.Y + (z + 0.1f + 0.8f * random.NextSingle()) * settings.Cell);
                    }
                }
                return null;
            }
            while (chosen.Count < pairs)
            {
                if (Anywhere() is not { } a || Anywhere() is not { } b) break;
                chosen.Add(new Request(a, b, AirMode.Fly, "random"));
            }

            var proofClock = Stopwatch.StartNew();
            var proof = new AirProof(scene);
            var proofMs = proofClock.Elapsed.TotalMilliseconds;
            var times = new List<double>();
            var settled = new List<int>();
            var reasons = new Dictionary<AirReason, int>();
            int complete = 0, crossings = 0, crossedPaths = 0, underGround = 0, underGroundPaths = 0, roofed = 0, roofedPaths = 0, mapFaults = 0, close = 0, corners = 0, mostCorners = 0, direct = 0;
            var nearest = float.PositiveInfinity;
            double detour = 0;
            string? worst = null;
            (double Ms, Request Request)? slowest = null;
            foreach (var request in chosen) map.Find(request.From, request.To, request.Mode); // once through to warm up and to grow the search's lists
            foreach (var request in chosen)
            {
                var clock = Stopwatch.StartNew();
                var path = map.Find(request.From, request.To, request.Mode);
                var ms = clock.Elapsed.TotalMilliseconds;
                times.Add(ms);
                settled.Add(path.Settled);
                if (slowest == null || ms > slowest.Value.Ms) slowest = (ms, request);
                if (!path.Complete)
                {
                    reasons[path.Reason] = reasons.GetValueOrDefault(path.Reason) + 1;
                    continue;
                }
                complete++;
                if (path.Settled == 0) direct++;
                corners += path.Points.Count;
                mostCorners = Math.Max(mostCorners, path.Points.Count);
                detour += path.Length / MathF.Max(Vector3.Distance(request.From, request.To), 0.01f);
                for (var i = 1; i < path.Points.Count; i++)
                {
                    if (path.Points[i - 1].Medium != path.Points[i].Medium || map.Clear(path.Points[i - 1].Position, path.Points[i].Position)) continue;
                    if (mapFaults++ == 0) Console.WriteLine($"    not free on the map: leg {i} of {request.From} -> {request.To}: {path.Points[i - 1].Position} -> {path.Points[i].Position}, regions {map.RegionAt(path.Points[i - 1].Position)} and {map.RegionAt(path.Points[i].Position)}");
                }
                var check = proof.Check(path.Points.Select(p => p.Position).ToList());
                crossings += check.Crossings;
                if (check.Crossings > 0) crossedPaths++;
                underGround += check.UnderGround;
                if (check.UnderGround > 0) underGroundPaths++;
                roofed += check.Roofed;
                if (check.Roofed > 0) roofedPaths++;
                if (check.Clearance < 1) close++;
                if (check.Clearance < nearest || (check.Crossings > 0 && worst == null))
                {
                    nearest = MathF.Min(nearest, check.Clearance);
                    if (check.Crossings > 0 || check.Clearance < 1) worst = $"{request.Kind} {AirLab.Show(request.From)} -> {AirLab.Show(request.To)}: {check.Crossings} crossings, nearest {check.Clearance:0.00} at {AirLab.Show(check.Worst)}";
                }
                if (check.UnderGround > 0 && worst == null) worst = $"{request.Kind} {AirLab.Show(request.From)} -> {AirLab.Show(request.To)}: {check.UnderGround} points in the inside of the ground";
            }

            if (chosen.Count == 0)
            {
                Console.WriteLine("  no requests: the main region has no free space");
                continue;
            }
            times.Sort();
            settled.Sort();
            double median = times[times.Count / 2], p99 = times[Math.Min(times.Count - 1, (int)(times.Count * 0.99))], max = times[^1];
            Console.WriteLine($"  requests: {chosen.Count} ({real} aetheryte to target, {chosen.Count - real} random); complete {complete} ({direct} of them one straight leg), "
                + (reasons.Count == 0 ? "none without a route" : "no route: " + string.Join(", ", reasons.OrderBy(kv => kv.Key).Select(kv => $"{kv.Value} {kv.Key}"))));
            Console.WriteLine($"  search: median {median:0.000} ms, 90th {times[(int)(times.Count * 0.9)]:0.00} ms, 99th {p99:0.00} ms, slowest {max:0.00} ms; places settled: median {settled[settled.Count / 2]:N0}, most {settled[^1]:N0}");
            if (slowest is { } slow) Console.WriteLine($"    slowest: {slow.Request.Kind} {AirLab.Show(slow.Request.From)} -> {AirLab.Show(slow.Request.To)}");
            if (complete > 0)
                Console.WriteLine($"  paths: {(double)corners / complete:0.0} corners in the mean, {mostCorners} at most; {detour / complete:0.000} times the straight distance in the mean");
            Console.WriteLine($"  safety against the triangles ({proof.SolidTriangles:N0} solid, sorted in {proofMs:N0} ms): {crossings} legs through something solid on {crossedPaths} paths; nearest any path comes to solid: {nearest:0.00} yalms{(nearest >= 3 ? " or more" : "")}, "
                + $"{close} paths nearer than 1; points in the inside of the ground: {underGround} on {underGroundPaths} paths; points on a level under another: {roofed} on {roofedPaths} paths; legs the map itself calls not free: {mapFaults}");
            if (worst != null) Console.WriteLine("    worst: " + worst);

            var limit = scene.TriangleCount >= 3_000_000 ? 5000 : 2000;
            var memory = Math.Max(held, map.MemoryBytes);
            var verdicts = new List<string>
            {
                Verdict(buildMs < limit, $"build {buildMs / 1000:0.00} s (< {limit / 1000} s)"),
                Verdict(memory < 40L << 20 && raw.Length < 10L << 20, $"memory {AirLab.Mb(memory)} (< 40), file {AirLab.Mb(raw.Length)} (< 10)"),
                Verdict(median < 10 && p99 < 150 && max < 500, $"search {median:0.00} / {p99:0.0} / {max:0.0} ms (< 10 / 150 / 500)"),
                Verdict(crossings == 0 && close == 0 && underGround == 0 && mapFaults == 0, $"safety {crossings} crossings, nearest {nearest:0.00}, {underGround} under ground"),
            };
            if (counted > 0) verdicts.Add($"reach {100.0 * reached / counted:0.0}% (+{reachedDiving} diving, {misses.Count} missed)");
            Console.WriteLine("  " + string.Join("; ", verdicts));
            summary.Add($"{info.Territory,5} {label,-34} {string.Join("; ", verdicts)}");
            failed |= verdicts.Any(v => v.StartsWith("FAIL"));
            Console.WriteLine();
        }
        if (summary.Count > 1)
            foreach (var line in summary) Console.WriteLine(line);
        return failed ? 1 : 0;
    }

    private static string Verdict(bool pass, string what) => (pass ? "pass " : "FAIL ") + what;
}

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
                hits.Add((y, $"{y,9:0.00}  {at.Origin,-9} {kind,-5} faces {facing,-4} material {material:X} ({Surfaces.Of(material, at.Origin)}) placement {index} key {at.Key:X}, mesh of {mesh.TriangleCount:N0} triangles{(sheet ? ", a sheet" : "")}, box {AirLab.Show(at.Bounds.Min)} to {AirLab.Show(at.Bounds.Max)}"));
            });
        }
        Console.WriteLine($"{info.Territory} {label} at {AirLab.Show(point)}:");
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

/// <summary>Finds where two regions of a zone's flight map come closest, to see what keeps them apart.</summary>
public sealed class AirGapCommand : ICommand
{
    public string Name => "airgap";

    public string Help => "airgap <territory[@STAGE]> <region> <region> [--whole]\n"
        + "The spots where two regions come closest to each other: in one column (one above the other) or in two\n"
        + "columns side by side, with how far apart their free heights are there. What lies between is what keeps\n"
        + "them apart (airprobe shows it).";

    public int Run(string[] args, Bench bench)
    {
        if (args.Length < 3 || !int.TryParse(args[1], out var first) || !int.TryParse(args[2], out var second)) throw new BenchException("airgap <territory> <region> <region>");
        var (info, options, label) = AirLab.Zone(bench, args[0], args);
        var map = AirLab.Build(bench, info.Territory, bench.Load(info.Territory, options), args, out _, out _);
        var (w, d) = map.Size;
        var found = new List<(float Gap, string Text)>();
        List<AirInterval> here = new(), beside = new();
        for (var z = 0; z < d; z++)
            for (var x = 0; x < w; x++)
            {
                map.Column(x, z, here);
                if (!here.Any(s => s.Region == first)) continue;
                var centre = map.Origin + new Vector2(x + 0.5f, z + 0.5f) * map.Settings.Cell;
                for (var side = 0; side < 5; side++)
                {
                    int nx = x + (side == 1 ? 1 : side == 2 ? -1 : 0), nz = z + (side == 3 ? 1 : side == 4 ? -1 : 0);
                    map.Column(nx, nz, beside);
                    foreach (var a in here)
                        foreach (var b in beside)
                        {
                            if (a.Region != first || b.Region != second) continue;
                            var gap = MathF.Max(0, MathF.Max(a.Low - b.High, b.Low - a.High));
                            found.Add((gap, $"{gap,6:0.0} yalms: region {first} is free {a.Low:0.0} to {a.High:0.0} at ({centre.X:0}, {centre.Y:0}), region {second} {b.Low:0.0} to {b.High:0.0} {(side == 0 ? "in the same column" : "in the column beside it")}"));
                        }
                }
            }
        Console.WriteLine($"{info.Territory} {label}: regions {first} and {second} come close at {found.Count:N0} spots");
        foreach (var spot in found.OrderBy(f => f.Gap).ThenBy(f => f.Text, StringComparer.Ordinal).Take(15)) Console.WriteLine("  " + spot.Text);

        // The thinnest wall between the two at one height: from every column where the first region is free
        // somewhere between the two heights, outwards through columns where neither is, to the second region.
        var windowAt = Array.IndexOf(args, "--between");
        if (windowAt < 0 || windowAt + 2 >= args.Length) return 0;
        float low = float.Parse(args[windowAt + 1], CultureInfo.InvariantCulture), high = float.Parse(args[windowAt + 2], CultureInfo.InvariantCulture);
        var kind = new byte[w * d];
        for (var z = 0; z < d; z++)
            for (var x = 0; x < w; x++)
            {
                map.Column(x, z, here);
                foreach (var s in here)
                {
                    if (s.High < low || s.Low > high) continue;
                    if (s.Region == first) kind[z * w + x] |= 1;
                    if (s.Region == second) kind[z * w + x] |= 2;
                }
            }
        var steps = new int[w * d];
        var from = new int[w * d];
        Array.Fill(steps, int.MaxValue);
        var queue = new LinkedList<int>();
        for (var i = 0; i < kind.Length; i++)
            if ((kind[i] & 1) != 0)
            {
                steps[i] = 0;
                from[i] = -1;
                queue.AddLast(i);
            }
        var end = -1;
        while (queue.Count > 0)
        {
            var at = queue.First!.Value;
            queue.RemoveFirst();
            if ((kind[at] & 2) != 0)
            {
                end = at;
                break;
            }
            foreach (var next in new[] { at % w > 0 ? at - 1 : -1, at % w < w - 1 ? at + 1 : -1, at >= w ? at - w : -1, at < w * (d - 1) ? at + w : -1 })
            {
                if (next < 0) continue;
                var cost = steps[at] + ((kind[next] & 2) != 0 ? 0 : 1);
                if (cost >= steps[next]) continue;
                steps[next] = cost;
                from[next] = at;
                if (cost == steps[at]) queue.AddFirst(next);
                else queue.AddLast(next);
            }
        }
        if (end < 0)
        {
            Console.WriteLine($"  between heights {low} and {high}: no way from one to the other");
            return 0;
        }
        Console.WriteLine($"  between heights {low} and {high}: the thinnest wall is {steps[end]} columns; through it:");
        for (var at = end; at >= 0 && steps[at] >= 0; at = from[at])
        {
            var centre = map.Origin + new Vector2(at % w + 0.5f, at / w + 0.5f) * map.Settings.Cell;
            map.Column(at % w, at / w, here);
            Console.WriteLine($"    ({centre.X:0}, {centre.Y:0}): " + (here.Count == 0 ? "nothing free" : string.Join(", ", here.Select(s => $"{s.Low:0.0} to {s.High:0.0} (region {s.Region})"))));
            if (steps[at] == 0) break;
        }
        return 0;
    }
}
