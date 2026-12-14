using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Lumina.Excel.Sheets;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Climb;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Move;
using Provenance.Modules.Sightseeing.Logic;

namespace NavLab;

/// <summary>
/// Plans the climb on foot into Sightseeing vistas with the plugin's own climb planner, on the solid ground cut from the zone's
/// files (the same field the map's jumps are proved in). Prints the outcome per vista, and the legs with their margins.
/// </summary>
public sealed class ClimbCommand : ICommand
{
    public string Name => "climb";
    public string Help => "climb <vista id>[,<vista id>...] [--fps N] [--radius Y] [--budget N] [--from x,y,z] [--legs]\n"
        + "Plans a climb from the walkable ground nearest each vista (joined to the zone's first aetheryte; else the lowest floor) into its shipped volume. --fps is the slowest frame rate a jump must hold at\n"
        + "(default 18). --radius is the search box's half width around the vista (default 30). --legs prints every leg.\n"
        + "--route replays each jump of the vista's recorded grindless route through the jump prover instead of planning.\n"
        + "--profile shows how close solids come to the body at the route's standing points. --height sets the body height (default 2).\n"
        + "--threads proves that many jumps at once. climb zone:<territory> takes --probe x,y,z[;...], --ray x,y,z[;...],\n"
        + "--trace x,y,z,toX,toZ,gait[,lead] (one jump's flight step by step) and --bench x,y,z (how long the checks take).";

    public int Run(string[] args, Bench bench)
    {
        GroundBench.Pin(args);
        if (args.Length == 0) throw new BenchException(Help.Split('\n')[0]);
        var zoneOnly = args[0].StartsWith("zone:", StringComparison.Ordinal) ? uint.Parse(args[0][5..], CultureInfo.InvariantCulture) : (uint?)null;
        var ids = zoneOnly != null ? [] : args[0].Split(',').Select(s => uint.Parse(s, CultureInfo.InvariantCulture)).ToList();
        var fps = float.Parse(Value(args, "--fps") ?? "18", CultureInfo.InvariantCulture);
        var radius = float.Parse(Value(args, "--radius") ?? "30", CultureInfo.InvariantCulture);
        var options = new ClimbOptions { Frame = 1f / fps, Budget = int.Parse(Value(args, "--budget") ?? "20000", CultureInfo.InvariantCulture), Threads = GroundBench.Threads(args) };
        var from = Value(args, "--from")?.Split(',').Select(s => float.Parse(s, CultureInfo.InvariantCulture)).ToArray();
        var showLegs = args.Contains("--legs");

        var levels = bench.Game.GetExcelSheet<Level>()!;
        var adventures = bench.Game.GetExcelSheet<Adventure>()!;
        var volumes = VistaVolumes.Parse(File.ReadAllText(Path.Combine(GroundBench.Resources(), "vista-spots.json")));
        var fixTable = NavFixTable.Read(File.ReadAllText(Path.Combine(GroundBench.Resources(), "nav-fixes.json")));
        var settings = GroundSettings.Game with { AgentRadius = float.Parse(Value(args, "--body") ?? "0.4", CultureInfo.InvariantCulture),
            AgentHeight = float.Parse(Value(args, "--height") ?? "2", CultureInfo.InvariantCulture) };
        var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);

        if (zoneOnly is { } only)
        {
            // Probes alone, in a zone named by its territory.
            var zone = bench.Zone(only) ?? throw new BenchException($"Territory {only} is gone.");
            var scene = GroundBench.Load(bench, zone, args);
            var builder = new GroundTileBuilder(settings);
            var ground = new TiledGround(settings, tile => builder.Exact(scene, tile, fixTable.For(only)));
            if (Value(args, "--ray") is { } r)
                foreach (var point in r.Split(';')) Rays(scene, builder, settings, point.Split(',').Select(p => float.Parse(p, CultureInfo.InvariantCulture)).ToArray());
            if (Value(args, "--trace") is { } tr)
            {
                // x,y,z,toX,toZ,gait,lead: one jump's flight step by step.
                var v = tr.Split(',');
                float F(int i) => float.Parse(v[i], CultureInfo.InvariantCulture);
                var origin = new Vector3(F(0), F(1), F(2));
                ClimbJump.Trace = line => Console.WriteLine("      " + line);
                var proof = ClimbJump.Prove(ground, settings, MovementModel.Measured, origin, new Vector3(F(3) - origin.X, 0, F(4) - origin.Z),
                    Enum.Parse<JumpGait>(v[5]), options.Frame, v.Length > 6 ? F(6) : 0);
                ClimbJump.Trace = null;
                Console.WriteLine($"    {proof.Refusal} press {Text.Show(proof.Press)} lift-off {Text.Show(proof.LiftOff)} landing {Text.Show(proof.Landing)}");
            }
            if (Value(args, "--bench") is { } be)
            {
                // x,y,z: how long the ground's checks take there.
                var v = be.Split(',').Select(p => float.Parse(p, CultureInfo.InvariantCulture)).ToArray();
                var at = new Vector3(v[0], v[1], v[2]);
                ground.Floor(at, 0.6f, out _);
                void Time(string what, int n, System.Action act)
                {
                    var clock = Stopwatch.StartNew();
                    for (var i = 0; i < n; i++) act();
                    Console.WriteLine($"    {what}: {clock.Elapsed.TotalMilliseconds * 1000 / n:0.0} us");
                }
                var rng = new Random(1);
                Vector3 Near() => at + new Vector3((float)rng.NextDouble() * 4 - 2, 0, (float)rng.NextDouble() * 4 - 2);
                Time("Floor", 20000, () => ground.Floor(Near(), 0.6f, out _));
                Time("Clear", 20000, () => ground.Clear(Near(), 0.05f, 0.1f));
                Time("Floors", 5000, () => ground.Floors(Near().X, Near().Z, new List<float>()));
                Time("Prove", 500, () => ClimbJump.Prove(ground, settings, MovementModel.Measured, at, new Vector3((float)rng.NextDouble() - 0.5f, 0, (float)rng.NextDouble() - 0.5f), JumpGait.Run, options.Frame));
            }
            if (Value(args, "--probe") is { } pr)
                foreach (var point in pr.Split(';')) Probe(ground, point.Split(',').Select(p => float.Parse(p, CultureInfo.InvariantCulture)).ToArray());
            return 0;
        }
        foreach (var group in ids.GroupBy(id => levels.GetRow(adventures.GetRow(id).Level.RowId).Territory.RowId))
        {
            var zone = bench.Zone(group.Key) ?? throw new BenchException($"Territory {group.Key} is gone.");
            var scene = GroundBench.Load(bench, zone, args);
            var builder = new GroundTileBuilder(settings);
            var fixes = fixTable.For(group.Key);
            var ground = new TiledGround(settings, tile => builder.Exact(scene, tile, fixes));
            // The walk map from the zone's first aetheryte: a climb starts on ground the player can walk to.
            GroundBench.ZoneBuild? build = null;
            Vector3? aetheryte = null;
            if (from == null && !args.Contains("--route") && !args.Contains("--profile") && Value(args, "--probe") == null)
            {
                build = GroundBench.BuildZone(scene, GroundSettings.Game, GroundBench.Threads(args), fixes: fixes);
                aetheryte = GroundBench.Aetherytes(bench, group.Key).Select(a => GroundBench.Ground(build.Map, scene, a)).OfType<Vector3>().FirstOrDefault();
            }
            Console.WriteLine($"{zone.Territory} {zone.Name}:" + (build != null ? $" walk map {build.Tiles.Count} tiles, aetheryte {(aetheryte is { } a0 ? Text.Show(a0) : "none")}" : ""));
            foreach (var id in group)
            {
                var row = adventures.GetRow(id);
                var level = levels.GetRow(row.Level.RowId);
                var at = new Vector3(level.X, level.Y, level.Z);
                var volume = volumes.TryGetValue(id, out var v) ? v : VistaVolume.FromLevel(at, level.Radius);
                if (Value(args, "--ray") is { } ray)
                {
                    Rays(scene, builder, settings, ray.Split(',').Select(p => float.Parse(p, CultureInfo.InvariantCulture)).ToArray());
                    continue;
                }
                if (Value(args, "--probe") is { } probe)
                {
                    foreach (var point in probe.Split(';'))
                        Probe(ground, point.Split(',').Select(p => float.Parse(p, CultureInfo.InvariantCulture)).ToArray());
                    continue;
                }
                if (args.Contains("--profile"))
                {
                    Profile(ground, settings, id, row.Name.ExtractText());
                    continue;
                }
                if (args.Contains("--route"))
                {
                    Replay(ground, settings, options, id, row.Name.ExtractText());
                    continue;
                }
                var start = from is { Length: 3 } f ? new Vector3(f[0], f[1], f[2])
                    : aetheryte is { } home && build!.Map.NearestJoined(volume.Centre, radius, 60, home, walkOnly: true) is { } joined ? joined
                    : Lowest(ground, volume.Centre);
                if (start is not { } s)
                {
                    Console.WriteLine($"  {id} {row.Name.ExtractText()}: no floor under the vista");
                    counts["no floor"] = counts.GetValueOrDefault("no floor") + 1;
                    continue;
                }
                var top = volume.Centre.Y + volume.Half.Y + 6;
                var bounds = new ClimbBounds(new Vector3(volume.Centre.X - radius, s.Y - 2, volume.Centre.Z - radius),
                    new Vector3(volume.Centre.X + radius, top, volume.Centre.Z + radius));
                var clock = Stopwatch.StartNew();
                var aimed = options with { Target = volume.Centre, TargetRadius = volume.Half.Length() };
                var plan = ClimbPlanner.Plan(ground, settings, MovementModel.Measured, s, volume.Contains, bounds, aimed);
                var jumps = plan.Legs.Where(l => l.Move == ClimbMove.Jump).ToList();
                var slack = jumps.Count > 0 ? $", least landing slack {jumps.Min(j => j.Slack):0.0}" : "";
                var puzzle = JumpRoutes.NeedsPuzzle(id) ? " [jump puzzle]" : "";
                Console.WriteLine($"  {id} {row.Name.ExtractText()}{puzzle}: {plan.Outcome} from {Text.Show(s)}, {plan.Legs.Count} legs, {jumps.Count} jumps"
                    + $"{slack}, {plan.Seconds:0.0} s, {plan.Nodes} points, {clock.Elapsed.TotalSeconds:0.0} s to plan"
                    + (plan.Outcome == ClimbOutcome.Reached ? "" : $"; highest {Text.Show(plan.Highest)}"));
                counts[plan.Outcome.ToString()] = counts.GetValueOrDefault(plan.Outcome.ToString()) + 1;
                if (!showLegs) continue;
                foreach (var leg in plan.Legs)
                    Console.WriteLine(leg.Move == ClimbMove.Walk
                        ? $"    walk {Text.Show(leg.From)} -> {Text.Show(leg.To)} ({leg.Points.Count} points)"
                        : $"    jump {(leg.Lead > 0 ? $"lead {leg.Lead:0.00}s" : leg.Gait)} {Text.Show(leg.From)} press {Text.Show(leg.Press)} lift-off {Text.Show(leg.LiftOff)} -> {Text.Show(leg.To)}"
                          + $" rise {leg.To.Y - leg.LiftOff.Y:0.00}, slack {leg.Slack:0.0}");
            }
            Console.WriteLine($"  ({ground.Tiles} tiles read)");
            build?.Map.Dispose();
        }
        Console.WriteLine(string.Join(", ", counts.Select(c => $"{c.Key}: {c.Value}")));
        return 0;
    }

    /// <summary>
    /// Each jump of a recorded route, from the step before it towards its landing: the gaits and start points (up to two
    /// yalms back) that come down within half a yalm of the recorded landing, else why the nearest start was refused.
    /// </summary>
    private static void Replay(IClimbGround ground, GroundSettings settings, ClimbOptions options, uint id, string name)
    {
        if (JumpRoutes.For(id) is not { } route)
        {
            Console.WriteLine($"  {id} {name}: no recorded route");
            return;
        }
        Console.WriteLine($"  {id} {name}: {route.Length} steps");
        int held = 0, jumps = 0;
        for (var i = 1; i < route.Length; i++)
        {
            var step = route[i];
            var previous = route[i - 1].Point;
            var floorHere = ground.Floor(step.Point, 0.6f, out var y) ? $"floor {y:0.00}" : "no floor";
            if (!step.Jumps)
            {
                Console.WriteLine($"    {i,2} {(step.Drops ? "drop" : "walk")} -> {Text.Show(step.Point)} ({floorHere})");
                continue;
            }
            jumps++;
            var flat = step.Point - previous;
            flat.Y = 0;
            var heading = Vector3.Normalize(flat);
            var found = new List<string>();
            var refusals = new SortedDictionary<string, int>(StringComparer.Ordinal);
            foreach (var (gait, lead) in ClimbPlanner.Gaits)
                for (var back = 0f; back <= 2.001f; back += 0.1f)
                {
                    var label = lead > 0 ? $"Lead{lead * 100:0}" : gait.ToString();
                    var proof = ClimbJump.Prove(ground, settings, MovementModel.Measured, previous - heading * back, heading, gait, options.Frame, lead);
                    if (proof.Refusal != JumpRefusal.None)
                    {
                        var key = $"{label} {proof.Refusal}";
                        refusals[key] = refusals.GetValueOrDefault(key) + 1;
                        continue;
                    }
                    var miss = Vector2.Distance(new(proof.Landing.X, proof.Landing.Z), new(step.Point.X, step.Point.Z));
                    if (miss <= 0.5f && MathF.Abs(proof.Landing.Y - step.Point.Y) < 0.35f) found.Add($"{label}@{back:0.0}");
                    else
                    {
                        var key = $"{label} elsewhere";
                        refusals[key] = refusals.GetValueOrDefault(key) + 1;
                    }
                }
            if (found.Count > 0) held++;
            Console.WriteLine($"    {i,2} jump {step.RunUpSeconds:0.00}s rise {step.Point.Y - previous.Y:0.00} across {flat.Length():0.00} -> {Text.Show(step.Point)} ({floorHere}): "
                + (found.Count > 0 ? "holds " + string.Join(" ", found.Take(6)) : "refused " + string.Join(", ", refusals.Select(r => $"{r.Key} {r.Value}"))));
        }
        Console.WriteLine($"  {held} of {jumps} jumps hold");
    }

    /// <summary>
    /// How close solids come to the body at each recorded standing point of a route (walk ends and landings with a floor):
    /// per height above the feet, how many points have a solid nearer than 0.5, 0.4 and 0.3, and the nearest. A body shape
    /// the recorded character fits must leave every point room.
    /// </summary>
    private static void Profile(TiledGround ground, GroundSettings settings, uint id, string name)
    {
        if (JumpRoutes.For(id) is not { } route) return;
        var feet = new List<Vector3>();
        foreach (var step in route.Steps)
            if (ground.Floor(step.Point, 0.6f, out var y)) feet.Add(step.Point with { Y = y });
        Console.WriteLine($"  {id} {name}: {feet.Count} standing points");
        for (var h = 0.1f; h <= 2.21f; h += 0.1f)
        {
            var gaps = feet.Select(f => (Feet: f, Gap: ground.SolidGap(f + new Vector3(0, h, 0), 1f))).ToList();
            var nearest = gaps.MinBy(g => g.Gap);
            Console.WriteLine($"    +{h:0.0}: <0.5 {gaps.Count(g => g.Gap < 0.5f),2}, <0.4 {gaps.Count(g => g.Gap < 0.4f),2}, <0.3 {gaps.Count(g => g.Gap < 0.3f),2}; nearest {nearest.Gap:0.00} at {Text.Show(nearest.Feet)}");
        }
    }

    /// <summary>
    /// The exact triangles round a point: the nearest hit of horizontal rays at several heights (the wall a body presses
    /// into), and every surface above or below within half a yalm with its area (20/21 ground, 0 obstacle, 10/11 water).
    /// </summary>
    private static void Rays(ZoneScene scene, GroundTileBuilder builder, GroundSettings settings, float[] p)
    {
        var at = new Vector3(p[0], p[1], p[2]);
        builder.Gather(scene, settings.TileOf(at));
        var verts = builder.Verts;
        var areas = builder.Areas;
        float? Hit(Vector3 origin, Vector3 dir, out int which)
        {
            float? best = null;
            which = -1;
            for (var i = 0; i < areas.Length && i * 9 + 8 < verts.Length; i++)
            {
                var a = new Vector3(verts[i * 9], verts[i * 9 + 1], verts[i * 9 + 2]);
                var b = new Vector3(verts[i * 9 + 3], verts[i * 9 + 4], verts[i * 9 + 5]);
                var c = new Vector3(verts[i * 9 + 6], verts[i * 9 + 7], verts[i * 9 + 8]);
                var e1 = b - a; var e2 = c - a;
                var h = Vector3.Cross(dir, e2);
                var det = Vector3.Dot(e1, h);
                if (MathF.Abs(det) < 1e-9f) continue;
                var s = origin - a;
                var u = Vector3.Dot(s, h) / det;
                if (u < 0 || u > 1) continue;
                var q = Vector3.Cross(s, e1);
                var v = Vector3.Dot(dir, q) / det;
                if (v < 0 || u + v > 1) continue;
                var t = Vector3.Dot(e2, q) / det;
                if (t > 0 && (best == null || t < best)) { best = t; which = i; }
            }
            return best;
        }
        Console.WriteLine($"    rays from {Text.Show(at)}:");
        foreach (var up in new[] { 0.1f, 0.3f, 0.6f, 1.0f, 1.5f })
        {
            float bestT = float.MaxValue; var bestA = 0f; var bestArea = -1;
            for (var k = 0; k < 360; k++)
            {
                var dir = new Vector3(MathF.Cos(k * MathF.PI / 180), 0, MathF.Sin(k * MathF.PI / 180));
                if (Hit(at + new Vector3(0, up, 0), dir, out var w) is { } t && t < bestT) { bestT = t; bestA = k; bestArea = areas[w]; }
            }
            Console.WriteLine($"      +{up:0.0}: nearest wall {bestT:0.000} at {bestA} deg (x {MathF.Cos(bestA * MathF.PI / 180):0.00}, z {MathF.Sin(bestA * MathF.PI / 180):0.00}), area {bestArea}");
        }
        foreach (var r in new[] { 0f, 0.2f, 0.4f })
            for (var k = 0; k < (r == 0 ? 1 : 8); k++)
            {
                var o = at + new Vector3(r * MathF.Cos(k * MathF.PI / 4), 3, r * MathF.Sin(k * MathF.PI / 4));
                var hits = new List<string>();
                var from = o;
                for (var n = 0; n < 6; n++)
                {
                    if (Hit(from, -Vector3.UnitY, out var w) is not { } t || from.Y - t < at.Y - 3) break;
                    hits.Add($"{from.Y - t:0.00}[{areas[w]}]");
                    from.Y -= t + 0.001f;
                }
                Console.WriteLine($"      down at {r:0.0}/{k}: {string.Join(" ", hits)}");
            }
    }

    /// <summary>What the field holds round a point: the floors in its column and the room for a body on the nearest.</summary>
    private static void Probe(IClimbGround ground, float[] p)
    {
        var heights = new List<float>();
        ground.Floors(p[0], p[2], heights);
        var at = new Vector3(p[0], p[1], p[2]);
        Console.WriteLine($"    probe {Text.Show(at)}: floors {string.Join(" ", heights.Select(h => h.ToString("0.0", CultureInfo.InvariantCulture)))}");
        if (heights.Count == 0) return;
        var y = heights.MinBy(h => MathF.Abs(h - p[1]));
        var feet = at with { Y = y };
        Console.WriteLine($"      room {ClimbJump.Room(ground, feet)}, clear {ground.Clear(feet, 0, 0)}, footed {ClimbJump.Footed(ground, GroundSettings.Game, feet, Vector3.UnitX)}");
        for (var r = 0.1f; r <= 0.5f; r += 0.1f)
        {
            var near = new List<string>();
            for (var a = 0; a < 16; a++)
            {
                var q = feet + new Vector3(MathF.Cos(a * MathF.Tau / 16), 0, MathF.Sin(a * MathF.Tau / 16)) * r;
                ground.Floors(q.X, q.Z, heights);
                near.Add(heights.Count == 0 ? "-" : string.Join("/", heights.Where(h => MathF.Abs(h - y) < 3).Select(h => (h - y).ToString("+0.0;-0.0", CultureInfo.InvariantCulture))));
            }
            Console.WriteLine($"      ring {r:0.0}: {string.Join(" ", near)}");
        }
    }

    /// <summary>The lowest floor within six yalms of the vista's middle, the nearest of the lowest where several are level.</summary>
    private static Vector3? Lowest(IClimbGround ground, Vector3 centre)
    {
        var heights = new List<float>();
        Vector3? best = null;
        for (var dx = -6f; dx <= 6f; dx += 0.5f)
            for (var dz = -6f; dz <= 6f; dz += 0.5f)
            {
                var x = centre.X + dx;
                var z = centre.Z + dz;
                ground.Floors(x, z, heights);
                foreach (var h in heights)
                {
                    var p = new Vector3(x, h, z);
                    if (!ClimbJump.Footed(ground, GroundSettings.Game, p, Vector3.UnitX)) continue;
                    if (best is not { } b || h < b.Y - 0.5f
                        || (MathF.Abs(h - b.Y) <= 0.5f && dx * dx + dz * dz < (b.X - centre.X) * (b.X - centre.X) + (b.Z - centre.Z) * (b.Z - centre.Z)))
                        best = p;
                }
            }
        return best;
    }

    private static string? Value(string[] args, string name) => Array.IndexOf(args, name) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}
