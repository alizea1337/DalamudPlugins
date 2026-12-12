using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;

namespace Provenance.Core.Logic.Gathering;

/// <summary>Framework thread only. Keep successful directed stand pairs for one minute.</summary>
internal sealed class NodeTourCache
{
    private DateTime expires;
    private readonly Dictionary<(Vector3 From, Vector3 To), float> seconds = new();

    public Dictionary<(Vector3 From, Vector3 To), float> At(DateTime now)
    {
        if (now >= expires || seconds.Count > 200)
        {
            seconds.Clear();
            expires = now.AddMinutes(1);
        }
        return seconds;
    }
}

/// <summary>One bounded comparison of directed trips. The ordinary order stays available throughout.</summary>
internal sealed class NodeTourAsk
{
    private static readonly TimeSpan Budget = TimeSpan.FromMilliseconds(500);
    private readonly CancellationTokenSource stop = new(Budget);
    private readonly DateTime deadline;
    private bool cancelled;
    private readonly Vector3 start;
    private readonly Vector3[] points;
    private readonly Dictionary<(Vector3 From, Vector3 To), float>? cached;
    private readonly float[,] times;
    private readonly List<(int[] Rows, Task<IReadOnlyList<float?>?> Estimate)> columns = [];

    public NodeTourAsk(Vector3 start, IReadOnlyList<Vector3> points, DateTime now,
        Func<Vector3, IReadOnlyList<Vector3>, CancellationToken, Task<IReadOnlyList<float?>?>> estimate,
        NodeTourCache? cache = null)
    {
        this.start = start;
        this.points = points.ToArray();
        deadline = now + Budget;
        var n = points.Count is >= 2 and <= NodeTour.ExactLimit ? points.Count : 0;
        times = new float[n + 1, n];
        if (n == 0) return;
        cached = cache?.At(now);
        for (var j = 0; j < points.Count; j++)
        {
            var rows = new List<int>(n) { 0 };
            for (var i = 0; i < points.Count; i++)
            {
                if (i == j) continue;
                if (cached != null && cached.TryGetValue((points[i], points[j]), out var value))
                    times[i + 1, j] = value;
                else rows.Add(i + 1);
            }
            var from = rows.Select(row => row == 0 ? start : this.points[row - 1]).ToArray();
            columns.Add((rows.ToArray(), estimate(points[j], from, stop.Token)));
        }
    }

    public bool Waiting(DateTime now)
        => !cancelled && now < deadline && !stop.IsCancellationRequested && columns.Any(c => !c.Estimate.IsCompleted);

    /// <summary>False while waiting. A null result keeps the old order, including all unknown stops.</summary>
    public bool TryOrder(DateTime now, Vector3 here, IReadOnlyList<Vector3> current, out int[]? order)
    {
        order = null;
        if (cancelled || columns.Count == 0
            || Vector3.DistanceSquared(start, here) > 4f || !points.SequenceEqual(current))
        {
            Cancel();
            return true;
        }
        if (Waiting(now)) return false;
        // A slow column must not discard the other stands' work. Cache only finite
        // stand pairs, never the player row, and never choose from an unfinished matrix.
        var n = points.Length;
        var answered = true;
        for (var j = 0; j < n; j++)
        {
            var (rows, estimate) = columns[j];
            if (!estimate.IsCompletedSuccessfully || estimate.Result is not { } values || values.Count != rows.Length)
            {
                answered = false;
                continue;
            }
            for (var k = 0; k < rows.Length; k++)
            {
                var row = rows[k];
                var value = values[k] ?? float.NaN;
                times[row, j] = value;
                if (cached != null && row > 0 && float.IsFinite(value) && value >= 0)
                    cached[(points[row - 1], points[j])] = value;
            }
        }
        if (!answered)
        {
            Cancel();
            return true;
        }
        order = BestOrder();
        return true;
    }

    private int[]? BestOrder()
    {
        var n = points.Length;
        var isolated = Enumerable.Range(0, n).Where(j => Enumerable.Range(0, n + 1)
            .All(i => i == j + 1 || float.IsPositiveInfinity(times[i, j]))).ToArray();
        // A stop with no incoming route must not spoil the comparison for all the others.
        // Keep it for a fresh check after the reachable stops. Unknown costs never exclude it.
        var active = Enumerable.Range(0, n).Except(isolated).ToArray();
        if (active.Length == 0) return null;
        var costs = new float[active.Length + 1, active.Length];
        var complete = true;
        for (var i = 0; i <= active.Length; i++)
            for (var j = 0; j < active.Length; j++)
            {
                var value = times[i == 0 ? 0 : active[i - 1] + 1, active[j]];
                costs[i, j] = value;
                if (float.IsNaN(value) || value < 0) complete = false;
            }
        if (complete && NodeTour.ByTime(costs) is { } best)
            return best.Select(i => active[i]).Concat(isolated).ToArray();
        if (isolated.Length == 0 && !float.IsPositiveInfinity(times[0, active[0]])) return null;
        return active.OrderBy(i => float.IsPositiveInfinity(times[0, i])).Concat(isolated).ToArray();
    }

    public void Cancel()
    {
        if (cancelled) return;
        cancelled = true;
        stop.Cancel();
        stop.Dispose();
    }
}
