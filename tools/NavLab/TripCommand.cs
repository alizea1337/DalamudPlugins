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
        + "two points. The flight map uses the loaded layout's aetherytes. Prints the legs, checks each flight against\n"
        + "the zone's triangles, and shows whether the landing is joined on foot to the goal.";

    public int Run(string[] args, Bench bench)
    {
        GroundBench.Pin(args);
        if (args.Length < 7) throw new BenchException(Help.Split('\n')[0]);
        var zone = bench.Need(args[0]);
        var from = AirLab.Point(args, 1);
        var to = AirLab.Point(args, 4);
        var range = GroundBench.Number(args, "--range") ?? 1.5f;
        var around = GroundBench.Number(args, "--around") ?? 160f;
        var walkOnly = args.Contains("--walk");
        var inAir = !walkOnly && args.Contains("--air");
        var settings = GroundBench.Settings(args);
        var layout = GroundBench.LoadZone(bench, zone, args);
        var scene = layout.Scene;
        var fixes = NavFixTable.Read(File.ReadAllText(Path.Combine(GroundBench.Resources(), "nav-fixes.json"))).For(zone.Territory);

        var only = new List<TileCoord>();
        var low = settings.TileOf(Vector3.Min(from, to) - new Vector3(around));
        var high = settings.TileOf(Vector3.Max(from, to) + new Vector3(around));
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

        var request = new TripRequest(from, to, range, MayFly: !walkOnly, MayMount: !walkOnly, Mounted: !walkOnly, Flying: inAir, Diving: false);
        var maps = new BenchTripMaps(ground, air, fixes);
        var plan = TripPlanner.Plan(maps, request, CancellationToken.None).GetAwaiter().GetResult();
        AirProof? proof = null;
        plan = plan.CheckDeparture(request, (a, b) =>
        {
            var departure = (proof ??= new AirProof(scene)).Check([a + Vector3.UnitY * 0.05f, b]);
            return departure.Crossings > 0 || departure.WaterCrossings > 0;
        }, out var walkRequest);
        if (walkRequest != null)
        {
            Console.WriteLine("  flight departure crosses solid terrain; checking a ground route");
            plan = TripPlanner.Plan(maps, walkRequest, CancellationToken.None).GetAwaiter().GetResult();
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
        foreach (var leg in plan.Legs)
        {
            var action = leg.Crossing is { } crossing ? $"{crossing.Kind} {crossing.Id}" : leg.Kind.ToString();
            Console.WriteLine($"  {action}{(leg.Land ? " and land" : "")}, {leg.Length:0.0} yalms, {leg.Points.Count} corners");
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

    /// <summary>The bench's maps as the trip planner asks them (no waits: everything is built).</summary>
    private sealed class BenchTripMaps(GroundMap ground, AirMap? air, ZoneFixes fixes) : ITripMaps
    {
        public NavRules Costs { get; } = fixes.HasCosts ? new NavRules { StepCosts = fixes } : NavRules.None;

        public Task<NavAnswer<GroundPath?>> Walk(Vector3 from, Vector3 to, CancellationToken cancel)
            => GroundPath(from, to, GroundLinkUse.Movement);

        public Task<NavAnswer<GroundPath?>> WalkOnFloor(Vector3 from, Vector3 to, CancellationToken cancel)
            => GroundPath(from, to, GroundLinkUse.WalkOver);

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
