using System.Globalization;
using System.Numerics;
using Lumina.Excel.Sheets;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Air;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Nav.Maps;
using Provenance.Core.Logic.Nav.Move;
using Provenance.Modules.Sightseeing.Logic;

namespace NavLab;

/// <summary>
/// Every Sightseeing vista visited the plugin's way, offline: the trip from the zone's nearest aetheryte to the Level point (within 5,
/// floor resolved as in game), the walk from its end into the volume, and where that misses, the second try that lands on the Level
/// point itself. Says per vista whether the character ends inside the volume the game credits.
/// </summary>
public sealed class VistaReachCommand : ICommand
{
    public string Name => "vistareach";
    public string Help => "vistareach all|<territory>[,<territory>...] [--threads N] [--only id,id,...] [--aim-inside]\n"
        + "Plans each vista's visit as the plugin does: a flight that lands anywhere inside the shipped volume where the zone has a flight map, else\n"
        + "the trip from the nearest aetheryte to the Level point within 5 and the precise walk into the volume, then the landing on the Level point\n"
        + "where that walk misses (the plugin asks for that landing before the trip, too). Prints one line per vista\n"
        + "and the misses at the end. Maps come from the plugin's own map session; each trip starts on joined ground next to an aetheryte.\n"
        + "--aim-inside aims the trip at walkable ground inside the volume on its exact floor (as .scratch/research/vista-reach/zenith.patch).";

    private const float TripRange = 5f, OffMapAfter = 30f, OffMapRise = 10f;

    public int Run(string[] args, Bench bench)
    {
        GroundBench.Pin(args);
        if (args.Length == 0) throw new BenchException(Help.Split('\n')[0]);
        AimInside = args.Contains("--aim-inside");
        var only = Value(args, "--only")?.Split(',').Select(s => uint.Parse(s, CultureInfo.InvariantCulture)).ToHashSet();
        var levels = bench.Game.GetExcelSheet<Level>()!;
        var zones = bench.Game.GetExcelSheet<TerritoryType>()!;
        var volumes = VistaVolumes.Parse(File.ReadAllText(Path.Combine(GroundBench.Resources(), "vista-spots.json")));
        LinkTable linkTable;
        using (var file = File.OpenRead(Path.Combine(GroundBench.Resources(), "links.json"))) linkTable = LinkTable.Read(file);
        var wantedZones = args[0] == "all" ? null : args[0].Split(',').Select(s => uint.Parse(s, CultureInfo.InvariantCulture)).ToHashSet();

        var byZone = new SortedDictionary<uint, List<(uint Id, string Name, Vector3 Level, VistaVolume Volume)>>();
        foreach (var row in bench.Game.GetExcelSheet<Adventure>()!)
        {
            if (row.Level.RowId == 0 || levels.GetRowOrDefault(row.Level.RowId) is not { } level || level.Territory.RowId == 0) continue;
            if (only != null && !only.Contains(row.RowId)) continue;
            if (wantedZones != null && !wantedZones.Contains(level.Territory.RowId)) continue;
            var at = new Vector3(level.X, level.Y, level.Z);
            var volume = volumes.TryGetValue(row.RowId, out var v) ? v : VistaVolume.FromLevel(at, level.Radius);
            if (!byZone.TryGetValue(level.Territory.RowId, out var list)) byZone[level.Territory.RowId] = list = new();
            list.Add((row.RowId, row.Name.ExtractText(), at, volume));
        }

        var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var misses = new List<string>();
        var fixTable = NavFixTable.Read(File.ReadAllText(Path.Combine(GroundBench.Resources(), "nav-fixes.json")));
        // The plugin's own map session builds each zone's maps (ground and flight), so the floor is resolved by the plugin's
        // NavTripMaps.ResolveFloor on the same NavMaps the game uses, not by a copy of it.
        using var maps = new NavMaps(new MapEnvironment
        {
            Files = path => bench.Game.FileExists(path) ? bench.Game.GetFile(path)?.Data : null,
            Fixes = fixTable,
            Plan = new WorkerPlan(GroundBench.Threads(args), ThreadPriority.Normal, false),
            HoldBuildersForFlight = false,
        }) { Enabled = true };
        foreach (var (territory, vistas) in byZone)
        {
            var zone = bench.Zone(territory) ?? throw new BenchException($"Territory {territory} is gone.");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var offline = GroundBench.LoadZone(bench, zone, args);
            var layout = MapSessionCommand.Layout(bench, offline);
            var fixes = fixTable.For(territory);
            maps.Enter(layout, offline.Aetherytes.Count > 0 ? offline.Aetherytes[0] : Vector3.Zero);
            if (!maps.WaitSettled(TimeSpan.FromMinutes(20)) || maps.Ground is not { } ground)
            {
                Console.WriteLine($"{territory} {zone.Name}: the map session did not finish ({maps.Progress.Words})");
                foreach (var v in vistas) misses.Add($"{territory}\t{v.Id}\t{v.Name}\tno map\t{maps.Progress.Words}");
                continue;
            }
            var row = zones.GetRow(territory);
            var air = maps.Air;
            var tripMaps = new LoadedTripMaps(ground, air, fixes);
            var links = ZoneLinks.Of(linkTable, territory);
            var places = GroundBench.Aetherytes(bench, territory);
            var starts = places.Select(a => (Place: a, Start: Start(ground, a, offline.Aetherytes))).Where(s => s.Start != null).ToList();
            var startList = starts.Select(s => s.Start!.Value.At).Distinct().ToList();
            Console.WriteLine($"{territory} {zone.Name}: {vistas.Count} vistas, {startList.Count} aetheryte starts "
                + string.Join(" ", places.Select(a => $"{a.Kind}{a.Id}@{Text.Show(a.At)}"
                    + (starts.FirstOrDefault(s => s.Place == a).Start is { } st ? $"->{Text.Show(st.At)}[{st.Island}{(st.Island >= MainIsland ? "+" : "")}]" : "->none")))
                + $", flight map {(air != null ? "yes" : "no")}, mount {(row.Mount ? "yes" : "no")} ({clock.Elapsed.TotalSeconds:0} s to build, {maps.Progress.Words})");
            foreach (var vista in vistas)
            {
                var (kind, detail) = Visit(vista.Id, vista.Level, vista.Volume, startList, tripMaps, maps, ground, links, air != null, row.Mount);
                counts[kind] = counts.GetValueOrDefault(kind) + 1;
                var puzzle = JumpRoutes.NeedsPuzzle(vista.Id) ? " [jump puzzle]" : "";
                var line = $"{territory}\t{vista.Id}\t{vista.Name}\t{kind}{puzzle}\t{detail}";
                Console.WriteLine("  " + line);
                if (kind is not ("walks in" or "lands in")) misses.Add(line);
            }
        }
        Console.WriteLine();
        Console.WriteLine(string.Join(", ", counts.Select(c => $"{c.Key}: {c.Value}")));
        Console.WriteLine("misses:");
        foreach (var m in misses) Console.WriteLine("  " + m);
        return 0;
    }

    /// <summary>From the nearest starts (a teleport may put the player at any of them): the first that reaches, else the nearest one's miss.</summary>
    private static (string Kind, string Detail) Visit(uint id, Vector3 level, VistaVolume volume, List<Vector3> starts, LoadedTripMaps maps, NavMaps session,
        GroundMap ground, IReadOnlyList<NavLink> links, bool mayFly, bool mayMount)
    {
        if (starts.Count == 0) return ("no start", "no aetheryte or shard on the ground map");
        (string Kind, string Detail)? first = null;
        foreach (var from in starts.OrderBy(s => Vector3.DistanceSquared(s, level)).Take(4))
        {
            var result = VisitFrom(from, id, level, volume, maps, session, ground, links, mayFly, mayMount);
            if (result.Kind is "walks in" or "lands in") return result;
            first ??= result;
        }
        return first!.Value;
    }

    private static (string Kind, string Detail) VisitFrom(Vector3 from, uint id, Vector3 level, VistaVolume volume, LoadedTripMaps maps, NavMaps session,
        GroundMap ground, IReadOnlyList<NavLink> links, bool mayFly, bool mayMount)
    {
        var variation = new TripVariation(1);
        var times = new TripTimeModel();
        TripPlan Plan(TripRequest r) => TripPlanner.Plan(maps, r, CancellationToken.None, links, variation, times).GetAwaiter().GetResult();

        // First a flight that lands anywhere inside the volume.
        if (mayFly && !JumpRoutes.NeedsPuzzle(id))
        {
            var into = Plan(new TripRequest(from, level, Trip.LandOnGoalNear, mayFly, mayMount, Mounted: false, Flying: false, Diving: false) { LandIn = volume.Area });
            if (into.Failure == null) return ("lands in", $"first flight, {Vector3.Distance(End(into), level):0.00} from the point, {Margins(volume, End(into))}");
        }

        // The trip to the Level point: the floor resolved as the game's navigator does before planning.
        var request = new TripRequest(from, level, TripRange, mayFly, mayMount, Mounted: false, Flying: false, Diving: false) { Floor = RouteFloor.Nearby };
        var floor = NavTripMaps.ResolveFloor(session, RouteFloor.Nearby, from, level, mayFly).Value;
        if (floor is { } f) request = request with { To = f, FloorHint = level };
        var inside = AimInside ? InsidePoint(ground, volume, level) : null;
        var joinNote = "";
        if (inside is { } i)
        {
            // As zenith.patch has VistaTrip do it: the inside point as the exact goal, still within the trip's 5.
            request = request with { To = i, Floor = RouteFloor.Exact, FloorHint = null };
            var joined = ground.NearestJoined(i, 8f, 40f, from, walkOnly: true);
            joinNote = joined is { } j && Vector3.Distance(j, i) < 0.5f ? " [inside point joined]"
                : $" [inside point {Text.Show(i)} not joined; nearest joined {(joined is { } jj ? $"{Text.Show(jj)}, {Vector2.Distance(new(jj.X, jj.Z), new(i.X, i.Z)):0.0} across, {jj.Y - i.Y:+0.0;-0.0} up" : "none within 8")}]";
        }
        var plan = Plan(request);
        var tripNote = "";
        Vector3? end = null;
        if (plan.Failure != null) tripNote = $"trip from {Text.Show(from)} failed: {plan.Failure}{joinNote}";
        else
        {
            end = plan.Legs.Count > 0 ? End(plan) : from;
            tripNote = $"trip from {Text.Show(from)} ends {Vector3.Distance(end.Value, level):0.0} from the point ({Legs(plan)}){joinNote}";
        }

        // The visit: a precise walk on foot into the volume, unless the trip ended on other ground far above or below.
        var walkNote = "";
        if (end is { } e)
        {
            if (Vector3.Distance(e, level) > OffMapAfter && MathF.Abs(e.Y - level.Y) > OffMapRise) walkNote = "ended on other ground";
            else if (volume.Contains(e)) return ("walks in", tripNote + ", already inside");
            else
            {
                var stand = volume.Stand(level);
                var walkFrom = ground.Nearest(e, 2, 3, walkOnly: true) ?? e;
                var walk = Plan(new TripRequest(walkFrom, stand, volume.WalkRange(stand), MayFly: false, MayMount: false, Mounted: false, Flying: false, Diving: false) { PreciseEnd = true });
                if (walk.Failure != null) walkNote = $"walk failed: {walk.Failure}";
                else
                {
                    var stop = walk.Legs.Count > 0 ? walk.Legs[^1].Points[^1] : walkFrom;
                    if (volume.Contains(stop)) return ("walks in", $"{tripNote}, walk {Vector3.Distance(walkFrom, stand):0.0} to {Margins(volume, stop)}");
                    walkNote = $"walk stops outside ({Margins(volume, stop)})";
                }
            }
        }

        // The second try: a flight that lands on the Level point itself (not for jump puzzles, only where flying is allowed).
        if (JumpRoutes.NeedsPuzzle(id)) return ("puzzle, not reached", $"{tripNote}; {walkNote}");
        if (!mayFly) return ("misses, no flying", $"{tripNote}; {walkNote}");
        var landFrom = from;
        var land = Plan(new TripRequest(landFrom, level, Trip.LandOnGoalNear, mayFly, mayMount, Mounted: false, Flying: false, Diving: false) { LandOnGoal = true });
        if (land.Failure != null) return ("misses, can't land", $"{tripNote}; {walkNote}; landing: {land.Failure}");
        var down = End(land);
        if (Vector3.Distance(down, level) > Trip.LandOnGoalNear + 0.01f)
            return ("misses, lands away", $"{tripNote}; {walkNote}; lands at {Text.Show(down)}, {Vector3.Distance(down, level):0.00} from the point");
        if (volume.Contains(down)) return ("lands in", $"{tripNote}; {walkNote}; lands {Vector3.Distance(down, level):0.00} from the point");
        // Landed on the point but outside the volume: the visit walks into it again.
        var standAgain = volume.Stand(level);
        var after = Plan(new TripRequest(down, standAgain, volume.WalkRange(standAgain), MayFly: false, MayMount: false, Mounted: false, Flying: false, Diving: false) { PreciseEnd = true });
        if (after.Failure == null && (after.Legs.Count > 0 ? after.Legs[^1].Points[^1] : down) is var last && volume.Contains(last))
            return ("lands in", $"{tripNote}; {walkNote}; lands {Vector3.Distance(down, level):0.00} from the point, walks in to {Margins(volume, last)}");
        return ("misses, lands outside", $"{tripNote}; {walkNote}; lands at {Text.Show(down)}, {Margins(volume, down)}; walk after: {after.Failure ?? "stops outside"}");
    }

    private static bool AimInside;

    /// <summary>The ground map's walkable point nearest the stand point, if it lies inside the volume.</summary>
    private static Vector3? InsidePoint(GroundMap ground, VistaVolume volume, Vector3 level)
    {
        var stand = volume.Stand(level);
        return ground.Nearest(stand, MathF.Max(volume.Half.X, volume.Half.Z) + 0.5f, volume.Half.Y + 1f, walkOnly: true) is { } p && volume.Contains(p) ? p : null;
    }

    /// <summary>A start whose island joins at least this many polygons stands on the zone's ground, not on a disc, a ring or a crate top.</summary>
    private const int MainIsland = 1000;

    /// <summary>How far across from the aetheryte (or its map marker) a start may lie: the plaza round a crystal reaches about 12.</summary>
    private const float StartReach = 16f;

    /// <summary>
    /// Where a teleport puts the character: real walkable ground next to the aetheryte, on the zone's joined ground. A map marker has no
    /// height, so the aetheryte placed in the zone's layout within <see cref="StartReach"/> gives it one where there is such an aetheryte.
    /// Candidates lie on rings round the aetheryte; those on an island of at least <see cref="MainIsland"/> polygons win, else the largest
    /// island; among them the nearest. Never the floating disc under the crystal or the inside of its ring.
    /// </summary>
    private static (Vector3 At, int Island)? Start(GroundMap ground, Target place, IReadOnlyList<Vector3> placed)
    {
        var centre = place.At;
        float? height = place.HasHeight ? centre.Y : null;
        if (height == null)
        {
            var match = placed.Where(p => Vector2.Distance(new(p.X, p.Z), new(centre.X, centre.Z)) <= StartReach)
                .OrderBy(p => Vector2.Distance(new(p.X, p.Z), new(centre.X, centre.Z))).Cast<Vector3?>().FirstOrDefault();
            if (match is { } m) { centre = m; height = m.Y; }
        }
        // The heights to look at: the aetheryte's own, else the floors of the marker's column (the highest and the one nearest 0).
        var heights = height is { } h ? new[] { h }
            : new[] { ground.Nearest(centre with { Y = 1000 }, 6, 1400, walkOnly: true), ground.Nearest(centre, 6, 400, walkOnly: true) }
                .OfType<Vector3>().Select(p => p.Y).Distinct().ToArray();
        var candidates = new List<Vector3>();
        foreach (var y in heights)
            for (var r = 0f; r <= StartReach; r += 2f)
                for (var k = 0; k < (r == 0 ? 1 : 16); k++)
                {
                    var probe = new Vector3(centre.X + r * MathF.Cos(k * MathF.PI / 8), y, centre.Z + r * MathF.Sin(k * MathF.PI / 8));
                    if (ground.Nearest(probe, 1.5f, 6f, walkOnly: true) is not { } q) continue;
                    if (Vector2.Distance(new(q.X, q.Z), new(centre.X, centre.Z)) > StartReach) continue;
                    if (!candidates.Any(c => Vector3.Distance(c, q) < 0.5f)) candidates.Add(q);
                }
        if (candidates.Count == 0) return null;
        var sized = candidates.Select(c => (At: c, Island: ground.Reachable(c, MainIsland))).ToList();
        var best = sized.Max(c => c.Island);
        var floor = best >= MainIsland ? MainIsland : best;
        float Off(Vector3 c) => height is { } hh ? Vector3.Distance(c, centre with { Y = hh }) : Vector2.Distance(new(c.X, c.Z), new(centre.X, centre.Z));
        return sized.Where(c => c.Island >= floor).OrderBy(c => Off(c.At)).First();
    }

    /// <summary>Where the plan leaves the character: a landing leg ends hovering over the ground, and the mount settles onto it.</summary>
    private static Vector3 End(TripPlan plan)
        => plan.Legs[^1] is { Kind: LegKind.Fly, Land: true } landing ? landing.Points[^1] - Vector3.UnitY * TripPlanner.Hover : plan.Legs[^1].Points[^1];

    private static string Legs(TripPlan plan) => string.Join("+", plan.Legs.Select(l => l.Kind.ToString().ToLowerInvariant() + (l.Land ? "/land" : "")));

    private static string Margins(VistaVolume v, Vector3 p)
        => $"margins {v.HorizontalMargin(p).ToString("0.00", CultureInfo.InvariantCulture)} across, {v.VerticalMargin(p).ToString("0.00", CultureInfo.InvariantCulture)} up";

    private static string? Value(string[] args, string name) => Array.IndexOf(args, name) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}
