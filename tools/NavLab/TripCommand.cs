using System.Globalization;
using System.Numerics;
using Provenance.Core.Logic.Nav.Air;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Nav.Maps;
using Provenance.Core.Logic.Nav.Move;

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
        + "--bow-side left|right (the side the trip's first bows took; its re-plans keep it),\n"
        + "--raise N (how many yalms higher the trip's long flights cruise, from its first plan with one; its re-plans keep it),\n"
        + "--raised-by N (a re-plan in the air: how far the mount already cruised above the lowest line),\n"
        + "--landing x/y/z (the landing the trip drew; its re-plans land there again while it works), --exact-landing (a saved landing:\n"
        + "the first landing that works), --ride-follows (a walk out of a building with a ride to follow: no Sprint),\n"
        + "--drop-extra (the plan in game dropped its extra candidate's search for time; the log's result line says so).";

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
        Console.WriteLine($"  seed {asked.Variation.Seed}, exact mode {(asked.Variation.Exact ? "on" : "off")}, within {request.Range.ToString(CultureInfo.InvariantCulture)}"
            + $"{(request.PreciseEnd ? ", exact end" : "")}{(request.VariedEnd ? ", end may vary" : "")}, floor {request.Floor}{(request.WalkOff ? "" : ", no walking off")}, "
            + $"links: {(links.Count == 0 ? "none" : string.Join(", ", links.Select(l => l.Id)))}"
            + $", times: {(TripReplay.TimesText(asked.Times) is { Length: > 0 } measured ? measured : "the starting values")}"
            + (asked.DropExtra ? ", the extra candidate's search dropped as in game" : "")
            + (asked.Variation.BowSide is { } side ? $", bows kept {(side > 0 ? "left" : "right")}" : "")
            + (asked.Variation.Raise is { } kept ? $", cruise raise kept at {kept.ToString(CultureInfo.InvariantCulture)} yalms" : "")
            + (asked.Variation.EndSpot is { } keptSpot ? $", end spot kept at {Text.Show(keptSpot)}" : "")
            + (asked.Variation.Landing is { } keptLanding ? $", landing kept at {Text.Show(keptLanding)}" : ""));
        var maps = new BenchTripMaps(ground, air, fixes) { DropExtra = asked.DropExtra };
        var plan = TripPlanner.Plan(maps, request, CancellationToken.None, links, asked.Variation, asked.Times).GetAwaiter().GetResult();
        AirProof? proof = null;
        plan = plan.CheckDeparture(request, (a, b) =>
        {
            var departure = (proof ??= new AirProof(scene)).Check([a + Vector3.UnitY * 0.05f, b]);
            return departure.Crossings > 0 || departure.WaterCrossings > 0;
        }, out var walkRequest);
        if (walkRequest != null)
        {
            Console.WriteLine("  flight departure crosses solid terrain; checking a ground route");
            plan = TripPlanner.Plan(maps, walkRequest, CancellationToken.None, links, asked.Variation, asked.Times).GetAwaiter().GetResult();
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
            return 1;
        }
        if (plan.Note.Length > 0) Console.WriteLine($"  note: {plan.Note}");
        if (RouteChoice.Line(plan) is { Length: > 0 } candidates) Console.WriteLine($"  {candidates}");
        Console.WriteLine($"  about {plan.Seconds.ToString("0.0", CultureInfo.InvariantCulture)} s{(plan.MountFirst ? ", mounting first" : "")}"
            + (plan.BowSide != 0 ? $", bows {(plan.BowSide > 0 ? "left" : "right")}" : "")
            + (plan.Raise is { } raise ? $", long flight raised up to {raise.ToString("0.00", CultureInfo.InvariantCulture)} yalms" : ""));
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
                Console.WriteLine($"    against zone triangles: solid crossings {check.Crossings}, samples inside ground {check.UnderGround}, "
                    + $"clearance {check.Clearance:0.00}{(check.Clearance >= 3f ? "+" : "")} yalms");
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
        return 0;
    }

    /// <summary>The options the trip command reads itself, or through the bench's ground, flight and scene settings.</summary>
    private static readonly IReadOnlySet<string> LabOptions = new HashSet<string>
    {
        "--around", "--whole", "--affinity", "--threads", "--tile", "--cs", "--ch", "--radius", "--slope", "--climb", "--placed-climb",
        "--footprint", "--partition", "--stage", "--no-stage", "--festivals", "--conditional", "--all-variants", "--cell", "--widen",
        "--margin", "--gap", "--limit",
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

    /// <summary>The bench's maps as the trip planner asks them (no waits: everything is built).</summary>
    private sealed class BenchTripMaps(GroundMap ground, AirMap? air, ZoneFixes fixes) : ITripMaps
    {
        public NavRules Costs { get; } = fixes.HasCosts ? new NavRules { StepCosts = fixes } : NavRules.None;

        /// <summary>No time for an extra candidate, as the plan in game had none left; otherwise all the time it wants.</summary>
        public bool DropExtra { get; init; }

        public TimeSpan SearchTime => DropExtra ? TimeSpan.Zero : Timeout.InfiniteTimeSpan;

        public Task<NavAnswer<GroundPath?>> Walk(Vector3 from, Vector3 to, CancellationToken cancel)
            => GroundPath(from, to, GroundLinkUse.Movement);

        public Task<NavAnswer<GroundPath?>> WalkOnFloor(Vector3 from, Vector3 to, CancellationToken cancel)
            => GroundPath(from, to, GroundLinkUse.WalkOver);

        public Task<NavAnswer<GroundPath?>> WalkAvoiding(Vector3 from, Vector3 to, IReadOnlyList<Vector3> avoid, CancellationToken cancel)
            => Task.FromResult(new NavAnswer<GroundPath?>(NavStatus.Ready,
                ground.FindPath(from, to, rules: Costs with { Links = GroundLinkUse.Movement, Avoid = new AvoidLine(avoid) })));

        private Task<NavAnswer<GroundPath?>> GroundPath(Vector3 from, Vector3 to, GroundLinkUse use)
            => Task.FromResult(new NavAnswer<GroundPath?>(NavStatus.Ready, ground.FindPath(from, to, rules: Costs with { Links = use })));

        public Task<NavStatus> FlightReady(CancellationToken cancel) => Task.FromResult(air == null ? NavStatus.NoFlightMap : NavStatus.Ready);

        public Vector3? Lift(Vector3 point, AirMode mode) => air != null && air.Snap(point, mode, out var free) ? free : null;

        public Vector3? AirNear(Vector3 point, AirMode mode, Vector3 from) => air != null && air.Snap(point, mode, from, out var free) ? free : null;

        public AirPath Fly(Vector3 from, Vector3 to, AirMode mode) => air?.Find(from, to, mode) ?? AirPath.None(AirReason.StartNotFree);

        public bool? SmallIsland(Vector3 point) => ground.SmallIsland(point);

        public bool GroundTurnClear(Vector3 from, Vector3 to)
            => !fixes.TurnCrossesCost(from, to) && ground.GroundTurnClear(from, to);

        public bool AirTurnClear(Vector3 from, Vector3 to) => air?.Clear(from, to) == true;

        public float? FreeHeight(Vector3 from, Vector3 to) => air?.FreeAbove(from, to);

        public bool AirPathClear(IReadOnlyList<Vector3> points)
        {
            if (air == null || points.Count < 2) return false;
            for (var i = 1; i < points.Count; i++)
                if (!air.Clear(points[i - 1], points[i])) return false;
            return true;
        }

        public bool GroundPathClear(IReadOnlyList<Vector3> points)
        {
            for (var i = 1; i < points.Count; i++)
                if (fixes.TurnCrossesCost(points[i - 1], points[i])) return false;
            return ground.GroundPathClear(points);
        }

        public WallRoom? WallDistance(Vector3 point, float reach) => ground.WallDistance(point, reach);

        public Vector3? RandomPointWithin(Vector3 centre, float radius, float rise, ulong seed) => ground.RandomPointWithin(centre, radius, rise, seed);

        public IReadOnlyList<float?>? WalkCosts(Vector3 goal, IReadOnlyList<Vector3> points, float reach) => ground.WalkCosts(goal, points, reach);

        public IReadOnlyList<Vector3>? GroundCurve(IReadOnlyList<Vector3> points, float clearance)
        {
            if (ground.GroundCurve(points, clearance) is not { } placed) return null;
            for (var i = 1; i < placed.Count; i++)
                if (fixes.TurnCrossesCost(placed[i - 1], placed[i])) return null;
            return placed;
        }

        public SideRoom? FreeWidth(Vector3 from, Vector3 to, float reach) => ground.FreeWidth(from, to, reach);

        /// <summary>The margin the bench's ground was built with (<c>--radius</c>).</summary>
        public float WallMargin => ground.Settings.AgentRadius;

        public NavAnswer<float?> GroundUnder(Vector3 point, float depth)
        {
            if (air != null)
            {
                if (air.FloorUnder(point) is not { } floor || point.Y - floor > depth + air.Settings.Margin) return new(NavStatus.Ready, null);
                var height = ground.HeightAt(point.X, point.Z, floor, 2.5f, walkOnly: true);
                return new(NavStatus.Ready, height <= point.Y ? height : null);
            }
            for (var below = 0f; below <= depth; below += 4f)
            {
                var height = ground.HeightAt(point.X, point.Z, point.Y - below - 2f, 2f, walkOnly: true);
                if (height <= point.Y) return new(NavStatus.Ready, height);
            }
            return new(NavStatus.Ready, null);
        }
    }
}
