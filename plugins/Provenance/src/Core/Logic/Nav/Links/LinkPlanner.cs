using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;

namespace Provenance.Core.Logic.Nav.Links;

/// <summary>A walk on the ground map, as the search above the map uses it: its corners and its length in yalms.</summary>
public sealed record LinkWalk(IReadOnlyList<Vector3> Points, float Length);

/// <summary>A walk, or none (<see cref="Way"/> null), and whether that is only for now (the map round there is still being built).</summary>
public readonly record struct LinkWalkAnswer(LinkWalk? Way, bool Passing);

/// <summary>The walks the search asks for: the ground map's paths, judged as getting there or not.</summary>
public interface ILinkWalks
{
    /// <summary>A walk from <paramref name="from"/> that ends within <paramref name="range"/> of <paramref name="to"/> (or right beside it), or none.</summary>
    Task<LinkWalkAnswer> Walk(Vector3 from, Vector3 to, float range, CancellationToken cancel);
}

/// <summary>A way through a zone: walk, link, walk … walk (one walk more than links; a walk may be nothing at all).</summary>
/// <param name="Cost">In yalms: the walks' lengths and the links' times at running speed.</param>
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

    private const int Goal = -1;

    /// <summary>One thing the search may do from a node: walk to the goal, or walk to a spot and take its links.</summary>
    private sealed record Step(int Node, int Spot, float Cost, bool Real, LinkWalk? Way, int Link);

    /// <param name="links">The links usable now (the caller leaves out those that failed this session or whose conditions don't hold).</param>
    /// <param name="direct">The walk from start to goal, when the caller has it already (it isn't asked again).</param>
    public static async Task<LinkRoutePlan> Plan(ILinkWalks walks, Vector3 from, Vector3 to, float range, IReadOnlyList<NavLink> links, CancellationToken cancel,
        LinkWalkAnswer? direct = null)
    {
        // The spots links are taken at: one per holder and place.
        var spots = new List<(Vector3 At, List<int> Links)>();
        var spotOf = new Dictionary<(LinkHolder, Vector3), int>();
        for (var i = 0; i < links.Count; i++)
        {
            var key = (links[i].Holder, links[i].From);
            if (!spotOf.TryGetValue(key, out var s))
            {
                s = spots.Count;
                spotOf[key] = s;
                spots.Add((links[i].From, new List<int>()));
            }
            spots[s].Links.Add(i);
        }

        // Nodes: 0 the start, 1 + i where link i lands.
        var nodes = links.Count + 1;
        var settled = new bool[nodes];
        var cost = new float[nodes];
        var came = new (int Node, int Link, LinkWalk Way)[nodes];
        Vector3 At(int node) => node == 0 ? from : links[node - 1].To;

        var queue = new PriorityQueue<Step, (float, long)>();
        long order = 0;
        void Push(Step s) => queue.Enqueue(s, (s.Cost, order++));
        var asked = 0;
        var passing = false;

        // From a network's stop, on along the same network is never worth it (it goes to any stop at once).
        bool May(int node, int l)
            => !settled[l + 1] && (node == 0 || links[node - 1].Warp != 0 || links[l].Warp != 0 || links[l].Kind != links[node - 1].Kind);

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
                    if (May(node, l)) cheapest = MathF.Min(cheapest, links[l].Cost);
                if (cheapest == float.MaxValue) continue;
                Push(new Step(node, s, cost[node] + MathF.Max(0, Vector3.Distance(here, spots[s].At) - HolderReach) + cheapest, false, null, -1));
            }
        }

        cost[0] = 0;
        Expand(0);
        while (queue.TryDequeue(out var step, out _))
        {
            cancel.ThrowIfCancellationRequested();
            if (!step.Real)
            {
                // A bound: ask for the real walk (once for all of a spot's links).
                LinkWalkAnswer answer;
                var target = step.Spot == Goal ? to : spots[step.Spot].At;
                if (step.Node == 0 && step.Spot == Goal && direct is { } known) answer = known;
                else
                {
                    if (asked >= MostWalks) continue;
                    asked++;
                    answer = await walks.Walk(At(step.Node), target, step.Spot == Goal ? range : HolderReach, cancel).ConfigureAwait(false);
                }
                passing |= answer.Passing;
                if (answer.Way is not { } way) continue;
                var walked = cost[step.Node] + way.Length;
                if (step.Spot == Goal) Push(new Step(step.Node, Goal, walked, true, way, -1));
                else
                    foreach (var l in spots[step.Spot].Links)
                        if (May(step.Node, l)) Push(new Step(step.Node, step.Spot, walked + links[l].Cost, true, way, l));
                continue;
            }

            if (step.Spot == Goal) return new LinkRoutePlan(Route(step, came, links), false, asked);
            var landing = step.Link + 1;
            if (settled[landing]) continue;
            cost[landing] = step.Cost;
            came[landing] = (step.Node, step.Link, step.Way!);
            Expand(landing);
        }
        return new LinkRoutePlan(null, passing, asked);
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
