using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using Lumina.Excel.Sheets;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Ground;

namespace NavLab;

/// <summary>A place someone wants to get to, from Provenance's own tables or the game's sheets.</summary>
/// <param name="Kind">aetheryte, shard, node, fishing, vendor or mob.</param>
/// <param name="HasHeight">False where the table gives only X and Z (vendors, mobs): any floor in that column counts.</param>
public readonly record struct Target(string Kind, string Id, Vector3 At, bool HasHeight)
{
    public override string ToString() => $"{Kind} {Id} at {Text.Show(At)}{(HasHeight ? "" : " (no height)")}";
}

/// <summary>What the ground commands share: their switches, the zones and targets they work on, building a whole zone.</summary>
public static class GroundBench
{
    /// <summary>The zones the stage-1 measurements are taken on (Limsa to the Diadem).</summary>
    public static readonly uint[] Listed = { 129, 128, 130, 132, 478, 962, 1185, 1186, 134, 141, 398, 401, 614, 816, 961, 959, 1187, 1191, 1192, 1237, 1291, 886, 901 };

    public static string Out => Path.Combine(Path.GetTempPath(), "navlab");

    /// <summary>
    /// The settings named on the command line: the game's, with --tile YALMS, --cs CELLSIZE, --ch CELLHEIGHT, --radius, --slope DEGREES,
    /// --climb YALMS, --partition NAME.
    /// </summary>
    public static GroundSettings Settings(string[] args)
    {
        var tile = Array.IndexOf(args, "--tile");
        var size = tile >= 0 && tile + 1 < args.Length && float.TryParse(args[tile + 1].Split(',')[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var t) ? t : 32;
        var s = GroundSettings.Game;
        if (Number(args, "--cs") is { } cs) s = s with { CellSize = cs };
        s = s.WithTileSize(size);
        if (Number(args, "--ch") is { } ch) s = s with { CellHeight = ch };
        if (Number(args, "--radius") is { } radius) s = s with { AgentRadius = radius };
        if (Number(args, "--slope") is { } slope) s = s with { MaxSlope = slope };
        if (Number(args, "--climb") is { } climb) s = s with { AgentClimb = climb };
        if (Number(args, "--placed-climb") is { } placedClimb) s = s with { PlacedClimb = placedClimb };
        if (Number(args, "--footprint") is { } footprint) s = s with { SmallFootprint = footprint };
        var at = Array.IndexOf(args, "--partition");
        if (at >= 0 && at + 1 < args.Length)
            s = s with { Partition = Enum.TryParse<GroundPartition>(args[at + 1], true, out var p) ? p : throw new BenchException("--partition takes watershed, monotone or layers.") };
        return s;
    }

    public static float? Number(string[] args, string name)
    {
        var at = Array.IndexOf(args, name);
        if (at < 0) return null;
        if (at + 1 >= args.Length || !float.TryParse(args[at + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            throw new BenchException($"{name} takes a number.");
        return value;
    }

    /// <summary>
    /// --affinity HEX pins the bench to those logical processors (FFFF: the performance cores of a 12900K-like
    /// processor), so that timings taken on a machine with fast and slow cores are steady and comparable.
    /// </summary>
    public static void Pin(string[] args)
    {
        var at = Array.IndexOf(args, "--affinity");
        if (at < 0) return;
        if (at + 1 >= args.Length || !long.TryParse(args[at + 1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var mask) || mask == 0)
            throw new BenchException("--affinity takes a mask of logical processors in hexadecimal (FFFF: the first sixteen).");
        if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux()) Process.GetCurrentProcess().ProcessorAffinity = (IntPtr)mask;
    }

    public static int Threads(string[] args) => (int?)Number(args, "--threads") ?? Math.Max(1, Environment.ProcessorCount / 2);

    /// <summary>The zones a command names: one number, "list" (the stage-1 zones) or "all" (every zone navlab zones lists).</summary>
    public static List<ZoneInfo> Zones(Bench bench, string which)
        => which switch
        {
            "list" => Listed.Select(t => bench.Zone(t) ?? throw new BenchException($"Territory {t} is gone.")).ToList(),
            "all" => bench.Zones().ToList(),
            _ => new List<ZoneInfo> { bench.Need(which) },
        };

    /// <summary>
    /// Loads the zone as the commands want it. Cosmic Exploration zones are loaded with their first stage (their
    /// bases), unless --stage names another or --no-stage asks for only what all stages share.
    /// </summary>
    public static ZoneScene Load(Bench bench, ZoneInfo zone, string[] args)
    {
        var options = SceneCommand.Options(args);
        if (options.Stage == null && !args.Contains("--no-stage") && zone.Use == 60)
        {
            var files = bench.LoadZone(zone.Territory, options).Files;
            var first = files.Variants.Where(v => v.Territory == 0).Select(v => (uint?)v.Key).FirstOrDefault();
            if (first != null) options = options with { Stage = first };
        }
        return bench.Load(zone.Territory, options);
    }

    /// <summary>Every place Provenance or the game names in a territory.</summary>
    public static List<Target> Targets(Bench bench, uint territory)
    {
        var list = new List<Target>();
        list.AddRange(Aetherytes(bench, territory));
        var resources = Resources();

        using (var nodes = JsonDocument.Parse(File.ReadAllText(Path.Combine(resources, "nodes.json"))))
        {
            var points = bench.Game.GetExcelSheet<GatheringPoint>()!;
            foreach (var p in nodes.RootElement.GetProperty("points").EnumerateObject())
            {
                if (!uint.TryParse(p.Name, out var id) || points.GetRowOrDefault(id) is not { } row || row.TerritoryType.RowId != territory) continue;
                var k = 0;
                foreach (var at in p.Value.EnumerateArray()) list.Add(new Target("node", $"{id}.{k++}", V3(at), true));
            }
        }
        using (var spots = JsonDocument.Parse(File.ReadAllText(Path.Combine(resources, "fishspots.json"))))
            foreach (var s in spots.RootElement.GetProperty("spots").EnumerateObject())
            {
                if (s.Value.GetProperty("territory").GetUInt32() != territory || !s.Value.TryGetProperty("stand", out var stand)) continue;
                var k = 0;
                foreach (var at in stand.EnumerateArray()) list.Add(new Target("fishing", $"{s.Name}.{k++}", V3(at), true));
            }
        // Cosmic Exploration's stellar missions: the gathering points of each route and the fishers' stands.
        using (var cosmic = JsonDocument.Parse(File.ReadAllText(Path.Combine(resources, "cosmicroutes.json"))))
        {
            foreach (var r in cosmic.RootElement.GetProperty("routes").EnumerateObject())
            {
                if (r.Value.GetProperty("territory").GetUInt32() != territory) continue;
                foreach (var n in r.Value.GetProperty("nodes").EnumerateArray())
                {
                    var a = n.EnumerateArray().Select(x => x.GetSingle()).ToArray();
                    list.Add(new Target("cosmic node", $"{r.Name}.{(uint)a[0]}", new Vector3(a[1], a[2], a[3]), true));
                }
            }
            var spot = 0;
            foreach (var f in cosmic.RootElement.GetProperty("fishing").EnumerateArray())
            {
                spot++;
                if (f.GetProperty("territory").GetUInt32() != territory) continue;
                var k = 0;
                foreach (var st in f.GetProperty("stands").EnumerateArray())
                {
                    var a = st.EnumerateArray().Select(x => x.GetSingle()).ToArray();
                    list.Add(new Target("cosmic fishing", $"{spot}.{k++}", new Vector3(a[0], a[1], a[2]), true));
                }
            }
        }
        using (var vendors = JsonDocument.Parse(File.ReadAllText(Path.Combine(resources, "vendors.json"))))
            foreach (var v in vendors.RootElement.GetProperty("vendors").EnumerateObject())
            {
                var a = v.Value.EnumerateArray().Select(x => x.GetSingle()).ToArray();
                if ((uint)a[0] == territory) list.Add(new Target("vendor", v.Name, new Vector3(a[1], 0, a[2]), false));
            }
        using (var mobs = JsonDocument.Parse(File.ReadAllText(Path.Combine(resources, "mobs.json"))))
            foreach (var m in mobs.RootElement.GetProperty("mobs").EnumerateObject())
            {
                var k = 0;
                foreach (var spawn in m.Value.EnumerateArray())
                {
                    var a = spawn.EnumerateArray().Select(x => x.GetSingle()).ToArray();
                    if ((uint)a[0] == territory) list.Add(new Target("mob", $"{m.Name}.{k}", new Vector3(a[1], 0, a[2]), false));
                    k++;
                }
            }
        return list;
    }

    /// <summary>
    /// The aetherytes of a territory and its aethernet shards (a town may have only shards): from the Level sheet
    /// where the row is in the files, otherwise from the zone map's marker for it (as the plugin does), which has
    /// no height.
    /// </summary>
    public static List<Target> Aetherytes(Bench bench, uint territory)
    {
        var list = new List<Target>();
        var levels = bench.Game.GetExcelSheet<Level>()!;
        var markers = bench.Game.GetSubrowExcelSheet<MapMarker>()!;
        foreach (var row in bench.Game.GetExcelSheet<Aetheryte>()!)
        {
            if (row.Territory.RowId != territory) continue;
            var kind = row.IsAetheryte ? "aetheryte" : "shard";
            var id = row.RowId.ToString(CultureInfo.InvariantCulture);
            if (row.Level.Count > 0 && levels.GetRowOrDefault(row.Level[0].RowId) is { } l)
            {
                list.Add(new Target(kind, id, new Vector3(l.X, l.Y, l.Z), true));
                continue;
            }
            if (row.Territory.ValueNullable?.Map.ValueNullable is not { } map || !markers.HasRow(map.MapMarkerRange)) continue;
            foreach (var m in markers.GetRow(map.MapMarkerRange))
            {
                var match = (m.DataType == 3 && m.DataKey.RowId == row.RowId) || (m.DataType == 4 && row.AethernetName.RowId != 0 && m.DataKey.RowId == row.AethernetName.RowId);
                if (!match) continue;
                var c = map.SizeFactor / 100f;
                list.Add(new Target(kind, id, new Vector3((m.X - 1024f) / c - map.OffsetX, 0, (m.Y - 1024f) / c - map.OffsetY), false));
                break;
            }
        }
        return list;
    }

    /// <summary>
    /// Where the cosmoliner stops of a Cosmic Exploration zone stand, with their names: the stops the game lists
    /// (<c>WKSAetheryte</c>: each a named place and the event object that is the stop), found where the zone's layout
    /// files place those event objects.
    /// </summary>
    public static List<(string Name, Vector3 At)> Cosmoliners(Bench bench, uint territory)
    {
        var places = bench.Game.GetExcelSheet<PlaceName>()!;
        var groups = bench.Game.GetSubrowExcelSheet<WKSAetheryteObjectGroup>()!;
        var stops = new Dictionary<uint, string>();
        foreach (var stop in bench.Game.GetExcelSheet<WKSAetheryte>()!)
        {
            if (stop.Name.RowId == 0 || !groups.HasRow(stop.ObjectGroup.RowId)) continue;
            var name = places.GetRowOrDefault(stop.Name.RowId)?.Name.ExtractText() ?? stop.Name.RowId.ToString(CultureInfo.InvariantCulture);
            // The group's first column is the stop's event object (EObj row).
            foreach (var member in groups.GetRow(stop.ObjectGroup.RowId)) stops.TryAdd(member.Unknown0, name);
        }
        var list = new List<(string, Vector3)>();
        foreach (var (_, layer) in bench.LoadZone(territory).Layers)
            foreach (var (id, at) in layer.EventObjects)
                if (stops.TryGetValue(id, out var name)) list.Add((name, at.Translation));
        return list;
    }

    /// <summary>
    /// The zone's own interaction links from the game's data: every NPC or event object of the zone (placed by the
    /// Level sheet or the zone's layout) whose event, directly or through a greeting or a topic menu, is a warp
    /// (<c>Warp</c>: ferries, boats, lifts, transporters) to a spot of the same zone (the warp's <c>Level</c> row).
    /// Each with the warp's own words ("Travel to the Isles of Umbra for 40 gil?").
    /// </summary>
    public static List<(string Name, Vector3 From, Vector3 To)> Links(Bench bench, uint territory)
    {
        var levels = bench.Game.GetExcelSheet<Level>()!;
        var warps = bench.Game.GetExcelSheet<Warp>()!;
        var npcs = bench.Game.GetExcelSheet<ENpcBase>()!;
        var objects = bench.Game.GetExcelSheet<EObj>()!;
        var topics = bench.Game.GetExcelSheet<TopicSelect>()!;
        var pre = bench.Game.GetExcelSheet<PreHandler>()!;

        // Where each NPC and event object of the zone stands.
        var placed = new List<(bool Npc, uint Id, Vector3 At)>();
        foreach (var l in levels)
            if (l.Territory.RowId == territory && l.Type is 8 or 45) placed.Add((l.Type == 8, l.Object.RowId, new Vector3(l.X, l.Y, l.Z)));
        foreach (var (_, layer) in bench.LoadZone(territory).Layers)
        {
            foreach (var (id, at) in layer.EventObjects) placed.Add((false, id, at.Translation));
            foreach (var (id, at) in layer.EventNpcs) placed.Add((true, id, at.Translation));
        }

        var list = new List<(string, Vector3, Vector3)>();
        // The same NPC is often both in the Level sheet and in the layout, a hair apart: one yalm decides.
        var seen = new HashSet<(uint, int, int, int)>();
        foreach (var (isNpc, id, at) in placed)
        {
            if (!seen.Add((id, (int)MathF.Round(at.X), (int)MathF.Round(at.Y), (int)MathF.Round(at.Z)))) continue;
            var events = isNpc
                ? npcs.GetRowOrDefault(id)?.ENpcData.Select(d => d.RowId).ToList() ?? new List<uint>()
                : objects.GetRowOrDefault(id) is { } o ? new List<uint> { o.Data.RowId } : new List<uint>();
            var found = new List<uint>();
            void Collect(uint e, int depth)
            {
                if (e == 0 || depth > 2) return;
                if (e >> 16 == 2 && warps.HasRow(e)) found.Add(e);
                else if (pre.GetRowOrDefault(e) is { } p) Collect(p.Target.RowId, depth + 1);
                else if (topics.GetRowOrDefault(e) is { } topic) foreach (var s in topic.Shop) Collect(s.RowId, depth + 1);
            }
            foreach (var e in events) Collect(e, 0);
            foreach (var w in found.Distinct())
            {
                var warp = warps.GetRow(w);
                if (levels.GetRowOrDefault(warp.PopRange.RowId) is not { } to || to.Territory.RowId != territory) continue;
                var words = warp.Question.ExtractText();
                if (words.Length == 0) words = warp.Name.ExtractText();
                list.Add(($"{(isNpc ? "NPC" : "object")} {id} \"{words}\"", at, new Vector3(to.X, to.Y, to.Z)));
            }
        }
        return list;
    }

    private static Vector3 V3(JsonElement e)
    {
        var a = e.EnumerateArray().Select(x => x.GetSingle()).ToArray();
        return new Vector3(a[0], a[1], a[2]);
    }

    /// <summary>The plugin's Resources folder, found from where the bench runs or where its sources were compiled.</summary>
    private static string Resources([System.Runtime.CompilerServices.CallerFilePath] string source = "")
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Path.GetDirectoryName(source) ?? "" })
        for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "plugins", "Provenance", "Resources");
            if (Directory.Exists(path)) return path;
        }
        throw new BenchException("The plugin's Resources folder was not found above the bench.");
    }

    /// <summary>
    /// A point on the ground near a target: within 3 yalms across (6 for an aetheryte, whose crystal stands on a wide
    /// base), on the floor nearest its height and no more than <see cref="StoreyOff"/> above or below it; for a target
    /// with no height, on any floor of its column. The walkable points round the
    /// target are looked for on small rings, nearest first; given <paramref name="from"/>, the nearest one with a
    /// complete path from there wins (a vendor behind a counter is reached from the customer's side), else the
    /// nearest of all.
    /// </summary>
    /// <summary>How far, in yalms, the ground nearest a place with a height may lie above or below it: further is another storey.</summary>
    public const float StoreyOff = 2f;

    public static Vector3? Ground(GroundMap map, ZoneScene scene, Target t, Vector3? from = null)
    {
        var reach = t.Kind is "aetheryte" or "shard" ? 6f : 3f;
        var candidates = new List<Vector3>();
        var heights = t.HasHeight ? new[] { t.At.Y } : Enumerable.Range(0, (int)((scene.Bounds.Max.Y - scene.Bounds.Min.Y) / 3) + 1).Select(i => scene.Bounds.Max.Y - i * 3f).ToArray();
        var halfY = t.HasHeight ? 5f : 1.5f;
        foreach (var y in heights)
            for (var r = 0f; r <= reach; r += reach / 2)
                for (var k = 0; k < (r == 0 ? 1 : 8); k++)
                {
                    var probe = new Vector3(t.At.X + r * MathF.Cos(k * MathF.PI / 4), y, t.At.Z + r * MathF.Sin(k * MathF.PI / 4));
                    if (map.Nearest(probe, reach / 2, halfY) is not { } q) continue;
                    if (Vector2.Distance(new Vector2(q.X, q.Z), new Vector2(t.At.X, t.At.Z)) > reach || (t.HasHeight && MathF.Abs(q.Y - t.At.Y) > 5)) continue;
                    if (!candidates.Any(c => Vector3.Distance(c, q) < 0.5f)) candidates.Add(q);
                }
        if (candidates.Count == 0) return null;
        List<Vector3>? within = null;
        if (t.HasHeight)
        {
            // The floor nearest the place's own height first: a floor a storey above or below is not where the place
            // is, even when a path happens to reach it (a storey is more than StoreyOff away).
            var nearest = candidates.Min(c => MathF.Abs(c.Y - t.At.Y));
            if (nearest > StoreyOff) return null;
            within = candidates.Where(c => MathF.Abs(c.Y - t.At.Y) <= StoreyOff).OrderBy(c => MathF.Abs(c.Y - t.At.Y)).ThenBy(c => Vector3.Distance(c, t.At)).ToList();
            candidates = candidates.Where(c => MathF.Abs(c.Y - t.At.Y) <= nearest + 0.5f).ToList();
        }
        var ordered = candidates.OrderBy(c => t.HasHeight ? Vector3.Distance(c, t.At) : Vector2.Distance(new Vector2(c.X, c.Z), new Vector2(t.At.X, t.At.Z))).ToList();
        if (from == null) return ordered[0];
        foreach (var c in ordered)
            if (map.FindPath(from.Value, c, 1, 1).IsComplete) return c;
        // None on that floor can be reached: ground a little lower or higher that can, still within StoreyOff of the
        // place, is where a player stands to reach it (a node at the foot of a rock whose nearest floor is the hollow
        // inside of the rock, say).
        if (within != null)
            foreach (var c in within)
                if (map.FindPath(from.Value, c, 1, 1).IsComplete) return c;
        return ordered[0];
    }

    /// <summary>What a whole-zone build measured.</summary>
    public sealed class ZoneBuild
    {
        public required GroundMap Map;
        public required List<GroundTile> Tiles;
        public required double[] TileMs;
        public required TimeSpan Wall;
        public required long PeakBytes;
        public required int Threads;
        /// <summary>Managed memory each tile's build allocated (its garbage, nearly all of it).</summary>
        public required long[] AllocBytes;
    }

    /// <summary>
    /// Builds every tile that can hold ground, on <paramref name="threads"/> threads, each with its own builder,
    /// and adds them to a new map. Measures each tile, the whole, and the managed memory at its peak (sampled every
    /// few milliseconds while the build runs, less what was in use before it).
    /// </summary>
    public static ZoneBuild BuildZone(ZoneScene scene, GroundSettings settings, int threads, List<TileCoord>? only = null)
    {
        var coords = only ?? GroundTileBuilder.TilesToBuild(scene, settings);
        var tiles = new GroundTile[coords.Count];
        var ms = new double[coords.Count];
        var alloc = new long[coords.Count];
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        var baseline = GC.GetTotalMemory(true);
        long peak = baseline;
        using var stop = new CancellationTokenSource();
        var sampler = new Thread(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                var now = GC.GetTotalMemory(false);
                if (now > Interlocked.Read(ref peak)) Interlocked.Exchange(ref peak, now);
                Thread.Sleep(2);
            }
        }) { IsBackground = true };
        sampler.Start();

        var wall = Stopwatch.StartNew();
        Parallel.For(0, coords.Count, new ParallelOptions { MaxDegreeOfParallelism = threads },
            () => new GroundTileBuilder(settings),
            (i, _, builder) =>
            {
                var bytes = GC.GetAllocatedBytesForCurrentThread();
                var watch = Stopwatch.StartNew();
                tiles[i] = builder.Build(scene, coords[i]);
                ms[i] = watch.Elapsed.TotalMilliseconds;
                alloc[i] = GC.GetAllocatedBytesForCurrentThread() - bytes;
                return builder;
            },
            _ => { });
        wall.Stop();
        stop.Cancel();
        sampler.Join();

        var map = new GroundMap(settings, Math.Max(1 << 14, coords.Count * 2));
        foreach (var tile in tiles) map.Add(tile);
        return new ZoneBuild { Map = map, Tiles = tiles.ToList(), TileMs = ms, Wall = wall.Elapsed, PeakBytes = peak - baseline, Threads = threads, AllocBytes = alloc };
    }

    /// <summary>What it took to get the first path on a zone nobody has built yet.</summary>
    public sealed record FirstPath(GroundPath Path, TimeSpan Time, int Tiles, int Rounds, GroundMap Map, TimeSpan Searching);

    /// <summary>The most tiles a first path may build before it is given up.</summary>
    public const int MaxFirstTiles = 800;

    /// <summary>
    /// The player's first trip in a zone: build the tiles the straight line from <paramref name="from"/> to
    /// <paramref name="to"/> crosses, widened by one tile, search, and while the search says it needs more tiles,
    /// build the most promising of them and search again. Stops when the path is complete or can't be, or after
    /// 400 rounds or <see cref="MaxFirstTiles"/> tiles.
    /// </summary>

    public static FirstPath TimeToFirstPath(ZoneScene scene, GroundSettings settings, Vector3 from, Vector3 to, int threads)
    {
        var watch = Stopwatch.StartNew();
        var map = new GroundMap(settings);
        var builders = new System.Collections.Concurrent.ConcurrentBag<GroundTileBuilder>();
        var built = 0;
        void Build(IEnumerable<TileCoord> coords)
        {
            var todo = coords.Where(c => !map.Has(c)).Distinct().ToList();
            Parallel.ForEach(todo, new ParallelOptions { MaxDegreeOfParallelism = threads }, c =>
            {
                var b = builders.TryTake(out var x) ? x : new GroundTileBuilder(settings);
                map.Add(b.Build(scene, c));
                builders.Add(b);
            });
            built += todo.Count;
        }

        var searching = new Stopwatch();
        GroundPath Search()
        {
            searching.Start();
            var found = map.FindPath(from, to);
            searching.Stop();
            return found;
        }

        Build(Widened(Line(settings, from, to)));
        var rounds = 1;
        var path = Search();
        // Each round builds the most promising of the tiles the search asks for, as many as there are threads (at
        // least four). Larger rounds, growing by half each time, were tried: they built about twice the tiles for the
        // same paths and took longer, because tiles cost far more than searches. A trip that would need more than
        // MaxFirstTiles tiles is given up (the goal is very likely out of reach on foot).
        var batch = Math.Max(4, threads);
        while (path.End == PathEnd.NeedsTiles && rounds < 400 && built < MaxFirstTiles)
        {
            Build(path.Needed.Take(Math.Min(batch, MaxFirstTiles - built)));
            rounds++;
            path = Search();
        }
        return new FirstPath(path, watch.Elapsed, built, rounds, map, searching.Elapsed);
    }

    /// <summary>The tiles a straight line crosses (seen from above), walked in small steps.</summary>
    public static IEnumerable<TileCoord> Line(GroundSettings settings, Vector3 from, Vector3 to)
    {
        var length = Vector2.Distance(new Vector2(from.X, from.Z), new Vector2(to.X, to.Z));
        var steps = Math.Max(1, (int)(length / (settings.TileSize / 8)));
        var seen = new HashSet<TileCoord>();
        for (var i = 0; i <= steps; i++)
            if (seen.Add(settings.TileOf(Vector3.Lerp(from, to, i / (float)steps)))) yield return settings.TileOf(Vector3.Lerp(from, to, i / (float)steps));
    }

    /// <summary>The tiles and their eight neighbours.</summary>
    public static IEnumerable<TileCoord> Widened(IEnumerable<TileCoord> tiles)
    {
        var seen = new HashSet<TileCoord>();
        foreach (var t in tiles)
            for (var dz = -1; dz <= 1; dz++)
                for (var dx = -1; dx <= 1; dx++)
                    if (seen.Add(new TileCoord(t.X + dx, t.Z + dz))) yield return new TileCoord(t.X + dx, t.Z + dz);
    }

    public static double Percentile(IReadOnlyList<double> sorted, double p)
        => sorted.Count == 0 ? double.NaN : sorted[Math.Min(sorted.Count - 1, (int)Math.Ceiling(p * sorted.Count) - 1 < 0 ? 0 : (int)Math.Ceiling(p * sorted.Count) - 1)];

}
