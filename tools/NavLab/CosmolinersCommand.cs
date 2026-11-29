namespace NavLab;

/// <summary>Lists where the cosmoliners of a Cosmic Exploration zone stand.</summary>
public sealed class CosmolinersCommand : ICommand
{
    public string Name => "cosmoliners";

    public string Help => "cosmoliners <territory>\nThe cosmoliners the game places in the zone (the stops of the WKSAetheryte sheet, found by their markers on the zone's map; no height).";

    public int Run(string[] args, Bench bench)
    {
        if (args.Length == 0) throw new BenchException(Help.Split('\n')[0]);
        var zone = bench.Need(args[0]);
        var found = GroundBench.Cosmoliners(bench, zone.Territory);
        Console.WriteLine($"{zone.Territory} {zone.Name}: {found.Count} cosmoliners");
        foreach (var (name, at) in found) Console.WriteLine($"  {name} at {Text.Show(at)}");
        return 0;
    }
}
