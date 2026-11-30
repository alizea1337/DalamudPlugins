namespace NavLab;

/// <summary>Lists a zone's interaction links from the game's data (ferries, boats, lifts, transporters within the zone).</summary>
public sealed class LinksCommand : ICommand
{
    public string Name => "links";

    public string Help => "links <territory|all>\n"
        + "Every NPC or event object of the zone whose event is a warp to a spot of the same zone (see reach): who, the\n"
        + "warp's own words, where it stands and where it takes one.";

    public int Run(string[] args, Bench bench)
    {
        if (args.Length == 0) throw new BenchException(Help.Split('\n')[0]);
        foreach (var zone in GroundBench.Zones(bench, args[0]))
            foreach (var (name, from, to) in GroundBench.Links(bench, zone.Territory))
                Console.WriteLine($"{zone.Territory} {zone.Name}\t{name}\t{Text.Show(from)} -> {Text.Show(to)}");
        return 0;
    }
}
