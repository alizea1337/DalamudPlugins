namespace NavLab;

/// <summary>Where the layout files place an NPC: every zone, or the ones named.</summary>
public sealed class NpcCommand : ICommand
{
    public string Name => "npc";

    public string Help => "npc <ENpc id> [territory ...]\n"
        + "Every placement of the NPC in the zones' layout files (prefabs walked into, festival layers left out): territory,\n"
        + "position, the layer, and whether the layer is shown for the territory's own variant. Without territories every\n"
        + "walkable zone is searched (slow). For checking a vendor or NPC position a table got from elsewhere.";

    public int Run(string[] args, Bench bench)
    {
        if (args.Length < 1 || !uint.TryParse(args[0], out var id)) throw new BenchException(Help);
        var zones = args.Length > 1 ? args.Skip(1).Select(a => uint.Parse(a)).ToList() : bench.Zones().Select(z => z.Territory).ToList();
        var prefabs = new Dictionary<string, List<LayoutLayer>?>(StringComparer.Ordinal);
        var found = 0;
        foreach (var territory in zones)
            foreach (var m in ZoneMarkers.Load(bench.Game, territory, prefabs).All)
            {
                if (m.Type != LayoutReader.EventNpc || m.BaseId != id) continue;
                found++;
                Console.WriteLine($"{territory,5}  {m.At.X:0.0} {m.At.Y:0.0} {m.At.Z:0.0}  {(m.Shown ? "shown" : "other variant")}{(m.Nested ? ", in a prefab" : "")}  layer {m.Layer}");
            }
        Console.WriteLine(found == 0 ? $"NPC {id} isn't placed in the zones searched." : $"{found} placement(s).");
        return 0;
    }
}
