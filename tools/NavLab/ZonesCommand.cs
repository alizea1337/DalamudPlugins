namespace NavLab;

/// <summary>Lists the zones the bench works on.</summary>
public sealed class ZonesCommand : ICommand
{
    public string Name => "zones";

    public string Help => "zones\n"
        + "The territories a player can walk in outside duties (towns, open world, inns, housing districts, Firmament,\n"
        + "Gold Saucer, Eureka, Diadem, Bozja, Island Sanctuary, Cosmic Exploration, Occult Crescent): number, kind,\n"
        + "name and background. Territories that show the same background are listed once, under the lowest number.";

    public int Run(string[] args, Bench bench)
    {
        var zones = bench.Zones();
        foreach (var zone in zones)
            Console.WriteLine($"{zone.Territory,5}  {Bench.WalkableUses[zone.Use],-18}  {zone.Name,-36}  {zone.Bg}");
        Console.WriteLine();
        Console.WriteLine($"{zones.Count} zones: " + string.Join(", ", zones.GroupBy(z => z.Use).OrderBy(g => g.Key).Select(g => $"{g.Count()} {Bench.WalkableUses[g.Key]}")));
        return 0;
    }
}
