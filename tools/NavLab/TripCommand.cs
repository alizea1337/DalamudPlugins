using System.Globalization;
using System.Numerics;
using Provenance.Core.Logic.Nav.Air;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Nav.Maps;
using Provenance.Core.Logic.Nav.Move;
using Provenance.Core.Logic.Run;

namespace NavLab;

/// <summary>One trip planned as the plugin plans it (<see cref="TripPlanner"/>), on the bench's maps of the zone round the two points.</summary>
public sealed class TripCommand : ICommand
{
    public string Name => "trip";

    public string Help => "trip <territory> <x y z> <x y z> [--range R] [--seed N] [--exact] [--air] [--around N] [request options] [stage options]\n"
        + "Plans a trip from the first point to the second as the plugin does (TripPlanner): mounted and allowed to fly;\n"
        + "--air starts it in flight, --walk on foot with no mount and no flying. The ground map is built for the tiles within --around yalms (default 160) of the\n"
        + "two points (the log's replay line names enough for a long trip). The flight map uses the loaded layout's aetherytes. Prints the legs, checks each flight against\n"
        + "the zone's triangles, and shows whether the landing is joined on foot to the goal.\n"
        + "Replaying a report: the debug log's \"plan asked\" line ends with these arguments (after \"replay: navlab trip\").\n"
        + "Request options: --seed N (the trip's seed), --exact (exact mode), --precise (an exact end), --floor exact|nearby|flag,\n"
        + "--links none|all|id,id,... (the zone's links from the shipped links.json; default none), --unmounted, --no-mount,\n"
        + "--no-fly, --dive, --no-walk-off, --times name=value,... (the time model's values measured on the tester's PC, as logged),\n"
        + "--keep ground|flight|links|secondground|secondflight (the kind a re-plan keeps), --through x/y/z (the point the second\n"
        + "way it keeps passes through), --best (a re-plan after getting stuck: the best way),\n"
        + "--no-shortcuts (keep the original ground route after a mount got stuck at a shortcut),\n"
        + "--bow-side left|right (the side the trip's first bows took; its re-plans keep it),\n"
        + "--exact-landing (a saved landing:\n"
        + "the first landing that works), --land-on-goal (a vista on a plank: a flight lands on the goal itself),\n"
        + "--land-in x,y,z,hx,hy,hz,yaw,box|cylinder (a flight lands anywhere inside that area: middle, half sizes, turn), --refused-landing x/y/z (a landing the game wouldn't set the mount down on: no landing near it),\n"
        + "--refused-before x/y/z (one refused on an earlier trip to the same place: no landing near it either),\n"
        + "--search detour|polyanya (the search over the ground; default the plugin's; add detour to a line logged by 0.62.0 or before),\n"
        + "--ride-follows (a walk out of a building with a ride to follow: no Sprint),\n"
        + "--drop-extra (the plan in game dropped its extra candidate's search for time; the log's result line says so).\n"
        + "--no-exits: ways may lead through the zone's exits (as before they were kept out of them).\n"
        + "--picture FILE.svg draws the planned way into one picture: from above (whole and its end close up) and from the side over the\n"
        + "ground beneath it (whole, and its end at true scale), every leg and corner, the steps between legs dashed.";

    public int Run(string[] args, Bench bench)
    {
        GroundBench.Pin(args);
        if (args.Length < 7) throw new BenchException(Help.Split('\n')[0]);
        var zone = bench.Need(args[0]);
        TripReplay asked;
        try { asked = TripReplay.Read(args); }
        catch (FormatException e) { throw new BenchException(e.Message); }
        foreach (var unknown in TripReplay.Unknown(args, LabOptions))
            Console.WriteLine($"  warning: {unknown} is no option of the trip command; it is passed over (a typo plans another trip)");
        var request = asked.Request;
        var (from, to) = (request.From, request.To);
        var around = GroundBench.Number(args, "--around") ?? TripReplay.DefaultAround;
        // No flight map is built for a trip that can't fly.
        var walkOnly = !request.MayFly && !request.InAir;
        var settings = GroundBench.Settings(args);
        var layout = GroundBench.LoadZone(bench, zone, args);
        var scene = layout.Scene;
        var fixes = NavFixTable.Read(File.ReadAllText(Path.Combine(GroundBench.Resources(), "nav-fixes.json"))).For(zone.Territory);

        var only = new List<TileCoord>();
        var (low, high) = TripReplay.Box(from, to, around, settings);
        var wanted = GroundTileBuilder.TilesToBuild(scene, settings, fixes).ToHashSet();
        for (var x = low.X; x <= high.X; x++)
            for (var z = low.Z; z <= high.Z; z++)
                if (wanted.Contains(new TileCoord(x, z))) only.Add(new TileCoord(x, z));
        var build = GroundBench.BuildZone(scene, settings, GroundBench.Threads(args), only, fixes);
        using var ground = build.Map;
        ground.WaySearch = WaySearches.For(asked.Search);
        var aetherytes = args.Contains("--whole") ? null : layout.Aetherytes;
        Console.WriteLine($"{zone.Territory} {zone.Name}: {only.Count} ground tiles"
            + (walkOnly ? "" : $", layout aetherytes used for flight: {aetherytes?.Count ?? 0}"));
        AirMap? air = null;
        if (!walkOnly)
        {
            try
            {
                var map = AirMapBuilder.Build(scene, AirLab.Settings(args), aetherytes, out _, aetheryteSeeds: true);
                map.Prepare();
                air = map;
            }
            catch (InvalidOperationException e)
            {
                Console.WriteLine($"  flight map unavailable: {e.Message}");
            }
        }

        var (tiles, groundPrint) = MapFingerprints.Ground(ground, low, high);
        var flightPrint = air == null ? 0UL : MapFingerprints.Flight(scene, AirLab.Settings(args), aetherytes);
        Console.WriteLine($"  map: {MapFingerprints.Line(tiles, groundPrint, flightPrint)} (the same as the log's \"plan made on the map\" line: the same map)");
        var links = Links(asked, zone.Territory);
        Console.WriteLine($"  seed {asked.Variation.Seed}, exact mode {(asked.Variation.Exact ? "on" : "off")}, ground search {ground.WaySearch}, within {request.Range.ToString(CultureInfo.InvariantCulture)}"
            + $"{(request.PreciseEnd ? ", exact end" : "")}{(request.VariedEnd ? ", end may vary" : "")}, floor {request.Floor}{(request.WalkOff ? "" : ", no walking off")}, "
            + $"links: {(links.Count == 0 ? "none" : string.Join(", ", links.Select(l => l.Id)))}"
            + $", times: {(TripReplay.TimesText(asked.Times) is { Length: > 0 } measured ? measured : "the starting values")}"
            + (asked.Dropped.Count > 0 ? $", dropped as in game: {string.Join(", ", asked.Dropped.Select(RouteChoice.Name))}" : "")
            + (asked.Variation.BowSide is { } side ? $", bows kept {(side > 0 ? "left" : "right")}" : "")
            + (asked.Variation.EndSpot is { } keptSpot ? $", end spot kept at {Text.Show(keptSpot)}" : ""));
        var maps = new LoadedTripMaps(ground, air, fixes) { Dropped = asked.Dropped };
        var exits = args.Contains("--no-exits") ? [] : ZoneMarkers.ZoneExits(bench.Game, zone.Territory);
        var plan = TripPlanner.Plan(maps, request, CancellationToken.None, links, asked.Variation, asked.Times, exits).GetAwaiter().GetResult();
        foreach (var met in plan.ExitsMet)
            Console.WriteLine($"  a way into the zone exit to {met.To} round {Text.Show(met.Space.Middle)} was left out{(met.Listed ? "" : " (not in the shipped table)")}");
        if (plan.Failure == null && ZoneExit.Entered(plan.Legs, exits) is var (entered, exit))
            Console.WriteLine($"  the way enters the zone exit to {exit.To} round {Text.Show(exit.Space.Middle)} on leg {entered + 1}");
        AirProof? proof = null;
        bool Blocked(Vector3 a, Vector3 b)
        {
            var departure = (proof ??= new AirProof(scene)).Check([a + Vector3.UnitY * 0.05f, b]);
            if (departure.Crossings > 0)
                Console.WriteLine($"  departure hit solid at {Text.Show(departure.Worst)} on {Text.Show(a)} to {Text.Show(b)}");
            if (departure.WaterCrossings > 0)
                Console.WriteLine($"  departure crossed non-divable water on {Text.Show(a)} to {Text.Show(b)}");
            return departure.Crossings > 0 || departure.WaterCrossings > 0;
        }
        Vector3? OpenLaunch(Vector3 start)
        {
            if (ground.Nearest(start, 2, 2, walkOnly: true) is not { } floor) return null;
            var spots = Landing.Ring(floor, 6).Select(p => ground.Nearest(p, 2, 2, walkOnly: true)).OfType<Vector3>();
            return Landing.OpenApproach(start, spots, spot =>
            {
                var above = spot + Vector3.UnitY * Landing.RoofLookFrom;
                return proof!.Check([above, above + Vector3.UnitY * Landing.RoofLookUp]).Crossings > 0;
            }, maps.GroundTurnClear);
        }
        IReadOnlyList<Vector3>? LaunchWay(Vector3 start)
        {
            if (OpenLaunch(start) is { } near) return [start, near];
            if (ground.Nearest(start, 2, 2, walkOnly: true) is not { } floor) return null;
            var spots = Landing.LaunchRadii.SelectMany(r => Landing.Ring(floor, r)).Select(p => ground.Nearest(p, 2, 2, walkOnly: true)).OfType<Vector3>();
            return Landing.LaunchPath(floor, spots, spot =>
            {
                var above = spot + Vector3.UnitY * Landing.RoofLookFrom;
                return proof!.Check([above, above + Vector3.UnitY * Landing.RoofLookUp]).Crossings > 0;
            }, (a, b) => ground.FindPath(a, b, 1f, 2f) is { End: PathEnd.Complete } path ? path.Corners : null);
        }
        plan = plan.CheckDeparture(request, Blocked, out var walkRequest);
        if (walkRequest != null && new Trip(request, asked.Variation.Seed, null).LaunchWalk(request, LaunchWay) is { } approach)
        {
            var launch = approach.Legs[0].Points[^1];
            Console.WriteLine($"  alternate launch: walk {Vector3.Distance(from, launch):0.0} yalms to {Text.Show(launch)}; estimates below start there");
            var next = request with { From = launch };
            plan = TripPlanner.Plan(maps, next, CancellationToken.None, links, asked.Variation, asked.Times, exits).GetAwaiter().GetResult()
                .CheckDeparture(next, Blocked, out walkRequest);
        }
        if (walkRequest != null)
        {
            Console.WriteLine("  flight departure obstructed, checking a ground route");
            plan = TripPlanner.Plan(maps, walkRequest, CancellationToken.None, links, asked.Variation, asked.Times, exits).GetAwaiter().GetResult();
        }
        // The walks on foot both ways, as the planner first sees them.
        foreach (var (a, b, name) in new[] { (from, to, "on foot"), (to, from, "from the goal") })
        {
            var walk = ground.FindPath(a, b, rules: maps.Costs);
            Console.WriteLine($"  {name}: {walk}, ends {(walk.Corners.Count > 0 ? Text.Show(walk.Corners[^1]) : "-")}, island {ground.Reachable(a).ToString(CultureInfo.InvariantCulture)}");
        }
        if (plan.Failure != null)
        {
            Console.WriteLine($"  failed: {plan.Failure}");
            Console.WriteLine($"  map answer: {plan.MapAnswer}, retryable: {plan.Retryable}");
            return 1;
        }
        if (plan.Note.Length > 0) Console.WriteLine($"  note: {plan.Note}");
        if (RouteChoice.Line(plan) is { Length: > 0 } candidates) Console.WriteLine($"  {candidates}");
        Console.WriteLine($"  about {plan.Seconds.ToString("0.0", CultureInfo.InvariantCulture)} s{(plan.MountFirst ? ", mounting first" : "")}"
            + (plan.BowSide != 0 ? $", bows {(plan.BowSide > 0 ? "left" : "right")}" : ""));
        foreach (var leg in plan.Legs)
        {
            var action = leg.Crossing is { } crossing ? $"{crossing.Kind} {crossing.Id}" : leg.Kind.ToString();
            Console.WriteLine($"  {action}{(leg.Land ? " and land" : "")}, {leg.Length:0.0} yalms, {leg.Seconds.ToString("0.0", CultureInfo.InvariantCulture)} s, {leg.Points.Count} corners");
            if (leg.Ramp is { } ramp) Console.WriteLine($"    {ramp.Line}");
            foreach (var p in leg.Points) Console.WriteLine("    " + Text.Show(p));
            if (leg.Kind == LegKind.Fly)
            {
                proof ??= new AirProof(scene);
                var check = proof.Check(leg.Points);
                var where = check.Crossings > 0 ? $", first crossing at {Text.Show(check.Worst)}"
                    : check.Clearance < 1f ? $", closest at {Text.Show(check.Worst)}" : "";
                Console.WriteLine($"    against zone triangles: solid crossings {check.Crossings}, samples inside ground {check.UnderGround}, under terrain {check.UnderTerrain}, "
                    + $"clearance {check.Clearance:0.00}{(check.Clearance >= 3f ? "+" : "")} yalms{where}");
            }
        }
        var goalFloor = ground.Nearest(to, 2f, 3f, walkOnly: true);
        Console.WriteLine($"  goal's floor {(goalFloor is { } gf ? Text.Show(gf) : "none")}, its island {(goalFloor is { } g2 ? ground.Reachable(g2).ToString(CultureInfo.InvariantCulture) : "-")}");
        var landing = plan.Legs.FirstOrDefault(l => l.Kind == LegKind.Fly && l.Land);
        if (landing != null)
        {
            var at = landing.Points[^1] - new Vector3(0, TripPlanner.Hover, 0);
            var floor = ground.Nearest(at, 1f, 2f, walkOnly: true);
            Console.WriteLine($"  lands at {Text.Show(at)}, its floor {(floor is { } f ? Text.Show(f) : "none")}, island {(floor is { } f2 ? ground.Reachable(f2).ToString(CultureInfo.InvariantCulture) : "-")}");
            if (floor is { } lf && goalFloor is { } gl)
            {
                var walk = ground.FindPath(lf, gl, rules: maps.Costs);
                Console.WriteLine($"  landing -> goal's floor on foot: {walk}; joined: {walk.IsComplete}");
            }
        }
        var pictureAt = Array.IndexOf(args, "--picture");
        if (pictureAt >= 0)
        {
            if (pictureAt + 1 >= args.Length) throw new BenchException("--picture takes the file to write.");
            var picture = args[pictureAt + 1];
            TripPicture.Write(picture, scene, $"{zone.Territory} {zone.Name}: {Text.Show(from)} to {Text.Show(to)}", request, plan);
            Console.WriteLine($"  picture -> {Path.GetFullPath(picture)}");
        }
        return 0;
    }

    /// <summary>The options the trip command reads itself, or through the bench's ground, flight and scene settings.</summary>
    private static readonly IReadOnlySet<string> LabOptions = new HashSet<string>
    {
        "--around", "--whole", "--affinity", "--threads", "--tile", "--cs", "--ch", "--radius", "--slope", "--climb", "--placed-climb",
        "--footprint", "--partition", "--no-exits", "--stage", "--no-stage", "--festivals", "--conditional", "--all-variants", "--cell", "--widen",
        "--margin", "--gap", "--limit", "--picture",
    };

    /// <summary>The zone's links from the shipped table that the request names (the table is read only when it names some).</summary>
    private static IReadOnlyList<NavLink> Links(TripReplay asked, uint territory)
    {
        if (asked.Links is { Count: 0 }) return [];
        LinkTable table;
        using (var file = File.OpenRead(Path.Combine(GroundBench.Resources(), "links.json"))) table = LinkTable.Read(file);
        var links = asked.Pick(ZoneLinks.Of(table, territory));
        if (asked.Links is { } ids && ids.Except(links.Select(l => l.Id)).ToList() is { Count: > 0 } missing)
            Console.WriteLine($"  links not in this zone's table (left out): {string.Join(", ", missing)}");
        return links;
    }
}
