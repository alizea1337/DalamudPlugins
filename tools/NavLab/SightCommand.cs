using System.Globalization;
using System.Numerics;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Air;

namespace NavLab;

/// <summary>Whether the zone's collision stands between two points: what blocks a node or an NPC from a spot.</summary>
public sealed class SightCommand : ICommand
{
    public string Name => "sight";

    public string Help => "sight <territory> <x y z> <x y z> [--lift H] [stage options]\n"
        + "Checks the straight line between the two points against the zone's triangles (the flight proof's reading of what\n"
        + "is solid) and prints the crossings and the least clearance. --lift raises both ends by H yalms (1 unless given: the\n"
        + "game's own sight check runs from above the feet, as the plugin's Splendid Ant Egg check does). To see whether a spot\n"
        + "the character stood on can see a gathering node that the game refused to open from there. Each placement the line\n"
        + "goes through is named (origin, key, box, where it is crossed), so a stall's canopy or a counter can be told apart.";

    public int Run(string[] args, Bench bench)
    {
        if (args.Length < 7) throw new BenchException(Help.Split('\n')[0]);
        var zone = bench.Need(args[0]);
        float F(int i) => float.Parse(args[i], CultureInfo.InvariantCulture);
        var lift = GroundBench.Number(args, "--lift") ?? 1f;
        var from = new Vector3(F(1), F(2), F(3)) + Vector3.UnitY * lift;
        var to = new Vector3(F(4), F(5), F(6)) + Vector3.UnitY * lift;
        var scene = GroundBench.Load(bench, zone, args);
        var check = new AirProof(scene).Check(new[] { from, to }, reach: 1f);
        Console.WriteLine($"{zone.Territory} {zone.Name}: {Text.Show(from)} -> {Text.Show(to)}, {Vector3.Distance(from, to):0.00} yalms");
        Console.WriteLine(check.Crossings > 0
            ? $"  blocked: crosses something solid, first at {Text.Show(check.Worst)}"
            : $"  clear: least clearance {check.Clearance:0.00} yalms{(check.Clearance >= 1f ? "+" : "")}");
        foreach (var line in Crossed(scene, from, to)) Console.WriteLine("    " + line);
        return check.Crossings > 0 ? 2 : 0;
    }

    /// <summary>Every placement the segment goes through (any material), nearest the start first.</summary>
    private static IEnumerable<string> Crossed(ZoneScene scene, Vector3 from, Vector3 to)
    {
        var box = new Box3(Vector3.Min(from, to), Vector3.Max(from, to)).Grown(0.1f);
        var touching = new List<int>();
        scene.InstancesTouching(box, touching);
        var found = new List<(float Along, string Text)>();
        foreach (var i in touching)
        {
            var at = scene.Instances[i];
            Vector3? first = null;
            var material = 0UL;
            scene.Triangles(i, (in Vector3 a, in Vector3 b, in Vector3 c, ulong m) =>
            {
                if (!ZoneScene.Crosses(from, to, a, b, c, out var hit)) return;
                if (first is { } f && Vector3.Distance(from, f) <= Vector3.Distance(from, hit)) return;
                first = hit;
                material = m;
            });
            if (first is not { } p) continue;
            found.Add((Vector3.Distance(from, p), string.Create(CultureInfo.InvariantCulture,
                $"through {at.Origin} key {at.Key:X} at {Text.Show(p)} ({Vector3.Distance(from, p):0.00} from the start), box {Text.Show(at.Bounds.Min)} to {Text.Show(at.Bounds.Max)}, material {material:X}")));
        }
        return found.OrderBy(f => f.Along).Select(f => f.Text);
    }
}
