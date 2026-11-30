using System.Globalization;
using System.Numerics;
using Provenance.Core.Logic.Nav.Air;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Maps;
using Provenance.Core.Logic.Nav.Move;

namespace NavLab;

/// <summary>One trip planned as the plugin plans it (<see cref="TripPlanner"/>), on the bench's maps of the zone round the two points.</summary>
public sealed class TripCommand : ICommand
{
    public string Name => "trip";

    public string Help => "trip <territory> <x y z> <x y z> [--range R] [--air] [--around N] [stage options]\n"
        + "Plans a trip from the first point to the second as the plugin does (TripPlanner): mounted and allowed to fly;\n"
        + "--air starts it in flight, --walk on foot with no mount and no flying. The ground map is built for the tiles within --around yalms (default 160) of the\n"
        + "two points, the flight map for the whole zone. Prints the legs, where a flight lands, and whether the\n"
        + "landing's ground is joined on foot to the goal's.";

    public int Run(string[] args, Bench bench)
    {
        GroundBench.Pin(args);
        if (args.Length < 7) throw new BenchException(Help.Split('\n')[0]);
        var zone = bench.Need(args[0]);
        var from = AirLab.Point(args, 1);
        var to = AirLab.Point(args, 4);
        var range = GroundBench.Number(args, "--range") ?? 1.5f;
        var around = GroundBench.Number(args, "--around") ?? 160f;
        var inAir = args.Contains("--air");
        var settings = GroundBench.Settings(args);
        var scene = GroundBench.Load(bench, zone, args);

        var only = new List<TileCoord>();
        var low = settings.TileOf(Vector3.Min(from, to) - new Vector3(around));
        var high = settings.TileOf(Vector3.Max(from, to) + new Vector3(around));
        var wanted = GroundTileBuilder.TilesToBuild(scene, settings).ToHashSet();
        for (var x = low.X; x <= high.X; x++)
            for (var z = low.Z; z <= high.Z; z++)
                if (wanted.Contains(new TileCoord(x, z))) only.Add(new TileCoord(x, z));
        var build = GroundBench.BuildZone(scene, settings, GroundBench.Threads(args), only);
        using var ground = build.Map;
        var air = AirLab.Build(bench, zone.Territory, scene, args, out _, out _);
        Console.WriteLine($"{zone.Territory} {zone.Name}: {only.Count} ground tiles, flight map built");

        var walkOnly = args.Contains("--walk");
        var request = new TripRequest(from, to, range, MayFly: !walkOnly, MayMount: !walkOnly, Mounted: !walkOnly, Flying: inAir, Diving: false);
        var plan = TripPlanner.Plan(new BenchTripMaps(ground, air), request, CancellationToken.None).GetAwaiter().GetResult();
        // The walks on foot both ways, as the planner first sees them.
        foreach (var (a, b, name) in new[] { (from, to, "on foot"), (to, from, "from the goal") })
        {
            var walk = ground.FindPath(a, b);
            Console.WriteLine($"  {name}: {walk}, ends {(walk.Corners.Count > 0 ? Text.Show(walk.Corners[^1]) : "-")}, island {ground.Reachable(a).ToString(CultureInfo.InvariantCulture)}");
        }
        if (plan.Failure != null)
        {
            Console.WriteLine($"  failed: {plan.Failure}");
            return 1;
        }
        if (plan.Note.Length > 0) Console.WriteLine($"  note: {plan.Note}");
        foreach (var leg in plan.Legs)
        {
            var action = leg.Crossing is { } crossing ? $"{crossing.Kind} {crossing.Id}" : leg.Kind.ToString();
            Console.WriteLine($"  {action}{(leg.Land ? " and land" : "")}, {leg.Length:0.0} yalms, {leg.Points.Count} corners");
            foreach (var p in leg.Points) Console.WriteLine("    " + Text.Show(p));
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
                var walk = ground.FindPath(lf, gl);
                Console.WriteLine($"  landing -> goal's floor on foot: {walk}; joined: {walk.IsComplete}");
            }
        }
        return 0;
    }

    /// <summary>The bench's maps as the trip planner asks them (no waits: everything is built).</summary>
    private sealed class BenchTripMaps(GroundMap ground, AirMap air) : ITripMaps
    {
        public Task<NavAnswer<GroundPath?>> Walk(Vector3 from, Vector3 to, CancellationToken cancel)
            => GroundPath(from, to, GroundLinkUse.Movement);

        public Task<NavAnswer<GroundPath?>> WalkOnFloor(Vector3 from, Vector3 to, CancellationToken cancel)
            => GroundPath(from, to, GroundLinkUse.WalkOver);

        private Task<NavAnswer<GroundPath?>> GroundPath(Vector3 from, Vector3 to, GroundLinkUse use)
            => Task.FromResult(new NavAnswer<GroundPath?>(NavStatus.Ready, ground.FindPath(from, to, rules: new NavRules { Links = use })));

        public Task<NavStatus> FlightReady(CancellationToken cancel) => Task.FromResult(NavStatus.Ready);

        public Vector3? Lift(Vector3 point, AirMode mode) => air.Snap(point, mode, out var free) ? free : null;

        public Vector3? AirNear(Vector3 point, AirMode mode, Vector3 from) => air.Snap(point, mode, from, out var free) ? free : null;

        public AirPath Fly(Vector3 from, Vector3 to, AirMode mode) => air.Find(from, to, mode);

        public bool? SmallIsland(Vector3 point) => ground.SmallIsland(point);

        public float? GroundUnder(Vector3 point, float depth)
        {
            if (air.FloorUnder(point) is not { } floor || point.Y - floor > depth + air.Settings.Margin) return null;
            return ground.HeightAt(point.X, point.Z, floor, 2.5f, walkOnly: true) is { } g && g <= point.Y ? g : null;
        }
    }
}
