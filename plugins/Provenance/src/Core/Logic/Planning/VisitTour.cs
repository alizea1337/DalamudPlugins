using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Logic.Gathering;
using Provenance.Core.Logic.Nav.Move;
using Provenance.Core.Logic.Run;

namespace Provenance.Core.Logic.Planning;

internal readonly record struct TourStop(uint Zone, Vector3 At, float Range = 3.5f, bool KnownHeight = true);
internal sealed record TourArrival(IReadOnlyList<TeleportOption> Crystals, float CastSeconds,
    TripTimeModel? Times = null, bool MayFly = false, bool MayMount = true, long? Spendable = null, long? GilInBags = null);
internal sealed record TourResult(int[] Order, int[] Blocked);

/// <summary>Compare routes within a bounded time. Keep every destination, including stops without a mapped approach.</summary>
internal sealed class VisitTour : IDisposable
{
    private sealed record Group(bool Local, int[] Indices, TourArrival Entry, Column?[] Columns);

    // One destination, first from the player (if local), then the crystals and all other stops.
    private sealed record Column(Vector3 Goal, Vector3[] From, Task<IReadOnlyList<float?>?>? Map)
    {
        public float[] Seconds(TourArrival entry)
        {
            var answer = Map is { IsCompletedSuccessfully: true } ? Map.Result : null;
            var seconds = new float[From.Length];
            for (var i = 0; i < From.Length; i++)
            {
                // Infinity is a known dead end. Missing times are estimates, never evidence of a closed route.
                seconds[i] = answer?.Count == From.Length && answer[i] is { } time && time >= 0
                    ? time : TravelTimes.Straight(TravelTimes.Across(From[i], Goal), entry.Times ?? TripTimeModel.Starting, entry.MayFly, entry.MayMount);
            }
            return seconds;
        }
    }

    private static readonly TourResult Pending = new([], []);
    private readonly List<Group> groups = [];
    private readonly CancellationTokenSource stop = new();
    private readonly DateTime deadline;
    private readonly bool keepPriority;
    private readonly uint territory;
    private readonly Vector3 start;

    public bool StartsAt(uint zone, Vector3 position)
        => territory == zone && Vector3.DistanceSquared(position, start) <= 4f;

    public VisitTour(IReadOnlyList<TourStop> stops, uint here, Vector3 player, DateTime now,
        Func<uint, TourArrival> entry,
        Func<TourStop, IReadOnlyList<Vector3>, CancellationToken, Task<IReadOnlyList<float?>?>?> estimate, bool keepPriority = false)
    {
        territory = here;
        start = player;
        this.keepPriority = keepPriority;
        var budget = TimeSpan.FromSeconds(2);
        deadline = now + budget;
        stop.CancelAfter(budget);
        foreach (var zone in Enumerable.Range(0, stops.Count).GroupBy(i => stops[i].Zone))
        {
            var indices = zone.ToArray();
            var local = zone.Key == here;
            var arrival = entry(zone.Key);
            var columns = new Column?[indices.Length];
            groups.Add(new Group(local, indices, arrival, columns));
            // An indirect arrival (for example via Foundation) has no known start here.
            if (indices.Length > NodeTour.ExactLimit || indices.Any(i => stops[i].At == Vector3.Zero)
                || !local && arrival.Crystals.Count == 0 || arrival.Crystals.Any(c => c.At == null)) continue;
            var starts = arrival.Crystals.Select(c => c.At!.Value).ToList();
            if (local) starts.Insert(0, player);
            // A missing floor would also be an invented start for every other leg in this group.
            var flat = indices.Any(i => !stops[i].KnownHeight);
            for (var j = 0; j < indices.Length; j++)
            {
                var goal = indices[j];
                var from = starts.Concat(indices.Where(i => i != goal).Select(i => stops[i].At)).ToArray();
                columns[j] = new(stops[goal].At, from, flat ? null : estimate(stops[goal], from, stop.Token));
            }
        }
    }

    public bool TryFinish(DateTime now, out TourResult result)
    {
        result = Pending;
        if (now < deadline && !stop.IsCancellationRequested && groups.Any(g => g.Columns.Any(c => c?.Map is { IsCompleted: false })))
            return false;
        if (now >= deadline) stop.Cancel();
        var blocked = new List<int>();
        var visits = groups.Select(g => Visit(g, blocked)).ToArray()
            .OrderBy(v => !v.Local).ThenBy(v => v.Order.All(blocked.Contains)).ThenBy(v => v.Seconds);
        var order = visits.SelectMany(v => v.Order).ToArray();
        if (keepPriority) Array.Sort(order);
        result = new(order, blocked.ToArray());
        return true;
    }

    private static (bool Local, float Seconds, int[] Order) Visit(Group group, List<int> blocked)
    {
        var n = group.Indices.Length;
        if (group.Columns[0] == null) return (group.Local, float.PositiveInfinity, group.Indices);
        var seconds = new float[n + 1, n];
        var starts = group.Entry.Crystals.Count + (group.Local ? 1 : 0);
        var possible = new bool[n];
        for (var j = 0; j < n; j++)
        {
            var column = group.Columns[j]!;
            var values = column.Seconds(group.Entry);
            possible[j] = values.Take(starts).Any(t => t != float.PositiveInfinity);
            seconds[0, j] = group.Local ? WithinZone(0) : Arrival(group.Entry, values);
            var k = starts;
            for (var i = 0; i < n; i++)
                if (i != j) seconds[i + 1, j] = WithinZone(k++);

            float WithinZone(int index)
            {
                var direct = values[index];
                var entry = group.Entry;
                if (entry.Crystals.Count == 0 || entry.Times is not { } times
                    || direct < times.InZoneTeleportSeconds + TeleportChoice.InZoneSaving) return direct;
                // Replay the trip's shortcut choice with this column's answers. No new map search.
                var ask = TeleportAsk.InThisZone(entry.Crystals, column.From[index], column.Goal, times, entry.MayFly, entry.Spendable,
                    (_, _) => Task.FromResult<IReadOnlyList<float?>?>([.. values.Skip(group.Local ? 1 : 0).Take(entry.Crystals.Count), direct]),
                    null, 0, entry.MayMount);
                var pick = ask?.Tick(0);
                return pick?.Chosen is { } via ? pick.Considered.First(c => c.Option == via).Seconds ?? direct : direct;
            }
        }
        // Two stops behind the same closed gate may reach each other but have no way in.
        // Flood from the player and unlocked arrivals, allowing unknown legs as possibilities.
        var queue = new Queue<int>(Enumerable.Range(0, n).Where(j => possible[j]));
        while (queue.TryDequeue(out var from))
            for (var to = 0; to < n; to++)
                if (!possible[to] && !float.IsPositiveInfinity(seconds[from + 1, to]))
                {
                    possible[to] = true;
                    queue.Enqueue(to);
                }
        for (var j = 0; j < n; j++)
            if (!possible[j]) blocked.Add(group.Indices[j]);
        if (NodeTour.ByTime(seconds, possible) is not { } order)
            return (group.Local, float.PositiveInfinity, group.Indices.OrderBy(blocked.Contains).ToArray());
        var total = seconds[0, order[0]];
        for (var i = 1; i < order.Length; i++) total += seconds[order[i - 1] + 1, order[i]];
        var visits = order.Select(i => group.Indices[i]).Concat(group.Indices.Where(blocked.Contains));
        return (group.Local, total, visits.ToArray());
    }

    private static float Arrival(TourArrival entry, IReadOnlyList<float> costs)
    {
        var times = new Dictionary<TeleportOption, float>();
        for (var i = 0; i < entry.Crystals.Count; i++) times[entry.Crystals[i]] = costs[i];
        var pick = TeleportChoice.Choose(entry.Crystals, c => new TravelTime(times[c], TravelSource.Map), entry.CastSeconds,
            gilInBags: entry.GilInBags);
        return pick.Considered.FirstOrDefault(c => c.Option == pick.Chosen)?.Seconds ?? float.PositiveInfinity;
    }

    public void Dispose()
    {
        stop.Cancel();
        stop.Dispose();
    }
}
