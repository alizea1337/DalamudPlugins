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
            Fine = Number(args, "--fine", standard.Fine),
            FineMargin = Number(args, "--fine-margin", standard.FineMargin),
            FineGap = Number(args, "--fine-gap", standard.FineGap),
            FineGain = Number(args, "--fine-gain", standard.FineGain),
            FineReach = Number(args, "--fine-reach", standard.FineReach),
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
    /// Builds a map for the flight benchmarks from the zone's aetherytes and targets (<see cref="Seeds"/>),
    /// unless <c>--whole</c> is given or the zone has none.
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
