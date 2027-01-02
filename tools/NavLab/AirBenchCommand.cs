using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using Lumina.Excel.Sheets;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Air;

namespace NavLab;

/// <summary>Measures the flight map against its targets on one zone or many.</summary>
public sealed class AirBenchCommand : ICommand
{
    public string Name => "airbench";

    public string Help => "airbench <territory[@STAGE],...|proving> [--pairs N] [--misses N] [--cell N] [--widen N] [--margin N] [--gap N]\n"
        + "For each zone: build time and memory; N requests (1,000 unless given) from the zone's aetherytes to the\n"
        + "gathering nodes and fishing spots Provenance knows, topped up with pairs of random points in the main\n"
        + "region (always the same ones); search times; every path checked against the zone's triangles (legs through\n"
        + "something solid, the nearest it comes to anything solid, points under the ground); and the share of the\n"
        + "targets that can be reached by air from an aetheryte, with the misses listed. \"proving\" is the list of\n"
        + "zones the map has to prove itself on.";

    private sealed record Request(Vector3 From, Vector3 To, AirMode Mode, string Kind);

    public int Run(string[] args, Bench bench)
    {
        if (args.Length == 0) throw new BenchException("airbench <territory,...|proving> [--pairs N]");
        var pairs = (int)AirLab.Number(args, "--pairs", 1000);
        var showMisses = (int)AirLab.Number(args, "--misses", int.MaxValue);
        var settings = AirLab.Settings(args);
        var names = (args[0] == "proving" ? AirLab.Proving : args[0]).Split(',', StringSplitOptions.RemoveEmptyEntries);
        var summary = new List<string>();
        var failed = false;
        foreach (var name in names)
        {
            var (info, options, label) = AirLab.Zone(bench, name, args);
            var scene = bench.Load(info.Territory, options);
            AirMapBuilder.Build(scene, settings);
            AirLab.Seeds(bench, info.Territory);
            GC.Collect();
            var before = GC.GetTotalMemory(true);
            var map = AirLab.Build(bench, info.Territory, scene, args, out var stats, out var planMs);
            var held = GC.GetTotalMemory(true) - before;
            var buildMs = stats.TotalMs + planMs;
            using var raw = new MemoryStream();
            map.Save(raw);
            using var packed = new MemoryStream();
            using (var brotli = new BrotliStream(packed, CompressionLevel.Optimal, leaveOpen: true)) brotli.Write(raw.GetBuffer(), 0, (int)raw.Length);

            Console.WriteLine($"{info.Territory} {label}: {scene.TriangleCount:N0} triangles");
            Console.WriteLine($"  build {buildMs:N0} ms (triangles into columns {stats.RasterMs:N0}, facing rule {stats.ClassifyMs:N0}, widening {stats.WidenMs:N0}, water and margins {stats.FinishMs:N0}, keeping {stats.Kept:N0} of {stats.Places:N0} places {stats.KeepMs:N0}, small columns {stats.FineMs:N0}, regions {stats.RegionMs:N0}, rough plan in {map.PartCount:N0} parts {planMs:N0}); map {Text.Mb(Math.Max(held, map.MemoryBytes))} in memory, {Text.Mb(raw.Length)} saved, {Text.Mb(packed.Length)} after Brotli; {map.ColumnCount:N0} columns, {map.PlaceCount:N0} places, {map.Regions.Count:N0} regions; builder's peak {Text.Mb(stats.PeakBytes)}");

            var aetherytes = AirLab.Aetherytes(bench, info.Territory);
            var targets = AirLab.Targets(bench, info.Territory);
            var main = AirLab.MainRegion(map, AirLab.Seeds(bench, info.Territory));
            var starts = new List<Vector3>();
            foreach (var a in aetherytes)
                if (AirLab.Stand(map, a, main, out var free)) starts.Add(free);
                else Console.WriteLine($"  aetheryte at {Text.Show(a)}: nothing free within {settings.SnapReach} yalms");
            if (starts.Count == 0 && targets.Count > 0)
            {
                // A zone without an aetheryte (one arrives there another way): the target nearest the middle of all targets stands in.
                var middle = targets.Aggregate(Vector3.Zero, (sum, t) => sum + t.At) / targets.Count;
                foreach (var t in targets.OrderBy(t => Vector3.DistanceSquared(t.At, middle)))
                    if (map.Snap(t.At, AirMode.Fly, out var free) && map.RegionAt(free) == main)
                    {
                        starts.Add(free);
                        Console.WriteLine($"  no aetheryte: paths start at the target nearest the middle of all targets, {Text.Show(free)}");
                        break;
                    }
            }

            // Reach: can each target be got to by air from an aetheryte? The free position nearest the target must lie in
            // the aetheryte's region and in plain sight of the target (the line between them, ending half a yalm over
            // the target, crosses nothing solid by the proof's reading): free space behind a wall doesn't count.
            var proofClock = Stopwatch.StartNew();
            var proof = new AirProof(scene);
            var proofMs = proofClock.Elapsed.TotalMilliseconds;
            // In sight: nothing solid in between, no water one can't dive into, and for reach by air no water at all (a
            // target under divable water with air above it is a dive reach, counted apart).
            bool InSight(Vector3 free, Vector3 target, bool mayDive)
            {
                var check = proof.Check(new[] { free, target + new Vector3(0, 0.5f, 0) }, reach: 0.01f);
                return check.Crossings == 0 && check.WaterCrossings == 0 && (mayDive || check.DiveEntries == 0);
            }
            var hidden = 0;
            var misses = new List<string>();
            var divedKinds = new SortedDictionary<string, int>();
            int reached = 0, reachedDiving = 0, counted = 0, divedIntoWater = 0;
            var lifts = new List<float>();
            var requests = new List<Request>();
            foreach (var target in targets)
            {
                counted++;
                var hit = false;
                var behind = false;
                foreach (var start in starts)
                {
                    if (!map.Snap(target.At, AirMode.Fly, start, out var free)) continue;
                    if (!InSight(free, target.At, mayDive: false))
                    {
                        behind = true;
                        continue;
                    }
                    if (!hit) lifts.Add(Vector3.Distance(target.At, free));
                    hit = true;
                    requests.Add(new Request(start, free, AirMode.Fly, target.Kind));
                }
                if (hit)
                {
                    reached++;
                    continue;
                }
                var dived = false;
                foreach (var start in starts)
                {
                    if (!map.Snap(target.At, AirMode.Either, start, out var free)) continue;
                    if (!InSight(free, target.At, mayDive: true))
                    {
                        behind = true;
                        continue;
                    }
                    dived = true;
                    requests.Add(new Request(start, free, AirMode.Either, target.Kind));
                }
                if (dived)
                {
                    reachedDiving++;
                    divedKinds[target.Kind] = divedKinds.GetValueOrDefault(target.Kind) + 1;
                    if (map.Snap(target.At, AirMode.Either, out var wet) && map.Regions[map.RegionAt(wet)].Medium == AirMedium.Water) divedIntoWater++;
                    continue;
                }
                if (behind) hidden++;
                var why = behind ? "free space within reach, but none of it in sight of the target (behind a wall or under a roof)"
                    : !map.Snap(target.At, AirMode.Either, out var other) ? $"nothing free within {settings.SnapReach} yalms"
                    : $"nearest free space is {Vector3.Distance(target.At, other):0.0} away at {Text.Show(other)} in region {map.RegionAt(other)} ({map.Regions[map.RegionAt(other)].Places:N0} places of {map.Regions[map.RegionAt(other)].Medium.ToString().ToLowerInvariant()})";
                misses.Add($"{target.Kind} {target.Id} at {Text.Show(target.At)}: {why}");
            }
            if (counted > 0)
            {
                lifts.Sort();
                Console.WriteLine($"  reach: {reached} of {counted} targets by air from an aetheryte ({100.0 * reached / counted:0.0}%), {reachedDiving} more by diving too, {misses.Count} missed ({hidden} with free space near but out of sight)"
                    + (lifts.Count > 0 ? $"; a reached target is {lifts[lifts.Count / 2]:0.0} yalms from its free position in the middle case, {lifts[^1]:0.0} at most" : ""));
                if (reachedDiving > 0)
                    Console.WriteLine($"    by diving only: {string.Join(", ", divedKinds.Select(kv => $"{kv.Value} {kv.Key}"))}; {divedIntoWater} of them have water as their nearest free space, the others air that only a dive leads to");
                foreach (var miss in misses.Take(showMisses)) Console.WriteLine("    miss: " + miss);
                if (misses.Count > showMisses) Console.WriteLine($"    … and {misses.Count - showMisses} more");
            }
            else Console.WriteLine("  reach: Provenance knows no targets here");

            // The requests: aetheryte to target, evenly thinned to at most three quarters of the lot, then random pairs.
            var real = Math.Min(requests.Count, pairs * 3 / 4);
            var chosen = new List<Request>();
            for (var i = 0; i < real; i++) chosen.Add(requests[(int)((long)i * requests.Count / real)]);
            var random = new Random(20261129);
            var stretches = new List<AirInterval>();
            var (columnsX, columnsZ) = map.Size;
            Vector3? Anywhere()
            {
                for (var tries = 0; tries < 100_000; tries++)
                {
                    int x = random.Next(columnsX), z = random.Next(columnsZ);
                    map.Column(x, z, stretches);
                    foreach (var s in stretches)
                    {
                        if (s.Region != main) continue;
                        // Mostly near the floor, where one flies; now and then high up.
                        var room = MathF.Min(s.High - s.Low, random.Next(4) == 0 ? 120 : 25);
                        return new Vector3(map.Origin.X + (x + 0.1f + 0.8f * random.NextSingle()) * settings.Cell, s.Low + room * random.NextSingle(), map.Origin.Y + (z + 0.1f + 0.8f * random.NextSingle()) * settings.Cell);
                    }
                }
                return null;
            }
            while (chosen.Count < pairs)
            {
                if (Anywhere() is not { } a || Anywhere() is not { } b) break;
                chosen.Add(new Request(a, b, AirMode.Fly, "random"));
            }

            var times = new List<double>();
            var settled = new List<int>();
            var reasons = new Dictionary<AirReason, int>();
            int complete = 0, crossings = 0, crossedPaths = 0, underGround = 0, underGroundPaths = 0, roofed = 0, roofedPaths = 0, mapFaults = 0, close = 0, corners = 0, mostCorners = 0, direct = 0;
            int flyThrough = 0, flyThroughPaths = 0, wrongWater = 0, diveEntries = 0, unsafePaths = 0, underTerrain = 0, underTerrainPaths = 0;
            var roofedAt = new List<string>();
            var terrainPoints = new List<Vector3>();
            var nearest = float.PositiveInfinity;
            double detour = 0;
            string? worst = null;
            (double Ms, Request Request)? slowest = null;
            foreach (var request in chosen) map.Find(request.From, request.To, request.Mode); // once through to warm up and to grow the search's lists
            foreach (var request in chosen)
            {
                var clock = Stopwatch.StartNew();
                var path = map.Find(request.From, request.To, request.Mode);
                var ms = clock.Elapsed.TotalMilliseconds;
                times.Add(ms);
                settled.Add(path.Settled);
                if (slowest == null || ms > slowest.Value.Ms) slowest = (ms, request);
                if (!path.Complete)
                {
                    reasons[path.Reason] = reasons.GetValueOrDefault(path.Reason) + 1;
                    continue;
                }
                complete++;
                if (path.Settled == 0) direct++;
                corners += path.Points.Count;
                mostCorners = Math.Max(mostCorners, path.Points.Count);
                detour += path.Length / MathF.Max(Vector3.Distance(request.From, request.To), 0.01f);
                for (var i = 1; i < path.Points.Count; i++)
                {
                    if (path.Points[i - 1].Medium != path.Points[i].Medium || map.Clear(path.Points[i - 1].Position, path.Points[i].Position)) continue;
                    if (mapFaults++ == 0) Console.WriteLine($"    not free on the map: leg {i} of {request.From} -> {request.To}: {path.Points[i - 1].Position} -> {path.Points[i].Position}, regions {map.RegionAt(path.Points[i - 1].Position)} and {map.RegionAt(path.Points[i].Position)}");
                }
                var check = proof.Check(path.Points.Select(p => p.Position).ToList());
                crossings += check.Crossings;
                if (check.Crossings > 0) crossedPaths++;
                flyThrough += check.FlyThrough;
                if (check.FlyThrough > 0) flyThroughPaths++;
                // Water by the triangles themselves, not only by the map: a flight enters none (divable or not), a path
                // that may dive enters divable water only, and never the water one can't dive into.
                wrongWater += check.WaterCrossings + (request.Mode == AirMode.Either ? 0 : check.DiveEntries);
                if (request.Mode == AirMode.Either) diveEntries += check.DiveEntries;
                if (!check.Safe(1, request.Mode)) unsafePaths++;
                underTerrain += check.UnderTerrain;
                if (check.UnderTerrain > 0)
                {
                    underTerrainPaths++;
                    for (var i = 1; i < path.Points.Count; i++)
                    {
                        Vector3 p = path.Points[i - 1].Position, q = path.Points[i].Position;
                        var steps = Math.Max(1, (int)MathF.Ceiling(Vector3.Distance(p, q) / 2f));
                        for (var k = i == 1 ? 0 : 1; k <= steps; k++)
                        {
                            var point = Vector3.Lerp(p, q, (float)k / steps);
                            if (proof.UnderTerrainAt(point)) terrainPoints.Add(point);
                        }
                    }
                }
                if (check.UnderTerrain > 0 && roofedAt.Count < 12)
                {
                    // The first point of the path under the terrain's own surface, for a look with airprobe.
                    Vector3? first = null;
                    for (var i = 1; i < path.Points.Count && first == null; i++)
                    {
                        Vector3 p = path.Points[i - 1].Position, q = path.Points[i].Position;
                        var steps = Math.Max(1, (int)MathF.Ceiling(Vector3.Distance(p, q) / 2f));
                        for (var k = 0; k <= steps && first == null; k++)
                            if (proof.UnderTerrainAt(Vector3.Lerp(p, q, (float)k / steps))) first = Vector3.Lerp(p, q, (float)k / steps);
                    }
                    roofedAt.Add($"{request.Kind} {Text.Show(request.From)} -> {Text.Show(request.To)}: {check.UnderTerrain} points under the terrain's own surface, the first at {(first is { } f ? Text.Show(f) : "?")}; {check.Roofed} on a level under another");
                }
                underGround += check.UnderGround;
                if (check.UnderGround > 0) underGroundPaths++;
                roofed += check.Roofed;
                if (check.Roofed > 0) roofedPaths++;
                if (check.Clearance < 1) close++;
                if (check.Clearance < nearest || (check.Crossings > 0 && worst == null))
                {
                    nearest = MathF.Min(nearest, check.Clearance);
                    if (check.Crossings > 0 || check.Clearance < 1) worst = $"{request.Kind} {Text.Show(request.From)} -> {Text.Show(request.To)}: {check.Crossings} crossings, nearest {check.Clearance:0.00} at {Text.Show(check.Worst)}";
                }
                if (check.UnderGround > 0 && worst == null) worst = $"{request.Kind} {Text.Show(request.From)} -> {Text.Show(request.To)}: {check.UnderGround} points in the inside of the ground";
            }

            if (chosen.Count == 0)
            {
                Console.WriteLine("  no requests: the main region has no free space");
                continue;
            }
            times.Sort();
            settled.Sort();
            double median = times[times.Count / 2], p99 = times[Math.Min(times.Count - 1, (int)(times.Count * 0.99))], max = times[^1];
            Console.WriteLine($"  requests: {chosen.Count} ({real} aetheryte to target, {chosen.Count - real} random); complete {complete} ({direct} of them one straight leg), "
                + (reasons.Count == 0 ? "none without a route" : "no route: " + string.Join(", ", reasons.OrderBy(kv => kv.Key).Select(kv => $"{kv.Value} {kv.Key}"))));
            Console.WriteLine($"  search: median {median:0.000} ms, 90th {times[(int)(times.Count * 0.9)]:0.00} ms, 99th {p99:0.00} ms, slowest {max:0.00} ms; places settled: median {settled[settled.Count / 2]:N0}, most {settled[^1]:N0}");
            if (slowest is { } slow) Console.WriteLine($"    slowest: {slow.Request.Kind} {Text.Show(slow.Request.From)} -> {Text.Show(slow.Request.To)}");
            if (complete > 0)
                Console.WriteLine($"  paths: {(double)corners / complete:0.0} corners in the mean, {mostCorners} at most; {detour / complete:0.000} times the straight distance in the mean");
            Console.WriteLine($"  safety against the triangles ({proof.SolidTriangles:N0} solid, sorted in {proofMs:N0} ms): {crossings} legs through something solid on {crossedPaths} paths; nearest any path comes to solid: {nearest:0.00} yalms{(nearest >= 3 ? " or more" : "")}, "
                + $"{close} paths nearer than 1; points in the inside of the ground: {underGround} on {underGroundPaths} paths; points on a level under another: {roofed} on {roofedPaths} paths; legs the map itself calls not free: {mapFaults}");
            Console.WriteLine($"  by the proof's own reading of the materials: {flyThrough} legs on {flyThroughPaths} paths through surfaces a flyer passes (walkers-only walls, diving roofs and exits, fishing marks); "
                + $"{diveEntries} dive entries on paths that may dive; {wrongWater} legs into water a path may not enter; {unsafePaths} paths not safe by the proof; "
                + $"points whose first surface above is the terrain's own (strict test): {underTerrain} on {underTerrainPaths} paths");
            foreach (var r in roofedAt) Console.WriteLine("    under the terrain: " + r);
            if (terrainPoints.Count > 0)
            {
                // Up to fifty of the points, spread evenly, each probed by the upright line through it and the eight
                // spots round it: a floor below too (a level under another), a real ceiling or nothing (open air), or
                // the inside of the ground.
                var sample = Enumerable.Range(0, Math.Min(50, terrainPoints.Count)).Select(i => terrainPoints[(int)((long)i * terrainPoints.Count / Math.Min(50, terrainPoints.Count))]).ToList();
                var kinds = sample.GroupBy(p => proof.Under(p)).ToDictionary(g => g.Key, g => g.ToList());
                Console.WriteLine($"  under-terrain points probed: {sample.Count} of {terrainPoints.Count}: {kinds.GetValueOrDefault(2)?.Count ?? 0} a level under another (a floor below), "
                    + $"{kinds.GetValueOrDefault(0)?.Count ?? 0} open air (a real ceiling or nothing within the spots round it), {kinds.GetValueOrDefault(1)?.Count ?? 0} in the ground"
                    + (kinds.TryGetValue(1, out var bad) ? "; in the ground at " + string.Join(", ", bad.Take(5).Select(Text.Show)) : ""));
            }
            if (worst != null) Console.WriteLine("    worst: " + worst);

            var limit = scene.TriangleCount >= 3_000_000 ? 5000 : 2000;
            var memory = Math.Max(held, map.MemoryBytes);
            var verdicts = new List<string>
            {
                Verdict(buildMs < limit, $"build {buildMs / 1000:0.00} s (< {limit / 1000} s)"),
                Verdict(memory < 40L << 20 && raw.Length < 10L << 20, $"memory {Text.Mb(memory)} (< 40), file {Text.Mb(raw.Length)} (< 10)"),
                Verdict(median < 10 && p99 < 150 && max < 500, $"search {median:0.00} / {p99:0.0} / {max:0.0} ms (< 10 / 150 / 500)"),
                Verdict(crossings == 0 && close == 0 && underGround == 0 && mapFaults == 0 && wrongWater == 0 && unsafePaths == 0,
                    $"safety {crossings} crossings, nearest {nearest:0.00}, {underGround} under ground, {wrongWater} into water not allowed, {underTerrain} under terrain; reported: {flyThrough} fly-through legs, {diveEntries} dive entries, {roofed} roofed"),
            };
            if (counted > 0) verdicts.Add($"reach {100.0 * reached / counted:0.0}% (+{reachedDiving} diving, {misses.Count} missed)");
            Console.WriteLine("  " + string.Join("; ", verdicts));
            summary.Add($"{info.Territory,5} {label,-34} {string.Join("; ", verdicts)}");
            failed |= verdicts.Any(v => v.StartsWith("FAIL"));
            Console.WriteLine();
        }
        if (summary.Count > 1)
            foreach (var line in summary) Console.WriteLine(line);
        return failed ? 1 : 0;
    }

    private static string Verdict(bool pass, string what) => (pass ? "pass " : "FAIL ") + what;
}
