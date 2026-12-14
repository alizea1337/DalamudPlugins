using System.Numerics;
using System.Text.Json;

namespace NavLab;

/// <summary>Checks the shipped vendor table against the layout files: which vendors stand nowhere outside a festival, and their heights.</summary>
public sealed class VendorsCommand : ICommand
{
    public string Name => "vendors";

    public string Help => "vendors <vendors.json> [--write <out.json>]\n"
        + "For every vendor in the table, its placement in its zone's layout files (festival layers apart) nearest the table's\n"
        + "X/Z: the height there and how far across it lies from the table's spot. Vendors placed nowhere in their zone are listed\n"
        + "apart (festival vendors, or a zone the table got wrong). --write saves the table without the vendors that stand only in\n"
        + "festival layers (they aren't there outside their festival, so a trip to one finds nobody).";

    public int Run(string[] args, Bench bench)
    {
        if (args.Length < 1) throw new BenchException(Help);
        using var doc = JsonDocument.Parse(File.ReadAllText(args[0]));
        var table = doc.RootElement.GetProperty("vendors").EnumerateObject()
            .Select(p => (Id: uint.Parse(p.Name), Zone: (uint)p.Value[0].GetSingle(), Xz: new Vector2(p.Value[1].GetSingle(), p.Value[2].GetSingle())))
            .ToList();
        var prefabs = new Dictionary<string, List<LayoutLayer>?>(StringComparer.Ordinal);
        var missing = new List<string>();
        var festivalOnly = new HashSet<uint>();
        var far = 0;
        foreach (var zone in table.GroupBy(v => v.Zone).OrderBy(g => g.Key))
        {
            List<PlacedMarker> markers;
            try { markers = ZoneMarkers.Load(bench.Game, zone.Key, prefabs, festivals: true).All.Where(m => m.Type == LayoutReader.EventNpc).ToList(); }
            catch (Exception e) { Console.WriteLine($"zone {zone.Key}: layout not read ({e.GetType().Name})"); continue; }
            foreach (var v in zone)
            {
                var festival = markers.Where(m => m.BaseId == v.Id && m.Festival != 0).Select(m => m.Festival).Distinct().ToList();
                var placed = markers.Where(m => m.BaseId == v.Id && m.Festival == 0).OrderBy(m => Vector2.Distance(new(m.At.X, m.At.Z), v.Xz)).Select(m => (PlacedMarker?)m).FirstOrDefault();
                if (placed is not { } at)
                {
                    if (festival.Count > 0) festivalOnly.Add(v.Id);
                    missing.Add(festival.Count > 0 ? $"{v.Id} (zone {v.Zone}, festival {string.Join('/', festival)})" : $"{v.Id} (zone {v.Zone}, not placed)");
                    continue;
                }
                var across = Vector2.Distance(new(at.At.X, at.At.Z), v.Xz);
                if (across > 5) far++;
                Console.WriteLine($"{v.Id} zone {v.Zone}: y {at.At.Y:0.0}, {across:0.0} across from the table{(across > 5 ? " [far]" : "")}");
            }
        }
        Console.WriteLine($"{table.Count} vendors, {missing.Count} placed nowhere in their zone, {far} more than 5 across from the table");
        Console.WriteLine("placed nowhere: " + string.Join(", ", missing));
        if (args.Length >= 3 && args[1] == "--write") Write(doc.RootElement, festivalOnly, args[2]);
        return 0;
    }

    private static void Write(JsonElement root, HashSet<uint> festivalOnly, string path)
    {
        var kept = new Dictionary<string, JsonElement>();
        foreach (var p in root.GetProperty("vendors").EnumerateObject())
            if (!festivalOnly.Contains(uint.Parse(p.Name))) kept[p.Name] = p.Value.Clone();
        var output = new
        {
            source = root.GetProperty("source").GetString(),
            generated = root.GetProperty("generated").GetString(),
            vendors = kept,
        };
        File.WriteAllText(path, JsonSerializer.Serialize(output));
        Console.WriteLine($"{kept.Count} vendors written to {path} ({festivalOnly.Count} festival vendors left out)");
    }
}
