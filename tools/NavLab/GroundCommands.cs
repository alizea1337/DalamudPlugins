using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Ground;

namespace NavLab;

/// <summary>Builds a whole zone's ground map and prints what it cost.</summary>
public sealed class GroundCommand : ICommand
{
    public string Name => "ground";

    public string Help => "ground <territory|list> [--tile N[,N...]] [--threads N] [--ch H] [--partition P] [stage options]\n"
        + "Builds every tile of the zone that can hold ground and prints: tiles, polygons, time per tile (median, 90th\n"
        + "percentile, worst), the whole zone on one thread and on --threads (half the cores unless given), managed memory\n"
        + "at the peak of each build, tile data raw and after Brotli, and how well the tiles join at their borders.\n"
        + "--tile takes the side of a tile in yalms (32 unless given); several, comma-separated, are run one after another.\n"
        + "Cosmic Exploration zones are loaded with their first stage unless --stage or --no-stage is given. Every ground\n"
        + "command takes --affinity HEX to pin it to those logical processors (FFFF: the performance cores of a 12900K).";

    public int Run(string[] args, Bench bench)
    {
        GroundBench.Pin(args);
        if (args.Length == 0) throw new BenchException(Help.Split('\n')[0]);
        var sizes = new List<float> { 32 };
        var at = Array.IndexOf(args, "--tile");
        if (at >= 0 && at + 1 < args.Length)
            sizes = args[at + 1].Split(',').Select(s => float.Parse(s, CultureInfo.InvariantCulture)).ToList();
        var threads = GroundBench.Threads(args);
        var both = !args.Contains("--threads");
        Console.WriteLine($"{Environment.ProcessorCount} logical cores; builds on 1 and {threads} threads");
        Console.WriteLine("zone\ttile\ttiles\tempty\tpolys\tmedian ms\tp90 ms\tworst ms\t1 thread s\tN threads s\tpeak 1\tpeak N\traw\tbrotli\tborder edges\tunjoined\tpartly\tgaps\tgap yalms\tgaps >= 0.5\tlongest gap\tother partition\talloc MB/tile median\talloc MB/tile p90");
        foreach (var zone in GroundBench.Zones(bench, args[0]))
        {
            var scene = GroundBench.Load(bench, zone, args);
            foreach (var size in sizes)
            {
                var settings = GroundBench.Settings(args).WithTileSize(size);
                GroundBench.ZoneBuild? single = null;
                if (both)
                {
                    single = GroundBench.BuildZone(scene, settings, 1);
                    single.Map.Dispose();
                }
                var many = GroundBench.BuildZone(scene, settings, threads);
                var timed = single ?? many;
                var sorted = timed.TileMs.OrderBy(x => x).ToList();
                var alloc = timed.AllocBytes.Select(b => b / 1048576.0).OrderBy(x => x).ToList();
                long raw = 0;
                using var all = new MemoryStream();
                foreach (var tile in many.Tiles)
                {
                    var bytes = tile.ToBytes();
                    raw += bytes.Length;
                    all.Write(bytes);
                }
                var packed = Brotli(all.ToArray());
                var borders = many.Map.CheckBorders();
                Console.WriteLine(string.Join('\t',
                    $"{zone.Territory} {zone.Name}", $"{settings.TileSize:0}", many.Tiles.Count, many.Tiles.Count(t => t.IsEmpty), many.Tiles.Sum(t => t.PolygonCount),
                    $"{GroundBench.Percentile(sorted, 0.5):0.0}", $"{GroundBench.Percentile(sorted, 0.9):0.0}", $"{sorted.LastOrDefault():0.0}",
                    single != null ? $"{single.Wall.TotalSeconds:0.00}" : "-", $"{many.Wall.TotalSeconds:0.00}",
                    single != null ? Text.Mb(single.PeakBytes) : "-", Text.Mb(many.PeakBytes),
                    Text.Mb(raw), Text.Mb(packed),
                    borders.PortalEdges, borders.Unjoined, borders.PartlyJoined, borders.Gaps.Count, $"{borders.BrokenLength:0.0}",
                    borders.Gaps.Count(g => GapLength(settings, g) >= 0.5f), $"{(borders.Gaps.Count == 0 ? 0 : borders.Gaps.Max(g => GapLength(settings, g))):0.0}",
                    many.Tiles.Count(t => t.Partition != null && t.Partition != settings.Partition),
                    $"{GroundBench.Percentile(alloc, 0.5):0.0}", $"{GroundBench.Percentile(alloc, 0.9):0.0}"));
                many.Map.Dispose();
            }
        }
        return 0;
    }

    /// <summary>A gap's length: from the first to the last point found across it, plus the cell each stands for.</summary>
    internal static float GapLength(GroundSettings settings, (Vector3 A, Vector3 B) gap) => Vector3.Distance(gap.A, gap.B) + settings.CellSize;

    public static long Brotli(byte[] data)
    {
        using var output = new MemoryStream();
        using (var brotli = new BrotliStream(output, CompressionLevel.SmallestSize, leaveOpen: true)) brotli.Write(data);
        return output.Length;
    }
}

/// <summary>One path on a zone built only as far as the path needs.</summary>
public sealed class GroundPathCommand : ICommand
{
    public string Name => "groundpath";

    public string Help => "groundpath <territory> <x y z> <x y z> [--png out.png] [--all] [--tile N] [--threads N] [stage options]\n"
        + "Builds the tiles along the straight line between the two points (widened by one tile), searches, builds what\n"
        + "the search says it needs next, and so on until the path is complete or can't be: the time to the first path\n"
        + "on a zone nobody has built. Prints the path; --png draws it over the tiles that were built. --all searches the\n"
        + "whole zone built instead, as reach sees it, and says how big each end's island is.";

    public int Run(string[] args, Bench bench)
    {
        GroundBench.Pin(args);
        if (args.Length < 7) throw new BenchException(Help.Split('\n')[0]);
        var zone = bench.Need(args[0]);
        float F(int i) => float.Parse(args[i], CultureInfo.InvariantCulture);
        var from = new Vector3(F(1), F(2), F(3));
        var to = new Vector3(F(4), F(5), F(6));
        var settings = GroundBench.Settings(args);
        var scene = GroundBench.Load(bench, zone, args);
        if (args.Contains("--all"))
        {
            // On the whole zone built, as reach sees it.
            var whole = GroundBench.BuildZone(scene, settings, GroundBench.Threads(args));
            using var built = whole.Map;
            var found = built.FindPath(from, to);
            Console.WriteLine($"{zone.Territory} {zone.Name}, whole zone: {found} ({found.Polygons} polygons, {found.Searched} searched); start's island {built.Reachable(from)}, goal's {built.Reachable(to)}");
            foreach (var c in found.Corners) Console.WriteLine("  " + Text.Show(c));
            return 0;
        }
        var first = GroundBench.TimeToFirstPath(scene, settings, from, to, GroundBench.Threads(args));
        var path = first.Path;
        Console.WriteLine($"{zone.Territory} {zone.Name}, tiles of {settings.TileSize:0} yalms: {path} after {first.Time.TotalMilliseconds:N0} ms, {first.Tiles} tiles built in {first.Rounds} rounds; {path.Polygons} polygons, {path.Searched} searched");
        foreach (var c in path.Corners) Console.WriteLine("  " + Text.Show(c));
        var png = Array.IndexOf(args, "--png");
        if (png >= 0 && png + 1 < args.Length)
        {
            var tiles = first.Map.Tiles();
            var minX = tiles.Min(t => t.X) * settings.TileSize;
            var minZ = tiles.Min(t => t.Z) * settings.TileSize;
            var maxX = (tiles.Max(t => t.X) + 1) * settings.TileSize;
            var maxZ = (tiles.Max(t => t.Z) + 1) * settings.TileSize;
            var picture = new GroundPicture(minX, minZ, maxX, maxZ, 2048);
            picture.Scene(scene);
            picture.Map(first.Map);
            picture.Path(path.Corners, from, to);
            picture.Save(args[png + 1]);
            Console.WriteLine($"  -> {Path.GetFullPath(args[png + 1])}");
        }
        first.Map.Dispose();
        return 0;
    }
}

/// <summary>How fast the questions are on a zone that is fully built, and how long first paths take on one that isn't.</summary>
public sealed class GroundBenchCommand : ICommand
{
    public string Name => "groundbench";

    public string Help => "groundbench <territory|list> [--requests N] [--first N] [--tile N] [--threads N] [stage options]\n"
        + "Builds the zone, then times --requests (1000 unless given) searches between real places (aetheryte to target and\n"
        + "target to target) and as many nearest-point questions round them: median, 99th percentile, worst. Then times\n"
        + "--first (15) first paths from the nearest aetheryte to a target on an empty map (see groundpath).";

    public int Run(string[] args, Bench bench)
    {
        GroundBench.Pin(args);
        if (args.Length == 0) throw new BenchException(Help.Split('\n')[0]);
        var requests = (int?)GroundBench.Number(args, "--requests") ?? 1000;
        var firsts = (int?)GroundBench.Number(args, "--first") ?? 15;
        var threads = GroundBench.Threads(args);
        Console.WriteLine("zone\ttile\tplaces\tpath median ms\tp99\tworst\tcomplete\tcomplete median ms\tcomplete p99\tnearest median ms\tp99\tworst\tfirst path median ms\tp90\tworst\ttiles median\tfirst complete");
        foreach (var zone in GroundBench.Zones(bench, args[0]))
        {
            var settings = GroundBench.Settings(args);
            var scene = GroundBench.Load(bench, zone, args);
            var build = GroundBench.BuildZone(scene, settings, threads);
            using var map = build.Map;
            var targets = GroundBench.Targets(bench, zone.Territory);
            // The places as the reach check finds them: aetherytes where a player stands, targets on the ground nearest
            // them that can be reached from there where there is such a point.
            var reach = Reach.Of(map, scene, targets, zone.Use == 60 ? GroundBench.Cosmoliners(bench, zone.Territory) : null);
            var places = reach.Where(r => r.Ground != null).Select(r => (t: r.Target, at: r.Ground!.Value)).ToList();
            var aetherytes = Reach.Starts(map, scene, targets).Select(a => (t: a.Target, at: a.At)).ToList();
            if (places.Count < 2)
            {
                Console.WriteLine($"{zone.Territory} {zone.Name}\t{settings.TileSize:0}\t{places.Count}\t(too few places on the ground to time)");
                continue;
            }

            var random = new Random(1);
            var pathMs = new List<double>();
            var completeMs = new List<double>();
            var complete = 0;
            for (var i = 0; i < requests; i++)
            {
                var from = aetherytes.Count > 0 && i % 2 == 0 ? aetherytes[random.Next(aetherytes.Count)].at : places[random.Next(places.Count)].at;
                var to = places[random.Next(places.Count)].at;
                var watch = Stopwatch.StartNew();
                var path = map.FindPath(from, to);
                pathMs.Add(watch.Elapsed.TotalMilliseconds);
                if (path.IsComplete)
                {
                    complete++;
                    completeMs.Add(watch.Elapsed.TotalMilliseconds);
                }
            }
            var nearMs = new List<double>();
            for (var i = 0; i < requests; i++)
            {
                var p = places[random.Next(places.Count)].at + new Vector3(random.NextSingle() * 6 - 3, random.NextSingle() * 6 - 3, random.NextSingle() * 6 - 3);
                var watch = Stopwatch.StartNew();
                map.Nearest(p, 3, 5);
                nearMs.Add(watch.Elapsed.TotalMilliseconds);
            }

            var firstMs = new List<double>();
            var firstTiles = new List<double>();
            var firstComplete = 0;
            var goals = places.Where(p => p.t.Kind is not ("aetheryte" or "shard")).OrderBy(_ => random.Next()).Take(firsts).ToList();
            foreach (var goal in goals)
            {
                if (aetherytes.Count == 0) break;
                var start = aetherytes.MinBy(a => Vector2.Distance(new Vector2(a.at.X, a.at.Z), new Vector2(goal.at.X, goal.at.Z))).at;
                var first = GroundBench.TimeToFirstPath(scene, settings, start, goal.at, threads);
                firstMs.Add(first.Time.TotalMilliseconds);
                firstTiles.Add(first.Tiles);
                if (first.Path.IsComplete) firstComplete++;
                first.Map.Dispose();
            }

            pathMs.Sort();
            completeMs.Sort();
            nearMs.Sort();
            firstMs.Sort();
            firstTiles.Sort();
            Console.WriteLine(string.Join('\t', $"{zone.Territory} {zone.Name}", $"{settings.TileSize:0}", places.Count,
                $"{GroundBench.Percentile(pathMs, 0.5):0.00}", $"{GroundBench.Percentile(pathMs, 0.99):0.00}", $"{pathMs[^1]:0.00}", $"{complete}/{requests}",
                completeMs.Count > 0 ? $"{GroundBench.Percentile(completeMs, 0.5):0.00}" : "-", completeMs.Count > 0 ? $"{GroundBench.Percentile(completeMs, 0.99):0.00}" : "-",
                $"{GroundBench.Percentile(nearMs, 0.5):0.000}", $"{GroundBench.Percentile(nearMs, 0.99):0.000}", $"{nearMs[^1]:0.000}",
                firstMs.Count > 0 ? $"{GroundBench.Percentile(firstMs, 0.5):0}" : "-", firstMs.Count > 0 ? $"{GroundBench.Percentile(firstMs, 0.9):0}" : "-", firstMs.Count > 0 ? $"{firstMs[^1]:0}" : "-",
                firstTiles.Count > 0 ? $"{GroundBench.Percentile(firstTiles, 0.5):0}" : "-", $"{firstComplete}/{goals.Count}"));
        }
        return 0;
    }
}

/// <summary>Whether the places people go to can be reached on foot from the zone's aetheryte.</summary>
public sealed class ReachCommand : ICommand
{
    public string Name => "reach";

    public string Help => "reach <territory|list|all> [--routes] [--detail N] [--tile N] [--threads N] [stage options]\n"
        + "For each real place in the zone (aetherytes and shards, gathering nodes, fishing spots, vendors, mobs): is there\n"
        + "walkable ground within 3 yalms (6 for aetherytes), and a complete path to it from the nearest aetheryte, or from\n"
        + "another of the zone's aetherytes? Each miss gets a class: via a shard, a link (a ferry, boat, lift or transporter\n"
        + "of the zone's own data, see links), flight (zones with a flight map: a flight from an aetheryte that the proof\n"
        + "calls safe and a clear way down onto the place's ground; a dive counts as under water), a ledge (a drop, a jump or\n"
        + "flying), a cosmoliner (another area of a Cosmic zone), under water, not on the ground, or a fault of the map. An\n"
        + "island that comes within 4 yalms across and 2 up or down of the aetherytes' ground stays a fault even where flying\n"
        + "reaches it, unless the files put something solid at walking height between the two everywhere they come that\n"
        + "near (a wall, a fence, a railing). Places the\n"
        + "tables give no height for (vendors, mobs, aetherytes known only from the map) are counted apart, and entries at\n"
        + "(0, 0) are left out as broken. Prints a table by zone and every miss with its coordinates.";

    public int Run(string[] args, Bench bench)
    {
        GroundBench.Pin(args);
        if (args.Length == 0) throw new BenchException(Help.Split('\n')[0]);
        var threads = GroundBench.Threads(args);
        var misses = new List<string>();
        var classes = Enum.GetValues<Reach.Class>();
        var all = new Dictionary<(bool, Reach.Class), int>();
        var allIslands = 0;
        Console.WriteLine("zone\twith height\treached %\t" + string.Join('\t', classes.Select(Reach.Name)) + "\tno height\tno height reached %\tstart islands");
        foreach (var zone in GroundBench.Zones(bench, args[0]))
        {
            var targets = GroundBench.Targets(bench, zone.Territory);
            if (targets.Count == 0) continue;
            var settings = GroundBench.Settings(args);
            var scene = GroundBench.Load(bench, zone, args);
            var build = GroundBench.BuildZone(scene, settings, threads);
            using var map = build.Map;
            var stops = zone.Use == 60 ? GroundBench.Cosmoliners(bench, zone.Territory) : null;
            var links = GroundBench.Links(bench, zone.Territory);
            // The flight map only where the plugin makes one, and only once a place needs it.
            AirReach? air = null;
            var airBuilt = false;
            (string?, string?) ByAir(Vector3 ground)
            {
                if (!airBuilt)
                {
                    airBuilt = true;
                    air = AirReach.For(bench, zone, scene, Reach.Starts(map, scene, targets).Select(a => a.At));
                }
                if (air == null) return (null, null);
                var how = air.Reach(ground, true, out var whyNot);
                return (how, how == null ? whyNot : null);
            }
            var result = Reach.Of(map, scene, targets, stops, links, ByAir, out var islands);
            if (args.Contains("--routes"))
            {
                foreach (var target in result)
                {
                    var length = -1f;
                    if (target.Complete && target.From is { } from && target.Ground is { } to)
                    {
                        var path = map.FindPath(from, to);
                        if (path.IsComplete)
                        {
                            length = 0;
                            for (var k = 1; k < path.Corners.Count; k++) length += Vector3.Distance(path.Corners[k - 1], path.Corners[k]);
                        }
                    }
                    Console.WriteLine($"route|{zone.Territory}|{target.Target}|{target.Kind}|{length:R}");
                }
            }
            allIslands += islands;
            foreach (var r in result) all[(r.Target.HasHeight, r.Kind)] = all.GetValueOrDefault((r.Target.HasHeight, r.Kind)) + 1;
            Console.WriteLine(Row($"{zone.Territory} {zone.Name}", classes, k => result.Count(r => r.Target.HasHeight && r.Kind == k), k => result.Count(r => !r.Target.HasHeight && r.Kind == k)) + $"\t{islands}");
            foreach (var m in result.Where(r => !r.Complete)) misses.Add($"{zone.Territory} {zone.Name}\t{m.Target}\t{Reach.Name(m.Kind)}\t{m.Why}");
        }
        Console.WriteLine(Row("all", classes, k => all.GetValueOrDefault((true, k)), k => all.GetValueOrDefault((false, k))) + $"\t{allIslands}");
        Console.WriteLine();
        Console.WriteLine("misses:");
        foreach (var m in misses) Console.WriteLine("  " + m);
        return 0;
    }

    /// <summary>One row of the table: places with a height by class, then those without, broken entries left out of both.</summary>
    private static string Row(string zone, Reach.Class[] classes, Func<Reach.Class, int> withHeight, Func<Reach.Class, int> without)
    {
        var counted = classes.Where(k => k != Reach.Class.Broken).ToArray();
        var total = counted.Sum(withHeight);
        var reached = withHeight(Reach.Class.Reached) + withHeight(Reach.Class.OtherAetheryte);
        var totalNo = counted.Sum(without);
        var reachedNo = without(Reach.Class.Reached) + without(Reach.Class.OtherAetheryte);
        return string.Join('\t', new[] { zone, total.ToString(CultureInfo.InvariantCulture), Percent(reached, total) }
            .Concat(classes.Select(k => (withHeight(k) + (k == Reach.Class.Broken ? without(k) : 0)).ToString(CultureInfo.InvariantCulture)))
            .Concat(new[] { totalNo.ToString(CultureInfo.InvariantCulture), Percent(reachedNo, totalNo) }));
    }

    private static string Percent(int part, int whole) => whole == 0 ? "-" : string.Create(CultureInfo.InvariantCulture, $"{part * 100.0 / whole:0.0}%");
}

/// <summary>The reach of each target, and the class of a miss.</summary>
public static class Reach
{
    /// <summary>How a place came out.</summary>
    public enum Class
    {
        /// <summary>A complete path from the nearest aetheryte.</summary>
        Reached,
        /// <summary>A complete path from another of the zone's aetherytes (a player can teleport to any).</summary>
        OtherAetheryte,
        /// <summary>A complete path from one of the zone's aethernet shards: an interaction link.</summary>
        Shard,
        /// <summary>
        /// A complete path from where a warp of the zone's own data (a ferry, a boat, a lift, a transporter) puts one
        /// down, its NPC or object being reached on foot from an aetheryte (or from another such warp).
        /// </summary>
        Link,
        /// <summary>
        /// Reached by air (zones with a flight map only): a flight from an aetheryte's air to free space over the
        /// place's ground, safe by the proof, and a clear way straight down from there onto that ground.
        /// </summary>
        Flight,
        /// <summary>A real drop or cliff (two yalms or more, nothing to stand on between) beside the place's ground: a drop, a jump or flying.</summary>
        Ledge,
        /// <summary>In a Cosmic Exploration zone, on ground of its own that a cosmoliner stop serves (the stop's ground is joined to it on foot).</summary>
        Cosmoliner,
        /// <summary>
        /// Under a water surface: the map keeps only the top of water deeper than a step. Also ground of its own under
        /// water one can dive into that a dive from an aetheryte reaches (zones with a flight map; proven as for <see cref="Flight"/>).
        /// </summary>
        UnderWater,
        /// <summary>No solid surface within 3 yalms.</summary>
        NotOnGround,
        /// <summary>A fault: walkable surface near the place but no polygon of the map.</summary>
        NoPolygon,
        /// <summary>A fault: ground of its own the map can't join to an aetheryte, with no ledge to explain it.</summary>
        Island,
        /// <summary>The zone has no aetheryte (or start) on the ground.</summary>
        NoStart,
        /// <summary>A broken entry (at 0, 0): left out of the counts.</summary>
        Broken,
    }

    public static string Name(Class c) => c switch
    {
        Class.Reached => "reached",
        Class.OtherAetheryte => "from another aetheryte",
        Class.Shard => "via a shard",
        Class.Link => "link",
        Class.Flight => "flight",
        Class.Ledge => "ledge",
        Class.Cosmoliner => "cosmoliner",
        Class.UnderWater => "under water",
        Class.NotOnGround => "not on the ground",
        Class.NoPolygon => "fault: no polygon",
        Class.Island => "fault: island",
        Class.NoStart => "no start",
        _ => "broken entry",
    };

    public sealed record Result(Target Target, Vector3? Ground, Vector3? From, Class Kind, string Why)
    {
        /// <summary>Reached on foot from one of the zone's aetherytes.</summary>
        public bool Complete => Kind is Class.Reached or Class.OtherAetheryte;
    }

    /// <param name="cosmic">A Cosmic Exploration zone: ground of its own is another area, joined by cosmoliners.</param>
    public static List<Result> Of(GroundMap map, ZoneScene scene, List<Target> targets, IReadOnlyList<(string Name, Vector3 At)>? stops = null) => Of(map, scene, targets, stops, out _);

    /// <param name="stops">A Cosmic Exploration zone's cosmoliner stops (<see cref="GroundBench.Cosmoliners"/>); null elsewhere.</param>
    /// <param name="startIslands">How many separate stretches of ground the zone's starts stand on (more than one: some
    /// places are reached only by teleporting to another aetheryte).</param>
    public static List<Result> Of(GroundMap map, ZoneScene scene, List<Target> targets, IReadOnlyList<(string Name, Vector3 At)>? stops, out int startIslands)
        => Of(map, scene, targets, stops, null, null, out startIslands);

    /// <summary>
    /// How far across, at most, and how far up or down, at most, an island may come to the starts' ground before it is
    /// suspect: a gap the map itself may have made.
    /// </summary>
    public const float NearAcross = 4f, NearStep = 2f;

    /// <param name="links">The zone's warps (<see cref="GroundBench.Links"/>); null or empty: none.</param>
    /// <param name="byAir">
    /// Zones with a flight map: how the ground at a point is got to by air (or by diving) from the zone's aetherytes, in
    /// a few words, or why not. Null in zones without one.
    /// </param>
    public static List<Result> Of(GroundMap map, ZoneScene scene, List<Target> targets, IReadOnlyList<(string Name, Vector3 At)>? stops,
        IReadOnlyList<(string Name, Vector3 From, Vector3 To)>? links, Func<Vector3, (string? How, string? WhyNot)>? byAir, out int startIslands)
    {
        // Where each stop's ground is: a place joined on foot to one is served by that cosmoliner.
        var stopGround = (stops ?? Array.Empty<(string, Vector3)>()).Select(st => (st.Name, At: map.Nearest(st.At, 6, 6, walkOnly: true))).Where(st => st.At != null).ToList();
        var s = map.Settings;
        var starts = Starts(map, scene, targets);
        var shards = targets.Where(t => t.Kind == "shard" && !Broken(t)).Select(t => GroundBench.Ground(map, scene, t)).OfType<Vector3>().ToList();
        var startGround = new StartGround(map, starts.Select(a => a.At));
        startIslands = startGround.Islands;
        // Where the zone's warps put one down, for those whose NPC or object can be walked to from a start or from
        // where another such warp puts one down.
        var landings = new List<(string Name, Vector3 At)>();
        if (links is { Count: > 0 })
        {
            var reached = starts.Select(a => a.At).ToList();
            var ends = links.Select(l => (l.Name, From: GroundBench.Ground(map, scene, new Target("link", l.Name, l.From, true)),
                To: GroundBench.Ground(map, scene, new Target("link", l.Name, l.To, true)))).ToList();
            for (var grown = true; grown;)
            {
                grown = false;
                foreach (var (name, start, end) in ends)
                {
                    if (start == null || end == null || landings.Any(l => l.Name == name && l.At == end.Value)) continue;
                    if (!reached.Any(f => map.FindPath(f, start.Value, 1, 1).IsComplete)) continue;
                    landings.Add((name, end.Value));
                    reached.Add(end.Value);
                    grown = true;
                }
            }
        }
        var results = new List<Result>();
        foreach (var t in targets)
        {
            if (Broken(t))
            {
                results.Add(new Result(t, null, null, Class.Broken, "at (0, 0): a broken entry of the table"));
                continue;
            }
            var others = starts.Where(a => !(a.Target.Kind == t.Kind && a.Target.Id == t.Id) || starts.Count == 1).ToList();
            Vector3? from = others.Count == 0 ? null : others.MinBy(a => Vector2.Distance(new Vector2(a.At.X, a.At.Z), new Vector2(t.At.X, t.At.Z))).At;
            // An aetheryte or shard known only from the map stands where a player stands at it (the plaza, found as for a
            // start), not on the top of its crystal right above the marker.
            var ground = t.Kind is "aetheryte" or "shard" && !t.HasHeight ? Start(map, scene, t) : GroundBench.Ground(map, scene, t, from);
            // Under water first: the nearest ground of a place on the bottom of deep water is the water's top, a storey up.
            if (ground == null && t.HasHeight && NoGround(scene, s, t) is (Class.UnderWater, var wet))
            {
                results.Add(new Result(t, null, from, Class.UnderWater, wet));
                continue;
            }
            if (ground == null && t.HasHeight && map.Nearest(t.At, 3, 5) is { } storey && MathF.Abs(storey.Y - t.At.Y) > GroundBench.StoreyOff)
            {
                results.Add(new Result(t, null, from, Class.NoPolygon, $"the nearest ground, {Text.Show(storey)}, is {storey.Y - t.At.Y:+0.0;-0.0} yalms from the place: another storey"));
                continue;
            }
            if (ground == null)
            {
                var (kind, why) = NoGround(scene, s, t);
                results.Add(new Result(t, null, from, kind, why));
                continue;
            }
            if (from == null)
            {
                results.Add(new Result(t, ground, null, Class.NoStart, "the zone has no aetheryte on the ground to start from"));
                continue;
            }
            var path = map.FindPath(from.Value, ground.Value, 1, 1);
            if (path.IsComplete)
            {
                results.Add(new Result(t, ground, from, Class.Reached, ""));
                continue;
            }
            if (starts.Any(a => a.Target == t))
            {
                results.Add(new Result(t, ground, ground, Class.OtherAetheryte, "a start of its own (a teleport destination) on ground the nearest other aetheryte can't reach on foot"));
                continue;
            }
            var other = others.Select(a => (Vector3?)a.At).FirstOrDefault(a => a != from && map.FindPath(a!.Value, ground.Value, 1, 1).IsComplete);
            if (other != null)
            {
                results.Add(new Result(t, ground, other, Class.OtherAetheryte, $"from the aetheryte at {Text.Show(other.Value)}"));
                continue;
            }
            var shard = shards.Select(a => (Vector3?)a).FirstOrDefault(a => map.FindPath(a!.Value, ground.Value, 1, 1).IsComplete);
            if (shard != null)
            {
                results.Add(new Result(t, ground, shard, Class.Shard, $"from the shard at {Text.Show(shard.Value)}"));
                continue;
            }
            if (landings.FirstOrDefault(l => map.FindPath(l.At, ground.Value, 1, 1).IsComplete) is { Name: { } link } landing)
            {
                results.Add(new Result(t, ground, landing.At, Class.Link, $"from where the warp of {link} puts one down, {Text.Show(landing.At)}"));
                continue;
            }
            var end = path.Corners.Count > 0 ? path.Corners[^1] : from.Value;
            var across = Vector2.Distance(new Vector2(end.X, end.Z), new Vector2(ground.Value.X, ground.Value.Z));
            var island = map.Reachable(ground.Value);
            if (path.End != PathEnd.Unreachable)
                results.Add(new Result(t, ground, from, Class.Island, $"the search ended {path.End}"));
            else if (across < 8 && Cliff(scene, s, end, ground.Value) is { } cliff)
                results.Add(new Result(t, ground, from, Class.Ledge,
                    $"a step of {ground.Value.Y - end.Y:+0.0;-0.0} yalms from the nearest reachable point {Text.Show(end)} to the place's ground ({(ground.Value.Y < end.Y ? "a drop" : "a jump or flying")}), {cliff}; island of {island} polygons"));
            else if (stopGround.FirstOrDefault(st => map.FindPath(st.At!.Value, ground.Value, 1, 1).IsComplete) is { Name: { } stop })
                results.Add(new Result(t, ground, from, Class.Cosmoliner, $"on ground of its own (an island of {island} polygons) that the cosmoliner stop {stop} serves"));
            else if (startGround.Closest(ground.Value) is var (near, step, distance, nearIsland) && distance <= 8 && Cliff(scene, s, near, ground.Value) is { } wall)
                results.Add(new Result(t, ground, from, Class.Ledge,
                    $"on an island of {island} polygons whose ground comes within {distance:0.0} yalms across of an aetheryte's ground at {Text.Show(near)}, {step:+0.0;-0.0} yalms up from it: a cliff ({(step < 0 ? "a drop" : "a climb, a jump or flying")}), {wall}"));
            else
            {
                // An island that comes within a few yalms across and a couple up or down of the starts' ground may be cut
                // off by the map itself (a fence, a railing, rubble): it stays a fault even where flying reaches it.
                // Not suspect where the files themselves put something solid at walking height straight between the two.
                var suspect = distance <= NearAcross && MathF.Abs(step) <= NearStep;
                (Vector3 Start, Vector3 Island)? open = null;
                var walled = suspect ? startGround.WalledOff(scene, ground.Value, out open) : null;
                if (walled != null) suspect = false;
                var (air, airMiss) = byAir?.Invoke(ground.Value) ?? (null, null);
                var where = $"on an island of {island} polygons; the nearest reachable point {Text.Show(end)} is {across:0} yalms across and {ground.Value.Y - end.Y:+0;-0} up; "
                    + (distance <= 16 ? $"the aetherytes' ground comes within {distance:0.0} yalms across, {step:+0.0;-0.0} up, at {Text.Show(near)}" : "no ground of the aetherytes' islands within 16 yalms across")
                    + (walled != null ? $", walled off there by {walled}" : "")
                    + (open is { } gap ? $"; nothing stands between {Text.Show(gap.Start)} and {Text.Show(gap.Island)}" : "");
                if (air != null && !suspect) results.Add(new Result(t, ground, from, air.StartsWith("diving", StringComparison.Ordinal) ? Class.UnderWater : Class.Flight, $"{air}; {where}"));
                else results.Add(new Result(t, ground, from, Class.Island, where + (air != null ? $" (near the starts' ground, so a fault though flying reaches it: {air})" : airMiss != null ? $"; not by air: {airMiss}" : "")));
            }
        }
        return results;
    }

    /// <summary>
    /// The ground of the islands the zone's starts stand on, by squares of 8 yalms, and where another island comes
    /// closest to it: the cliff or the gap between them.
    /// </summary>
    private sealed class StartGround
    {
        private const float Square = 8f;
        private readonly GroundMap map;
        private readonly Dictionary<(int, int), List<Vector3>> squares = new();
        private readonly Dictionary<(int, Vector3), (Vector3, float, float, Vector3)> known = new();

        /// <summary>How many separate islands the starts stand on.</summary>
        public int Islands { get; }

        public StartGround(GroundMap map, IEnumerable<Vector3> starts)
        {
            this.map = map;
            var seen = new HashSet<(int, Vector3)>();
            foreach (var start in starts)
            {
                var corners = map.IslandCorners(start);
                if (corners.Count == 0 || !seen.Add(Key(corners))) continue;
                Islands++;
                foreach (var c in corners)
                {
                    var key = ((int)MathF.Floor(c.X / Square), (int)MathF.Floor(c.Z / Square));
                    if (!squares.TryGetValue(key, out var list)) squares[key] = list = new List<Vector3>();
                    list.Add(c);
                }
            }
        }

        private static (int, Vector3) Key(List<Vector3> corners)
        {
            var low = corners[0];
            foreach (var c in corners)
                if (c.X < low.X || (c.X == low.X && (c.Z < low.Z || (c.Z == low.Z && c.Y < low.Y)))) low = c;
            return (corners.Count, low);
        }

        /// <summary>
        /// Whether the files put something solid at walking height (see <see cref="Wall"/>) between the island
        /// <paramref name="point"/> stands on and the starts' ground everywhere the two come within
        /// <see cref="NearAcross"/> yalms across and <see cref="NearStep"/> up or down of each other (each such spot
        /// once a yalm): a few words on it, or null when somewhere nothing stands between (a gap the map may have made).
        /// </summary>
        public string? WalledOff(ZoneScene scene, Vector3 point) => WalledOff(scene, point, out _);

        /// <param name="open">Where nothing stands between (the starts' side and the island's), when null is returned.</param>
        public string? WalledOff(ZoneScene scene, Vector3 point, out (Vector3 Start, Vector3 Island)? open)
        {
            open = null;
            var corners = map.IslandCorners(point);
            if (corners.Count == 0) return null;
            var seen = new HashSet<(int, int, int)>();
            var spots = 0;
            string? first = null;
            foreach (var c in corners)
            {
                int sx = (int)MathF.Floor(c.X / Square), sz = (int)MathF.Floor(c.Z / Square);
                for (var dz = -1; dz <= 1; dz++)
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        if (!squares.TryGetValue((sx + dx, sz + dz), out var list)) continue;
                        foreach (var q in list)
                        {
                            if (Vector2.Distance(new Vector2(c.X, c.Z), new Vector2(q.X, q.Z)) > NearAcross || MathF.Abs(c.Y - q.Y) > NearStep) continue;
                            if (!seen.Add(((int)MathF.Floor(c.X), (int)MathF.Floor(c.Z), (int)MathF.Floor(q.X * 7 + q.Z * 13)))) continue;
                            spots++;
                            if (Wall(scene, q, c) is not { } wall)
                            {
                                open = (q, c);
                                return null;
                            }
                            first ??= $"{wall} at {Text.Show(q)}";
                        }
                    }
            }
            return first == null ? null : $"{first} and everywhere else they come near ({spots} spots)";
        }

        /// <summary>
        /// The point of the starts' ground nearest (across) to the island <paramref name="point"/> stands on, the
        /// height from it to that island and the distance across (within 16 yalms, else an infinite distance), and the
        /// island's own point there.
        /// </summary>
        public (Vector3 Near, float Step, float Distance, Vector3 Island) Closest(Vector3 point)
        {
            var corners = map.IslandCorners(point);
            if (corners.Count == 0) return (point, 0, float.PositiveInfinity, point);
            var key = Key(corners);
            if (known.TryGetValue(key, out var found)) return found;
            var best = (Near: point, Step: 0f, Distance: float.PositiveInfinity, Island: point);
            foreach (var c in corners)
            {
                int sx = (int)MathF.Floor(c.X / Square), sz = (int)MathF.Floor(c.Z / Square);
                for (var dz = -1; dz <= 1; dz++)
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        if (!squares.TryGetValue((sx + dx, sz + dz), out var list)) continue;
                        foreach (var q in list)
                        {
                            var d = Vector2.Distance(new Vector2(c.X, c.Z), new Vector2(q.X, q.Z));
                            if (d < best.Distance) best = (q, c.Y - q.Y, d, c);
                        }
                    }
            }
            known[key] = best;
            return best;
        }
    }

    /// <summary>The least height, in yalms, a ledge or cliff must have to explain a gap: anything lower may be a stair the map lost.</summary>
    private const float CliffHeight = 2f;

    /// <summary>
    /// Whether the way between two points of the ground is a real drop or cliff: at least <see cref="CliffHeight"/>
    /// high, with no surface one could stand on between the two heights in the strip between them (a step or a stair
    /// the map has lost would be one). A few words on it, or null when it is no cliff.
    /// </summary>
    private static string? Cliff(ZoneScene scene, GroundSettings s, Vector3 a, Vector3 b)
    {
        var low = MathF.Min(a.Y, b.Y);
        var high = MathF.Max(a.Y, b.Y);
        if (high - low < CliffHeight) return null;
        var slope = MathF.Cos(s.MaxSlope / 180f * MathF.PI);
        var flat = new Vector2(b.X - a.X, b.Z - a.Z);
        var length = flat.Length();
        var across = length > 1e-3f ? new Vector2(-flat.Y, flat.X) / length : Vector2.UnitX;
        var box = new Box3(new Vector3(MathF.Min(a.X, b.X) - 1.5f, low, MathF.Min(a.Z, b.Z) - 1.5f), new Vector3(MathF.Max(a.X, b.X) + 1.5f, high, MathF.Max(a.Z, b.Z) + 1.5f));
        var steps = 0;
        var direction = length > 1e-3f ? flat / length : new Vector2(-across.Y, across.X);
        scene.Triangles(box, (in Vector3 p, in Vector3 q, in Vector3 r, ulong material) =>
        {
            var n = Vector3.Cross(q - p, r - p);
            if (n.Length() == 0 || n.Y / n.Length() < slope || (Surfaces.Of(material) & (Surface.ZoneWall | Surface.NoWalking)) != 0) return;
            // The part of the triangle over the strip (a yalm and a half either side of the straight way, between the
            // two ends): a large triangle counts where any of it lies there at a height between the two.
            var piece = new List<(float U, float V, float Y)>(9);
            foreach (var c in new[] { p, q, r })
            {
                var d = new Vector2(c.X - a.X, c.Z - a.Z);
                piece.Add((Vector2.Dot(d, direction), Vector2.Dot(d, across), c.Y));
            }
            piece = Cut(piece, t => t.U + 0.5f);
            piece = Cut(piece, t => length + 0.5f - t.U);
            piece = Cut(piece, t => t.V + 1.5f);
            piece = Cut(piece, t => 1.5f - t.V);
            if (piece.Count < 3) return;
            float lowest = piece.Min(t => t.Y), highest = piece.Max(t => t.Y);
            if (highest <= low + 0.3f || lowest >= high - 0.3f) return;
            steps++;
        });
        return steps == 0 ? $"a cliff of {high - low:0.0} yalms with nothing to stand on between" : null;
    }

    /// <summary>
    /// What stands at walking height straight between two points of the ground, as the files have it: a few words on
    /// the first solid surface met by the level lines between them at 0.7 to 1.9 yalms over the higher of the two (a
    /// wall, a fence, a railing, a low beam: a character can't pass any of them), or null when nothing is there.
    /// Water and the unseen roofs and exits of diving zones don't count.
    /// </summary>
    internal static string? Wall(ZoneScene scene, Vector3 a, Vector3 b)
    {
        var slope = MathF.Cos(GroundSettings.Game.MaxSlope / 180f * MathF.PI);
        var floor = MathF.Max(a.Y, b.Y);
        var box = new Box3(new Vector3(MathF.Min(a.X, b.X) - 0.1f, floor + 0.6f, MathF.Min(a.Z, b.Z) - 0.1f), new Vector3(MathF.Max(a.X, b.X) + 0.1f, floor + 2f, MathF.Max(a.Z, b.Z) + 0.1f));
        string? found = null;
        var touching = new List<int>();
        scene.InstancesTouching(box, touching);
        foreach (var index in touching)
        {
            if (found != null) break;
            var at = scene.Instances[index];
            scene.Triangles(index, (in Vector3 p, in Vector3 q, in Vector3 r, ulong material) =>
            {
                if (found != null) return;
                if ((material & (Surfaces.DiveRoof | Surfaces.DiveExit)) != 0 || (Surfaces.Of(material) & (Surface.DiveWater | Surface.SolidWater)) != 0) return;
                // Ground one could walk up onto is no wall (a hump between two stretches the map may have cut): only a
                // face too steep to stand on, or one facing down, stops a character.
                var n = Vector3.Cross(q - p, r - p);
                if (n.Length() > 0 && n.Y / n.Length() >= slope && (Surfaces.Of(material) & (Surface.NoWalking | Surface.ZoneWall)) == 0 && (material & Surfaces.WalkersOnly) == 0) return;
                for (var h = 0.7f; h <= 1.95f; h += 0.3f)
                {
                    var from = new Vector3(a.X, floor + h, a.Z);
                    var to = new Vector3(b.X, floor + h, b.Z);
                    if (!Crosses(from, to, p, q, r)) continue;
                    found = $"{at.Origin.ToString().ToLowerInvariant()} {at.Key:X} ({h:0.0} yalms up)";
                    return;
                }
            });
        }
        return found;
    }

    /// <summary>Whether the segment from <paramref name="from"/> to <paramref name="to"/> passes through the triangle (Möller and Trumbore).</summary>
    private static bool Crosses(Vector3 from, Vector3 to, Vector3 p, Vector3 q, Vector3 r)
    {
        var direction = to - from;
        Vector3 e1 = q - p, e2 = r - p;
        var h = Vector3.Cross(direction, e2);
        var det = Vector3.Dot(e1, h);
        if (MathF.Abs(det) < 1e-9f) return false;
        var f = 1 / det;
        var sv = from - p;
        var u = f * Vector3.Dot(sv, h);
        if (u < 0 || u > 1) return false;
        var qv = Vector3.Cross(sv, e1);
        var v = f * Vector3.Dot(direction, qv);
        if (v < 0 || u + v > 1) return false;
        var t = f * Vector3.Dot(e2, qv);
        return t >= 0 && t <= 1;
    }

    /// <summary>A flat shape cut down to where <paramref name="inside"/> is at least nought.</summary>
    private static List<(float U, float V, float Y)> Cut(List<(float U, float V, float Y)> shape, Func<(float U, float V, float Y), float> inside)
    {
        var result = new List<(float U, float V, float Y)>(shape.Count + 2);
        for (var i = 0; i < shape.Count; i++)
        {
            var a = shape[i];
            var b = shape[(i + 1) % shape.Count];
            float da = inside(a), db = inside(b);
            if (da >= 0) result.Add(a);
            if ((da >= 0) != (db >= 0))
            {
                var s = da / (da - db);
                result.Add((a.U + (b.U - a.U) * s, a.V + (b.V - a.V) * s, a.Y + (b.Y - a.Y) * s));
            }
        }
        return result;
    }

    /// <summary>An entry at the zone's origin: a table's row with no position.</summary>
    private static bool Broken(Target t) => t.At.X == 0 && t.At.Z == 0;

    /// <summary>
    /// Where a player starts in the zone: at each aetheryte, or at each aethernet shard where the zone has no aetheryte
    /// on the ground (see <see cref="Start"/>).
    /// </summary>
    public static List<(Target Target, Vector3 At)> Starts(GroundMap map, ZoneScene scene, List<Target> targets)
    {
        var sample = targets.Where(t => t.HasHeight && t.Kind is not ("aetheryte" or "shard")).Select(t => map.Nearest(t.At, 3, 5)).OfType<Vector3>().Take(24).ToList();
        var starts = targets.Where(t => t.Kind == "aetheryte" && !Broken(t)).Select(t => (t, at: Start(map, scene, t))).Where(p => p.at != null).ToList();
        if (starts.Count == 0) starts = targets.Where(t => t.Kind == "shard" && !Broken(t)).Select(t => (t, at: Start(map, scene, t))).Where(p => p.at != null).ToList();
        if (starts.Count == 0 && sample.Count == 0)
            sample = targets.Select(t => GroundBench.Ground(map, scene, t)).OfType<Vector3>().Take(24).ToList();
        if (starts.Count == 0 && sample.Count > 0)
        {
            // No aetheryte in the files (Cosmic Exploration, the Firmament, the Diadem): start where the most of the
            // sample can be reached from, that is somewhere on the zone's largest stretch of ground.
            var best = sample.MaxBy(a => map.Reachable(a));
            starts.Add((new Target("start", "largest island", best, true), best));
        }
        return starts.Select(p => (p.t, p.at!.Value)).ToList();
    }

    /// <summary>
    /// Where a player stands at an aetheryte. Without a height (from the map's marker) every floor round the column
    /// is a candidate (looked for on rings up to 15 yalms out, at every height), and the one on the largest stretch of
    /// walkable ground wins: the plaza, not the top of the crystal's pedestal, a roof above it or the closed space
    /// right round the crystal.
    /// </summary>
    private static Vector3? Start(GroundMap map, ZoneScene scene, Target t)
    {
        if (t.HasHeight) return GroundBench.Ground(map, scene, t);
        var candidates = new List<Vector3>();
        for (var y = scene.Bounds.Max.Y; y >= scene.Bounds.Min.Y; y -= 2)
            for (var r = 0; r <= 15; r += 3)
                for (var k = 0; k < (r == 0 ? 1 : 8); k++)
                {
                    var probe = new Vector3(t.At.X + r * MathF.Cos(k * MathF.PI / 4), y, t.At.Z + r * MathF.Sin(k * MathF.PI / 4));
                    if (map.Nearest(probe, 1.5f, 1.5f, walkOnly: true) is { } q && !candidates.Any(c => Vector3.Distance(c, q) < 2)) candidates.Add(q);
                }
        // The candidate on the largest stretch of ground wins; between equals, the one nearest the crystal.
        Vector3? best = null;
        var bestScore = -1;
        foreach (var q in candidates.OrderBy(c => Vector2.Distance(new Vector2(c.X, c.Z), new Vector2(t.At.X, t.At.Z))))
        {
            var score = map.Reachable(q);
            if (score > bestScore) (best, bestScore) = (q, score);
        }
        return best;
    }

    /// <summary>Why there is no walkable ground near a target: what lies there, if anything.</summary>
    private static (Class Kind, string Why) NoGround(ZoneScene scene, GroundSettings s, Target t)
    {
        // Under a water surface: the map leaves the bottom of deep water out (a character swims at the top). Whether the
        // zone lets one dive there is not in the data the bench reads: the label says only "under water".
        if (t.HasHeight)
        {
            var above = false;
            var column = new Box3(new Vector3(t.At.X - 0.5f, t.At.Y, t.At.Z - 0.5f), new Vector3(t.At.X + 0.5f, t.At.Y + 150, t.At.Z + 0.5f));
            scene.Triangles(column, (in Vector3 a, in Vector3 b, in Vector3 c, ulong material) =>
            {
                if ((Surfaces.Of(material) & (Surface.DiveWater | Surface.SolidWater)) == 0) return;
                if (MathF.Min(a.Y, MathF.Min(b.Y, c.Y)) < t.At.Y + 1) return;
                if (MathF.Max(a.X, MathF.Max(b.X, c.X)) < t.At.X || MathF.Min(a.X, MathF.Min(b.X, c.X)) > t.At.X
                    || MathF.Max(a.Z, MathF.Max(b.Z, c.Z)) < t.At.Z || MathF.Min(a.Z, MathF.Min(b.Z, c.Z)) > t.At.Z) return;
                above = true;
            });
            if (above) return (Class.UnderWater, "under a water surface (the map keeps only the top of deep water; whether one can dive here is not known to the bench)");
        }
        var y0 = t.HasHeight ? t.At.Y - 5 : scene.Bounds.Min.Y;
        var y1 = t.HasHeight ? t.At.Y + 5 : scene.Bounds.Max.Y;
        var box = new Box3(new Vector3(t.At.X - 3, y0, t.At.Z - 3), new Vector3(t.At.X + 3, y1, t.At.Z + 3));
        int up = 0, steep = 0, water = 0, barred = 0;
        var slope = MathF.Cos(s.MaxSlope / 180f * MathF.PI);
        scene.Triangles(box, (in Vector3 a, in Vector3 b, in Vector3 c, ulong material) =>
        {
            if (MathF.Max(a.X, MathF.Max(b.X, c.X)) < box.Min.X || MathF.Min(a.X, MathF.Min(b.X, c.X)) > box.Max.X
                || MathF.Max(a.Z, MathF.Max(b.Z, c.Z)) < box.Min.Z || MathF.Min(a.Z, MathF.Min(b.Z, c.Z)) > box.Max.Z
                || MathF.Max(a.Y, MathF.Max(b.Y, c.Y)) < box.Min.Y || MathF.Min(a.Y, MathF.Min(b.Y, c.Y)) > box.Max.Y) return;
            var surface = Surfaces.Of(material);
            var n = Vector3.Cross(b - a, c - a);
            var facing = n.Length() > 0 && n.Y / n.Length() >= slope;
            if ((surface & (Surface.DiveWater | Surface.SolidWater)) != 0) water++;
            else if ((surface & (Surface.NoWalking | Surface.ZoneWall)) != 0 || (material & Surfaces.WalkersOnly) != 0) barred++;
            else if (facing) up++;
            else steep++;
        });
        if (up + steep + water + barred == 0) return (Class.NotOnGround, "no solid surface within 3 yalms");
        if (up > 0) return (Class.NoPolygon, $"walkable surface nearby ({up} triangles facing up, {steep} steep) but no polygon: a patch too small or narrow, too close under a roof or to a wall, or cut by the ledge filter");
        if (water > 0) return (Class.NoPolygon, $"only water nearby ({water} triangles) and no polygon on it");
        return (Class.NotOnGround, $"only steep or barred surfaces nearby ({steep} steep, {barred} barred)");
    }
}

/// <summary>Draws the ground map from above.</summary>
public sealed class GroundRenderCommand : ICommand
{
    public string Name => "groundrender";

    public string Help => "groundrender <territory> <out.png> [--area X0 Z0 X1 Z1] [--size N] [--tile N] [--threads N] [--no-reach] [--water] [stage options]\n"
        + "A picture from above, north at the top: the zone's solid surfaces dark, the ground map's polygons over them lighter\n"
        + "the higher they lie (water tinted blue, \"no landing\" tinted warm), polygon edges where the scale allows, tile\n"
        + "borders grey, borders that don't join red, and the real places: green where reached, a red cross where missed.\n"
        + "--area draws only that part of the zone (and builds only its tiles). --water draws only the polygons one swims on\n"
        + "(so water hidden under ground shows).";

    public int Run(string[] args, Bench bench)
    {
        GroundBench.Pin(args);
        if (args.Length < 2) throw new BenchException(Help.Split('\n')[0]);
        var zone = bench.Need(args[0]);
        var settings = GroundBench.Settings(args);
        var scene = GroundBench.Load(bench, zone, args);
        var size = (int?)GroundBench.Number(args, "--size") ?? 2048;
        float minX = scene.Bounds.Min.X, minZ = scene.Bounds.Min.Z, maxX = scene.Bounds.Max.X, maxZ = scene.Bounds.Max.Z;
        var at = Array.IndexOf(args, "--area");
        List<TileCoord>? only = null;
        if (at >= 0)
        {
            if (at + 4 >= args.Length) throw new BenchException("--area takes X0 Z0 X1 Z1.");
            float F(int i) => float.Parse(args[at + i], CultureInfo.InvariantCulture);
            (minX, minZ, maxX, maxZ) = (MathF.Min(F(1), F(3)), MathF.Min(F(2), F(4)), MathF.Max(F(1), F(3)), MathF.Max(F(2), F(4)));
            var lo = settings.TileOf(minX, minZ);
            var hi = settings.TileOf(maxX, maxZ);
            var wanted = new HashSet<TileCoord>();
            for (var z = lo.Z; z <= hi.Z; z++) for (var x = lo.X; x <= hi.X; x++) wanted.Add(new TileCoord(x, z));
            only = GroundTileBuilder.TilesToBuild(scene, settings).Where(wanted.Contains).ToList();
        }
        else
        {
            // Draw only where there are tiles: a zone's bounds can be far larger than its ground.
            var tiles = GroundTileBuilder.TilesToBuild(scene, settings);
            minX = tiles.Min(t => t.X) * settings.TileSize; maxX = (tiles.Max(t => t.X) + 1) * settings.TileSize;
            minZ = tiles.Min(t => t.Z) * settings.TileSize; maxZ = (tiles.Max(t => t.Z) + 1) * settings.TileSize;
        }
        var build = GroundBench.BuildZone(scene, settings, GroundBench.Threads(args), only);
        using var map = build.Map;
        var picture = new GroundPicture(minX, minZ, maxX, maxZ, size);
        picture.Scene(scene);
        picture.Map(map, swimOnly: args.Contains("--water"));
        picture.Gaps(map.CheckBorders());
        if (!args.Contains("--no-reach") && only == null)
        {
            var results = Reach.Of(map, scene, GroundBench.Targets(bench, zone.Territory), zone.Use == 60 ? GroundBench.Cosmoliners(bench, zone.Territory) : null);
            foreach (var r in results) picture.Mark(r.Ground ?? r.Target.At, r.Complete);
            Console.WriteLine($"  {results.Count(r => r.Complete)}/{results.Count} places reached");
        }
        picture.Save(args[1]);
        Console.WriteLine($"{zone.Territory} {zone.Name}: {build.Tiles.Count} tiles, {build.Tiles.Sum(t => t.PolygonCount):N0} polygons, {picture.Scale:0.###} yalms per pixel -> {Path.GetFullPath(args[1])}");
        return 0;
    }
}

/// <summary>A top-down picture of a zone's solid surfaces with the ground map drawn over them.</summary>
public sealed class GroundPicture
{
    private readonly float minX, minZ;
    private readonly float[] sceneTop, mapTop;
    private readonly byte[] mapKind;    // 0 none, 1 walk, 2 swim; +4 no landing
    private readonly byte[] lines;      // 1 polygon edge, 2 tile border, 4 gap, 8 path, 16 reached, 32 missed
    private float mapLow = float.PositiveInfinity, mapHigh = float.NegativeInfinity;

    public GroundPicture(float minX, float minZ, float maxX, float maxZ, int longerSide)
    {
        this.minX = minX;
        this.minZ = minZ;
        Scale = MathF.Max(maxX - minX, maxZ - minZ) / longerSide;
        Width = Math.Max(1, (int)MathF.Ceiling((maxX - minX) / Scale));
        Height = Math.Max(1, (int)MathF.Ceiling((maxZ - minZ) / Scale));
        sceneTop = new float[Width * Height];
        mapTop = new float[Width * Height];
        mapKind = new byte[Width * Height];
        lines = new byte[Width * Height];
        Array.Fill(sceneTop, float.NegativeInfinity);
        Array.Fill(mapTop, float.NegativeInfinity);
    }

    public int Width { get; }
    public int Height { get; }
    public float Scale { get; }

    public void Scene(ZoneScene scene)
    {
        var box = new Box3(new Vector3(minX, scene.Bounds.Min.Y, minZ), new Vector3(minX + Width * Scale, scene.Bounds.Max.Y, minZ + Height * Scale));
        scene.Triangles(box, (in Vector3 a, in Vector3 b, in Vector3 c, ulong material) =>
        {
            if ((Surfaces.Of(material) & Surface.ZoneWall) != 0) return;
            Fill(a, b, c, (at, y) => { if (y > sceneTop[at]) sceneTop[at] = y; });
        });
    }

    public void Map(GroundMap map, bool swimOnly = false)
    {
        var s = map.Settings;
        foreach (var coord in map.Tiles())
        {
            var tile = map.Tile(coord)!;
            tile.DetailTriangles((tri, flags) =>
            {
                if (swimOnly && (flags & GroundFlags.Swim) == 0) return;
                var kind = (byte)(((flags & GroundFlags.Swim) != 0 ? 2 : 1) | ((flags & GroundFlags.NoLanding) != 0 ? 4 : 0));
                Fill(tri[0], tri[1], tri[2], (at, y) =>
                {
                    if (y <= mapTop[at]) return;
                    mapTop[at] = y;
                    mapKind[at] = kind;
                    mapLow = MathF.Min(mapLow, y);
                    mapHigh = MathF.Max(mapHigh, y);
                });
            });
            if (Scale <= 0.35f)
                tile.Polygons((corners, _) =>
                {
                    for (var i = 0; i < corners.Length; i++) Line(corners[i], corners[(i + 1) % corners.Length], 1);
                });
            var (x0, z0, x1, z1) = s.TileArea(coord);
            Line(new Vector3(x0, 0, z0), new Vector3(x1, 0, z0), 2);
            Line(new Vector3(x0, 0, z0), new Vector3(x0, 0, z1), 2);
        }
    }

    internal void Gaps(BorderCheck borders)
    {
        foreach (var (a, b) in borders.Gaps) Line(a, b, 4, thick: true);
    }

    internal void Crossing(GroundLink link)
    {
        byte mark = link.Kind == LinkKind.Drop ? (byte)32
            : link.To.Y > link.From.Y + GroundSettings.Game.AgentClimb ? (byte)16 : (byte)8;
        Line(link.From, link.To, mark);
        var along = link.To - link.From;
        along.Y = 0;
        var length = along.Length();
        if (length < 0.01f) return;
        along /= length;
        var wing = MathF.Min(length * 0.4f, Scale * 4);
        var side = new Vector3(-along.Z, 0, along.X);
        Line(link.To, link.To - along * wing + side * (wing * 0.6f), mark);
        Line(link.To, link.To - along * wing - side * (wing * 0.6f), mark);
    }

    public void Path(IReadOnlyList<Vector3> corners, Vector3 from, Vector3 to)
    {
        for (var i = 1; i < corners.Count; i++) Line(corners[i - 1], corners[i], 8, thick: true);
        Mark(from, true);
        Mark(to, corners.Count > 0 && Vector3.Distance(corners[^1], to) < 3);
    }

    public void Mark(Vector3 at, bool reached)
    {
        var r = 3;
        int cx = (int)((at.X - minX) / Scale), cz = (int)((at.Z - minZ) / Scale);
        for (var d = -r; d <= r; d++)
        {
            if (reached)
            {
                for (var e = -r; e <= r; e++) Set(cx + d, cz + e, 16);
            }
            else
            {
                Set(cx + d, cz + d, 32); Set(cx + d, cz - d, 32);
                Set(cx + d + 1, cz + d, 32); Set(cx + d + 1, cz - d, 32);
            }
        }
    }

    private void Set(int x, int z, byte mark)
    {
        if (x >= 0 && x < Width && z >= 0 && z < Height) lines[z * Width + x] |= mark;
    }

    private void Line(Vector3 from, Vector3 to, byte mark, bool thick = false)
    {
        float fx = (from.X - minX) / Scale, fz = (from.Z - minZ) / Scale, tx = (to.X - minX) / Scale, tz = (to.Z - minZ) / Scale;
        var steps = Math.Min(200_000, (int)MathF.Ceiling(MathF.Max(MathF.Abs(tx - fx), MathF.Abs(tz - fz)) * 2) + 1);
        for (var i = 0; i <= steps; i++)
        {
            int x = (int)(fx + (tx - fx) * i / steps), z = (int)(fz + (tz - fz) * i / steps);
            Set(x, z, mark);
            if (thick) { Set(x + 1, z, mark); Set(x, z + 1, mark); Set(x - 1, z, mark); Set(x, z - 1, mark); }
        }
    }

    private void Fill(in Vector3 a, in Vector3 b, in Vector3 c, Action<int, float> put)
    {
        float ax = (a.X - minX) / Scale, az = (a.Z - minZ) / Scale, bx = (b.X - minX) / Scale, bz = (b.Z - minZ) / Scale, cx = (c.X - minX) / Scale, cz = (c.Z - minZ) / Scale;
        var area = (bx - ax) * (cz - az) - (bz - az) * (cx - ax);
        if (MathF.Abs(area) < 1e-6f) return;
        int x0 = Math.Max(0, (int)MathF.Floor(MathF.Min(ax, MathF.Min(bx, cx)))), x1 = Math.Min(Width - 1, (int)MathF.Ceiling(MathF.Max(ax, MathF.Max(bx, cx))));
        int z0 = Math.Max(0, (int)MathF.Floor(MathF.Min(az, MathF.Min(bz, cz)))), z1 = Math.Min(Height - 1, (int)MathF.Ceiling(MathF.Max(az, MathF.Max(bz, cz))));
        for (var z = z0; z <= z1; z++)
            for (var x = x0; x <= x1; x++)
            {
                float px = x + 0.5f, pz = z + 0.5f;
                var wa = ((bx - px) * (cz - pz) - (bz - pz) * (cx - px)) / area;
                var wb = ((cx - px) * (az - pz) - (cz - pz) * (ax - px)) / area;
                var wc = 1 - wa - wb;
                if (wa < 0 || wb < 0 || wc < 0) continue;
                put(z * Width + x, wa * a.Y + wb * b.Y + wc * c.Y);
            }
    }

    public void Save(string path)
    {
        var known = sceneTop.Where(h => !float.IsNegativeInfinity(h)).ToArray();
        Array.Sort(known);
        var low = known.Length == 0 ? 0 : known[(int)(known.Length * 0.01)];
        var high = known.Length == 0 ? 1 : known[Math.Min(known.Length - 1, (int)(known.Length * 0.99))];
        var span = MathF.Max(high - low, 0.001f);
        var rgb = new byte[Width * Height * 3];
        for (var at = 0; at < Width * Height; at++)
        {
            Vector3 colour;
            var t = Math.Clamp(((float.IsNegativeInfinity(mapTop[at]) ? sceneTop[at] : mapTop[at]) - low) / span, 0, 1);
            if (!float.IsNegativeInfinity(mapTop[at]))
            {
                colour = new Vector3(0.35f + 0.6f * t, 0.45f + 0.5f * t, 0.30f + 0.45f * t);
                if ((mapKind[at] & 3) == 2) colour = Vector3.Lerp(colour, new Vector3(0.15f, 0.45f, 1.0f), 0.6f);
                if ((mapKind[at] & 4) != 0) colour = Vector3.Lerp(colour, new Vector3(1.0f, 0.75f, 0.35f), 0.3f);
                // A polygon well under the highest solid surface lies under a roof or a bridge: drawn darker.
                if (sceneTop[at] > mapTop[at] + 2.5f) colour *= 0.6f;
            }
            else if (!float.IsNegativeInfinity(sceneTop[at])) colour = new Vector3(0.12f + 0.18f * t, 0.10f + 0.14f * t, 0.12f + 0.16f * t);
            else colour = new Vector3(0.03f, 0.03f, 0.05f);

            var mark = lines[at];
            if ((mark & 1) != 0) colour *= 0.7f;
            if ((mark & 2) != 0) colour = Vector3.Lerp(colour, new Vector3(0.6f), 0.5f);
            if ((mark & 8) != 0) colour = new Vector3(1.0f, 0.9f, 0.1f);
            if ((mark & 4) != 0) colour = new Vector3(1.0f, 0.1f, 0.1f);
            if ((mark & 16) != 0) colour = new Vector3(0.1f, 0.95f, 0.2f);
            if ((mark & 32) != 0) colour = new Vector3(1.0f, 0.0f, 0.6f);
            rgb[at * 3] = (byte)(Math.Clamp(colour.X, 0, 1) * 255);
            rgb[at * 3 + 1] = (byte)(Math.Clamp(colour.Y, 0, 1) * 255);
            rgb[at * 3 + 2] = (byte)(Math.Clamp(colour.Z, 0, 1) * 255);
        }
        var folder = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path));
        if (folder != null) Directory.CreateDirectory(folder);
        Png.Write(path, Width, Height, rgb);
    }
}

public sealed class TargetZonesCommand : ICommand
{
    public string Name => "targetzones";
    public string Help => "List territory IDs with ground navigation targets.";

    public int Run(string[] args, Bench bench)
    {
        foreach (var zone in bench.Zones())
            if (GroundBench.Targets(bench, zone.Territory).Count > 0) Console.WriteLine(zone.Territory);
        return 0;
    }
}
