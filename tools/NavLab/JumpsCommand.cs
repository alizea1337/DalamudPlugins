using Provenance.Core.Logic.Nav.Ground;

namespace NavLab;

/// <summary>Checks and draws the same directed crossings the movement planner can use.</summary>
public sealed class JumpsCommand : ICommand
{
    public string Name => "jumps";
    public string Help => "jumps <territory> [--png FILE] [--threads N] [--require-all-kinds] [stage options]\n"
        + "Counts joined jumps up, jumps across and drops after applying this zone's fixes.\n"
        + "Draws their directions on a PNG in the temporary navlab folder unless --png names a file.\n"
        + "--require-all-kinds fails if the zone has lost every joined crossing of any one kind.";

    public int Run(string[] args, Bench bench)
    {
        if (args.Length == 0) throw new BenchException(Help);
        var zone = bench.Need(args[0]);
        var at = Array.IndexOf(args, "--png");
        if (at == args.Length - 1) throw new BenchException("--png takes a file name.");
        var output = at >= 0 ? args[at + 1] : Path.Combine(GroundBench.Out, $"jumps-{zone.Territory}.png");
        var threads = GroundBench.Threads(args);
        if (threads < 1) throw new BenchException("--threads must be at least one.");
        var settings = GroundSettings.Game;
        var resources = GroundBench.Resources();
        var fixes = NavFixTable.Read(File.ReadAllText(Path.Combine(resources, "nav-fixes.json"))).For(zone.Territory);
        var scene = GroundBench.Load(bench, zone, args);
        var build = GroundBench.BuildZone(scene, settings, threads, fixes: fixes);
        using var map = build.Map;
        if (build.Tiles.Count == 0) throw new BenchException($"Territory {zone.Territory} has no ground tiles.");
        if (build.Tiles.FirstOrDefault(t => t.Problem != null) is { } broken)
            throw new BenchException($"Tile {broken.Coord} could not be built: {broken.Problem}");
        var min = settings.TileArea(new TileCoord(build.Tiles.Min(t => t.Coord.X), build.Tiles.Min(t => t.Coord.Z)));
        var max = settings.TileArea(new TileCoord(build.Tiles.Max(t => t.Coord.X), build.Tiles.Max(t => t.Coord.Z)));
        var picture = new GroundPicture(min.MinX, min.MinZ, max.MaxX, max.MaxZ, 2048);
        picture.Scene(scene);
        picture.Map(map);

        int up = 0, across = 0, drops = 0, unjoined = 0;
        var ids = new HashSet<uint>();
        foreach (var tile in build.Tiles)
        foreach (var link in tile.Links())
        {
            if (link.Kind is not (LinkKind.Drop or LinkKind.Jump)) continue;
            if (!ids.Add(link.Id)) throw new BenchException($"Duplicate crossing id {link.Id} at {tile.Coord}.");
            if (!map.LinkJoined(link)) { unjoined++; continue; }
            if (link.Kind == LinkKind.Drop) drops++;
            else if (link.To.Y > link.From.Y + settings.AgentClimb) up++;
            else across++;
            picture.Crossing(link);
        }
        picture.Save(output);
        Console.WriteLine($"{zone.Territory} {zone.Name}: {up} jumps up (green), {across} jumps across (yellow), "
            + $"{drops} drops (pink). {unjoined} candidates have no joined landing or take-off.");
        Console.WriteLine($"{build.Tiles.Count} tiles built in {build.Wall.TotalSeconds:0.0}s. Map: {Path.GetFullPath(output)}");
        if (args.Contains("--require-all-kinds") && (up == 0 || across == 0 || drops == 0))
            throw new BenchException("Expected at least one joined jump up, jump across and drop in this zone.");
        return 0;
    }
}
