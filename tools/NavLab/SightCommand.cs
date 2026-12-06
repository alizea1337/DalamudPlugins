using System.Globalization;
using System.Numerics;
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
        + "the character stood on can see a gathering node that the game refused to open from there.";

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
        return check.Crossings > 0 ? 2 : 0;
    }
}
