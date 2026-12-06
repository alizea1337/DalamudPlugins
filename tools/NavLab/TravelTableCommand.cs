using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Lumina.Excel.Sheets;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Nav.Maps;
using Provenance.Core.Logic.Nav.Move;

namespace NavLab;

/// <summary>Builds and checks the shipped travel-time table (plugins/Provenance/Resources/travel-times.bin).</summary>
public sealed class TravelTableCommand : ICommand
{
    public string Name => "traveltable";

    public string Help => "traveltable build [all|TERRITORY[,TERRITORY...]] [--out FILE] [--cell YALMS] [--threads N] | check [--file FILE] | zones [TERRITORY]\n"
        + "  | compare TERRITORY [--file FILE]\n"
        + "build: for every zone with an aetheryte (all, the default) or the zones named, builds the whole ground map and floods it from\n"
        + "each aetheryte: the seconds to each cell of a grid (16 yalms unless --cell), on the ground (with the zone's lifts, ferries and shards\n"
        + "from links.json that every character has) and, where the zone has flying, with flying (TravelTimeGrid). Zones named alone are put into the existing table, the others kept. Reports what it couldn't do.\n"
        + "check: the table parses, covers every zone it was built for, and still matches the game's zones and aetherytes (the release\n"
        + "check runs it; after a game patch a mismatch says to rebuild). zones: the zones with aetherytes; with a zone, its aetherytes'\n"
        + "places (Level row, else the map's marker without a height) and the aetheryte crystals its layout places. compare: the table's times on\n"
        + "the ground against real plans (MapTravelTimes, exact mode, no flying) from the zone's first aetheryte to 24 places on its ground.";

    public int Run(string[] args, Bench bench)
    {
        if (args.Length == 0) throw new BenchException(Help.Split('\n')[0]);
        var file = Option(args, args[0] == "build" ? "--out" : "--file") ?? Path.Combine(GroundBench.Resources(), TravelTimeTable.FileName);
        return args[0] switch
        {
            "build" => Build(bench, args, file),
            "check" => Check(bench, file),
            "zones" => args.Length > 1 ? ShowZone(bench, args) : ListZones(bench),
            "compare" => Compare(bench, args, file),
            _ => throw new BenchException(Help.Split('\n')[0]),
        };
    }

    /// <summary>The zones with aetherytes a teleport goes to, each with those aetherytes (rows of the Aetheryte sheet), in zones a player walks in.</summary>
    public static SortedDictionary<uint, List<uint>> ZonesWithAetherytes(Bench bench)
    {
        var walkable = LinkTableBuilder.Walkable(bench).ToHashSet();
        var zones = new SortedDictionary<uint, List<uint>>();
        foreach (var row in bench.Game.GetExcelSheet<Aetheryte>()!)
        {
            if (!row.IsAetheryte || row.Territory.RowId == 0 || !walkable.Contains(row.Territory.RowId)) continue;
            if (!zones.TryGetValue(row.Territory.RowId, out var list)) zones[row.Territory.RowId] = list = new List<uint>();
            list.Add(row.RowId);
        }
        return zones;
    }

    /// <summary>One zone's aetherytes: where the game's data puts each, and the crystals its layout places (a trip's goal for a hop).</summary>
    private static int ShowZone(Bench bench, string[] args)
    {
        var zone = bench.Need(args[1]);
        foreach (var t in GroundBench.Aetherytes(bench, zone.Territory))
            Console.WriteLine($"{t.Kind} {t.Id}: {Text.Show(t.At)}{(t.HasHeight ? " (Level)" : " (map marker, no height)")}");
        foreach (var at in GroundBench.LoadZone(bench, zone, args).Aetherytes)
            Console.WriteLine($"layout crystal: {Text.Show(at)}");
        return 0;
    }

    private static int ListZones(Bench bench)
    {
        foreach (var (zone, aetherytes) in ZonesWithAetherytes(bench))
            Console.WriteLine($"{zone}\t{bench.Zone(zone)?.Name}\t{string.Join(",", aetherytes)}");
        return 0;
    }

    private static int Build(Bench bench, string[] args, string file)
    {
        var all = ZonesWithAetherytes(bench);
        var which = args.Length > 1 && !args[1].StartsWith("--", StringComparison.Ordinal) ? args[1] : "all";
        List<uint> asked = which == "all"
            ? all.Keys.ToList()
            : which.Split(',').Select(t => uint.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id
                : throw new BenchException($"\"{t}\" is not a territory number")).ToList();
        var cell = GroundBench.Number(args, "--cell") ?? TravelTimeGrid.CellSize;
        var threads = GroundBench.Threads(args);
        var fixTable = NavFixTable.Read(File.ReadAllText(Path.Combine(GroundBench.Resources(), "nav-fixes.json")));
        var linkBytes = File.ReadAllBytes(LinksFile);
        LinkTable linkTable;
        using (var linkFile = new MemoryStream(linkBytes)) linkTable = LinkTable.Read(linkFile);
        var linksHash = TravelTimeTable.LinksHash(linkBytes);
        var territories = bench.Game.GetExcelSheet<TerritoryType>()!;

        var built = new List<ZoneTimeGrid>();
        var skipped = new List<TravelTimeTable.Skipped>();
        var clock = Stopwatch.StartNew();
        Console.WriteLine($"{asked.Count} zones, cells of {cell.ToString(CultureInfo.InvariantCulture)} yalms, ground maps on {threads} threads");
        foreach (var territory in asked)
        {
            var started = clock.Elapsed;
            void Skip(uint aetheryte, string why)
            {
                skipped.Add(new TravelTimeTable.Skipped(territory, aetheryte, why));
                Console.WriteLine($"  {territory}{(aetheryte != 0 ? $" aetheryte {aetheryte}" : "")}: left out: {why}");
            }
            try
            {
                if (!all.TryGetValue(territory, out var ids)) { Skip(0, "no aetheryte a teleport goes to"); continue; }
                if (bench.Zone(territory) is not { } zone) { Skip(0, "no zone scene"); continue; }
                var layout = GroundBench.LoadZone(bench, zone, args);
                var scene = layout.Scene;
                var fixes = fixTable.For(territory);
                GroundBench.ZoneBuild build;
                try { build = GroundBench.BuildZone(scene, GroundSettings.Game, threads, null, fixes); }
                catch (Exception e) when (e is not BenchException)
                {
                    // The zone's own ground map won't build whole: a fault of the map builder, which the player's game meets too.
                    // Left out with the failure marker, so the release check stops on it instead of passing without the zone.
                    Skip(0, $"{TravelTimeTable.Failed}its ground map can't be built whole ({e.GetType().Name} {Where(e)})");
                    continue;
                }
                using var map = build.Map;
                var places = GroundBench.Aetherytes(bench, territory).Where(t => t.Kind == "aetheryte").ToDictionary(t => uint.Parse(t.Id, CultureInfo.InvariantCulture));
                var starts = new List<(uint, Vector3)>();
                foreach (var id in ids)
                {
                    if (!places.TryGetValue(id, out var place)) { Skip(id, "no place for it in the game's data"); continue; }
                    if (Arrival(map, scene, place) is not { } ground) { Skip(id, "no ground near it on the map"); continue; }
                    starts.Add((id, ground));
                }
                var row = territories.GetRow(territory);
                var flying = FlightRule.HasFlightMap(row.TerritoryIntendedUse.RowId, row.AetherCurrentCompFlgSet.RowId);
                var links = ZoneLinks.Of(linkTable, territory);
                var grid = starts.Count == 0 ? null : TravelTimeGrid.Build(map, territory, starts, flying, Skip, cell, links: links);
                if (grid == null) { Skip(0, starts.Count == 0 ? "no aetheryte stands on its ground" : "its map has no ground"); continue; }
                built.Add(grid);
                var withGround = WithGround(map, grid);
                Console.WriteLine($"  {territory} {zone.Name}: {grid.Columns} x {grid.Rows} cells, {withGround} with ground; on the ground "
                    + string.Join(", ", grid.Aetherytes.Select(a => $"aetheryte {a.Id} reaches {a.Ground.Count(v => v != ZoneTimeGrid.None) * 100.0 / Math.Max(1, withGround):0}%"))
                    + $"{(flying ? "; with flying" : "")}; {links.Count(TravelTimeGrid.ForEveryone)} links; {(clock.Elapsed - started).TotalSeconds:0.0} s");
            }
            catch (Exception e) when (e is not BenchException)
            {
                Skip(0, $"{TravelTimeTable.Failed}{e.GetType().Name}: {e.Message}");
                Console.Error.WriteLine(e.StackTrace);
            }
        }

        // A build of some zones keeps the rest of the table as it was.
        TravelTimeTable? kept = null;
        if (which != "all" && File.Exists(file))
            using (var old = File.OpenRead(file)) kept = TravelTimeTable.Read(old);
        var redone = asked.ToHashSet();
        var claimed = all.Keys.Union(asked).ToList();
        if (kept != null) skipped.AddRange(kept.Left.Where(s => !redone.Contains(s.Territory)));
        var source = "the installed game's files (zones, collision, Aetheryte, Level, MapMarker, TerritoryType), read by navlab traveltable";
        var date = DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        // A build of some zones over a table built with another links table can't vouch for the zones it keeps: it keeps that table's hash,
        // so the check still says to rebuild the whole table.
        var writtenHash = linksHash;
        if (kept != null && kept.Links != linksHash)
        {
            writtenHash = kept.Links;
            Console.WriteLine("  warning: links.json changed since the kept zones were built; build all to bring the whole table up to date");
        }
        using (var output = File.Create(file))
        {
            if (kept != null) TravelTimeTable.Write(output, claimed, skipped, kept, built, source, date, writtenHash);
            else TravelTimeTable.Write(output, claimed, skipped, built, source, date, writtenHash);
        }
        Console.WriteLine($"wrote {file}: {new FileInfo(file).Length / 1024.0:0} KB, {built.Count} zones built in {clock.Elapsed.TotalMinutes:0.0} min, "
            + $"{skipped.Count(s => s.Aetheryte == 0 && redone.Contains(s.Territory))} zones and {skipped.Count(s => s.Aetheryte != 0 && redone.Contains(s.Territory))} aetherytes left out");
        return Check(bench, file);
    }

    /// <summary>The table's ground times against the planner's own plans on the zone's whole map, for a sense of how near the table comes.</summary>
    private static int Compare(Bench bench, string[] args, string file)
    {
        if (args.Length < 2) throw new BenchException("traveltable compare TERRITORY [--file FILE]");
        var zone = bench.Need(args[1]);
        TravelTimeTable table;
        using (var input = File.OpenRead(file)) table = TravelTimeTable.Read(input);
        var times = table.Zone(zone.Territory) ?? throw new BenchException($"The table has no times for zone {zone.Territory}.");
        var first = times.Aetherytes[0];
        var scene = GroundBench.Load(bench, zone, args);
        var fixes = NavFixTable.Read(File.ReadAllText(Path.Combine(GroundBench.Resources(), "nav-fixes.json"))).For(zone.Territory);
        using var map = GroundBench.BuildZone(scene, GroundSettings.Game, GroundBench.Threads(args), null, fixes).Map;
        var reached = map.CostsFrom(first.From, 6, 8) ?? throw new BenchException("The aetheryte's ground isn't on the map.");
        var goals = reached.Where((_, i) => i % Math.Max(1, reached.Count / 24) == 0).Take(24)
            .Select(p => new Vector3((p.Low.X + p.High.X) / 2, p.Entry.Y, (p.Low.Y + p.High.Y) / 2)).ToList();
        var maps = new LoadedTripMaps(map, null, fixes);
        Console.WriteLine($"zone {zone.Territory}, aetheryte {first.Id} from {Text.Show(first.From)}: the table on the ground against a real plan");
        var errors = new List<float>();
        foreach (var goal in goals)
        {
            if (map.Nearest(goal, 4, 4, walkOnly: true) is not { } at) continue;
            var planned = MapTravelTimes.Estimate(maps, p => map.Nearest(p, 6, 8, walkOnly: true), [first.From], at, 1, mayFly: false, TripTimeModel.Starting,
                CancellationToken.None).GetAwaiter().GetResult()[0];
            var looked = times.Seconds(first.Id, at, flying: false);
            if (planned is { } p && float.IsFinite(p) && looked is { } l && float.IsFinite(l)) errors.Add((l - p) / p);
            Console.WriteLine($"  {Text.Show(at)}: table {(looked is { } t ? t.ToString("0.0", CultureInfo.InvariantCulture) : "-")} s, "
                + $"plan {(planned is { } q ? q.ToString("0.0", CultureInfo.InvariantCulture) : "-")} s");
        }
        if (errors.Count > 0)
        {
            var sorted = errors.OrderBy(e => e).ToList();
            Console.WriteLine($"the table against the plans: median {sorted[sorted.Count / 2] * 100:+0;-0;0}%, worst {errors.Max(MathF.Abs) * 100:0}% over {errors.Count} places");
        }
        return 0;
    }

    /// <summary>The shipped links table, which the floods cross and the table's hash names.</summary>
    private static string LinksFile => Path.Combine(GroundBench.Resources(), "links.json");

    /// <summary>How many of the grid's cells have any ground in them (joined to an aetheryte or not), for the account.</summary>
    private static int WithGround(GroundMap map, ZoneTimeGrid grid)
    {
        var cells = new HashSet<int>();
        foreach (var p in map.Footprints())
        {
            int x0 = Cell(p.Low.X - grid.Origin.X, grid.Columns), x1 = Cell(p.High.X - grid.Origin.X, grid.Columns);
            int z0 = Cell(p.Low.Y - grid.Origin.Y, grid.Rows), z1 = Cell(p.High.Y - grid.Origin.Y, grid.Rows);
            for (var z = z0; z <= z1; z++)
                for (var x = x0; x <= x1; x++) cells.Add(z * grid.Columns + x);
        }
        return cells.Count;
        int Cell(float at, int count) => Math.Clamp((int)MathF.Floor(at / grid.CellSize), 0, count - 1);
    }

    /// <summary>How far round an aetheryte its arrival is looked for, and the most polygons counted of the ground there.</summary>
    private const float ArrivalReach = 12f;
    private const int ArrivalIsland = 20_000;

    /// <summary>
    /// Where a teleport puts the character beside an aetheryte, as far as the files tell: the ground round it (within
    /// <see cref="ArrivalReach"/> across, at its height where the data gives one, else on any floor) with the most ground joined to it on
    /// foot, the nearest of those. The crystal's own pedestal or a step beside it is often a scrap of ground of its own, which no flood
    /// leaves.
    /// </summary>
    private static Vector3? Arrival(GroundMap map, ZoneScene scene, Target place)
    {
        var heights = place.HasHeight ? [place.At.Y]
            : Enumerable.Range(0, (int)((scene.Bounds.Max.Y - scene.Bounds.Min.Y) / 3) + 1).Select(i => scene.Bounds.Max.Y - i * 3f).ToArray();
        var halfY = place.HasHeight ? 6f : 1.5f;
        Vector3? best = null;
        var most = 0;
        var bestAway = float.MaxValue;
        foreach (var y in heights)
            for (var r = 0f; r <= ArrivalReach; r += 3f)
                for (var k = 0; k < (r == 0 ? 1 : 12); k++)
                {
                    var probe = new Vector3(place.At.X + r * MathF.Cos(k * MathF.PI / 6), y, place.At.Z + r * MathF.Sin(k * MathF.PI / 6));
                    if (map.Nearest(probe, 1.5f, halfY, walkOnly: true) is not { } at) continue;
                    var away = Vector2.Distance(new Vector2(at.X, at.Z), new Vector2(place.At.X, place.At.Z));
                    if (away > ArrivalReach + 1.5f) continue;
                    var island = map.Reachable(at, ArrivalIsland);
                    if (island < most || island == most && away >= bestAway) continue;
                    (best, most, bestAway) = (at, island, away);
                }
        return best;
    }

    private static int Check(Bench bench, string file)
    {
        if (!File.Exists(file)) throw new BenchException($"No travel-time table at {file}. Build it with navlab traveltable build.");
        TravelTimeTable table;
        try
        {
            using var input = File.OpenRead(file);
            table = TravelTimeTable.Read(input);
        }
        catch (InvalidDataException e)
        {
            throw new BenchException($"The travel-time table can't be read: {e.Message}. Rebuild it with navlab traveltable build.");
        }
        var problems = table.Problems().ToList();
        // The floods crossed the zones' links: a changed links table changes the times.
        if (table.Links != TravelTimeTable.LinksHash(File.ReadAllBytes(LinksFile)))
            problems.Add("links.json differs from the one the table was built with (lifts, ferries and shards changed): rebuild the whole table");
        var game = ZonesWithAetherytes(bench);
        var claimed = table.Claimed.ToHashSet();
        foreach (var zone in game.Keys.Where(z => !claimed.Contains(z)))
            problems.Add($"zone {zone}: has aetherytes in the game but the table wasn't built for it");
        var left = table.Left.Where(s => s.Aetheryte != 0).Select(s => (s.Territory, s.Aetheryte)).ToHashSet();
        foreach (var zone in table.Zones.OrderBy(z => z))
        {
            if (!game.TryGetValue(zone, out var ids))
            {
                problems.Add($"zone {zone}: has times but no aetheryte in the game now");
                continue;
            }
            ZoneTimeGrid? times = null;
            try { times = table.Zone(zone); }
            catch (InvalidDataException) { }
            if (times == null) continue;
            var have = times.Aetherytes.Select(a => a.Id).ToHashSet();
            foreach (var id in ids.Where(id => !have.Contains(id) && !left.Contains((zone, id))))
                problems.Add($"zone {zone}: aetheryte {id} is in the game but has no times");
            foreach (var id in have.Where(id => !ids.Contains(id)))
                problems.Add($"zone {zone}: aetheryte {id} has times but isn't in the game now");
        }
        Console.WriteLine($"{file}: built {table.Built} for {table.Claimed.Count} zones; times for {table.Zones.Count}, "
            + $"{table.Left.Count(s => s.Aetheryte == 0)} zones and {table.Left.Count(s => s.Aetheryte != 0)} aetherytes left out:");
        foreach (var s in table.Left) Console.WriteLine($"  {s.Territory}{(s.Aetheryte != 0 ? $" aetheryte {s.Aetheryte}" : "")}: {s.Why}");
        if (problems.Count == 0)
        {
            Console.WriteLine("the table is whole and matches the game");
            return 0;
        }
        foreach (var p in problems) Console.Error.WriteLine("  problem: " + p);
        Console.Error.WriteLine($"{problems.Count} problems: rebuild the table with navlab traveltable build");
        return 1;
    }

    /// <summary>The first place outside the runtime an exception came from (for a reason in the table: no paths).</summary>
    private static string Where(Exception e)
        => new StackTrace(e).GetFrames().Select(f => f.GetMethod()).FirstOrDefault(m => m?.DeclaringType?.Namespace?.StartsWith("System", StringComparison.Ordinal) == false && !m.Name.StartsWith("Throw", StringComparison.Ordinal))
            is { } method ? $"in {method.DeclaringType!.Name}.{method.Name}" : "";

    private static string? Option(string[] args, string name)
    {
        var at = Array.IndexOf(args, name);
        return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
    }
}
