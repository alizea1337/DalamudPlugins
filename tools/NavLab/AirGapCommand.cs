using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using Lumina.Excel.Sheets;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Air;

namespace NavLab;

/// <summary>Finds where two regions of a zone's flight map come closest, to see what keeps them apart.</summary>
public sealed class AirGapCommand : ICommand
{
    public string Name => "airgap";

    public string Help => "airgap <territory[@STAGE]> <region> <region> [--whole]\n"
        + "The spots where two regions come closest to each other: in one column (one above the other) or in two\n"
        + "columns side by side, with how far apart their free heights are there. What lies between is what keeps\n"
        + "them apart (airprobe shows it).";

    public int Run(string[] args, Bench bench)
    {
        if (args.Length < 3 || !int.TryParse(args[1], out var first) || !int.TryParse(args[2], out var second)) throw new BenchException("airgap <territory> <region> <region>");
        var (info, options, label) = AirLab.Zone(bench, args[0], args);
        var map = AirLab.Build(bench, info.Territory, bench.Load(info.Territory, options), args, out _, out _);
        var (w, d) = map.Size;
        var found = new List<(float Gap, string Text)>();
        List<AirInterval> here = new(), beside = new();
        for (var z = 0; z < d; z++)
            for (var x = 0; x < w; x++)
            {
                map.Column(x, z, here);
                if (!here.Any(s => s.Region == first)) continue;
                var centre = map.Origin + new Vector2(x + 0.5f, z + 0.5f) * map.Settings.Cell;
                for (var side = 0; side < 5; side++)
                {
                    int nx = x + (side == 1 ? 1 : side == 2 ? -1 : 0), nz = z + (side == 3 ? 1 : side == 4 ? -1 : 0);
                    map.Column(nx, nz, beside);
                    foreach (var a in here)
                        foreach (var b in beside)
                        {
                            if (a.Region != first || b.Region != second) continue;
                            var gap = MathF.Max(0, MathF.Max(a.Low - b.High, b.Low - a.High));
                            found.Add((gap, $"{gap,6:0.0} yalms: region {first} is free {a.Low:0.0} to {a.High:0.0} at ({centre.X:0}, {centre.Y:0}), region {second} {b.Low:0.0} to {b.High:0.0} {(side == 0 ? "in the same column" : "in the column beside it")}"));
                        }
                }
            }
        Console.WriteLine($"{info.Territory} {label}: regions {first} and {second} come close at {found.Count:N0} spots");
        foreach (var spot in found.OrderBy(f => f.Gap).ThenBy(f => f.Text, StringComparer.Ordinal).Take(15)) Console.WriteLine("  " + spot.Text);

        // The thinnest wall between the two at one height: from every column where the first region is free
        // somewhere between the two heights, outwards through columns where neither is, to the second region.
        var windowAt = Array.IndexOf(args, "--between");
        if (windowAt < 0 || windowAt + 2 >= args.Length) return 0;
        float low = float.Parse(args[windowAt + 1], CultureInfo.InvariantCulture), high = float.Parse(args[windowAt + 2], CultureInfo.InvariantCulture);
        var kind = new byte[w * d];
        for (var z = 0; z < d; z++)
            for (var x = 0; x < w; x++)
            {
                map.Column(x, z, here);
                foreach (var s in here)
                {
                    if (s.High < low || s.Low > high) continue;
                    if (s.Region == first) kind[z * w + x] |= 1;
                    if (s.Region == second) kind[z * w + x] |= 2;
                }
            }
        var steps = new int[w * d];
        var from = new int[w * d];
        Array.Fill(steps, int.MaxValue);
        var queue = new LinkedList<int>();
        for (var i = 0; i < kind.Length; i++)
            if ((kind[i] & 1) != 0)
            {
                steps[i] = 0;
                from[i] = -1;
                queue.AddLast(i);
            }
        var end = -1;
        while (queue.Count > 0)
        {
            var at = queue.First!.Value;
            queue.RemoveFirst();
            if ((kind[at] & 2) != 0)
            {
                end = at;
                break;
            }
            foreach (var next in new[] { at % w > 0 ? at - 1 : -1, at % w < w - 1 ? at + 1 : -1, at >= w ? at - w : -1, at < w * (d - 1) ? at + w : -1 })
            {
                if (next < 0) continue;
                var cost = steps[at] + ((kind[next] & 2) != 0 ? 0 : 1);
                if (cost >= steps[next]) continue;
                steps[next] = cost;
                from[next] = at;
                if (cost == steps[at]) queue.AddFirst(next);
                else queue.AddLast(next);
            }
        }
        if (end < 0)
        {
            Console.WriteLine($"  between heights {low} and {high}: no way from one to the other");
            return 0;
        }
        Console.WriteLine($"  between heights {low} and {high}: the thinnest wall is {steps[end]} columns; through it:");
        for (var at = end; at >= 0 && steps[at] >= 0; at = from[at])
        {
            var centre = map.Origin + new Vector2(at % w + 0.5f, at / w + 0.5f) * map.Settings.Cell;
            map.Column(at % w, at / w, here);
            Console.WriteLine($"    ({centre.X:0}, {centre.Y:0}): " + (here.Count == 0 ? "nothing free" : string.Join(", ", here.Select(s => $"{s.Low:0.0} to {s.High:0.0} (region {s.Region})"))));
            if (steps[at] == 0) break;
        }
        return 0;
    }
}
