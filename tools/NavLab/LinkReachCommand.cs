using System.Globalization;
using System.Numerics;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Nav.Move;

namespace NavLab;

/// <summary>Reach with the zone's links taken as the plugin takes them: what the link layer adds to reach on foot.</summary>
public sealed class LinkReachCommand : ICommand
{
    public string Name => "linkreach";

    public string Help => "linkreach <territory|list|all> [--tile N] [--threads N] [stage options]\n"
        + "Reach as reach finds it, then every place it doesn't reach on foot from an aetheryte (but has ground) is planned\n"
        + "again as the plugin plans a trip on the ground: walks on the whole zone's map strung with the zone's own links from\n"
        + "the shipped links.json (lifts, ferries, transporters, interiors when the place is inside, elevators, the town's and\n"
        + "district's aethernets, the cosmoliners), from the nearest aetheryte, then the next two. Every link counts as usable\n"
        + "(quests done, shards attuned, Cosmic stages reached). Prints reach before and after by zone and the places the\n"
        + "links reach, by the class reach gave them.";

    public int Run(string[] args, Bench bench)
    {
        GroundBench.Pin(args);
        if (args.Length == 0) throw new BenchException(Help.Split('\n')[0]);
        LinkTable table;
        using (var file = File.OpenRead(Path.Combine(GroundBench.Resources(), "links.json"))) table = LinkTable.Read(file);
        var threads = GroundBench.Threads(args);
        int all = 0, before = 0, after = 0, searches = 0;
        var gained = new Dictionary<string, int>();
        var still = new Dictionary<string, int>();
        var lines = new List<string>();
        Console.WriteLine("zone\twith height\treached on foot\twith links\tlinks in the zone");
        foreach (var zone in GroundBench.Zones(bench, args[0]))
        {
            var targets = GroundBench.Targets(bench, zone.Territory);
            if (targets.Count == 0) continue;
            var scene = GroundBench.Load(bench, zone, args);
            var build = GroundBench.BuildZone(scene, GroundBench.Settings(args), threads);
            using var map = build.Map;
            var stops = zone.Use == 60 ? GroundBench.Cosmoliners(bench, zone.Territory) : null;
            var result = Reach.Of(map, scene, targets, stops);
            var links = ZoneLinks.Of(table, zone.Territory);
            var starts = Reach.Starts(map, scene, targets).Select(a => a.At).ToList();
            var walks = new MapWalks(map);
            int zoneAll = 0, zoneBefore = 0, zoneAfter = 0;
            foreach (var r in result)
            {
                if (!r.Target.HasHeight || r.Kind == Reach.Class.Broken) continue;
                zoneAll++;
                if (r.Kind is Reach.Class.Reached or Reach.Class.OtherAetheryte)
                {
                    zoneBefore++;
                    zoneAfter++;
                    continue;
                }
                var name = Reach.Name(r.Kind);
                if (r.Ground is not { } ground || links.Count == 0 || starts.Count == 0)
                {
                    still[name] = still.GetValueOrDefault(name) + 1;
                    continue;
                }
                LinkRoute? route = null;
                foreach (var from in starts.OrderBy(a => Vector2.Distance(new Vector2(a.X, a.Z), new Vector2(ground.X, ground.Z))).Take(3))
                {
                    var plan = LinkPlanner.Plan(walks, from, ground, 1f, links, CancellationToken.None).GetAwaiter().GetResult();
                    searches += plan.WalksAsked;
                    if (plan.Route is { Links.Count: > 0 } found)
                    {
                        route = found;
                        break;
                    }
                }
                if (route == null)
                {
                    still[name] = still.GetValueOrDefault(name) + 1;
                    continue;
                }
                zoneAfter++;
                gained[name] = gained.GetValueOrDefault(name) + 1;
                lines.Add($"{zone.Territory} {zone.Name}\t{r.Target}\twas {name}\t{string.Join(", then ", route.Links.Select(l => $"{LinkTable.Name(l.Kind)} {(l.Warp != 0 ? l.Warp : l.Stop)}"))}");
            }
            all += zoneAll;
            before += zoneBefore;
            after += zoneAfter;
            Console.WriteLine($"{zone.Territory} {zone.Name}\t{zoneAll}\t{Percent(zoneBefore, zoneAll)}\t{Percent(zoneAfter, zoneAll)}\t{links.Count}");
        }
        Console.WriteLine($"all\t{all}\t{Percent(before, all)}\t{Percent(after, all)}\t");
        Console.WriteLine();
        Console.WriteLine($"reached over links, by reach's class: {string.Join(", ", gained.OrderByDescending(g => g.Value).Select(g => $"{g.Key} {g.Value}"))}");
        Console.WriteLine($"still not reached, by class: {string.Join(", ", still.OrderByDescending(g => g.Value).Select(g => $"{g.Key} {g.Value}"))}");
        Console.WriteLine($"ground searches for the links: {searches}");
        Console.WriteLine();
        foreach (var l in lines) Console.WriteLine("  " + l);
        return 0;
    }

    private static string Percent(int part, int whole) => whole == 0 ? "-" : string.Create(CultureInfo.InvariantCulture, $"{part * 100.0 / whole:0.0}%");

    /// <summary>Walks on the whole zone built, judged by the plugin's own rule (<see cref="TripPlanner.WalkGetsThere"/>).</summary>
    private sealed class MapWalks(GroundMap map) : ILinkWalks
    {
        public Task<LinkWalkAnswer> Walk(Vector3 from, Vector3 to, float range, CancellationToken cancel)
        {
            var path = map.FindPath(from, to);
            var gets = TripPlanner.WalkGetsThere(path, to, range);
            return Task.FromResult(new LinkWalkAnswer(gets ? new LinkWalk(path.Corners.Count >= 2 ? path.Corners : new[] { from, from }, path.Length) : null, false));
        }

        /// <summary>As the plugin's planner: a holder on no ground (a town's crystal on its base) is walked to the map's stand-ins round it.</summary>
        public async Task<LinkWalkAnswer> WalkToHolder(Vector3 from, Vector3 holder, float range, float standInReach, CancellationToken cancel)
        {
            var plain = await Walk(from, holder, range, cancel);
            if (plain.Way != null || standInReach <= TripPlanner.GoalSnapAcross) return plain;
            var spots = map.NearestJoined(holder, TripPlanner.GoalSnapAcross, TripPlanner.GoalSnapRise, from, noPockets: true) is { } beside
                ? new[] { beside }
                : map.StandIns(holder, standInReach, TripPlanner.GoalSnapRise, from, holder, 3);
            foreach (var at in spots)
            {
                var walk = await Walk(from, at, 0.5f, cancel);
                if (walk.Way != null) return walk;
            }
            var path = map.FindPath(from, holder);
            if (path is { End: PathEnd.Unreachable, Corners.Count: >= 2 } && path.CanTraverseLinks()
                && TripPlanner.GetsThere(path.Corners[^1], holder, standInReach, TripPlanner.GoalSnapRise))
                return new LinkWalkAnswer(new LinkWalk(path.Corners, path.Length), false);
            return plain;
        }
    }
}
