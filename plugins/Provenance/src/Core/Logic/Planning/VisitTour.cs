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
    private sealed record Group(bool Local, int[] Indices, TourArrival Entry,
        Task<IReadOnlyList<float?>?>?[] Columns);

    private static readonly TourResult Pending = new([], []);
    private readonly List<Group> groups = [];
    private readonly CancellationTokenSource stop = new();
    private readonly DateTime deadline;
    private readonly bool keepPriority;
    private readonly uint territory;
    private readonly Vector3 start;
    private readonly Vector3[] points;

    public bool StartsAt(uint zone, Vector3 position)
        => territory == zone && Vector3.DistanceSquared(position, start) <= 4f;

    public VisitTour(IReadOnlyList<TourStop> stops, uint here, Vector3 player, DateTime now,
        Func<uint, TourArrival> entry,
        Func<TourStop, IReadOnlyList<Vector3>, CancellationToken, Task<IReadOnlyList<float?>?>?> estimate, bool keepPriority = false)
    {
        territory = here;
        start = player;
        points = stops.Select(s => s.At).ToArray();
        this.keepPriority = keepPriority;
        var budget = TimeSpan.FromSeconds(2);
        deadline = now + budget;
        stop.CancelAfter(budget);
        foreach (var zone in Enumerable.Range(0, stops.Count).GroupBy(i => stops[i].Zone))
        {
            var indices = zone.ToArray();
            var local = zone.Key == here;
            var arrival = entry(zone.Key);
            var columns = new Task<IReadOnlyList<float?>?>?[indices.Length];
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
                columns[j] = flat
                    ? Task.FromResult<IReadOnlyList<float?>?>(from.Select(origin => (float?)TravelTimes.Straight(
                        TravelTimes.Across(origin, stops[goal].At), arrival.Times ?? TripTimeModel.Starting, arrival.MayFly, arrival.MayMount)).ToArray())
                    : estimate(stops[goal], from, stop.Token);
            }
        }
    }

    public bool TryFinish(DateTime now, out TourResult result)
    {
        result = Pending;
        if (now < deadline && !stop.IsCancellationRequested && groups.Any(g => g.Columns.Any(t => t is { IsCompleted: false })))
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

    private (bool Local, float Seconds, int[] Order) Visit(Group group, List<int> blocked)
    {
        var n = group.Indices.Length;
        var seconds = new float[n + 1, n];
        var starts = group.Entry.Crystals.Count + (group.Local ? 1 : 0);
        var possible = new bool[n];
        var complete = true;
        for (var j = 0; j < n; j++)
        {
            if (group.Columns[j] is not { IsCompletedSuccessfully: true, Result: { } values }
                || values.Count != starts + n - 1 || values.Any(t => t is not >= 0))
            {
                possible[j] = true; // An unanswered route cannot rule out this stop.
                complete = false;
                continue;
            }
            possible[j] = values.Take(starts).Any(t => t != float.PositiveInfinity);
            seconds[0, j] = group.Local ? WithinZone(start, values[0]!.Value) : Arrival(group.Entry, values);
            var k = starts;
            for (var i = 0; i < n; i++)
                if (i != j) seconds[i + 1, j] = WithinZone(points[group.Indices[i]], values[k++]!.Value);

            float WithinZone(Vector3 from, float direct)
            {
                var entry = group.Entry;
                if (entry.Crystals.Count == 0 || entry.Times is not { } times
                    || direct < times.InZoneTeleportSeconds + TeleportChoice.InZoneSaving) return direct;
                // Replay the trip's shortcut choice with this column's answers. No new map search.
                var ask = TeleportAsk.InThisZone(entry.Crystals, from, points[group.Indices[j]], times, entry.MayFly, entry.Spendable,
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
        if (!complete || NodeTour.ByTime(seconds) is not { } order)
            return (group.Local, float.PositiveInfinity, group.Indices.OrderBy(blocked.Contains).ToArray());
        var total = seconds[0, order[0]];
        for (var i = 1; i < n; i++) total += seconds[order[i - 1] + 1, order[i]];
        return (group.Local, total, order.Select(i => group.Indices[i]).ToArray());
    }

    private static float Arrival(TourArrival entry, IReadOnlyList<float?> costs)
    {
        var times = new Dictionary<TeleportOption, float>();
        for (var i = 0; i < entry.Crystals.Count; i++) times[entry.Crystals[i]] = costs[i]!.Value;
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
