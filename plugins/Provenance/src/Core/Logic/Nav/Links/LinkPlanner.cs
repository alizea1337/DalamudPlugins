using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Logic.Nav.Ground;

namespace Provenance.Core.Logic.Nav.Links;

/// <summary>A walked leg connecting two parts of a trip. Its physical length decides whether the character mounts.</summary>
public sealed record LinkWalk(IReadOnlyList<Vector3> Points, float Length)
{
    /// <summary>The physical distance plus the map corrections and learned failures on the route.</summary>
    public float RoutingCost { get; init; } = Length;
    public bool CrossesRepeatedSpot { get; init; }
    public IReadOnlyList<GroundCrossing> Crossings { get; init; } = Array.Empty<GroundCrossing>();
}

/// <summary>A walk, or none (<see cref="Way"/> null), and whether that is only for now (the map round there is still being built).</summary>
public readonly record struct LinkWalkAnswer(LinkWalk? Way, bool Passing);

/// <summary>The walks the search asks for: the ground map's paths, judged as getting there or not.</summary>
public interface ILinkWalks
{
    /// <summary>A walk from <paramref name="from"/> that ends within <paramref name="range"/> of <paramref name="to"/> (or right beside it), or none.</summary>
    Task<LinkWalkAnswer> Walk(Vector3 from, Vector3 to, float range, CancellationToken cancel);

    /// <summary>
    /// A walk to a link's holder: as <see cref="Walk"/>, and for a holder that stands on no ground of its own (a town's crystal on
    /// its wide base) one that ends on ground within <paramref name="standInReach"/> of it across instead; 0: no such walk.
    /// </summary>
    Task<LinkWalkAnswer> WalkToHolder(Vector3 from, NavLink link, float range, float standInReach, CancellationToken cancel)
        => Walk(from, link.From, range, cancel);
}

/// <summary>A way through a zone: walk, link, walk … walk (one walk more than links; a walk may be nothing at all).</summary>
/// <param name="Cost">In yalms: the walks' routing costs and the links' times at running speed.</param>
public sealed record LinkRoute(IReadOnlyList<LinkWalk> Walks, IReadOnlyList<NavLink> Links, float Cost);

/// <summary>The search's answer: the cheapest way, or none (<see cref="Passing"/>: a walk it needed was still being built).</summary>
public sealed record LinkRoutePlan(LinkRoute? Route, bool Passing, int WalksAsked);

/// <summary>
/// The search above the ground map: the cheapest way from a start to a goal, walking and taking the zone's links (lifts,
/// ferries, transporters, shards, cosmoliners, a ward's other half), each link costed by the time it takes, never its
/// gil. A link into a building (<see cref="NavLink.GoalInside"/>) is only ever the last one, so a building is entered
/// when the goal is inside and never as a shortcut through it.
/// </summary>
/// <remarks>
/// Dijkstra over the start and the links' landings, with each walk worked out only when the search reaches it: a walk
/// first counts as its straight length (it is never shorter), and its real length is asked for only when that bound
/// comes up cheapest. All links left from the same spot share one walk (a town's shard leads to every other). A zone's
/// few dozen links so ask for a handful of ground searches, at most <see cref="MostWalks"/>.
/// </remarks>
public static class LinkPlanner
{
    /// <summary>No more ground searches than this for one way.</summary>
    public const int MostWalks = 40;
    /// <summary>A walk to a link's holder ends this near it (an NPC behind a counter, a shard on its plinth).</summary>
    public const float HolderReach = 3f;
    /// <summary>
    /// A walk to an aetheryte holder that stands on no ground (a town's main crystal: its base keeps the plaza's ground about 4.5
    /// yalms off, 8.2 in Solution Nine) may end on ground this far from it across instead, and up to 5 yalms below or above. The
    /// game takes a town's aetheryte from about 11 yalms (research, nav-stage4 links.md); a starting value, to be checked in game.
    /// </summary>
    public const float CrystalReach = 9f;

    private const int Goal = -1;

    /// <summary>One thing the search may do from a node: walk to the goal, or walk to a spot and take its links.</summary>
    private sealed record Step(int Node, int Spot, float Cost, bool Real, LinkWalk? Way, int Link);

    /// <param name="links">The links usable now (the caller leaves out those that failed this session or whose conditions don't hold).</param>
    /// <param name="direct">The walk from start to goal, when the caller has it already (it isn't asked again).</param>
    /// <param name="ceiling">
    /// A way dearer than this (in yalms, as <see cref="LinkRoute.Cost"/>) is of no use to the caller: the search stops once
    /// nothing cheaper is left, so a short walk with a town's shards near it asks the ground for next to nothing.
    /// </param>
    /// <param name="cost">
    /// What taking each link costs, in yalms on foot (the times measured on this PC, so the search and the plan's estimate
    /// agree); null: <see cref="NavLink.Cost"/>, from the starting times.
    /// </param>
    public static async Task<LinkRoutePlan> Plan(ILinkWalks walks, Vector3 from, Vector3 to, float range, IReadOnlyList<NavLink> links, CancellationToken cancel,
        LinkWalkAnswer? direct = null, float ceiling = float.PositiveInfinity, Func<NavLink, float>? cost = null)
    {
        var queries = new WalkQueries(walks, direct);
        var costs = new float[links.Count];
        for (var i = 0; i < links.Count; i++) costs[i] = cost?.Invoke(links[i]) ?? links[i].Cost;
        var soft = await Search(queries, from, to, range, links, costs, cancel, avoidRepeated: false, ceiling).ConfigureAwait(false);
        if (soft.Route == null || !soft.Route.Walks.Any(w => w.CrossesRepeatedSpot)) return soft;
        // Another transport can bypass a failure that the ground on its own could not go round.
        // Keep the original reachable way when every alternative needs such a walk.
        var clear = await Search(queries, from, to, range, links, costs, cancel, avoidRepeated: true, ceiling).ConfigureAwait(false);
        return clear.Route != null ? clear : soft with { WalksAsked = queries.Count };
    }

    /// <summary>Both searches share the same ground path answers and the same limit on work.</summary>
    private sealed class WalkQueries(ILinkWalks maps, LinkWalkAnswer? direct)
    {
        private readonly Dictionary<(int Node, int Spot), LinkWalkAnswer> answers = new();
        public int Count => answers.Count;

        public async Task<LinkWalkAnswer> Ask(int node, int spot, Vector3 from, Vector3 to, float range, NavLink? boarding, float standInReach, CancellationToken cancel)
        {
            if (node == 0 && spot == Goal && direct is { } known) return known;
            if (answers.TryGetValue((node, spot), out var previous)) return previous;
            if (answers.Count >= MostWalks) return default;
            var way = boarding == null
                ? await maps.Walk(from, to, range, cancel).ConfigureAwait(false)
                : await maps.WalkToHolder(from, boarding, HolderReach, standInReach, cancel).ConfigureAwait(false);
            answers.Add((node, spot), way);
            return way;
        }
    }

    private static async Task<LinkRoutePlan> Search(WalkQueries walks, Vector3 from, Vector3 to, float range, IReadOnlyList<NavLink> links,
        float[] costs, CancellationToken cancel, bool avoidRepeated, float ceiling)
    {
        // Share an approach only when the holder, place and boarding rule agree.
        var spots = new List<(Vector3 At, List<int> Links)>();
        var spotOf = new Dictionary<(LinkHolder, Vector3, bool IsLift), int>();
        for (var i = 0; i < links.Count; i++)
        {
            var key = (links[i].Holder, links[i].From, links[i].IsLift);
            if (!spotOf.TryGetValue(key, out var s))
            {
                s = spots.Count;
                spotOf[key] = s;
                spots.Add((links[i].From, new List<int>()));
            }
            spots[s].Links.Add(i);
        }

        // How far from each spot its walk may end: a town's crystal on its base further than a shard or an NPC.
        var standIn = spots.Select(s => links[s.Links[0]].Holder.Type == LinkTrigger.Aetheryte ? CrystalReach : 0f).ToArray();
        float Reach(int s) => MathF.Max(HolderReach, standIn[s]);

        // Nodes: 0 the start, 1 + i where link i lands.
        var nodes = links.Count + 1;
        var settled = new bool[nodes];
        var cost = new float[nodes];
        var came = new (int Node, int Link, LinkWalk Way)[nodes];
        Vector3 At(int node) => node == 0 ? from : links[node - 1].To;

        var queue = new PriorityQueue<Step, (float, long)>();
        long order = 0;
        void Push(Step s) => queue.Enqueue(s, (s.Cost, order++));
        var passing = false;

        // From a network's stop, on along the same network is never worth it (it goes to any stop at once).
        // Stop zero denotes a warp or a floor pad. Both can require another ride of the same kind.
        bool May(int node, int l)
            => !settled[l + 1] && (node == 0 || links[node - 1].Stop == 0 || links[l].Stop == 0 || links[l].Kind != links[node - 1].Kind);

        void Expand(int node)
        {
            settled[node] = true;
            var here = At(node);
            Push(new Step(node, Goal, cost[node] + MathF.Max(0, Vector3.Distance(here, to) - range), false, null, -1));
            // Into a building: only on to the goal from there.
            if (node > 0 && links[node - 1].GoalInside) return;
            for (var s = 0; s < spots.Count; s++)
            {
                var cheapest = float.MaxValue;
                foreach (var l in spots[s].Links)
                    if (May(node, l)) cheapest = MathF.Min(cheapest, costs[l]);
                if (cheapest == float.MaxValue) continue;
                Push(new Step(node, s, cost[node] + MathF.Max(0, Vector3.Distance(here, spots[s].At) - Reach(s)) + cheapest, false, null, -1));
            }
        }

        cost[0] = 0;
        Expand(0);
        while (queue.TryDequeue(out var step, out _))
        {
            cancel.ThrowIfCancellationRequested();
            // Steps come cheapest first (a bound is never more than the real cost): nothing left is under the ceiling.
            if (step.Cost > ceiling) break;
            if (!step.Real)
            {
                // A bound: ask for the real walk (once for all of a spot's links).
                var boarding = step.Spot == Goal ? null : links[spots[step.Spot].Links[0]];
                var answer = await walks.Ask(step.Node, step.Spot, At(step.Node), to, range, boarding,
                    step.Spot == Goal ? 0f : standIn[step.Spot], cancel).ConfigureAwait(false);
                passing |= answer.Passing;
                if (answer.Way is not { } way) continue;
                if (avoidRepeated && way.CrossesRepeatedSpot) continue;
                var walked = cost[step.Node] + way.RoutingCost;
                if (step.Spot == Goal) Push(new Step(step.Node, Goal, walked, true, way, -1));
                else
                    foreach (var l in spots[step.Spot].Links)
                        if (May(step.Node, l)) Push(new Step(step.Node, step.Spot, walked + costs[l], true, way, l));
                continue;
            }

            if (step.Spot == Goal) return new LinkRoutePlan(Route(step, came, links), false, walks.Count);
            var landing = step.Link + 1;
            if (settled[landing]) continue;
            cost[landing] = step.Cost;
            came[landing] = (step.Node, step.Link, step.Way!);
            Expand(landing);
        }
        return new LinkRoutePlan(null, passing, walks.Count);
    }

    private static LinkRoute Route(Step end, (int Node, int Link, LinkWalk Way)[] came, IReadOnlyList<NavLink> links)
    {
        var walks = new List<LinkWalk> { end.Way! };
        var taken = new List<NavLink>();
        for (var node = end.Node; node != 0; node = came[node].Node)
        {
            taken.Add(links[came[node].Link]);
            walks.Add(came[node].Way);
        }
        walks.Reverse();
        taken.Reverse();
        return new LinkRoute(walks, taken, end.Cost);
    }
}
