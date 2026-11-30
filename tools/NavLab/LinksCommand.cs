namespace NavLab;

/// <summary>Lists a zone's own links from the game's data (lifts, ferries, interiors, teleporters, aethernets, cosmoliners).</summary>
public sealed class LinksCommand : ICommand
{
    public string Name => "links";

    public string Help => "links <territory|all>\n"
        + "The zone's own links as the shipped table builds them (see linktable), one way each: every warp within the zone and\n"
        + "every pair of stops of its aethernets and cosmoliners, with where it starts and where it puts one down.";

    public int Run(string[] args, Bench bench)
    {
        if (args.Length == 0) throw new BenchException(Help.Split('\n')[0]);
        foreach (var zone in GroundBench.Zones(bench, args[0]))
            foreach (var (name, from, to) in GroundBench.Links(bench, zone.Territory))
                Console.WriteLine($"{zone.Territory} {zone.Name}\t{name}\t{Text.Show(from)} -> {Text.Show(to)}");
        return 0;
    }
}
