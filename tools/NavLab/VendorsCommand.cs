using System.Numerics;
using System.Text.Json;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Nav.Maps;
using Provenance.Core.Logic.Nav.Move;

namespace NavLab;

/// <summary>
/// Checks the shipped vendor table against the layout files: which vendors stand nowhere outside a festival, and their heights. Writes the
/// height into the table where a trip needs it.
/// </summary>
public sealed class VendorsCommand : ICommand
{
    public string Name => "vendors";

    public string Help => "vendors <vendors.json> [--write <out.json> [--threads N]]\n"
        + "For every vendor in the table, its placement in its zone's layout files (festival layers apart) nearest the table's\n"
        + "X/Z: the height there and how far across it lies from the table's spot. Vendors placed nowhere in their zone are listed\n"
        + "apart (festival vendors, or a zone the table got wrong). --write saves the table without the vendors that stand only in\n"
        + "festival layers (they aren't there outside their festival, so a trip to one finds nobody), and with a height as the fourth\n"
        + "value of the vendors a trip would aim at another floor for without it: every zone's ground map is built (about half an hour), and the\n"
        + "plugin's own floor search is asked from the zone's aetherytes, shards, gathering spots, NPCs, objects and the spots\n"
        + "warps land on, with the height and without.\n"
        + "A height is written only where it puts the trip on the vendor's floor from one of them and further off it from none.\n"
        + "A zone that gives no answer (its layout can't be read, or its map doesn't finish) keeps the heights the table had: it is\n"
        + "named at the end and the exit code is 1.";

    /// <summary>A floor further above or below the vendor than this isn't the one it stands on.</summary>
    private const float OtherFloor = 5;

    /// <summary>The table's spot and the layout's must agree this well across for the layout's height to be the vendor's.</summary>
    private const float SameSpot = 1;

    /// <summary>One start in each block of this size.</summary>
    private const float StartsApart = 5;

    /// <summary>How far over a start a flight sets off from.</summary>
    private const float InTheAir = 30;

    public int Run(string[] args, Bench bench)
    {
        if (args.Length < 1) throw new BenchException(Help);
        using var doc = JsonDocument.Parse(File.ReadAllText(args[0]));
        var table = doc.RootElement.GetProperty("vendors").EnumerateObject()
            .Select(p => (Id: uint.Parse(p.Name), Zone: (uint)p.Value[0].GetSingle(), Xz: new Vector2(p.Value[1].GetSingle(), p.Value[2].GetSingle()),
                Height: p.Value.GetArrayLength() > 3 ? p.Value[3].GetSingle() : (float?)null))
            .ToList();
        var prefabs = new Dictionary<string, List<LayoutLayer>?>(StringComparer.Ordinal);
        var missing = new List<string>();
        var festivalOnly = new HashSet<uint>();
        var standing = new Dictionary<uint, Vector3>();
        var places = new Dictionary<uint, List<Vector3>>();
        var unanswered = new SortedSet<uint>();
        var far = 0;
        foreach (var zone in table.GroupBy(v => v.Zone).OrderBy(g => g.Key))
        {
            List<PlacedMarker> all;
            try { all = ZoneMarkers.Load(bench.Game, zone.Key, prefabs, festivals: true).All; }
            catch (Exception e)
            {
                Console.WriteLine($"zone {zone.Key}: layout not read ({e.GetType().Name})");
                unanswered.Add(zone.Key);
                continue;
            }
            var markers = all.Where(m => m.Type == LayoutReader.EventNpc).ToList();
            if (markers.Count == 0)
            {
                Console.WriteLine($"zone {zone.Key}: no NPC found in its layout");
                unanswered.Add(zone.Key);
            }
            places[zone.Key] = all.Where(m => m.Shown && m.Festival == 0 && m.Type is (LayoutReader.EventNpc or LayoutReader.EventObject or LayoutReader.PopRange)).Select(m => m.At).ToList();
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
                if (across <= SameSpot) standing[v.Id] = at.At;
                Console.WriteLine($"{v.Id} zone {v.Zone}: y {at.At.Y:0.0}, {across:0.0} across from the table{(across > 5 ? " [far]" : "")}");
            }
        }
        Console.WriteLine($"{table.Count} vendors, {missing.Count} placed nowhere in their zone, {far} more than 5 across from the table");
        Console.WriteLine("placed nowhere: " + string.Join(", ", missing));
        if (args.Length < 3 || args[1] != "--write") return 0;
        using var maps = new NavMaps(new MapEnvironment
        {
            Files = path => bench.Game.FileExists(path) ? bench.Game.GetFile(path)?.Data : null,
            Fixes = NavFixTable.Read(File.ReadAllText(Path.Combine(GroundBench.Resources(), "nav-fixes.json"))),
            Plan = new WorkerPlan(GroundBench.Threads(args), ThreadPriority.BelowNormal, false),
        }) { Enabled = true };
        using var linkFile = File.OpenRead(Path.Combine(GroundBench.Resources(), "links.json"));
        var links = LinkTable.Read(linkFile);
        var heights = new Dictionary<uint, float>();
        foreach (var zone in table.Where(v => standing.ContainsKey(v.Id)).GroupBy(v => v.Zone).OrderBy(g => g.Key))
            if (!Heights(bench, maps, zone.Key, zone.Select(v => (v.Id, v.Xz, standing[v.Id])).ToList(), places[zone.Key], ZoneLinks.Of(links, zone.Key).Where(TravelTimeGrid.ForEveryone).ToList(), args, heights))
                unanswered.Add(zone.Key);
        foreach (var v in table)
            if (unanswered.Contains(v.Zone) && v.Height is { } had) heights[v.Id] = had;
        Write(doc.RootElement, festivalOnly, heights, args[2]);
        if (unanswered.Count == 0) return 0;
        Console.WriteLine($"no answer for zone {string.Join(", ", unanswered)}: the vendors there keep the heights the table had; run the command again");
        return 1;
    }

    /// <summary>
    /// Which of a zone's vendors need their height: asked from the plugin's own floor search on the map the plugin would build. False: no
    /// map to ask.
    /// </summary>
    private static bool Heights(Bench bench, NavMaps maps, uint territory, List<(uint Id, Vector2 Xz, Vector3 At)> vendors, List<Vector3> places,
        IReadOnlyList<NavLink> links, string[] args, Dictionary<uint, float> heights)
    {
        if (bench.Zone(territory) is not { } zone) { Console.WriteLine($"zone {territory}: no scene, no heights"); return false; }
        var offline = GroundBench.LoadZone(bench, zone, args);
        var layout = MapSessionCommand.Layout(bench, offline);
        maps.Enter(layout with { Flight = false }, vendors[0].At); // the floor search needs the ground only
        if (!maps.WaitSettled(TimeSpan.FromMinutes(20)) || maps.Ground is not { } ground)
        {
            Console.WriteLine($"zone {territory}: its map did not finish ({maps.Progress.Words}), no heights");
            return false;
        }
        var starts = GroundBench.Targets(bench, territory).Where(t => t.Kind is "aetheryte" or "shard" or "node" or "fishing").Select(t => GroundBench.Ground(ground, offline.Scene, t))
            .Concat(places.Select(at => ground.Nearest(at, 3, 2))).OfType<Vector3>().DistinctBy(at => Vector3.Round(at / StartsApart)).ToList();
        var ways = starts.Select(s => (From: s, Flying: false)).ToList();
        if (layout.Flight) ways.AddRange(starts.SelectMany(s => new[] { (s, true), (s with { Y = s.Y + InTheAir }, true) }));
        var before = 0;
        var after = 0;
        foreach (var (id, xz, at) in vendors)
        {
            float Off((Vector3 From, bool Flying) way, float? height)
                => NavTripMaps.ResolveFloor(maps, RouteFloor.Nearby, way.From, new Vector3(xz.X, height ?? way.From.Y, xz.Y), way.Flying, () => links, height != null).Value is { } floor ? MathF.Abs(floor.Y - at.Y) : float.MaxValue;
            var off = ways.Select(w => (Without: Off(w, null), With: Off(w, at.Y))).ToList();
            var wrong = off.Any(o => o.Without > OtherFloor);
            if (wrong) before++;
            if (off.Any(o => o.Without > OtherFloor && o.With <= OtherFloor) && !off.Any(o => o.With > OtherFloor && o.With > o.Without))
                heights[id] = MathF.Round(at.Y, 1);
            if (heights.ContainsKey(id) ? off.Any(o => o.With > OtherFloor) : wrong) after++;
            if (wrong) Console.WriteLine($"{id} zone {territory}: y {at.Y:0.0}, another floor from {off.Count(o => o.Without > OtherFloor)} of {off.Count} starts, with its height from {off.Count(o => o.With > OtherFloor)}{(heights.ContainsKey(id) ? "" : " [no height written]")}");
        }
        Console.WriteLine($"zone {territory} {zone.Name}: {vendors.Count} vendors, {starts.Count} starts; aimed at another floor from some start: {before} without heights, {after} with those written");
        return true;
    }

    private static void Write(JsonElement root, HashSet<uint> festivalOnly, Dictionary<uint, float> heights, string path)
    {
        var kept = new Dictionary<string, List<JsonElement>>();
        foreach (var p in root.GetProperty("vendors").EnumerateObject())
        {
            var id = uint.Parse(p.Name);
            if (festivalOnly.Contains(id)) continue;
            // Zone, x and z as they are; the height is this run's (or the one kept for want of an answer).
            kept[p.Name] = p.Value.EnumerateArray().Take(3).ToList();
            if (heights.TryGetValue(id, out var height)) kept[p.Name].Add(JsonSerializer.SerializeToElement(height));
        }
        var output = new
        {
            source = root.GetProperty("source").GetString(),
            generated = root.GetProperty("generated").GetString(),
            vendors = kept,
        };
        File.WriteAllText(path, JsonSerializer.Serialize(output));
        Console.WriteLine($"{kept.Count} vendors written to {path} ({festivalOnly.Count} festival vendors left out, {heights.Count} with a height)");
    }
}
