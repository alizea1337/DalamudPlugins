using Provenance.Core.Logic.Nav.Ground;

namespace NavLab;

/// <summary>Where the lower step onto small placed objects cuts the ground apart: to check it hits obstacles, not floors.</summary>
public sealed class StepCutsCommand : ICommand
{
    public string Name => "stepcuts";

    public string Help => "stepcuts <territory> [--list N] [--footprint F] [--placed-climb C] [stage options]\n"
        + "Builds every tile of the zone and counts the links between neighbouring floors that the game's step (0.6) joins\n"
        + "and the step onto a small placed object (GroundSettings.PlacedClimb, for objects of at most --footprint square\n"
        + "yalms across; 0 or less: every placed object) leaves out. Prints the count and the --list (20) places with the\n"
        + "most cut links, each a 2-yalm square, with the height and how many links.";

    public int Run(string[] args, Bench bench)
    {
        if (args.Length < 1) throw new BenchException(Help.Split('\n')[0]);
        var zone = bench.Need(args[0]);
        var settings = GroundBench.Settings(args);
        if (settings.SmallFootprint <= 0) settings = settings with { SmallFootprint = float.MaxValue };
        var list = (int?)GroundBench.Number(args, "--list") ?? 20;
        var scene = GroundBench.Load(bench, zone, args);
        var builder = new GroundTileBuilder(settings);
        var cells = new List<(int X, int Z, int Floor)>();
        builder.Grid.CutCells = cells;
        var total = 0;
        var spots = new Dictionary<(int, int), (int Count, float Y)>();
        foreach (var tile in GroundTileBuilder.TilesToBuild(scene, settings))
        {
            builder.Build(scene, tile);
            var g = builder.Grid;
            total += g.PlacedCuts;
            foreach (var (x, z, floor) in cells)
            {
                float wx = (g.OriginX + x + 0.5f) * g.CellSize, wz = (g.OriginZ + z + 0.5f) * g.CellSize;
                // Inside the tile only: the border is built again by the neighbour.
                var (minX, minZ, maxX, maxZ) = settings.TileArea(tile);
                if (wx < minX || wx >= maxX || wz < minZ || wz >= maxZ) continue;
                var key = ((int)MathF.Floor(wx / 2), (int)MathF.Floor(wz / 2));
                spots.TryGetValue(key, out var had);
                spots[key] = (had.Count + 1, (g.BaseY + floor) * g.CellHeight);
            }
        }
        Console.WriteLine($"{zone.Territory} {zone.Name}: {total:N0} links cut (both directions, borders counted twice), {spots.Count:N0} 2-yalm squares; step onto small placed tops {settings.PlacedClimbCells} cells, small up to {settings.SmallFootprint} sq yalms");
        foreach (var ((sx, sz), (count, y)) in spots.OrderByDescending(p => p.Value.Count).Take(list))
            Console.WriteLine($"  ({sx * 2 + 1}, {y:0.0}, {sz * 2 + 1}): {count} links");
        return 0;
    }
}
