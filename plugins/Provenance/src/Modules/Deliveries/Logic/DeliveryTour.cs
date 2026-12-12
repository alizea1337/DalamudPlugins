using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Logic.Gathering;
using Provenance.Core.Logic.Nav.Move;

namespace Provenance.Modules.Deliveries.Logic;

internal readonly record struct DeliveryStop(uint Zone, Vector3 At, float Range = 3.5f);
internal sealed record DeliveryEntry(IReadOnlyList<TeleportOption> Crystals, float CastSeconds);
internal sealed record DeliveryRoute(int[] Order, int[] Blocked);

/// <summary>One bounded comparison before the first hand-in. The caller supplies the original
/// visit order. Every client remains in the tour, including clients with no mapped approach.</summary>
internal sealed class DeliveryTour : IDisposable
{
    private sealed record Group(bool Local, int[] Indices, DeliveryEntry Entry,
        Task<IReadOnlyList<float?>?>?[] Columns);

    private static readonly DeliveryRoute Pending = new([], []);
    private readonly List<Group> groups = [];
    private readonly CancellationTokenSource stop = new();
    private readonly DateTime deadline;
    private readonly bool keepPriority;

    public DeliveryTour(IReadOnlyList<DeliveryStop> stops, uint here, Vector3 player, DateTime now,
        Func<uint, DeliveryEntry> entry,
        Func<DeliveryStop, IReadOnlyList<Vector3>, CancellationToken, Task<IReadOnlyList<float?>?>?> estimate, bool keepPriority = false)
    {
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
            for (var j = 0; j < indices.Length; j++)
            {
                var goal = indices[j];
                var from = starts.Concat(indices.Where(i => i != goal).Select(i => stops[i].At)).ToArray();
                columns[j] = estimate(stops[goal], from, stop.Token);
            }
        }
    }

    public bool TryFinish(DateTime now, out DeliveryRoute result)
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

    private static (bool Local, float Seconds, int[] Order) Visit(Group group, List<int> blocked)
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
                possible[j] = true; // An unanswered route cannot rule out this client.
                complete = false;
                continue;
            }
            possible[j] = values.Take(starts).Any(t => t != float.PositiveInfinity);
            seconds[0, j] = group.Local ? values[0]!.Value : Arrival(group.Entry, values);
            var k = starts;
            for (var i = 0; i < n; i++)
                if (i != j) seconds[i + 1, j] = values[k++]!.Value;
        }
        // Two clients behind the same closed gate may reach each other but have no way in.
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

    private static float Arrival(DeliveryEntry entry, IReadOnlyList<float?> costs)
    {
        var times = new Dictionary<TeleportOption, float>();
        for (var i = 0; i < entry.Crystals.Count; i++) times[entry.Crystals[i]] = costs[i]!.Value;
        var pick = TeleportChoice.Choose(entry.Crystals, c => new TravelTime(times[c], TravelSource.Map), entry.CastSeconds);
        return pick.Considered.FirstOrDefault(c => c.Option == pick.Chosen)?.Seconds ?? float.PositiveInfinity;
    }

    public void Dispose()
    {
        stop.Cancel();
        stop.Dispose();
    }
}
