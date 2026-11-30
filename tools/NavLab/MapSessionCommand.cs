using System.Diagnostics;
using System.Numerics;
using Lumina.Excel.Sheets;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Maps;

namespace NavLab;

/// <summary>
/// The plugin's whole map building as it runs in game, on a zone read from the files: the zone handed over as the game
/// reader would hand it (what it places, by collision file and transform), put together by the plugin's own assembler,
/// built by its session at a speed, saved, and entered again from the saved map.
/// </summary>
public sealed class MapSessionCommand : ICommand
{
    public string Name => "mapsession";

    public string Help => "mapsession <zone> [--speed gentle|normal|fast|all] [--physical <n>] [--efficiency <n>] [--workers <n>] [--no-hold] [--sizes] [--keep <folder>]\n"
        + "Builds the zone as the plugin does in game (assembler, background session, saved map) and reports the time to\n"
        + "the tiles round the start, to the ground, to the flight map, the memory, the saved size, and the time to enter\n"
        + "it again from the saved map. --physical, --efficiency: this PC's cores and how many are efficiency cores (for the\n"
        + "plan); --workers: so many builders whatever the speed; --no-hold: builders keep going while the flight map is\n"
        + "made; --sizes: where a saved tile's bytes go.";

    /// <summary>--sizes: where a saved tile's bytes go, by Detour's parts.</summary>
    private static bool Sizes;

    /// <summary>The builders wait while the flight map is made (the plugin's way); --no-hold to compare.</summary>
    private static bool Hold = true;

    public int Run(string[] args, Bench bench)
    {
        if (args.Length == 0) throw new BenchException(Help);
        var info = bench.Need(args[0]);
        var speeds = Value(args, "--speed") switch
        {
            null or "normal" => new[] { MapBuildSpeed.Normal },
            "gentle" => new[] { MapBuildSpeed.Gentle },
            "fast" => new[] { MapBuildSpeed.Fast },
            "all" => new[] { MapBuildSpeed.Gentle, MapBuildSpeed.Normal, MapBuildSpeed.Fast },
            var other => throw new BenchException($"No speed \"{other}\"."),
        };
        var efficiency = int.TryParse(Value(args, "--efficiency"), out var e) ? e : 0;
        var physical = int.TryParse(Value(args, "--physical"), out var p) ? p : Environment.ProcessorCount;
        var workers = int.TryParse(Value(args, "--workers"), out var n) ? n : 0;
        Sizes = args.Contains("--sizes");
        Hold = !args.Contains("--no-hold");

        var zone = bench.LoadZone(info.Territory);
        var layout = Layout(bench, zone);
        Console.WriteLine($"zone {info.Territory} {info.Name}: {layout}");

        // The assembler must give the bench's own scene.
        var notes = new List<string>();
        var clock = Stopwatch.StartNew();
        var assembled = SceneAssembler.Build(layout, Files(bench), CancellationToken.None, notes);
        Console.WriteLine($"assembled in {clock.ElapsedMilliseconds} ms: {assembled.Instances.Count} placements, {assembled.TriangleCount:N0} triangles "
                          + $"(bench scene {zone.Scene.Instances.Count}, {zone.Scene.TriangleCount:N0}); {notes.Count} notes");
        if (assembled.TriangleCount != zone.Scene.TriangleCount) Console.WriteLine("  DIFFERENT from the bench's scene");

        foreach (var speed in speeds)
        {
            var folder = Value(args, "--keep") ?? Path.Combine(Path.GetTempPath(), "navlab-maps-" + Guid.NewGuid().ToString("N"));
            try
            {
                var plan = WorkerPlan.For(speed, Environment.ProcessorCount, physical, efficiency);
                if (workers > 0) plan = plan with { Workers = workers };
                Console.WriteLine();
                Console.WriteLine($"{speed}: {plan.Workers} workers at {plan.Priority}{(plan.EfficiencyCoresOnly ? " (efficiency cores in game; not pinned here)" : "")}"
                                  + (Hold ? "" : ", builders not held for the flight map"));
                Run(layout, folder, plan, "first visit", Files(bench));
                Run(layout, folder, plan, "second visit", Files(bench));
                var (zones, bytes) = new FolderMapStore(folder).Size();
                Console.WriteLine($"  saved: {zones} file, {bytes / 1024.0 / 1024.0:0.00} MB");
            }
            finally
            {
                if (Value(args, "--keep") == null && Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        }
        return 0;
    }

    private static Func<string, byte[]?> Files(Bench bench) => path => bench.Game.FileExists(path) ? bench.Game.GetFile(path)?.Data : null;

    private static void Run(ZoneLayout layout, string folder, WorkerPlan plan, string what, Func<string, byte[]?> files)
    {
        GC.Collect();
        var before = GC.GetTotalMemory(true);
        var store = new FolderMapStore(folder);
        var log = new List<string>();
        using var maps = new NavMaps(new MapEnvironment
        {
            Files = files,
            Store = store,
            Plan = plan,
            Log = line => { lock (log) log.Add(line); },
            HoldBuildersForFlight = Hold,
        });
        maps.Enabled = true;
        var start = layout.Aetherytes.Count > 0 ? layout.Aetherytes[0] : Vector3.Zero;
        var clock = Stopwatch.StartNew();
        maps.Enter(layout, start);
        double? near = null, ground = null, flight = null;
        long peak = 0;
        var peakWhen = "";
        var nearCount = -1;
        while (!maps.WaitSettled(TimeSpan.FromMilliseconds(20)))
        {
            var p = maps.Progress;
            var heap = GC.GetTotalMemory(false);
            if (heap > peak) { peak = heap; peakWhen = $"{clock.Elapsed.TotalSeconds:0.0} s, {p.Phase}, {p.TilesDone} tiles, flight {p.Flight}"; }
            if (nearCount < 0 && p.Phase == MapPhase.Building) nearCount = Math.Min(25, p.TilesTotal);
            if (near == null && nearCount >= 0 && p.TilesDone >= nearCount) near = clock.Elapsed.TotalSeconds;
            if (ground == null && p.TilesTotal > 0 && p.TilesDone >= p.TilesTotal) ground = clock.Elapsed.TotalSeconds;
            if (flight == null && p.Flight is FlightState.Ready or FlightState.Failed) flight = clock.Elapsed.TotalSeconds;
            if (clock.Elapsed > TimeSpan.FromMinutes(20)) break;
        }
        var total = clock.Elapsed.TotalSeconds;
        GC.Collect();
        GC.WaitForPendingFinalizers();
        var kept = GC.GetTotalMemory(true) - before;
        var progress = maps.Progress;
        var counts = maps.Counts;
        ground ??= total;
        flight ??= progress.Flight is FlightState.NotHere ? null : total;
        Console.WriteLine($"  {what}: {progress.Words}; first {Math.Max(0, nearCount)} tiles {near ?? total:0.00} s, ground {ground:0.00} s, "
                          + $"flight {(flight is { } f ? $"{f:0.00} s" : "none")}, all {total:0.00} s; {counts.Built} built, {counts.Loaded} saved, "
                          + $"{counts.Problems} problems, {counts.Failed} failed; managed heap peak +{(peak - before) / 1024.0 / 1024.0:0} MB (garbage included), kept +{kept / 1024.0 / 1024.0:0} MB; peak at {peakWhen}");
        if (Sizes && what == "first visit" && maps.Ground is { } map) SizeBreakdown(map);
        GC.KeepAlive(maps);
        foreach (var line in log.Where(l => l.Contains("failed") || l.Contains("damaged") || l.Contains("missing"))) Console.WriteLine("    " + line);
    }

    private static void SizeBreakdown(GroundMap map)
    {
        long whole = 0, saved = 0, bv = 0, tiles = 0;
        foreach (var coord in map.Tiles())
        {
            var tile = map.Tile(coord);
            if (tile?.Data is not { } d) continue;
            tiles++;
            bv += d.header.bvNodeCount;
            whole += tile.ToBytes().Length;
            saved += tile.ToBytes(map.Settings).Length;
        }
        Console.WriteLine($"  sizes: {tiles} tiles; {whole / 1048576.0:0.0} MB with the search tree, {saved / 1048576.0:0.0} MB as saved without it ({bv:N0} tree nodes)");
    }

    /// <summary>The zone as the game reader hands it over: the ground's folder, and every other placement by its file or shape.</summary>
    private static ZoneLayout Layout(Bench bench, OfflineZone zone)
    {
        var pieces = new List<LayoutPiece>();
        for (var i = 0; i < zone.Scene.Instances.Count; i++)
        {
            var at = zone.Scene.Instances[i];
            if (at.Origin == ColliderOrigin.Terrain) continue;
            var name = zone.MeshNames[at.Mesh];
            var shape = name switch
            {
                "(box)" => PieceShape.Box,
                "(sphere)" => PieceShape.Sphere,
                "(cylinder)" => PieceShape.Cylinder,
                "(plane)" => PieceShape.Plane,
                "(planetwosided)" => PieceShape.PlaneTwoSided,
                _ => PieceShape.Mesh,
            };
            pieces.Add(new LayoutPiece(shape, shape == PieceShape.Mesh ? name : "", at.World, at.MaterialId, at.MaterialMask, at.Origin, at.Key));
        }
        var row = bench.Game.GetExcelSheet<TerritoryType>()!.GetRow(zone.Zone.Territory);
        // In game the aetherytes come from the layout with their heights; here the sheets often lack them, so the
        // flight bench's own seeds stand in (aetherytes with a height, and the places Provenance knows in the zone).
        var aetherytes = AirLab.Seeds(bench, zone.Zone.Territory);
        var folder = zone.Files.TerrainFolder.Length > 0 ? zone.Files.TerrainFolder : "bg/" + zone.Zone.Bg[..zone.Zone.Bg.LastIndexOf("/level/", StringComparison.Ordinal)];
        return new ZoneLayout
        {
            Territory = zone.Zone.Territory,
            TerrainFolders = new[] { folder },
            Pieces = pieces,
            Aetherytes = aetherytes,
            Flight = FlightRule.HasFlightMap(row.TerritoryIntendedUse.RowId, row.AetherCurrentCompFlgSet.RowId),
        };
    }

    private static string? Value(string[] args, string name)
    {
        var at = Array.IndexOf(args, name);
        return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
    }
}
