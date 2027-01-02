using System.Globalization;
using System.Numerics;
using Lumina.Excel.Sheets;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Air;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Maps;
using Provenance.Core.Logic.Nav.Move;

namespace NavLab;

/// <summary>
/// Second ways (a second ground route, a second flight: ticket 14) on a real zone: many trips between the zone's real places, each planned
/// with several seeds as the plugin plans them, and every second way found checked against its first.
/// </summary>
public sealed class SecondRoutesCommand : ICommand
{
    public string Name => "secondroutes";

    /// <summary>--lines: print both ways' corners; --where: print where a walk first leaves the ground.</summary>
    private static bool showLines, showOff;

    public string Help => "secondroutes <territory> [--pairs N] [--seeds N] [--fly|--walk] [--from Y] [--to Y] [--list] [--show] [--why] [--lines] [--where] [--threads N] [stage options]\n"
        + "Builds the zone's whole ground map (and its flight map with --fly), picks --pairs (24) pairs of the zone's real places (gathering\n"
        + "points, vendors, aetherytes, fishing spots with a height) between --from (60) and --to (400) yalms apart, and plans each trip with\n"
        + "--seeds (6) seeds as the plugin does: mounted with no flying, on foot with --walk (a city), or flying with --fly. For each first way it\n"
        + "says whether a second was found (or why not), how much of it runs with the first (within 3 yalms on the ground, 10 in the air),\n"
        + "how far it strays from the first at most, how much slower it is and whether it was inside the leeway, and whether its line stays\n"
        + "on the walkable ground (ground under every half yalm) or in free air (the zone's triangles: AirProof); then how often it was drawn.\n"
        + "--list prints every trip; otherwise only the summary and the trips with a fault; --show adds each seed's candidates line, --why\n"
        + "what the map's search round the first way's line found (on the ground), --lines both ways' corners, --where where a walk\n"
        + "first leaves the ground; --trip X Y Z X Y Z plans that one trip instead of the pairs.";

    public int Run(string[] args, Bench bench)
    {
        if (args.Length == 0) throw new BenchException(Help.Split('\n')[0]);
        var zone = bench.Need(args[0]);
        var pairs = (int)(GroundBench.Number(args, "--pairs") ?? 24);
        var seeds = (int)(GroundBench.Number(args, "--seeds") ?? 6);
        var nearest = GroundBench.Number(args, "--from") ?? 60;
        var farthest = GroundBench.Number(args, "--to") ?? 400;
        var fly = args.Contains("--fly");
        var list = args.Contains("--list");
        showLines = args.Contains("--lines");
        showOff = args.Contains("--where");

        var layout = GroundBench.LoadZone(bench, zone, args);
        var scene = layout.Scene;
        var fixes = NavFixTable.Read(File.ReadAllText(Path.Combine(GroundBench.Resources(), "nav-fixes.json"))).For(zone.Territory);
        using var ground = GroundBench.BuildZone(scene, GroundBench.Settings(args), GroundBench.Threads(args), null, fixes).Map;
        AirMap? air = null;
        if (fly)
        {
            var row = bench.Game.GetExcelSheet<TerritoryType>()!.GetRow(zone.Territory);
            if (!FlightRule.HasFlightMap(row.TerritoryIntendedUse.RowId, row.AetherCurrentCompFlgSet.RowId))
                throw new BenchException($"Nobody flies in zone {zone.Territory}: run it without --fly.");
            air = AirMapBuilder.Build(scene, AirLab.Settings(args), layout.Aetherytes, out _, aetheryteSeeds: true);
            air.Prepare();
        }
        var maps = new LoadedTripMaps(ground, air, fixes);
        var proof = new AirProof(scene);

        // The zone's real places, put on the ground; pairs drawn the same way every run.
        var places = GroundBench.Targets(bench, zone.Territory).Where(t => t.HasHeight)
            .Select(t => ground.Nearest(t.At, 3f, 5f, walkOnly: true)).OfType<Vector3>().Distinct().ToList();
        var random = new Random(1);
        var trips = new List<(Vector3 From, Vector3 To)>();
        for (var tries = 0; trips.Count < pairs && tries < pairs * 200 && places.Count >= 2; tries++)
        {
            var (a, b) = (places[random.Next(places.Count)], places[random.Next(places.Count)]);
            var across = Vector2.Distance(new Vector2(a.X, a.Z), new Vector2(b.X, b.Z));
            if (across >= nearest && across <= farthest) trips.Add((a, b));
        }
        // One trip named on the command line instead (from a run's list, to look at it again).
        var named = Array.IndexOf(args, "--trip");
        if (named >= 0 && named + 6 < args.Length)
        {
            var v = args.Skip(named + 1).Take(6).Select(t => float.Parse(t.Trim('(', ')', ','), CultureInfo.InvariantCulture)).ToArray();
            trips = [(new Vector3(v[0], v[1], v[2]), new Vector3(v[3], v[4], v[5]))];
        }
        Console.WriteLine($"{zone.Territory} {zone.Name}: {places.Count} places, {trips.Count} trips x {seeds} seeds, {(fly ? "mounted, flying" : "on the ground, mounted where allowed")}");

        var first = fly ? RouteKind.Flight : RouteKind.Ground;
        var second = fly ? RouteKind.SecondFlight : RouteKind.SecondGround;
        var within = fly ? RouteOverlap.AirWithin : RouteOverlap.Within;
        var stats = new Stats();
        var index = 0;
        foreach (var (from, to) in trips)
        {
            index++;
            var request = new TripRequest(from, to, 2f, MayFly: fly, MayMount: !args.Contains("--walk"), Mounted: fly, Flying: false, Diving: false);
            Trip? seen = null;
            var drawn = 0;
            for (var s = 1; s <= seeds; s++)
            {
                var plan = TripPlanner.Plan(maps, request, CancellationToken.None, variation: new TripVariation(s * 7919 + index * 104729 + 13)).GetAwaiter().GetResult();
                if (plan.Failure != null) { seen ??= new Trip("failed: " + plan.Failure); break; }
                if (plan.Kind == second) drawn++;
                if (args.Contains("--show")) Console.WriteLine($"    seed {s}: {RouteChoice.Line(plan)}");
                if (seen != null) continue;
                seen = Look(plan, first, second, within, ground, proof, air != null);
                if (args.Contains("--why") && !fly && seen.Planned && plan.Considered.FirstOrDefault(c => c.Kind == first).Plan is { } firstWay)
                {
                    var firstLine = Line(firstWay, false);
                    var avoiding = maps.WalkAvoiding(from, to, firstLine, CancellationToken.None).GetAwaiter().GetResult().Value;
                    if (avoiding is { Corners.Count: >= 2 } a)
                        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"    the search round the first's line: {a.End}, shares {RouteOverlap.Shared(firstLine, a.Corners) * 100:0} %, ")
                            + string.Create(CultureInfo.InvariantCulture, $"strays up to {Strays(firstLine, a.Corners):0.0} y, {Length(a.Corners) / Math.Max(1, Length(firstLine)) * 100 - 100:+0;-0;0} % length"));
                }
            }
            if (seen == null) continue;
            seen.Drawn = drawn;
            seen.Seeds = seeds;
            stats.Add(seen);
            if (list || seen.Fault != null)
                Console.WriteLine($"  {Text.Show(from)} -> {Text.Show(to)} ({Vector3.Distance(from, to):0} y): {seen}");
        }
        stats.Print(seeds);
        return 0;
    }

    /// <summary>One trip's first way and its second, as the first seed's plan found them.</summary>
    private sealed class Trip(string what)
    {
        public string What = what;
        public bool Planned, Found, Inside, Copy, FirstFault;
        public string? Why, Fault;
        public float Shared, Strays, Slower, FirstLength;
        public int Drawn, Seeds;

        public override string ToString()
            => !Planned ? What
                : !Found ? $"first {FirstLength:0} y; no second ({Why ?? "not looked for"})"
                : string.Create(CultureInfo.InvariantCulture, $"first {FirstLength:0} y; second shares {Shared * 100:0} %, strays up to {Strays:0.0} y, ")
                  + string.Create(CultureInfo.InvariantCulture, $"{Slower * 100:+0;-0;0} % time, {(Inside ? "inside" : "outside")} the leeway{(Copy ? ", A WIDER COPY" : "")}, drawn {Drawn} of {Seeds}")
                  + (Fault != null ? $"; FAULT: {Fault}" : "") + (FirstFault ? " (the first way's walk fails the same check)" : "");
    }

    private static Trip Look(TripPlan plan, RouteKind firstKind, RouteKind secondKind, float within, GroundMap ground, AirProof proof, bool fly)
    {
        var firstWay = plan.Considered.FirstOrDefault(c => c.Kind == firstKind).Plan;
        if (firstWay == null) return new Trip($"no {RouteChoice.Name(firstKind)} way (taken: {(plan.Kind is { } taken ? RouteChoice.Name(taken) : "-")})");
        var firstLine = Line(firstWay, fly);
        var trip = new Trip("") { Planned = true, FirstLength = Length(firstLine) };
        var secondWay = plan.Considered.FirstOrDefault(c => c.Kind == secondKind).Plan;
        if (secondWay == null)
        {
            var why = plan.Passed.FirstOrDefault(p => p.StartsWith(RouteChoice.Name(secondKind), StringComparison.Ordinal));
            trip.Why = why?[(RouteChoice.Name(secondKind).Length + 2)..]
                ?? (trip.FirstLength < TripPlanner.SecondFrom ? "first under 40 y" : Straight(firstLine) ? "first is straight" : null);
            return trip;
        }
        var secondLine = Line(secondWay, fly);
        if (showLines)
        {
            Console.WriteLine($"      first:  {string.Join(" ", firstLine.Select(Text.Show))}");
            Console.WriteLine($"      second: {string.Join(" ", secondLine.Select(Text.Show))}");
        }
        trip.Found = true;
        trip.Shared = RouteOverlap.Shared(firstLine, secondLine, within);
        trip.Strays = Strays(firstLine, secondLine);
        trip.Slower = firstWay.Seconds > 0 ? secondWay.Seconds / firstWay.Seconds - 1 : 0;
        trip.Inside = plan.Candidates.Any(c => c.Kind == secondKind);
        // A second way that never gets further from the first than its own corridor and what shaping moves it: the same way, only wider.
        trip.Copy = trip.Strays < within + (fly ? 8f : 3f);
        foreach (var leg in firstWay.Legs)
            if (leg.Kind == LegKind.Walk && OffGround(ground, leg.Points) > 0) trip.FirstFault = true;
        foreach (var leg in secondWay.Legs)
        {
            if (leg.Kind == LegKind.Walk && OffGround(ground, leg.Points) is > 0 and var off) trip.Fault = $"its walk leaves the walkable ground ({off} samples)";
            if (leg.Kind == LegKind.Fly && proof.Check(leg.Points) is { } check && (check.Crossings > 0 || check.UnderGround > 0 || check.UnderTerrain > 0))
                trip.Fault = $"its flight crosses solid ground ({check.Crossings} crossings, {check.UnderGround} samples under ground, {check.UnderTerrain} under terrain)";
        }
        return trip;
    }

    /// <summary>
    /// How many points along a walk, every half yalm, have no walkable ground within <see cref="OffAcross"/> across and <see cref="OffRise"/>
    /// up or down, on stretches the map's own look along the ground doesn't find clear: a line through a wall or off a ledge has some; one
    /// on the map's ground none.
    /// </summary>
    private static int OffGround(GroundMap ground, IReadOnlyList<Vector3> points)
    {
        var off = 0;
        for (var i = 1; i < points.Count; i++)
        {
            var (a, b) = (points[i - 1], points[i]);
            // A long straight stretch over a hump or a hollow strays from the ground in height only: walked, it follows the ground,
            // and the map's own look along the ground (across, polygon to polygon) says it is clear.
            if (ground.GroundTurnClear(a, b)) continue;
            var steps = Math.Max(1, (int)(Vector3.Distance(a, b) * 2));
            for (var k = 1; k < steps; k++)
                if (ground.Nearest(Vector3.Lerp(a, b, k / (float)steps), OffAcross, OffRise) == null)
                {
                    if (off == 0 && showOff)
                        Console.WriteLine($"      off the ground at {Text.Show(Vector3.Lerp(a, b, k / (float)steps))} between corner {i - 1} {Text.Show(a)} and {Text.Show(b)}");
                    off++;
                }
        }
        return off;
    }

    private const float OffAcross = 0.3f, OffRise = 6f;

    /// <summary>The way's corners on the ground (walks) or in the air (flights).</summary>
    private static List<Vector3> Line(TripPlan plan, bool fly)
        => plan.Legs.Where(l => fly ? l.Kind == LegKind.Fly : l.Kind is LegKind.Walk or LegKind.Crossing).SelectMany(l => l.Points).ToList();

    private static float Length(IReadOnlyList<Vector3> line)
    {
        var sum = 0f;
        for (var i = 1; i < line.Count; i++) sum += Vector3.Distance(line[i - 1], line[i]);
        return sum;
    }

    private static bool Straight(IReadOnlyList<Vector3> line) => line.Count <= 2;

    /// <summary>How far the second line gets from the first at most (across, every yalm along the second).</summary>
    private static float Strays(IReadOnlyList<Vector3> first, IReadOnlyList<Vector3> second)
    {
        var most = 0f;
        for (var i = 1; i < second.Count; i++)
        {
            var (a, b) = (second[i - 1], second[i]);
            var steps = Math.Max(1, (int)Vector3.Distance(a, b));
            for (var k = 0; k <= steps; k++) most = MathF.Max(most, Away(first, Vector3.Lerp(a, b, k / (float)steps)));
        }
        return most;
    }

    private static float Away(IReadOnlyList<Vector3> line, Vector3 p)
    {
        var best = float.MaxValue;
        var q = new Vector2(p.X, p.Z);
        for (var i = 1; i < line.Count; i++)
        {
            var (a, b) = (new Vector2(line[i - 1].X, line[i - 1].Z), new Vector2(line[i].X, line[i].Z));
            var ab = b - a;
            var t = ab.LengthSquared() < 1e-6f ? 0 : Math.Clamp(Vector2.Dot(q - a, ab) / ab.LengthSquared(), 0f, 1f);
            best = MathF.Min(best, Vector2.Distance(q, a + ab * t));
        }
        return line.Count == 1 ? Vector2.Distance(q, new Vector2(line[0].X, line[0].Z)) : best;
    }

    private sealed class Stats
    {
        private readonly List<Trip> trips = new();
        public void Add(Trip trip) => trips.Add(trip);

        public void Print(int seeds)
        {
            var planned = trips.Where(t => t.Planned).ToList();
            var found = planned.Where(t => t.Found).ToList();
            Console.WriteLine($"  trips planned {planned.Count} of {trips.Count}; second way found {found.Count} ({Share(found.Count, planned.Count)})");
            foreach (var group in planned.Where(t => !t.Found).GroupBy(t => Reason(t.Why)).OrderByDescending(g => g.Count()))
                Console.WriteLine($"    none: {group.Key}: {group.Count()}");
            foreach (var group in trips.Where(t => !t.Planned).GroupBy(t => t.What).OrderByDescending(g => g.Count()))
                Console.WriteLine($"    not planned: {group.Key}: {group.Count()}");
            if (found.Count == 0) return;
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"  of those found: shared median {Median(found.Select(t => t.Shared)) * 100:0} % (most {found.Max(t => t.Shared) * 100:0} %), strays median {Median(found.Select(t => t.Strays)):0.0} y (least {found.Min(t => t.Strays):0.0}), ")
                + string.Create(CultureInfo.InvariantCulture, $"slower median {Median(found.Select(t => t.Slower)) * 100:0} %, inside the leeway {found.Count(t => t.Inside)}, wider copies {found.Count(t => t.Copy)}, faults {found.Count(t => t.Fault != null)}"));
            var inside = found.Where(t => t.Inside).ToList();
            if (inside.Count > 0)
                Console.WriteLine($"  drawn: {inside.Sum(t => t.Drawn)} of {inside.Count * seeds} plans of the trips with a second way inside the leeway");
        }

        private static string Reason(string? why) => why == null ? "not looked for" : why.StartsWith("shares", StringComparison.Ordinal) ? "shares too much with the first" : why;
        private static string Share(int part, int whole) => whole == 0 ? "-" : $"{part * 100 / whole} %";
        private static float Median(IEnumerable<float> values)
        {
            var sorted = values.OrderBy(v => v).ToList();
            return sorted.Count == 0 ? 0 : sorted[sorted.Count / 2];
        }
    }
}
